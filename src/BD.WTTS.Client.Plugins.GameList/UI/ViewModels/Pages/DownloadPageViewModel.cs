namespace BD.WTTS.UI.ViewModels;

public sealed class DownloadPageViewModel : ViewModelBase
{
    public static string DisplayName => Strings.GameList_SteamShutdown;

    private readonly ReadOnlyObservableCollection<SteamApp> _DownloadingApps;
    readonly ObservableCollectionExtended<SteamApp> downloads = [];
    readonly SerialDisposable downloadSubscription = new();
    private bool? isAllCheck;
    private bool changingSelection;

    public SteamConnectService SteamConnection { get; } = SteamConnectService.Current;

    public ReadOnlyObservableCollection<SteamApp> DownloadingApps => _DownloadingApps;

    public bool? IsAllCheck
    {
        get => isAllCheck;
        set
        {
            if (isAllCheck == value || value is not bool watch) return;

            changingSelection = true;
            try
            {
                foreach (var app in DownloadingApps)
                    if (app.IsWatchDownloading != watch)
                        app.IsWatchDownloading = watch;
            }
            finally
            {
                changingSelection = false;
                UpdateSelectionState();
            }
        }
    }

    public DownloadPageViewModel()
    {
        _DownloadingApps = new(downloads);
        downloadSubscription.AddTo(this);
        ConnectDownloads();
    }

    void ConnectDownloads()
    {
        if (downloadSubscription.Disposable != null || Disposed) return;
        var items = SteamConnection.DownloadApps
           .Connect()
           .Filter(p => p.IsDownloading)
           .ObserveOn(RxSchedulers.MainThreadScheduler)
           .SortAndBind(downloads, GameListDisplayHelper.CreateSortComparer(1))
           .Subscribe();

        var watches = DownloadingApps.ToObservableChangeSet()
            .AutoRefreshOnObservable(static app => app.ObserveValue(nameof(app.IsWatchDownloading), static x => x.IsWatchDownloading).Skip(1))
            .Subscribe(changes =>
            {
                var watchedIds = SteamConnection.WatchDownloadingSteamAppIds;
                foreach (var change in changes)
                {
                    // A finished download can leave this list before the service checks the watched ID.
                    // Collection changes only affect the checkbox presentation, not the watch list.
                    if (change.Reason != ListChangeReason.Refresh) continue;
                    var app = change.Item.Current;
                    if (app.IsWatchDownloading)
                        watchedIds.Add(app.AppId);
                    else
                        watchedIds.Remove(app.AppId);
                }
                if (!changingSelection)
                    UpdateSelectionState();
            });
        downloadSubscription.Disposable = new CompositeDisposable(items, watches);
        UpdateSelectionState();
    }

    private void UpdateSelectionState()
    {
        var selected = 0;
        foreach (var app in DownloadingApps)
            if (app.IsWatchDownloading) selected++;
        this.RaiseAndSetIfChanged(ref isAllCheck, selected == 0 ? false : selected == DownloadingApps.Count ? true : null, nameof(IsAllCheck));
    }

    public override void Activation()
    {
        base.Activation();
        ConnectDownloads();
        Task2.InBackground(() =>
        {
            if (!SteamConnection.IsWatchSteamDownloading)
                SteamConnection.InitializeDownloadGameList();
        });
    }

    public override void Deactivation()
    {
        downloadSubscription.Disposable = null;
        downloads.Clear();
        base.Deactivation();
    }
}
