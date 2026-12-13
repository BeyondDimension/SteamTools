using System.ComponentModel;
using BD.SteamClient.Models;
using BD.WTTS.GameList.Saves;
using static BD.WTTS.UI.ViewModels.GameSavesPageViewModel;

namespace BD.WTTS.UI.ViewModels;

public sealed class GameSaveGameItemViewModel : INotifyPropertyChanged, INotifyPropertyChanging
{
    GameSaveEntry data;
    GameSaveIdentity identity;
    bool isSelected;
    bool isExpanded;
    Details? details;

    public event PropertyChangedEventHandler? PropertyChanged;
    public event PropertyChangingEventHandler? PropertyChanging;

    void RaisePropertyChanged(string name) => PropertyChanged?.Invoke(this, new(name));

    internal GameSaveGameItemViewModel(GameSavesPageViewModel page, GameSaveIdentity identity, GameSaveEntry data)
    {
        Page = page;
        this.identity = identity;
        this.data = data;
    }

    // Rows with no files can share one scan's empty statistics and account roots.
    // Only details and file operations require a record containing this game's own ID.
    internal GameSaveEntry Entry
    {
        get
        {
            if (data.AppId != AppId || !ReferenceEquals(data.App, App) || data.Name != Name ||
                !ReferenceEquals(data.MissingRule, identity.Rule))
                data = data with { App = App, AppId = AppId, Name = Name, MissingRule = identity.Rule };
            return data;
        }
    }

    public GameSavesPageViewModel Page { get; }
    public SteamApp App => identity.App;
    public string Name => identity.Name;
    internal uint AppId => identity.AppId;
    public bool IsInstalled => data.IsInstalled;
    public bool HasLocalSaves => data.HasLocalSaves;
    public bool HasScreenshots => data.HasScreenshots;
    public bool HasOpenableFolder => !data.HasMissingPaths &&
        (ScreenshotPath != null || data.Locations.Any(GameSaveLocationItemViewModel.CanOpenLocation));
    public string? ScreenshotPath => !data.HasMissingPaths && data.Screenshots is { Status: GameSaveLocationStatus.Found or GameSaveLocationStatus.Empty } screenshots
        ? screenshots.DirectoryPath : null;
    public bool HasScreenshotFolder => ScreenshotPath != null && HasScreenshots;
    public string InstallStatus => IsInstalled ? Strings.GameList_Saves_Installed : Strings.GameList_Saves_NotInstalled;
    internal long SaveBytes => data.TotalBytes;
    internal long ScreenshotBytes => data.ScreenshotBytes;
    internal long TotalOccupiedBytes => data.TotalOccupiedBytes;
    public string SavesSizeDisplay => FormatSize(SaveBytes);
    public string ScreenshotsSizeDisplay => FormatSize(ScreenshotBytes);
    public string TotalOccupiedSizeDisplay => FormatSize(TotalOccupiedBytes);
    public int SaveFileCount => data.TotalFileCount;
    public int ScreenshotCount => data.ScreenshotCount;
    public string SavesStatistics => string.Format(Strings.GameList_Saves_SizeAndFiles, SavesSizeDisplay, SaveFileCount);
    public string Metadata => string.Format(Strings.GameList_Saves_CardMetadata, AppId,
        SavesSizeDisplay, ScreenshotsSizeDisplay, ScreenshotCount);
    internal DateTime? LastModifiedUtc
    {
        get
        {
            var saves = data.LastModifiedUtc;
            var screenshots = data.LastScreenshotUtc;
            return Nullable.Compare(saves, screenshots) >= 0 ? saves : screenshots;
        }
    }

    // Expanding all changes the flags on every matching game. Only a realized template
    // reads these properties, so do not construct a file tree for each off-screen game.
    Details? CurrentDetails => details ?? (isExpanded ? details = new(this) : null);
    public IReadOnlyList<GameSaveLocationItemViewModel> Locations => CurrentDetails?.Locations ?? [];
    public bool HasLocations => Locations.Count > 0;
    public GameSaveScreenshotItemViewModel? ScreenshotTree => CurrentDetails?.ScreenshotTree;
    public IReadOnlyList<GameSaveBackupItemViewModel> Backups => CurrentDetails?.Backups ?? [];
    public int BackupCount => data.Backups.Count;
    internal long BackupBytes => BackupCount == 0 ? 0 : data.Backups.Sum(backup => backup.TotalBytes);
    public bool HasBackups => BackupCount > 0;
    public string BackupBadge => string.Format(Strings.GameList_Saves_BackupBadge, BackupCount);
    public string BackupCountDisplay => string.Format(Strings.GameList_Saves_SnapshotCount, BackupCount);

    public bool IsSelected
    {
        get => isSelected;
        set
        {
            var valid = value && HasLocalSaves;
            if (isSelected == valid)
                return;

            PropertyChanging?.Invoke(this, new(nameof(IsSelected)));
            isSelected = valid;
            Page.SelectionChanged(this);
            this.RaisePropertyChanged(nameof(IsSelected));
        }
    }

    public bool IsExpanded
    {
        get => isExpanded;
        set
        {
            if (isExpanded == value)
                return;

            PropertyChanging?.Invoke(this, new(nameof(IsExpanded)));
            isExpanded = value;
            if (value && details == null)
                NotifyDetails();
            this.RaisePropertyChanged(nameof(IsExpanded));
            this.RaisePropertyChanged(nameof(ExpansionLabel));
            this.RaisePropertyChanged(nameof(ExpandedDetails));
        }
    }

    public string ExpansionLabel => IsExpanded ? Strings.GameList_Saves_Collapse : Strings.GameList_Saves_Expand;
    public GameSaveGameItemViewModel? ExpandedDetails => IsExpanded ? this : null;

    sealed class Details(GameSaveGameItemViewModel game)
    {
        internal GameSaveLocationItemViewModel[] Locations { get; } =
            game.Entry.Locations.Select(static location => new GameSaveLocationItemViewModel(location)).ToArray();
        internal GameSaveScreenshotItemViewModel ScreenshotTree { get; } = new(game.Entry.Screenshots);
        internal GameSaveBackupItemViewModel[] Backups { get; set; } = game.CreateBackups();
    }

    GameSaveBackupItemViewModel[] CreateBackups() => BackupCount == 0 ? [] :
        data.Backups.Select(backup => new GameSaveBackupItemViewModel(this, backup)).ToArray();

    void NotifyDetails()
    {
        this.RaisePropertyChanged(nameof(Locations));
        this.RaisePropertyChanged(nameof(HasLocations));
        this.RaisePropertyChanged(nameof(ScreenshotTree));
        this.RaisePropertyChanged(nameof(Backups));
    }

    internal void UpdateEntry(GameSaveEntry entry, GameSaveEntry? emptyTemplate = null)
    {
        var unchanged = details == null && !HasLocalSaves && !HasScreenshots && !HasBackups &&
            !entry.HasLocalSaves && !entry.HasScreenshots && entry.Backups.Count == 0 &&
            ReferenceEquals(App, entry.App) && Name == entry.Name && IsInstalled == entry.IsInstalled &&
            (data.HasMissingPaths && entry.HasMissingPaths ||
                !data.HasMissingPaths && !entry.HasMissingPaths &&
                data.Screenshots == entry.Screenshots && data.Locations.SequenceEqual(entry.Locations));
        identity = entry.Identity;
        data = emptyTemplate ?? entry;
        if (unchanged)
            return;

        if (details != null)
        {
            details = null;
            NotifyDetails();
        }

        this.RaisePropertyChanged(nameof(App));
        this.RaisePropertyChanged(nameof(Name));
        this.RaisePropertyChanged(nameof(IsInstalled));
        this.RaisePropertyChanged(nameof(HasLocalSaves));
        this.RaisePropertyChanged(nameof(HasScreenshots));
        this.RaisePropertyChanged(nameof(HasOpenableFolder));
        this.RaisePropertyChanged(nameof(HasScreenshotFolder));
        this.RaisePropertyChanged(nameof(InstallStatus));
        this.RaisePropertyChanged(nameof(Metadata));
        this.RaisePropertyChanged(nameof(SavesStatistics));
        this.RaisePropertyChanged(nameof(TotalOccupiedSizeDisplay));
        NotifyBackupMetrics();
        if (!HasLocalSaves)
            IsSelected = false;
    }

    internal void SetBackups(IReadOnlyList<GameSaveBackupSummary> backups)
    {
        if (backups.Count == 0 && BackupCount == 0)
            return;
        data = Entry with { Backups = backups };
        if (details != null)
        {
            details.Backups = CreateBackups();
            this.RaisePropertyChanged(nameof(Backups));
        }
        NotifyBackupMetrics();
    }

    void NotifyBackupMetrics()
    {
        this.RaisePropertyChanged(nameof(HasBackups));
        this.RaisePropertyChanged(nameof(BackupBadge));
        this.RaisePropertyChanged(nameof(BackupCountDisplay));
    }
}

public sealed class GameSaveLocationItemViewModel(GameSaveLocationInfo location)
{
    internal GameSaveLocationInfo Location { get; } = location;
    public string? Path => Location.ResolvedDirectory;
    public bool HasPath => !string.IsNullOrEmpty(Path);
    public bool CanOpen => CanOpenLocation(Location);
    internal bool CanRestore => CanOpen || (HasPath && Location.Status == GameSaveLocationStatus.NotFound);
    public string PathDisplay => Path ?? Strings.GameList_Saves_PathUnresolved;
    public string Source => Location.Kind == GameSaveLocationKind.UfsRule
        ? Strings.GameList_Saves_SourceRule : Strings.GameList_Saves_SourceCloud;
    public string Statistics => Location.Status switch
    {
        GameSaveLocationStatus.Found => string.Format(Strings.GameList_Saves_SizeAndFiles, FormatSize(Location.TotalBytes), Location.FileCount),
        GameSaveLocationStatus.Empty => Strings.GameList_Saves_LocationEmpty,
        GameSaveLocationStatus.NotFound => Strings.GameList_Saves_LocationMissing,
        GameSaveLocationStatus.AccessDenied => Strings.GameList_Saves_LocationDenied,
        _ => Strings.GameList_Saves_LocationUnresolved,
    };
    public GameSaveFileTreeViewModel Tree { get; } = new(location.Files.Count > 0, false, () => GameSaveTreeBuilder.Build(location));

    internal static bool CanOpenLocation(GameSaveLocationInfo location) =>
        !string.IsNullOrEmpty(location.ResolvedDirectory) && location.Status is GameSaveLocationStatus.Found or GameSaveLocationStatus.Empty;
}

public sealed class GameSaveScreenshotItemViewModel(GameScreenshotInfo? screenshots)
{
    public string? Path => screenshots?.DirectoryPath;
    public bool CanOpen => screenshots?.Status is GameSaveLocationStatus.Found or GameSaveLocationStatus.Empty;
    public string Statistics => string.Format(Strings.GameList_Saves_ScreenshotSizeAndCount,
        FormatSize(screenshots?.TotalBytes ?? 0), screenshots?.ScreenshotCount ?? 0);
    public GameSaveFileTreeViewModel Tree { get; } = new(screenshots is { Files.Count: > 0 }, true, () => (screenshots?.Files ?? [])
        .OrderBy(file => file.Name, StringComparer.OrdinalIgnoreCase)
        .Select(file => new GameSaveTreeNode(file.Name, file.FullPath, file.RelativePath,
            false, file.SizeBytes, 1, file.LastWriteUtc, [])).ToArray());
}

public sealed class GameSaveBackupItemViewModel(GameSaveGameItemViewModel game, GameSaveBackupSummary summary)
{
    public GameSaveGameItemViewModel Game { get; } = game;
    internal GameSaveBackupSummary Summary { get; } = summary;
    public string Timestamp => FormatDate(Summary.CreatedAtUtc);
    public string Statistics => string.Format(Strings.GameList_Saves_SizeAndFiles, FormatSize(Summary.TotalBytes), Summary.FileCount);
    public string? Note => Summary.Note;
    public bool HasNote => !string.IsNullOrWhiteSpace(Note);
    public bool IsAutoPreRestore => Summary.IsAutoPreRestore;
}
