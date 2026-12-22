using BD.WTTS.Helpers;

namespace BD.WTTS.UI.ViewModels;

public enum GameInfoDialogAction
{
    Cancel = 0,
    SaveOnly = 1,
    SaveAndAccelerate = 2,
}

public sealed class GameInfoPageViewModel : WindowViewModel
{
    readonly IReadOnlyList<XunYouGameArea> areas;
    readonly Dictionary<string, string[]> pinyinCache = new(StringComparer.Ordinal);
    string searchText = string.Empty;
    XunYouGameArea? selectedArea;
    XunYouGameServer? selectedServer;
    bool updatingSelection;

    public GameInfoPageViewModel(XunYouGameViewModel xunYouGame, bool allowSaveOnly = true, bool showInlineActions = false)
    {
        XunYouGame = xunYouGame;
        AllowSaveOnly = allowSaveOnly;
        ShowInlineActions = showInlineActions;
        areas = xunYouGame.GameInfo?.Areas ?? [];
        selectedArea = areas.FirstOrDefault(area => area.Id == xunYouGame.SelectedArea?.Id) ?? areas.FirstOrDefault();
        UpdateFilters(updateAreas: true, useSavedServer: true);

        ClearSearchCommand = ReactiveCommand.Create(() => { SearchText = string.Empty; }).AddTo(this);
        SaveOnlyCommand = ReactiveCommand.Create(() => Complete(GameInfoDialogAction.SaveOnly)).AddTo(this);
        ImmediatelyAccelerateCommand = ReactiveCommand.Create(ImmediatelyAccelerate).AddTo(this);
        CancelCommand = ReactiveCommand.Create(() => Complete(GameInfoDialogAction.Cancel)).AddTo(this);
    }

    public XunYouGameViewModel XunYouGame { get; }
    public bool AllowSaveOnly { get; }
    public bool ShowInlineActions { get; }
    public IReadOnlyList<XunYouGameArea> FilteredAreas { get; private set; } = [];
    public IReadOnlyList<XunYouGameServer> FilteredServers { get; private set; } = [];
    public GameInfoDialogAction ResultAction { get; private set; }

    public string SearchText
    {
        get => searchText;
        set
        {
            if (searchText == value)
                return;

            this.RaiseAndSetIfChanged(ref searchText, value);
            this.RaisePropertyChanged(nameof(HasSearchText));
            UpdateFilters(updateAreas: true, useSavedServer: false);
        }
    }

    public XunYouGameArea? SelectedArea
    {
        get => selectedArea;
        set
        {
            if (updatingSelection || ReferenceEquals(selectedArea, value))
                return;

            selectedArea = value;
            UpdateFilters(updateAreas: false, useSavedServer: true);
        }
    }

    public XunYouGameServer? SelectedServer
    {
        get => selectedServer;
        set
        {
            if (updatingSelection || ReferenceEquals(selectedServer, value))
                return;

            this.RaiseAndSetIfChanged(ref selectedServer, value);
            NotifySelection();
        }
    }

    public bool HasSearchText => !string.IsNullOrWhiteSpace(SearchText);
    public bool HasFilteredAreas => FilteredAreas.Count > 0;
    public bool HasFilteredServers => FilteredServers.Count > 0;
    public bool ShowServersPane => SelectedArea is { Servers.Count: > 0 };
    public bool ShowNoServersHint => SelectedArea != null && !ShowServersPane;
    public bool ShowEmptyServersSearch => ShowServersPane && HasSearchText && !HasFilteredServers;
    public string ServersHeaderText => SelectedArea is { } area
        ? string.Format(Strings.GameAccelerator_AreaPicker_ServersCountFormat, area.Name, FilteredServers.Count)
        : Strings.GameAccelerator_AreaPicker_ServersHeader;

    public string SelectionSummaryText => SelectedArea == null
        ? Strings.GameAccelerator_AreaPicker_NoneSelected
        : string.Format(Strings.GameAccelerator_AreaPicker_SelectedFormat,
            string.IsNullOrWhiteSpace(SelectedServer?.Name)
                ? SelectedArea.Name
                : $"{SelectedArea.Name} · {SelectedServer.Name}");

    public bool CanConfirm => SelectedArea != null && FilteredAreas.Contains(SelectedArea)
        && (!ShowServersPane || (SelectedServer != null && FilteredServers.Contains(SelectedServer)));

    public ICommand ClearSearchCommand { get; }
    public ICommand SaveOnlyCommand { get; }
    public ICommand ImmediatelyAccelerateCommand { get; }
    public ICommand CancelCommand { get; }

    bool Matches(string? name) => GameAcceleratorCatalogHelper.MatchesQuery(name, SearchText, pinyinCache);

    void UpdateFilters(bool updateAreas, bool useSavedServer)
    {
        // Replacing an ItemsSource can clear its selection through the two-way binding.
        updatingSelection = true;
        try
        {
            if (updateAreas)
            {
                FilteredAreas = !HasSearchText ? areas : areas.Where(area =>
                    Matches(area.Name) || area.Servers?.Any(server => Matches(server.Name)) == true).ToArray();
                if (selectedArea == null || !FilteredAreas.Contains(selectedArea))
                {
                    selectedArea = FilteredAreas.FirstOrDefault();
                    useSavedServer = true;
                }

                this.RaisePropertyChanged(nameof(FilteredAreas));
                this.RaisePropertyChanged(nameof(HasFilteredAreas));
            }

            var servers = SelectedArea?.Servers ?? [];
            FilteredServers = !HasSearchText || Matches(SelectedArea?.Name)
                ? servers
                : servers.Where(server => Matches(server.Name)).ToArray();

            var preferredServerId = useSavedServer
                ? (SelectedArea?.Id == XunYouGame.SelectedArea?.Id ? XunYouGame.SelectedServer?.Id : null)
                : selectedServer?.Id;
            selectedServer = FilteredServers.FirstOrDefault(server => server.Id == preferredServerId)
                ?? FilteredServers.FirstOrDefault();

            this.RaisePropertyChanged(nameof(FilteredServers));
            this.RaisePropertyChanged(nameof(HasFilteredServers));
            this.RaisePropertyChanged(nameof(ShowServersPane));
            this.RaisePropertyChanged(nameof(ServersHeaderText));
            this.RaisePropertyChanged(nameof(ShowNoServersHint));
            this.RaisePropertyChanged(nameof(ShowEmptyServersSearch));
            this.RaisePropertyChanged(nameof(SelectedArea));
            this.RaisePropertyChanged(nameof(SelectedServer));
            NotifySelection();
        }
        finally
        {
            updatingSelection = false;
        }
    }

    void NotifySelection()
    {
        this.RaisePropertyChanged(nameof(SelectionSummaryText));
        this.RaisePropertyChanged(nameof(CanConfirm));
    }

    public void ApplySelectionToGame()
    {
        if (!CanConfirm)
            return;

        XunYouGame.SelectedArea = SelectedArea;
        XunYouGame.SelectedServer = SelectedServer;
    }

    public void ImmediatelyAccelerate() => Complete(GameInfoDialogAction.SaveAndAccelerate);

    internal void Complete(GameInfoDialogAction action, bool close = true)
    {
        if ((action != GameInfoDialogAction.Cancel && !CanConfirm)
            || (action == GameInfoDialogAction.SaveOnly && !AllowSaveOnly))
            return;

        ResultAction = action;
        this.RaisePropertyChanged(nameof(ResultAction));
        if (action != GameInfoDialogAction.Cancel)
            ApplySelectionToGame();

        if (close)
            Close?.Invoke(action != GameInfoDialogAction.Cancel);
    }
}
