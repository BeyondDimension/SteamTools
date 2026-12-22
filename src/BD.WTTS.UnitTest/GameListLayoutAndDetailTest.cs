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
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public void NumericSortKeysDoNotAllocatePerComparison(int index)
    {
        var left = new SteamApp(1) { SizeOnDisk = long.MaxValue, LastUpdated = DateTime.MaxValue };
        var right = new SteamApp(uint.MaxValue) { SizeOnDisk = 1, LastUpdated = DateTime.MinValue };
        var comparer = GameListDisplayHelper.CreateSortComparer(index);
        Assert.That(comparer.Compare(left, right), Is.Negative);
        var total = 0;
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 4096; i++)
            total += Math.Sign(comparer.Compare(left, right));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.That(total, Is.EqualTo(-4096));
        Assert.That(allocated, Is.LessThan(1024), "Numeric keys should not be boxed by the inventory sort.");
    }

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
    public void LibrarySearchPreservesLocalizedPinyinIdAndRenameResults()
    {
        var titles = new[] { "艾尔登法环", "星海远征 2026", "サイバー", "한국어", "Игра", "Été", "A中文·Game", "🎮冒险", "Foo" };
        var apps = titles.Select((s, i) => new SteamApp((uint)(123400 + i))
        {
            Name = i % 2 == 0 ? s : "English " + i,
            BaseName = "Original " + i,
            LocalizedNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["schinese"] = s },
        }).ToArray();
        var old = new ConditionalWeakTable<string, string[]>();
        foreach (var text in new string?[] { null, "", "  ", "1234", "  12340 ", "2026", "26", "0", "00000000000",
            "艾尔", "AEDFH", "xhyz", "星", "xinghai", "aier", "星海", "zhong", "GAME", "ИГРА", "éTé", "사", "🎮",
            "English", "Original", "not-present", "海远", "远征 20", "星星", "星hai", "x海", "星;hai", "Ａ", "a中", "hyz" })
        {
            var predicate = GameListDisplayHelper.CreateSearchPredicate(text);
            var expected = apps.Where(a => GameListDisplayHelper.MatchesSearch(a, text, old, BD.Common.Pinyin.GetPinyinArray));
            Assert.That(apps.Where(predicate), Is.EqualTo(expected), text);
        }
        Assert.That(GameListDisplayHelper.CreateSearchPredicate("aedfh")(apps[0]), Is.True);
        var changed = GameListDisplayHelper.CreateSearchPredicate("new title");
        Assert.That(changed(apps[0]), Is.False);
        apps[0].Name = "New Title";
        Assert.That(changed(apps[0]), Is.True);
    }

#if WINDOWS || LINUX
    [Test]
    public void LibrarySearchMatchesFallbackTranslationsWithoutResolvingEachDisplayName()
    {
        var previousLanguage = SteamApp.PreferredSteamLanguage;
        try
        {
            SteamApp.PreferredSteamLanguage = "LATAM";
            var apps = Enumerable.Range(0, 4096).Select(i => new SteamApp((uint)(1000000 + i))
            {
                Name = i % 2 == 0 ? "English Title" : null,
                LocalizedNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["spanish"] = $"Aventura {i}",
                    ["schinese"] = $"冒险 {i}",
                },
            }).ToArray();
            var builder = new SteamAppLocalizedNames.Builder();
            foreach (var app in apps)
                builder.Compact(app);
            Assert.That(apps[0].DisplayName, Is.EqualTo("Aventura 0"));
            var search = GameListDisplayHelper.CreateSearchPredicate("AVENTURA");
            Assert.That(search(apps[0]), Is.True);
            int matches = 0;
            var start = GC.GetAllocatedBytesForCurrentThread();
            foreach (var app in apps)
                if (search(app)) matches++;
            var allocated = GC.GetAllocatedBytesForCurrentThread() - start;
            Assert.That(matches, Is.EqualTo(apps.Length));
            Assert.That(allocated, Is.LessThan(32 * 1024));
            Assert.That(GameListDisplayHelper.CreateSearchPredicate("1000003")(apps[3]), Is.True);
            Assert.That(GameListDisplayHelper.CreateSearchPredicate("1123")(apps[1123]), Is.True);
            Assert.That(GameListDisplayHelper.CreateSearchPredicate("97531")(new SteamApp(97531)), Is.True);
        }
        finally
        {
            SteamApp.PreferredSteamLanguage = previousLanguage;
        }
    }

    [TestCase("xhyz", true)]
    [TestCase("xinghai", true)]
    [TestCase("unrelated", false)]
    public void LongGameTitlesReusePinyinScratchSpace(string query, bool expected)
    {
        var prefix = "星海远征" + new string('航', 130);
        var apps = Enumerable.Range(0, 1024).Select(i => new SteamApp((uint)i) { Name = prefix + i.ToString("D4") }).ToArray();
        var match = GameListDisplayHelper.CreateSearchPredicate(query);
        Assert.That(match(apps[0]), Is.EqualTo(expected));
        int matches = 0;
        var start = GC.GetAllocatedBytesForCurrentThread();
        foreach (var app in apps)
            if (match(app)) matches++;
        var allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.That(matches, Is.EqualTo(expected ? apps.Length : 0));
        Assert.That(allocated, Is.LessThan(64 * 1024));
    }

    [Test]
    public void PinyinMatchingPreservesInitialsSpellingAndMixedQueries()
    {
        string[] names =
        [
            "星", "星海", "星海远征", "海星海远征", "星星星海星", "星之海 2", "X星海 - Steam",
            "艾尔登法环™", "黎明：重生", "吕布", "女神", "LÜ·中文", "İstanbul 星", "星🎮海", "新・冒険",
            "游戏测试星海", "银河;星海", "여행", "KK星", "ſtar 海", "星 \t 海", "星\0海",
        ];
        var apps = names.Select((name, i) => new SteamApp((uint)(i + 1)) { Name = name }).ToArray();
        var cache = new ConditionalWeakTable<string, string[]>();
        foreach (var query in new[]
        {
            "X", "h", "hyz", "xhyz", "XXH", "hh", "xing", "xInGhAi", "xinghaiyuan", "xinghaiyuanx",
            "xingH", "nv", "lv", "yxc", "yhxh", "YOUXI", "XxInG", "s", "kkx", "xh2", "x;h", "xing海",
            "星星", "x；h", "xing;hai", "aier", "aedfh", "🎮h", "x h", "nomatch",
        })
        {
            var match = GameListDisplayHelper.CreateSearchPredicate(query);
            var reference = apps.Where(app => GameListDisplayHelper.MatchesSearch(app, query, cache, BD.Common.Pinyin.GetPinyinArray));
            Assert.That(apps.Where(match), Is.EqualTo(reference), query);
        }
    }

    [TestCase("xhyz", true)]
    [TestCase("xinghai", true)]
    [TestCase("xing海", true)]
    [TestCase("xnomatch", false)]
    public void DifferentLongTitleLengthsShareQueryScratchSpace(string query, bool expected)
    {
        var apps = Enumerable.Range(0, 512).Select(i => new SteamApp((uint)i)
        {
            Name = "星海远征" + new string('航', 260 + i),
        }).ToArray();
        var match = GameListDisplayHelper.CreateSearchPredicate(query);
        Assert.That(match(apps[0]), Is.EqualTo(expected));
        int count = 0;
        var before = GC.GetAllocatedBytesForCurrentThread();
        foreach (var app in apps)
            if (match(app)) count++;
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.That(count, Is.EqualTo(expected ? apps.Length : 0));
        Assert.That(allocated, Is.LessThan(64 * 1024));
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(63)]
    [TestCase(64)]
    [TestCase(65)]
    public void RepeatedInitialsCanStartInsideLongNames(int length)
    {
        var name = "测试 42：" + new string('星', 90) + "海";
        var title = new SteamApp(10) { Name = name };
        var search = new string('x', length - 1) + "H";
        Assert.That(GameListDisplayHelper.CreateSearchPredicate(search)(title), Is.True);
        Assert.That(GameListDisplayHelper.CreateSearchPredicate(search + "z")(title), Is.False);
    }

    [TestCase("xxh", true)]
    [TestCase("x-h", true)]
    [TestCase("xh-z", false)]
    public void VeryLongTitlesDoNotAllocatePinyinArraysForShortQueries(string query, bool expected)
    {
        var title = new SteamApp(20) { Name = new string('星', 4095) + "-海" + new string('星', 904) + "海" };
        var match = GameListDisplayHelper.CreateSearchPredicate(query);
        Assert.That(match(title), Is.EqualTo(expected));
        var before = GC.GetAllocatedBytesForCurrentThread();
        int count = 0;
        for (int i = 0; i < 20; i++)
            if (match(title)) count++;
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.That(count, Is.EqualTo(expected ? 20 : 0));
        Assert.That(allocated, Is.LessThan(64 * 1024));
    }

    [Test]
    public void LargeInventorySearchDoesNotAllocateANameIndexPerRow()
    {
        var apps = Enumerable.Range(0, 2048).Select(i => new SteamApp((uint)i) { Name = $"星海远征第{i:0000}部" }).ToArray();
        var match = GameListDisplayHelper.CreateSearchPredicate("  xhyz  ");
        Assert.That(match(apps[0]), Is.True);
        int matches = 0;
        var start = GC.GetAllocatedBytesForCurrentThread();
        foreach (var app in apps)
            if (match(app)) matches++;
        var allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.That(matches, Is.EqualTo(apps.Length));
        Assert.That(allocated, Is.LessThan(64 * 1024));
    }
#endif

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
