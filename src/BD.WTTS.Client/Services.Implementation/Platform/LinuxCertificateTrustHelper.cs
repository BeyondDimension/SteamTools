// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

internal sealed record LinuxSystemCertificateStore(
    string AnchorDirectory,
    string RefreshTool,
    bool UsesP11Kit,
    string[] InstallArguments,
    string[] RemoveArguments,
    string[] WritableCheckPaths);

internal sealed record LinuxNssDirectories(
    IReadOnlyList<string> PrimaryDirectories,
    IReadOnlyList<string> ExtraAppDirectories)
{
    public IEnumerable<string> AllDirectories => PrimaryDirectories.Concat(ExtraAppDirectories);
}

internal static class LinuxCertificateTrustHelper
{
    internal const int ElevationCanceledExitCode = 126;

    static readonly string[] TrustedSystemBinDirectories =
    [
        "/usr/bin",
        "/usr/sbin",
        "/bin",
        "/sbin",
        "/usr/local/bin",
        "/usr/local/sbin",
        "/run/current-system/sw/bin",
    ];

    static readonly string[] ExtraUserToolDirectories =
    [
        "/home/linuxbrew/.linuxbrew/bin",
    ];

    static readonly string[] FlatpakBrowserAppIds =
    [
        "com.google.Chrome",
        "org.chromium.Chromium",
        "com.microsoft.Edge",
        "com.brave.Browser",
    ];

    const string FlatpakSteamAppId = "com.valvesoftware.Steam";

    internal static LinuxSystemCertificateStore? DetectSystemCertificateStore(
        bool isSteamOS,
        Func<string, bool> fileExists,
        Func<string, bool> directoryExists)
    {
        var updateCaTrust = FindSystemTool("update-ca-trust", fileExists);
        if (updateCaTrust != null)
        {
            if (isSteamOS || directoryExists("/etc/ca-certificates/trust-source"))
            {
                return new(
                    AnchorDirectory: "/etc/ca-certificates/trust-source/anchors",
                    RefreshTool: updateCaTrust,
                    UsesP11Kit: true,
                    InstallArguments: ["extract"],
                    RemoveArguments: ["extract"],
                    WritableCheckPaths: ["/etc/ca-certificates/trust-source/anchors", "/etc/ca-certificates/extracted"]);
            }

            if (directoryExists("/etc/pki/ca-trust/source"))
            {
                return new(
                    AnchorDirectory: "/etc/pki/ca-trust/source/anchors",
                    RefreshTool: updateCaTrust,
                    UsesP11Kit: true,
                    InstallArguments: ["extract"],
                    RemoveArguments: ["extract"],
                    WritableCheckPaths: ["/etc/pki/ca-trust/source/anchors", "/etc/pki/ca-trust/extracted"]);
            }
        }

        var updateCaCertificates = FindSystemTool("update-ca-certificates", fileExists);
        if (updateCaCertificates != null)
        {
            if (directoryExists("/etc/pki/trust"))
            {
                // openSUSE update-ca-certificates uses -f rather than Debian's --fresh.
                return new(
                    AnchorDirectory: "/etc/pki/trust/anchors",
                    RefreshTool: updateCaCertificates,
                    UsesP11Kit: false,
                    InstallArguments: [],
                    RemoveArguments: ["-f"],
                    WritableCheckPaths: ["/etc/pki/trust/anchors", "/var/lib/ca-certificates"]);
            }

            return new(
                AnchorDirectory: "/usr/local/share/ca-certificates",
                RefreshTool: updateCaCertificates,
                UsesP11Kit: false,
                InstallArguments: [],
                RemoveArguments: ["--fresh"],
                WritableCheckPaths: ["/usr/local/share/ca-certificates", "/etc/ssl/certs"]);
        }

        return null;
    }

    internal static string? FindSystemTool(string toolName, Func<string, bool> fileExists) =>
        FindExecutable(toolName, TrustedSystemBinDirectories, fileExists, pathEnv: null, searchPathEnv: false);

    internal static string? FindUserTool(string toolName, Func<string, bool> fileExists, string? pathEnv) =>
        FindExecutable(toolName, TrustedSystemBinDirectories, fileExists, pathEnv, searchPathEnv: true, ExtraUserToolDirectories);

    internal static string? FindExecutable(
        string toolName,
        IReadOnlyList<string> preferredDirectories,
        Func<string, bool> fileExists,
        string? pathEnv,
        bool searchPathEnv,
        IReadOnlyList<string>? extraDirectories = null)
    {
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (var directory in preferredDirectories)
        {
            if (TryFindInDirectory(directory, toolName, fileExists, seen) is { } match)
                return match;
        }

        if (searchPathEnv && !string.IsNullOrEmpty(pathEnv))
        {
            foreach (var rawDirectory in pathEnv.Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (TryFindInDirectory(rawDirectory, toolName, fileExists, seen) is { } match)
                    return match;
            }
        }

        if (extraDirectories != null)
        {
            foreach (var directory in extraDirectories)
            {
                if (TryFindInDirectory(directory, toolName, fileExists, seen) is { } match)
                    return match;
            }
        }

        return null;
    }

    static string? TryFindInDirectory(string directory, string toolName, Func<string, bool> fileExists, HashSet<string> seen)
    {
        if (string.IsNullOrWhiteSpace(directory))
            return null;

        var normalized = directory.TrimEnd('/');
        if (normalized.Length == 0)
            normalized = "/";

        if (!seen.Add(normalized))
            return null;

        var candidate = normalized == "/" ? $"/{toolName}" : $"{normalized}/{toolName}";
        return fileExists(candidate) ? candidate : null;
    }

    internal static bool IsSystemStoreWritable(
            LinuxSystemCertificateStore store,
            string? procMountsContent,
            Func<string, string>? resolvePath = null)
    {
        if (string.IsNullOrWhiteSpace(procMountsContent))
            return true;

        foreach (var path in store.WritableCheckPaths)
        {
            if (IsPathOnReadOnlyMount(resolvePath?.Invoke(path) ?? path, procMountsContent))
                return false;
        }
        return true;
    }

    internal static string ResolveDirectoryPath(string path)
    {
        var remaining = Path.GetFullPath(path);
        var linksFollowed = 0;
        var resolved = "/";

        while (remaining.Length > 1)
        {
            var separator = remaining.IndexOf('/', 1);
            var component = separator < 0 ? remaining[1..] : remaining[1..separator];
            remaining = separator < 0 ? "/" : remaining[separator..];
            var candidate = Path.Combine(resolved, component);
            var linkTarget = new DirectoryInfo(candidate).LinkTarget;
            if (linkTarget == null)
            {
                resolved = candidate;
                continue;
            }

            if (++linksFollowed > 40)
                throw new IOException($"Too many symbolic links while resolving {path}.");

            var target = Path.GetFullPath(linkTarget, resolved);
            remaining = Path.GetFullPath(target + remaining);
            resolved = "/";
        }

        return resolved;
    }

    internal static bool IsPathOnReadOnlyMount(string path, string procMountsContent)
    {
        var normalizedPath = NormalizeUnixPath(path);
        var bestLength = -1;
        var bestIsReadOnly = false;

        foreach (var rawLine in procMountsContent.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line[0] == '#')
                continue;

            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 4)
                continue;

            var mountPoint = NormalizeUnixPath(UnescapeMountPath(parts[1]));
            if (!IsPathUnderMount(normalizedPath, mountPoint))
                continue;

            if (mountPoint.Length >= bestLength)
            {
                bestLength = mountPoint.Length;
                bestIsReadOnly = HasReadOnlyMountOption(parts[3]);
            }
        }

        return bestLength >= 0 && bestIsReadOnly;
    }

    static string NormalizeUnixPath(string path)
    {
        var normalized = path.Replace('\\', '/');
        while (normalized.Length > 1 && normalized.EndsWith('/'))
            normalized = normalized[..^1];
        return normalized.Length == 0 ? "/" : normalized;
    }

    static bool IsPathUnderMount(string path, string mountPoint) =>
        mountPoint == "/" ||
        string.Equals(path, mountPoint, StringComparison.Ordinal) ||
        (path.Length > mountPoint.Length &&
         path.StartsWith(mountPoint, StringComparison.Ordinal) &&
         path[mountPoint.Length] == '/');

    static bool HasReadOnlyMountOption(string options)
    {
        foreach (var option in options.Split(','))
        {
            if (string.Equals(option, "ro", StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    static string UnescapeMountPath(string escaped)
    {
        if (!escaped.Contains('\\'))
            return escaped;

        var builder = new StringBuilder(escaped.Length);
        for (var i = 0; i < escaped.Length; i++)
        {
            if (escaped[i] == '\\' && i + 3 < escaped.Length &&
                IsOctalDigit(escaped[i + 1]) &&
                IsOctalDigit(escaped[i + 2]) &&
                IsOctalDigit(escaped[i + 3]))
            {
                var value = ((escaped[i + 1] - '0') << 6) |
                            ((escaped[i + 2] - '0') << 3) |
                            (escaped[i + 3] - '0');
                builder.Append((char)value);
                i += 3;
            }
            else
            {
                builder.Append(escaped[i]);
            }
        }
        return builder.ToString();
    }

    static bool IsOctalDigit(char c) => c is >= '0' and <= '7';

    internal static LinuxNssDirectories GetNssDirectories(
        string? home,
        string? xdgDataHome,
        Func<string, bool> directoryExists)
    {
        if (string.IsNullOrEmpty(home))
            return new([], []);

        var normalizedHome = NormalizeUnixPath(home);
        var legacyPath = $"{normalizedHome}/.pki/nssdb";
        var effectiveDataHome = !string.IsNullOrWhiteSpace(xdgDataHome) && xdgDataHome.StartsWith('/')
            ? NormalizeUnixPath(xdgDataHome)
            : $"{normalizedHome}/.local/share";
        var currentPath = $"{effectiveDataHome}/pki/nssdb";

        List<string> primary = [];
        // Legacy ~/.pki/nssdb is shared with Chromium/Steam CEF; current Chromium still honors it when present.
        if (directoryExists(legacyPath) || !directoryExists(currentPath))
            primary.Add(legacyPath);
        if (directoryExists(currentPath) && !string.Equals(legacyPath, currentPath, StringComparison.Ordinal))
            primary.Add(currentPath);

        List<string> extra = [];
        var flatpakSteamRoot = $"{normalizedHome}/.var/app/{FlatpakSteamAppId}";
        if (directoryExists(flatpakSteamRoot))
            extra.Add($"{flatpakSteamRoot}/.pki/nssdb");

        foreach (var appId in FlatpakBrowserAppIds)
        {
            var browserNssDir = $"{normalizedHome}/.var/app/{appId}/.pki/nssdb";
            if (directoryExists(browserNssDir))
                extra.Add(browserNssDir);
        }

        return new(primary, extra);
    }

    internal static IReadOnlyList<(string Nickname, string TlsTrust)> ParseCertutilListEntries(string listing)
    {
        List<(string Nickname, string TlsTrust)> entries = [];
        foreach (var rawLine in listing.Split('\n'))
        {
            var entry = rawLine.TrimEnd('\r', ' ', '\t');
            if (entry.Length == 0)
                continue;

            var separator = entry.LastIndexOfAny([' ', '\t']);
            if (separator < 1)
                continue;

            var nickname = entry[..separator].TrimEnd();
            var trustColumn = entry[(separator + 1)..];
            // certutil trust attributes always contain two commas: SSL,S/MIME,JAR/XPI (e.g. C,, or CT,C,C).
            if (trustColumn.Count(static c => c == ',') < 2)
                continue;

            var tlsTrust = trustColumn.Split(',')[0];
            if (nickname.Length > 0 && !string.Equals(nickname, "Certificate Nickname", StringComparison.Ordinal))
                entries.Add((nickname, tlsTrust));
        }
        return entries;
    }

    internal static bool PemContainsCertificate(string pem, ReadOnlySpan<byte> expectedRawData)
    {
        if (string.IsNullOrWhiteSpace(pem))
            return false;

        var collection = new X509Certificate2Collection();
        try
        {
            collection.ImportFromPem(pem);
            foreach (var candidate in collection)
            {
                if (candidate.RawDataMemory.Span.SequenceEqual(expectedRawData))
                    return true;
            }
            return false;
        }
        catch (CryptographicException)
        {
            return false;
        }
        finally
        {
            foreach (var candidate in collection)
                candidate.Dispose();
        }
    }

    internal static bool? ExecuteInstallFlow(
        bool hasSystemStore,
        bool systemStoreWritable,
        bool isSteamOS,
        Func<bool> isSystemTrusted,
        Func<bool> isNssTrusted,
        Action recordNssInstallation,
        Func<int> runElevatedSystemInstall,
        Action installNss)
    {
        var allowsNssOnlyTrust = isSteamOS || !hasSystemStore || !systemStoreWritable;
        if (allowsNssOnlyTrust && isNssTrusted())
        {
            recordNssInstallation();
            return true;
        }

        var systemTrusted = isSystemTrusted();
        var elevationCanceled = false;

        if (!systemTrusted && hasSystemStore && systemStoreWritable)
        {
            var exitCode = runElevatedSystemInstall();
            if (exitCode == ElevationCanceledExitCode)
            {
                elevationCanceled = true;
                if (!allowsNssOnlyTrust)
                    return null;
            }
            else
            {
                systemTrusted = exitCode == 0 && isSystemTrusted();
            }
        }

        if (!systemTrusted && !allowsNssOnlyTrust)
            return false;

        if (!isNssTrusted())
            installNss();

        if (systemTrusted || isNssTrusted())
            return true;

        return elevationCanceled ? null : false;
    }
}
