extern alias GameList;

using System.Collections.Specialized;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using BD.Avalonia8.Image2;
using BD.WTTS.UI.Views.Controls;
using BD.SteamClient.Enums;
using BD.SteamClient.Models;
using BD.SteamClient.Services;
using BD.WTTS.Services;
using DynamicData;
using Moq;
using Projection = GameList::BD.WTTS.UI.ViewModels.GameLibraryProjection;
using Display = GameList::BD.WTTS.UI.ViewModels.GameListDisplayHelper;
using GameCard = GameList::BD.WTTS.UI.Views.Controls.GameCard;
using GameListItem = GameList::BD.WTTS.UI.Views.Controls.GameListItem;

namespace BD.WTTS.UnitTest;

[NonParallelizable]
public sealed class GameLibraryProjectionTest
{
    static async Task Until(Func<bool> condition)
    {
        var start = Stopwatch.GetTimestamp();
        while (!condition())
        {
            if (Stopwatch.GetElapsedTime(start) > TimeSpan.FromSeconds(10))
                Assert.Fail("The library view did not publish the requested update.");
            await Task.Delay(5);
        }
    }

    [TestCase(155)]
    [TestCase(190)]
    [TestCase(205)]
    [TestCase(220)]
    public void CoverDelayAdaptsToRepeatedViewportJumpsWithoutDelayingSingleSteps(int interval)
    {
        var delay = new SteamCoverScrollDelay();
        Assert.That(delay.Remaining(0), Is.Zero);
        delay.Moved(100, large: false);
        Assert.That(delay.Remaining(100), Is.Zero);
        delay.Moved(1000, large: true);
        Assert.That(delay.Remaining(1000), Is.EqualTo(145));
        for (int i = 1; i <= 12; i++)
        {
            var now = 1000 + i * interval;
            delay.Moved(now, large: true);
            Assert.That(delay.Remaining(now + interval), Is.Positive, "The next jump must supersede this one");
            Assert.That(delay.Remaining(now + 245), Is.Zero, "A stopped user must see the final covers promptly");
        }
        delay.Moved(5000, large: false);
        Assert.That(delay.Remaining(5000), Is.Zero);
        delay.Moved(6000, large: true);
        Assert.That(delay.Remaining(6000), Is.EqualTo(145));
    }

    [Test]
    public void CoverDelayKeepsFastSmallScrollsAndDoesNotShortenAnExistingPause()
    {
        var delay = new SteamCoverScrollDelay();
        delay.Moved(100, large: false);
        delay.Moved(155, large: false);
        Assert.That(delay.Remaining(156), Is.EqualTo(144));
        delay.Moved(500, large: true);
        delay.Moved(700, large: true);
        var remaining = delay.Remaining(720);
        Assert.That(remaining, Is.GreaterThan(145));
        delay.Moved(720, large: false);
        Assert.That(delay.Remaining(720), Is.GreaterThanOrEqualTo(remaining));
        Assert.That(delay.Remaining(965), Is.Zero);
    }

    [AvaloniaTest]
    public async Task RapidScrollingFetchesOnlyTheLastVisibleCoverAndReleasesDetachedRequests()
    {
        var images = new Mock<ISteamService>();
        var calls = new System.Collections.Concurrent.ConcurrentQueue<uint>();
        images.Setup(s => s.GetAppImageAsync(It.IsAny<SteamApp>(), SteamApp.LibCacheType.Library_Grid, It.IsAny<CancellationToken>()))
            .Returns<SteamApp, SteamApp.LibCacheType, CancellationToken>((app, _, _) =>
            {
                calls.Enqueue(app.AppId);
                return Task.FromResult<Stream?>(null);
            });
        using var image = new Image2 { Height = 100, Width = 100 };
        var panel = new Avalonia.Controls.StackPanel { Height = 4000, Children = { image } };
        var scroll = new Avalonia.Controls.ScrollViewer { Content = panel };
        var window = new Avalonia.Controls.Window { Content = scroll, Height = 300, Width = 450 };
        UnitTestServices.ImageTestService = images.Object;
        try
        {
            SteamAppImageSource.SetApp(image, new SteamApp(5));
            window.Show();
            await Until(() => calls.Count == 1);
            Assert.That(scroll.Extent.Height, Is.GreaterThan(3000));
            var current = new SteamApp(30);
            for (var i = 1; i <= 5; i++)
            {
                scroll.Offset = new Avalonia.Vector(0, 500 * i);
                SteamAppImageSource.SetApp(image, i == 5 ? current : new SteamApp((uint)(20 + i)));
                await Task.Delay(22);
            }
            await Until(() => calls.Contains(30u));
            Assert.That(calls, Is.EqualTo(new uint[] { 5, 30 }));
            SteamAppInventoryReader.NotifyDisplayChange(current, nameof(SteamApp.LibraryGridStream));
            await Until(() => calls.Count == 3);
            scroll.Offset = new Avalonia.Vector(0, 500);
            SteamAppImageSource.SetApp(image, new SteamApp(40));
            panel.Children.Remove(image);
            Assert.That(Avalonia.Controls.TopLevel.GetTopLevel(image), Is.Null);
            await Task.Delay(300);
            Assert.That(calls, Is.EqualTo(new uint[] { 5, 30, 30 }));
            panel.Children.Add(image);
            await Until(() => calls.Contains(40u));
            Assert.That(calls.Count, Is.EqualTo(4));
        }
        finally
        {
            window.Close();
            UnitTestServices.ImageTestService = null;
        }
    }

    [AvaloniaTest]
    public void ReusingAGameCardReleasesTheOldGameAndKeepsTheCurrentGameLive()
    {
        var first = new SteamApp(100) { Name = "First" };
        var second = new SteamApp(200) { Name = "Second" };
        var text = new Avalonia.Controls.TextBlock();
        var card = new GameCard { Child = text, DataContext = first };
        using var binding = text.Bind(Avalonia.Controls.TextBlock.TextProperty, new Avalonia.Data.Binding("DisplayName"));
        var window = new Avalonia.Controls.Window { Content = card };
        try
        {
            window.Show();
            Assert.That(text.Text, Is.EqualTo(first.DisplayName));
            var oldItem = (GameListItem)text.DataContext!;
            var notifications = 0;
            oldItem.PropertyChanged += (_, _) => notifications++;
            first.Name = "Edited";
            Assert.That(text.Text, Is.EqualTo("Edited"));
            Assert.That(notifications, Is.Positive);
            var before = notifications;
            card.DataContext = second;
            Assert.That(((GameListItem)text.DataContext!).App, Is.SameAs(second));
            first.Name = "No longer displayed";
            Assert.That(text.Text, Is.EqualTo("Second"));
            Assert.That(notifications, Is.EqualTo(before));
            second.Name = "New title";
            Assert.That(text.Text, Is.EqualTo("New title"));
            window.Content = null;
            Assert.That(text.DataContext, Is.Null);
            second.Name = "While hidden";
            window.Content = card;
            Assert.That(text.Text, Is.EqualTo("While hidden"));
            card.DataContext = null;
            Assert.That(text.DataContext, Is.Null);
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public void GameCardsTrackInstallChangesAndDeveloperEditsWithoutReplacingTheGame()
    {
        using var service = new SteamConnectService(Mock.Of<ISteamService>(),
            Mock.Of<ISteamworksLocalApiService>(), Mock.Of<ISteamworksWebApiService>());
        var game = new SteamApp(28) { Name = "Original", Developer = "Studio" };
        service.SteamApps.AddOrUpdate(game);
        using var item = new GameListItem(game);
        var changes = new List<string?>();
        item.PropertyChanged += (_, args) => changes.Add(args.PropertyName);
        var download = new SteamApp(28) { InstalledDir = Path.GetTempPath(), State = 4, SizeOnDisk = 42 };
        service.DownloadApps.AddOrUpdate(download);
        Assert.That(item.IsInstalled, Is.True);
        Assert.That(item.InstalledDrive, Is.EqualTo(download.InstalledDrive));
        Assert.That(changes, Is.EquivalentTo(new[] { "IsInstalled", "InstalledDrive", "SizeOnDisk" }));
        changes.Clear();
        service.DownloadApps.Refresh(download);
        Assert.That(changes, Is.Empty);
        game.ApplyAppInfoEdit(new SteamAppEdit { Developer = "New studio" });
        Assert.That(item.Developer, Is.EqualTo("New studio"));
        Assert.That(changes, Does.Contain(nameof(item.Developer)));
        changes.Clear();
        service.DownloadApps.AddOrUpdate(new SteamApp(28));
        Assert.That(item.IsInstalled, Is.False);
        Assert.That(changes, Is.EquivalentTo(new[] { "IsInstalled", "InstalledDrive", "SizeOnDisk" }));
        Assert.That(service.SteamApps.Lookup(28).Value, Is.SameAs(game));
    }

    [Test]
    public void RecycledGameObserversAreCheapAndRespectReactiveNotificationScopes()
    {
        var games = Enumerable.Range(0, 4096).Select(id => new SteamApp((uint)id)).ToArray();
        var observed = new List<string?>();
        void Observe(object? sender, System.ComponentModel.PropertyChangedEventArgs args) => observed.Add(args.PropertyName);
        using (SteamAppInventoryReader.ObserveDisplay(games[0], Observe)) { }
        var before = GC.GetAllocatedBytesForCurrentThread();
        foreach (var game in games)
            using (SteamAppInventoryReader.ObserveDisplay(game, Observe)) { }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.That(allocated, Is.LessThan(4096 * 320L), "Recycled observers should not initialize a reactive graph per game.");
        var current = games[0];
        using var visible = SteamAppInventoryReader.ObserveDisplay(current, Observe);
        var other = new List<string?>();
        var cover = SteamAppInventoryReader.ObserveDisplay(current, (sender, args) => other.Add(args.PropertyName));
        using (current.DelayChangeNotifications())
        {
            current.SizeOnDisk = 42;
            SteamAppInventoryReader.NotifyDisplayChange(current, nameof(SteamApp.LibraryGridStream));
            Assert.That(observed, Is.Empty);
        }
        Assert.That(observed, Is.EqualTo(new[] { "SizeOnDisk", "LibraryGridStream" }));
        Assert.That(other, Is.EqualTo(observed));
        cover.Dispose();
        cover.Dispose();
        using (current.SuppressChangeNotifications())
            current.Name = "Muted";
        Assert.That(observed, Has.Count.EqualTo(2));
        current.Name = "Visible";
        Assert.That(observed, Is.EqualTo(new[] { "SizeOnDisk", "LibraryGridStream", "SortAs", "Name", "DisplayName" }));
        Assert.That(other, Has.Count.EqualTo(2));
        visible.Dispose();
        current.SizeOnDisk = 43;
        Assert.That(observed, Has.Count.EqualTo(5));
        using var next = SteamAppInventoryReader.ObserveDisplay(games[1], Observe);
        SteamAppInventoryReader.NotifyDisplayChange(games[1], nameof(SteamApp.HeaderLogoStream));
        Assert.That(observed.Last(), Is.EqualTo("HeaderLogoStream"));
    }

    [AvaloniaTest]
    public void RecycledRowsReuseTheDecodedGameCoverPlaceholder()
    {
        var image = GameList::BD.WTTS.UI.Views.Controls.GameCover.Placeholder;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
            if (!ReferenceEquals(GameList::BD.WTTS.UI.Views.Controls.GameCover.Placeholder, image))
                Assert.Fail("Rows must borrow the same placeholder.");
        Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1024));
    }

    [AvaloniaTest]
    public async Task ReattachingUsesTheCurrentSnapshotWithoutReplayingEveryGameOnTheUiThread()
    {
        using var steam = new SteamConnectService(Mock.Of<ISteamService>(), Mock.Of<ISteamworksLocalApiService>(),
            Mock.Of<ISteamworksWebApiService>());
        var rows = new Projection.InventoryRows();
        Projection Connect() => new(steam, _ => { }, rows);
        var comparer = Display.CreateSortComparer(1);
        using (var previous = Connect())
        {
            steam.SteamApps.AddOrUpdate(new SteamApp(42));
            previous.SetView(_ => true, comparer);
            await Until(() => previous.Items.Count == 1);
            Assert.That(previous.Items, Is.SameAs(rows.View));
        }

        rows.Apply([], 0);
        steam.SteamApps.Edit(updater =>
        {
            updater.Clear();
            updater.AddOrUpdate(Enumerable.Range(1000, 16384).Select(i => new SteamApp((uint)i)));
        });
        var start = GC.GetAllocatedBytesForCurrentThread();
        using var current = Connect();
        var bytes = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.That(bytes, Is.LessThan(65536), "Reattaching must not replay 16K changes on the UI thread.");
        current.SetView(_ => true, comparer);
        await Until(() => current.Items.Count == 16384);
        Assert.That(current.Items, Is.SameAs(rows.View));
        Assert.That(current.Items[0].AppId, Is.EqualTo(1000));
        steam.SteamApps.RemoveKey(1000u);
        await Until(() => current.Items.Count == 16383);
        Assert.That(current.Items[0].AppId, Is.EqualTo(1001));
    }

    [AvaloniaTest]
    public async Task PublishesFirstAndFinalBatchesWithCountsAndIndividualUpdates()
    {
        using var source = new SourceCache<SteamApp, uint>(app => app.AppId);
        var loading = true;
        var counts = new Dictionary<SteamAppType, int>();
        using var view = new Projection(source, () => loading, current => counts = new(current));
        var events = new List<NotifyCollectionChangedAction>();
        var wrongThread = false;
        ((INotifyCollectionChanged)view.Items).CollectionChanged += (_, change) =>
        {
            wrongThread |= !Dispatcher.UIThread.CheckAccess();
            events.Add(change.Action);
        };
        view.SetView(static app => app.Type == SteamAppType.Game, Display.CreateSortComparer(1));

        static SteamApp Game(int id) => new((uint)id) { Type = SteamAppType.Game, Name = $"Title {id:D6}" };
        var first = Enumerable.Range(1, 128).Select(Game).Reverse().ToArray();
        source.AddOrUpdate(first);
        await Until(() => view.Items.Count == first.Length);
        Assert.That(view.Items[0].AppId, Is.EqualTo(1));

        await Task.Run(() =>
        {
            for (int i = 129; i <= 8192; i += 128)
                source.AddOrUpdate(Enumerable.Range(i, 128).Select(Game).Reverse());
            source.AddOrUpdate(new SteamApp(9000) { Type = SteamAppType.DLC });
        });
        loading = false;
        view.FinishLoading();
        await Until(() => view.Items.Count == 8192 && counts.ContainsKey(SteamAppType.DLC));
        Assert.That(view.Items.Select(a => (int)a.AppId), Is.EqualTo(Enumerable.Range(1, 8192)));
        Assert.That(counts[SteamAppType.Game], Is.EqualTo(8192));
        Assert.That(counts[SteamAppType.DLC], Is.EqualTo(1));
        Assert.That(events.Count, Is.LessThan(64));
        Assert.That(wrongThread, Is.False);

        events.Clear();
        var oldFirst = view.Items[0];
        source.RemoveKey(42u);
        await Until(() => view.Items.Count == 8191);
        Assert.That(events, Is.EqualTo(new[] { NotifyCollectionChangedAction.Remove }));
        Assert.That(view.Items[0], Is.SameAs(oldFirst));
        var replacement = Game(42);
        source.AddOrUpdate(replacement);
        await Until(() => view.Items.Count == 8192);
        Assert.That(events[^1], Is.EqualTo(NotifyCollectionChangedAction.Add));
        Assert.That(view.Items[41], Is.SameAs(replacement));
        var updated = Game(42);
        source.AddOrUpdate(updated);
        await Until(() => ReferenceEquals(view.Items[41], updated));
        Assert.That(events[^1], Is.EqualTo(NotifyCollectionChangedAction.Replace));

        view.SetView(static app => app.IsInstalled, Display.CreateSortComparer(0));
        await Until(() => view.Items.Count == 0);
        updated.State = 4;
        source.Refresh(updated);
        await Until(() => view.Items.Count == 1);
        Assert.That(view.Items[0], Is.SameAs(updated));
        Assert.That(counts[SteamAppType.Game], Is.EqualTo(8192));
        source.Clear();
        await Until(() => counts.Count == 0 && view.Items.Count == 0);
    }

    [AvaloniaTest]
    public async Task RenamingOneMatchMovesOnlyThatGameAndEvaluatesOnlyItsFilter()
    {
        using var source = new SourceCache<SteamApp, uint>(x => x.AppId);
        var counts = new Dictionary<SteamAppType, int>();
        var calls = 0;
        using var view = new Projection(source, () => false, values => counts = new(values));
        source.AddOrUpdate(Enumerable.Range(1, 2048).Select(id =>
            new SteamApp((uint)id) { Name = $"Game {id:D5}", Type = SteamAppType.Game }));
        view.SetView(app =>
        {
            Interlocked.Increment(ref calls);
            return app.Type == SteamAppType.Game;
        }, Display.CreateSortComparer(0));
        await Until(() => view.Items.Count == 2048);
        var events = new List<NotifyCollectionChangedAction>();
        ((INotifyCollectionChanged)view.Items).CollectionChanged += (_, change) => events.Add(change.Action);
        var app = view.Items[0];
        Interlocked.Exchange(ref calls, 0);
        app.Name = "Zeta";
        source.Refresh(app);
        await Until(() => ReferenceEquals(view.Items[^1], app));
        Assert.That(events, Is.EqualTo(new[] { NotifyCollectionChangedAction.Move }));
        Assert.That(calls, Is.EqualTo(1));
        app.Type = SteamAppType.DLC;
        source.Refresh(app);
        await Until(() => view.Items.Count == 2047 && counts.ContainsKey(SteamAppType.DLC));
        Assert.That(counts[SteamAppType.Game], Is.EqualTo(2047));
        Assert.That(events[^1], Is.EqualTo(NotifyCollectionChangedAction.Remove));
        Assert.That(calls, Is.EqualTo(2));
        app.Type = SteamAppType.Game;
        app.Name = "AAA";
        source.Refresh(app);
        await Until(() => ReferenceEquals(view.Items[0], app));
        Assert.That(events[^1], Is.EqualTo(NotifyCollectionChangedAction.Add));
        Assert.That(calls, Is.EqualTo(3));
    }

    [AvaloniaTest]
    public async Task BatchedDownloadAndEditChangesOnlyReevaluateAffectedGames()
    {
        using var source = new SourceCache<SteamApp, uint>(x => x.AppId);
        var counts = new Dictionary<SteamAppType, int>();
        using var view = new Projection(source, () => false, current => counts = new(current));
        var order = Display.CreateSortComparer(2);
        var apps = Enumerable.Range(1, 8192).Select(id => new SteamApp((uint)id)
        {
            Type = SteamAppType.Game,
            SizeOnDisk = id,
            Name = $"Game {id:D5}",
        }).ToArray();
        source.AddOrUpdate(apps);
        int calls = 0;
        view.SetView(app =>
        {
            calls++;
            return app.Type == SteamAppType.Game;
        }, order);
        await Until(() => view.Items.Count == apps.Length);
        calls = 0;
        var changed = new[] { apps[0], apps[^1], apps[4095], apps[4096], apps[99], apps[999] };
        var extra = new SteamApp(9000) { Type = SteamAppType.Game, SizeOnDisk = 4000, Name = "New" };
        source.Edit(updater =>
        {
            // All the sort keys have changed in place before the notification arrives.
            for (var index = 0; index < changed.Length; index++)
            {
                var app = changed[index];
                app.SizeOnDisk = index % 2 == 0 ? 50000 + index : index;
                if (index == 4) app.Type = SteamAppType.DLC;
                updater.Refresh(app);
            }
            updater.Refresh(changed[0]);
            updater.RemoveKey(apps[6000].AppId);
            updater.AddOrUpdate(extra);
        });
        await Until(() => counts.GetValueOrDefault(SteamAppType.DLC) == 1);
        Assert.That(counts[SteamAppType.Game], Is.EqualTo(apps.Length - 1));
        Assert.That(view.Items, Is.EqualTo(source.Items.Where(x => x.Type == SteamAppType.Game).OrderBy(x => x, order)));
        Assert.That(calls, Is.EqualTo(changed.Length + 1));

        // Large changes still use one complete snapshot and must drop old pending IDs.
        calls = 0;
        source.Edit(updater =>
        {
            updater.Clear();
            updater.AddOrUpdate(apps.Take(128));
        });
        await Until(() => view.Items.Count == 127);
        Assert.That(calls, Is.EqualTo(128));
        Assert.That(view.Items, Is.EqualTo(source.Items.Where(x => x.Type == SteamAppType.Game).OrderBy(x => x, order)));
    }

    [AvaloniaTest]
    public async Task SmallUpdatesCanLeaveAndReenterTheFullInventoryWithoutLosingRowsOrCounts()
    {
        using var source = new SourceCache<SteamApp, uint>(x => x.AppId);
        var counts = new Dictionary<SteamAppType, int>();
        using var view = new Projection(source, () => false, current => counts = new(current));
        var apps = Enumerable.Range(1, 4096).Select(id => new SteamApp((uint)id) { Type = SteamAppType.Game }).ToArray();
        var order = Display.CreateSortComparer(1);
        source.AddOrUpdate(apps.Reverse());
        view.SetView(static app => app.Type == SteamAppType.Game, order);
        await Until(() => view.Items.Count == apps.Length);
        var stable = view.Items;
        for (var i = 0; i < 3; i++)
        {
            var excluded = apps[i * 2000];
            excluded.Type = (SteamAppType)byte.MaxValue;
            source.Edit(cache =>
            {
                cache.Refresh(apps[1]);
                cache.Refresh(excluded);
                cache.Refresh(apps[^1]);
            });
            await Until(() => stable.Count == apps.Length - 1);
            Assert.That(stable, Is.EqualTo(apps.Where(app => app != excluded)));
            Assert.That(counts[(SteamAppType)byte.MaxValue], Is.EqualTo(1));
            Assert.That(counts[SteamAppType.Game], Is.EqualTo(apps.Length - 1));

            excluded.Type = SteamAppType.Game;
            source.Refresh(excluded);
            await Until(() => stable.Count == apps.Length);
            Assert.That(stable, Is.EqualTo(apps));
            Assert.That(counts.Keys, Is.EqualTo(new[] { SteamAppType.Game }));
        }

        view.SetView(static app => app.AppId != 4094, order);
        await Until(() => stable.Count == apps.Length - 1);
        Assert.That(stable, Is.EqualTo(apps.Where(app => app.AppId != 4094)));
        view.SetView(static _ => true, order);
        await Until(() => stable.Count == apps.Length);
        Assert.That(stable, Is.SameAs(view.Items));
        Assert.That(stable, Is.EqualTo(apps));
    }

    [AvaloniaTest]
    public async Task FullAndIncrementalSortUseTheSameTieBreakers()
    {
        using var source = new SourceCache<SteamApp, uint>(x => x.AppId);
        using var view = new Projection(source, () => false, _ => { });
        var titles = new[] { "Über", "a", "天空", "天", "ア", "Example", "Alpha" };
        var apps = Enumerable.Range(1, 2500).Reverse().Select(id => new SteamApp((uint)id)
        {
            Name = titles[id % titles.Length],
            SizeOnDisk = id % 4,
            LastUpdated = new DateTime(2025, 1, 1).AddDays(id % 5),
        }).ToList();
        source.AddOrUpdate(apps);
        foreach (var mode in new[] { 0, 1, 2, 3 })
        {
            var comparer = Display.CreateSortComparer(mode);
            var expected = apps.OrderBy(app => app, comparer).ThenBy(app => app.AppId).ToArray();
            view.SetView(_ => true, comparer);
            await Until(() => view.Items.Count == apps.Count && view.Items[0] == expected[0]);
            Assert.That(view.Items, Is.EqualTo(expected), $"mode {mode}");
            var extra = new SteamApp((uint)(2600 + mode)) { Name = "a" };
            apps.Add(extra);
            source.AddOrUpdate(extra);
            await Until(() => view.Items.Count == apps.Count);
            Assert.That(view.Items, Is.EqualTo(apps.OrderBy(item => item, comparer).ThenBy(item => item.AppId)));
        }
    }

    [AvaloniaTest]
    public async Task SupersededSearchStopsEarlyAndRechecksUnvisitedGamesAfterAnEdit()
    {
        using var source = new SourceCache<SteamApp, uint>(x => x.AppId);
        using var view = new Projection(source, () => false, _ => { });
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var comparer = Display.CreateSortComparer(1);
        source.AddOrUpdate(Enumerable.Range(1, 8192).Select(id => new SteamApp((uint)id) { Name = $"Game {id:D5}" }));
        view.SetView(_ => true, comparer);
        await Until(() => view.Items.Count == 8192);

        view.SetView(app =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                entered.TrySetResult();
                release.Wait(TimeSpan.FromSeconds(10));
            }
            return app.AppId >= 8000;
        }, comparer);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            source.RemoveKey(8191u);
        }
        finally
        {
            release.Set();
        }

        await Until(() => view.Items.Count == 192);
        Assert.That(view.Items.Select(x => (int)x.AppId), Is.EqualTo(Enumerable.Range(8000, 193).Except([8191])));
        Assert.That(Volatile.Read(ref calls), Is.InRange(8192, 8191 + 256));
    }

    [AvaloniaTest]
    public async Task SupersededSearchCannotPublishAnOldAccountOrLoseUpdates()
    {
        using var source = new SourceCache<SteamApp, uint>(x => x.AppId);
        using var view = new Projection(source, () => false, _ => { });
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var oldCalls = 0;
        var current = new SteamApp(10) { Name = "New account" };
        source.AddOrUpdate(Enumerable.Range(1, 8192).Select(id => new SteamApp((uint)id) { Name = "Old account" }));
        view.SetView(app =>
        {
            Interlocked.Increment(ref oldCalls);
            entered.TrySetResult();
            return release.Wait(TimeSpan.FromSeconds(10));
        }, Display.CreateSortComparer(0));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            source.Edit(updater =>
            {
                updater.Clear();
                updater.AddOrUpdate(current);
                updater.AddOrUpdate(new SteamApp(22) { Name = "Other" });
            });
            view.SetView(Display.CreateSearchPredicate("new account"), Display.CreateSortComparer(1));
        }
        finally { release.Set(); }

        await Until(() => view.Items.Count == 1);
        Assert.That(view.Items.Single(), Is.SameAs(current));
        Assert.That(Volatile.Read(ref oldCalls), Is.LessThanOrEqualTo(256));
        current.Name = "Renamed";
        source.Refresh(current);
        await Until(() => view.Items.Count == 0);
        view.SetView(Display.CreateSearchPredicate("Renamed"), Display.CreateSortComparer(0));
        await Until(() => view.Items.Count == 1);
        Assert.That(view.Items.Single(), Is.SameAs(current));
    }
}
