using BD.SteamClient.Models;

namespace BD.WTTS.UI.ViewModels;

internal enum EditAppField { Name, SortAs, Developer, Publisher }

internal enum LaunchEditStatus { Added, Modified, Removed, Unchanged }

internal sealed record BasicEditChange(EditAppField Field, string Original, string Current);

internal sealed record LaunchEditChange(
    LaunchEditStatus Status, SteamLaunchEdit? Original, SteamLaunchEdit? Current, int? OriginalIndex, int? CurrentIndex);

internal sealed record EditAppDiff(IReadOnlyList<BasicEditChange> Basic, IReadOnlyList<LaunchEditChange> Launch);

internal static class EditAppDiffBuilder
{
    internal static EditAppDiff Build(SteamApp app) => Build(app.GetOriginalEditValues(), SteamAppEdit.Capture(app));

    internal static EditAppDiff Build(SteamAppEdit original, SteamAppEdit current)
    {
        var basic = new List<BasicEditChange>(4);
        AddChange(EditAppField.Name, original.Name, current.Name);
        AddChange(EditAppField.SortAs, original.SortAs, current.SortAs);
        AddChange(EditAppField.Developer, original.Developer, current.Developer);
        AddChange(EditAppField.Publisher, original.Publisher, current.Publisher);
        return new(basic, CompareLaunchItems(original.LaunchItems ?? [], current.LaunchItems ?? []));

        void AddChange(EditAppField field, string? before, string? after)
        {
            before ??= string.Empty;
            after ??= string.Empty;
            if (before != after)
                basic.Add(new(field, before, after));
        }
    }

    internal static string DisplayValue(string? value, string emptyLabel) =>
        string.IsNullOrEmpty(value) ? emptyLabel : value;

    static IReadOnlyList<LaunchEditChange> CompareLaunchItems(SteamLaunchEdit[] original, SteamLaunchEdit[] current)
    {
        if (original.AsSpan().SequenceEqual(current))
            return [];

        var matches = new int?[current.Length];
        var used = new bool[original.Length];
        // Steam flattens launch options into an ordered array without stable IDs.
        Match(static (before, after) => before == after);
        Match(static (before, after) => SameIdentity(before.Label, after.Label)
                                      && SameIdentity(before.Executable, after.Executable));
        Match(static (before, after) => SameIdentity(before.Label, after.Label));
        Match(static (before, after) => SameIdentity(before.Executable, after.Executable));

        var reordered = FindReorderedItems(matches);
        var changes = new List<LaunchEditChange>(Math.Max(original.Length, current.Length));
        for (var i = 0; i < current.Length; i++)
        {
            if (matches[i] is not { } beforeIndex)
                changes.Add(new(LaunchEditStatus.Added, null, current[i], null, i));
            else
            {
                var status = reordered[i] || original[beforeIndex] != current[i]
                    ? LaunchEditStatus.Modified
                    : LaunchEditStatus.Unchanged;
                changes.Add(new(status, original[beforeIndex], current[i], beforeIndex, i));
            }
        }

        for (var i = 0; i < original.Length; i++)
        {
            if (!used[i])
                changes.Add(new(LaunchEditStatus.Removed, original[i], null, i, null));
        }

        return changes;

        void Match(Func<SteamLaunchEdit, SteamLaunchEdit, bool> canMatch)
        {
            for (var i = 0; i < current.Length; i++)
            {
                if (matches[i] != null)
                    continue;

                for (var j = 0; j < original.Length; j++)
                {
                    if (used[j] || !canMatch(original[j], current[i]))
                        continue;

                    matches[i] = j;
                    used[j] = true;
                    break;
                }
            }
        }
    }

    static bool SameIdentity(string? original, string? current) =>
        !string.IsNullOrEmpty(original) && original == current;

    static bool[] FindReorderedItems(int?[] matches)
    {
        var reordered = new bool[matches.Length];
        // Relative order ignores index shifts caused by additions and removals.
        var maxBefore = -1;
        for (var i = 0; i < matches.Length; i++)
        {
            if (matches[i] is not { } index)
                continue;

            reordered[i] = index < maxBefore;
            maxBefore = Math.Max(index, maxBefore);
        }

        var minAfter = int.MaxValue;
        for (var i = matches.Length - 1; i >= 0; i--)
        {
            if (matches[i] is not { } index)
                continue;

            reordered[i] |= index > minAfter;
            minAfter = Math.Min(index, minAfter);
        }

        return reordered;
    }
}
