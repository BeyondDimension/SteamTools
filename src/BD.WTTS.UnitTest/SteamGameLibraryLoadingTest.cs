using BD.SteamClient.Helpers;
using BD.SteamClient.Models;
using BD.SteamClient.Services;
using BD.WTTS.Services;
using DynamicData;
using Moq;
using ReactiveUI.Reactive.Builder;
using System.Reactive.Concurrency;

namespace BD.WTTS.UnitTest;

public sealed class SteamGameLibraryLoadingTest
{
    [OneTimeSetUp]
    public void InitializeReactiveUI() => RxAppBuilder.CreateReactiveUIBuilder()
        .WithMainThreadScheduler(ImmediateScheduler.Instance).BuildApp();

#if WINDOWS
    [TestCase(4)]
    [TestCase(10)]
    [TestCase(20)]
    public void RefreshDuringCooldownKeepsOneIdleCheckAfterBothWaits(int quietSeconds)
    {
        const long MiB = 1024 * 1024;
        var budget = new SteamConnectService.InventoryMemoryBudget();
        var quiet = TimeSpan.FromSeconds(quietSeconds);
        Assert.That(budget.CheckDelay(1_000, quiet), Is.EqualTo(quiet));
        Assert.That(budget.TryReserve(100_000, 1_000, 300 * MiB, 90 * MiB), Is.True);

        // Another large refresh finishes 30 seconds later. A one-shot check must not
        // expire while the first collection still prevents it from doing any work.
        budget.RecordReplacement(100_000, 3);
        var deferred = budget.CheckDelay(31_000, quiet);
        Assert.That(deferred.TotalSeconds, Is.InRange(90d, 91d));
        Assert.That(budget.CheckDelay(120_000, quiet), Is.EqualTo(quiet));
        Assert.That(budget.CheckDelay(130_000, quiet), Is.EqualTo(quiet));
        Assert.That(budget.TryReserve(100_000, 120_999, 400 * MiB, 90 * MiB, fullCollections: 3), Is.False);
        var due = 31_000 + (long)deferred.TotalMilliseconds;
        Assert.That(budget.TryReserve(100_000, due, 400 * MiB, 90 * MiB, fullCollections: 3), Is.True);
        Assert.That(budget.TryReserve(100_000, due + 1, 600 * MiB, 90 * MiB), Is.False);
    }

    [Test]
    public void ReplacedLargeLibraryCanBeCollectedBeforeHeapStatisticsShowItAsFree()
    {
        const long MiB = 1024 * 1024;
        var budget = new SteamConnectService.InventoryMemoryBudget();
        bool Reserve(long time, long allocated, int collections) =>
            budget.TryReserve(50000, time, allocated * MiB, 26 * MiB, visible: true, fullCollections: collections);

        Assert.That(Reserve(1000, 500, 5), Is.False, "An initial load is not a replacement");
        budget.RecordReplacement(500, 5);
        Assert.That(Reserve(2000, 500, 5), Is.False);
        budget.RecordReplacement(50000, 5);
        Assert.That(Reserve(3000, 500, 6), Is.False, "The runtime already collected the old library");
        budget.RecordReplacement(50000, 6);
        Assert.That(Reserve(4000, 500, 6), Is.True);
        Assert.That(Reserve(130000, 700, 6), Is.False, "The same replacement can only be claimed once");
        budget.RecordReplacement(50000, 7);
        Assert.That(Reserve(140000, 700, 7), Is.True);
        budget.RecordReplacement(50000, 8);
        Assert.That(Reserve(145000, 800, 8), Is.False, "Cooldown after a new replacement");
        Assert.That(Reserve(270000, 800, 8), Is.True);
    }

    [Test]
    public void VisibleInactiveLibraryNeedsMoreEmptyMemoryAndSharesTheBackgroundCooldown()
    {
        const long MiB = 1024 * 1024;
        var budget = new SteamConnectService.InventoryMemoryBudget();
        Assert.That(budget.TryReserve(50000, 2000, 300 * MiB, 30 * MiB, visible: true), Is.False);
        Assert.That(budget.TryReserve(50000, 4000, 300 * MiB, 64 * MiB, visible: true), Is.True);
        Assert.That(budget.TryReserve(50000, 5000, 500 * MiB, 90 * MiB), Is.False);
        Assert.That(budget.TryReserve(50000, 125000, 500 * MiB, 30 * MiB), Is.True);
        Assert.That(budget.TryReserve(50000, 250000, 501 * MiB, 90 * MiB, visible: true), Is.False);
    }

    [Test]
    public void ForegroundReclamationNeedsMoreFreeMemoryAndSharesTheBackgroundCooldown()
    {
        const long MiB = 1024 * 1024;
        var budget = new SteamConnectService.InventoryMemoryBudget();
        bool TryForeground(int games, long now, long free) =>
            budget.TryReserve(games, now, 300 * MiB, free * MiB, visible: true, foreground: true);

        Assert.That(TryForeground(24999, 20000, 100), Is.False);
        Assert.That(TryForeground(25000, 30000, 63), Is.False);
        Assert.That(TryForeground(25000, 40000, 64), Is.True);
        Assert.That(budget.TryReserve(50000, 50000, 500 * MiB, 90 * MiB), Is.False);
        Assert.That(budget.TryReserve(50000, 165000, 500 * MiB, 30 * MiB), Is.True);
        Assert.That(budget.TryReserve(50000, 175000, 700 * MiB, 100 * MiB, visible: true, foreground: true), Is.False);
    }

    [Test, NonParallelizable]
    public async Task OnlyReplacingALargeLibraryWithAnotherLargeLibraryRequestsAnIdleCheck()
    {
        var steam = new Mock<ISteamService>();
        var next = Array.Empty<SteamApp>();
        steam.Setup(s => s.GetAppInfoEdits()).Returns(new Dictionary<uint, SteamAppEdit>());
        steam.Setup(s => s.GetDownloadingAppList()).Returns([]);
        steam.Setup(s => s.ReadAppInfosInBatchesAsync(It.IsAny<Action<IReadOnlyList<SteamApp>>>(), It.IsAny<CancellationToken>()))
            .Returns<Action<IReadOnlyList<SteamApp>>, CancellationToken>((publish, _) =>
            {
                if (next.Length > 0) publish(next);
                return Task.CompletedTask;
            });
        using var service = new SteamConnectService(steam.Object, Mock.Of<ISteamworksLocalApiService>(), Mock.Of<ISteamworksWebApiService>());
        int requested = 0;
        void OnReplaced() => requested++;
        SteamConnectService.LargeInventoryReplaced += OnReplaced;
        try
        {
            var large = Enumerable.Range(1, 25000).Select(i => new SteamApp((uint)i)).ToArray();
            next = large;
            await service.RefreshGamesListAsync(showToast: false);
            Assert.That(requested, Is.Zero, "Initial population");
            next = [];
            await service.RefreshGamesListAsync(showToast: false);
            Assert.That(requested, Is.Zero, "An empty local read keeps the existing library");
            next = large;
            await service.RefreshGamesListAsync(showToast: false);
            Assert.That(requested, Is.EqualTo(1), "A completed large replacement");
            next = [new SteamApp(99999)];
            await service.RefreshGamesListAsync(showToast: false);
            next = large;
            await service.RefreshGamesListAsync(showToast: false);
            Assert.That(requested, Is.EqualTo(1), "Switching to or from a small library");
        }
        finally
        {
            SteamConnectService.LargeInventoryReplaced -= OnReplaced;
        }
    }

    [Test]
    public void BackgroundReclamationRequiresALargeLibraryAndSignificantNewGarbage()
    {
        const long MiB = 1024 * 1024;
        var budget = new SteamConnectService.InventoryMemoryBudget();
        Assert.That(budget.TryReserve(1000, 100, 300 * MiB, 80 * MiB), Is.False);
        Assert.That(budget.TryReserve(50000, 200, 300 * MiB, 8 * MiB), Is.False);
        Assert.That(budget.TryReserve(50000, 300, 300 * MiB, 80 * MiB), Is.True);
        Assert.That(budget.TryReserve(50000, 4000, 305 * MiB, 80 * MiB), Is.False);
        Assert.That(budget.TryReserve(50000, 125000, 305 * MiB, 80 * MiB), Is.False);
        Assert.That(budget.TryReserve(50000, 125001, 500 * MiB, 80 * MiB), Is.True);
        Assert.That(budget.TryReserve(50000, 127000, 700 * MiB, 80 * MiB), Is.False);
    }
#endif

    [TestCase(1, 44)]
    [TestCase(2, 44)]
    [TestCase(3, 68)]
    [TestCase(5, 68)]
    [TestCase(6, 110)]
    public void CommonSetsOfLocalizedTitlesAvoidAnArrayPerGame(int distinct, int byteBudget)
    {
        var titles = Enumerable.Range(0, distinct).Select(i => $"title {i}").ToArray();
        var names = Enumerable.Range(0, 7).ToDictionary(i => $"language{i}",
            i => titles[i % distinct], StringComparer.OrdinalIgnoreCase);
        var builder = new SteamAppLocalizedNames.Builder();
        var games = Enumerable.Range(0, 4096).Select(i => new SteamApp((uint)i)
        {
            Name = titles[0],
            LocalizedNames = names,
        }).ToArray();

        builder.Compact(games[0]);
        var start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 1; i < games.Length; i++)
            builder.Compact(games[i]);
        var bytes = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.That(bytes, Is.LessThan(byteBudget * (long)games.Length));
        foreach (var game in games.Take(2).Concat(games.TakeLast(2)))
        {
            var translations = (SteamAppLocalizedNames)game.LocalizedNames!;
            Assert.That(translations.SearchTitles.ToArray(), Is.EqualTo(titles));
            Assert.That(translations.ToArray(), Is.EqualTo(names.ToArray()));
            Assert.That(translations["LANGUAGE6"], Is.EqualTo(names["language6"]));
        }
    }

    [Test]
    public void RepeatedLanguageTitlesKeepDictionaryOrderWithoutAReferenceForEveryTranslation()
    {
        var builder = new SteamAppLocalizedNames.Builder();
        var examples = Enumerable.Range(0, 4).Select(sample => Enumerable.Range(0, 28)
            .Select(index => sample == 3 ? 27 - index : index)
            .ToDictionary(index => $"language{index}", index =>
                index % 7 == sample ? "alternative" : "original", StringComparer.OrdinalIgnoreCase)).ToArray();
        var games = Enumerable.Range(0, 1024).Select(index => new SteamApp((uint)index)
        {
            Name = "original",
            LocalizedNames = examples[index % examples.Length],
        }).ToArray();
        var start = GC.GetAllocatedBytesForCurrentThread();
        foreach (var app in games)
            builder.Compact(app);
        var bytes = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.That(bytes, Is.LessThan(144L * games.Length));
        foreach (var game in games.Take(4).Concat(games.TakeLast(4)))
        {
            var names = game.LocalizedNames!;
            var original = examples[game.AppId % examples.Length];
            Assert.That(names.Count, Is.EqualTo(28));
            Assert.That(names.Values, Is.EqualTo(original.Values));
            Assert.That(names.Keys, Is.EqualTo(original.Keys));
            Assert.That(names.ToArray(), Is.EqualTo(original.ToArray()));
            Assert.That(names["LANGUAGE4"], Is.EqualTo(original["language4"]));
        }
    }

    [Test]
    public void RareTranslationCombinationsDoNotKeepSeparateLanguageArraysForEveryGame()
    {
        var examples = Enumerable.Range(0, 27).Select(sample => Enumerable.Range(0, 28)
            .ToDictionary(index => $"lang{index}", index =>
                index == sample ? "different" : "same", StringComparer.OrdinalIgnoreCase)).ToArray();
        var games = Enumerable.Range(0, 1024).Select(index => new SteamApp((uint)index)
        {
            Name = "same",
            LocalizedNames = examples[index % examples.Length],
        }).ToArray();
        var builder = new SteamAppLocalizedNames.Builder();
        var start = GC.GetAllocatedBytesForCurrentThread();
        foreach (var app in games)
            builder.Compact(app);
        var bytes = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.That(bytes, Is.LessThan(305L * games.Length));
        foreach (var game in games.Take(54))
        {
            var original = examples[game.AppId % examples.Length];
            Assert.That(game.LocalizedNames!.ToArray(), Is.EqualTo(original.ToArray()));
            Assert.That(game.LocalizedNames!.Values, Is.EqualTo(original.Values));
            Assert.That(game.LocalizedNames!["LANG6"], Is.EqualTo(original["lang6"]));
        }
    }

    [Test]
    public async Task InventorySharesIdenticalTitlesAndKeepsLanguageKeysAndEditedNames()
    {
        var steam = new Mock<ISteamService>();
        var app = new SteamApp(101) { Name = "Sample title", BaseName = "Sample title" };
        var translations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["english"] = new string(app.Name!.ToCharArray()),
            ["schinese"] = "示例游戏",
            ["french"] = new string(app.Name.ToCharArray()),
            ["spanish"] = "Juego",
            ["latam"] = new string("Juego".ToCharArray()),
        };
        app.LocalizedNames = translations;
        var other = new SteamApp(102) { Name = "Other", LocalizedNames =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            { ["english"] = "Other", ["schinese"] = "另一个游戏", ["french"] = "Autre",
              ["spanish"] = "Otro", ["latam"] = "Otro" } };
        steam.Setup(s => s.GetAppInfoEdits()).Returns(new Dictionary<uint, SteamAppEdit>());
        steam.Setup(s => s.GetDownloadingAppList()).Returns([]);
        steam.Setup(s => s.ReadAppInfosInBatchesAsync(It.IsAny<Action<IReadOnlyList<SteamApp>>>(), It.IsAny<CancellationToken>()))
            .Returns<Action<IReadOnlyList<SteamApp>>, CancellationToken>((publish, _) =>
            {
                publish([app]);
                publish([other]);
                return Task.CompletedTask;
            });
        using var service = new SteamConnectService(steam.Object, Mock.Of<ISteamworksLocalApiService>(), Mock.Of<ISteamworksWebApiService>());
        await service.RefreshGamesListAsync(showToast: false);
        var stored = service.SteamApps.Lookup(101).Value;
        Assert.That(stored.LocalizedNames, Is.Not.Null);
        var names = stored.LocalizedNames!;
        Assert.That(names.ToArray(), Is.EqualTo(translations.ToArray()));
        Assert.That(names.Keys, Is.EqualTo(translations.Keys));
        Assert.That(names.Values, Is.EqualTo(translations.Values));
        Assert.That(names.ContainsKey("LATAM"), Is.True);
        Assert.That(names.TryGetValue("missing", out _), Is.False);
        Assert.Throws<KeyNotFoundException>(() => _ = names["missing"]);
        Assert.That(stored.GetLocalizedDisplayName("SC_SCHINESE"), Is.EqualTo("示例游戏"));
        Assert.That(other.GetLocalizedDisplayName("schinese"), Is.EqualTo("另一个游戏"));
        Assert.That(names["English"], Is.SameAs(stored.Name));
        Assert.That(names["french"], Is.SameAs(stored.Name));
        Assert.That(names["latam"], Is.SameAs(names["spanish"]));
        stored.ApplyAppInfoEdit(new SteamAppEdit { Name = "Edited" });
        Assert.That(stored.GetLocalizedDisplayName("schinese"), Is.EqualTo("Edited"));
        stored.ApplyAppInfoEdit(new SteamAppEdit());
        Assert.That(stored.GetLocalizedDisplayName("schinese"), Is.EqualTo("示例游戏"));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task StartingSteamWithoutAnAccountKeepsAndRefreshesCachedGames(bool emptyCache)
    {
        var steam = new Mock<ISteamService>();
        var local = new Mock<ISteamworksLocalApiService>();
        var web = new Mock<ISteamworksWebApiService>();
        var refreshStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var newBatch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var processId = 0;
        steam.Setup(x => x.GetSteamProcessPid()).Returns(() => Volatile.Read(ref processId));
        steam.Setup(x => x.GetAppInfoEdits()).Returns(new Dictionary<uint, SteamAppEdit>());
        steam.Setup(x => x.GetDownloadingAppList()).Returns([]);
        steam.Setup(x => x.ReadAppInfosInBatchesAsync(It.IsAny<Action<IReadOnlyList<SteamApp>>>(), It.IsAny<CancellationToken>()))
            .Returns<Action<IReadOnlyList<SteamApp>>, CancellationToken>(async (publish, token) =>
            {
                if (Volatile.Read(ref processId) == 0)
                {
                    publish([new SteamApp(10) { Name = "Cached game" }]);
                    return;
                }

                refreshStarted.TrySetResult();
                await newBatch.Task.WaitAsync(token);
                if (!emptyCache)
                    publish([new SteamApp(20) { Name = "Refreshed cached game" }]);
            });
        local.Setup(x => x.Initialize()).Returns(false);
        using var service = new SteamConnectService(steam.Object, local.Object, web.Object);
        await service.RefreshGamesListAsync(showToast: false);

        var observedProcessId = 0;
        Volatile.Write(ref processId, 100);
        Assert.That(service.TryInitializeSteamConnection(ref observedProcessId, out _), Is.False);
        Assert.That(service.SteamApps.Items.Select(app => app.AppId), Is.EqualTo(new uint[] { 10 }));
        await refreshStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        newBatch.SetResult();
        Assert.That(() => service.IsLoadingGameList, Is.False.After(2000, 20));
        Assert.That(service.SteamApps.Items.Select(app => app.AppId), Is.EqualTo(new uint[] { emptyCache ? 10u : 20u }));
    }

    [Test]
    public async Task SwitchingAccountCancelsOldLoadAndShowsNewBatches()
    {
        var steam = new Mock<ISteamService>();
        var local = new Mock<ISteamworksLocalApiService>();
        var web = new Mock<ISteamworksWebApiService>();
        var firstBatch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var processId = 100;
        long steamId = 76561198000000001;
        var readCount = 0;

        steam.SetupGet(x => x.IsRunningSteamProcess).Returns(true);
        steam.Setup(x => x.GetSteamProcessPid()).Returns(() => Volatile.Read(ref processId));
        steam.Setup(x => x.GetAppInfoEdits()).Returns(new Dictionary<uint, SteamAppEdit>());
        steam.Setup(x => x.GetDownloadingAppList()).Returns(new List<SteamApp>());
        steam.Setup(x => x.ReadAppInfosInBatchesAsync(It.IsAny<Action<IReadOnlyList<SteamApp>>>(), It.IsAny<CancellationToken>()))
            .Returns<Action<IReadOnlyList<SteamApp>>, CancellationToken>(async (publish, token) =>
            {
                if (Interlocked.Increment(ref readCount) == 1)
                {
                    publish([new SteamApp(10) { Name = "First account" }]);
                    firstBatch.TrySetResult();
                    await blocked.Task.WaitAsync(token);
                    publish([new SteamApp(11) { Name = "Stale result" }]);
                }
                else
                {
                    publish([new SteamApp(20) { Name = "Second account" }]);
                }
            });
        local.Setup(x => x.Initialize()).Returns(true);
        local.Setup(x => x.GetSteamId64()).Returns(() => Volatile.Read(ref steamId));
        local.Setup(x => x.OwnsApps(It.IsAny<IEnumerable<SteamApp>>())).Returns<IEnumerable<SteamApp>>(apps => apps);
        using var service = new SteamConnectService(steam.Object, local.Object, web.Object) { IsDisposedClient = false };

        var oldRefresh = service.RefreshGamesListAsync(showToast: false);
        await firstBatch.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Multiple(() =>
        {
            Assert.That(service.IsLoadingGameList, Is.True);
            Assert.That(service.SteamApps.Items.Select(x => x.AppId), Is.EquivalentTo(new uint[] { 10 }));
            Assert.That(oldRefresh.IsCompleted, Is.False);
        });

        Volatile.Write(ref processId, 200);
        Volatile.Write(ref steamId, 76561198000000002);
        var newRefresh = service.RefreshGamesListAsync(showToast: false);
        await Task.WhenAll(oldRefresh, newRefresh).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Multiple(() =>
        {
            Assert.That(service.SteamApps.Items.Select(x => x.AppId), Is.EquivalentTo(new uint[] { 20 }));
            Assert.That(service.IsLoadingGameList, Is.False);
            Assert.That(service.IsDisposedClient, Is.True);
        });
        local.Verify(x => x.Initialize(), Times.Exactly(2));
    }

    [Test]
    public async Task RefreshUsesCurrentAccountAndOfflineCache()
    {
        var steam = new Mock<ISteamService>();
        var local = new Mock<ISteamworksLocalApiService>();
        var web = new Mock<ISteamworksWebApiService>();
        var processId = 200;
        long steamId = 76561198000000002;
        var readCount = 0;
        steam.SetupGet(x => x.IsRunningSteamProcess).Returns(() => processId != 0);
        steam.Setup(x => x.GetSteamProcessPid()).Returns(() => processId);
        steam.Setup(x => x.GetAppInfoEdits()).Returns(new Dictionary<uint, SteamAppEdit>());
        steam.Setup(x => x.GetDownloadingAppList()).Returns(new List<SteamApp>());
        steam.Setup(x => x.ReadAppInfosInBatchesAsync(It.IsAny<Action<IReadOnlyList<SteamApp>>>(), It.IsAny<CancellationToken>()))
            .Returns<Action<IReadOnlyList<SteamApp>>, CancellationToken>((publish, _) =>
            {
                if (++readCount == 1) publish([new SteamApp(20) { Name = "Account B" }]);
                else if (readCount == 2) publish([new SteamApp(30) { Name = "Account C" }]);
                else if (readCount == 3)
                {
                    // The Steam parser reuses and clears its batch after the callback returns.
                    var batch = new List<SteamApp> { new(40) { Name = "Offline" } };
                    publish(batch);
                    batch.Clear();
                }
                else if (readCount == 6)
                    publish([new SteamApp(50) { Name = "Recovered offline cache" }]);
                return Task.CompletedTask;
            });
        local.Setup(x => x.Initialize()).Returns(true);
        local.Setup(x => x.GetSteamId64()).Returns(() => steamId);
        local.Setup(x => x.OwnsApps(It.IsAny<IEnumerable<SteamApp>>())).Returns<IEnumerable<SteamApp>>(apps => apps);
        using var service = new SteamConnectService(steam.Object, local.Object, web.Object);

        await service.RefreshGamesListAsync(showToast: false);
        service.CurrentSteamUser = new SteamUser { SteamId64 = steamId };
        service.IsConnectToSteam = true;
        steamId = 76561198000000003;
        await service.RefreshGamesListAsync(showToast: false);
        Assert.Multiple(() =>
        {
            Assert.That(service.SteamApps.Items.Select(x => x.AppId), Is.EquivalentTo(new uint[] { 30 }));
            Assert.That(service.CurrentSteamUser, Is.Null);
            Assert.That(service.IsConnectToSteam, Is.False);
        });

        processId = 0;
        await service.RefreshGamesListAsync(showToast: false);
        Assert.That(service.SteamApps.Items.Select(x => x.AppId), Is.EquivalentTo(new uint[] { 40 }));
        for (var attempt = 0; attempt < 2; attempt++)
        {
            await service.RefreshGamesListAsync(showToast: false);
            Assert.Multiple(() =>
            {
                Assert.That(service.SteamApps.Items.Select(x => x.AppId), Is.EqualTo(new uint[] { 40 }));
                Assert.That(service.IsLoadingGameList, Is.False);
            });
        }

        await service.RefreshGamesListAsync(showToast: false);
        Assert.That(service.SteamApps.Items.Select(x => x.AppId), Is.EqualTo(new uint[] { 50 }));
        local.Verify(x => x.Initialize(), Times.Exactly(2));
        local.Verify(x => x.OwnsApps(It.IsAny<IEnumerable<SteamApp>>()), Times.Exactly(2));
    }

    [Test]
    public async Task ExitingSteamDuringInventoryLoadReloadsFromCache()
    {
        var steam = new Mock<ISteamService>();
        var local = new Mock<ISteamworksLocalApiService>();
        var web = new Mock<ISteamworksWebApiService>();
        var accountReadStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var processId = 100;
        steam.SetupGet(x => x.IsRunningSteamProcess).Returns(() => Volatile.Read(ref processId) != 0);
        steam.Setup(x => x.GetSteamProcessPid()).Returns(() => Volatile.Read(ref processId));
        steam.Setup(x => x.GetAppInfoEdits()).Returns(new Dictionary<uint, SteamAppEdit>());
        steam.Setup(x => x.GetDownloadingAppList()).Returns(new List<SteamApp>());
        steam.Setup(x => x.ReadAppInfosInBatchesAsync(It.IsAny<Action<IReadOnlyList<SteamApp>>>(), It.IsAny<CancellationToken>()))
            .Returns<Action<IReadOnlyList<SteamApp>>, CancellationToken>(async (publish, token) =>
            {
                if (Volatile.Read(ref processId) != 0)
                {
                    accountReadStarted.TrySetResult();
                    await Task.Delay(Timeout.Infinite, token);
                }
                else
                {
                    publish([new SteamApp(20) { Name = "Cached game" }]);
                }
            });
        local.Setup(x => x.Initialize()).Returns(true);
        local.Setup(x => x.GetSteamId64()).Returns(76561198000000001);
        using var service = new SteamConnectService(steam.Object, local.Object, web.Object);

        var refresh = service.RefreshGamesListAsync(showToast: false);
        await accountReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var observedProcessId = 100;
        Volatile.Write(ref processId, 0);
        Assert.That(service.TryInitializeSteamConnection(ref observedProcessId, out _), Is.False);
        await refresh.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.That(() => service.SteamApps.Items.Select(app => app.AppId).ToArray(), Is.EqualTo(new uint[] { 20 }).After(2000, 20));
        local.Verify(x => x.Initialize(), Times.Once);
        local.Verify(x => x.OwnsApps(It.IsAny<IEnumerable<SteamApp>>()), Times.Never);
    }

    [TestCase(false, 0L)]
    [TestCase(true, 0L)]
    [TestCase(true, SteamIdConvert.UndefinedId)]
    public async Task UnavailableSteamSessionLoadsCachedGames(bool initialized, long steamId)
    {
        var steam = new Mock<ISteamService>();
        var local = new Mock<ISteamworksLocalApiService>();
        var web = new Mock<ISteamworksWebApiService>();
        steam.SetupGet(x => x.IsRunningSteamProcess).Returns(true);
        steam.Setup(x => x.GetSteamProcessPid()).Returns(100);
        steam.Setup(x => x.GetAppInfoEdits()).Returns(new Dictionary<uint, SteamAppEdit>());
        steam.Setup(x => x.GetDownloadingAppList()).Returns(new List<SteamApp>());
        steam.Setup(x => x.ReadAppInfosInBatchesAsync(It.IsAny<Action<IReadOnlyList<SteamApp>>>(), It.IsAny<CancellationToken>()))
            .Returns<Action<IReadOnlyList<SteamApp>>, CancellationToken>((publish, _) =>
            {
                publish([new SteamApp(20) { Name = "Cached game" }]);
                return Task.CompletedTask;
            });
        local.Setup(x => x.Initialize()).Returns(initialized);
        local.Setup(x => x.GetSteamId64()).Returns(steamId);
        using var service = new SteamConnectService(steam.Object, local.Object, web.Object)
        {
            CurrentSteamUser = new SteamUser { SteamId64 = 76561198000000001 },
            IsConnectToSteam = true,
        };

        await service.RefreshGamesListAsync(showToast: false);

        Assert.Multiple(() =>
        {
            Assert.That(service.SteamApps.Items.Select(app => app.AppId), Is.EqualTo(new uint[] { 20 }));
            Assert.That(service.CurrentSteamUser, Is.Null);
            Assert.That(service.IsConnectToSteam, Is.False);
            Assert.That(service.IsDisposedClient, Is.True);
        });
        local.Verify(x => x.DisposeSteamClient(), Times.Once);
        local.Verify(x => x.OwnsApps(It.IsAny<IEnumerable<SteamApp>>()), Times.Never);
    }

    [Test]
    public async Task ChangingSteamPathCancelsOldInventoryAndRefreshesNewFiles()
    {
        var steam = new Mock<ISteamService>();
        var local = new Mock<ISteamworksLocalApiService>();
        var web = new Mock<ISteamworksWebApiService>();
        var firstBatch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var newBatch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var readCount = 0;
        steam.SetupGet(x => x.IsRunningSteamProcess).Returns(false);
        steam.Setup(x => x.GetSteamProcessPid()).Returns(0);
        steam.Setup(x => x.GetAppInfoEdits()).Returns(new Dictionary<uint, SteamAppEdit>());
        steam.Setup(x => x.GetDownloadingAppList()).Returns(new List<SteamApp>());
        steam.Setup(x => x.ReadAppInfosInBatchesAsync(It.IsAny<Action<IReadOnlyList<SteamApp>>>(), It.IsAny<CancellationToken>()))
            .Returns<Action<IReadOnlyList<SteamApp>>, CancellationToken>(async (publish, token) =>
            {
                if (Interlocked.Increment(ref readCount) == 1)
                {
                    publish([new SteamApp(10) { Name = "Old path" }]);
                    firstBatch.TrySetResult();
                    await blocked.Task.WaitAsync(token);
                    publish([new SteamApp(11) { Name = "Stale path" }]);
                }
                else
                {
                    publish([new SteamApp(20) { Name = "New path" }]);
                    newBatch.TrySetResult();
                }
            });
        using var service = new SteamConnectService(steam.Object, local.Object, web.Object);
        // Linux starts the platform password prompt when enabling the download watcher.
        var testWatcher = !OperatingSystem.IsLinux();
        if (testWatcher) service.IsWatchSteamDownloading = true;
        service.WatchDownloadingSteamAppIds.Add(10);
        service.SteamUsers.AddOrUpdate(new SteamUser { SteamId64 = 76561198000000001 });
        service.CurrentSteamUser = new SteamUser { SteamId64 = 76561198000000001 };
        service.IsConnectToSteam = true;

        var oldRefresh = service.RefreshGamesListAsync(showToast: false);
        await firstBatch.Task.WaitAsync(TimeSpan.FromSeconds(10));
        service.OnSteamProgramPathChanged();
        await Task.WhenAll(oldRefresh, newBatch.Task).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.That(SpinWait.SpinUntil(() => !service.IsLoadingGameList, TimeSpan.FromSeconds(10)), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(service.SteamApps.Items.Select(x => x.AppId), Is.EquivalentTo(new uint[] { 20 }));
            Assert.That(service.SteamUsers.Count, Is.Zero);
            Assert.That(service.CurrentSteamUser, Is.Null);
            Assert.That(service.WatchDownloadingSteamAppIds, Is.Empty);
            Assert.That(service.IsConnectToSteam, Is.False);
        });
        if (testWatcher)
        {
            steam.Verify(x => x.StopWatchSteamDownloading(), Times.Once);
            steam.Verify(x => x.StartWatchSteamDownloading(It.IsAny<Action<SteamApp>>(), It.IsAny<Action<uint>>()), Times.Exactly(2));
        }
    }
}
