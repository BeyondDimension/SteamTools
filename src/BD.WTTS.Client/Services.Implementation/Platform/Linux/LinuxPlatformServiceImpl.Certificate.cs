#if LINUX

using System.ComponentModel;
#if !WTTS_NATIVE_AOT
using System.Reflection;
#endif
using System.Text;

// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

partial class LinuxPlatformServiceImpl
{
    const string CertificateArgumentPrefix = "base64:";
    const int CertificateCommandTimeout = 5_000;
    const int ElevationCanceled = LinuxCertificateTrustHelper.ElevationCanceledExitCode;
    const UnixFileMode PublicCertificateFileMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;

    static bool IsSteamOS =>
        IPlatformService.LinuxDistribution == IPlatformService.LinuxConstants.Distribution.SteamOS;

    static bool IsValidRootCa(X509Certificate2 certificate)
    {
        var now = DateTime.UtcNow;
        return certificate.NotBefore.ToUniversalTime() <= now &&
               now < certificate.NotAfter.ToUniversalTime() &&
               certificate.SubjectName.RawData.AsSpan().SequenceEqual(certificate.IssuerName.RawData) &&
               certificate.Extensions.OfType<X509BasicConstraintsExtension>().Any(static x => x.CertificateAuthority);
    }

    public bool IsCertificateInstalled(byte[] certificateDer)
    {
        using var certificate = X509CertificateLoader.LoadCertificate(certificateDer);
        if (!IsValidRootCa(certificate))
            return false;

        return IsSystemCertificateTrusted(certificate) ||
            (AllowsNssOnlyTrust() && IsNssCertificateTrusted(certificate));
    }

    public bool? InstallRootCertificate(byte[] certificateDer)
    {
        using var certificate = X509CertificateLoader.LoadCertificate(certificateDer);
        if (!IsValidRootCa(certificate))
            return false;

        var store = GetSystemCertificateStore();
        var systemStoreWritable = store != null && IsSystemStoreWritable(store);

        return LinuxCertificateTrustHelper.ExecuteInstallFlow(
            hasSystemStore: store != null,
            systemStoreWritable: systemStoreWritable,
            isSteamOS: IsSteamOS,
            isSystemTrusted: () => IsSystemCertificateTrusted(certificate),
            isNssTrusted: () => IsNssCertificateTrusted(certificate),
            recordNssInstallation: () => RecordNssInstallation(certificate),
            runElevatedSystemInstall: () => RunElevatedCertificateCommand(certificate, install: true),
            installNss: () => InstallNssCertificate(certificate));
    }

    public bool? RemoveCertificate(byte[] certificateDer)
    {
        using var certificate = X509CertificateLoader.LoadCertificate(certificateDer);
        var store = GetSystemCertificateStore();
        if (IsSystemCertificateTrusted(certificate, checkValidity: false) ||
            (store != null && GetSystemCertificateFiles(store, certificate).Any(path => IsCertificateFile(path, certificate))))
        {
            if (store == null)
                return false;

            var exitCode = RunElevatedCertificateCommand(certificate, install: false);
            if (exitCode == ElevationCanceled)
                return null;
            if (exitCode != 0)
                return false;
        }

        return RemoveNssCertificate(certificate) && !IsSystemCertificateTrusted(certificate, checkValidity: false);
    }

    // SteamOS and immutable/read-only Linux sessions can leave the system trust store unavailable.
    // User NSS trust covers Chromium-based clients (including Steam CEF) that read a shared NSS database.
    static bool AllowsNssOnlyTrust()
    {
        if (IsSteamOS)
            return true;

        var store = GetSystemCertificateStore();
        return store == null || !IsSystemStoreWritable(store);
    }

    static bool IsSystemStoreWritable(LinuxSystemCertificateStore store)
    {
        try
        {
            var mounts = File.Exists("/proc/mounts") ? File.ReadAllText("/proc/mounts") : null;
            return LinuxCertificateTrustHelper.IsSystemStoreWritable(
                store, mounts, LinuxCertificateTrustHelper.ResolveDirectoryPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn(TAG, ex, "Could not determine whether the system certificate store is writable.");
            return true;
        }
    }

    static int RunElevatedCertificateCommand(X509Certificate2 certificate, bool install)
    {
        if (Environment.IsPrivilegedProcess)
            return ChangeSystemCertificate(certificate, install) ? 0 : 1;

        var pkexec = LinuxCertificateTrustHelper.FindSystemTool("pkexec", File.Exists);
        var executable = Environment.ProcessPath;
        if (pkexec == null || executable == null)
        {
            Log.Warn(TAG, "Certificate elevation is unavailable. pkexec or the application host could not be found.");
            return 1;
        }

        List<string> arguments = ["--disable-internal-agent", executable];
#if !WTTS_NATIVE_AOT
        if (Path.GetFileName(executable) == "dotnet")
        {
            var entryAssembly = Assembly.GetEntryAssembly()?.Location;
            if (string.IsNullOrEmpty(entryAssembly))
                return 1;
            arguments.Add(entryAssembly);
        }
#endif
        arguments.AddRange(["-clt", "linux", install ? "-ceri" : "-cerd",
            CertificateArgumentPrefix + Convert.ToBase64String(certificate.GetRawCertData())]);
        var result = RunCertificateCommand(pkexec, arguments, timeout: 90_000);
        if (result.ExitCode != 0 && result.ExitCode != ElevationCanceled)
            Log.Warn(TAG, $"System certificate command exited with {result.ExitCode}. {result.Error}");
        return result.ExitCode;
    }

    internal static bool ChangeSystemCertificate(string certificateArgument, bool install)
    {
        if (!Environment.IsPrivilegedProcess)
        {
            Console.Error.WriteLine("System certificate changes require administrative privileges.");
            return false;
        }

        try
        {
            using var certificate = certificateArgument.StartsWith(CertificateArgumentPrefix, StringComparison.Ordinal)
                ? X509CertificateLoader.LoadCertificate(Convert.FromBase64String(certificateArgument[CertificateArgumentPrefix.Length..]))
                : X509CertificateLoader.LoadCertificateFromFile(Path.Combine(certificateArgument, CertificateConstants.CerFileName));
            return ChangeSystemCertificate(certificate, install);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or FormatException)
        {
            Console.Error.WriteLine(ex.Message);
            return false;
        }
    }

    static bool ChangeSystemCertificate(X509Certificate2 certificate, bool install)
    {
        var store = GetSystemCertificateStore();
        if (store == null)
        {
            Console.Error.WriteLine("No supported Linux system CA store was found.");
            return false;
        }

        if (install && !IsValidRootCa(certificate))
        {
            Console.Error.WriteLine("The certificate is not a valid root certificate authority.");
            return false;
        }

        try
        {
            using var storeLock = new FileStream("/run/watt-toolkit-ca.lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return UpdateSystemCertificate(store, certificate, install);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(ex.Message);
            return false;
        }
    }

    static bool UpdateSystemCertificate(LinuxSystemCertificateStore store, X509Certificate2 certificate, bool install)
    {
        var certificateFiles = GetSystemCertificateFiles(store, certificate);
        Dictionary<string, byte[]?> originalFiles = new();
        try
        {
            if (install)
            {
                var anchorPath = GetSystemCertificateFile(store, certificate);
                if (!IsCertificateFile(anchorPath, certificate))
                {
                    Directory.CreateDirectory(store.AnchorDirectory);
                    var original = File.Exists(anchorPath) ? File.ReadAllBytes(anchorPath) : null;
                    WriteCertificateAnchor(anchorPath, Encoding.ASCII.GetBytes(certificate.ExportCertificatePem() + "\n"));
                    originalFiles.Add(anchorPath, original);
                }
            }
            else
            {
                foreach (var path in certificateFiles.Where(path => IsCertificateFile(path, certificate)))
                {
                    var original = File.ReadAllBytes(path);
                    File.Delete(path);
                    originalFiles.Add(path, original);
                }
            }

            if (RefreshSystemCertificateStore(store, removing: !install) &&
                IsSystemCertificateTrusted(certificate, checkValidity: install) == install)
                return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(ex.Message);
        }

        foreach (var (path, original) in originalFiles)
        {
            try
            {
                if (original == null)
                {
                    if (File.Exists(path))
                        File.Delete(path);
                }
                else
                {
                    WriteCertificateAnchor(path, original);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine(ex.Message);
            }
        }
        if (originalFiles.Count != 0)
            RefreshSystemCertificateStore(store, removing: true);
        return false;
    }

    static string GetSystemCertificateFile(LinuxSystemCertificateStore store, X509Certificate2 certificate)
    {
        var hash = certificate.GetCertHashString(HashAlgorithmName.SHA256);
        return Path.Combine(store.AnchorDirectory, $"{CertificateConstants.CertificateName}.Certificate-{hash}.crt");
    }

    static IEnumerable<string> GetSystemCertificateFiles(LinuxSystemCertificateStore store, X509Certificate2 certificate)
    {
        yield return GetSystemCertificateFile(store, certificate);
        yield return Path.Combine(store.AnchorDirectory, CertificateConstants.CerFileName);
        yield return Path.Combine("/etc/ssl/certs", CertificateConstants.CerFileName);

        // Older releases also called `trust anchor --store`, which can produce
        // a separate persisted certificate in the p11-kit trust-source directory.
        var trustSource = Path.GetDirectoryName(store.AnchorDirectory)!;
        if ((store.UsesP11Kit || trustSource == "/etc/pki/trust") && Directory.Exists(trustSource))
        {
            string[] p11KitFiles;
            try
            {
                p11KitFiles = Directory.GetFiles(trustSource, $"{CertificateConstants.CertificateName}*.p11-kit");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                yield break;
            }

            foreach (var path in p11KitFiles)
                yield return path;
        }
    }

    static bool IsCertificateFile(string path, X509Certificate2 expected)
    {
        if (!File.Exists(path))
            return false;

        try
        {
            if (Path.GetExtension(path) == ".p11-kit")
                return LinuxCertificateTrustHelper.PemContainsCertificate(File.ReadAllText(path), expected.RawDataMemory.Span);

            using var found = X509CertificateLoader.LoadCertificateFromFile(path);
            return found.RawDataMemory.Span.SequenceEqual(expected.RawDataMemory.Span);
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    static void WriteCertificateAnchor(string path, byte[] data)
    {
        var temporaryPath = Path.Combine(Path.GetDirectoryName(path)!, $".steamtools-{Guid.NewGuid():N}.tmp");
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
            };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = PublicCertificateFileMode;
            using (var stream = new FileStream(temporaryPath, options))
                stream.Write(data);

            // Explicitly set 0644 regardless of root's umask so non-root clients can read the trust anchor.
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(temporaryPath, PublicCertificateFileMode);
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    static readonly Lazy<LinuxSystemCertificateStore?> systemCertificateStore = new(() =>
        LinuxCertificateTrustHelper.DetectSystemCertificateStore(IsSteamOS, File.Exists, Directory.Exists));

    static LinuxSystemCertificateStore? GetSystemCertificateStore() => systemCertificateStore.Value;

    static bool RefreshSystemCertificateStore(LinuxSystemCertificateStore store, bool removing)
    {
        var arguments = removing ? store.RemoveArguments : store.InstallArguments;
        var result = RunCertificateCommand(store.RefreshTool, arguments, timeout: 30_000);
        if (result.ExitCode == 0)
            return true;

        Console.Error.WriteLine($"{store.RefreshTool} exited with {result.ExitCode}. {result.Error}");
        return false;
    }

    static bool IsSystemCertificateTrusted(X509Certificate2 certificate, bool checkValidity = true)
    {
        var openssl = LinuxCertificateTrustHelper.FindUserTool("openssl", File.Exists, Environment.GetEnvironmentVariable("PATH"));
        if (openssl != null)
        {
            string[] arguments = checkValidity
                ? ["verify", "-purpose", "sslserver"]
                : ["verify", "-purpose", "sslserver", "-no_check_time"];
            return RunCertificateCommand(openssl, arguments, certificate.ExportCertificatePem() + "\n").ExitCode == 0;
        }

        using var chain = new X509Chain();
        chain.ChainPolicy.DisableCertificateDownloads = true;
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));
        if (!checkValidity)
            chain.ChainPolicy.VerificationFlags = X509VerificationFlags.IgnoreNotTimeValid;
        return chain.Build(certificate);
    }

    readonly record struct CertificateCommandResult(int ExitCode, string Output, string Error);

    static CertificateCommandResult RunCertificateCommand(
        string executable,
        IReadOnlyList<string> arguments,
        string? input = null,
        int timeout = CertificateCommandTimeout)
    {
        ProcessStartInfo startInfo = new(executable)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);
        startInfo.Environment["LC_ALL"] = "C";

        Process process;
        try
        {
            process = Process.Start(startInfo)!;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return new(-1, "", ex.Message);
        }

        using (process)
        using (var deadline = new CancellationTokenSource(timeout))
        {
            try
            {
                var output = process.StandardOutput.ReadToEndAsync(deadline.Token);
                var error = process.StandardError.ReadToEndAsync(deadline.Token);
                if (input != null)
                    process.StandardInput.WriteAsync(input.AsMemory(), deadline.Token).GetAwaiter().GetResult();
                process.StandardInput.Close();
                process.WaitForExitAsync(deadline.Token).GetAwaiter().GetResult();
                return new(process.ExitCode, output.GetAwaiter().GetResult(), error.GetAwaiter().GetResult());
            }
            catch (OperationCanceledException)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                {
                    Log.Warn(TAG, ex, "Could not stop the timed-out certificate command.");
                }
                return new(-1, "", $"{executable} timed out.");
            }
            catch (IOException ex)
            {
                return new(-1, "", ex.Message);
            }
        }
    }
}

#endif
