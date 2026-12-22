namespace BD.WTTS.Services.Implementation;

sealed class CertificateManagerImpl : ICertificateManager
{
    const string TAG = "CertificateManager";

    ICertificateManager Paths => this;

    readonly object certificateLock = new();
    readonly ICertificateTrustStore trustStore;

    public CertificateManagerImpl(IPCSubProcessService ipc)
        : this(CreateDefaultTrustStore(ipc))
    {
    }

    internal CertificateManagerImpl(ICertificateTrustStore trustStore)
    {
        this.trustStore = trustStore.ThrowIsNull(nameof(trustStore));
    }

    static ICertificateTrustStore CreateDefaultTrustStore(IPCSubProcessService ipc)
    {
        if (OperatingSystem.IsWindows())
            return WindowsCertificateTrustStore.Instance;

        var platformService = ipc.GetService<IPCPlatformService>().ThrowIsNull("platformService");
        return new PlatformIpcCertificateTrustStore(platformService);
    }

    public byte[]? PfxPassword { get; set; }

    byte[]? ICertificateManager.RootCertificatePackable
    {
        get
        {
            using var certificate = GetPublicRootCertificate();
            return certificate is null ? null : Serializable.SMP2(
                X509CertificatePackable.CreateX509Certificate2(certificate.RawData));
        }
    }

    internal X509Certificate2? GetPublicRootCertificate()
    {
        lock (certificateLock)
        {
            using var certificate = LoadSigningCertificate();
            return certificate is null ? null : X509CertificateLoader.LoadCertificate(certificate.RawDataMemory.Span);
        }
    }

    string? GetPfxPassword() => PfxPassword is { Length: > 0 } password ? Encoding.UTF8.GetString(password) : null;

    internal X509Certificate2? LoadSigningCertificate()
    {
        // Apple platforms need a keychain-backed import for PKCS#12.
        var flags = OperatingSystem.IsMacOS() || OperatingSystem.IsMacCatalyst()
            ? X509KeyStorageFlags.DefaultKeySet
            : X509KeyStorageFlags.EphemeralKeySet;

        byte[] pfx;
        try
        {
            pfx = File.ReadAllBytes(Paths.PfxFilePath);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }

        X509Certificate2 certificate;
        try
        {
            certificate = X509CertificateLoader.LoadPkcs12(pfx, GetPfxPassword(), flags);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pfx);
        }

        if (certificate.HasPrivateKey && CertificateValidation.IsRootCa(certificate))
            return certificate;

        certificate.Dispose();
        throw new CryptographicException("The accelerator root PFX does not contain a root CA and its signing key.");
    }

    X509Certificate2? LoadExportedCertificate()
    {
        if (!File.Exists(Paths.CerFilePath))
            return null;

        try
        {
            var certificate = X509CertificateLoader.LoadCertificateFromFile(Paths.CerFilePath);
            if (certificate.GetNameInfo(X509NameType.SimpleName, false) == CertificateConstants.RootCertificateName &&
                CertificateValidation.IsRootCa(certificate))
                return certificate;

            certificate.Dispose();
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
        {
            Log.Warn(TAG, ex, "Could not read the exported accelerator root CA.");
        }

        return null;
    }

    X509Certificate2 CreateSigningCertificate()
    {
        var now = DateTimeOffset.UtcNow;
        var certificate = CertGenerator.GenerateBySelfPfx(
            null, now.AddDays(-1), now.AddDays(CertificateConstants.CertificateValidDays), null);
        try
        {
            var pfx = certificate.Export(X509ContentType.Pkcs12, GetPfxPassword());
            try
            {
                WriteCertificateFile(Paths.PfxFilePath, pfx);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(pfx);
            }
            return certificate;
        }
        catch
        {
            certificate.Dispose();
            throw;
        }
    }

    static void WriteCertificateFile(string path, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        try
        {
            using (var stream = new FileStream(temporaryPath, options))
                stream.Write(data);
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            IOPath.FileTryDelete(temporaryPath);
        }
    }

    void EnsureExportedCertificate(X509Certificate2 certificate)
    {
        var path = Paths.CerFilePath;
        if (FileMatchesBytes(path, certificate.RawDataMemory.Span))
            return;

        WriteCertificateFile(path, certificate.RawData);
    }

    static bool FileMatchesBytes(string path, ReadOnlySpan<byte> expected)
    {
        if (!File.Exists(path))
            return false;

        try
        {
            return expected.SequenceEqual(File.ReadAllBytes(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public string? GetCerFilePathGeneratedWhenNoFileExists()
    {
        lock (certificateLock)
        {
            using var certificate = LoadSigningCertificate() ?? LoadExportedCertificate() ?? CreateSigningCertificate();
            EnsureExportedCertificate(certificate);
            return Paths.CerFilePath;
        }
    }

    bool? ICertificateManager.GenerateCertificate() => PrepareRootCertificate(install: false) == StartProxyResultCode.Ok;

    public void TrustRootCertificate() => _ = SetupRootCertificateWithResult();

    public StartProxyResultCode TrustRootCertificateWithResult() => SetupRootCertificateWithResult();

    public bool SetupRootCertificate() => SetupRootCertificateWithResult() == StartProxyResultCode.Ok;

    public StartProxyResultCode SetupRootCertificateWithResult() => PrepareRootCertificate(install: true);

    StartProxyResultCode PrepareRootCertificate(bool install)
    {
        var serviceBefore = CertificateFailureDiagnostics.Capture();
        var failureCode = StartProxyResultCode.GenerateCertificateFail;
        try
        {
            lock (certificateLock)
            {
                using var existing = LoadSigningCertificate();
                var needsNewRoot = existing is null || !CertificateValidation.IsTimeValid(existing);
                using var exported = existing is null ? LoadExportedCertificate() : null;
                var previous = existing ?? exported;
                if (needsNewRoot && previous is not null)
                {
                    failureCode = StartProxyResultCode.TrustRootCertificateFail;
                    var removeResult = MapTrustStatus(trustStore.Remove(previous));
                    if (removeResult != StartProxyResultCode.Ok)
                        return removeResult;
                }

                failureCode = StartProxyResultCode.GenerateCertificateFail;
                using var generated = needsNewRoot ? CreateSigningCertificate() : null;
                var certificate = generated ?? existing!;
                EnsureExportedCertificate(certificate);
                if (!install)
                    return StartProxyResultCode.Ok;

                failureCode = StartProxyResultCode.TrustRootCertificateFail;
                return MapTrustStatus(trustStore.Install(certificate));
            }
        }
        catch (Exception ex) when (failureCode == StartProxyResultCode.TrustRootCertificateFail)
        {
            Log.Error(TAG, ex, "Could not update accelerator root certificate trust.");
            return failureCode;
        }
        catch (Exception ex)
        {
            return GetCertificateFailureCode(ex, serviceBefore);
        }
    }

    static StartProxyResultCode MapTrustStatus(CertificateTrustStatus status) => status switch
    {
        CertificateTrustStatus.Trusted => StartProxyResultCode.Ok,
        CertificateTrustStatus.Canceled => StartProxyResultCode.TrustRootCertificateCanceled,
        _ => StartProxyResultCode.TrustRootCertificateFail,
    };

    internal static StartProxyResultCode GetCertificateFailureCode(Exception exception, KeyIsolationSnapshot serviceBefore)
    {
        Log.Error(TAG, exception, "Certificate operation failed.");
        return CertificateFailureDiagnostics.Diagnose(exception, serviceBefore) switch
        {
            CertificateFailureReason.KeyIsolationDisabled => StartProxyResultCode.KeyIsolationServiceDisabled,
            CertificateFailureReason.KeyIsolationStopped => StartProxyResultCode.KeyIsolationServiceStopped,
            _ => StartProxyResultCode.CertificateOperationFailed,
        };
    }

    public bool DeleteRootCertificate() => DeleteRootCertificateWithResult() == StartProxyResultCode.Ok;

    public StartProxyResultCode DeleteRootCertificateWithResult()
    {
        try
        {
            lock (certificateLock)
            {
                using var certificate = LoadCertificateForRemoval();
                if (certificate is not null)
                {
                    var removeResult = MapTrustStatus(trustStore.Remove(certificate));
                    if (removeResult != StartProxyResultCode.Ok)
                        return removeResult;
                }

                DeleteFileIfExists(Paths.CerFilePath);
                DeleteFileIfExists(Paths.PfxFilePath);
                return StartProxyResultCode.Ok;
            }
        }
        catch (Exception ex)
        {
            Log.Error(TAG, ex, "Could not delete the accelerator root certificate.");
            return StartProxyResultCode.TrustRootCertificateFail;
        }
    }

    static void DeleteFileIfExists(string path)
    {
        if (File.Exists(path))
            File.Delete(path);
    }

    X509Certificate2? LoadCertificateForRemoval()
    {
        try
        {
            return LoadSigningCertificate() ?? LoadExportedCertificate();
        }
        catch (CryptographicException ex)
        {
            var exported = LoadExportedCertificate();
            if (exported is null)
                throw;

            Log.Warn(TAG, ex, "Using the exported CA to identify the root certificate for removal.");
            return exported;
        }
    }

    public bool IsRootCertificateInstalled
    {
        get
        {
            lock (certificateLock)
            {
                try
                {
                    using var certificate = LoadSigningCertificate();
                    return certificate is not null && trustStore.IsTrusted(certificate);
                }
                catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
                {
                    Log.Warn(TAG, ex, "Could not verify whether the accelerator root certificate is installed.");
                    return false;
                }
            }
        }
    }

    bool? ICertificateManager.IsRootCertificateInstalled2 => IsRootCertificateInstalled;

    public string GetCertificateInfo()
    {
        lock (certificateLock)
        {
            using var certificate = LoadSigningCertificate() ?? LoadExportedCertificate() ?? CreateSigningCertificate();
            EnsureExportedCertificate(certificate);
            return new StringBuilder()
                .AppendLine("Subject：").AppendLine(certificate.Subject)
                .AppendLine("SerialNumber：").AppendLine(certificate.SerialNumber)
                .AppendLine("PeriodValidity：")
                .Append(certificate.GetEffectiveDateString()).Append(" ~ ").AppendLine(certificate.GetExpirationDateString())
                .AppendLine("SHA256：").AppendLine(certificate.GetCertHashString(HashAlgorithmName.SHA256))
                .AppendLine("SHA1：").AppendLine(certificate.Thumbprint)
                .ToString();
        }
    }
}
