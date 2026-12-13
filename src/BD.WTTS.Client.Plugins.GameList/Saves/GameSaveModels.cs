using BD.SteamClient.Models;

namespace BD.WTTS.GameList.Saves;

public enum GameSaveLocationKind
{
    UfsRule,
    SteamUserdataRemote,
}

public enum GameSaveLocationStatus
{
    Found,
    Empty,
    NotFound,
    Unresolved,
    AccessDenied,
}

public sealed record GameSaveLocationInfo(
    string Id,
    uint AppId,
    GameSaveLocationKind Kind,
    string? RootName,
    string? RawPath,
    string Pattern,
    bool Recursive,
    string? ResolvedDirectory,
    GameSaveLocationStatus Status = GameSaveLocationStatus.Unresolved,
    long TotalBytes = 0,
    int FileCount = 0,
    DateTime? LastModifiedUtc = null,
    string? ErrorMessage = null)
{
    public IReadOnlyList<GameSaveFileItem> Files { get; init; } = [];
}

public sealed record GameSaveFileItem(string Name, string RelativePath, string FullPath, long SizeBytes, DateTime LastWriteUtc);

// A missing rule needs only its immutable input and the validated root.
// Retain the expanded account tokens from this scan, never the mutable Steam rule.
internal sealed record MissingCloudRule(string Root, string Relative, string? RootName, string? RawPath,
    string Pattern, bool Recursive, int Index, MissingCloudRule? Next)
{
    internal GameSaveLocationInfo GetLocation(uint appId) =>
        new($"{appId}:ufs:{Index}", appId, GameSaveLocationKind.UfsRule, RootName, RawPath, Pattern, Recursive,
            GameSaveFileSystem.ResolveRelative(Root, Relative, allowParents: true, allowRoot: true), GameSaveLocationStatus.NotFound);
}

internal readonly record struct GameSaveIdentity(SteamApp App, uint AppId, string Name, MissingCloudRule? Rule);

public sealed record GameScreenshotInfo(
    string DirectoryPath,
    GameSaveLocationStatus Status,
    long TotalBytes,
    int ScreenshotCount,
    DateTime? LastModifiedUtc,
    IReadOnlyList<GameSaveFileItem> Files,
    string? ErrorMessage = null);

public sealed record GameSaveEntry(
    SteamApp App,
    uint AppId,
    string Name,
    bool IsInstalled,
    IReadOnlyList<GameSaveLocationInfo> Locations,
    long TotalBytes,
    int TotalFileCount,
    DateTime? LastModifiedUtc,
    bool HasLocalSaves,
    bool HasUserdataRemote,
    IReadOnlyList<GameSaveBackupSummary> Backups)
{
    // Keep only the shared, validated account roots and any missing cloud rules.
    // Reconstruct details on demand from this scan's snapshot without touching the disk.
    readonly string? missingUserdataRoot;
    readonly string? missingScreenshotRoot;
    readonly IReadOnlyList<GameSaveLocationInfo> locations = Locations;
    readonly GameScreenshotInfo? screenshots;

    internal GameSaveEntry(SteamApp app, bool installed, IReadOnlyList<GameSaveBackupSummary> backups,
        GameSaveEnvironment environment, string userdataRoot, string screenshotRoot)
        : this(app, app.AppId, app.DisplayName, installed, [], 0, 0, null, false, false, backups)
    {
        SteamId32 = environment.SteamId32;
        SteamId64 = environment.SteamId64;
        missingUserdataRoot = userdataRoot;
        missingScreenshotRoot = screenshotRoot;
    }

    internal bool HasMissingPaths => missingUserdataRoot != null && missingScreenshotRoot != null;
    internal MissingCloudRule? MissingRule { get; init; }
    internal GameSaveIdentity Identity => new(App, AppId, Name, MissingRule);
    internal DateTime? LastScreenshotUtc => screenshots?.LastModifiedUtc;

    public IReadOnlyList<GameSaveLocationInfo> Locations
    {
        get
        {
            if (missingUserdataRoot == null)
                return locations;
            var remote = GameSavePathResolver.MissingRemote(missingUserdataRoot, AppId);
            if (MissingRule == null)
                return [remote];
            var count = 1;
            for (var rule = MissingRule; rule != null; rule = rule.Next)
                count++;
            var result = new GameSaveLocationInfo[count];
            result[0] = remote;
            var index = 1;
            for (var rule = MissingRule; rule != null; rule = rule.Next)
                result[index++] = rule.GetLocation(AppId);
            return result;
        }
        init
        {
            locations = value;
            missingUserdataRoot = null;
            MissingRule = null;
        }
    }

    public uint SteamId32 { get; init; }
    public long SteamId64 { get; init; }
    public GameScreenshotInfo? Screenshots
    {
        get => missingScreenshotRoot == null ? screenshots : GameSavePathResolver.MissingScreenshots(missingScreenshotRoot, AppId);
        init
        {
            screenshots = value;
            missingScreenshotRoot = null;
        }
    }

    /// <summary>
    /// Bytes in top-level .jpg, .jpeg, .png, .bmp, and .webp images plus all files under thumbnails.
    /// Only the top-level images are included in <see cref="ScreenshotCount"/>.
    /// </summary>
    public long ScreenshotBytes => screenshots?.TotalBytes ?? 0;

    public int ScreenshotCount => screenshots?.ScreenshotCount ?? 0;
    public bool HasScreenshots => ScreenshotCount > 0 || ScreenshotBytes > 0;
    public long TotalOccupiedBytes => TotalBytes + ScreenshotBytes;
}

public sealed class GameSaveBackupManifest
{
    [System.Text.Json.Serialization.JsonRequired]
    public int Version { get; init; } = 1;
    public string BackupId { get; init; } = "";
    public uint AppId { get; init; }
    public string GameName { get; init; } = "";
    public uint SteamId32 { get; init; }
    public long SteamId64 { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public string? Note { get; init; }
    public bool IsAutoPreRestore { get; init; }
    public long TotalBytes { get; init; }
    public int FileCount { get; init; }
    public IReadOnlyList<GameSaveBackupLocationEntry> Locations { get; init; } = [];
}

public sealed record GameSaveBackupLocationEntry(
    int Index,
    GameSaveLocationKind Kind,
    string? RootName,
    string OriginalDirectory,
    string Pattern,
    bool Recursive,
    string RelativeArchiveDir,
    IReadOnlyList<GameSaveBackupFileEntry> Files);

public sealed record GameSaveBackupFileEntry(string RelativePath, long SizeBytes, DateTime LastWriteUtc);

public sealed record GameSaveBackupSummary(
    string BackupId,
    string SnapshotDirectory,
    uint AppId,
    string GameName,
    DateTime CreatedAtUtc,
    string? Note,
    bool IsAutoPreRestore,
    long TotalBytes,
    int FileCount,
    int LocationCount);

public sealed record GameSaveRestoreOptions(bool CreatePreRestoreBackup = true, string? PreRestoreBackupRoot = null);

public sealed record GameSaveOperationResult(
    bool Success,
    int FilesProcessed = 0,
    long BytesProcessed = 0,
    string? TargetPath = null,
    string? AutoBackupPath = null,
    string? ErrorMessage = null)
{
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

public sealed record GameSaveAccountInfo(long SteamId64, uint SteamId32, string DisplayName, string UserdataPath, bool IsCurrent);

public sealed record GameSaveScanProgress(int ProcessedGames, int TotalGames, string? CurrentGameName);

public enum GameSaveScanPhase
{
    Installed,
    Uninstalled,
    Completed,
}

public sealed record GameSavePhasedScanProgress(
    GameSaveScanPhase Phase, int ProcessedInPhase, int TotalInPhase, string? CurrentGameName, int TotalDiscoveredGamesCount)
{
    public int InstalledGamesWithDataCount { get; init; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(GameSaveBackupManifest))]
[JsonSerializable(typeof(GameSaveSettings))]
internal sealed partial class GameSaveJsonContext : JsonSerializerContext;
