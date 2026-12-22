using BD.SteamClient.Models;
using static BD.WTTS.GameList.Saves.GameSaveFileSystem;

namespace BD.WTTS.GameList.Saves;

public sealed partial record GameSaveEnvironment
{
    public OSPlatform Platform { get; init; }
    public string? UserProfile { get; init; }
    public string? ApplicationData { get; init; }
    public string? LocalApplicationData { get; init; }
    public string? LocalApplicationDataLow { get; init; }
    public string? MyDocuments { get; init; }
    public string? SavedGames { get; init; }
    public string? CommonDocuments { get; init; }
    public string? XdgDataHome { get; init; }
    public string? XdgConfigHome { get; init; }
    public string? SteamDirPath { get; init; }
    public long SteamId64 { get; init; }
    public uint SteamId32 { get; init; }

    public static GameSaveEnvironment FromSystem(string? steamDirPath, long steamId64 = 0, uint steamId32 = 0)
    {
        var windows = OperatingSystem.IsWindows();
        return new()
        {
            Platform = windows ? OSPlatform.Windows : OperatingSystem.IsMacOS() ? OSPlatform.OSX : OSPlatform.Linux,
            UserProfile = GetFolder(Environment.SpecialFolder.UserProfile),
            ApplicationData = GetFolder(Environment.SpecialFolder.ApplicationData),
            LocalApplicationData = GetFolder(Environment.SpecialFolder.LocalApplicationData),
            LocalApplicationDataLow = windows ? GetKnownFolder(new("A520A1A4-1780-4FF6-BD18-167343C5AF16")) : null,
            MyDocuments = GetFolder(Environment.SpecialFolder.MyDocuments),
            SavedGames = windows ? GetKnownFolder(new("4C5C32FF-BB9D-43B0-B5B4-2D72E54EAAA4")) : null,
            CommonDocuments = GetFolder(Environment.SpecialFolder.CommonDocuments),
            XdgDataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME"),
            XdgConfigHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME"),
            SteamDirPath = steamDirPath,
            SteamId64 = steamId64,
            SteamId32 = steamId32,
        };
    }

    static string GetFolder(Environment.SpecialFolder folder) =>
        Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);

    static string? GetKnownFolder(Guid id)
    {
        const uint dontVerify = 0x4000;
        var hr = SHGetKnownFolderPath(in id, dontVerify, IntPtr.Zero, out var path);
        try
        {
            return hr == 0 ? Marshal.PtrToStringUni(path) : null;
        }
        finally
        {
            Marshal.FreeCoTaskMem(path);
        }
    }

    [LibraryImport("shell32.dll")]
    private static partial int SHGetKnownFolderPath(in Guid id, uint flags, IntPtr token, out IntPtr path);
}

public sealed class GameSavePathResolver(GameSaveEnvironment environment)
{
    internal const uint ScreenshotStorageAppId = 760;

    DirectoryIndex? userdata;
    DirectoryIndex? screenshots;
    ScanDirectories? folders;
    List<CheckedRule>? checkedRules;

    // A scan-local snapshot can rule out absent app folders without probing every ancestor
    // for every uninstalled title. All present paths still go through the normal checks.
    internal static GameSavePathResolver ForScan(GameSaveEnvironment environment, int appCount, CancellationToken ct)
    {
        var resolver = new GameSavePathResolver(environment);
        if (appCount >= 128 && OperatingSystem.IsWindows())
            resolver.folders = new(ct);
        if (appCount >= 128 && environment.SteamId32 > 0 && !string.IsNullOrWhiteSpace(environment.SteamDirPath))
        {
            resolver.userdata = ReadIndex(environment.SteamDirPath, Path.Combine("userdata", Number(environment.SteamId32)), ct);
            resolver.screenshots = ReadIndex(environment.SteamDirPath, ScreenshotStorageRelativePath(environment.SteamId32), ct);
        }
        return resolver;
    }

    sealed record DirectoryIndex(string Root, HashSet<uint> Ids);

    // A large cloud library often has thousands of unrelated paths below the same
    // AppData or Documents directory. Only a complete, scan-local snapshot is evidence
    // of absence. Present entries, including files and links, always get the full check.
    sealed class ScanDirectories(CancellationToken ct)
    {
        readonly Dictionary<string, HashSet<string>?> children = new(StringComparer.Ordinal);
        readonly Dictionary<string, string> canonicalRoots = new(StringComparer.Ordinal);

        // A scan has a fixed set of Windows profile folders. Validate each root once.
        internal string GetCanonicalRoot(string path)
        {
            if (!canonicalRoots.TryGetValue(path, out var result))
                canonicalRoots[path] = result = CanonicalPath(path);
            return result;
        }

        internal bool IsMissing(string root, string directory)
        {
            if (directory.Length <= root.Length + 1 || root.Length < 3 || root[1] != ':')
                return false;
            var relative = directory.AsSpan(root.Length + 1);
            var separator = relative.IndexOfAny('/', '\\');
            var first = separator < 0 ? relative : relative[..separator];
            if (first.IsEmpty || first.Contains('~'))
                return false; // Possible short filename alias.

            if (!children.TryGetValue(root, out var names))
                children[root] = names = Read(root);
            return names != null && !names.GetAlternateLookup<ReadOnlySpan<char>>().Contains(first);
        }

        HashSet<string>? Read(string root)
        {
            try
            {
                var names = new HashSet<string>(PathComparer);
                if (CheckPath(root, directory: true, allowMissing: true))
                    foreach (var path in Directory.EnumerateFileSystemEntries(root))
                    {
                        ct.ThrowIfCancellationRequested();
                        if (names.Count >= 2048)
                            return null;
                        names.Add(Path.GetFileName(path));
                    }
                return names;
            }
            catch (Exception ex) when (IsFileError(ex))
            {
                return null;
            }
        }
    }

    static DirectoryIndex? ReadIndex(string steamDirectory, string relative, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            var root = ResolveRelative(CanonicalPath(steamDirectory), relative);
            var ids = new HashSet<uint>();
            if (CheckPath(root, directory: true, allowMissing: true))
            {
                // Include files and reparse points too. They must produce an error, not NotFound.
                foreach (var path in Directory.EnumerateFileSystemEntries(root))
                {
                    ct.ThrowIfCancellationRequested();
                    if (uint.TryParse(Path.GetFileName(path.AsSpan()), NumberStyles.None, CultureInfo.InvariantCulture, out var id))
                        ids.Add(id);
                }
            }
            return new(root, ids);
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            // A partial listing cannot be used to infer absence.
            return null;
        }
    }

    public IReadOnlyList<GameSaveLocationInfo> ResolveLocations(SteamApp app)
        => ResolveLocations(app, app.InstalledDir);

    internal IReadOnlyList<GameSaveLocationInfo> ResolveLocations(SteamApp app, string? installedDirectory)
    {
        GameSaveLocationInfo? remote = null;
        if (app.AppId != ScreenshotStorageAppId && !string.IsNullOrWhiteSpace(environment.SteamDirPath) && environment.SteamId32 > 0)
            remote = ResolveRemote(app.AppId);

        if (app.SaveFiles is not { Count: > 0 } rules)
            return remote == null ? [] : [remote];

        if (rules.Count == 1)
        {
            var only = ResolveRule(app, rules[0], installedDirectory, 0);
            if (remote == null)
                return [only];
            // The implicit remote rule already covers all descendants.
            if (remote.ResolvedDirectory != null && PathComparer.Equals(remote.ResolvedDirectory, only.ResolvedDirectory) &&
                PathComparer.Equals(remote.Pattern, only.Pattern))
                return [remote];
            return [remote, only];
        }

        var results = new List<GameSaveLocationInfo>(rules.Count + (remote == null ? 0 : 1));
        var directories = new Dictionary<string, Dictionary<string, int>>(PathComparer);
        if (remote != null)
            Add(remote);
        var index = 0;
        foreach (var rule in rules)
            Add(ResolveRule(app, rule, installedDirectory, index++));
        return results;

        void Add(GameSaveLocationInfo location)
        {
            if (location.ResolvedDirectory is not { } directory)
            {
                results.Add(location);
                return;
            }

            if (!directories.TryGetValue(directory, out var rulesAtDirectory))
            {
                rulesAtDirectory = new(PathComparer);
                directories.Add(directory, rulesAtDirectory);
            }
            if (rulesAtDirectory.TryGetValue(location.Pattern, out var existingIndex))
            {
                if (location.Recursive && !results[existingIndex].Recursive)
                    results[existingIndex] = location;
                return;
            }
            rulesAtDirectory.Add(location.Pattern, results.Count);
            results.Add(location);
        }
    }

    // Avoid allocating a full location, a second copy and an ID just to discover that a
    // directory is absent. The same validation produces full details for every other case.
    readonly record struct CheckedRule(int Index, string? RootName, string? RawPath, string Pattern, bool Recursive,
        string? ResolvedDirectory = null, GameSaveLocationStatus Status = GameSaveLocationStatus.Unresolved,
        string? ErrorMessage = null, (string Root, string Relative)? Source = null)
    {
        internal GameSaveLocationInfo ToLocation(uint appId, bool remote = false) =>
            new(remote ? $"{appId}:remote" : $"{appId}:ufs:{Index}", appId,
                remote ? GameSaveLocationKind.SteamUserdataRemote : GameSaveLocationKind.UfsRule,
                RootName, RawPath, Pattern, Recursive, ResolvedDirectory, Status, ErrorMessage: ErrorMessage);
    }

    internal GameSaveEntry? TryCreateMissingEntry(SteamApp app, bool installed, string? installedDirectory,
        IReadOnlyList<GameSaveBackupSummary> backups, out IReadOnlyList<GameSaveLocationInfo>? checkedLocations)
    {
        checkedLocations = null;
        if (userdata == null || screenshots == null || app.AppId == ScreenshotStorageAppId ||
            app.SaveFiles is { Count: > 16 } || userdata.Ids.Contains(app.AppId) || screenshots.Ids.Contains(app.AppId))
            return null;

        MissingCloudRule? missing = null;
        if (app.SaveFiles is { Count: > 0 } rules)
        {
            // A resolver belongs to one sequential scan. Reuse a bounded scratch list rather
            // than allocating a nested dictionary for every game. Larger rule sets take the
            // normal indexed path. Keep the first position but prefer a recursive duplicate.
            var results = checkedRules ??= new();
            results.Clear();
            string? remote = null;
            for (var index = 0; index < rules.Count; index++)
            {
                var location = CheckRule(app.AppId, rules[index], installedDirectory, index);
                if (location.ResolvedDirectory is { } directory)
                {
                    if (location.Pattern == "*" && PathComparer.Equals(directory,
                        remote ??= Path.Combine(userdata.Root, Number(app.AppId), "remote")))
                        continue;

                    var prior = 0;
                    while (prior < results.Count &&
                        (!PathComparer.Equals(results[prior].ResolvedDirectory, directory) ||
                         !PathComparer.Equals(results[prior].Pattern, location.Pattern)))
                        prior++;
                    if (prior < results.Count)
                    {
                        if (location.Recursive && !results[prior].Recursive)
                            results[prior] = location;
                        continue;
                    }
                }
                results.Add(location);
            }

            for (var i = results.Count - 1; i >= 0; i--)
            {
                var location = results[i];
                if (location.Source is not { } source || location.Status != GameSaveLocationStatus.NotFound)
                {
                    // Preserve diagnostics and present folders without repeating any I/O.
                    var locations = new GameSaveLocationInfo[results.Count + 1];
                    locations[0] = MissingRemote(userdata.Root, app.AppId);
                    for (var j = 0; j < results.Count; j++)
                        locations[j + 1] = results[j].ToLocation(app.AppId);
                    checkedLocations = locations;
                    return null;
                }
                missing = new(source.Root, source.Relative, location.RootName, location.RawPath,
                    location.Pattern, location.Recursive, location.Index, missing);
            }
        }
        return new(app, installed, backups, environment, userdata.Root, screenshots.Root) { MissingRule = missing };
    }

    internal static GameSaveLocationInfo MissingRemote(string root, uint appId) =>
        new($"{appId}:remote", appId, GameSaveLocationKind.SteamUserdataRemote, "SteamUserData", null, "*", true,
            Path.Combine(root, Number(appId), "remote"), GameSaveLocationStatus.NotFound);

    internal static GameScreenshotInfo MissingScreenshots(string root, uint appId) =>
        new(Path.Combine(root, Number(appId), "screenshots"), GameSaveLocationStatus.NotFound, 0, 0, null, []);

    GameSaveLocationInfo ResolveRemote(uint appId)
    {
        if (userdata != null && !userdata.Ids.Contains(appId))
            return MissingRemote(userdata.Root, appId);

        var remote = new CheckedRule(0, "SteamUserData", null, "*", true);
        return Resolve(remote, appId, "STEAMUSERDATA", null, "").ToLocation(appId, remote: true);
    }

    internal GameScreenshotInfo? ResolveScreenshots(uint appId)
    {
        if (environment.SteamId32 == 0 || string.IsNullOrWhiteSpace(environment.SteamDirPath))
            return null;

        if (screenshots != null && !screenshots.Ids.Contains(appId))
            return MissingScreenshots(screenshots.Root, appId);

        string? directory = null;
        try
        {
            var relative = Path.Combine(ScreenshotStorageRelativePath(environment.SteamId32), Number(appId), "screenshots");
            directory = ResolveRelative(CanonicalPath(environment.SteamDirPath), relative);
            var status = CheckPath(directory, directory: true, allowMissing: true)
                ? GameSaveLocationStatus.Empty : GameSaveLocationStatus.NotFound;
            return new(directory, status, 0, 0, null, []);
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            var status = directory == null ? GameSaveLocationStatus.Unresolved : GameSaveLocationStatus.AccessDenied;
            return new(directory ?? "", status, 0, 0, null, [], ex.Message);
        }
    }

    internal static string ScreenshotStorageRelativePath(uint steamId32) =>
        Path.Combine("userdata", Number(steamId32), Number(ScreenshotStorageAppId), "remote");

    public GameSaveLocationInfo ResolveRule(SteamApp app, SteamAppSaveFile rule, int index = 0)
        => ResolveRule(app, rule, app.InstalledDir, index);

    GameSaveLocationInfo ResolveRule(SteamApp app, SteamAppSaveFile rule, string? installedDirectory, int index)
        => CheckRule(app.AppId, rule, installedDirectory, index).ToLocation(app.AppId);

    CheckedRule CheckRule(uint appId, SteamAppSaveFile rule, string? installedDirectory, int index)
    {
        var location = new CheckedRule(index, rule.Root, rule.Path,
            string.IsNullOrWhiteSpace(rule.Pattern) ? "*" : rule.Pattern, rule.Recursive);
        try
        {
            if (!MatchesPlatform(rule.Platforms))
                return location with { ErrorMessage = "This Steam save rule is for another platform." };

            var root = rule.Root?.ToUpperInvariant();
            var relative = ExpandTokens(rule.Path ?? "");
            var pattern = ExpandTokens(location.Pattern);
            if (pattern != location.Pattern)
                location = location with { Pattern = pattern };
            if (root is "STEAMUSERDATA" or "STEAMCLOUDDOCUMENTS")
            {
                relative = RemoveLeadingComponent(relative, Number(appId));
                relative = RemoveLeadingComponent(relative, "remote");
            }
            return Resolve(location, appId, root, installedDirectory, relative);
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            return location with { ErrorMessage = ex.Message };
        }
    }

    CheckedRule Resolve(CheckedRule location, uint appId, string? rootName, string? installedDirectory, string relative)
    {
        string? directory = null;
        try
        {
            var root = GetRoot(rootName, appId, installedDirectory);
            if (string.IsNullOrWhiteSpace(root))
                return location with { ErrorMessage = "The Steam save root is unavailable on this platform or account." };
            if (!IsValidPattern(location.Pattern))
                return location with { ErrorMessage = "The Steam save pattern must be a filename pattern." };
            var commonRoot = rootName is "WINAPPDATALOCAL" or "WINAPPDATALOCALLOW" or "WINAPPDATAROAMING"
                or "WINMYDOCUMENTS" or "WINSAVEDGAMES";
            root = commonRoot && folders != null ? folders.GetCanonicalRoot(root) : CanonicalPath(root);
            directory = ResolveRelative(root, relative, allowParents: true, allowRoot: true);
            var absent = commonRoot && folders?.IsMissing(root, directory) == true;
            var exists = !absent && CheckPath(directory, directory: true, allowMissing: true);
            return location with
            {
                ResolvedDirectory = directory,
                Source = exists ? null : (root, relative),
                Status = exists ? GameSaveLocationStatus.Empty : GameSaveLocationStatus.NotFound,
            };
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            return location with
            {
                ResolvedDirectory = directory,
                Status = directory != null ? GameSaveLocationStatus.AccessDenied : GameSaveLocationStatus.Unresolved,
                ErrorMessage = ex.Message,
            };
        }
    }

    string? GetRoot(string? root, uint appId, string? installedDirectory) => root switch
    {
        "GAMEINSTALL" => installedDirectory,
        "STEAMINSTALL" => environment.SteamDirPath,
        "STEAMUSERDATA" or "STEAMCLOUDDOCUMENTS" => ResolveUserdataRoot(appId),
        _ when environment.Platform == OSPlatform.Windows => root switch
        {
            "WINAPPDATAROAMING" => environment.ApplicationData,
            "WINAPPDATALOCAL" => environment.LocalApplicationData,
            "WINAPPDATALOCALLOW" => environment.LocalApplicationDataLow ?? Home("AppData", "LocalLow"),
            "WINMYDOCUMENTS" => environment.MyDocuments,
            "WINSAVEDGAMES" => environment.SavedGames ?? Home("Saved Games"),
            "WINPUBLICDOCUMENTS" or "PUBLICDOCUMENTS" => environment.CommonDocuments,
            _ => null,
        },
        _ when environment.Platform == OSPlatform.Linux => root switch
        {
            "LINUXHOME" => environment.UserProfile,
            "LINUXXDGDATAHOME" => XdgRoot(environment.XdgDataHome) ?? Home(".local", "share"),
            "LINUXXDGCONFIGHOME" => XdgRoot(environment.XdgConfigHome) ?? Home(".config"),
            _ => null,
        },
        _ when environment.Platform == OSPlatform.OSX => root switch
        {
            "MACHOME" => environment.UserProfile,
            "MACAPPSUPPORT" => Home("Library", "Application Support"),
            "MACDOCUMENTS" => Home("Documents"),
            _ => null,
        },
        _ => null,
    };

    string? Home(params string[] parts) => string.IsNullOrWhiteSpace(environment.UserProfile)
        ? null
        : Path.Combine(environment.UserProfile, Path.Combine(parts));

    static string? XdgRoot(string? value) => value != null && Path.IsPathFullyQualified(value) ? value : null;

    string? ResolveUserdataRoot(uint appId) =>
        string.IsNullOrWhiteSpace(environment.SteamDirPath) || environment.SteamId32 == 0
            ? null
            : Path.Combine(CanonicalPath(environment.SteamDirPath), "userdata", Number(environment.SteamId32), Number(appId), "remote");

    string ExpandTokens(string value)
    {
        value = ReplaceToken(value, "{64BitSteamID}", environment.SteamId64);
        value = ReplaceToken(value, "{Steam3AccountID}", environment.SteamId32);
        return ReplaceToken(value, "{SteamID}", environment.SteamId64);
    }

    static string ReplaceToken(string value, string token, long id)
    {
        if (!value.Contains(token, StringComparison.OrdinalIgnoreCase))
            return value;
        if (id <= 0)
            throw new IOException($"No Steam account is available for {token}.");
        return value.Replace(token, id.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
    }

    static string RemoveLeadingComponent(string path, string component)
    {
        var separator = path.IndexOfAny(['/', '\\']);
        return path.AsSpan(0, separator < 0 ? path.Length : separator).Equals(component, StringComparison.OrdinalIgnoreCase)
            ? separator < 0 ? "" : path[(separator + 1)..]
            : path;
    }

    bool MatchesPlatform(string? platforms)
    {
        if (string.IsNullOrWhiteSpace(platforms))
            return true;
        var platform = environment.Platform == OSPlatform.OSX ? "macos" : environment.Platform.ToString();
        return platforms.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Any(value => string.Equals(value, platform, StringComparison.OrdinalIgnoreCase) ||
                (environment.Platform == OSPlatform.OSX && string.Equals(value, "osx", StringComparison.OrdinalIgnoreCase)));
    }

    internal static string Number(uint value) => value.ToString(CultureInfo.InvariantCulture);
}
