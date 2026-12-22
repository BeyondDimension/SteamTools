#if MACOS || MACCATALYST
using System.ComponentModel;
using Security;

// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

partial class MacCatalystPlatformServiceImpl
{
    const string SecurityToolPath = "/usr/bin/security";
    const string SystemKeychainPath = "/Library/Keychains/System.keychain";

    static readonly TimeSpan CertificateCommandTimeout = TimeSpan.FromMinutes(2);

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
        return IsValidRootCa(certificate) && IsCertificateTrusted(certificate);
    }

    public bool? InstallRootCertificate(byte[] certificateDer)
    {
        using var certificate = X509CertificateLoader.LoadCertificate(certificateDer);
        if (!IsValidRootCa(certificate))
            return false;

        if (IsCertificateTrusted(certificate))
            return true;

        DirectoryInfo? directory = null;
        string? path = null;
        try
        {
            directory = Directory.CreateTempSubdirectory("wtts-cert-");
            path = Path.Combine(directory.FullName, "certificate.cer");
            File.WriteAllBytes(path, certificateDer);

            var result = RunCertificateCommand(
                "add-trusted-cert", "-d", "-r", "trustRoot", "-p", "ssl", "-p", "basic", "-p", "timestamping", "-k", SystemKeychainPath, path);
            return result is true
                ? WaitForCertificateChange(() => IsCertificateTrusted(certificate))
                : result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error(TAG, ex, "Could not prepare the certificate for installation.");
            return false;
        }
        finally
        {
            try
            {
                if (path is not null)
                    File.Delete(path);
                directory?.Delete();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn(TAG, ex, "Could not clean up the temporary certificate.");
            }
        }
    }

    public bool? RemoveCertificate(byte[] certificateDer)
    {
        using var certificate = X509CertificateLoader.LoadCertificate(certificateDer);
        var hash = certificate.GetCertHashString(HashAlgorithmName.SHA256);

        for (var i = 0; i < 16; i++)
        {
            if (CountInSystemKeychain(hash) is not { } count)
                return false;
            if (count == 0)
                break;

            var result = RunCertificateCommand("delete-certificate", "-t", "-Z", hash, SystemKeychainPath);
            if (result is not true)
                return result;
            if (!WaitForCertificateChange(() =>
                {
                    var remaining = CountInSystemKeychain(hash);
                    return remaining is null ? null : remaining < count;
                }))
                return false;
        }

        if (CountInSystemKeychain(hash) is not 0)
        {
            Log.Error(TAG, "Could not remove all matching certificates from the system keychain.");
            return false;
        }

        // If the certificate is still trusted (e.g. manually imported into the user's login keychain), try cleaning it there too.
        if (IsCertificateTrusted(certificate))
            TryRemoveFromLoginKeychain(hash);

        return !IsCertificateTrusted(certificate);
    }

    static int? CountInSystemKeychain(string hash)
    {
        var inspection = RunCertificateProcess(SecurityToolPath, TimeSpan.FromSeconds(10),
            "find-certificate", "-a", "-Z", SystemKeychainPath);
        if (inspection.ExitCode != 0)
        {
            Log.Error(TAG, $"Could not inspect the system keychain ({inspection.ExitCode}): {inspection.Error.Trim()}");
            return null;
        }

        return inspection.Output.Split('\n')
            .Count(line => MacCertificateTrustHelper.ContainsSha256Hash(line, hash));
    }

    static void TryRemoveFromLoginKeychain(string hash)
    {
        for (var i = 0; i < 16; i++)
        {
            var result = RunCertificateProcess(SecurityToolPath, TimeSpan.FromSeconds(10),
                "delete-certificate", "-t", "-Z", hash);
            if (result.ExitCode != 0)
                break;
        }
    }

    static bool IsCertificateTrusted(X509Certificate2 certificate)
    {
        // Evaluate the CA's effective TLS trust without requiring it to represent a server hostname.
        using var policy = SecPolicy.CreateSslPolicy(server: true, hostName: null);
        using var trust = new SecTrust(certificate, policy) { NetworkFetchAllowed = false };
        var trusted = trust.Evaluate(out var error);
        error?.Dispose();
        return trusted;
    }

    static bool? RunCertificateCommand(params string[] arguments)
    {
        using var authorization = Security.Authorization.Create(AuthorizationFlags.Defaults);
        if (authorization is null)
        {
            Log.Error(TAG, "Could not create authorization for the system keychain.");
            return false;
        }

#pragma warning disable CA1422 // Use the legacy authorization mechanism for macOS certificate operations.
        var status = authorization.ExecuteWithPrivileges(SecurityToolPath, AuthorizationFlags.Defaults, arguments);
#pragma warning restore CA1422
        if (status == (int)AuthorizationStatus.Canceled)
            return null;
        if (status != 0)
        {
            Log.Error(TAG, $"Could not authorize the system keychain command ({status}).");
            return false;
        }

        return true;
    }

    static bool WaitForCertificateChange(Func<bool?> isComplete)
    {
        // ExecuteWithPrivileges reports process launch, not the command's exit status.
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < CertificateCommandTimeout)
        {
            var result = isComplete();
            if (result is null)
                return false;
            if (result is true)
                return true;
            Thread.Sleep(TimeSpan.FromSeconds(1));
        }

        Log.Error(TAG, "The system keychain command did not complete successfully within two minutes.");
        return false;
    }

    static (int ExitCode, string Output, string Error) RunCertificateProcess(
        string fileName, TimeSpan timeout, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        Process? process;
        try
        {
            process = Process.Start(startInfo);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return (-1, "", ex.Message);
        }

        if (process is null)
            return (-1, "", $"Could not start {fileName}.");

        using (process)
        using (var deadline = new CancellationTokenSource(timeout))
        {
            var output = process.StandardOutput.ReadToEndAsync(deadline.Token);
            var error = process.StandardError.ReadToEndAsync(deadline.Token);

            try
            {
                process.WaitForExitAsync(deadline.Token).GetAwaiter().GetResult();
                return (process.ExitCode, output.GetAwaiter().GetResult(), error.GetAwaiter().GetResult());
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested)
            {
                try
                {
                    if (!process.HasExited)
                        process.Kill(entireProcessTree: true);
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                {
                    Log.Warn(TAG, ex, "Could not stop the timed-out certificate command.");
                }
                return (-1, "", $"{fileName} did not finish in {timeout}.");
            }
            catch (IOException ex)
            {
                return (-1, "", ex.Message);
            }
        }
    }
}
#endif
