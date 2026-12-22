using BD.WTTS.Helpers;
using System.Reactive;

namespace BD.WTTS.UI.ViewModels;

public sealed partial class GameLibraryItemViewModel : ReactiveObject
{
    public GameLibraryItemViewModel(GameAcceleratorCatalogHelper.CatalogEntry entry, bool isAdded)
    {
        Model = entry.Game;
        IsHot = entry.IsHot;
        IsAdded = isAdded;

        PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(IsAdded))
                this.RaisePropertyChanged(nameof(IsNotAdded));
        };
    }

    public XunYouGame Model { get; }
    public int Id => Model.Id;
    public string Name => Model.Name ?? string.Empty;
    public string IconUrl => Model.IconUrl ?? string.Empty;
    public bool IsHot { get; }

    [Reactive]
    public partial bool IsAdded { get; set; }

    public bool IsNotAdded => !IsAdded;
}

public sealed partial class GameLibraryDialogViewModel : WindowViewModel
{
    readonly GameAcceleratorService service = GameAcceleratorService.Current;
    readonly Dictionary<string, string[]> pinyinCache = new(StringComparer.Ordinal);
    readonly Subject<Unit> filterRequests = new();
    IReadOnlyList<GameAcceleratorCatalogHelper.CatalogEntry> entries = [];
    IReadOnlyDictionary<int, GameLibraryItemViewModel> items = new Dictionary<int, GameLibraryItemViewModel>();
    HashSet<int> addedIds;
    int selectedCategoryIndex;
    int categoryTotalCount;
    int addedCount;

    public GameLibraryDialogViewModel(string? initialSearchText = null, int initialCategoryIndex = 0)
    {
        SearchText = initialSearchText ?? string.Empty;
        SelectedCategoryIndex = initialCategoryIndex;
        IsLoading = service.IsLoadingCatalog;
        addedIds = service.Games.Keys.ToHashSet();

        RefreshCommand = ReactiveCommand.CreateFromTask(() => service.EnsureCatalogLoadedAsync(forceRefresh: true)).AddTo(this);
        ClearSearchCommand = ReactiveCommand.Create(() => { SearchText = string.Empty; }).AddTo(this);
        AddGameCommand = ReactiveCommand.Create<GameLibraryItemViewModel>(item => { AddGame(item); }).AddTo(this);
        AddAndAccelerateCommand = ReactiveCommand.Create<GameLibraryItemViewModel>(item =>
        {
            if (PendingAccelerateGame != null)
                return;

            PendingAccelerateGame = AddGame(item);
            if (PendingAccelerateGame != null)
                RequestClose?.Invoke();
        }).AddTo(this);

        filterRequests.AddTo(this);
        Observable.Switch(filterRequests.Select(_ => FilterItems()))
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .Subscribe(result =>
            {
                FilteredItems = result.Items;
                categoryTotalCount = result.CategoryTotalCount;
                addedCount = result.AddedCount;
                this.RaisePropertyChanged(nameof(FilteredItems));
                this.RaisePropertyChanged(nameof(HasFilteredItems));
                this.RaisePropertyChanged(nameof(IsEmpty));
                this.RaisePropertyChanged(nameof(CountSummary));
            }).AddTo(this);

        this.ObserveValue(nameof(SearchText), static vm => vm.SearchText).Skip(1)
            .Do(_ => this.RaisePropertyChanged(nameof(HasSearchText)))
            .Throttle(TimeSpan.FromMilliseconds(120))
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .Subscribe(_ => RequestFilter()).AddTo(this);
        Observable.Merge(
            this.ObserveValue(nameof(SelectedCategoryIndex), static vm => vm.SelectedCategoryIndex).Skip(1).Select(static _ => Unit.Default),
            this.ObserveValue(nameof(HideAdded), static vm => vm.HideAdded).Skip(1).Select(static _ => Unit.Default))
            .Subscribe(_ => RequestFilter()).AddTo(this);

        service.Games.Connect().ObserveOn(RxSchedulers.MainThreadScheduler)
            .Subscribe(_ => SyncAddedGames()).AddTo(this);

        service.ObserveValue(nameof(service.IsLoadingCatalog), static value => value.IsLoadingCatalog).Skip(1)
            .ObserveOn(RxSchedulers.MainThreadScheduler).Subscribe(loading =>
            {
                IsLoading = loading;
                this.RaisePropertyChanged(nameof(IsEmpty));
                if (!loading)
                    RebuildCatalog();
            }).AddTo(this);

        RebuildCatalog();
        _ = service.EnsureCatalogLoadedAsync();
    }

    [Reactive]
    public partial string SearchText { get; set; }

    public int SelectedCategoryIndex
    {
        get => selectedCategoryIndex;
        set => this.RaiseAndSetIfChanged(ref selectedCategoryIndex, Math.Clamp(value, 0, 1));
    }

    [Reactive]
    public partial bool HideAdded { get; set; }

    [Reactive]
    public partial bool IsLoading { get; set; }

    public bool HasSearchText => !string.IsNullOrWhiteSpace(SearchText);
    public IReadOnlyList<GameLibraryItemViewModel> FilteredItems { get; private set; } = [];
    public bool HasFilteredItems => FilteredItems.Count > 0;
    public bool IsEmpty => !IsLoading && !HasFilteredItems;
    public string CountSummary => string.Format(
        Strings.GameAccelerator_Library_CountFormat, FilteredItems.Count, categoryTotalCount, addedCount);
    public XunYouGameViewModel? PendingAccelerateGame { get; private set; }
    public event Action? RequestClose;

    public ICommand RefreshCommand { get; }
    public ICommand ClearSearchCommand { get; }
    public ICommand AddGameCommand { get; }
    public ICommand AddAndAccelerateCommand { get; }

    void RebuildCatalog()
    {
        entries = GameAcceleratorCatalogHelper.BuildCatalogEntries(service.AllGames, service.HotGames);
        items = entries.ToDictionary(static entry => entry.Game.Id,
            entry => new GameLibraryItemViewModel(entry, addedIds.Contains(entry.Game.Id)));
        RequestFilter();
    }

    XunYouGameViewModel? AddGame(GameLibraryItemViewModel? item)
    {
        if (item == null)
            return null;

        var game = service.AddOrGetMyGame(item.Model, showToast: !item.IsAdded);
        item.IsAdded = true;
        return game;
    }

    void SyncAddedGames()
    {
        var ids = service.Games.Keys.ToHashSet();
        if (ids.SetEquals(addedIds))
            return;

        foreach (var id in ids.Except(addedIds))
            if (items.TryGetValue(id, out var item))
                item.IsAdded = true;
        foreach (var id in addedIds.Except(ids))
            if (items.TryGetValue(id, out var item))
                item.IsAdded = false;

        addedIds = ids;
        RequestFilter();
    }

    void RequestFilter() => filterRequests.OnNext(Unit.Default);

    IObservable<FilterResult> FilterItems()
    {
        var catalog = entries;
        var itemLookup = items;
        var added = addedIds;
        var category = SelectedCategoryIndex;
        var hideAdded = HideAdded;
        var query = SearchText;

        return Observable.FromAsync(token => Task.Run(() =>
        {
            var categoryEntries = GameAcceleratorCatalogHelper.SelectCategory(catalog, category).ToArray();
            var filtered = GameAcceleratorCatalogHelper.FilterCatalogEntries(
                catalog, category, hideAdded, added, query, pinyinCache, token);
            return new FilterResult(filtered.Select(entry => itemLookup[entry.Game.Id]).ToArray(),
                categoryEntries.Length, categoryEntries.Count(entry => added.Contains(entry.Game.Id)));
        }, token));
    }

    sealed record FilterResult(IReadOnlyList<GameLibraryItemViewModel> Items, int CategoryTotalCount, int AddedCount);
}
