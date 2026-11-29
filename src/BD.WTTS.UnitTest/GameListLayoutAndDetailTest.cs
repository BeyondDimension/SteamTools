using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using BD.SteamClient.Enums;
using BD.SteamClient.Models;
using BD.WTTS.Enums;
using BD.WTTS.UI.ViewModels;

namespace BD.WTTS.UnitTest;

[TestFixture]
public sealed class GameListLayoutAndDetailTest
{
    [Test]
    public void LayoutIndexRoundTripsWithGridLayoutType()
    {
        Assert.That(GameListDisplayHelper.LayoutIndexToType(0), Is.EqualTo(GridLayoutType.List));
        Assert.That(GameListDisplayHelper.LayoutIndexToType(1), Is.EqualTo(GridLayoutType.CompactGrid));
        Assert.That(GameListDisplayHelper.LayoutIndexToType(2), Is.EqualTo(GridLayoutType.Grid));
        Assert.That(GameListDisplayHelper.LayoutIndexToType(99), Is.EqualTo(GridLayoutType.Grid));

        Assert.That(GameListDisplayHelper.LayoutTypeToIndex(GridLayoutType.List), Is.EqualTo(0));
        Assert.That(GameListDisplayHelper.LayoutTypeToIndex(GridLayoutType.CompactGrid), Is.EqualTo(1));
        Assert.That(GameListDisplayHelper.LayoutTypeToIndex(GridLayoutType.Grid), Is.EqualTo(2));
    }

    [Test]
    public void SortComparerOrdersAppsBySelectedMode()
    {
        var apps = new[]
        {
            new SteamApp(300)
            {
                Name = "Zeta",
                SizeOnDisk = 500,
                LastUpdated = new DateTime(2025, 1, 10, 0, 0, 0, DateTimeKind.Utc),
            },
            new SteamApp(100)
            {
                Name = "Alpha",
                SizeOnDisk = 100,
                LastUpdated = new DateTime(2025, 3, 20, 0, 0, 0, DateTimeKind.Utc),
            },
            new SteamApp(200)
            {
                Name = "Beta",
                SizeOnDisk = 1000,
                LastUpdated = new DateTime(2025, 2, 15, 0, 0, 0, DateTimeKind.Utc),
            },
        };

        Assert.That(
            apps.OrderBy(static x => x, GameListDisplayHelper.CreateSortComparer(0)).Select(static x => x.AppId),
            Is.EqualTo(new uint[] { 100, 200, 300 }));

        Assert.That(
            apps.OrderBy(static x => x, GameListDisplayHelper.CreateSortComparer(1)).Select(static x => x.AppId),
            Is.EqualTo(new uint[] { 100, 200, 300 }));

        Assert.That(
            apps.OrderBy(static x => x, GameListDisplayHelper.CreateSortComparer(2)).Select(static x => x.AppId),
            Is.EqualTo(new uint[] { 200, 300, 100 }));

        Assert.That(
            apps.OrderBy(static x => x, GameListDisplayHelper.CreateSortComparer(3)).Select(static x => x.AppId),
            Is.EqualTo(new uint[] { 100, 200, 300 }));
    }

    [Test]
    public void FormatOSListNormalizesAndDeduplicatesPlatforms()
    {
        Assert.That(GameListDisplayHelper.FormatOSList("windows,macos,linux,WINDOWS"), Is.EqualTo("Windows / macOS / Linux"));
        Assert.That(GameListDisplayHelper.FormatOSList("mac; linux  windows"), Is.EqualTo("macOS / Linux / Windows"));
        Assert.That(GameListDisplayHelper.FormatOSList("  "), Is.EqualTo(string.Empty));
        Assert.That(GameListDisplayHelper.FormatOSList(null), Is.EqualTo(string.Empty));
    }

    [Test]
    public void SteamAppDisplayNameFollowsPreferredLanguageAndRespectsUserEdit()
    {
        var previousLanguage = SteamApp.PreferredSteamLanguage;
        try
        {
            var app = new SteamApp(2358720)
            {
                Name = "黑神话：悟空",
                BaseName = "黑神话：悟空",
                LocalizedNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["english"] = "Black Myth: Wukong",
                    ["schinese"] = "黑神话：悟空",
                    ["tchinese"] = "黑神話：悟空",
                    ["japanese"] = "黒神話：悟空",
                },
            };

            SteamApp.PreferredSteamLanguage = "english";
            Assert.That(app.DisplayName, Is.EqualTo("Black Myth: Wukong"));

            SteamApp.PreferredSteamLanguage = "schinese";
            Assert.That(app.DisplayName, Is.EqualTo("黑神话：悟空"));

            SteamApp.PreferredSteamLanguage = "japanese";
            Assert.That(app.DisplayName, Is.EqualTo("黒神話：悟空"));

            SteamApp.PreferredSteamLanguage = "german";
            Assert.That(app.DisplayName, Is.EqualTo("黑神话：悟空"));

            SteamApp.PreferredSteamLanguage = "english";
            app.ApplyAppInfoEdit(new SteamAppEdit { Name = "Custom Wukong" });
            Assert.That(app.DisplayName, Is.EqualTo("Custom Wukong"));

            app.ApplyAppInfoEdit(new SteamAppEdit());
            Assert.That(app.DisplayName, Is.EqualTo("Black Myth: Wukong"));
        }
        finally
        {
            SteamApp.PreferredSteamLanguage = previousLanguage;
        }
    }

    [Test]
    public void ResolveSteamLanguageMapsCulturesAccurately()
    {
        Assert.That(SteamApp.ResolveSteamLanguage(CultureInfo.GetCultureInfo("zh-CN")), Is.EqualTo("schinese"));
        Assert.That(SteamApp.ResolveSteamLanguage(CultureInfo.GetCultureInfo("zh-TW")), Is.EqualTo("tchinese"));
        Assert.That(SteamApp.ResolveSteamLanguage(CultureInfo.GetCultureInfo("en-US")), Is.EqualTo("english"));
        Assert.That(SteamApp.ResolveSteamLanguage(CultureInfo.GetCultureInfo("ja-JP")), Is.EqualTo("japanese"));
        Assert.That(SteamApp.ResolveSteamLanguage(CultureInfo.GetCultureInfo("ko-KR")), Is.EqualTo("koreana"));
        Assert.That(SteamApp.ResolveSteamLanguage(CultureInfo.GetCultureInfo("pt-BR")), Is.EqualTo("brazilian"));
    }

    [Test]
    public void MatchesSearchFindsGamesByAppIdAndAnyLocalizedNameOrPinyin()
    {
        var previousLanguage = SteamApp.PreferredSteamLanguage;
        try
        {
            SteamApp.PreferredSteamLanguage = "english";
            var cache = new ConditionalWeakTable<string, string[]>();
            var app = new SteamApp(1245620)
            {
                Name = "ELDEN RING",
                BaseName = "ELDEN RING",
                LocalizedNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["english"] = "ELDEN RING",
                    ["schinese"] = "艾尔登法环",
                    ["japanese"] = "エルデンリング",
                },
            };

            static string[] StubPinyin(string value) => value == "艾尔登法环"
                ? ["AI", "ER", "DENG", "FA", "HUAN"]
                : [];

            Assert.That(GameListDisplayHelper.MatchesSearch(app, "1245620", cache, StubPinyin), Is.True);
            Assert.That(GameListDisplayHelper.MatchesSearch(app, " 1245 ", cache, StubPinyin), Is.True);
            Assert.That(GameListDisplayHelper.MatchesSearch(app, "elden", cache, StubPinyin), Is.True);
            Assert.That(GameListDisplayHelper.MatchesSearch(app, "艾尔登", cache, StubPinyin), Is.True);
            Assert.That(GameListDisplayHelper.MatchesSearch(app, "エルデン", cache, StubPinyin), Is.True);
            Assert.That(GameListDisplayHelper.MatchesSearch(app, "aedfh", cache, StubPinyin), Is.True);
            Assert.That(GameListDisplayHelper.MatchesSearch(app, "cyberpunk", cache, StubPinyin), Is.False);
        }
        finally
        {
            SteamApp.PreferredSteamLanguage = previousLanguage;
        }
    }

    [Test]
    public void BuildLocalizedNameItemsPrioritizesCurrentLanguageAndIncludesDefault()
    {
        var app = new SteamApp(1091500)
        {
            Name = "Cyberpunk 2077",
            BaseName = "Cyberpunk 2077",
            LocalizedNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["schinese"] = "赛博朋克 2077",
                ["japanese"] = "サイバーパンク2077",
            },
        };

        var items = GameListDisplayHelper.BuildLocalizedNameItems(app, "japanese", "Default");

        Assert.That(items.Select(static x => x.LanguageKey), Is.EqualTo(new[] { "japanese", "default", "schinese" }));
        Assert.That(items[0].IsCurrentLanguage, Is.True);
        Assert.That(items[1].Name, Is.EqualTo("Cyberpunk 2077"));
    }

    [Test]
    public void ExtractReaderPropertyParsesLocalizedNamesFromPropertyTable()
    {
        var localized = new SteamAppPropertyTable();
        localized.SetPropertyValue("english", SteamAppPropertyType.String, "Cyberpunk 2077");
        localized.SetPropertyValue("schinese", SteamAppPropertyType.String, "赛博朋克 2077");

        var common = new SteamAppPropertyTable();
        common.SetPropertyValue("name", SteamAppPropertyType.String, "Cyberpunk 2077");
        common.SetPropertyValue("type", SteamAppPropertyType.String, "game");
        common.SetPropertyValue("name_localized", SteamAppPropertyType.Table, localized);

        var appInfo = new SteamAppPropertyTable();
        appInfo.SetPropertyValue("common", SteamAppPropertyType.Table, common);

        var root = new SteamAppPropertyTable();
        root.SetPropertyValue("appinfo", SteamAppPropertyType.Table, appInfo);

        var app = new SteamApp(1091500).ExtractReaderProperty(root);

        Assert.That(app.LocalizedNames, Is.Not.Null);
        Assert.That(app.LocalizedNames!["english"], Is.EqualTo("Cyberpunk 2077"));
        Assert.That(app.LocalizedNames!["schinese"], Is.EqualTo("赛博朋克 2077"));
        Assert.That(app.GetLocalizedDisplayName("schinese"), Is.EqualTo("赛博朋克 2077"));
        Assert.That(app.GetLocalizedDisplayName("english"), Is.EqualTo("Cyberpunk 2077"));
    }
}
