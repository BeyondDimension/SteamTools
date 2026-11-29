#if LINUX

// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

partial class LinuxPlatformServiceImpl
{
    const string NssTlsCaTrust = "C,,";
    const int MaxDuplicateNssDeletions = 16;

    static string? FindNssCertificateTool() =>
        LinuxCertificateTrustHelper.FindUserTool("certutil", File.Exists, Environment.GetEnvironmentVariable("PATH"));

    static LinuxNssDirectories GetNssDirectories() =>
        LinuxCertificateTrustHelper.GetNssDirectories(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetEnvironmentVariable("XDG_DATA_HOME"),
            Directory.Exists);

    static string? GetNssDatabase(string directory)
    {
        if (File.Exists(Path.Combine(directory, "cert9.db")))
            return $"sql:{directory}";
        if (File.Exists(Path.Combine(directory, "cert8.db")))
            return $"dbm:{directory}";
        return null;
    }

    static string GetNssCertificateNickname(X509Certificate2 certificate) =>
        $"{CertificateConstants.CertificateName} {certificate.GetCertHashString(HashAlgorithmName.SHA256)}";

    // Uninstall must keep the certificate identity if a managed NSS entry
    // still needs cleanup and certutil has since been removed.
    static string GetNssInstallMarkerPath(X509Certificate2 certificate) =>
        Path.Combine(CertificateConstants.AppDataDirectory,
            $"{CertificateConstants.CertificateName}.{certificate.GetCertHashString(HashAlgorithmName.SHA256)}.nss");

    static void RecordNssInstallation(X509Certificate2 certificate)
    {
        try
        {
            Directory.CreateDirectory(CertificateConstants.AppDataDirectory);
            File.WriteAllText(GetNssInstallMarkerPath(certificate), string.Empty);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn(TAG, ex, "Could not record the Chromium certificate installation.");
        }
    }

    static bool IsNssCertificateTrusted(X509Certificate2 certificate)
    {
        if (!IsValidRootCa(certificate))
            return false;

        var certutil = FindNssCertificateTool();
        if (certutil == null)
            return false;

        var primaryDatabases = GetNssDirectories().PrimaryDirectories
            .Select(GetNssDatabase)
            .OfType<string>()
            .ToArray();
        if (primaryDatabases.Length == 0)
            return false;

        try
        {
            // Require every existing primary NSS database to trust the CA so newly created XDG/legacy DBs stay synced.
            return primaryDatabases.All(database =>
                FindNssCertificates(certutil, database, certificate).Any(static x => x.TlsTrust.Contains('C')));
        }
        catch (Exception ex) when (ex is IOException or CryptographicException)
        {
            Log.Warn(TAG, ex, "Could not check Chromium certificate trust.");
            return false;
        }
    }

    static void InstallNssCertificate(X509Certificate2 certificate)
    {
        var certutil = FindNssCertificateTool();
        if (certutil == null)
        {
            Log.Warn(TAG, "NSS certificate trust was skipped because certutil is unavailable.");
            return;
        }

        foreach (var directory in GetNssDirectories().AllDirectories)
        {
            try
            {
                var database = GetNssDatabase(directory);
                if (database == null)
                {
                    Directory.CreateDirectory(directory);
                    database = $"sql:{directory}";
                    RunNssCommand(certutil, ["-N", "-d", database, "--empty-password"]);
                }

                var matching = FindNssCertificates(certutil, database, certificate).ToArray();
                if (matching.Length == 0)
                {
                    RunNssCommand(certutil, ["-A", "-a", "-d", database, "-n", GetNssCertificateNickname(certificate), "-t", NssTlsCaTrust],
                        certificate.ExportCertificatePem() + "\n");
                }
                else if (!matching.Any(static x => x.TlsTrust.Contains('C')))
                {
                    RunNssCommand(certutil, ["-M", "-d", database, "-n", matching[0].Nickname, "-t", NssTlsCaTrust]);
                }

                if (FindNssCertificates(certutil, database, certificate).Any(static x => x.TlsTrust.Contains('C')))
                    RecordNssInstallation(certificate);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
            {
                Log.Warn(TAG, ex, $"Could not install the Chromium certificate in {directory}.");
            }
        }
    }

    static bool RemoveNssCertificate(X509Certificate2 certificate)
    {
        var certutil = FindNssCertificateTool();
        var databases = GetNssDirectories().AllDirectories
            .Select(GetNssDatabase)
            .OfType<string>()
            .ToArray();
        var markerPath = GetNssInstallMarkerPath(certificate);
        if (databases.Length == 0)
        {
            if (File.Exists(markerPath))
                File.Delete(markerPath);
            return true;
        }
        if (certutil == null)
        {
            Log.Warn(TAG, "Chromium certificate cleanup was skipped because certutil is unavailable.");
            return !File.Exists(markerPath);
        }

        var removed = true;
        foreach (var database in databases)
        {
            try
            {
                var nicknames = FindNssCertificates(certutil, database, certificate)
                    .Select(static x => x.Nickname)
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();
                foreach (var nickname in nicknames)
                {
                    for (var i = 0; i < MaxDuplicateNssDeletions; i++)
                    {
                        if (!FindNssCertificates(certutil, database, certificate)
                            .Any(x => string.Equals(x.Nickname, nickname, StringComparison.Ordinal)))
                        {
                            break;
                        }
                        RunNssCommand(certutil, ["-D", "-d", database, "-n", nickname]);
                    }
                }
                removed &= !FindNssCertificates(certutil, database, certificate).Any();
            }
            catch (Exception ex) when (ex is IOException or CryptographicException)
            {
                Log.Warn(TAG, ex, $"Could not remove the Chromium certificate from {database}.");
                removed = false;
            }
        }
        if (removed && File.Exists(markerPath))
            File.Delete(markerPath);
        return removed;
    }

    static IEnumerable<(string Nickname, string TlsTrust)> FindNssCertificates(
        string certutil,
        string database,
        X509Certificate2 certificate)
    {
        var nicknameForCertificate = GetNssCertificateNickname(certificate);
        var listing = RunNssCommand(certutil, ["-L", "-d", database]);
        Dictionary<string, bool> matchedByNickname = new(StringComparer.Ordinal);

        foreach (var (nickname, tlsTrust) in LinuxCertificateTrustHelper.ParseCertutilListEntries(listing))
        {
            if (nickname != CertificateConstants.CertificateName &&
                nickname != CertificateConstants.RootCertificateName &&
                nickname != nicknameForCertificate)
                continue;

            if (!matchedByNickname.TryGetValue(nickname, out var matches))
            {
                var pem = RunNssCommand(certutil, ["-L", "-d", database, "-n", nickname, "-a"]);
                matches = LinuxCertificateTrustHelper.PemContainsCertificate(pem, certificate.RawDataMemory.Span);
                matchedByNickname[nickname] = matches;
            }

            if (matches)
                yield return (nickname, tlsTrust);
        }
    }

    static string RunNssCommand(string executable, string[] arguments, string? input = null)
    {
        var result = RunCertificateCommand(executable, arguments, input);
        if (result.ExitCode != 0)
            throw new IOException($"certutil exited with {result.ExitCode}. {result.Error}");
        return result.Output;
    }
}

#endif
