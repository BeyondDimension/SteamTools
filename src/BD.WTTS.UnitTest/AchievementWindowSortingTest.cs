extern alias GameList;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BD.SteamClient.Models;
using BD.SteamClient.Services;
using BD.WTTS.UI;
using FluentAvalonia.UI.Controls;
using Moq;
using ReactiveUI.Avalonia.Reactive;
using AchievementAppPageViewModel = GameList::BD.WTTS.UI.ViewModels.AchievementAppPageViewModel;
using AchievementWindow = GameList::BD.WTTS.UI.Views.Windows.AchievementWindow;

namespace BD.WTTS.UnitTest;

[NonParallelizable]
public sealed class AchievementWindowSortingTest
{
    const int AppId = 480;
    HeadlessUnitTestSession session = null!;

    [OneTimeSetUp]
    public void StartHeadlessSession() =>
        session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp), AvaloniaTestIsolationLevel.PerAssembly);

    [OneTimeTearDown]
    public void StopHeadlessSession() => session.Dispose();

    [Test]
    public Task UnlockedHeaderAndSelectAllHaveIndependentClickTargets() => WithWindow((window, viewModel) =>
    {
        var grid = ActiveGrid(window);
        Assert.That(grid.Columns[1].CanUserSort, Is.False);
        var header = Header(grid, 0);
        var toggle = header.GetVisualDescendants().OfType<ToggleSwitch>().Single();
        var icon = SortIcon(header);
        var sortPoint = Center(icon, window);
        var switchRight = HeaderPoint(toggle, window, toggle.Bounds.Width).X;
        var iconLeft = sortPoint.X - icon.Bounds.Width / 2;
        var initialGlyph = icon.Glyph;
        Assert.That(icon.IsEffectivelyVisible, Is.True);
        Assert.That(iconLeft, Is.GreaterThan(switchRight));
        Assert.That(SortIcon(Header(grid, 1)).IsEffectivelyVisible, Is.False);

        Click(window, new Point((switchRight + iconLeft) / 2, sortPoint.Y));
        Assert.Multiple(() =>
        {
            AssertAchievementOrder(grid, "recent", "early", "other", "late");
            Assert.That(viewModel.IsCheckAll, Is.False);
            AssertSortIndicator(grid, 0, ListSortDirection.Ascending);
        });
        Assert.That(icon.Glyph, Is.Not.EqualTo(initialGlyph));
        var ascendingGlyph = icon.Glyph;

        Click(window, Center(icon, window));
        AssertAchievementOrder(grid, "late", "other", "early", "recent");
        Assert.That(viewModel.IsCheckAll, Is.False);
        AssertSortIndicator(grid, 0, ListSortDirection.Descending);
        Assert.That(icon.Glyph, Is.Not.EqualTo(ascendingGlyph));

        Click(window, Center(toggle, window));
        Assert.That(viewModel.IsCheckAll, Is.True);
        Assert.That(viewModel.Achievements.Where(item => item.CanEdit).All(item => item.IsChecked), Is.True);
        AssertAchievementOrder(grid, "other", "late", "early", "recent");
        AssertSortIndicator(grid, 0, ListSortDirection.Descending);
    });

    [TestCase(2, "early,other,recent,late")]
    [TestCase(3, "recent,late,other,early")]
    public Task AchievementTextHeadersSortBothWays(int index, string sortedIds) => WithWindow((window, _) =>
    {
        var grid = ActiveGrid(window);
        var header = Header(grid, index);
        var expected = sortedIds.Split(',');
        Click(window, Center(header, window));
        Assert.Multiple(() =>
        {
            AssertAchievementOrder(grid, expected);
            AssertSortIndicator(grid, index, ListSortDirection.Ascending);
        });
        var ascendingGlyph = SortIcon(header).Glyph;

        Click(window, Center(header, window));
        AssertAchievementOrder(grid, expected.Reverse().ToArray());
        AssertSortIndicator(grid, index, ListSortDirection.Descending);
        Assert.That(SortIcon(header).Glyph, Is.Not.EqualTo(ascendingGlyph));
    });

    [TestCase(0, "a-ratio,m-points,z-count")]
    [TestCase(1, "m-points,z-count,a-ratio")]
    [TestCase(2, "m-points,a-ratio,z-count")]
    [TestCase(3, "m-points,z-count,a-ratio")]
    public Task StatisticsHeadersSortBothWays(int index, string sortedIds) => WithWindow((window, _) =>
    {
        ShowStatistics(window);
        var grid = ActiveGrid(window);
        var header = Header(grid, index);
        var expected = sortedIds.Split(',');
        Click(window, Center(header, window));
        Assert.Multiple(() =>
        {
            AssertStatisticsOrder(grid, expected);
            AssertSortIndicator(grid, index, ListSortDirection.Ascending);
        });
        var ascendingGlyph = SortIcon(header).Glyph;

        Click(window, Center(header, window));
        AssertStatisticsOrder(grid, expected.Reverse().ToArray());
        AssertSortIndicator(grid, index, ListSortDirection.Descending);
        Assert.That(SortIcon(header).Glyph, Is.Not.EqualTo(ascendingGlyph));
    });

    [Test]
    public Task AchievementSortSurvivesSearchSetChangesAndRefresh() => WithWindow(async (window, viewModel) =>
    {
        var grid = ActiveGrid(window);
        Click(window, Center(Header(grid, 2), window));
        viewModel.SearchText = "missing";
        DrainLayout();
        AssertAchievementOrder(grid);

        viewModel.SearchText = "route";
        DrainLayout();
        AssertAchievementOrder(grid, "early", "recent", "late");
        AssertSortIndicator(grid, 2, ListSortDirection.Ascending);

        viewModel.SearchText = null;
        viewModel.SelectedAchievementSet = viewModel.AchievementSets.Single(set => set.Id == 1);
        DrainLayout();
        AssertAchievementOrder(grid, "other", "recent");

        var previous = viewModel.Achievements[0];
        viewModel.RefreshStats_Click();
        await WaitForSnapshot(viewModel);
        Assert.That(viewModel.Achievements[0], Is.Not.SameAs(previous));
        Assert.That(viewModel.SelectedAchievementSet?.Id, Is.EqualTo(1));
        AssertAchievementOrder(grid, "other", "recent");
        AssertSortIndicator(grid, 2, ListSortDirection.Ascending);
    });

    [Test]
    public Task StatisticsSortSurvivesSearchAndRefresh() => WithWindow(async (window, viewModel) =>
    {
        ShowStatistics(window);
        var grid = ActiveGrid(window);
        Click(window, Center(Header(grid, 2), window));
        viewModel.SearchText = "Stat";
        DrainLayout();
        AssertStatisticsOrder(grid, "a-ratio", "z-count");

        ((TabControl)window.Content!).SelectedIndex = 0;
        DrainLayout();
        ShowStatistics(window);
        AssertStatisticsOrder(ActiveGrid(window), "a-ratio", "z-count");

        var previous = viewModel.Statistics[0];
        viewModel.RefreshStats_Click();
        await WaitForSnapshot(viewModel);
        Assert.That(viewModel.Statistics[0], Is.Not.SameAs(previous));
        AssertStatisticsOrder(grid, "a-ratio", "z-count");
        AssertSortIndicator(grid, 2, ListSortDirection.Ascending);
    });

    [Test]
    public Task FilteringCommitsAnOpenStatValueEditWithoutLosingTheSort() => WithWindow((window, viewModel) =>
    {
        ShowStatistics(window);
        var grid = ActiveGrid(window);
        Click(window, Center(Header(grid, 2), window));
        var stat = viewModel.Statistics.OfType<IntStatInfo>().Single(item => item.Id == "m-points");
        grid.SelectedItem = stat;
        grid.CurrentColumn = grid.Columns[2];
        Assert.That(grid.BeginEdit(), Is.True);
        DrainLayout();
        grid.GetVisualDescendants().OfType<TextBox>().Single().Text = "30";

        viewModel.SearchText = "Stat";
        DrainLayout();
        AssertStatisticsOrder(grid, "a-ratio", "z-count");
        Assert.That(stat.IntValue, Is.EqualTo(30));

        viewModel.SearchText = null;
        DrainLayout();
        AssertStatisticsOrder(grid, "a-ratio", "z-count", "m-points");
        AssertSortIndicator(grid, 2, ListSortDirection.Ascending);
    });

    [Test]
    public Task CanScrollAchievementsAfterSorting() => WithWindow((window, _) =>
    {
        var grid = ActiveGrid(window);
        Click(window, Center(Header(grid, 2), window));
        var scrollbar = grid.GetVisualDescendants().OfType<ScrollBar>()
            .Single(bar => bar.Name == "PART_VerticalScrollbar");
        var previousOffset = scrollbar.Value;
        var scrollEvents = 0;
        grid.VerticalScroll += (_, _) => scrollEvents++;

        window.MouseWheel(Center(grid, window), new Vector(0, -3));
        DrainLayout();

        Assert.That(scrollbar.Value, Is.GreaterThan(previousOffset));
        Assert.That(scrollEvents, Is.Positive);
        AssertSortIndicator(grid, 2, ListSortDirection.Ascending);
    }, withMoreAchievements: true);

    Task WithWindow(Action<AchievementWindow, AchievementAppPageViewModel> test, bool withMoreAchievements = false) =>
        WithWindow((window, viewModel) =>
        {
            test(window, viewModel);
            return Task.CompletedTask;
        }, withMoreAchievements);

    Task WithWindow(Func<AchievementWindow, AchievementAppPageViewModel, Task> test, bool withMoreAchievements = false) =>
        session.Dispatch<bool>(async () =>
        {
            var directory = Directory.CreateTempSubdirectory("wtts-achievement-sort-");
            try
            {
                WriteGameSchema(directory.FullName, withMoreAchievements);
                var steamService = new Mock<ISteamService>();
                steamService.SetupGet(service => service.IsRunningSteamProcess).Returns(true);
                steamService.SetupGet(service => service.SteamDirPath).Returns(directory.FullName);
                var viewModel = new AchievementAppPageViewModel(AppId, steamService.Object, new FixtureSteam());
                var window = CreateWindow(viewModel);
                try
                {
                    window.Show();
                    await WaitForSnapshot(viewModel);
                    await test(window, viewModel);
                }
                finally
                {
                    window.Close();
                }
            }
            finally
            {
                directory.Delete(recursive: true);
            }
            return true;
        }, CancellationToken.None);

    static AchievementWindow CreateWindow(AchievementAppPageViewModel viewModel)
    {
        // Skip FluentAvalonia's native window chrome when Headless has no HWND.
        var designMode = typeof(Design).GetProperty(nameof(Design.IsDesignMode))!;
        var wasDesignMode = Design.IsDesignMode;
        try
        {
            designMode.SetValue(null, true);
            return new AchievementWindow { DataContext = viewModel, IsSaveWindowSize = false };
        }
        finally
        {
            designMode.SetValue(null, wasDesignMode);
        }
    }

    static async Task WaitForSnapshot(AchievementAppPageViewModel viewModel)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (viewModel.IsLoading)
            await Task.Delay(10, deadline.Token);
        DrainLayout();
        Assert.That(viewModel.HasAchievementSnapshot, Is.True);
    }

    static void ShowStatistics(AchievementWindow window)
    {
        ((TabControl)window.Content!).SelectedIndex = 1;
        DrainLayout();
    }

    static void DrainLayout() => Dispatcher.UIThread.RunJobs();

    static DataGrid ActiveGrid(AchievementWindow window) => window.GetVisualDescendants().OfType<DataGrid>().Single();

    static DataGridColumnHeader Header(DataGrid grid, int index) => grid.GetVisualDescendants().OfType<DataGridColumnHeader>()
        .Single(header => ReferenceEquals(header.Content, grid.Columns[index].Header));

    static Point HeaderPoint(Control control, Window window, double x) =>
        control.TranslatePoint(new Point(x, control.Bounds.Height / 2), window)!.Value;

    static Point Center(Control control, Window window) => HeaderPoint(control, window, control.Bounds.Width / 2);

    static void Click(Window window, Point position)
    {
        window.MouseMove(position);
        window.MouseDown(position, MouseButton.Left);
        window.MouseUp(position, MouseButton.Left);
        DrainLayout();
    }

    static FAFontIcon SortIcon(DataGridColumnHeader header) =>
        header.GetVisualDescendants().OfType<FAFontIcon>().Single(icon => icon.Name == "SortIcon");

    static void AssertSortIndicator(DataGrid grid, int index, ListSortDirection direction)
    {
        var sort = grid.CollectionView.SortDescriptions.Single();
        Assert.That(sort.Direction, Is.EqualTo(direction));
        Assert.That(sort.HasPropertyPath, Is.False, "The column must use its AOT-safe comparer.");
        var icon = SortIcon(Header(grid, index));
        Assert.That(icon.IsEffectivelyVisible && icon.Bounds.Width > 0 && icon.Bounds.Height > 0, Is.True);
    }

    static void AssertAchievementOrder(DataGrid grid, params string[] ids) =>
        Assert.That(grid.CollectionView.Cast<AchievementInfo>().Select(item => item.Id), Is.EqualTo(ids));

    static void AssertStatisticsOrder(DataGrid grid, params string[] ids) =>
        Assert.That(grid.CollectionView.Cast<StatInfo>().Select(item => item.Id), Is.EqualTo(ids));

    static void WriteGameSchema(string steamDirectory, bool withMoreAchievements)
    {
        var statsDirectory = Path.Combine(steamDirectory, "appcache", "stats");
        Directory.CreateDirectory(statsDirectory);
        using var writer = new BinaryWriter(File.Create(Path.Combine(statsDirectory, $"UserGameStatsSchema_{AppId}.bin")));
        Block($"{AppId}", () =>
        {
            Block("groups", () => Block("1", () => Field("name", "Challenge")));
            Block("stats", () =>
            {
                Block("0", () =>
                {
                    Field("type", "groupachievements");
                    Block("bits", () =>
                    {
                        Achievement("0", "late", "Zulu route", "Bravo");
                        Achievement("1", "early", "Alpha route", "Delta");
                        Achievement("2", "recent", "Charlie route", "Alpha", group: "1");
                        Achievement("3", "other", "Bravo bonus", "Charlie", group: "1", permission: "2");
                        if (withMoreAchievements)
                            for (var index = 4; index < 40; index++)
                                Achievement($"{index}", $"test-{index}", $"Extra {index}", "Additional row");
                    });
                });
                Stat("1", "z-count", "Stat Alpha", "INT");
                Stat("2", "a-ratio", "Stat Zulu", "FLOAT", permission: "2");
                Stat("3", "m-points", "Point Beta", "INT", incrementOnly: true);
            });
        });
        writer.Write((byte)KeyValueType.End);

        void Achievement(string index, string id, string name, string description, string group = "0", string permission = "0") =>
            Block(index, () =>
            {
                Field("name", id);
                Field("groupid", group);
                Field("permission", permission);
                Block("display", () => { Field("name", name); Field("desc", description); });
            });

        void Stat(string index, string id, string name, string type, string permission = "0", bool incrementOnly = false) =>
            Block(index, () =>
            {
                Field("name", id);
                Field("type", type);
                Field("permission", permission);
                Field("incrementonly", incrementOnly ? "1" : "0");
                Block("display", () => Field("name", name));
            });

        void Block(string name, Action writeChildren)
        {
            writer.Write((byte)KeyValueType.None);
            WriteString(name);
            writeChildren();
            writer.Write((byte)KeyValueType.End);
        }

        void Field(string name, string value)
        {
            writer.Write((byte)KeyValueType.String);
            WriteString(name);
            WriteString(value);
        }

        void WriteString(string value)
        {
            writer.Write(Encoding.UTF8.GetBytes(value));
            writer.Write((byte)0);
        }
    }

    sealed class FixtureSteam : ISteamworksLocalApiService
    {
        Action<ISteamworksLocalApiService.IUserStatsReceived>? onStatsReceived;

        public bool Initialize(int appid) => appid == AppId;
        public string GetAppData(uint appId, string key) => "Achievement sorting fixture";
        public string GetCurrentGameLanguage() => "english";
        public void AddUserStatsReceivedCallback(Action<ISteamworksLocalApiService.IUserStatsReceived> action) => onStatsReceived = action;

        public bool RequestCurrentStats()
        {
            onStatsReceived!(new StatsReceived());
            return true;
        }

        public bool GetAchievementAndUnlockTime(string name, out bool unlocked, out long unlockTime)
        {
            unlockTime = name switch { "early" => 1_700_000_100, "recent" => 1_700_000_200, _ => 0 };
            unlocked = unlockTime > 0;
            return true;
        }

        public bool GetStatValue(string name, out int value)
        {
            value = name == "z-count" ? 10 : -4;
            return name is "z-count" or "m-points";
        }

        public bool GetStatValue(string name, out float value)
        {
            value = 2.5f;
            return name == "a-ratio";
        }

        sealed class StatsReceived : ISteamworksLocalApiService.IUserStatsReceived
        {
            public ulong GameId => AppId;
            public int Result => 1;
        }
    }

    public static class HeadlessApp
    {
        public static AppBuilder BuildAvaloniaApp()
        {
            _ = new HeadlessStartup();
            return AppBuilder.Configure<App>()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions())
                .UseReactiveUI(_ => { });
        }

        sealed class HeadlessStartup : Startup
        {
            protected override ActiveUserRecordDTO GetActiveUserRecord() => throw new NotSupportedException();
            protected override void ConfigureDemandServices(IServiceCollection services) { }
            protected override void ConfigureRequiredServices(IServiceCollection services) { }
            protected override void StartUIApplication() => throw new NotSupportedException();
        }
    }
}
