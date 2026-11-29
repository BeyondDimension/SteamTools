#if MACOS || MACCATALYST
using System.ComponentModel;
using Security;

// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

partial class MacCatalystPlatformServiceImpl
{
    const string SecurityToolPath = "/usr/bin/security";
    const string SystemKeychainPath = "/Library/Keychains/System.keychain";

    const string ExecuteAsAdministrator = """
        on run argv
            set commandLine to "/bin/sh -c " & quoted form of (item 1 of argv) & " watt-toolkit " & quoted form of (item 2 of argv)
            try
                do shell script commandLine with administrator privileges
                return "ok"
            on error errorMessage number errorNumber
                if errorNumber is -128 then return "canceled"
                error errorMessage number errorNumber
            end try
        end run
        """;

    // Use a root-owned temporary file so the selected certificate cannot change while authorization is pending.
    const string InstallCertificateCommand = $$"""
        set -e
        cert_file=$(/usr/bin/mktemp /private/tmp/watt-toolkit-ca.XXXXXXXX)
        trap '/bin/rm -f "$cert_file"' EXIT
        printf '%s\n' "$1" > "$cert_file"
        {{SecurityToolPath}} add-trusted-cert -d -r trustRoot -p ssl -k {{SystemKeychainPath}} "$cert_file"
        """;

    // When run as root, -t removes the administrator trust settings before deleting the item.
    // Loop in case duplicate entries with the same SHA-256 hash exist in System.keychain.
    const string RemoveCertificateCommand = $$"""
        set -e
        i=0
        while {{SecurityToolPath}} find-certificate -a -Z {{SystemKeychainPath}} 2>/dev/null | /usr/bin/grep -iq "SHA-256 hash: $1"; do
            i=$((i + 1))
            [ "$i" -le 16 ] || exit 1
            {{SecurityToolPath}} delete-certificate -t -Z "$1" {{SystemKeychainPath}}
        done
        """;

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

        var result = RunCertificateCommand(InstallCertificateCommand, certificate.ExportCertificatePem());
        return result is true ? IsCertificateTrusted(certificate) : result;
    }

    public bool? RemoveCertificate(byte[] certificateDer)
    {
        using var certificate = X509CertificateLoader.LoadCertificate(certificateDer);
        var hash = certificate.GetCertHashString(HashAlgorithmName.SHA256);

        if (IsInSystemKeychain(hash) is not { } exists)
            return false;
        if (exists)
        {
            var result = RunCertificateCommand(RemoveCertificateCommand, hash);
            if (result is not true)
                return result;
            if (IsInSystemKeychain(hash) is not false)
                return false;
        }

        // If the certificate is still trusted (e.g. manually imported into the user's login keychain), try cleaning it there too.
        if (IsCertificateTrusted(certificate))
            TryRemoveFromLoginKeychain(hash);

        return !IsCertificateTrusted(certificate);
    }

    static bool? IsInSystemKeychain(string hash)
    {
        var inspection = RunCertificateProcess(SecurityToolPath, TimeSpan.FromSeconds(10),
            "find-certificate", "-a", "-Z", SystemKeychainPath);
        if (inspection.ExitCode != 0)
        {
            Log.Error(TAG, $"Could not inspect the system keychain ({inspection.ExitCode}): {inspection.Error.Trim()}");
            return null;
        }

        return MacCertificateTrustHelper.ContainsSha256Hash(inspection.Output, hash);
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

    static bool? RunCertificateCommand(string command, string value)
    {
        var result = RunCertificateProcess("/usr/bin/osascript", TimeSpan.FromMinutes(2),
            "-e", ExecuteAsAdministrator, "--", command, value);
        if (result.ExitCode != 0)
        {
            Log.Error(TAG, $"Could not update the system keychain ({result.ExitCode}): {result.Error.Trim()}");
            return false;
        }

        return MacCertificateTrustHelper.ParseAdminScriptOutput(result.Output);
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
