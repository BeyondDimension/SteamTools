using System.ComponentModel;
using System.Globalization;
using BD.SteamClient.Models;
using BD.WTTS.Client.Resources;

namespace BD.WTTS.UI.ViewModels;

public sealed class EditAppTreeItemViewModel : INotifyPropertyChanged
{
    bool isExpanded;

    internal EditAppTreeItemViewModel(SteamApp app, EditAppDiff diff, bool isExpanded = false)
    {
        App = app;
        DisplayName = app.DisplayName;
        IsInstalled = app.IsInstalled;
        this.isExpanded = isExpanded;
        BasicChanges = diff.Basic.Select(change => new BasicEditRowViewModel(change)).ToArray();
        LaunchChanges = diff.Launch.Select(change => new LaunchEditRowViewModel(change)).ToArray();
        LaunchChangeCount = diff.Launch.Count(change => change.Status != LaunchEditStatus.Unchanged);

        var changedFields = BasicChanges.Select(change => change.Label).ToList();
        if (HasLaunchChanges)
            changedFields.Add(string.Format(Strings.L10nGames_EditLaunchSummary, LaunchChangeCount));
        ChangedFieldsSummary = string.Join(Strings.L10nGames_EditFieldSeparator, changedFields);
    }

    public SteamApp App { get; }
    public uint AppId => App.AppId;
    public string DisplayName { get; }
    public bool IsInstalled { get; }
    public string InstallStatus => IsInstalled ? Strings.GameList_Saves_Installed : Strings.GameList_Saves_NotInstalled;
    public IReadOnlyList<BasicEditRowViewModel> BasicChanges { get; }
    public IReadOnlyList<LaunchEditRowViewModel> LaunchChanges { get; }
    public int BasicChangeCount => BasicChanges.Count;
    public int LaunchChangeCount { get; }
    public int ChangeCount => BasicChangeCount + LaunchChangeCount;
    public bool HasBasicChanges => BasicChangeCount > 0;
    public bool HasLaunchChanges => LaunchChangeCount > 0;
    public string ChangedFieldsSummary { get; }
    public string Metadata => string.Format(Strings.L10nGames_EditMetadata, AppId, ChangedFieldsSummary);
    public string ChangeBadge => string.Format(Strings.L10nGames_EditCountBadge, ChangeCount);
    public string BasicChangeBadge => string.Format(Strings.L10nGames_EditBranchCount, BasicChangeCount);
    public string LaunchChangeBadge => string.Format(Strings.L10nGames_EditBranchCount, LaunchChangeCount);
    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsExpanded
    {
        get => isExpanded;
        set
        {
            if (isExpanded == value)
                return;

            isExpanded = value;
            PropertyChanged?.Invoke(this, new(nameof(IsExpanded)));
        }
    }

    internal bool Matches(string term) =>
        DisplayName.Contains(term, StringComparison.CurrentCultureIgnoreCase)
        || AppId.ToString(CultureInfo.InvariantCulture).Contains(term, StringComparison.Ordinal)
        || ChangedFieldsSummary.Contains(term, StringComparison.CurrentCultureIgnoreCase)
        || BasicChanges.Any(change => change.Matches(term))
        || LaunchChanges.Any(change => change.Matches(term));
}

public sealed class BasicEditRowViewModel
{
    readonly BasicEditChange change;

    internal BasicEditRowViewModel(BasicEditChange change)
    {
        this.change = change;
        Label = change.Field switch
        {
            EditAppField.Name => Strings.Name,
            EditAppField.SortAs => Strings.SortAs,
            EditAppField.Developer => Strings.Developer,
            EditAppField.Publisher => Strings.Publisher,
            _ => throw new ArgumentOutOfRangeException(nameof(change)),
        };
    }

    public string Label { get; }
    public string OriginalValue => EditAppDiffBuilder.DisplayValue(change.Original, Strings.L10nGames_EditEmptyValue);
    public string NewValue => EditAppDiffBuilder.DisplayValue(change.Current, Strings.L10nGames_EditEmptyValue);

    internal bool Matches(string term) =>
        OriginalValue.Contains(term, StringComparison.CurrentCultureIgnoreCase)
        || NewValue.Contains(term, StringComparison.CurrentCultureIgnoreCase);
}

public sealed class LaunchEditRowViewModel
{
    readonly SteamLaunchEdit item;
    readonly LaunchEditStatus status;

    internal LaunchEditRowViewModel(LaunchEditChange change)
    {
        item = (change.Current ?? change.Original)!.Value;
        status = change.Status;
        CommandSummary = string.Join(" ", new[] { item.Executable, item.Arguments }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
        var sections = new List<string>(2);
        if (change.Original is { } before && !IsUnchanged)
        {
            sections.Add(string.Format(Strings.L10nGames_EditLaunchBefore, change.OriginalIndex + 1)
                + Environment.NewLine + FormatCommand(before));
        }
        if (change.Current is { } after)
        {
            sections.Add(IsUnchanged
                ? FormatCommand(after)
                : string.Format(Strings.L10nGames_EditLaunchAfter, change.CurrentIndex + 1)
                  + Environment.NewLine + FormatCommand(after));
        }
        CommandDetails = string.Join(Environment.NewLine + Environment.NewLine, sections);
    }

    public bool IsAdded => status == LaunchEditStatus.Added;
    public bool IsModified => status == LaunchEditStatus.Modified;
    public bool IsRemoved => status == LaunchEditStatus.Removed;
    public bool IsUnchanged => status == LaunchEditStatus.Unchanged;
    public string StatusLabel => status switch
    {
        LaunchEditStatus.Added => Strings.L10nGames_EditLaunchAdded,
        LaunchEditStatus.Modified => Strings.L10nGames_EditLaunchModified,
        LaunchEditStatus.Removed => Strings.L10nGames_EditLaunchRemoved,
        _ => Strings.L10nGames_EditLaunchUnchanged,
    };

    public string? Label => item.Label;
    public string? WorkingDir => item.WorkingDir;
    public string? Platform => item.Platform;
    public string CommandSummary { get; }
    public string CommandDetails { get; }

    internal bool Matches(string term) =>
        !IsUnchanged && CommandDetails.Contains(term, StringComparison.CurrentCultureIgnoreCase);

    static string Display(string? value) => EditAppDiffBuilder.DisplayValue(value, Strings.L10nGames_EditEmptyValue);

    static string FormatCommand(SteamLaunchEdit item) =>
        string.Format(Strings.L10nGames_EditLaunchCommand, Display(item.Label), Display(item.Executable),
            Display(item.Arguments), Display(item.WorkingDir), Display(item.Platform));
}

internal enum EditAppFilter { All, Basic, Launch }

internal enum EditAppSort { ChangeCount, Name, AppId }

internal static class EditAppListQuery
{
    internal static EditAppTreeItemViewModel[] SelectVisible(
        IEnumerable<EditAppTreeItemViewModel> items, string? searchText, EditAppFilter filter, EditAppSort sort)
    {
        items = filter switch
        {
            EditAppFilter.Basic => items.Where(item => item.HasBasicChanges),
            EditAppFilter.Launch => items.Where(item => item.HasLaunchChanges),
            _ => items,
        };

        if (searchText?.Trim() is { Length: > 0 } term)
            items = items.Where(item => item.Matches(term));

        var ordered = sort switch
        {
            EditAppSort.Name => items.OrderBy(item => item.DisplayName, StringComparer.CurrentCultureIgnoreCase),
            EditAppSort.AppId => items.OrderBy(item => item.AppId),
            _ => items.OrderByDescending(item => item.ChangeCount),
        };
        return ordered.ThenBy(item => item.AppId).ToArray();
    }
}
