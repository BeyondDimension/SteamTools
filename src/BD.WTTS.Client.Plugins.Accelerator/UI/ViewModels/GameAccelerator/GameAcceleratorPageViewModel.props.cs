using BD.WTTS.Helpers;

namespace BD.WTTS.UI.ViewModels;

public sealed partial class GameAcceleratorPageViewModel : TabItemViewModel
{
    public override string Name => Strings.GameAccelerator;

    public ReadOnlyObservableCollection<XunYouGameViewModel> FilteredGames { get; }

    public ReadOnlyObservableCollection<XunYouGameViewModel> Games => FilteredGames;

    [Reactive]
    public partial string SearchText { get; set; } = string.Empty;

    [Reactive]
    public partial int SelectedFilterIndex { get; set; }

    public int TotalGamesCount => allGames.Count;
    public int RecentGamesCount => allGames.Count(GameAcceleratorCatalogHelper.IsRecent);
    public int FilteredGamesCount => FilteredGames.Count;
    public bool HasAnyGames => TotalGamesCount > 0;
    public bool HasSearchText => !string.IsNullOrWhiteSpace(SearchText);
    public bool HasFilteredGames => FilteredGamesCount > 0;
    public bool IsFilteredEmpty => !service.IsLoadingGames && HasAnyGames && !HasFilteredGames;
    public bool IsCompletelyEmpty => !service.IsLoadingGames && !HasAnyGames;
    public bool HasQuickPickHotGames => QuickPickHotGames.Count > 0;
    public string AllFilterLabel => $"{Strings.GameAccelerator_Filter_All} ({TotalGamesCount})";
    public string RecentFilterLabel => $"{Strings.GameAccelerator_Filter_Recent} ({RecentGamesCount})";
    public string SummaryText => HasSearchText
        ? string.Format(Strings.GameAccelerator_MyGames_SearchSummaryFormat, SearchText.Trim(), FilteredGamesCount, TotalGamesCount)
        : string.Format(Strings.GameAccelerator_MyGames_SummaryFormat, FilteredGamesCount);

    public ObservableCollection<XunYouGame> QuickPickHotGames { get; } = [];
    public Func<GameLibraryDialogViewModel, Task<XunYouGameViewModel?>>? ShowGameLibraryDialogAsync { get; set; }
    public ICommand OpenGameLibraryCommand { get; }
    public ICommand SearchCurrentQueryInLibraryCommand { get; }
    public ICommand ClearSearchCommand { get; }
    public ICommand ClearFilterCommand { get; }
    public ICommand QuickAddHotGameCommand { get; }
}
