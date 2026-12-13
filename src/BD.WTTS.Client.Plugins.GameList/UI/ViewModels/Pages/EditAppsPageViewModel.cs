using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace BD.WTTS.UI.ViewModels;

public sealed partial class EditAppsPageViewModel : ViewModelBase
{
    public static string DisplayName => Strings.GameList_EditedAppsSaveManger;

    readonly Dictionary<uint, EditAppTreeItemViewModel> editedGames = [];
    readonly SerialDisposable edits = new();
    HashSet<uint>? expandedIds;

    public IReadOnlyList<EditAppTreeItemViewModel> FilteredGames { get; private set; } = [];
    public int TotalEditedGamesCount => editedGames.Count;
    public int TotalChangeCount => BasicChangeCount + LaunchChangeCount;
    public int BasicChangeCount { get; private set; }
    public int LaunchChangeCount { get; private set; }
    public bool HasEditedApps => TotalEditedGamesCount > 0;
    public bool HasVisibleGames => FilteredGames.Count > 0;
    public bool CanApply => HasEditedApps && !IsApplying;
    public string GameCountSummary => FilterIndex > 0 || !string.IsNullOrWhiteSpace(SearchText)
        ? string.Format(Strings.L10nGames_EditFilteredGamesSummary, TotalEditedGamesCount, FilteredGames.Count)
        : string.Format(Strings.L10nGames_EditGamesSummary, TotalEditedGamesCount);
    public string ChangeCountSummary => string.Format(Strings.L10nGames_EditChangesSummary,
        TotalChangeCount, BasicChangeCount, LaunchChangeCount);
    public string EmptyMessage => HasEditedApps ? Strings.L10nGames_EditNoMatches : Strings.L10nGames_EditEmpty;

    public string[] Filters { get; } =
        [Strings.L10nGames_EditFilterAll, Strings.L10nGames_EditFilterBasic, Strings.L10nGames_EditFilterLaunch];
    public string[] SortOptions { get; } =
        [Strings.L10nGames_EditSortCount, Strings.L10nGames_EditSortName, Strings.L10nGames_EditSortAppId];

    [Reactive] public partial string? SearchText { get; set; }
    [Reactive] public partial int FilterIndex { get; set; }
    [Reactive] public partial int SortIndex { get; set; }
    [Reactive] public partial bool IsExportingBackup { get; private set; }
    [Reactive] public partial bool IsApplying { get; private set; }

    public ICommand ApplyToSteamCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand ExportCommand { get; }
    public ICommand ImportCommand { get; }
    public ICommand ExpandAllCommand { get; }
    public ICommand CollapseAllCommand { get; }

    public EditAppsPageViewModel()
    {
        ApplyToSteamCommand = ReactiveCommand.CreateFromTask(SaveSteamEditedApps,
            this.WhenAnyValue(vm => vm.CanApply));
        RefreshCommand = ReactiveCommand.CreateFromTask(SteamConnectService.Current.RefreshGamesListAsync);
        ExportCommand = ReactiveCommand.CreateFromTask(ExportSteamEditedAppsBackup);
        ImportCommand = ReactiveCommand.CreateFromTask(ImportSteamEditedAppsBackup);
        ExpandAllCommand = ReactiveCommand.Create(() => SetAllExpanded(true));
        CollapseAllCommand = ReactiveCommand.Create(() => SetAllExpanded(false));

        this.WhenAnyValue(vm => vm.SearchText, vm => vm.FilterIndex, vm => vm.SortIndex)
            .Skip(1)
            .Subscribe(_ => UpdateVisibleGames())
            .AddTo(this);
        this.WhenAnyValue(vm => vm.IsApplying).Skip(1)
            .Subscribe(_ => this.RaisePropertyChanged(nameof(CanApply)))
            .AddTo(this);

        edits.AddTo(this);
        ConnectEdits();
    }

    void ConnectEdits()
    {
        if (edits.Disposable != null || Disposed) return;
        edits.Disposable = SteamConnectService.Current.SteamApps.Connect(static app => app.IsEdited)
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .Subscribe(UpdateEditedGames);
    }

    public override void Activation()
    {
        base.Activation();
        ConnectEdits();
    }

    public override void Deactivation()
    {
        edits.Disposable = null;
        expandedIds = editedGames.Where(x => x.Value.IsExpanded).Select(x => x.Key).ToHashSet();
        editedGames.Clear();
        UpdateCounts();
        base.Deactivation();
    }

    void UpdateEditedGames(IChangeSet<SteamApp, uint> changes)
    {
        foreach (var change in changes)
        {
            if (change.Reason == ChangeReason.Remove)
            {
                editedGames.Remove(change.Key);
                continue;
            }

            var expanded = editedGames.TryGetValue(change.Key, out var previous)
                ? previous.IsExpanded
                : expandedIds?.Remove(change.Key) == true;
            editedGames[change.Key] = new(change.Current, EditAppDiffBuilder.Build(change.Current), expanded);
        }

        UpdateCounts();
    }

    void UpdateCounts()
    {
        BasicChangeCount = editedGames.Values.Sum(game => game.BasicChangeCount);
        LaunchChangeCount = editedGames.Values.Sum(game => game.LaunchChangeCount);
        this.RaisePropertyChanged(nameof(TotalEditedGamesCount));
        this.RaisePropertyChanged(nameof(BasicChangeCount));
        this.RaisePropertyChanged(nameof(LaunchChangeCount));
        this.RaisePropertyChanged(nameof(TotalChangeCount));
        this.RaisePropertyChanged(nameof(ChangeCountSummary));
        this.RaisePropertyChanged(nameof(HasEditedApps));
        this.RaisePropertyChanged(nameof(CanApply));
        this.RaisePropertyChanged(nameof(EmptyMessage));
        UpdateVisibleGames();
    }

    void UpdateVisibleGames()
    {
        FilteredGames = EditAppListQuery.SelectVisible(editedGames.Values, SearchText,
            (EditAppFilter)FilterIndex, (EditAppSort)SortIndex);
        this.RaisePropertyChanged(nameof(FilteredGames));
        this.RaisePropertyChanged(nameof(HasVisibleGames));
        this.RaisePropertyChanged(nameof(GameCountSummary));
    }

    void SetAllExpanded(bool expanded)
    {
        foreach (var game in FilteredGames)
            game.IsExpanded = expanded;
    }

    async Task SaveSteamEditedApps()
    {
        if (!CanApply)
            return;

        IsApplying = true;
        try
        {
            await SteamAppEditApplyHelper.Shared.ApplyAppInfoEditsAsync();
        }
        finally
        {
            IsApplying = false;
        }
    }

    internal Task UndoEditAsync(SteamApp app) =>
        SteamConnectService.Current.SaveGameAppEditAsync(app, new SteamAppEdit());

    public async Task ExportSteamEditedAppsBackup()
    {
        if (IsExportingBackup)
        {
            return;
        }

        try
        {
            IsExportingBackup = true;
            var edits = await Task.Run(() => ISteamService.Instance.GetAppInfoEdits()
                .Where(entry => !entry.Value.IsEmpty).ToDictionary(entry => entry.Key, entry => entry.Value));
            if (edits.Count == 0)
            {
                Toast.Show(ToastIcon.Warning, Strings.L10nGames_ExportEmpty);
                return;
            }

            var result = await FilePicker2.SaveAsync(new PickOptions
            {
                PickerTitle = Strings.L10nGames_ExportTitle,
                InitialFileName = $"steam-edited-apps-{DateTime.Now:yyyyMMddHHmmss}.stmbak",
            });
            if (result == null)
                return;

            using var stream = result.OpenWrite();
            await Task.Run(() => SteamAppEditBackup.Write(stream, edits));
            await stream.FlushAsync();

            Toast.Show(ToastIcon.Success, string.Format(Strings.L10nGames_ExportSuccess, edits.Count));
        }
        catch
        {
            Toast.Show(ToastIcon.Error, Strings.L10nGames_ExportFailed);
        }
        finally
        {
            IsExportingBackup = false;
        }
    }

    public async Task ImportSteamEditedAppsBackup()
    {
        try
        {
            var file = await FilePicker2.PickAsync(new PickOptions
            {
                PickerTitle = Strings.L10nGames_ImportTitle,
            });
            if (file == null)
                return;

            await using var stream = await file.OpenReadAsync();
            var edits = await Task.Run(() => SteamAppEditBackup.Read(stream));
            if (edits.Count == 0)
            {
                Toast.Show(ToastIcon.Warning, Strings.L10nGames_ImportEmpty);
                return;
            }

            var applyCount = await SteamConnectService.Current.ImportGameAppEditsAsync(edits);
            if (applyCount <= 0)
            {
                Toast.Show(ToastIcon.Warning, Strings.L10nGames_ImportNoMatches);
                return;
            }

            Toast.Show(ToastIcon.Success, string.Format(Strings.L10nGames_ImportSuccess, applyCount));
        }
        catch
        {
            Toast.Show(ToastIcon.Error, Strings.L10nGames_ImportFailed);
        }
    }
}
