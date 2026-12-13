using System.Buffers;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Threading;
using BD.SteamClient.Models;
using BD.SteamClient.Services;
using BD.WTTS.GameList.Saves;
using BD.WTTS.Services;

namespace BD.WTTS.UI.ViewModels;

public sealed partial class GameSavesPageViewModel : ViewModelBase
{
    readonly GameSaveScanner scanner;
    readonly GameSaveBackupService backups;
    readonly GameSaveSettingsStore settingsStore;
    Dictionary<uint, GameSaveGameItemViewModel> games = [];
    EmptyGames emptyGames = new();
    List<GameSaveGameItemViewModel>? beforeSearch;
    int KnownGameCount => games.Count + emptyGames.Count;
    WeakReference<InactiveLibrary>? inactiveLibrary;
    Dictionary<uint, (bool Selected, bool Expanded)>? savedChoices;
    bool releaseAfterMutation;
    readonly SaveRows filteredGames = [];
    GameSaveSettings settings;
    IReadOnlyList<GameSaveAccountInfo> accounts = [];
    GameSaveAccountInfo? selectedAccount;
    GameSaveAccountInfo? scannedAccount;
    ILookup<uint, GameSaveBackupSummary>? refreshedBackups;
    ScanSession? scan;
    CancellationTokenSource? accountRefresh;
    string? steamRootPath;
    string searchText = "";
    string filterText = "";
    int filterIndex;
    int sortIndex;
    int selectedCount;
    int progressValue;
    int progressMaximum;
    int gamesWithDataCount;
    int installedGamesWithDataCount;
    bool settingsLoaded;
    bool hasScanned;
    bool rescanAfterMutation;
    bool updateInProgress;
    bool isScanningInstalled;
    bool isScanningBackground;
    bool isMutating;

    public GameSavesPageViewModel()
        : this(Ioc.Get<GameSaveScanner>(), Ioc.Get<GameSaveBackupService>(), Ioc.Get<GameSaveSettingsStore>())
    {
    }

    internal GameSavesPageViewModel(GameSaveScanner scanner, GameSaveBackupService backups, GameSaveSettingsStore settingsStore)
    {
        this.scanner = scanner;
        this.backups = backups;
        this.settingsStore = settingsStore;
        settings = new(settingsStore.DefaultBackupRootPath);
        FilteredGames = new(filteredGames);
    }

    public ReadOnlyObservableCollection<GameSaveGameItemViewModel> FilteredGames { get; }
    public IReadOnlyList<GameSaveAccountInfo> Accounts => accounts;
    public bool HasAccounts => accounts.Count > 0;
    public bool CanRefreshAccounts => !IsScanningInstalled && !IsMutating && accountRefresh == null;
    public bool IsScanningInstalled => isScanningInstalled;
    public bool IsScanningBackground => isScanningBackground;
    public bool IsScanning => IsScanningInstalled || IsScanningBackground;
    public bool IsMutating => isMutating;
    public bool CanMutate => !IsScanningInstalled && !IsMutating && accountRefresh == null;
    public bool CanBatch => CanMutate && HasSelectedGames;
    public bool HasSelectedGames => selectedCount > 0;
    public bool CanSelectAll => CanMutate && GamesWithSavesCount > selectedCount;
    public string SelectedGamesDisplay => string.Format(Strings.GameList_Saves_SelectedGames, selectedCount);
    public bool ShowEmptyState => !IsScanning && filteredGames.Count == 0;
    public string EmptyTitle => KnownGameCount == 0 ? Strings.GameList_Saves_EmptyGames : Strings.GameList_Saves_EmptyFilter;
    public string EmptyHint => KnownGameCount == 0 ? Strings.GameList_Saves_EmptyGamesHint : Strings.GameList_Saves_EmptyFilterHint;

    public long TotalSavesBytes { get; private set; }
    public long TotalScreenshotsBytes { get; private set; }
    public long TotalBackupsBytes { get; private set; }
    public int GamesWithSavesCount { get; private set; }
    public int GamesWithScreenshotsCount { get; private set; }
    public int TotalDiscoveredGamesCount { get; private set; }
    public int GamesWithDataCount => IsScanningInstalled ? installedGamesWithDataCount : gamesWithDataCount;
    public long TotalSaveFilesCount { get; private set; }
    public long TotalScreenshotsCount { get; private set; }
    public long TotalBackupsCount { get; private set; }
    public string TotalSavesSizeDisplay => FormatSize(TotalSavesBytes);
    public string TotalScreenshotsSizeDisplay => FormatSize(TotalScreenshotsBytes);
    public string TotalBackupsSizeDisplay => FormatSize(TotalBackupsBytes);
    public string TotalTrackedSizeDisplay => FormatSize(TotalSavesBytes + TotalScreenshotsBytes + TotalBackupsBytes);
    public string SavesLegendDisplay => string.Format(Strings.GameList_Saves_SavesLegendCount, GamesWithSavesCount, TotalSaveFilesCount);
    public string ScreenshotsLegendDisplay => string.Format(Strings.GameList_Saves_ScreenshotsLegendCount, GamesWithScreenshotsCount, TotalScreenshotsCount);
    public string BackupsLegendDisplay => string.Format(Strings.GameList_Saves_BackupsLegendCount, TotalBackupsCount);
    public string StorageTitle => StoragePath is { Length: > 0 } path ? path : Strings.GameList_Saves_OverviewSteam;
    public string StorageGameCountDisplay => string.Format(Strings.GameList_Saves_OverviewGameCount, TotalDiscoveredGamesCount, GamesWithDataCount);
    public string? StoragePath => scannedAccount is { } account
        ? string.Format(Strings.GameList_Saves_OverviewAccountPath, account.DisplayName, steamRootPath ?? account.UserdataPath)
        : steamRootPath;
    public string? SteamScreenshotsPath => scannedAccount is { } current && !string.IsNullOrWhiteSpace(steamRootPath)
        ? Path.Combine(steamRootPath, GameSavePathResolver.ScreenshotStorageRelativePath(current.SteamId32)) : null;
    public bool HasSteamScreenshotsPath => SteamScreenshotsPath != null;

    public int ProgressValue => progressValue;
    public int ProgressMaximum => Math.Max(1, progressMaximum);
    public bool IsProgressIndeterminate => progressMaximum == 0;
    public string InstalledProgressDisplay => string.Format(Strings.GameList_Saves_ScanInstalledProgress, progressValue, progressMaximum);
    public string BackgroundProgressDisplay => string.Format(Strings.GameList_Saves_ScanBackgroundProgress, progressValue, progressMaximum);

    public string BackupRootPath => settings.BackupRootPath;
    public bool AutoBackupBeforeRestore
    {
        get => settings.AutoBackupBeforeRestore;
        set
        {
            if (value != settings.AutoBackupBeforeRestore && CanMutate)
                _ = SetAutoBackupAsync(value);
        }
    }

    public IReadOnlyList<string> Filters { get; } =
    [
        Strings.GameList_Saves_FilterWithSavesOrScreenshots,
        Strings.GameList_Saves_FilterInstalled,
        Strings.GameList_Saves_FilterWithSaves,
        Strings.GameList_Saves_FilterWithScreenshots,
        Strings.GameList_Saves_FilterWithBackups,
        Strings.GameList_Saves_FilterAll,
    ];

    public IReadOnlyList<string> SortOptions { get; } =
    [
        Strings.GameList_Saves_SortOccupiedSize,
        Strings.GameList_Saves_SortSaveSize,
        Strings.GameList_Saves_SortScreenshotSize,
        Strings.GameList_Saves_SortRecent,
        Strings.GameList_Saves_SortNameAscending,
    ];

    public GameSaveAccountInfo? SelectedAccount
    {
        get => selectedAccount;
        set
        {
            if (IsMutating || value == null || value == selectedAccount)
                return;

            SetAccount(value);
            _ = RescanAsync();
        }
    }

    public string SearchText
    {
        get => searchText;
        set
        {
            if (searchText == (value ?? ""))
                return;

            var query = value?.Trim() ?? "";
            if (!IsScanning && !IsMutating && filterText.Length == 0 && query.Length != 0 && filteredGames.Count >= 1024)
                beforeSearch = [.. filteredGames];
            filterText = query;
            this.RaiseAndSetIfChanged(ref searchText, value ?? "");
            ApplyFilter(searchChanged: true);
        }
    }

    public int FilterIndex
    {
        get => filterIndex;
        set
        {
            if (filterIndex == value || value < 0)
                return;

            this.RaiseAndSetIfChanged(ref filterIndex, value);
            ApplyFilter();
        }
    }

    public int SortIndex
    {
        get => sortIndex;
        set
        {
            if (sortIndex == value || value < 0)
                return;

            this.RaiseAndSetIfChanged(ref sortIndex, value);
            ApplyFilter();
        }
    }

    public Task EnsureScannedAsync()
    {
        releaseAfterMutation = false;
        if (hasScanned || scan != null)
            return Task.CompletedTask;
        if (IsMutating)
        {
            rescanAfterMutation = true;
            return Task.CompletedTask;
        }
        if (inactiveLibrary != null && inactiveLibrary.TryGetTarget(out var cached))
        {
            inactiveLibrary = null;
            savedChoices = null;
            games = cached.Games;
            emptyGames = cached.Empty;
            hasScanned = true;
            SetDiscoveryCount(KnownGameCount);
            UpdateMetrics();
            NotifySelection();
            if (cached.Filter == filterIndex && cached.Sort == sortIndex && cached.Query == filterText)
            {
                filteredGames.ReplaceAll(cached.Visible);
                NotifyEmptyState();
            }
            else
                ApplyFilter();
            return Task.CompletedTask;
        }

        return RescanAsync(refreshAccounts: true);
    }

    public Task RescanAsync(bool refreshAccounts = false)
    {
        if (IsMutating)
            return Task.CompletedTask;

        accountRefresh?.Cancel();
        CancelScan(restoreAccount: false);
        inactiveLibrary = null;
        beforeSearch = null;
        refreshedBackups = null;
        var session = new ScanSession();
        scan = session;
        installedGamesWithDataCount = 0;
        SetDiscoveryCount(0);
        SetProgress(0, 0);
        SetScanPhase(installed: true, background: false);
        return ScanAsync(session, refreshAccounts);
    }

    public async Task RefreshAccountsAsync()
    {
        if (!CanRefreshAccounts)
            return;

        using var refresh = new CancellationTokenSource();
        SetAccountRefresh(refresh);
        var rescan = false;
        try
        {
            var discovered = await scanner.GetAccountsAsync(refresh.Token, refresh: true);
            refresh.Token.ThrowIfCancellationRequested();
            var requested = selectedAccount;
            var account = SetAccounts(discovered, requested?.SteamId64);
            rescan = account?.SteamId64 != requested?.SteamId64 ||
                !GameSaveFileSystem.PathComparer.Equals(account?.UserdataPath, requested?.UserdataPath);
            if (!rescan && scannedAccount?.SteamId64 == account?.SteamId64)
                SetStorageAccount(account, steamRootPath);
        }
        catch (OperationCanceledException) when (refresh.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            ShowError(Strings.GameList_Saves_RefreshAccountsFailed, ex);
        }
        finally
        {
            SetAccountRefresh(null);
        }

        if (rescan)
            await RescanAsync();
    }

    void SetAccountRefresh(CancellationTokenSource? refresh)
    {
        accountRefresh = refresh;
        this.RaisePropertyChanged(nameof(CanRefreshAccounts));
        this.RaisePropertyChanged(nameof(CanMutate));
        NotifySelection();
    }

    public void CancelScan() => CancelScan(restoreAccount: true);

    void CancelScan(bool restoreAccount)
    {
        var session = scan;
        if (session == null)
            return;

        scan = null;
        session.Installed.Cancel();
        session.Background.Cancel();
        if (IsScanningInstalled)
            SetDiscoveryCount(KnownGameCount);
        SetScanPhase(installed: false, background: false);
        if (restoreAccount)
            SetAccount(scannedAccount);
    }

    public void StopBackgroundScan() => scan?.Background.Cancel();

    public void Detach()
    {
        rescanAfterMutation = false;
        accountRefresh?.Cancel();
        var active = scan;
        if (active != null)
            hasScanned = false;

        CancelScan();
        if (IsMutating)
        {
            releaseAfterMutation = true;
            return;
        }

        ReleaseInactiveRows(active);
    }

    // The navigation frame retains this page. Keep quick returns cheap, but allow a
    // collection to reclaim large inventories, including games from a previous refresh.
    void ReleaseInactiveRows(ScanSession? active)
    {
        releaseAfterMutation = false;
        beforeSearch = null;
        if (KnownGameCount + (active?.PreviousRows.Count ?? 0) < 4096 && active?.Choices == null)
            return;

        if (hasScanned)
            inactiveLibrary = new(new(games, emptyGames, [.. filteredGames], filterIndex, sortIndex, filterText));
        if (active != null)
        {
            savedChoices ??= active.Choices;
            RememberChoices(active.PreviousRows);
        }
        RememberChoices(games);
        hasScanned = false;
        games = [];
        emptyGames = new();
        refreshedBackups = null;
        filteredGames.Release();
        SetDiscoveryCount(0);
        UpdateMetrics();
        NotifySelection();
        NotifyEmptyState();

        void RememberChoices(Dictionary<uint, GameSaveGameItemViewModel> rows)
        {
            foreach (var (id, row) in rows)
                if (row.IsSelected || row.IsExpanded)
                    (savedChoices ??= [])[id] = (row.IsSelected, row.IsExpanded);
        }
    }

    async Task ScanAsync(ScanSession session, bool refreshAccounts)
    {
        var installedCt = session.Installed.Token;
        var backgroundCt = session.Background.Token;
        var requestedAccount = selectedAccount;
        try
        {
            var loadedSettings = settingsLoaded ? settings : await Task.Run(() => settingsStore.LoadAsync(installedCt), installedCt);
            var discoveredAccounts = await scanner.GetAccountsAsync(installedCt, refreshAccounts);
            var steamRoot = Ioc.Get_Nullable<ISteamService>()?.SteamDirPath;
            installedCt.ThrowIfCancellationRequested();
            if (!settingsLoaded)
            {
                SetSettings(loadedSettings);
                settingsLoaded = true;
            }

            var account = SetAccounts(discoveredAccounts, requestedAccount?.SteamId64);

            await scanner.ScanPhasedAsync(account,
                entries => PublishScanUpdate(session, installedCt, () => PublishInstalled(session, entries, account, steamRoot)),
                entries => PublishScanUpdate(session, backgroundCt, () => PublishBackground(session, entries)),
                new ScanProgress(progress => PublishProgress(session, progress)), installedCt, backgroundCt);
        }
        catch (OperationCanceledException) when (installedCt.IsCancellationRequested || backgroundCt.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (scan == session)
            {
                SetAccount(scannedAccount);
                if (IsScanningInstalled)
                    SetDiscoveryCount(KnownGameCount);
                ShowError(Strings.GameList_Saves_ScanFailed, ex);
            }
        }
        finally
        {
            if (scan == session)
            {
                scan = null;
                if (refreshedBackups is { } history)
                {
                    AddBackupOnlyRows(history);
                    NotifyMetrics();
                }
                SetScanPhase(installed: false, background: false);
            }
            session.Installed.Dispose();
            session.Background.Dispose();
            session.PreviousRows = [];
            session.Choices = null;
        }
    }

    void PublishScanUpdate(ScanSession session, CancellationToken token, Action update)
    {
        // The scanner calls this on a worker thread. Apply each batch before accepting the next.
        Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (scan == session && !token.IsCancellationRequested)
                update();
        }, DispatcherPriority.Background).GetTask().GetAwaiter().GetResult();
    }

    void PublishProgress(ScanSession session, GameSavePhasedScanProgress progress)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (scan != session)
                return;

            if (progress.Phase == GameSaveScanPhase.Installed && IsScanningInstalled)
            {
                installedGamesWithDataCount = progress.InstalledGamesWithDataCount;
                this.RaisePropertyChanged(nameof(GamesWithDataCount));
            }
            else if (progress.Phase != GameSaveScanPhase.Uninstalled || !IsScanningBackground || session.Background.IsCancellationRequested)
                return;

            SetDiscoveryCount(progress.TotalDiscoveredGamesCount);
            SetProgress(progress.ProcessedInPhase, progress.TotalInPhase);
        }, DispatcherPriority.Background);
    }

    void PublishInstalled(ScanSession session, IReadOnlyList<GameSaveEntry> entries, GameSaveAccountInfo? account, string? steamRoot)
    {
        if (scannedAccount?.SteamId64 == account?.SteamId64 &&
            GameSaveFileSystem.PathComparer.Equals(scannedAccount?.UserdataPath, account?.UserdataPath) &&
            GameSaveFileSystem.PathComparer.Equals(steamRootPath, steamRoot))
        {
            session.PreviousRows = new(games);
            session.Choices = savedChoices;
        }
        savedChoices = null;

        updateInProgress = true;
        try
        {
            games.Clear();
            emptyGames = new();
            foreach (var entry in entries)
                games.Add(entry.AppId, ReuseOrCreateRow(session, entry));
        }
        finally
        {
            updateInProgress = false;
        }

        SetStorageAccount(account, steamRoot);
        hasScanned = true;
        SetDiscoveryCount(games.Count);
        SetProgress(0, 0);
        UpdateMetrics();
        NotifySelection();
        ApplyFilter();
        SetScanPhase(installed: false, background: true);
    }

    void PublishBackground(ScanSession session, IReadOnlyList<GameSaveEntry> entries)
    {
        updateInProgress = true;
        List<GameSaveGameItemViewModel>? additions = null;
        try
        {
            foreach (var entry in entries)
            {
                if (session.RestoredApps.Contains(entry.AppId))
                    continue;

                if (filterIndex != 5 && refreshedBackups?.Contains(entry.AppId) != true &&
                    session.Choices?.ContainsKey(entry.AppId) != true && !session.PreviousRows.ContainsKey(entry.AppId) &&
                    emptyGames.TryAdd(entry))
                    continue;

                if (games.TryGetValue(entry.AppId, out var row))
                {
                    AccumulateMetrics(row, -1);
                    filteredGames.Remove(row);
                    row.UpdateEntry(CurrentEntry(entry));
                }
                else
                {
                    row = ReuseOrCreateRow(session, entry);
                    games.Add(entry.AppId, row);
                }

                AccumulateMetrics(row, 1);
                if (MatchesFilter(row))
                    (additions ??= new(entries.Count)).Add(row);
            }
            if (additions is { Count: 1 })
                InsertSorted(additions[0]);
            else if (additions != null)
                filteredGames.Merge(additions, CompareGames);
        }
        finally
        {
            updateInProgress = false;
        }
        SetDiscoveryCount(Math.Max(TotalDiscoveredGamesCount, KnownGameCount));
        NotifyMetrics();
        NotifySelection();
        NotifyEmptyState();
    }

    GameSaveGameItemViewModel ReuseOrCreateRow(ScanSession session, GameSaveEntry entry)
    {
        var current = CurrentEntry(entry);
        if (!session.PreviousRows.Remove(entry.AppId, out var row))
            row = CreateRow(current);
        else
            row.UpdateEntry(current, emptyGames.GetTemplate(current));
        if (session.Choices != null && session.Choices.Remove(entry.AppId, out var choice))
        {
            row.IsExpanded = choice.Expanded;
            row.IsSelected = choice.Selected;
        }
        return row;
    }

    GameSaveEntry CurrentEntry(GameSaveEntry entry) => refreshedBackups is { } history
        ? entry with { Backups = history[entry.AppId].ToArray() } : entry;

    GameSaveGameItemViewModel CreateRow(GameSaveEntry entry) =>
        new(this, entry.Identity, emptyGames.GetTemplate(entry) ?? entry);

    GameSaveAccountInfo? SetAccounts(IReadOnlyList<GameSaveAccountInfo> discovered, long? requestedId)
    {
        var account = discovered.FirstOrDefault(candidate => candidate.SteamId64 == requestedId)
            ?? discovered.FirstOrDefault();
        accounts = discovered;
        this.RaisePropertyChanged(nameof(Accounts));
        this.RaisePropertyChanged(nameof(HasAccounts));
        SetAccount(account, notify: true);
        return account;
    }

    void SetStorageAccount(GameSaveAccountInfo? account, string? root)
    {
        scannedAccount = account;
        steamRootPath = root;
        this.RaisePropertyChanged(nameof(StorageTitle));
        this.RaisePropertyChanged(nameof(StoragePath));
        this.RaisePropertyChanged(nameof(HasSteamScreenshotsPath));
    }

    void SetAccount(GameSaveAccountInfo? account, bool notify = false)
    {
        if (selectedAccount == account && !notify)
            return;

        selectedAccount = account;
        this.RaisePropertyChanged(nameof(SelectedAccount));
    }

    void ApplyFilter(bool searchChanged = false)
    {
        // All rows matching the previous non-text filters were already sorted. Keep
        // that order for this search only, invalidating it on changes to data or sorting.
        if (searchChanged && beforeSearch is { } ordered)
        {
            if (filterText.Length == 0)
            {
                beforeSearch = null;
                filteredGames.ReplaceAll(ordered);
            }
            else
                filteredGames.ReplaceAll(SearchOrdered(ordered, filterText));
        }
        else
        {
            beforeSearch = null;
            if (filterIndex == 5)
                emptyGames.Materialize(this);
            var sorted = filterIndex == 5 && filterText.Length == 0
                ? new List<GameSaveGameItemViewModel>(games.Values)
                : games.Values.Where(MatchesFilter).ToList();
            SaveRows.EnsureSorted(sorted, CompareGames);
            filteredGames.ReplaceAll(sorted);
        }
        NotifyEmptyState();
    }

    void NotifyEmptyState()
    {
        this.RaisePropertyChanged(nameof(ShowEmptyState));
        this.RaisePropertyChanged(nameof(EmptyTitle));
        this.RaisePropertyChanged(nameof(EmptyHint));
    }

    // Only used for an idle, already sorted snapshot. Each partition reads immutable
    // scan names and IDs and writes its own flags. Publish once, in the original order.
    static List<GameSaveGameItemViewModel> SearchOrdered(List<GameSaveGameItemViewModel> ordered, string query)
    {
        var count = ordered.Count;
        if (count < 8192)
            return ordered.Where(row => MatchesText(row, query)).ToList();

        var flags = ArrayPool<bool>.Shared.Rent(count);
        try
        {
            var partitions = Math.Min(4, Environment.ProcessorCount);
            var matches = 0;
            Parallel.For(0, partitions, part =>
            {
                var end = (int)((long)count * (part + 1) / partitions);
                var found = 0;
                for (int i = (int)((long)count * part / partitions); i < end; i++)
                {
                    var match = MatchesText(ordered[i], query);
                    flags[i] = match;
                    if (match) found++;
                }
                Interlocked.Add(ref matches, found);
            });
            if (matches == count) return ordered;
            var result = new List<GameSaveGameItemViewModel>(matches);
            if (matches != 0)
                for (int i = 0; i < count; i++)
                    if (flags[i]) result.Add(ordered[i]);
            return result;
        }
        finally
        {
            ArrayPool<bool>.Shared.Return(flags);
        }
    }

    bool MatchesFilter(GameSaveGameItemViewModel game)
    {
        var query = filterText;
        return (filterIndex switch
        {
            1 => game.IsInstalled,
            2 => game.HasLocalSaves,
            3 => game.HasScreenshots,
            4 => game.HasBackups,
            5 => true,
            _ => game.HasLocalSaves || game.HasScreenshots,
        }) && (query.Length == 0 || MatchesText(game, query));
    }

    static bool MatchesText(GameSaveGameItemViewModel game, string query) =>
        game.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) || MatchesId(game.AppId, query);

    static bool MatchesId(uint appId, string query)
    {
        if (query.Length > 10 || !char.IsAsciiDigit(query[0]))
            return false;

        Span<char> digits = stackalloc char[10];
        return appId.TryFormat(digits, out var length, provider: CultureInfo.InvariantCulture) &&
            digits[..length].Contains(query, StringComparison.Ordinal);
    }

    int CompareGames(GameSaveGameItemViewModel left, GameSaveGameItemViewModel right)
    {
        var bySort = sortIndex switch
        {
            1 => right.SaveBytes.CompareTo(left.SaveBytes),
            2 => right.ScreenshotBytes.CompareTo(left.ScreenshotBytes),
            3 => Nullable.Compare(right.LastModifiedUtc, left.LastModifiedUtc),
            4 => 0,
            _ => right.TotalOccupiedBytes.CompareTo(left.TotalOccupiedBytes),
        };
        if (bySort != 0)
            return bySort;

        var byName = string.Compare(left.Name, right.Name, StringComparison.CurrentCultureIgnoreCase);
        return byName != 0 ? byName : left.AppId.CompareTo(right.AppId);
    }

    void InsertSorted(GameSaveGameItemViewModel row)
    {
        if (filteredGames.Count == 0 || CompareGames(filteredGames[^1], row) < 0)
        {
            filteredGames.Add(row);
            return;
        }

        var start = 0;
        var end = filteredGames.Count;
        while (start < end)
        {
            var middle = (start + end) / 2;
            if (CompareGames(row, filteredGames[middle]) > 0)
                start = middle + 1;
            else
                end = middle;
        }
        filteredGames.Insert(start, row);
    }

    public void SetAllSelected(bool selected)
    {
        if (!CanMutate)
            return;

        updateInProgress = true;
        try
        {
            foreach (var game in games.Values)
                game.IsSelected = selected;
            if (scan is { } activeScan)
            {
                foreach (var pending in activeScan.PreviousRows.Values)
                    pending.IsSelected = selected;
                if (activeScan.Choices is { } pendingChoices)
                    foreach (var (id, choice) in pendingChoices)
                        pendingChoices[id] = (selected, choice.Expanded);
            }
        }
        finally
        {
            updateInProgress = false;
        }
        selectedCount = games.Values.Count(game => game.IsSelected);
        NotifySelection();
    }

    public void SetAllExpanded(bool expanded)
    {
        foreach (var game in filteredGames)
            game.IsExpanded = expanded;
    }

    internal void SelectionChanged(GameSaveGameItemViewModel game)
    {
        if (updateInProgress || !IsCurrent(game))
            return;

        selectedCount += game.IsSelected ? 1 : -1;
        NotifySelection();
    }

    void NotifySelection()
    {
        this.RaisePropertyChanged(nameof(HasSelectedGames));
        this.RaisePropertyChanged(nameof(SelectedGamesDisplay));
        this.RaisePropertyChanged(nameof(CanBatch));
        this.RaisePropertyChanged(nameof(CanSelectAll));
    }

    void UpdateMetrics()
    {
        TotalSavesBytes = TotalScreenshotsBytes = TotalBackupsBytes = 0;
        TotalSaveFilesCount = TotalScreenshotsCount = TotalBackupsCount = 0;
        GamesWithSavesCount = GamesWithScreenshotsCount = gamesWithDataCount = 0;
        selectedCount = 0;
        foreach (var game in games.Values)
            AccumulateMetrics(game, 1);
        NotifyMetrics();
    }

    void AccumulateMetrics(GameSaveGameItemViewModel game, int direction)
    {
        TotalSavesBytes += direction * game.SaveBytes;
        TotalScreenshotsBytes += direction * game.ScreenshotBytes;
        TotalBackupsBytes += direction * game.BackupBytes;
        TotalSaveFilesCount += direction * (long)game.SaveFileCount;
        TotalScreenshotsCount += direction * (long)game.ScreenshotCount;
        TotalBackupsCount += direction * (long)game.BackupCount;
        GamesWithSavesCount += game.HasLocalSaves ? direction : 0;
        GamesWithScreenshotsCount += game.HasScreenshots ? direction : 0;
        gamesWithDataCount += game.HasLocalSaves || game.HasScreenshots ? direction : 0;
        selectedCount += game.IsSelected ? direction : 0;
    }

    void NotifyMetrics()
    {
        this.RaisePropertyChanged(nameof(TotalSavesBytes));
        this.RaisePropertyChanged(nameof(TotalScreenshotsBytes));
        this.RaisePropertyChanged(nameof(TotalBackupsBytes));
        this.RaisePropertyChanged(nameof(TotalSavesSizeDisplay));
        this.RaisePropertyChanged(nameof(TotalScreenshotsSizeDisplay));
        this.RaisePropertyChanged(nameof(TotalBackupsSizeDisplay));
        this.RaisePropertyChanged(nameof(TotalTrackedSizeDisplay));
        this.RaisePropertyChanged(nameof(SavesLegendDisplay));
        this.RaisePropertyChanged(nameof(ScreenshotsLegendDisplay));
        this.RaisePropertyChanged(nameof(BackupsLegendDisplay));
        this.RaisePropertyChanged(nameof(CanSelectAll));
        NotifyGamesWithDataCount();
    }

    void NotifyGamesWithDataCount()
    {
        this.RaisePropertyChanged(nameof(GamesWithDataCount));
        this.RaisePropertyChanged(nameof(StorageGameCountDisplay));
    }

    void SetDiscoveryCount(int count)
    {
        if (TotalDiscoveredGamesCount == count)
            return;

        TotalDiscoveredGamesCount = count;
        this.RaisePropertyChanged(nameof(TotalDiscoveredGamesCount));
        this.RaisePropertyChanged(nameof(StorageGameCountDisplay));
    }

    void SetScanPhase(bool installed, bool background)
    {
        isScanningInstalled = installed;
        isScanningBackground = background;
        this.RaisePropertyChanged(nameof(IsScanningInstalled));
        this.RaisePropertyChanged(nameof(IsScanningBackground));
        this.RaisePropertyChanged(nameof(IsScanning));
        this.RaisePropertyChanged(nameof(CanMutate));
        this.RaisePropertyChanged(nameof(CanRefreshAccounts));
        NotifyGamesWithDataCount();
        NotifySelection();
        NotifyEmptyState();
    }

    void SetProgress(int value, int maximum)
    {
        progressValue = value;
        progressMaximum = maximum;
        this.RaisePropertyChanged(nameof(ProgressValue));
        this.RaisePropertyChanged(nameof(ProgressMaximum));
        this.RaisePropertyChanged(nameof(IsProgressIndeterminate));
        this.RaisePropertyChanged(nameof(InstalledProgressDisplay));
        this.RaisePropertyChanged(nameof(BackgroundProgressDisplay));
    }

    void SetSettings(GameSaveSettings preferences)
    {
        settings = preferences;
        this.RaisePropertyChanged(nameof(BackupRootPath));
        this.RaisePropertyChanged(nameof(AutoBackupBeforeRestore));
    }

    // An ItemsRepeater resets its realized controls (including cover loads) on every Reset.
    // Most uninstalled games have no files and arrive in name order, so append them as a range.
    sealed class SaveRows : ObservableCollection<GameSaveGameItemViewModel>
    {
        internal void Release()
        {
            Clear();
            ((List<GameSaveGameItemViewModel>)Items).TrimExcess();
        }

        internal void ReplaceAll(List<GameSaveGameItemViewModel> rows)
        {
            CheckReentrancy();
            var items = (List<GameSaveGameItemViewModel>)Items;
            if (items.SequenceEqual(rows))
                return;

            items.Clear();
            items.AddRange(rows);
            Notify(new(NotifyCollectionChangedAction.Reset));
        }

        internal static void EnsureSorted(List<GameSaveGameItemViewModel> additions, Comparison<GameSaveGameItemViewModel> compare)
        {
            for (int i = 1; i < additions.Count; i++)
            {
                if (compare(additions[i - 1], additions[i]) <= 0)
                    continue;
                additions.Sort(compare);
                break;
            }
        }

        internal void Merge(List<GameSaveGameItemViewModel> additions, Comparison<GameSaveGameItemViewModel> compare)
        {
            CheckReentrancy();
            EnsureSorted(additions, compare);
            var items = (List<GameSaveGameItemViewModel>)Items;
            var start = items.Count;
            items.AddRange(additions);
            if (start == 0 || compare(items[start - 1], additions[0]) <= 0)
            {
                Notify(new(NotifyCollectionChangedAction.Add, additions, start));
                return;
            }

            // The new rows can interleave with installed games or earlier saves. Merge
            // backwards in place so the unread prefix is never overwritten.
            int old = start - 1, next = additions.Count - 1, write = items.Count - 1;
            while (next >= 0)
                items[write--] = old >= 0 && compare(items[old], additions[next]) > 0
                    ? items[old--] : additions[next--];
            Notify(new(NotifyCollectionChangedAction.Reset));
        }

        void Notify(NotifyCollectionChangedEventArgs change)
        {
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(change);
        }
    }

    // Uninstalled games with no files, diagnostics or backups cannot appear
    // under any filter except "All". One scan has a single pair of validated roots.
    // Retain the snapshot name and ID, even if the live SteamApp is edited later.
    sealed class EmptyGames
    {
        readonly List<GameSaveIdentity> entries = [];
        GameSaveEntry? template;

        internal int Count => entries.Count;

        internal GameSaveEntry? GetTemplate(GameSaveEntry entry)
        {
            if (entry.IsInstalled || entry.Backups.Count != 0 ||
                (!entry.HasMissingPaths && (entry.Locations.Count != 0 || entry.Screenshots != null)) ||
                (template != null && (entry.HasMissingPaths != template.HasMissingPaths ||
                    entry.SteamId32 != template.SteamId32 || entry.SteamId64 != template.SteamId64)))
                return null;

            return template ??= entry;
        }

        internal bool TryAdd(GameSaveEntry entry)
        {
            if (GetTemplate(entry) == null)
                return false;
            entries.Add(entry.Identity);
            return true;
        }

        internal void Materialize(GameSavesPageViewModel page, ILookup<uint, GameSaveBackupSummary>? backups = null)
        {
            if (template == null || backups?.Count == 0)
                return;

            if (backups == null)
                page.games.EnsureCapacity(page.KnownGameCount);
            entries.RemoveAll(item =>
            {
                if (backups != null && !backups.Contains(item.AppId))
                    return false;
                page.games.Add(item.AppId, new(page, item, template));
                return true;
            });
            if (entries.Count == 0)
                page.emptyGames = new();
        }
    }

    sealed record InactiveLibrary(Dictionary<uint, GameSaveGameItemViewModel> Games, EmptyGames Empty,
        List<GameSaveGameItemViewModel> Visible, int Filter, int Sort, string Query);

    sealed class ScanSession
    {
        internal CancellationTokenSource Installed { get; } = new();
        internal CancellationTokenSource Background { get; } = new();
        internal Dictionary<uint, GameSaveGameItemViewModel> PreviousRows { get; set; } = [];
        internal Dictionary<uint, (bool Selected, bool Expanded)>? Choices { get; set; }
        internal HashSet<uint> RestoredApps { get; } = [];
    }

    sealed class ScanProgress(Action<GameSavePhasedScanProgress> publish)
        : IProgress<GameSavePhasedScanProgress>, GameSaveScanner.IProgressFilter
    {
        long lastUpdate;

        public bool ShouldReport(int processed, int total)
        {
            var now = Environment.TickCount64;
            if (processed != 0 && processed != total && now - lastUpdate < 75)
                return false;

            lastUpdate = now;
            return true;
        }

        public void Report(GameSavePhasedScanProgress progress) => publish(progress);
    }
}
