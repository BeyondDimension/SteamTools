extern alias GameList;

using BD.SteamClient.Models;
using Comparers = GameList::BD.WTTS.UI.ViewModels.AchievementWindowSortComparers;

namespace BD.WTTS.UnitTest;

public sealed class AchievementWindowSortComparerTest
{
    [Test]
    public void UnlockedSortGroupsCheckedRowsAndBreaksTiesByTimeThenName()
    {
        AchievementInfo[] rows =
        [
            new() { Id = "checked-older", Name = "Aardvark", IsChecked = true, UnlockTimeUnix = 80 },
            new() { Id = "unchecked-later", Name = "Zulu", UnlockTimeUnix = 200 },
            new() { Id = "checked-zulu", Name = "Zulu", IsChecked = true, UnlockTimeUnix = 100 },
            new() { Id = "unchecked-earlier", Name = "Alpha" },
            new() { Id = "checked-alpha", Name = "alpha", IsChecked = true, UnlockTimeUnix = 100 },
        ];

        Assert.That(rows.Order(Comparers.Unlocked).Select(row => row.Id), Is.EqualTo(new[]
        {
            "checked-alpha", "checked-zulu", "checked-older", "unchecked-later", "unchecked-earlier",
        }));
    }

    [Test]
    public void AchievementNameSortIgnoresCaseAndBreaksTiesById()
    {
        AchievementInfo[] rows =
        [
            new() { Id = "b", Name = "ALPHA" },
            new() { Id = "z", Name = "Zulu" },
            new() { Id = "a", Name = "alpha" },
            new() { Id = "unnamed" },
        ];

        Assert.That(rows.Order(Comparers.AchievementName).Select(row => row.Id),
            Is.EqualTo(new[] { "unnamed", "a", "b", "z" }));
    }

    [Test]
    public void AchievementDescriptionSortIgnoresCaseAndBreaksTiesByName()
    {
        AchievementInfo[] rows =
        [
            new() { Id = "a", Name = "Zulu", Description = "TASK" },
            new() { Id = "b", Name = "alpha", Description = "task" },
            new() { Id = "c", Name = "Beta", Description = "Another" },
            new() { Id = "undescribed", Name = "Desert" },
        ];

        Assert.That(rows.Order(Comparers.AchievementDescription).Select(row => row.Id),
            Is.EqualTo(new[] { "undescribed", "c", "b", "a" }));
    }

    [Test]
    public void StatIdSortOrdersIdentifiersWithoutCaseAndBreaksCaseTiesOrdinally()
    {
        StatInfo[] rows = [new IntStatInfo { Id = "z" }, new FloatStatInfo { Id = "a" }, new IntStatInfo { Id = "A" }];

        Assert.That(rows.Order(Comparers.StatId).Select(row => row.Id), Is.EqualTo(new[] { "A", "a", "z" }));
    }

    [Test]
    public void StatNameSortUsesDisplayNameAndBreaksTiesById()
    {
        StatInfo[] rows =
        [
            new IntStatInfo { Id = "b", DisplayName = "ALPHA" },
            new FloatStatInfo { Id = "a", DisplayName = "Zulu" },
            new IntStatInfo { Id = "c", DisplayName = "alpha" },
        ];

        Assert.That(rows.Order(Comparers.StatName).Select(row => row.Id), Is.EqualTo(new[] { "b", "c", "a" }));
    }

    [Test]
    public void StatValueSortComparesIntegersAndFloatsNumericallyWithoutRoundingIntegers()
    {
        StatInfo[] rows =
        [
            new IntStatInfo { Id = "a-large-int", IntValue = 16_777_217 },
            new IntStatInfo { Id = "ten", IntValue = 10 },
            new FloatStatInfo { Id = "negative", FloatValue = -1.25f },
            new FloatStatInfo { Id = "z-large-float", FloatValue = 16_777_216f },
            new FloatStatInfo { Id = "fraction", FloatValue = 1.75f },
            new IntStatInfo { Id = "two", IntValue = 2 },
            new FloatStatInfo { Id = "same-as-two", FloatValue = 2f },
        ];

        Assert.That(rows.Order(Comparers.StatValue).Select(row => row.Id), Is.EqualTo(new[]
        {
            "negative", "fraction", "same-as-two", "two", "ten", "z-large-float", "a-large-int",
        }));
    }

    [Test]
    public void StatExtraSortOrdersFlagTextAndBreaksTiesById()
    {
        StatInfo[] rows =
        [
            new IntStatInfo { Id = "z-none" },
            new FloatStatInfo { Id = "increment", IsIncrementOnly = true },
            new IntStatInfo { Id = "protected", Permission = 2 },
            new IntStatInfo { Id = "unknown", Permission = 4 },
            new FloatStatInfo { Id = "a-none" },
        ];

        Assert.That(rows.Order(Comparers.StatExtra).Select(row => row.Id),
            Is.EqualTo(new[] { "increment", "a-none", "z-none", "protected", "unknown" }));
    }
}
