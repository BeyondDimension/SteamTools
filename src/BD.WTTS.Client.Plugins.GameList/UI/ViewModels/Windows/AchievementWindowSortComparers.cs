namespace BD.WTTS.UI.ViewModels;

internal static class AchievementWindowSortComparers
{
    public static Comparer<AchievementInfo> AchievementName { get; } = Comparer<AchievementInfo>.Create(static (left, right) =>
    {
        var result = StringComparer.CurrentCultureIgnoreCase.Compare(left.Name, right.Name);
        return result != 0 ? result : StringComparer.Ordinal.Compare(left.Id, right.Id);
    });

    public static Comparer<AchievementInfo> Unlocked { get; } = Comparer<AchievementInfo>.Create(static (left, right) =>
    {
        var result = right.IsChecked.CompareTo(left.IsChecked);
        if (result != 0) return result;

        result = right.UnlockTimeUnix.CompareTo(left.UnlockTimeUnix);
        return result != 0 ? result : AchievementName.Compare(left, right);
    });

    public static Comparer<AchievementInfo> AchievementDescription { get; } = Comparer<AchievementInfo>.Create(static (left, right) =>
    {
        var result = StringComparer.CurrentCultureIgnoreCase.Compare(left.Description, right.Description);
        return result != 0 ? result : AchievementName.Compare(left, right);
    });

    public static Comparer<StatInfo> StatId { get; } = Comparer<StatInfo>.Create(static (left, right) =>
    {
        var result = StringComparer.OrdinalIgnoreCase.Compare(left.Id, right.Id);
        return result != 0 ? result : StringComparer.Ordinal.Compare(left.Id, right.Id);
    });

    public static Comparer<StatInfo> StatName { get; } = Comparer<StatInfo>.Create(static (left, right) =>
    {
        var result = StringComparer.CurrentCultureIgnoreCase.Compare(left.DisplayName, right.DisplayName);
        return result != 0 ? result : StatId.Compare(left, right);
    });

    public static Comparer<StatInfo> StatValue { get; } = Comparer<StatInfo>.Create(static (left, right) =>
    {
        var result = NumericValue(left).CompareTo(NumericValue(right));
        return result != 0 ? result : StatId.Compare(left, right);
    });

    public static Comparer<StatInfo> StatExtra { get; } = Comparer<StatInfo>.Create(static (left, right) =>
    {
        var result = StringComparer.CurrentCultureIgnoreCase.Compare(left.Extra, right.Extra);
        return result != 0 ? result : StatId.Compare(left, right);
    });

    // Widen both Steam stat types to double so mixed rows compare without losing integer precision.
    static double NumericValue(StatInfo stat) => stat switch
    {
        IntStatInfo integer => integer.IntValue,
        FloatStatInfo real => real.FloatValue,
        _ => double.NaN,
    };
}
