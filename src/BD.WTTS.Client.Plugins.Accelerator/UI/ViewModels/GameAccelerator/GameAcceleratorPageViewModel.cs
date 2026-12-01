using BD.WTTS.Helpers;
using System.Reactive;

namespace BD.WTTS.UI.ViewModels;

public sealed partial class GameAcceleratorPageViewModel
{
    readonly GameAcceleratorService service = GameAcceleratorService.Current;
    readonly Dictionary<string, string[]> pinyinCache = new(StringComparer.Ordinal);
    readonly ReadOnlyObservableCollection<XunYouGameViewModel> allGames;
    bool isGameLibraryOpen;

    public GameAcceleratorPageViewModel()
    {
        OpenGameLibraryCommand = ReactiveCommand.CreateFromTask(() => OpenGameLibraryAsync()).AddTo(this);
        SearchCurrentQueryInLibraryCommand = ReactiveCommand.CreateFromTask(() => OpenGameLibraryAsync(SearchText, 1)).AddTo(this);
        ClearSearchCommand = ReactiveCommand.Create(() => { SearchText = string.Empty; }).AddTo(this);
        ClearFilterCommand = ReactiveCommand.Create(() =>
        {
            SearchText = string.Empty;
            SelectedFilterIndex = 0;
        }).AddTo(this);
        QuickAddHotGameCommand = ReactiveCommand.Create<XunYouGame>(game =>
        {
            if (game != null)
                service.AddOrGetMyGame(game);
        }).AddTo(this);

        var changes = service.Games.Connect()
            .AutoRefreshOnObservable(static game => Observable.Merge(
                game.ObserveValue(nameof(game.IsAccelerating), static value => value.IsAccelerating).Skip(1).Select(static _ => Unit.Default),
                game.ObserveValue(nameof(game.IsAccelerated), static value => value.IsAccelerated).Skip(1).Select(static _ => Unit.Default),
                game.ObserveValue(nameof(game.LastAccelerateTime), static value => value.LastAccelerateTime).Skip(1).Select(static _ => Unit.Default)))
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .Publish();

        changes.Bind(out allGames).Subscribe(_ => NotifyGameCounts()).AddTo(this);
        var filter = Observable.CombineLatest(
            this.ObserveValue(nameof(SearchText), static vm => vm.SearchText),
            this.ObserveValue(nameof(SelectedFilterIndex), static vm => vm.SelectedFilterIndex),
            (query, index) => (Func<XunYouGameViewModel, bool>)(game =>
                GameAcceleratorCatalogHelper.MatchesMyGame(game, index, query, pinyinCache)));

        changes.Filter(filter)
            .SortAndBind(out var filtered, new LastAccelerateTimeComparer())
            .Subscribe(_ => NotifyDisplay()).AddTo(this);
        FilteredGames = filtered;
        changes.Connect().AddTo(this);

        this.ObserveValue(nameof(SearchText), static vm => vm.SearchText).Skip(1).Subscribe(_ =>
        {
            this.RaisePropertyChanged(nameof(HasSearchText));
            NotifyDisplay();
        }).AddTo(this);
        service.ObserveValue(nameof(service.IsLoadingGames), static value => value.IsLoadingGames)
            .Skip(1).ObserveOn(RxSchedulers.MainThreadScheduler).Subscribe(_ => NotifyDisplay()).AddTo(this);
        service.ObserveValue(nameof(service.HotGames), static value => value.HotGames)
            .ObserveOn(RxSchedulers.MainThreadScheduler).Subscribe(games =>
            {
                QuickPickHotGames.Clear();
                foreach (var game in Enumerable.DistinctBy(games ?? [], static game => game.Id).Take(4))
                    QuickPickHotGames.Add(game);
                this.RaisePropertyChanged(nameof(HasQuickPickHotGames));
            }).AddTo(this);
    }

    public async Task OpenGameLibraryAsync(string? initialSearch = null, int? initialCategoryIndex = null)
    {
        if (isGameLibraryOpen || ShowGameLibraryDialogAsync is not { } show)
            return;

        XunYouGameViewModel? pendingGame;
        isGameLibraryOpen = true;
        try
        {
            using var vm = new GameLibraryDialogViewModel(
                initialSearch, initialCategoryIndex ?? (string.IsNullOrWhiteSpace(initialSearch) ? 0 : 1));
            pendingGame = await show(vm);
        }
        finally
        {
            isGameLibraryOpen = false;
        }

        if (pendingGame is { IsActive: false })
            await service.GameAccelerator(pendingGame);
    }

    void NotifyGameCounts()
    {
        this.RaisePropertyChanged(nameof(TotalGamesCount));
        this.RaisePropertyChanged(nameof(RecentGamesCount));
        this.RaisePropertyChanged(nameof(HasAnyGames));
        this.RaisePropertyChanged(nameof(AllFilterLabel));
        this.RaisePropertyChanged(nameof(RecentFilterLabel));
        NotifyDisplay();
    }

    void NotifyDisplay()
    {
        this.RaisePropertyChanged(nameof(FilteredGamesCount));
        this.RaisePropertyChanged(nameof(HasFilteredGames));
        this.RaisePropertyChanged(nameof(IsFilteredEmpty));
        this.RaisePropertyChanged(nameof(IsCompletelyEmpty));
        this.RaisePropertyChanged(nameof(SummaryText));
    }
}
