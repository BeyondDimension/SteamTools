// ReSharper disable once CheckNamespace
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using BD.Common.Models;
using BD.WTTS.Helpers;
using BD.WTTS.UI.Views.Controls;
using BD.WTTS.UI.Views.Pages;
using FluentAvalonia.UI.Controls;
using System.ComponentModel;

namespace BD.WTTS.Services;

public sealed partial class GameAcceleratorService
#if (WINDOWS || MACCATALYST || MACOS || LINUX) && !(IOS || ANDROID)
    : ReactiveObject
#endif
{
    static readonly Lazy<GameAcceleratorService> mCurrent = new(() => new(), LazyThreadSafetyMode.ExecutionAndPublication);

    public static GameAcceleratorService Current => mCurrent.Value;

    public SourceCache<XunYouGameViewModel, int> Games { get; }

    [Reactive]
    public partial IReadOnlyCollection<XunYouGame>? AllGames { get; set; }

    [Reactive]
    public partial IReadOnlyCollection<XunYouGame>? HotGames { get; set; }

    [Reactive]
    public partial bool IsLoadingCatalog { get; set; }

    [Reactive]
    public partial bool IsLoadingGames { get; set; }

    [Reactive]
    public partial string AccelerationDurationText { get; set; } = "00:00:00";

    readonly DispatcherTimer accelerationTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly object catalogLock = new();
    Task? catalogLoad;
    bool catalogLoaded;
    XunYouGameViewModel? currentAcceleratorGame;
    XunYouGameViewModel? startingGame;
    bool startRequestInFlight;
    bool isSelectingRegion;
    int? deletingGameId;

    [Reactive]
    public partial string? SearchText { get; set; }

    public XunYouGameViewModel? CurrentAcceleratorGame
    {
        get => currentAcceleratorGame;
        set
        {
            if (ReferenceEquals(currentAcceleratorGame, value))
                return;

            if (currentAcceleratorGame is { } previous)
            {
                previous.PropertyChanged -= OnCurrentGamePropertyChanged;
                RestoreGameStatus(previous);
            }

            this.RaiseAndSetIfChanged(ref currentAcceleratorGame, value);
            if (value != null)
                value.PropertyChanged += OnCurrentGamePropertyChanged;

            this.RaisePropertyChanged(nameof(HasCurrentAcceleratorGame));
            UpdateAccelerationTimer();
        }
    }

    public bool HasCurrentAcceleratorGame => CurrentAcceleratorGame?.IsActive == true;

    [Reactive]
    public partial XunYouAccelStateModel? XYAccelState { get; set; }

    public ICommand DeleteMyGameCommand { get; }

    public ICommand GameAcceleratorCommand { get; }

    public ICommand GameLaunchCommand { get; }

    public ICommand InstallAcceleratorCommand { get; }

    public ICommand UninstallAcceleratorCommand { get; }

    public ICommand AcceleratorChangeAreaCommand { get; }

    public ICommand ShowXunYouWindowCommand { get; }

    /// <summary>
    /// VIP 到期时间
    /// </summary>
    [Reactive]
    public partial DateTime? VipEndTime { get; set; }

    bool hasValidVipEndTime;

    public string VipEndTimeString => hasValidVipEndTime && VipEndTime.HasValue
        ? string.Format(Strings.L10nAccel_097, VipEndTime.Value)
        : Strings.L10nAccel_093;

    GameAcceleratorService()
    {
        Games = new(t => t.Id);

        DeleteMyGameCommand = ReactiveCommand.CreateFromTask<XunYouGameViewModel>(DeleteMyGameAsync);
        GameAcceleratorCommand = ReactiveCommand.CreateFromTask<XunYouGameViewModel>(GameAccelerator);
        GameLaunchCommand = ReactiveCommand.CreateFromTask<XunYouGameViewModel>(GameLaunch);
        InstallAcceleratorCommand = ReactiveCommand.CreateFromTask(async () =>
        {
            if (await IWindowManager.Instance.ShowTaskDialogAsync(new MessageBoxWindowViewModel(),
    pageContent: new AcceleratorPathAskBox(), title: Strings.L10nAccel_054, isCancelButton: false, isOkButton: false))
            {
                await InstallAccelerator();
            }
        });
        UninstallAcceleratorCommand = ReactiveCommand.Create(UninstallAccelerator);
        AcceleratorChangeAreaCommand = ReactiveCommand.CreateFromTask<XunYouGameViewModel>(AcceleratorChangeAreaAsync);
        ShowXunYouWindowCommand = ReactiveCommand.CreateFromTask(() => ShowXunYouWindow(true));

        // The previewer evaluates these bindings without starting the accelerator plugin.
        if (Design.IsDesignMode)
            return;

        Ioc.Get<IAcceleratorService>().InitStateSubscribe(); // 仅旧项目（WattToolkit）上监听
        accelerationTimer.Tick += (_, _) => UpdateAccelerationDuration();

        if (XunYouSDK.IsSupported)
        {
            this.ObserveValue(nameof(XYAccelState), static x => x.XYAccelState).Skip(1)
                .ObserveOn(RxSchedulers.MainThreadScheduler)
                .Subscribe(OnAcceleratorStateChanged);

            UserService.Current.ObserveValue(nameof(UserService.User), static x => x.User)
                .ObserveOn(RxSchedulers.MainThreadScheduler)
                .Subscribe(async x =>
                {
                    var hasValidEndTime = false;
                    try
                    {
                        if (string.IsNullOrWhiteSpace(x?.WattOpenId))
                        {
                            return;
                        }

                        var vipEndTimeResult = await IMicroServiceClient.Instance.Manage.GetXunYouVipEndTime();
                        if (vipEndTimeResult == null)
                        {
                            Log.Error(nameof(GameAcceleratorService),
                                "XunYouSDK.GetVipEndTime is null.");
                            return;
                        }

                        if (!vipEndTimeResult.IsSuccess || vipEndTimeResult.Content == null)
                        {
                            Toast.Show(ToastIcon.Error, Strings.L10nAccel_096);
                            return;
                        }

                        if (vipEndTimeResult.Content.Code == XunYouBaseResponseCode.成功)
                        {
                            var etime = vipEndTimeResult.Content.Data?.ExpireTime;
                            if (etime.HasValue)
                            {
                                VipEndTime = etime.Value.ToDateTime(UnixTimestampType.Seconds);
                                if (VipEndTime.Value > DateTime.Now)
                                {
                                    hasValidEndTime = true;
                                }
                            }
                        }
                        else
                        {
                            Log.Error(nameof(GameAcceleratorService),
                                "XunYouSDK.GetVipEndTime is fail, message: {message}, code: {code}.",
                                vipEndTimeResult.Content.Message,
                                vipEndTimeResult.Content.Code);
                        }
                    }
                    finally
                    {
                        hasValidVipEndTime = hasValidEndTime;
                        this.RaisePropertyChanged(nameof(VipEndTimeString));
                    }
                });

            LoadGames();
            RefreshAllGames();
        }
    }

    static string GetXunYouStateText(XunYouState state) => state switch
    {
        XunYouState.更新中 => Strings.L10nAccel_149,
        XunYouState.更新失败 => Strings.L10nAccel_150,
        XunYouState.更新成功 => Strings.L10nAccel_151,
        XunYouState.启动中 => Strings.L10nAccel_152,
        XunYouState.启动失败 => Strings.L10nAccel_153,
        XunYouState.启动成功 => Strings.L10nAccel_154,
        XunYouState.退出 => Strings.Exit,
        XunYouState.登录中 => Strings.L10nAccel_155,
        XunYouState.登录成功 => Strings.L10nAccel_156,
        XunYouState.登录失败 => Strings.L10nAccel_157,
        XunYouState.退出登录 => Strings.SignOut,
        XunYouState.未加速 => Strings.L10nAccel_158,
        XunYouState.加速中 => Strings.L10nAccel_159,
        XunYouState.加速已完成 => Strings.L10nAccel_160,
        XunYouState.停止加速中 => Strings.L10nAccel_161,
        XunYouState.加速已断开 => Strings.L10nAccel_162,
        XunYouState.加速失败 => Strings.L10nAccel_163,
        XunYouState.启动游戏失败 => Strings.L10nAccel_095,
        XunYouState.启动游戏成功 => Strings.L10nAccel_094,
        _ => string.Format(Strings.L10nAccel_164, (int)state),
    };

    void OnCurrentGamePropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(XunYouGameViewModel.IsAccelerating) or nameof(XunYouGameViewModel.IsAccelerated))
            this.RaisePropertyChanged(nameof(HasCurrentAcceleratorGame));

        if (args.PropertyName is nameof(XunYouGameViewModel.IsAccelerated) or nameof(XunYouGameViewModel.AccelerationStartedAt))
            UpdateAccelerationTimer();
    }

    void UpdateAccelerationTimer()
    {
        if (CurrentAcceleratorGame is { IsAccelerated: true, AccelerationStartedAt: not null })
            accelerationTimer.Start();
        else
            accelerationTimer.Stop();

        UpdateAccelerationDuration();
    }

    void UpdateAccelerationDuration()
    {
        AccelerationDurationText =
            CurrentAcceleratorGame is { IsAccelerated: true, AccelerationStartedAt: { } startedAt }
                ? FormatAccelerationDuration(DateTimeOffset.Now - startedAt)
                : "00:00:00";
    }

    internal static string FormatAccelerationDuration(TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.Zero)
            elapsed = TimeSpan.Zero;

        return $"{(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}";
    }

    XunYouGameViewModel? FindGame(int id)
    {
        if (id == 0)
            return null;
        if (CurrentAcceleratorGame?.Id == id)
            return CurrentAcceleratorGame;
        if (startingGame?.Id == id)
            return startingGame;

        var savedGame = Games.Lookup(id);
        if (savedGame.HasValue)
            return savedGame.Value;

        var game = AllGames?.FirstOrDefault(game => game.Id == id)
            ?? HotGames?.FirstOrDefault(game => game.Id == id);
        return game == null ? null : new XunYouGameViewModel(game);
    }

    void OnAcceleratorStateChanged(XunYouAccelStateModel? state)
    {
        if (state == null)
            return;

        switch (state.State)
        {
            case XunYouState.加速中:
            case XunYouState.加速已完成:
                if (state.GameId == deletingGameId)
                    break;

                var game = FindGame(state.GameId);
                if (game != null)
                {
                    if (state.State == XunYouState.加速已完成)
                        SetGameStatus(game, state.AreaId, state.ServerId);
                    else
                        SetConnecting(game);
                }
                else if (state.GameId != 0)
                {
                    RefreshAllGames();
                }
                break;
            case XunYouState.未加速:
            case XunYouState.停止加速中:
            case XunYouState.加速已断开:
                if (state.State != XunYouState.停止加速中)
                    deletingGameId = null;

                if (state.GameId == 0 || CurrentAcceleratorGame?.Id == state.GameId)
                    ClearCurrentGame();
                break;
            case XunYouState.登录中:
            case XunYouState.登录成功:
            case XunYouState.启动中:
            case XunYouState.启动成功:
                break;
            case XunYouState.登录失败:
            case XunYouState.启动失败:
            case XunYouState.加速失败:
                if (CurrentAcceleratorGame is { IsAccelerating: true })
                    ClearCurrentGame();
                if (startRequestInFlight && startingGame is { IsAccelerating: true } pendingGame)
                    RestoreGameStatus(pendingGame);
                Toast.Show(ToastIcon.Warning, GetXunYouStateText(state.State));
                break;
            case XunYouState.启动游戏成功:
                Toast.Show(ToastIcon.Success, Strings.L10nAccel_094);
                break;
            case XunYouState.启动游戏失败:
                Toast.Show(ToastIcon.Error, Strings.L10nAccel_095);
                break;
            default:
                ClearCurrentGame();
                Toast.Show(ToastIcon.Warning, GetXunYouStateText(state.State));
                break;
        }
    }

    void ClearCurrentGame()
    {
        if (CurrentAcceleratorGame == null)
            return;

        StopSpeedTest();
        CurrentAcceleratorGame = null;
    }

    static void RestoreGameStatus(XunYouGameViewModel game)
    {
        game.SetPingValue(0);
        game.PingSpeedLoss = 0;
        game.IsAccelerated = false;
        game.IsAccelerating = false;
        game.IsStopAccelerating = false;
        game.AccelerationStartedAt = null;
    }

    void SetConnecting(XunYouGameViewModel game)
    {
        if (CurrentAcceleratorGame is { IsAccelerated: true })
            StopSpeedTest();

        game.IsAccelerating = true;
        game.IsAccelerated = false;
        game.AccelerationStartedAt = null;
        game.AcceleratingProgress = 0;
        game.SetPingValue(0);
        game.PingSpeedLoss = 0;
        CurrentAcceleratorGame = game;
    }

    void SetGameStatus(XunYouGameViewModel game, int areaId, int serverId)
    {
        if (ReferenceEquals(game, CurrentAcceleratorGame) && game.IsAccelerated)
            return;

        StopSpeedTest();

        game.GameInfo ??= XunYouSDK.GetGameInfo(game.Id);
        if (game.GameInfo != null)
        {
            game.SelectedArea = game.GameInfo.Areas?.FirstOrDefault(area => area.Id == areaId);
            game.SelectedServer = game.SelectedArea?.Servers?.FirstOrDefault(server => server.Id == serverId);
        }

        game.AccelerationStartedAt ??= DateTimeOffset.Now;
        game.LastAccelerateTime = game.AccelerationStartedAt;
        game.IsAccelerated = true;
        game.IsAccelerating = false;
        CurrentAcceleratorGame = game;
        SaveGame(game);
        _ = LoadPictureAsync(game);

        TracepointHelper.TrackEvent("AcceleratorGameSuccess");
        Toast.Show(ToastIcon.Success, Strings.L10nAccel_098);
        if (ProxySettings.AutoShowWattAcceleratorWindow.Value)
            _ = ShowXunYouWindow(true);

        var startedAt = game.AccelerationStartedAt;
        try
        {
            XunYouSDK.TestSpeed(game.Id, areaId, serverId, speed =>
            {
                var ping = speed.Struct.PingSpeed;
                var loss = speed.Struct.PingSpeedLoss;
                Dispatcher.UIThread.Post(() =>
                {
                    if (ReferenceEquals(game, CurrentAcceleratorGame) && game.IsAccelerated && game.AccelerationStartedAt == startedAt)
                    {
                        game.SetPingValue(ping);
                        game.PingSpeedLoss = loss;
                    }
                });
                return 0;
            });
        }
        catch (Exception ex)
        {
            Log.Error(nameof(GameAcceleratorService), ex, "Could not start the game acceleration speed test.");
        }
    }

    static void StopSpeedTest()
    {
        try
        {
            XunYouSDK.StopTestSpeded();
        }
        catch (Exception ex)
        {
            Log.Error(nameof(GameAcceleratorService), ex, "Could not stop the game acceleration speed test.");
        }
    }

    public async Task GameAccelerator(XunYouGameViewModel app)
    {
        if (!XunYouSDK.IsSupported || app == null || startingGame != null || isSelectingRegion
            || app.IsAccelerating || app.IsStopAccelerating || CurrentAcceleratorGame is { IsAccelerating: true } or { IsStopAccelerating: true })
            return;

        if (app.IsAccelerated)
        {
            await StopGameAsync(app);
            return;
        }

        var user = UserService.Current.User;
        startingGame = app;
        app.IsAccelerating = true;
        var accepted = false;
        try
        {
            if (string.IsNullOrWhiteSpace(user?.WattOpenId))
            {
                Toast.Show(ToastIcon.Warning, Strings.L10nAccel_100);
                UserService.Current.ShowWindow();
                return;
            }

            TracepointHelper.TrackEvent(nameof(GameAccelerator), new Dictionary<string, string>
            {
                { "GameId", app.Id.ToString() },
                { "GameName", app.Name ?? string.Empty },
            });

            var backend = Ioc.Get<IAcceleratorService>();
            var installation = await backend.XY_IsInstall();
            if (!installation.HandleUI(out var installed))
                return;

            if (!installed)
            {
                if (!await IWindowManager.Instance.ShowTaskDialogAsync(new MessageBoxWindowViewModel(),
                    pageContent: new AcceleratorPathAskBox(), title: Strings.L10nAccel_054, isCancelButton: false, isOkButton: false))
                    return;

                await InstallAccelerator();
                installation = await backend.XY_IsInstall();
                if (!installation.HandleUI(out installed) || !installed)
                    return;
            }

            var running = await backend.XY_IsRunning();
            if (!running.HandleUI(out var runningCode))
                return;

            app.GameInfo = await Task.Run(() => XunYouSDK.GetGameInfo(app.Id));
            if (app.GameInfo?.Areas is not { Count: > 0 })
            {
                Toast.Show(ToastIcon.Warning, Strings.L10nAccel_101);
                return;
            }

            var area = app.GameInfo.Areas.FirstOrDefault(candidate => candidate.Id == app.SelectedArea?.Id);
            var server = area?.Servers?.FirstOrDefault(candidate => candidate.Id == app.SelectedServer?.Id);
            if (area == null || (area.Servers is { Count: > 0 } && server == null))
            {
                var action = await ShowRegionPickerAsync(app);
                if (action == GameInfoDialogAction.Cancel)
                    return;
                if (action == GameInfoDialogAction.SaveOnly)
                {
                    SaveGame(app);
                    Toast.Show(ToastIcon.Success, Strings.GameAccelerator_AreaSavedToast);
                    return;
                }
            }
            else
            {
                app.SelectedArea = area;
                app.SelectedServer = server;
            }

            if (app.SelectedArea is not { } chosenArea)
                return;

            SaveGame(app);
            if (deletingGameId == app.Id)
                deletingGameId = null;

            var chosenServer = app.SelectedServer;
            startRequestInFlight = true;
            var start = runningCode == XunYouIsRunningCode.加速器已启动
                ? await backend.XY_StartAccel(app.Id, chosenArea.Id, chosenServer?.Id ?? 0, chosenArea.Name, chosenServer?.Name)
                : await backend.XY_StartEx2(user.WattOpenId, user.NickName, app.Id, chosenArea.Id,
                    chosenServer?.Id ?? 0, chosenArea.Name, chosenServer?.Name);

            accepted = HandleStartResult(start);
            if (accepted && app.IsAccelerating && !ReferenceEquals(app, CurrentAcceleratorGame))
                SetConnecting(app);
        }
        catch (Exception ex)
        {
            Log.Error(nameof(GameAcceleratorService), ex, "Could not start game acceleration.");
            Toast.Show(ToastIcon.Error, Strings.L10nAccel_104);
        }
        finally
        {
            startRequestInFlight = false;
            startingGame = null;
            if (!accepted && !app.IsAccelerated)
            {
                if (ReferenceEquals(app, CurrentAcceleratorGame))
                    ClearCurrentGame();
                else
                    RestoreGameStatus(app);
            }
        }
    }

    static bool HandleStartResult(ApiRsp<int> response)
    {
        if (!response.HandleUI(out var code))
            return false;

        Toast.Show(code == 101 ? ToastIcon.Info : ToastIcon.Error,
            code == 101 ? Strings.L10nAccel_103 : Strings.L10nAccel_104);
        return code == 101;
    }

    static async Task<bool> StopGameAsync(XunYouGameViewModel app)
    {
        app.IsStopAccelerating = true;
        var accepted = false;
        try
        {
            var stop = await Ioc.Get<IAcceleratorService>().XY_StopAccel();
            if (!stop.HandleUI(out var code))
                return false;

            accepted = code == XunYouSendResultCode.发送成功;
            Toast.Show(accepted ? ToastIcon.Info : ToastIcon.Error, accepted ? Strings.L10nAccel_105 : Strings.L10nAccel_106);
            return accepted;
        }
        catch (Exception ex)
        {
            Log.Error(nameof(GameAcceleratorService), ex, "Could not stop game acceleration.");
            Toast.Show(ToastIcon.Error, Strings.L10nAccel_106);
            return false;
        }
        finally
        {
            if (!accepted)
                app.IsStopAccelerating = false;
        }
    }

    public static async void DeleteMyGame(XunYouGameViewModel app) => await Current.DeleteMyGameAsync(app);

    async Task DeleteMyGameAsync(XunYouGameViewModel app)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            await Dispatcher.UIThread.InvokeAsync(() => DeleteMyGameAsync(app));
            return;
        }

        if (CurrentAcceleratorGame is { } current && current.Id == app.Id)
            app = current;
        else
        {
            var savedGame = Games.Lookup(app.Id);
            if (savedGame.HasValue)
                app = savedGame.Value;
        }
        if (app.IsAccelerating || app.IsStopAccelerating || startingGame?.Id == app.Id || isSelectingRegion)
            return;

        if (app.IsAccelerated)
        {
            deletingGameId = app.Id;
            if (!await StopGameAsync(app))
            {
                deletingGameId = null;
                return;
            }

            if (ReferenceEquals(app, CurrentAcceleratorGame))
                ClearCurrentGame();
            else
                RestoreGameStatus(app);
        }

        GameAcceleratorSettings.MyGames.Remove(app.Id);
        Games.RemoveKey(app.Id);
        Toast.Show(ToastIcon.Success, Strings.L10nAccel_107);
    }

    public XunYouGameViewModel AddOrGetMyGame(XunYouGame game, bool showToast = true)
        => AddOrGetMyGame(game, null, showToast);

    XunYouGameViewModel AddOrGetMyGame(XunYouGame game, XunYouGameViewModel? newGame, bool showToast)
    {
        if (!Dispatcher.UIThread.CheckAccess())
            return Dispatcher.UIThread.Invoke(() => AddOrGetMyGame(game, newGame, showToast));

        var existing = Games.Lookup(game.Id);
        if (existing.HasValue)
            return existing.Value;

        if (GameAcceleratorSettings.MyGames.TryGetValue(game.Id, out var saved))
        {
            Games.AddOrUpdate(saved);
            _ = LoadPictureAsync(saved);
            return saved;
        }

        var app = CurrentAcceleratorGame?.Id == game.Id
            ? CurrentAcceleratorGame
            : newGame ?? new XunYouGameViewModel(game);
        SaveGame(app);
        _ = LoadPictureAsync(app);
        if (showToast)
            Toast.Show(ToastIcon.Success, Strings.L10nAccel_108);
        return app;
    }

    public static void AddMyGame(XunYouGameViewModel app) => Current.AddOrGetMyGame(app.Model, app, showToast: true);

    void SaveGame(XunYouGameViewModel game)
    {
        GameAcceleratorSettings.MyGames.Add(game.Id, game);
        Games.AddOrUpdate(game);
    }

    static async Task LoadPictureAsync(XunYouGameViewModel app)
    {
        if (app.PicInfo != null || !XunYouSDK.IsSupported)
            return;

        var picture = await Task.Run(() => XunYouSDK.GetPicInfo(app.Id));
        if (picture != null)
            await Dispatcher.UIThread.InvokeAsync(() => app.PicInfo ??= picture);
    }

    public async void LoadGames()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(LoadGames);
            return;
        }

        if (!XunYouSDK.IsSupported || IsLoadingGames)
            return;

        IsLoadingGames = true;
        try
        {
            var savedGames = GameAcceleratorSettings.MyGames.Value?.Values.ToArray() ?? [];
            Games.AddOrUpdate(savedGames.Where(game => !Games.Lookup(game.Id).HasValue).ToArray());

            var missingPictures = savedGames.Where(game => game.PicInfo == null).ToArray();
            if (missingPictures.Length > 0)
            {
                var pictures = await Task.Run(() => missingPictures.Select(game =>
                    (Game: game, Picture: XunYouSDK.GetPicInfo(game.Id))).ToArray());
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    foreach (var (game, picture) in pictures)
                        game.PicInfo ??= picture;
                });
            }
        }
        catch (Exception ex)
        {
            Log.Error(nameof(GameAcceleratorService), ex, "Could not load accelerator games.");
        }
        finally
        {
            await Dispatcher.UIThread.InvokeAsync(() => IsLoadingGames = false);
        }
    }

    public Task EnsureCatalogLoadedAsync(bool forceRefresh = false)
    {
        if (!XunYouSDK.IsSupported)
            return Task.CompletedTask;

        lock (catalogLock)
        {
            if (catalogLoad is { IsCompleted: false })
                return catalogLoad;
            if (catalogLoaded && !forceRefresh)
                return Task.CompletedTask;

            catalogLoad = Task.Run(LoadCatalogAsync);
            return catalogLoad;
        }
    }

    async Task LoadCatalogAsync()
    {
        await Dispatcher.UIThread.InvokeAsync(() => IsLoadingCatalog = true);
        try
        {
            var all = XunYouSDK.GetAllGames();
            var hot = XunYouSDK.GetHotGames();
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (all != null)
                    AllGames = Array.AsReadOnly(all);
                if (hot != null)
                    HotGames = Array.AsReadOnly(hot);
            });

            lock (catalogLock)
                catalogLoaded = all != null && hot != null;
        }
        catch (Exception ex)
        {
            Log.Error(nameof(GameAcceleratorService), ex, "Could not load the game acceleration catalog.");
        }
        finally
        {
            await Dispatcher.UIThread.InvokeAsync(() => IsLoadingCatalog = false);
        }
    }

    public async void RefreshAllGames()
    {
        if (!XunYouSDK.IsSupported)
            return;

        try
        {
            await EnsureCatalogLoadedAsync(forceRefresh: true);
            var result = await Ioc.Get<IAcceleratorService>().XY_GetAccelStateEx();
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (!result.HandleUI(out var state) || state == null || state.GameId == deletingGameId
                    || CurrentAcceleratorGame != null || startingGame != null)
                    return;

                if (FindGame(state.GameId) is { } game)
                {
                    if (state.AccelState == XunYouAccelStateEx.已加速)
                        SetGameStatus(game, state.AreaId, state.ServerId);
                    else if (state.AccelState == XunYouAccelStateEx.启动加速中)
                        SetConnecting(game);
                }
            });
        }
        catch (Exception ex)
        {
            Log.Error(nameof(GameAcceleratorService), ex, "Could not refresh game acceleration status.");
        }
    }


    public static async Task InstallAccelerator()
    {
        var xunYouIsInstall = await Ioc.Get<IAcceleratorService>().XY_IsInstall();
        if (xunYouIsInstall.HandleUI(out var isInstall))
        {
            if (isInstall)
            {
                Toast.Show(ToastIcon.Info, Strings.L10nAccel_109);
                return;
            }
            TracepointHelper.TrackEvent("DownloadInstallAccelerator");
            var td = new TaskDialog
            {
                Title = Strings.L10nAccel_110,
                ShowProgressBar = true,
                IconSource = new SymbolIconSource { Symbol = FluentAvalonia.UI.Controls.FASymbol.Download },
                SubHeader = Strings.L10nAccel_111,
                Content = Strings.L10nAccel_112,
                XamlRoot = AvaloniaWindowManagerImpl.GetWindowTopLevel(),
                //Buttons =
                //{
                //    new TaskDialogButton(Strings.Cancel, TaskDialogStandardResult.Cancel)
                //}
            };
            var install = Ioc.Get<IAcceleratorService>().XY_Install(GameAcceleratorSettings.WattAcceleratorDirPath.Value!);

            td.Opened += async (s, e) =>
            {
                await DownloadCallbackAsync(td, install);
            };

            //_ = Task.Run(() => { XunYouSDK.InstallAsync(progress, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WattAccelerator")); });

            var result = await td.ShowAsync(true);
        }
    }

    private static async Task DownloadCallbackAsync(TaskDialog td, IAsyncEnumerable<ApiRsp<int>> install)
    {
        await foreach (var item in install)
        {
            if (item.HandleUI(out var content))
            {
                switch (content)
                {
                    case < 100:
                        Dispatcher.UIThread.Post(() => { td.Content = string.Format(Strings.L10nAccel_113, item.Content); });
                        td.SetProgressBarState(item.Content, TaskDialogProgressState.Normal);
                        break;
                    case 100:
                        td.SetProgressBarState(item.Content, TaskDialogProgressState.Indeterminate);
                        Dispatcher.UIThread.Post(() => { td.Content = Strings.L10nAccel_114; });
                        break;
                    case (int)XunYouDownLoadCode.安装成功:
                        //处理成功
                        //Dispatcher.UIThread.Post(() => { td.Content = $"安装完成"; });
                        TracepointHelper.TrackEvent("DownloadInstallSuccess");
                        Dispatcher.UIThread.Post(() => { td.Hide(TaskDialogStandardResult.OK); });
                        td.Hide();
                        break;
                    case int n when n > 101 && n < (int)XunYouDownLoadCode.启动安装程序失败:
                        //处理失败
                        break;
                    // Code 和进度重叠 递进 1000 XunYouInstallOrStartCode.默认 XunYouInstallOrStartCode.已安装
                    case 1000:
                        Dispatcher.UIThread.Post(() => { td.Content = Strings.Default; });
                        // XunYouInstallOrStartCode.默认
                        break;
                    case 1001:
                        Dispatcher.UIThread.Post(() => { td.Content = Strings.L10nAccel_115; });
                        // XunYouInstallOrStartCode.已安装
                        Dispatcher.UIThread.Post(() => { td.Hide(TaskDialogStandardResult.OK); });
                        break;
                }
            }
        }
    }

    public static async void UninstallAccelerator()
    {
        var xunYouIsInstall = await Ioc.Get<IAcceleratorService>().XY_IsInstall();
        if (xunYouIsInstall.HandleUI(out var isInstall))
        {
            if (!isInstall)
            {
                Toast.Show(ToastIcon.Info, Strings.L10nAccel_116);
                return;
            }
            var uninstall = await Ioc.Get<IAcceleratorService>().XY_Uninstall();
            if (uninstall.HandleUI(out var code))
            {
                if (code == 0)
                {
                    Toast.Show(ToastIcon.Success, Strings.L10nAccel_117);
                }
                else
                {
                    Toast.Show(ToastIcon.Error, Strings.L10nAccel_118);
                }
            }
        }
    }

    public async void AcceleratorChangeArea(XunYouGameViewModel app) => await AcceleratorChangeAreaAsync(app);

    async Task AcceleratorChangeAreaAsync(XunYouGameViewModel app)
    {
        if (!XunYouSDK.IsSupported || app == null || startingGame != null || isSelectingRegion
            || app.IsAccelerating || app.IsStopAccelerating || CurrentAcceleratorGame is { IsAccelerating: true } or { IsStopAccelerating: true })
            return;

        GameInfoDialogAction action;
        XunYouGameArea? previousArea;
        XunYouGameServer? previousServer;
        isSelectingRegion = true;
        try
        {
            app.GameInfo = await Task.Run(() => XunYouSDK.GetGameInfo(app.Id));
            if (app.GameInfo?.Areas is not { Count: > 0 })
            {
                Toast.Show(ToastIcon.Warning, Strings.L10nAccel_101);
                return;
            }

            previousArea = app.SelectedArea;
            previousServer = app.SelectedServer;
            action = await ShowRegionPickerAsync(app);
        }
        catch (Exception ex)
        {
            Log.Error(nameof(GameAcceleratorService), ex, "Could not open the game acceleration region picker.");
            Toast.Show(ToastIcon.Error, Strings.L10nAccel_101);
            return;
        }
        finally
        {
            isSelectingRegion = false;
        }

        if (action == GameInfoDialogAction.Cancel)
            return;

        if (action == GameInfoDialogAction.SaveAndAccelerate && app.IsAccelerated
            && app.SelectedArea?.Id == previousArea?.Id && app.SelectedServer?.Id == previousServer?.Id)
            return;

        SaveGame(app);
        if (action == GameInfoDialogAction.SaveOnly)
        {
            Toast.Show(ToastIcon.Success, Strings.GameAccelerator_AreaSavedToast);
            return;
        }
        if (app.IsAccelerated)
            await RestartAccelerationAsync(app, previousArea, previousServer);
        else
            await GameAccelerator(app);
    }

    async Task RestartAccelerationAsync(XunYouGameViewModel app, XunYouGameArea? previousArea, XunYouGameServer? previousServer)
    {
        var area = app.SelectedArea!;
        var server = app.SelectedServer;
        var previousStartedAt = app.AccelerationStartedAt;
        startingGame = app;
        app.IsAccelerating = true;
        app.IsAccelerated = false;
        app.AccelerationStartedAt = null;
        app.AcceleratingProgress = 0;

        var accepted = false;
        try
        {
            startRequestInFlight = true;
            var start = await Ioc.Get<IAcceleratorService>().XY_StartAccel(app.Id, area.Id, server?.Id ?? 0, area.Name, server?.Name);
            accepted = HandleStartResult(start);
            if (accepted && app.IsAccelerating)
            {
                StopSpeedTest();
                SetConnecting(app);
            }
        }
        catch (Exception ex)
        {
            Log.Error(nameof(GameAcceleratorService), ex, "Could not restart game acceleration for the selected region.");
            Toast.Show(ToastIcon.Error, Strings.L10nAccel_104);
        }
        finally
        {
            startRequestInFlight = false;
            startingGame = null;
            if (!accepted && ReferenceEquals(app, CurrentAcceleratorGame) && !app.IsAccelerated)
            {
                app.SelectedArea = previousArea;
                app.SelectedServer = previousServer;
                app.AccelerationStartedAt = previousStartedAt;
                app.IsAccelerated = true;
                app.IsAccelerating = false;
                SaveGame(app);
            }
        }
    }

    async Task<GameInfoDialogAction> ShowRegionPickerAsync(XunYouGameViewModel app)
    {
        const string SaveOnly = "save-only";
        var root = AvaloniaWindowManagerImpl.GetWindowTopLevel();
        if (root == null)
            return GameInfoDialogAction.Cancel;

        using var vm = new GameInfoPageViewModel(app, allowSaveOnly: !app.IsAccelerated, showInlineActions: false);
        var view = new GameInfoPage
        {
            ViewModel = vm,
            DataContext = vm,
            Height = root.Bounds.Height > 0 ? Math.Clamp(root.Bounds.Height - 220, 300, 450) : 420,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };

        var title = string.Format(Strings.L10nAccel_102, app.Name);
        var dialog = new TaskDialogEx
        {
            Title = title,
            Header = title,
            Content = view,
            XamlRoot = root,
            FooterVisibility = TaskDialogFooterVisibility.Never,
        };
        dialog.Classes.Add("disableScroll");
        dialog.Classes.Add("wide");
        var confirm = new TaskDialogButton(Strings.GameAccelerator_AreaPicker_ConfirmAccelerate, TaskDialogStandardResult.OK)
        {
            IsEnabled = vm.CanConfirm,
        };
        dialog.Buttons.Add(confirm);
        var saveOnly = vm.AllowSaveOnly ? new TaskDialogButton(Strings.GameAccelerator_AreaPicker_SaveOnly, SaveOnly)
        {
            IsEnabled = vm.CanConfirm,
        } : null;
        if (saveOnly != null)
            dialog.Buttons.Add(saveOnly);
        dialog.Buttons.Add(new TaskDialogButton(Strings.Cancel, TaskDialogStandardResult.Cancel));

        void UpdateButtons(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName != nameof(GameInfoPageViewModel.CanConfirm))
                return;
            confirm.IsEnabled = vm.CanConfirm;
            if (saveOnly != null)
                saveOnly.IsEnabled = vm.CanConfirm;
        }

        object? result = null;
        vm.PropertyChanged += UpdateButtons;
        try
        {
            result = await dialog.ShowAsync(true);
        }
        catch (NullReferenceException) when (result != null)
        {
        }
        finally
        {
            vm.PropertyChanged -= UpdateButtons;
        }

        vm.Complete(result switch
        {
            TaskDialogStandardResult.OK => GameInfoDialogAction.SaveAndAccelerate,
            SaveOnly => GameInfoDialogAction.SaveOnly,
            _ => GameInfoDialogAction.Cancel,
        }, close: false);
        return vm.ResultAction;
    }

    public async Task RefreshXYAccelState()
    {
        var result = await Ioc.Get<IAcceleratorService>().XY_GetAccelStateEx();
        if (result.HandleUI(out var content))
        {
            XYAccelState = content;
        }
    }

    public async Task GameLaunch(XunYouGameViewModel app)
    {
        var result = await Ioc.Get<IAcceleratorService>().XY_StartGame();
        if (result.HandleUI(out var r))
        {
            if (r == XunYouStartGameCode.失败)
            {
                Toast.Show(ToastIcon.Error, string.Format(Strings.L10nAccel_119, app.Name));
            }
        }
    }

    public async Task ShowXunYouWindow(bool showHide)
    {
        //if (UserService.Current.User?.WattOpenId != null)
        //    await Ioc.Get<IAcceleratorService>().XY_StartEx2(
        //                            UserService.Current.User.WattOpenId,
        //                            UserService.Current.User.NickName, 0, 0, 0);

        var result = await Ioc.Get<IAcceleratorService>().XY_ShowWinodw(showHide);
    }
}
