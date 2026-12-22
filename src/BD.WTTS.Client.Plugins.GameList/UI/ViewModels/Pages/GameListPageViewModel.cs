using BD.SteamClient.Constants;
using BD.WTTS.UI.Views.Pages;

namespace BD.WTTS.UI.ViewModels;

public sealed partial class GameListPageViewModel : TabItemViewModel
{
    readonly GameLibraryProjection.InventoryRows rows = new();
    readonly SerialDisposable inventory = new();
    readonly IObservable<(Func<SteamApp, bool> Predicate, IComparer<SteamApp> Comparer)> viewChanges;

    public GameListPageViewModel()
    {
        if (!IApplication.IsDesktop())
        {
            throw new NotSupportedException();
        }

        AppTypeFiltres = new ObservableCollection<EnumModel<SteamAppType>>(EnumModel.GetEnums<SteamAppType>());

        foreach (var type in AppTypeFiltres)
        {
            if (GameLibrarySettings.GameTypeFiltres.Value?.Contains(type.Value) == true)
            {
                type.Enable = true;
            }
        }

        IsInstalledFilter = GameLibrarySettings.GameInstalledFilter.Value;
        IsCloudArchiveFilter = GameLibrarySettings.GameCloudArchiveFilter.Value;
        LayoutIndex = LayoutTypeToIndex(GameLibrarySettings.GameLibraryLayoutType.Value);
        SortOptions =
        [
            Strings.GameList_SortByName,
            Strings.GameList_SortByAppId,
            Strings.GameList_SortBySize,
            Strings.GameList_SortByLastUpdated,
        ];

        this.ObserveValue(nameof(IsInstalledFilter), static x => x.IsInstalledFilter).Skip(1)
            .Subscribe(s => GameLibrarySettings.GameInstalledFilter.Value = s)
            .AddTo(this);

        this.ObserveValue(nameof(LayoutIndex), static x => x.LayoutIndex).Skip(1)
            .DistinctUntilChanged()
            .Subscribe(index =>
            {
                var layoutType = LayoutIndexToType(index);
                GameLibrarySettings.GameLibraryLayoutType.Value = layoutType;
                this.RaisePropertyChanged(nameof(LayoutType));
            })
            .AddTo(this);

        var sortComparer = this.ObserveValue(nameof(SortIndex), static x => x.SortIndex)
            .DistinctUntilChanged()
            .Select(CreateSortComparer);

        var queries = this.ObserveValue(nameof(SearchText), static x => x.SearchText)
            .DistinctUntilChanged()
            .Select((text, index) => index == 0 || string.IsNullOrWhiteSpace(text)
                ? Observable.Return(text)
                : Observable.Timer(TimeSpan.FromMilliseconds(150), RxSchedulers.TaskpoolScheduler).Select(_ => text));
        var nameFilter = Observable.Switch(queries).Select(GameListDisplayHelper.CreateSearchPredicate);

        var installFilter = this.ObserveValue(nameof(IsInstalledFilter), static x => x.IsInstalledFilter)
            .Select(PredicateInstalled);

        var isCloudArchiveFilter = this.ObserveValue(nameof(IsCloudArchiveFilter), static x => x.IsCloudArchiveFilter)
            .Select(PredicateCloudArchive);

        var typeFilter = this.ObserveValue(nameof(EnableAppTypeFiltres), static x => x.EnableAppTypeFiltres)
            .Select(PredicateType);

        var filter = Observable.CombineLatest(nameFilter, typeFilter, installFilter, isCloudArchiveFilter,
            (name, type, installed, cloud) => new Func<SteamApp, bool>(app =>
                type(app) && installed(app) && cloud(app) && name(app)));

        var appTypeChanges = this.ObserveValue(nameof(AppTypeFiltres), static x => x.AppTypeFiltres)
            .Select(type => type == null
                ? Observable.Empty<IChangeSet<EnumModel<SteamAppType>>>()
                : type.ToObservableChangeSet().AutoRefreshOnObservable(static item =>
                    item.ObserveValue(nameof(item.Enable), static x => x.Enable).Skip(1)));
        Observable.Switch(appTypeChanges)
            .Subscribe(_ =>
            {
                EnableAppTypeFiltres = AppTypeFiltres?.Where(s => s.Enable).ToArray();
                GameLibrarySettings.GameTypeFiltres.Value = EnableAppTypeFiltres?.Select(s => s.Value).ToList();
                this.RaisePropertyChanged(nameof(TypeFilterString));
            })
            .AddTo(this);

        _SteamApps = rows.View;
        viewChanges = filter.CombineLatest(sortComparer, static (predicate, comparer) => (predicate, comparer));
        inventory.AddTo(this);
        ConnectInventory();

        ShowHideAppCommand = ReactiveCommand.Create(() =>
        {
            IWindowManager.Instance.ShowTaskDialogAsync(new HideAppsPageViewModel(), Strings.GameList_HideGameManger,
                pageContent: new HideAppsPage(), isOkButton: false);
        });
        RefreshAppCommand = ReactiveCommand.CreateFromTask(SteamConnectService.Current.RefreshGamesListAsync);
        ShowAppDetailCommand = ReactiveCommand.CreateFromTask<SteamApp>(ShowAppDetailAsync);

        AddHideAppListCommand = ReactiveCommand.Create<SteamApp>(AddHideAppList);
        AddAFKAppListCommand = ReactiveCommand.Create<SteamApp>(AddAFKAppList);
        InstallOrStartAppCommand = ReactiveCommand.Create<SteamApp>(InstallOrStartApp);
        EditAppInfoClickCommand = ReactiveCommand.Create<SteamApp>(EditAppInfoClick);
        ManageCloudArchive_ClickCommand = ReactiveCommand.Create<SteamApp>(ManageCloudArchive_Click);
        UnlockAchievement_ClickCommand = ReactiveCommand.Create<SteamApp>(UnlockAchievement_Click);
        NavAppToSteamViewCommand = ReactiveCommand.Create<SteamApp>(NavAppToSteamView);
        NavAppScreenshotToSteamViewCommand = ReactiveCommand.Create<SteamApp>(NavAppScreenshotToSteamView);
        OpenFolderCommand = ReactiveCommand.Create<SteamApp>(OpenFolder);
        OpenLinkUrlCommand = ReactiveCommand.Create<string>(async url => await Browser2.OpenAsync(url));
    }

    void ConnectInventory()
    {
        if (inventory.Disposable != null || Disposed) return;
        var steam = SteamConnectService.Current;
        var projection = new GameLibraryProjection(steam, ApplyTypeCounts, rows);
        inventory.Disposable = new CompositeDisposable(
            projection,
            steam.ObserveValue(nameof(steam.IsLoadingGameList), static x => x.IsLoadingGameList)
                .Where(static loading => !loading)
                .Subscribe(_ => projection.FinishLoading()),
            viewChanges.Subscribe(view => projection.SetView(view.Predicate, view.Comparer)));
    }

    public override void Activation()
    {
        ConnectInventory();
        if (IsFirstActivation && SteamConnectService.Current.SteamApps.Count == 0)
        {
            Task2.InBackground(SteamConnectService.Current.RefreshGamesListAsync);
        }
        base.Activation();
    }

    public override void Deactivation()
    {
        // The nested navigation frame retires pages without disposing their view models.
        // Release the service subscriptions and any games belonging to the previous account.
        inventory.Disposable = null;
        rows.Apply([], 0);
        base.Deactivation();
    }

    Func<SteamApp, bool> PredicateType(IEnumerable<EnumModel<SteamAppType>>? types)
    {
        var enabledTypes = types?.Select(x => x.Value).ToHashSet();
        return s => enabledTypes?.Contains(s.Type) == true;
    }

    Func<SteamApp, bool> PredicateInstalled(bool isInstalledFilter)
    {
        return s =>
        {
            if (isInstalledFilter)
                return s.IsInstalled;
            return true;
        };
    }

    Func<SteamApp, bool> PredicateCloudArchive(bool isCloudArchiveFilter)
    {
        return s =>
        {
            if (isCloudArchiveFilter)
                return s.IsCloudArchive;
            return true;
        };
    }

    public string? TypeFilterString
    {
        get => EnableAppTypeFiltres != null ? string.Join(',', EnableAppTypeFiltres.Select(s => s.LocalizationName)) : null;
    }

    void ApplyTypeCounts(IReadOnlyDictionary<SteamAppType, int> counts)
    {
        if (Disposed || AppTypeFiltres == null)
            return;

        foreach (var item in AppTypeFiltres)
            item.Count = counts.GetValueOrDefault(item.Value);
    }

    public static void InstallOrStartApp(SteamApp app)
    {
        string url;
        if (app.IsInstalled)
            url = string.Format(SteamApiUrls.STEAM_RUNGAME_URL, app.AppId);
        else
            url = string.Format(SteamApiUrls.STEAM_INSTALL_URL, app.AppId);
        Process2.Start(url, useShellExecute: true);
    }

    public static async void EditAppInfoClick(SteamApp app)
    {
        if (app == null) return;
        var vm = new EditAppInfoPageViewModel(app);
        try
        {
            if (await IWindowManager.Instance.ShowTaskDialogAsync(vm, Strings.GameList_EditAppInfo,
                pageContent: new EditAppInfoPage(), okButtonText: Strings.Save,
                isCancelButton: true, cancelCloseAction: () => vm.IsChangingImage, disableScroll: true, wide: true))
                await vm.SaveEditAppInfoAsync();
        }
        finally
        {
            vm.DisposeEditor();
        }
    }

    public static void ManageCloudArchive_Click(SteamApp app)
    {
        if (!ISteamService.Instance.IsRunningSteamProcess)
        {
            Toast.Show(ToastIcon.Warning, Strings.SteamNotRuning);
            return;
        }

        Toast.Show(ToastIcon.Info, Strings.GameList_RuningWait);
        using var process = app.StartSteamAppProcess(SteamAppRunType.CloudManager);
    }

    public static async void UnlockAchievement_Click(SteamApp app)
    {
        if (!ISteamService.Instance.IsRunningSteamProcess)
        {
            Toast.Show(ToastIcon.Warning, Strings.SteamNotRuning);
            return;
        }
        switch (app.Type)
        {
            case SteamAppType.Application:
            case SteamAppType.Game:
                var result = await MessageBox.ShowAsync(Strings.Achievement_RiskWarning, button: MessageBox.Button.OKCancel,
                    rememberChooseKey: MessageBox.DontPromptType.UnLockAchievement);
                if (result.IsOK())
                {
                    Toast.Show(ToastIcon.Info, Strings.GameList_RuningWait);
                    NavAppToSteamView(app);
                    using var process = app.StartSteamAppProcess(SteamAppRunType.UnlockAchievement);
                }
                break;
            default:
                Toast.Show(ToastIcon.Warning, Strings.GameList_Unsupport);
                break;
        }
    }

    public static async void AddAFKAppList(SteamApp app)
    {
        try
        {
            if (GameLibrarySettings.AFKAppList.Value?.Count >= SteamConnectService.SteamAFKMaxCount)
            {
                await MessageBox.ShowAsync(Strings.GameList_AddAFKAppsMaxCountTips.Format(SteamConnectService.SteamAFKMaxCount), button: MessageBox.Button.OK);
            }
            else
            {
                if (GameLibrarySettings.AFKAppList.Value?.Count == SteamConnectService.SteamAFKMaxCount - 2)
                {
                    var result = await MessageBox.ShowAsync(Strings.GameList_AddAFKAppsWarningCountTips.Format(SteamConnectService.SteamAFKMaxCount, SteamConnectService.SteamAFKMaxCount), button: MessageBox.Button.OKCancel);
                    if (result.IsOK())
                    {
                        AddAFKAppListFunc(app);
                    }
                }
                else
                {

                    AddAFKAppListFunc(app);
                }
            }
        }
        catch (Exception e)
        {
            e.LogAndShowT(nameof(GameListPageViewModel));
        }
    }

    public static void AddAFKAppListFunc(SteamApp app)
    {
        try
        {
            if (!GameLibrarySettings.AFKAppList.ContainsKey(app.AppId))
            {
                GameLibrarySettings.AFKAppList.Add(app.AppId, app.DisplayName);
            }
            Toast.Show(ToastIcon.Success, Strings.GameList_AddAFKAppsSuccess);
        }
        catch (Exception e)
        {
            e.LogAndShowT(nameof(GameListPageViewModel));
        }
    }

    public static void AddHideAppList(SteamApp app)
    {
        try
        {
            GameLibrarySettings.HideGameList.Add(app.AppId, app.DisplayName);
            SteamConnectService.Current.SteamApps.RemoveKey(app.AppId);

            Toast.Show(ToastIcon.Success, Strings.GameList_HideAppsSuccess);
        }
        catch (Exception e)
        {
            e.LogAndShowT(nameof(GameListPageViewModel));
        }
    }

    public static void NavAppToSteamView(SteamApp app)
    {
        var url = string.Format(SteamApiUrls.STEAM_NAVGAME_URL, app.AppId);
        Process2.Start(url, useShellExecute: true);
    }

    public static void NavAppScreenshotToSteamView(SteamApp app)
    {
        var url = string.Format(SteamApiUrls.STEAM_NAVGAMESCREENSHOTS_URL, app.AppId);
        Process2.Start(url, useShellExecute: true);
    }

    public static GridLayoutType LayoutIndexToType(int layoutIndex) =>
        GameListDisplayHelper.LayoutIndexToType(layoutIndex);

    public static int LayoutTypeToIndex(GridLayoutType layoutType) =>
        GameListDisplayHelper.LayoutTypeToIndex(layoutType);

    public static IComparer<SteamApp> CreateSortComparer(int sortIndex) =>
        GameListDisplayHelper.CreateSortComparer(sortIndex);

    public static async Task ShowAppDetailAsync(SteamApp? app)
    {
        if (app == null)
            return;

        var vm = new GameDetailPageViewModel(app);
        await IWindowManager.Instance.ShowTaskDialogAsync(
            vm,
            app.DisplayName,
            header: Strings.GameList_AppDetail,
            pageContent: new GameDetailPage(),
            isOkButton: true,
            okButtonText: Strings.Close,
            isCancelButton: false,
            disableScroll: true,
            wide: true);

        switch (vm.PendingAction)
        {
            case GameDetailPageViewModel.PendingDetailAction.EditAppInfo:
                EditAppInfoClick(app);
                break;
            case GameDetailPageViewModel.PendingDetailAction.UnlockAchievement:
                UnlockAchievement_Click(app);
                break;
        }
    }

    public static void OpenFolder(SteamApp app)
    {
        if (!string.IsNullOrEmpty(app.InstalledDir))
            IPlatformService.Instance.OpenFolder(app.InstalledDir);
    }
}
