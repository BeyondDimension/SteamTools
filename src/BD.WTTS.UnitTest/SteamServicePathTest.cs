using System.IO.Hashing;
using System.Text;
using BD.SteamClient.Models;
using BD.SteamClient.Services;
using BD.SteamClient.Services.Implementation;
using BD.SteamClient.Services.Mvvm;
using BD.WTTS.GameList.Saves;
using BD.WTTS.Services;
using BD.WTTS.Services.Implementation;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ReactiveUI.Reactive.Builder;
using System.Reactive.Concurrency;

namespace BD.WTTS.UnitTest;

public sealed class SteamServicePathTest
{
    string directory = null!;
    string first = null!;
    string second = null!;

    [SetUp]
    public void SetUp()
    {
        directory = Path.Combine(Path.GetTempPath(), "WttsSteamPathTest-" + Guid.NewGuid());
        first = Path.Combine(directory, "first");
        second = Path.Combine(directory, "second");
        CreateSteam(first, "first-account", 1001, 129);
        CreateSteam(second, "second-account", 2001, 1);
    }

    [TearDown]
    public void TearDown() => Directory.Delete(directory, recursive: true);

    [Test]
    public async Task ConfiguredProgramChangesExecutableDirectoryAndSteamFilesWithoutRecreatingService()
    {
        var service = new TestSteamService();
        var automaticProgram = service.SteamProgramPath;
        var automaticDirectory = service.SteamDirPath;

        service.ConfiguredPath = Path.Combine(first, "steam.exe");
        Assert.That(service.SteamProgramPath, Is.EqualTo(service.ConfiguredPath));
        Assert.That(service.SteamDirPath, Is.EqualTo(first));
        Assert.That(service.GetRememberUserList().Select(user => user.AccountName), Is.EqualTo(new[] { "first-account" }));
        Assert.That((await service.GetAppInfos()).Select(app => app.AppId), Is.EqualTo(Enumerable.Range(1001, 129).Select(id => (uint)id)));

        service.ConfiguredPath = Path.Combine(second, "steam.exe");
        Assert.That(service.SteamProgramPath, Is.EqualTo(service.ConfiguredPath));
        Assert.That(service.SteamDirPath, Is.EqualTo(second));
        Assert.That(service.GetRememberUserList().Select(user => user.AccountName), Is.EqualTo(new[] { "second-account" }));
        Assert.That((await service.GetAppInfos()).Select(app => app.AppId), Is.EqualTo(new uint[] { 2001 }));

        service.ConfiguredPath = null;
        Assert.That(service.SteamProgramPath, Is.EqualTo(automaticProgram));
        Assert.That(service.SteamDirPath, Is.EqualTo(automaticDirectory));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task PublishedInventoryModelsRaiseChangesInsideAndAfterEveryBatch(bool sharded)
    {
        if (sharded)
            WriteShard(first, 0, 1001, 129, metadataSize: 66);
        var service = new TestSteamService { ConfiguredPath = Path.Combine(first, "steam.exe") };
        var sizes = new List<int>();
        var pending = new List<Task>();
        await SteamAppInventoryReader.ReadAsync(service, batch =>
        {
            sizes.Add(batch.Count);
            var app = batch[0];
            Assert.That(app.DisplayName, Is.Not.Empty);
            AssertLive(app);
            var last = batch[^1];
            pending.Add(Task.Run(() => AssertLive(last)));
        });
        await Task.WhenAll(pending);
        Assert.That(sizes, Is.EqualTo(new[] { 128, 1 }));
        AssertLive(new SteamApp(1300));
    }

    [TestCase(1)]
    [TestCase(3)]
    [TestCase(4)]
    public async Task SelectedInventoryPreservesVisibilityOrderAndLiveRows(int version)
    {
        if (version == 4)
            WriteShard(first, 0, 1001, 387, metadataSize: 66, rich: true);
        else
            CreateSteam(first, "account", 1001, 387, version, detailed: true);
        var service = new TestSteamService
        {
            ConfiguredPath = Path.Combine(first, "steam.exe"), HiddenApps = new() { [1010] = "Hidden" },
        };
        var all = new List<SteamApp>();
        await SteamAppInventoryReader.ReadAsync(service, all.AddRange);
        var queries = new List<uint>();
        var matches = new List<SteamApp>();
        var existing = new SteamApp(90210);
        int notified = 0;
        existing.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(existing.Name)) notified++; };
        await SteamAppInventoryReader.ReadMatchingAsync(service, id =>
        {
            if (queries.Count == 0)
                existing.Name = "Listen while looking up names";
            queries.Add(id);
            return id % 2 == 0;
        }, matches.Add, default);
        Assert.That(queries, Is.EqualTo(all.Select(app => app.AppId)));
        Assert.That(queries, Does.Not.Contain(1010u));
        Assert.That(notified, Is.EqualTo(1));
        Assert.That(matches.Select(app => (app.AppId, app.Name, app.CloudQuota)),
            Is.EqualTo(all.Where(app => app.AppId % 2 == 0).Select(app => (app.AppId, app.Name, app.CloudQuota))));
        AssertLive(matches[0]);
    }

    [Test]
    public async Task SaveDiscoveryCompletesMissingRulesWithoutOverwritingLiveRowsOrImportingUnrelatedGames()
    {
        CreateSteam(first, "account", 1001, 6, version: 3, detailed: true);
        var service = new TestSteamService
        {
            ConfiguredPath = Path.Combine(first, "steam.exe"), HiddenApps = new() { [1005] = "Hidden" },
        };
        var current = new SteamApp(1001) { Name = "My live name", State = 4, InstalledDir = "LiveFolder" };
        var known = new SteamApp(1002) { SaveFiles = [new(1002, "WinAppDataLocal", "LocalEdit", "*")] };
        var games = new Dictionary<uint, SteamApp> { [1001] = current, [1002] = known };
        var installed = new Dictionary<uint, SteamApp> { [1003] = new(1003) };
        var localIds = new HashSet<uint> { 1004, 1005 };
        await GameSaveScanner.ReadMissingRulesAsync(service, games, installed, localIds, default);
        Assert.That(games.Keys, Is.EquivalentTo(new uint[] { 1001, 1002, 1003, 1004 }));
        Assert.That(current.SaveFiles, Is.Null);
        Assert.That(games[1001].SaveFiles!.Single().Path, Is.EqualTo("Game0/Saves"));
        Assert.That(games[1001].Name, Is.EqualTo(current.Name));
        Assert.That(games[1001].InstalledDir, Is.EqualTo(current.InstalledDir));
        Assert.That(games[1001].State, Is.EqualTo(current.State));
        Assert.That(games[1002], Is.SameAs(known));
        Assert.That(known.SaveFiles!.Single().Path, Is.EqualTo("LocalEdit"));

        games.Clear();
        await GameSaveScanner.ReadMissingRulesAsync(service, games, installed, localIds, default);
        Assert.That(games.Keys, Is.EquivalentTo(new uint[] { 1001, 1002, 1003, 1004, 1006 }));
    }

    [Test]
    public async Task SelectedInventorySkipsUnrequestedRecordsBeforeAllocatingModels()
    {
        const int count = 50_000;
        const uint firstId = 1_000_000;
        WriteRichShards(firstId, count);

        var service = new TestSteamService { ConfiguredPath = Path.Combine(first, "steam.exe") };
        var matches = new List<SteamApp>();
        long start = 0, allocated = 0;
        int visited = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        await SteamAppInventoryReader.ReadMatchingAsync(service, id =>
        {
            if (visited++ == 0)
                start = GC.GetAllocatedBytesForCurrentThread();
            allocated = GC.GetAllocatedBytesForCurrentThread() - start;
            return id == firstId || id == firstId + count - 1;
        }, matches.Add, default);
        clock.Stop();

        Assert.That(visited, Is.EqualTo(count));
        Assert.That(matches.Select(x => x.AppId), Is.EquivalentTo(new[] { firstId, firstId + count - 1 }));
        TestContext.Progress.WriteLine($"Selected {matches.Count} of {count:N0} games in {clock.ElapsedMilliseconds} ms, " +
            $"{allocated / 1048576d:F2} MiB allocated between the first and last ID check.");
        Assert.That(allocated, Is.LessThan(count * 128L));
    }

    [Test]
    public async Task SelectedInventorySupportsCustomServicesAndCancellation()
    {
        var steam = new Mock<ISteamService>(MockBehavior.Strict);
        var source = new[] { new SteamApp(1), new SteamApp(2), new SteamApp(3), new SteamApp(4) };
        steam.Setup(x => x.ReadAppInfosInBatchesAsync(It.IsAny<Action<IReadOnlyList<SteamApp>>>(), It.IsAny<CancellationToken>()))
            .Returns<Action<IReadOnlyList<SteamApp>>, CancellationToken>((publish, _) =>
            {
                publish(source);
                return Task.CompletedTask;
            });
        var found = new List<SteamApp>();
        await SteamAppInventoryReader.ReadMatchingAsync(steam.Object, id => id % 2 == 0, found.Add, default);
        Assert.That(found, Is.EqualTo(new[] { source[1], source[3] }));

        using var cancellation = new CancellationTokenSource();
        found.Clear();
        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await SteamAppInventoryReader.ReadMatchingAsync(steam.Object, _ => true, app =>
            {
                found.Add(app);
                cancellation.Cancel();
            }, cancellation.Token));
        Assert.That(found, Is.EqualTo(new[] { source[0] }));
    }

    [TestCase(1)]
    [TestCase(3)]
    [TestCase(4)]
    public async Task LiveInventoryChecksOnlyVisibleIdsAndLooksUpDetailsOnlyForOwnedGames(int version)
    {
        if (version == 4)
            WriteShard(first, 0, 1001, 387, metadataSize: 66, rich: true);
        else
            CreateSteam(first, "account", 1001, 387, version, detailed: true);
        var reader = new TestSteamService
        {
            ConfiguredPath = Path.Combine(first, "steam.exe"), HiddenApps = new() { [1010] = "Hidden" },
        };
        var all = new List<SteamApp>();
        await SteamAppInventoryReader.ReadAsync(reader, all.AddRange);
        var expected = all.Chunk(128).SelectMany(chunk => chunk.Where(g => g.AppId % 5 == 0)
            .OrderBy(g => g.Name)).ToArray();
        var checkedIds = new List<uint>();
        var local = new Mock<ISteamworksLocalApiService>(MockBehavior.Strict);
        local.Setup(x => x.OwnsApps(It.IsAny<uint>())).Returns<uint>(id => { checkedIds.Add(id); return id % 5 == 0; });
        local.Setup(x => x.GetAppData(It.IsAny<uint>(), "type")).Returns("Tool");
        local.Setup(x => x.GetAppInstallDir(It.IsAny<uint>())).Returns<uint>(id => $"Path{id}");
        local.Setup(x => x.IsAppInstalled(It.IsAny<uint>())).Returns<uint>(id => id % 10 == 0);
        var games = new List<SteamApp>();
        var checks = 0;
        await SteamAppInventoryReader.ReadOwnedAsync(reader, local.Object, () => checks++, games.AddRange, default);
        Assert.That(checks, Is.GreaterThanOrEqualTo(3));
        Assert.That(checkedIds, Is.EqualTo(all.Select(g => g.AppId)));
        Assert.That(games.Select(g => (g.AppId, g.Name, g.Developer, g.CloudQuota)),
            Is.EqualTo(expected.Select(g => (g.AppId, g.Name, g.Developer, g.CloudQuota))));
        Assert.That(games.All(g => g.InstalledDir == $"Path{g.AppId}" && g.IsInstalled == (g.AppId % 10 == 0) &&
            g.Type == BD.SteamClient.Enums.SteamAppType.Tool), Is.True);
        local.Verify(x => x.GetAppData(It.IsAny<uint>(), "type"), Times.Exactly(expected.Length));
        local.Verify(x => x.GetAppInstallDir(It.IsAny<uint>()), Times.Exactly(expected.Length));
        local.Verify(x => x.IsAppInstalled(It.IsAny<uint>()), Times.Exactly(expected.Length));
        AssertLive(games[0]);
    }

    [Test]
    public async Task OwnedInventoryPreservesEqualNameOrderWithoutPerBatchSortBuffers()
    {
        const int count = 8192;
        WriteShard(first, 0, 5000, count, metadataSize: 24, duplicateNames: true);
        var service = new TestSteamService { ConfiguredPath = Path.Combine(first, "steam.exe") };
        var account = new CompleteLibraryAccount();
        var games = new List<SteamApp>(count);
        long firstAllocation = 0, allocated = 0;
        void Append(IReadOnlyList<SteamApp> batch)
        {
            if (games.Count == 0)
                firstAllocation = GC.GetAllocatedBytesForCurrentThread();
            games.AddRange(batch);
            allocated = GC.GetAllocatedBytesForCurrentThread() - firstAllocation;
        }

        await SteamAppInventoryReader.ReadAsync(service, Append);
        var baseline = allocated;
        var expected = games.Chunk(128).SelectMany(batch => batch.OrderBy(app => app.Name))
            .Select(app => app.AppId).ToArray();
        games.Clear();
        await SteamAppInventoryReader.ReadOwnedAsync(service, account, static () => { }, Append, default);

        Assert.That(games.Count, Is.EqualTo(count));
        Assert.That(games.Select(x => x.AppId), Is.EqualTo(expected));
        Assert.That(allocated - baseline, Is.LessThan(16L * count));
    }

    sealed class CompleteLibraryAccount : ISteamworksLocalApiService
    {
        public bool OwnsApps(uint appId) => true;
        public bool IsAppInstalled(uint appId) => false;
        public string GetAppInstallDir(uint appId) => string.Empty;
        public string GetAppData(uint appId, string key) => "Game";
    }

    [Test]
    public async Task LiveInventoryCanCancelWhileSkippingManyUnownedGames()
    {
        WriteShard(first, 0, 1001, 1024, metadataSize: 66);
        var reader = new TestSteamService { ConfiguredPath = Path.Combine(first, "steam.exe") };
        var local = new Mock<ISteamworksLocalApiService>();
        var checks = 0;
        var changes = 0;
        var visible = new SteamApp(10);
        visible.PropertyChanged += (_, _) => changes++;
        using var cancellation = new CancellationTokenSource();
        await Assert.CatchAsync<OperationCanceledException>(async () =>
            await SteamAppInventoryReader.ReadOwnedAsync(reader, local.Object, () =>
            {
                visible.SizeOnDisk++;
                if (++checks == 2) cancellation.Cancel();
            }, _ => Assert.Fail("No games owned."), cancellation.Token));
        Assert.That(changes, Is.EqualTo(2));
        local.Verify(x => x.OwnsApps(It.IsAny<uint>()), Times.AtMost(128));
    }

    [Test]
    public async Task AbortedInventoryReadDoesNotSuppressChangesForOtherGames()
    {
        var service = new TestSteamService { ConfiguredPath = Path.Combine(first, "steam.exe") };
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.CatchAsync<OperationCanceledException>(() =>
            SteamAppInventoryReader.ReadAsync(service, _ => Assert.Fail(), cancelled.Token));
        AssertLive(new SteamApp(1301));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SteamAppInventoryReader.ReadAsync(service, _ => throw new InvalidOperationException()));
        AssertLive(new SteamApp(1302));
    }

    static void AssertLive(SteamApp app)
    {
        var changed = new List<string?>();
        var changing = new List<string?>();
        app.PropertyChanged += OnChanged;
        app.PropertyChanging += OnChanging;
        try
        {
            app.Name += " edit";
            app.SizeOnDisk++;
            var sameSize = app.SizeOnDisk;
            app.SizeOnDisk = sameSize;
            Assert.That(changed, Is.EqualTo(new[] { "SortAs", "Name", "DisplayName", "SizeOnDisk" }));
            Assert.That(changing, Is.EqualTo(new[] { "SizeOnDisk" }));
        }
        finally
        {
            app.PropertyChanged -= OnChanged;
            app.PropertyChanging -= OnChanging;
        }

        void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args) => changed.Add(args.PropertyName);
        void OnChanging(object? sender, System.ComponentModel.PropertyChangingEventArgs args) => changing.Add(args.PropertyName);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task OfflineRefreshKeepsLastGamesWhenLocalCacheTemporarilyYieldsNoEntries(bool sharded)
    {
        RxAppBuilder.CreateReactiveUIBuilder().WithMainThreadScheduler(ImmediateScheduler.Instance).BuildApp();
        var parsedSteam = new TestSteamService { ConfiguredPath = Path.Combine(second, "steam.exe") };
        var steam = new Mock<ISteamService>();
        steam.Setup(x => x.GetSteamProcessPid()).Returns(0);
        steam.Setup(x => x.GetAppInfoEdits()).Returns(new Dictionary<uint, SteamAppEdit>());
        steam.Setup(x => x.GetDownloadingAppList()).Returns([]);
        steam.Setup(x => x.ReadAppInfosInBatchesAsync(It.IsAny<Action<IReadOnlyList<SteamApp>>>(), It.IsAny<CancellationToken>()))
            .Returns<Action<IReadOnlyList<SteamApp>>, CancellationToken>(parsedSteam.ReadAppInfosInBatchesAsync);
        var local = new Mock<ISteamworksLocalApiService>(MockBehavior.Strict);
        var web = new Mock<ISteamworksWebApiService>(MockBehavior.Strict);
        using var connection = new SteamConnectService(steam.Object, local.Object, web.Object);

        if (sharded) WriteShard(second, 0, 2001, 1, metadataSize: 66);
        await connection.RefreshGamesListAsync(showToast: false);
        Assert.That(connection.SteamApps.Items.Select(app => app.AppId), Is.EqualTo(new uint[] { 2001 }));

        if (sharded) WriteShard(second, 0, 0, 0, metadataSize: 66);
        else File.WriteAllBytes(Path.Combine(second, "appcache", "appinfo.vdf"), []);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            await connection.RefreshGamesListAsync(showToast: false);
            Assert.That(connection.SteamApps.Items.Select(app => app.AppId), Is.EqualTo(new uint[] { 2001 }));
            Assert.That(connection.IsLoadingGameList, Is.False);
        }

        if (sharded) WriteShard(second, 0, 2002, 1, metadataSize: 66);
        else CreateSteam(second, "second-account", 2002, 1);
        await connection.RefreshGamesListAsync(showToast: false);
        Assert.That(connection.SteamApps.Items.Select(app => app.AppId), Is.EqualTo(new uint[] { 2002 }));
        local.VerifyNoOtherCalls();
        web.VerifyNoOtherCalls();
    }

    [Test]
    public void SavedAccountReaderDistinguishesCorruptionFromAnEmptyList()
    {
        var service = new TestSteamService { ConfiguredPath = Path.Combine(first, "steam.exe") };
        var path = Path.Combine(first, "config", "loginusers.vdf");
        Assert.That(service.TryGetRememberUserList(out var saved), Is.True);
        Assert.That(saved.Select(user => user.AccountName), Is.EqualTo(new[] { "first-account" }));

        File.WriteAllText(path, "\"users\" { \"unclosed", Encoding.UTF8);
        Assert.That(service.TryGetRememberUserList(out _), Is.False);

        File.WriteAllText(path, "\"users\" { }", Encoding.UTF8);
        Assert.That(service.TryGetRememberUserList(out var empty), Is.True);
        Assert.That(empty, Is.Empty);

        File.Delete(path);
        Assert.That(service.TryGetRememberUserList(out var missing), Is.True);
        Assert.That(missing, Is.Empty);
    }

    [Test]
    public async Task ChangingPathDuringBatchReadDoesNotMixTheTwoInstallations()
    {
        var service = new TestSteamService { ConfiguredPath = Path.Combine(first, "steam.exe") };
        var firstBatch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        var ids = new List<uint>();
        var read = service.ReadAppInfosInBatchesAsync(batch =>
        {
            ids.AddRange(batch.Select(app => app.AppId));
            if (ids.Count == 128)
            {
                firstBatch.TrySetResult();
                if (!resume.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Second batch was not released.");
            }
        });

        try
        {
            await firstBatch.Task.WaitAsync(TimeSpan.FromSeconds(10));
            service.ConfiguredPath = Path.Combine(second, "steam.exe");
        }
        finally { resume.Set(); }
        await read.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.That(ids, Is.EqualTo(Enumerable.Range(1001, 129).Select(id => (uint)id)));
        Assert.That((await service.GetAppInfos()).Select(app => app.AppId), Is.EqualTo(new uint[] { 2001 }));
    }

    [Test]
    public async Task SplitCacheTakesPrecedenceAndLoadsWithShardLocalKeys()
    {
        WriteShard(first, 0, 3001, 129, metadataSize: 66);
        WriteShard(first, 1, 4001, 1, metadataSize: 68);
        var service = new TestSteamService
        {
            ConfiguredPath = Path.Combine(first, "steam.exe"),
            HiddenApps = new() { [3002] = null },
        };
        var apps = new List<SteamApp>();
        var batchSizes = new List<int>();
        await service.ReadAppInfosInBatchesAsync(batch =>
        {
            apps.AddRange(batch);
            batchSizes.Add(batch.Count);
        });
        var expected = Enumerable.Range(3001, 129).Select(id => (uint)id).Where(id => id != 3002u).Append(4001u);
        Assert.That(batchSizes, Is.EqualTo(new[] { 128, 1 }));
        Assert.That(apps.Select(app => app.AppId), Is.EquivalentTo(expected));
        Assert.That(apps.Single(app => app.AppId == 4001).Name, Is.EqualTo("分片游戏 4001"));
        Assert.That(apps.All(app => app.ChangesData == null && app.OriginalData == null), Is.True);

        var inventory = new List<SteamApp>();
        await SteamAppInventoryReader.ReadAsync(service, inventory.AddRange);
        Assert.That(inventory.Select(app => (app.AppId, app.Name)), Is.EqualTo(apps.Select(app => (app.AppId, app.Name))));

        var editable = await service.GetAppInfos(isSaveProperties: true);
        var hidden = editable.Single(app => app.AppId == 3002);
        var properties = hidden.ChangesData!.GetPropertyValue<SteamAppPropertyTable>("appinfo");
        Assert.That(properties.GetPropertyValue<SteamAppPropertyTable>("common").GetPropertyValue<string>("name"), Is.EqualTo("分片游戏 3002"));
    }

    [Test]
    public async Task SplitCacheDoesNotReadAnUnterminatedRecordIntoTheNextApp()
    {
        var path = WriteShard(first, 0, 3001, 2, metadataSize: 64);
        using (var file = File.Open(path, FileMode.Open, FileAccess.ReadWrite))
        using (var reader = new BinaryReader(file, Encoding.UTF8, leaveOpen: true))
        using (var writer = new BinaryWriter(file, Encoding.UTF8, leaveOpen: true))
        {
            const int firstRecordSizeOffset = 44 + 8;
            file.Position = firstRecordSizeOffset;
            var size = reader.ReadUInt32();
            file.Position = firstRecordSizeOffset;
            writer.Write(size - 1);
        }

        var service = new TestSteamService { ConfiguredPath = Path.Combine(first, "steam.exe") };
        await Assert.ThrowsAsync<InvalidDataException>(() => service.ReadAppInfosInBatchesAsync(_ => Assert.Fail("Invalid data must not be emitted.")));
        await Assert.ThrowsAsync<InvalidDataException>(() => SteamAppInventoryReader.ReadAsync(service, _ => Assert.Fail("Invalid data must not be emitted.")));
    }

    [Test]
    public async Task SkippedDepotFieldsCannotMaskLaterRulesOrConsumeTheNextRecord()
    {
        var path = WriteShard(first, 0, 1001, 4, 66, rich: true, variedDepot: true);
        var service = new TestSteamService { ConfiguredPath = Path.Combine(first, "steam.exe") };
        var expected = await service.GetAppInfos();
        var rows = new List<SteamApp>();
        await SteamAppInventoryReader.ReadAsync(service, rows.AddRange);
        Assert.That(rows.Select(Fields), Is.EqualTo(expected.Select(Fields)));
        Assert.That(rows.Count, Is.EqualTo(4));
        Assert.That(rows[0].CloudQuota, Is.EqualTo(10000));
        Assert.That(rows[0].Developer, Is.EqualTo("Studio"));

        // Cut the first row off in a nested string even though its terminator and
        // another valid game are still present later in the same file.
        var bytes = File.ReadAllBytes(path);
        var start = bytes.AsSpan().IndexOf("Ignored"u8);
        var length = bytes.AsSpan(44 + 8, sizeof(int));
        var dataSize = BitConverter.ToInt32(bytes, 32);
        Assert.That(start, Is.GreaterThan(bytes.Length - dataSize));
        BitConverter.TryWriteBytes(length, start - (bytes.Length - dataSize) + 2);
        File.WriteAllBytes(path, bytes);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            SteamAppInventoryReader.ReadAsync(service, _ => Assert.Fail("Truncated depot table was published.")));

        static object Fields(SteamApp x) => new { x.Name, x.Developer, x.Publisher, x.CloudQuota, x.CloudMaxnumFiles };
    }

    [Test]
    public async Task MixedTypeDuplicatesKeepTheFirstSteamPropertyAndTheLastTranslation()
    {
        WriteShard(first, 0, 1001, 3, 66, rich: true, mixedTypes: true);
        var service = new TestSteamService { ConfiguredPath = Path.Combine(first, "steam.exe") };
        var expected = await service.GetAppInfos();
        var rows = new List<SteamApp>();
        await SteamAppInventoryReader.ReadAsync(service, rows.AddRange);
        Assert.That(rows.Count, Is.EqualTo(3));
        Assert.That(rows.Select(Fields), Is.EqualTo(expected.Select(Fields)));
        static object Fields(SteamApp app) => new
        {
            app.Name,
            app.SortAs,
            app.CloudMaxnumFiles,
            Translation = app.LocalizedNames!["schinese"],
        };
    }

    [TestCase("string")]
    [TestCase("length")]
    [TestCase("marker")]
    public async Task IndexedInventoryRejectsTruncatedTablesAndInvalidRecordBounds(string corruption)
    {
        CreateSteam(first, "first-account", 1001, 1, version: 3);
        var file = Path.Combine(first, "appcache", "appinfo.vdf");
        var bytes = File.ReadAllBytes(file);
        if (corruption == "string")
            bytes[^1] = 1;
        else if (corruption == "length")
            BitConverter.TryWriteBytes(bytes.AsSpan(20), 0);
        else
            BitConverter.TryWriteBytes(bytes.AsSpan((int)BitConverter.ToInt64(bytes, 8) - 4), 2);
        File.WriteAllBytes(file, bytes);
        var service = new TestSteamService { ConfiguredPath = Path.Combine(first, "steam.exe") };
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            SteamAppInventoryReader.ReadAsync(service, _ => Assert.Fail("Invalid data must not be emitted.")));
    }

    [Test]
    public async Task IndexedInventoryDoesNotBorrowATerminatorFromTheNextGame()
    {
        // The next app ID starts with 08, which is also an end-of-table marker.
        // Remove the last marker inside the first record without damaging the index.
        CreateSteam(first, "first-account", 1031, 2, version: 3);
        var file = Path.Combine(first, "appcache", "appinfo.vdf");
        var bytes = File.ReadAllBytes(file);
        var end = 24 + BitConverter.ToInt32(bytes, 20);
        Assert.That(bytes[end], Is.EqualTo(8));
        BitConverter.TryWriteBytes(bytes.AsSpan(20), end - 25);
        BitConverter.TryWriteBytes(bytes.AsSpan(8), BitConverter.ToInt64(bytes, 8) - 1);
        File.WriteAllBytes(file, [.. bytes[..(end - 1)], .. bytes[end..]]);
        var service = new TestSteamService { ConfiguredPath = Path.Combine(first, "steam.exe") };
        var rows = new List<SteamApp>();
        await SteamAppInventoryReader.ReadAsync(service, rows.AddRange);
        Assert.That(rows.Select(app => app.AppId), Is.EqualTo(new[] { 1031u, 1032u }));
        Assert.That(rows[0].Name, Is.Null.Or.Empty);
        Assert.That(rows[1].Name, Is.EqualTo("Game 1"));
    }

    [TestCase(40)]
    [TestCase(5 * 1024 * 1024)]
    public async Task IndexedInventoryHonorsOpaqueSuffixesOfAnySize(int padding)
    {
        CreateSteam(first, "first-account", 2001, 2, version: 3);
        var file = Path.Combine(first, "appcache", "appinfo.vdf");
        var bytes = File.ReadAllBytes(file);
        var size = BitConverter.ToInt32(bytes, 20);
        var end = 24 + size;
        BitConverter.TryWriteBytes(bytes.AsSpan(20), size + padding);
        BitConverter.TryWriteBytes(bytes.AsSpan(8), BitConverter.ToInt64(bytes, 8) + padding);
        File.WriteAllBytes(file, [.. bytes[..end], .. new byte[padding], .. bytes[end..]]);
        var service = new TestSteamService { ConfiguredPath = Path.Combine(first, "steam.exe") };
        var rows = new List<SteamApp>();
        await SteamAppInventoryReader.ReadAsync(service, rows.AddRange);
        Assert.That(rows.Select(x => x.Name), Is.EqualTo(new[] { "Game 0", "Game 1" }));
    }

    [Test]
    [NonParallelizable]
    public async Task LargeShardsLimitReadAheadAndHonorOutOfOrderOffsetsAndOversizedRecords()
    {
        const int count = 768;
        const int entrySize = 16 + 66;
        var path = WriteShard(first, 0, 3001, count, 66, rich: true, padding: 16384);
        var data = File.ReadAllBytes(path);
        // The index may refer to records in any order. Swap the first and last
        // entries, leaving their payloads in place and updating both checksums.
        var last = 44 + (count - 1) * entrySize;
        var tmp = data.AsSpan(44, entrySize).ToArray();
        data.AsSpan(last, entrySize).CopyTo(data.AsSpan(44));
        tmp.CopyTo(data, last);
        var keyBytes = BitConverter.ToInt32(data, 28);
        BitConverter.TryWriteBytes(data.AsSpan(36), Crc32.HashToUInt32(data.AsSpan(44, count * entrySize + keyBytes)));
        BitConverter.TryWriteBytes(data.AsSpan(40), Crc32.HashToUInt32(data.AsSpan(0, 40)));
        File.WriteAllBytes(path, data);

        var service = new TestSteamService { ConfiguredPath = Path.Combine(first, "steam.exe") };
        var rows = new List<SteamApp>(count);
        var before = GC.GetTotalAllocatedBytes(precise: true);
        await SteamAppInventoryReader.ReadAsync(service, rows.AddRange);
        var allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
        Assert.That(allocated, Is.LessThan(6 * 1024 * 1024), "Do not rent a buffer for the entire shard.");
        Assert.That(rows.Count, Is.EqualTo(count));
        Assert.That(rows[0].AppId, Is.EqualTo(3000 + count));
        Assert.That(rows[^1].AppId, Is.EqualTo(3001));
        Assert.That(rows[1].IsEdited, Is.True);
        Assert.That(rows.Select(row => row.AppId), Is.Unique);
        Assert.That(rows.All(row => row.Name == $"分片游戏 {row.AppId}" &&
            row.LocalizedNames!["schinese"] == $"标题 {row.AppId}"), Is.True);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task PlainInventoryRecordsAvoidAllocatingTemporaryPropertyTrees(bool sharded)
    {
        if (sharded)
            WriteShard(first, 0, 1001, 512, metadataSize: 66);
        else
            CreateSteam(first, "first-account", 1001, 512, version: 3);
        var service = new TestSteamService { ConfiguredPath = Path.Combine(first, "steam.exe") };
        var expected = new List<SteamApp>();
        await service.ReadAppInfosInBatchesAsync(expected.AddRange);
        var actual = new List<SteamApp>(512);
        var allocations = new List<long>(4);
        await SteamAppInventoryReader.ReadAsync(service, batch =>
        {
            allocations.Add(GC.GetAllocatedBytesForCurrentThread());
            actual.AddRange(batch);
        });

        Assert.That(actual.Count, Is.EqualTo(512));
        Assert.That(actual.Select(Fields), Is.EqualTo(expected.Select(Fields)));
        Assert.That(allocations.Count, Is.EqualTo(4));
        Assert.That(allocations[^1] - allocations[0], Is.LessThan(384 * 1024));

        static object Fields(SteamApp app) => new
        {
            app.AppId, app.Name, app.BaseName, app.SortAs, app.ParentId, app.Type, app.State,
            app.Developer, app.Publisher, app.OSList, app.CloudQuota, app.CloudMaxnumFiles,
            app.IsEdited, app.SaveFiles, app.LaunchItems, app.LocalizedNames,
        };
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(4)]
    public async Task ApplyingAndResettingEditsPreservesLocalAppInfo(int version)
    {
        var split = version == 4;
        var appId = split ? 3001u : 1001u;
        var original = split ? "分片游戏 3001" : "Game 0";
        var unrelated = split ? WriteShard(first, 4, 4001, 1, metadataSize: 68) : Path.Combine(second, "appcache", "appinfo.vdf");
        var untouched = File.ReadAllBytes(unrelated);
        if (split)
            WriteShard(first, 0, appId, 2, metadataSize: 66);
        else if (version != 1)
            CreateSteam(first, "first-account", appId, 2, version);
        var service = new TestSteamService { ConfiguredPath = Path.Combine(first, "steam.exe") };
        var edits = new Dictionary<uint, SteamAppEdit>
        {
            [appId] = new()
            {
                Name = "编辑后的名字",
                SortAs = string.Empty,
                Developer = "A studio",
                LaunchItems = [new SteamLaunchEdit(string.Empty, "fixture", string.Empty, null, "osx")],
            },
        };

        Assert.That(TestSteamService.Rewrite(first, edits, () => false), Is.False);
        Assert.That((await service.GetAppInfos()).Single(x => x.AppId == appId).Name, Is.EqualTo(original));
        Assert.That(TestSteamService.Rewrite(first, edits, () => true), Is.True);
        var changed = (await service.GetAppInfos()).Single(x => x.AppId == appId);
        Assert.That(changed.Name, Is.EqualTo("编辑后的名字"));
        Assert.That(changed.Developer, Is.EqualTo("A studio"));
        Assert.That(changed.GetOriginalEditValues().Name, Is.EqualTo(original));

        Assert.That(TestSteamService.Rewrite(first, edits, () => true), Is.False, "A repeated apply does not replace the cache.");
        var persisted = await service.GetAppInfos(isSaveProperties: true);
        Assert.That(SteamServiceImpl2.AreAppEditsAlreadyApplied(edits, persisted), Is.True);
        var checkedRows = TestSteamService.ReadEdits(first, edits).ToArray();
        Assert.That(checkedRows.Select(app => app.AppId), Is.EqualTo(new[] { appId }));
        Assert.That(SteamServiceImpl2.AreAppEditsAlreadyApplied(edits, checkedRows), Is.True);
        Assert.That(SteamServiceImpl2.AreAppEditsAlreadyApplied(new Dictionary<uint, SteamAppEdit>
        {
            [appId] = new() { Name = "A different edit" },
        }, persisted), Is.False);
        Assert.That(SteamServiceImpl2.AreAppEditsAlreadyApplied(edits, persisted.Where(x => x.AppId != appId)), Is.False);

        edits[appId] = new();
        Assert.That(SteamServiceImpl2.AreAppEditsAlreadyApplied(edits, persisted), Is.False);
        Assert.That(TestSteamService.Rewrite(first, edits, () => true), Is.True);
        var restored = (await service.GetAppInfos()).Single(x => x.AppId == appId);
        Assert.That(restored.Name, Is.EqualTo(original));
        Assert.That(restored.Developer, Is.Empty);
        Assert.That(restored.IsEdited, Is.False);
        Assert.That(SteamServiceImpl2.AreAppEditsAlreadyApplied(edits, await service.GetAppInfos(isSaveProperties: true)), Is.True);
        Assert.That(SteamServiceImpl2.AreAppEditsAlreadyApplied(edits, TestSteamService.ReadEdits(first, edits)), Is.True);
        Assert.That(File.ReadAllBytes(unrelated), Is.EqualTo(untouched));
    }

    [Test]
    public void VerificationReadsOnlyRequestedGamesIncludingHiddenRowsAndRequiresEveryId()
    {
        CreateSteam(first, "first-account", 1001, 257, 3, detailed: true);
        var edits = new Dictionary<uint, SteamAppEdit> { [1100] = new(), [1257] = new() };
        var before = GC.GetTotalAllocatedBytes(precise: true);
        var rows = TestSteamService.ReadEdits(first, edits).ToArray();
        var allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
        Assert.That(allocated, Is.LessThan(4 * 1024 * 1024), "Verification must skip unrelated 16 KiB depot properties.");
        Assert.That(rows.Select(row => row.AppId), Is.EquivalentTo(edits.Keys));
        Assert.That(rows.All(app => app.ChangesData != null), Is.True);
        Assert.That(SteamServiceImpl2.AreAppEditsAlreadyApplied(edits, rows), Is.True);

        // Shards replace the legacy file. Use different string tables and deliberately
        // include an ID present only in the stale legacy cache.
        var firstShard = WriteShard(first, 0, 3000, 145, 66);
        WriteShard(first, 1, 4000, 158, 68);
        edits = new() { [3100] = new(), [4005] = new(), [1100] = new() };
        rows = TestSteamService.ReadEdits(first, edits).ToArray();
        Assert.That(rows.Select(row => row.AppId), Is.EquivalentTo(new uint[] { 3100, 4005 }));
        Assert.That(SteamServiceImpl2.AreAppEditsAlreadyApplied(edits, rows), Is.False);
        edits.Remove(1100);
        Assert.That(SteamServiceImpl2.AreAppEditsAlreadyApplied(edits, rows), Is.True);
        var data = File.ReadAllBytes(firstShard);
        data[40] ^= 1;
        File.WriteAllBytes(firstShard, data);
        Assert.Throws<InvalidDataException>(() => TestSteamService.ReadEdits(first, edits).ToArray());
    }

    [Test]
    public void BackupRoundTripKeepsExplicitEmptyValuesAndReportsNoUnchangedFields()
    {
        var original = new SteamApp(10) { Name = "Fixture", Developer = "Studio", LaunchItems = new() { new() { Executable = "fixture" } } };
        var current = SteamAppEdit.Capture(original) with { Developer = string.Empty, LaunchItems = [] };
        var baseline = SteamAppEdit.Capture(original);
        var edits = new Dictionary<uint, SteamAppEdit> { [10] = current.Diff(baseline) };
        using var backup = new MemoryStream();
        SteamAppEditBackup.Write(backup, edits);
        backup.Position = 0;
        var restored = SteamAppEditBackup.Read(backup)[10];
        Assert.That(restored.Name, Is.Null);
        Assert.That(restored.Developer, Is.Empty);
        Assert.That(restored.LaunchItems, Is.Empty);
        original.ApplyAppInfoEdit(restored);
        Assert.That(original.Developer, Is.Empty);
        Assert.That(original.LaunchItems, Is.Null);
        original.ApplyAppInfoEdit(new());
        Assert.That(original.Developer, Is.EqualTo("Studio"));
        Assert.That(original.LaunchItems!.Single().Executable, Is.EqualTo("fixture"));
    }

    [Test]
    public async Task LegacyBackupRestoresOnlySupportedCustomizations()
    {
        var service = new TestSteamService { ConfiguredPath = Path.Combine(second, "steam.exe") };
        var source = (await service.GetAppInfos(isSaveProperties: true)).Single();
        source.ChangesData!.SetPropertyValue(BD.SteamClient.Enums.SteamAppPropertyType.String, "Legacy rename", "appinfo", "common", "name");
        source.ChangesData.SetPropertyValue(BD.SteamClient.Enums.SteamAppPropertyType.String, "Game 0", "appinfo", "steam_edit", "base_name");
        using var backup = new MemoryStream(Serializable.SMP(new List<ModifiedApp> { new(source) }));

        var target = new SteamApp(source.AppId) { Name = "Updated fixture", State = 4, CloudQuota = 100_000 };
        target.ApplyAppInfoEdit(SteamAppEditBackup.Read(backup)[source.AppId]);
        Assert.That(target.Name, Is.EqualTo("Legacy rename"));
        Assert.That(target.IsInstalled, Is.True);
        Assert.That(target.CloudQuota, Is.EqualTo(100_000));
        target.ApplyAppInfoEdit(new());
        Assert.That(target.Name, Is.EqualTo("Updated fixture"));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task RefreshSharesOnlyUnchangedTitlesAndNeverReusesLiveRows(bool owned)
    {
        WriteShard(first, 0, 1001, 128, 66, rich: true);
        WriteShard(first, 1, 2001, 128, 66, rich: true);
        var service = new TestSteamService { ConfiguredPath = Path.Combine(first, "steam.exe") };
        var previous = new List<SteamApp>();
        await SteamAppInventoryReader.ReadAsync(service, previous.AddRange);
        previous.Reverse();
        var old = previous.Single(x => x.AppId == 1001);
        var edited = previous.Single(x => x.AppId == 2001);
        old.Name = "An override";
        old.State = 4;
        edited.InstalledDir = "Stale";
        WriteShard(first, 1, 2001, 128, 66, rich: true, developer: "New studio", translationSuffix: " +");
        var next = new List<SteamApp>();
        if (owned)
            await SteamAppInventoryReader.ReadOwnedAsync(service, new CompleteLibraryAccount(), static () => { },
                next.AddRange, default, previousGames: () => previous);
        else
            await SteamAppInventoryReader.ReadAsync(service, next.AddRange, previousGames: () => previous);

        Assert.That(next.Count, Is.EqualTo(256));
        var same = next.Single(x => x.AppId == old.AppId);
        Assert.That(same, Is.Not.SameAs(old));
        Assert.That(same.Name, Is.SameAs(old.BaseName));
        Assert.That(same.LocalizedNames, Is.SameAs(old.LocalizedNames));
        Assert.That(old.Name, Is.EqualTo("An override"));
        Assert.That(same.Name, Is.EqualTo("分片游戏 1001"));
        if (!owned) Assert.That(same.State, Is.Zero);
        var changed = next.Single(x => x.AppId == edited.AppId);
        Assert.That(changed, Is.Not.SameAs(edited));
        Assert.That(changed.Developer, Is.EqualTo("New studio"));
        Assert.That(changed.InstalledDir, Is.Not.EqualTo(edited.InstalledDir));
        Assert.That(changed.LocalizedNames, Is.Not.SameAs(edited.LocalizedNames));
        Assert.That(changed.LocalizedNames!["schinese"], Is.SameAs(edited.LocalizedNames!["schinese"]));
        Assert.That(changed.LocalizedNames["english"], Is.EqualTo("Title 2001 +"));
        Assert.That(edited.LocalizedNames["english"], Is.EqualTo("Title 2001"));
        AssertLive(changed);
    }

    [Test]
    public async Task TitleReuseChecksLanguageOrderCaseAndUnmatchedSuffixes()
    {
        WriteShard(first, 0, 3001, 6, 66, rich: true, regularTranslations: true);
        var service = new TestSteamService { ConfiguredPath = Path.Combine(first, "steam.exe") };
        var previous = new List<SteamApp>();
        await SteamAppInventoryReader.ReadAsync(service, previous.AddRange);
        var original = previous.ToDictionary(x => x.AppId, x => x.LocalizedNames!.ToArray());

        var builder = new SteamAppLocalizedNames.Builder();
        void Alter(int index, Func<KeyValuePair<string, string>[], IEnumerable<KeyValuePair<string, string>>> transform)
        {
            var app = previous[index];
            app.LocalizedNames = new Dictionary<string, string>(transform(original[app.AppId]), StringComparer.OrdinalIgnoreCase);
            builder.Compact(app);
        }
        Alter(0, names => names.Append(new("extra", "removed")));
        Alter(1, names => names.Take(3));
        Alter(2, names => names.Take(4).Concat(names.Skip(4).Reverse()));
        Alter(3, names => names.Select(x => x.Key == "german" ? new("GERMAN", x.Value) : x));
        Alter(4, names => names.Select(x => x.Key == "russian" ? new(x.Key, "different") : x));

        var result = new List<SteamApp>();
        await SteamAppInventoryReader.ReadAsync(service, result.AddRange, previousGames: () => previous);
        Assert.That(result.Count, Is.EqualTo(previous.Count));
        foreach (var app in result)
        {
            var old = previous.Single(x => x.AppId == app.AppId);
            Assert.That(app.LocalizedNames!.ToArray(), Is.EqualTo(original[app.AppId]));
            Assert.That(ReferenceEquals(app.LocalizedNames, old.LocalizedNames), Is.EqualTo(app.AppId == 3006));
        }
    }

    [Test]
    public async Task RefreshCannotReuseStaleTitlesAfterMoveOrCorruption()
    {
        var file = WriteShard(first, 0, 1001, 3, 66, rich: true);
        var service = new TestSteamService { ConfiguredPath = Path.Combine(first, "steam.exe") };
        var rows = new List<SteamApp>();
        await SteamAppInventoryReader.ReadAsync(service, rows.AddRange);
        WriteShard(first, 0, 1002, 3, 66, rich: true, duplicateNames: true);
        var refreshed = new List<SteamApp>();
        await SteamAppInventoryReader.ReadAsync(service, refreshed.AddRange, previousGames: () => rows);
        Assert.That(refreshed.Select(x => x.AppId), Is.EqualTo(new uint[] { 1002, 1003, 1004 }));
        Assert.That(refreshed.Select(x => x.Name), Is.EqualTo(refreshed.Select(x => $"Series {x.AppId % 7}")));
        Assert.That(refreshed[0].LocalizedNames!["french"], Is.EqualTo("分片游戏 1002"));
        using (var stream = File.OpenWrite(file))
            stream.SetLength(stream.Length - 1);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            SteamAppInventoryReader.ReadAsync(service, _ => { }, previousGames: () => refreshed));
    }

    [TestCase(50_000)]
    [TestCase(100_000)]
    [NUnit.Framework.Category("LargeInventory")]
    public async Task LargeShardedInventoryKeepsEveryIdAndTranslationWithBoundedAllocations(int count)
    {
        const uint firstId = 1_000_000;
        WriteRichShards(firstId, count);

        var service = new TestSteamService { ConfiguredPath = Path.Combine(first, "steam.exe") };
        var games = new SteamApp?[count];
        long start = 0, allocated = 0;
        int published = 0, worker = 0;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await SteamAppInventoryReader.ReadAsync(service, batch =>
        {
            if (published == 0)
            {
                start = GC.GetAllocatedBytesForCurrentThread();
                worker = Environment.CurrentManagedThreadId;
            }

            if (Environment.CurrentManagedThreadId != worker || batch.Count is 0 or > 128)
                Assert.Fail("Unexpected inventory worker or batch size.");
            foreach (var app in batch)
            {
                var index = app.AppId - firstId;
                if (index >= games.Length || games[index] != null)
                    Assert.Fail($"Unexpected or duplicate game {app.AppId}.");
                games[index] = app;
            }

            published += batch.Count;
            allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        });
        watch.Stop();

        TestContext.Progress.WriteLine($"{published:N0} games in {watch.ElapsedMilliseconds} ms, " +
            $"{allocated / 1048576d:F2} MiB allocated from first to last batch on the reader thread.");
        Assert.That(published, Is.EqualTo(count));
        Assert.That(allocated, Is.LessThan(count * 1280L));
        for (var i = 0; i < games.Length; i++)
        {
            var app = games[i]!;
            if (app.LocalizedNames is not { Count: 7 } names || names["schinese"] != $"标题 {app.AppId}" ||
                names["japanese"] != $"ゲーム {app.AppId}" || names["german"] != names["english"])
                Assert.Fail($"Incorrect translations for game {app.AppId}.");
        }
    }

    [TestCase(0, 0)]
    [TestCase(224, 0)]
    [TestCase(0, 256)]
    public async Task TranslatedRowsRetainIndependentNamesWithoutTemporaryPerGameDictionaries(int developerLength, int translationLength)
    {
        var studio = developerLength == 0 ? "Studio" : new string('x', developerLength);
        var suffix = new string('y', translationLength);
        WriteShard(first, 0, 5000, 512, metadataSize: 16, rich: true, developer: studio, translationSuffix: suffix);
        var service = new TestSteamService { ConfiguredPath = Path.Combine(first, "steam.exe") };
        var actual = new List<SteamApp>(512);
        var allocations = new List<long>(4);
        await SteamAppInventoryReader.ReadAsync(service, batch =>
        {
            allocations.Add(GC.GetAllocatedBytesForCurrentThread());
            actual.AddRange(batch);
        });
        Assert.That(allocations.Count, Is.EqualTo(4));
        // Both languages use the same translated title. Budget for one copy of the extra text.
        Assert.That(allocations[^1] - allocations[0], Is.LessThan(384 * (1024 + translationLength * sizeof(char))));
        foreach (var app in actual.Where(x => !x.IsEdited))
        {
            Assert.That(app.Developer, Is.EqualTo(studio));
            Assert.That(app.Developer, Is.SameAs(actual[0].Developer));
            Assert.That(app.LocalizedNames!.Count, Is.EqualTo(7));
            Assert.That(app.LocalizedNames["schinese"], Is.EqualTo($"标题 {app.AppId}"));
            Assert.That(app.LocalizedNames["french"], Is.SameAs(app.Name));
            Assert.That(app.LocalizedNames["english"], Is.EqualTo($"Title {app.AppId}{suffix}"));
            Assert.That(app.LocalizedNames["german"], Is.SameAs(app.LocalizedNames["english"]));
        }
    }

    [Test]
    public async Task RichShardInventoryMatchesTheFullReaderIncludingTranslationsAndOverrides()
    {
        WriteShard(first, 1, 5000, 8, metadataSize: 72, rich: true);
        var service = new TestSteamService { ConfiguredPath = Path.Combine(first, "steam.exe") };
        var expected = await service.GetAppInfos();
        var actual = new List<SteamApp>();
        await SteamAppInventoryReader.ReadAsync(service, actual.AddRange);
        Assert.That(actual.Count, Is.EqualTo(8));
        foreach (var (left, right) in expected.OrderBy(a => a.AppId).Zip(actual))
        {
            Assert.That((right.AppId, right.Type, right.Name, right.SortAs, right.BaseName, right.ParentId, right.State),
                Is.EqualTo((left.AppId, left.Type, left.Name, left.SortAs, left.BaseName, left.ParentId, left.State)));
            Assert.That((right.OSList, right.Developer, right.Publisher, right.CloudQuota, right.CloudMaxnumFiles, right.IsEdited),
                Is.EqualTo((left.OSList, left.Developer, left.Publisher, left.CloudQuota, left.CloudMaxnumFiles, left.IsEdited)));
            Assert.That(right.LocalizedNames!.ToArray(), Is.EqualTo(left.LocalizedNames!.ToArray()));
            Assert.That(right.GetLocalizedDisplayName("schinese"), Is.EqualTo(left.GetLocalizedDisplayName("schinese")));
        }
        Assert.That(actual[0].LocalizedNames!["SCHINESE"], Is.EqualTo("标题 5000"));
        Assert.That(actual[1].IsEdited, Is.True);
        Assert.That(actual[1].BaseName, Is.EqualTo("Original title"));
        Assert.That(actual[2].SortAs, Is.EqualTo("Priority"));
        Assert.That(actual[3].Developer, Is.SameAs(actual[0].Developer));
        Assert.That(actual[4].IsCloudArchive, Is.True);
    }

    void WriteRichShards(uint firstId, int count)
    {
        const int shards = 256;
        for (int i = 0; i < shards; i++)
        {
            int offset = i * count / shards;
            WriteShard(first, (uint)i, firstId + (uint)offset, (i + 1) * count / shards - offset,
                metadataSize: 66, rich: true);
        }
    }

    static string WriteShard(string root, uint shard, uint firstId, int count, int metadataSize, bool rich = false,
        int padding = 0, bool mixedTypes = false, string developer = "Studio", bool duplicateNames = false,
        string translationSuffix = "", bool regularTranslations = false, bool variedDepot = false)
    {
        string[] keys = ["appinfo", "common", "name", "type", "sortas", "oslist", "name_localized",
            "schinese", "SCHINESE", "english", "extended", "developer", "publisher", "ufs", "quota",
            "maxnumfiles", "depots", "config", "steam_edit", "base_name", "french", "german", "russian", "japanese", "spanish"];
        if (shard != 0)
            Array.Reverse(keys);
        using var index = new MemoryStream();
        using var data = new MemoryStream();
        using var indexWriter = new BinaryWriter(index);
        using var dataWriter = new BinaryWriter(data);
        var metadata = new byte[metadataSize];
        var sha1 = new byte[20];
        for (var id = firstId; id < firstId + count; id++)
        {
            var offset = (uint)data.Position;
            dataWriter.Write(sha1);
            Key(0, "appinfo");
            Key(0, "common");
            if (mixedTypes && id == firstId)
            {
                Key(2, "name"); dataWriter.Write(5);
            }
            Key(1, "name");
            dataWriter.WriteAppInfoString(duplicateNames ? $"Series {id % 7}" : $"分片游戏 {id}");
            Key(1, "type");
            dataWriter.WriteAppInfoString("game");
            if (rich)
            {
                Key(1, "sortas"); dataWriter.WriteAppInfoString(id % 2 == 0 ? "Priority" : "");
                Key(1, "oslist"); dataWriter.WriteAppInfoString("windows,linux");
                Key(0, "name_localized");
                if (!regularTranslations)
                {
                    Key(1, "schinese"); dataWriter.WriteAppInfoString("Initial");
                }
                Key(1, regularTranslations ? "schinese" : "SCHINESE"); dataWriter.WriteAppInfoString($"标题 {id}");
                Key(1, "english"); dataWriter.WriteAppInfoString($"Title {id}{translationSuffix}");
                Key(1, "french"); dataWriter.WriteAppInfoString($"分片游戏 {id}");
                Key(1, "german"); dataWriter.WriteAppInfoString($"Title {id}{translationSuffix}");
                Key(1, "russian"); dataWriter.WriteAppInfoString($"Игра {id}");
                Key(1, "japanese"); dataWriter.WriteAppInfoString($"ゲーム {id}");
                Key(1, "spanish"); dataWriter.WriteAppInfoString($"分片游戏 {id}");
                dataWriter.Write((byte)8);
            }
            dataWriter.Write((byte)8);
            if (rich)
            {
                Key(0, "depots");
                Key(0, "config");
                if (variedDepot)
                {
                    Key(0, "ufs");
                    Key(2, "quota"); dataWriter.Write(8);
                    Key(7, "maxnumfiles"); dataWriter.Write(0x0808080808080808UL);
                    Key(3, "name"); dataWriter.Write(0.5f);
                    Key(6, "common"); dataWriter.Write(new byte[] { 8, 0, 8 });
                    dataWriter.Write((byte)8);
                }
                Key(1, "name"); dataWriter.WriteAppInfoString(padding == 0 ? "Ignored" :
                    new string('x', id == firstId + 1 ? 1250000 : padding));
                dataWriter.Write(new byte[] { 8, 8 });
                Key(0, "extended");
                Key(1, "developer"); dataWriter.WriteAppInfoString(developer);
                Key(1, "publisher"); dataWriter.WriteAppInfoString("Company");
                dataWriter.Write((byte)8);
                Key(0, "ufs");
                Key(2, "quota"); dataWriter.Write(10000);
                if (mixedTypes && id == firstId + 2)
                {
                    Key(1, "maxnumfiles"); dataWriter.WriteAppInfoString("7");
                }
                Key(2, "maxnumfiles"); dataWriter.Write(20);
                dataWriter.Write((byte)8);
                if (id == firstId + 1)
                {
                    Key(0, "steam_edit");
                    Key(1, "base_name"); dataWriter.WriteAppInfoString("Original title");
                    dataWriter.Write((byte)8);
                }
            }
            dataWriter.Write(new byte[] { 8, 8 });
            indexWriter.Write(id);
            indexWriter.Write(offset);
            indexWriter.Write((uint)data.Position - offset);
            indexWriter.Write(metadataSize);
            indexWriter.Write(metadata);
        }

        var folder = Directory.CreateDirectory(Path.Combine(root, "appcache", "appinfo"));
        var path = Path.Combine(folder.FullName, $"appinfo_{shard:x2}.vdf");
        using var body = new MemoryStream();
        index.WriteTo(body);
        using (var keysWriter = new BinaryWriter(body, Encoding.UTF8, leaveOpen: true))
            foreach (var key in keys) keysWriter.WriteAppInfoString(key);
        using var header = new MemoryStream(44);
        using var writer = new BinaryWriter(header);
        writer.Write(0x0756442Au);
        writer.Write(1u); // Universe
        writer.Write(shard);
        writer.Write(256u);
        writer.Write(count);
        writer.Write((int)index.Length);
        writer.Write(keys.Length);
        writer.Write(keys.Sum(key => Encoding.UTF8.GetByteCount(key) + 1));
        writer.Write((int)data.Length);
        writer.Write(Crc32.HashToUInt32(body.GetBuffer().AsSpan(0, (int)body.Length)));
        writer.Write(Crc32.HashToUInt32(header.GetBuffer().AsSpan(0, (int)header.Length)));
        using var file = File.Create(path);
        header.WriteTo(file);
        body.WriteTo(file);
        data.WriteTo(file);
        return path;

        void Key(byte kind, string key)
        {
            dataWriter.Write(kind);
            dataWriter.Write(Array.IndexOf(keys, key));
        }
    }

    [Test]
    public async Task IndexedInventorySkipsDepotPayloadsButKeepsTranslationsSavesAndEdits()
    {
        CreateSteam(first, "account", 1001, 257, version: 3, detailed: true);
        var service = new TestSteamService
        {
            ConfiguredPath = Path.Combine(first, "steam.exe"),
            HiddenApps = new() { [1100] = "hidden" },
        };
        var apps = new List<SteamApp>(256);
        var allocations = new List<long>(2);
        await SteamAppInventoryReader.ReadAsync(service, batch =>
        {
            allocations.Add(GC.GetAllocatedBytesForCurrentThread());
            apps.AddRange(batch);
        });

        Assert.That(apps.Count, Is.EqualTo(256));
        Assert.That(apps.Any(app => app.AppId == 1100), Is.False);
        var firstApp = apps[0];
        Assert.That(firstApp.Name, Is.EqualTo("Game 0"));
        Assert.That(firstApp.BaseName, Is.EqualTo("Before editing"));
        Assert.That(firstApp.IsEdited, Is.True);
        Assert.That(firstApp.LocalizedNames!["schinese"], Is.EqualTo("本地游戏 0"));
        Assert.That(firstApp.OSList, Is.EqualTo("windows,linux"));
        Assert.That(firstApp.Developer, Is.EqualTo("Studio"));
        Assert.That(firstApp.CloudQuota, Is.EqualTo(20000));
        Assert.That(firstApp.CloudMaxnumFiles, Is.EqualTo(10));
        Assert.That(firstApp.SaveFiles!.Single().Path, Is.EqualTo("Game0/Saves"));
        Assert.That(apps[^1].SaveFiles!.Single().Path, Is.EqualTo("Game256/Saves"));
        Assert.That(apps.All(app => app.ChangesData == null && app.OriginalData == null), Is.True);
        Assert.That(allocations.Count, Is.EqualTo(2));
        Assert.That(allocations[1] - allocations[0], Is.LessThan(2 * 1024 * 1024),
            "The 16 KiB per-game depot value must not be decoded into a UTF-16 string.");
        Assert.That(allocations[1] - allocations[0], Is.LessThan(192 * 1024),
            "Common uninstalled cloud saves do not need a temporary property tree per title.");
        var editable = await service.GetAppInfos(isSaveProperties: true);
        Assert.That(editable.Count, Is.EqualTo(257));
        var properties = editable.First().ChangesData!.GetPropertyValue<SteamAppPropertyTable>("appinfo");
        Assert.That(properties.GetPropertyValue<SteamAppPropertyTable>("depots")
            .GetPropertyValue<string>("manifest").Length, Is.EqualTo(16384));
    }

    [Test]
    public async Task InventoryCloudRulesAndParentsMatchEditableRecords()
    {
        CreateSteam(first, "account", 3001, 8, version: 3, detailed: true, ruleVariants: true);
        var service = new TestSteamService { ConfiguredPath = Path.Combine(first, "steam.exe") };
        var expected = (await service.GetAppInfos(isSaveProperties: true)).OrderBy(x => x.AppId).ToArray();
        var actual = new List<SteamApp>();
        await SteamAppInventoryReader.ReadAsync(service, actual.AddRange);
        Assert.That(actual, Has.Count.EqualTo(8));
        Assert.That(actual.Select(Summary), Is.EqualTo(expected.Select(Summary)));
        Assert.That(actual[6].SaveFiles!.Select(rule => rule.Path), Is.EqualTo(new[] { "Game6/Saves", "Second" }));
        Assert.That(actual[7].SaveFiles, Is.Empty);

        static object Summary(SteamApp app) => new
        {
            app.AppId, app.Name, app.BaseName, app.ParentId, app.CloudQuota, app.CloudMaxnumFiles,
            Rules = string.Join("|", app.SaveFiles!.Select(file =>
                (file.ParentAppId, file.Root, file.Path, file.Pattern, file.Recursive))),
        };
    }

    [Test]
    public async Task MultipleCloudRulesUseStableKeyOrderWithoutBuildingTemporaryPropertyTrees()
    {
        CreateSteam(first, "account", 5001, 257, version: 3, detailed: true, manyRules: true);
        var service = new TestSteamService { ConfiguredPath = Path.Combine(first, "steam.exe") };
        var actual = new List<SteamApp>(257);
        var allocations = new List<long>();
        await SteamAppInventoryReader.ReadAsync(service, batch =>
        {
            allocations.Add(GC.GetAllocatedBytesForCurrentThread());
            actual.AddRange(batch);
        });
        Assert.That(actual, Has.Count.EqualTo(257));
        var expected = (await service.GetAppInfos(isSaveProperties: true)).OrderBy(app => app.AppId).ToArray();
        Assert.That(actual.Select(Paths), Is.EqualTo(expected.Select(Paths)));
        Assert.That(Paths(actual[256]), Is.EqualTo("Game256/Saves|First|Tenth|Upper|Lower"));
        Assert.That(allocations[1] - allocations[0], Is.LessThan(304 * 1024),
            "Reading 128 games with five cloud rules each should allocate only the published records and small buffers.");

        static string Paths(SteamApp app) => string.Join('|', app.SaveFiles!.Select(file => file.Path));
    }

    static string BuildManifest(uint id, string title, string idKey = "appid", int flags = 4) => $$"""
        "AppState"
        {
            "{{idKey}}" "{{id}}"
            "LauncherPath" "C:\\Program Files (x86)\\Steam\\steam.exe"
            "name" "{{title}}"
            "installdir" "Game {{id}} 测试"
            "StateFlags" "{{flags}}"
            "LastUpdated" "1764550010"
            "SizeOnDisk" "8345678900"
            "LastOwner" "76561198000000001"
            "BytesToDownload" "7345678900"
            "BytesDownloaded" "3000000000"
            "BytesToStage" "2000000000"
            "BytesStaged" "1000000000"
            "InstalledDepots"
            {
                "11" { "size" "345" "manifest" "387950001" }
                "12" { "size" "100" "manifest" "387950002" }
            }
            "UserConfig" { "name" "do not use" "StateFlags" "0" }
        }
        """;

    [Test]
    public void ReadingDownloadManifestsPreservesSteamFieldsWithoutBuildingGeneralPropertyTrees()
    {
        var reader = new TestSteamService { ConfiguredPath = Path.Combine(first, "steam.exe") };
        var path = Path.Combine(first, "steamapps");
        for (var id = 1001u; id <= 1128u; id++)
            File.WriteAllText(Path.Combine(path, $"appmanifest_{id}.acf"), BuildManifest(id, $"标题 {id} 🎮"), Encoding.UTF8);
        var expected = reader.GetDownloadingAppList().OrderBy(app => app.AppId).ToArray();
        Assert.That(expected, Has.Length.EqualTo(128));

        using var service = new SteamConnectService(reader, Mock.Of<ISteamworksLocalApiService>(), Mock.Of<ISteamworksWebApiService>());
        service.InitializeDownloadGameList();
        var before = GC.GetAllocatedBytesForCurrentThread();
        service.InitializeDownloadGameList();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        var actual = service.DownloadApps.Items.OrderBy(app => app.AppId).ToArray();
        Assert.That(actual.Select(ManifestValues), Is.EqualTo(expected.Select(ManifestValues)));
        Assert.That(allocated, Is.LessThan(1024 * 1024), "Avoid ReadAllLines and a full VDF tree per manifest.");

        var changes = 0;
        actual[0].PropertyChanged += (_, e) => { if (e.PropertyName == nameof(SteamApp.SizeOnDisk)) changes++; };
        actual[0].SizeOnDisk++;
        Assert.That(changes, Is.EqualTo(1));
    }

    [Test]
    public async Task InstalledRowsHaveSizesWhenPublishedAndTrackChangesDuringTheRead()
    {
        RxAppBuilder.CreateReactiveUIBuilder().WithMainThreadScheduler(ImmediateScheduler.Instance).BuildApp();
        CreateSteam(first, "account", 1001, 150, version: 3);
        var reader = new TestSteamService { ConfiguredPath = Path.Combine(first, "steam.exe") };
        using var connection = new SteamConnectService(reader, Mock.Of<ISteamworksLocalApiService>(), Mock.Of<ISteamworksWebApiService>());
        string PathFor(uint id) => Path.Combine(first, "steamapps", $"appmanifest_{id}.acf");
        for (var id = 1001u; id <= 1003u; id++)
            File.WriteAllText(PathFor(id), BuildManifest(id, "Game"));

        var sizes = new List<long>();
        var observed = new List<string?>();
        string? initialPath = null;
        var unchanged = 0;
        using var registration = connection.SteamApps.Connect().Subscribe(changes =>
        {
            foreach (var change in changes)
            {
                var app = change.Current;
                if (app.AppId == 1001) unchanged++;
                if (app.AppId > 1003 || change.Reason != DynamicData.ChangeReason.Add) continue;
                sizes.Add(app.SizeOnDisk);
                if (app.AppId == 1002)
                    app.PropertyChanged += (_, args) => observed.Add(args.PropertyName);
                if (app.AppId != 1003) continue;
                initialPath = app.InstalledDir;
                File.WriteAllText(PathFor(1002), BuildManifest(1002, "Changed").Replace("8345678900", "12345"));
                File.Delete(PathFor(1003));
                File.WriteAllText(PathFor(1004), BuildManifest(1004, "Added"));
            }
        });

        await connection.RefreshGamesListAsync(showToast: false);
        Assert.That(sizes, Is.EqualTo(new[] { 8345678900L, 8345678900L, 8345678900L }));
        Assert.That(initialPath, Does.EndWith("Game 1003 测试"));
        Assert.That(unchanged, Is.EqualTo(1), "An unchanged installation needs only the original Add.");
        Assert.That(connection.SteamApps.Lookup(1002).Value.SizeOnDisk, Is.EqualTo(12345));
        Assert.That(observed, Does.Contain(nameof(SteamApp.SizeOnDisk)));
        var removed = connection.SteamApps.Lookup(1003).Value;
        Assert.That(removed.IsInstalled, Is.False);
        Assert.That(removed.SizeOnDisk, Is.Zero);
        Assert.That(removed.InstalledDir, Is.Null);
        Assert.That(removed.LastOwner, Is.Zero);
        Assert.That(connection.DownloadApps.Lookup(1003).HasValue, Is.False);
        Assert.That(connection.SteamApps.Lookup(1004).Value.SizeOnDisk, Is.EqualTo(8345678900L));
    }

    [Test]
    public async Task LiveInventoryKeepsTheSteamInstallPathAndReportsOnlyRemovedOwnedRows()
    {
        CreateSteam(first, "account", 1001, 150, version: 3);
        var reader = new TestSteamService { ConfiguredPath = Path.Combine(first, "steam.exe") };
        string PathFor(uint id) => Path.Combine(first, "steamapps", $"appmanifest_{id}.acf");
        File.WriteAllText(PathFor(1001), BuildManifest(1001, "Owned"));
        File.WriteAllText(PathFor(1002), BuildManifest(1002, "Unowned"));
        var local = new Mock<ISteamworksLocalApiService>(MockBehavior.Strict);
        local.Setup(x => x.OwnsApps(It.IsAny<uint>())).Returns<uint>(id => id == 1001);
        local.Setup(x => x.IsAppInstalled(1001)).Returns(true);
        local.Setup(x => x.GetAppInstallDir(1001)).Returns("Steam path");
        local.Setup(x => x.GetAppData(1001, "type")).Returns("game");
        SteamApp? game = null;
        IReadOnlyList<SteamApp>? missing = null;
        await SteamAppInventoryReader.ReadOwnedAsync(reader, local.Object, () => { }, batch =>
        {
            game = batch.Single();
            Assert.That(game.InstalledDir, Is.EqualTo("Steam path"));
            Assert.That(game.SizeOnDisk, Is.EqualTo(8345678900L));
            AssertLive(game);
            File.Delete(PathFor(1001));
            File.Delete(PathFor(1002));
        }, default, (apps, removed) =>
        {
            Assert.That(apps, Is.Empty);
            missing = removed;
        });
        local.Verify(x => x.GetAppInstallDir(1001), Times.Once);
        Assert.That(missing!.Single(), Is.SameAs(game));
    }

    [Test]
    public async Task RefreshReusesUnchangedManifestsOnlyWithinTheCurrentRead()
    {
        CreateSteam(first, "account", 1001, 150, version: 3);
        var reader = new TestSteamService { ConfiguredPath = Path.Combine(first, "steam.exe") };
        string PathFor(int id) => Path.Combine(first, "steamapps", $"appmanifest_{id}.acf");
        File.WriteAllText(PathFor(1001), BuildManifest(1001, "Same"));
        File.WriteAllText(PathFor(1002), BuildManifest(1002, "Changed"));
        File.WriteAllText(PathFor(1003), BuildManifest(1003, "Removed"));
        var modified = File.GetLastWriteTimeUtc(PathFor(1002));
        FileStream? held = null;
        List<SteamApp>? current = null;
        try
        {
            await SteamAppInventoryReader.ReadAsync(reader, batch =>
            {
                if (held != null) return;
                Assert.That(batch.Single(app => app.AppId == 1001).IsInstalled, Is.True);
                // Require a second directory enumeration, but no second read of the unchanged file.
                held = new FileStream(PathFor(1001), FileMode.Open, FileAccess.Read, FileShare.None);
                File.WriteAllText(PathFor(1002), BuildManifest(1002, "Updated"));
                File.SetLastWriteTimeUtc(PathFor(1002), modified.AddSeconds(5));
                File.Delete(PathFor(1003));
                File.WriteAllText(PathFor(1004), BuildManifest(1004, "New"));
            }, onDownloads: (apps, _) => current = apps);
        }
        finally
        {
            held?.Dispose();
        }

        Assert.That(current!.OrderBy(x => x.AppId).Select(x => x.Name), Is.EqualTo(new[] { "Same", "Updated", "New" }));
        File.WriteAllText(PathFor(1001), BuildManifest(1001, "Fresh"));
        Assert.That(SteamAppInventoryReader.ReadDownloads(reader).Single(app => app.AppId == 1001).Name, Is.EqualTo("Fresh"));
    }

    [Test]
    public void DownloadManifestsKeepFallbacksAndDetectAddedChangedAndRemovedFiles()
    {
        var reader = new TestSteamService { ConfiguredPath = Path.Combine(first, "steam.exe") };
        using var service = new SteamConnectService(reader, Mock.Of<ISteamworksLocalApiService>(), Mock.Of<ISteamworksWebApiService>());
        var path = Path.Combine(first, "steamapps");
        var extra = Path.Combine(directory, "extra");
        var external = Directory.CreateDirectory(Path.Combine(extra, "steamapps")).FullName;
        File.WriteAllText(Path.Combine(path, "libraryfolders.vdf"),
            "\"libraryfolders\" { \"1\" { \"path\" \"" + extra.Replace("\\", "\\\\") + "\" \"mounted\" \"1\" } }");
        var changing = Path.Combine(path, "appmanifest_1001.acf");
        File.WriteAllText(changing, BuildManifest(1001, "Game", "appID"));
        File.WriteAllText(Path.Combine(external, "appmanifest_1002.acf"), BuildManifest(1002, "Other", "AppId", 1026));
        File.WriteAllText(Path.Combine(path, "empty.acf"), string.Empty);
        File.WriteAllBytes(Path.Combine(path, "zero.acf"), new byte[90]);
        File.WriteAllText(Path.Combine(path, "escaped.acf"), BuildManifest(1003, "Name \\\"Edition\\\""));
        File.WriteAllText(Path.Combine(path, "comment.acf"), "// comment\n" + BuildManifest(1004, "Alternate"));
        File.WriteAllText(Path.Combine(path, "large.acf"), BuildManifest(1005, new string('a', 260)) + new string(' ', 80 * 1024));
        void Check()
        {
            var expected = reader.GetDownloadingAppList().OrderBy(x => x.AppId).Select(ManifestValues).ToArray();
            service.InitializeDownloadGameList();
            Assert.That(service.DownloadApps.Items.OrderBy(x => x.AppId).Select(ManifestValues), Is.EqualTo(expected));
        }

        Check();
        Assert.That(service.DownloadApps.Lookup(1002).Value.InstalledDir, Does.StartWith(external));
        Assert.That(service.DownloadApps.Lookup(1003).Value.Name, Is.EqualTo("Name \"Edition\""));
        File.WriteAllText(changing, BuildManifest(1001, "Changed", flags: 6));
        File.Delete(Path.Combine(external, "appmanifest_1002.acf"));
        File.WriteAllText(Path.Combine(path, "added.acf"), BuildManifest(1006, "Added"));
        service.WatchDownloadingSteamAppIds.Add(1006);
        Check();
        Assert.That(service.DownloadApps.Lookup(1001).Value.Name, Is.EqualTo("Changed"));
        Assert.That(service.DownloadApps.Lookup(1006).Value.IsWatchDownloading, Is.True);
        Assert.That(service.DownloadApps.Lookup(1002).HasValue, Is.False);
    }

    static object ManifestValues(SteamApp app) => new
    {
        app.AppId, app.Name, app.SortAs, app.InstalledDir, app.State, app.LastUpdated,
        app.SizeOnDisk, app.LastOwner, app.BytesToDownload, app.BytesDownloaded, app.BytesToStage, app.BytesStaged,
    };

    [Test]
    public async Task InstalledInventoryPreservesLaunchOrderPlatformsAndArgumentsWithBoundedAllocations()
    {
        CreateSteam(first, "local", 1001, 257, version: 3, launch: true);
        for (var i = 0u; i < 256; i++)
            File.WriteAllText(Path.Combine(first, "steamapps", $"appmanifest_{1001 + i}.acf"), BuildManifest(1001 + i, "Installed"));
        var reader = new TestSteamService { ConfiguredPath = Path.Combine(first, "steam.exe") };
        var original = (await reader.GetAppInfos(false)).OrderBy(x => x.AppId).ToArray();
        var rows = new List<SteamApp>(257);
        var allocations = new List<long>(3);
        await SteamAppInventoryReader.ReadAsync(reader, batch =>
        {
            allocations.Add(GC.GetAllocatedBytesForCurrentThread());
            rows.AddRange(batch);
        });
        Assert.That(rows.Count, Is.EqualTo(257));
        Assert.That(rows[0].LaunchItems, Is.Empty);
        Assert.That(rows[^1].LaunchItems, Is.Null);
        Assert.That(rows[1].LaunchItems!.Select(x => x.Label), Is.EqualTo(new[] { "First", "Tenth", "Second" }));
        static object Launch(SteamAppLaunchItem item) => new
        {
            item.Label, item.Executable, item.WorkingDir, item.Arguments, item.Platform,
        };
        for (var i = 0; i < rows.Count; i++)
        {
            Assert.That(rows[i].IsInstalled, Is.EqualTo(original[i].IsInstalled));
            Assert.That(rows[i].LaunchItems?.Select(Launch), Is.EqualTo(original[i].LaunchItems?.Select(Launch)));
        }
        Assert.That(allocations[1] - allocations[0], Is.LessThan(384 * 1024), "Only retain launch metadata, not property trees.");
    }

    static void CreateSteam(string root, string account, uint firstId, int count, int version = 1, bool detailed = false,
        bool ruleVariants = false, bool manyRules = false, bool launch = false)
    {
        Directory.CreateDirectory(Path.Combine(root, "config"));
        Directory.CreateDirectory(Path.Combine(root, "appcache"));
        Directory.CreateDirectory(Path.Combine(root, "steamapps"));
        File.WriteAllBytes(Path.Combine(root, "steam.exe"), Array.Empty<byte>());
        File.WriteAllText(Path.Combine(root, "config", "loginusers.vdf"),
            $"\"users\"\n{{\n\"76561198000000001\"\n{{\n\"AccountName\" \"{account}\"\n\"PersonaName\" \"{account}\"\n\"Timestamp\" \"1700000000\"\n\"WantsOfflineMode\" \"0\"\n}}\n}}", Encoding.UTF8);
        using var writer = new BinaryWriter(File.Create(Path.Combine(root, "appcache", "appinfo.vdf")), Encoding.UTF8);
        writer.Write(0x07564426u + (uint)version);
        writer.Write(1u);
        string[] keys = ["appinfo", "common", "name", "type", "name_localized", "schinese", "oslist",
            "extended", "developer", "ufs", "quota", "maxnumfiles", "savefiles", "0", "root", "path",
            "pattern", "steam_edit", "base_name", "depots", "manifest", "recursive", "1", "parent", "10", "One", "one",
            "config", "launch", "description", "executable", "arguments", "workingdir", "2"];
        if (version == 3) writer.Write(0L);
        for (var i = 0; i < count; i++)
        {
            using var payload = new MemoryStream();
            using (var data = new BinaryWriter(payload, Encoding.UTF8, true))
            {
                data.Write(new byte[16]);
                data.Write(new byte[20]);
                data.Write(1u);
                if (version >= 2) data.Write(new byte[20]);
                Key(0, 0);
                Key(0, 1);
                Key(1, 2); data.WriteAppInfoString($"Game {i}");
                Key(1, 3); data.WriteAppInfoString("game");
                if (detailed)
                {
                    Key(0, 4);
                    Key(1, 5); data.WriteAppInfoString($"本地游戏 {i}");
                    data.Write((byte)8);
                    Key(1, 6); data.WriteAppInfoString("windows,linux");
                    if (ruleVariants)
                    {
                        Key(2, 23); data.Write(555);
                    }
                }
                data.Write((byte)8);
                if (launch)
                {
                    Key(0, 27);
                    Key(0, 28);
                    if (i != 0)
                    {
                        foreach (var (key, value) in new[] { (33, "Second"), (24, "Tenth"), (22, "First") })
                        {
                            Key(0, key);
                            Key(1, 29); data.WriteAppInfoString(value);
                            Key(1, 30); data.WriteAppInfoString($"bin/{value}.exe");
                            Key(1, 31); data.WriteAppInfoString($"--start {i}");
                            if (key != 33)
                            {
                                Key(1, 32); data.WriteAppInfoString("./bin");
                                Key(0, 27);
                                Key(1, 6); data.WriteAppInfoString(key == 24 ? "windows" : "macos");
                                data.Write((byte)8);
                            }
                            data.Write((byte)8);
                        }
                    }
                    data.Write(new byte[] { 8, 8 });
                }
                if (detailed)
                {
                    Key(0, 19);
                    Key(1, 20); data.WriteAppInfoString(new string('x', 16384));
                    data.Write((byte)8);
                    Key(0, 7);
                    Key(1, 8); data.WriteAppInfoString("Studio");
                    data.Write((byte)8);
                    Key(0, 9);
                    Key(2, 10); data.Write(20000);
                    Key(2, 11); data.Write(10);
                    Key(0, 12);
                    if (!ruleVariants || i != 7)
                    {
                        Key(0, 13);
                        Key(1, 14); data.WriteAppInfoString("WinAppDataLocal");
                        Key(1, 15); data.WriteAppInfoString($"Game{i}/Saves");
                        Key(1, 16); data.WriteAppInfoString("*.sav");
                        if (ruleVariants && i == 2)
                        {
                            Key(1, 21); data.WriteAppInfoString("true");
                        }
                        else if (ruleVariants)
                        {
                            Key(2, 21); data.Write(i % 2);
                        }
                        if (ruleVariants && i == 3)
                        {
                            Key(1, 15); data.WriteAppInfoString("Ignored");
                        }
                        data.Write((byte)8);
                    }
                    if (ruleVariants && i == 6)
                    {
                        Key(0, 22);
                        Key(1, 15); data.WriteAppInfoString("Second");
                        data.Write((byte)8);
                    }
                    if (manyRules)
                    {
                        foreach (var (key, path) in new[] { (25, "Upper"), (24, "Tenth"), (26, "Lower"), (22, "First") })
                        {
                            Key(0, key);
                            Key(1, 15); data.WriteAppInfoString(path);
                            data.Write((byte)8);
                        }
                    }
                    data.Write(new byte[] { 8, 8 });
                    if (i == 0)
                    {
                        Key(0, 17);
                        Key(1, 18); data.WriteAppInfoString("Before editing");
                        data.Write((byte)8);
                    }
                }
                data.Write(new byte[] { 8, 8 });

                void Key(byte type, int index)
                {
                    data.Write(type);
                    if (version == 3) data.Write(index);
                    else data.WriteAppInfoString(keys[index]);
                }
            }
            writer.Write(firstId + (uint)i);
            writer.Write((int)payload.Length);
            writer.Write(payload.GetBuffer(), 0, (int)payload.Length);
        }
        writer.Write(0u);
        if (version == 3)
        {
            var offset = writer.BaseStream.Position;
            writer.Write(keys.Length);
            foreach (var key in keys) writer.WriteAppInfoString(key);
            writer.BaseStream.Position = 8;
            writer.Write(offset);
        }
    }

    sealed class TestSteamService : SteamServiceImpl, ISteamService
    {
        public TestSteamService() : base(NullLoggerFactory.Instance) { }
        int ISteamService.GetSteamProcessPid() => 0;
        IReadOnlyDictionary<uint, SteamAppEdit> ISteamService.GetAppInfoEdits() => new Dictionary<uint, SteamAppEdit>();
        public static IEnumerable<SteamApp> ReadEdits(string steam, IReadOnlyDictionary<uint, SteamAppEdit> edits) =>
            ReadEditedAppInfos(steam, edits);
        public static bool Rewrite(string steam, IReadOnlyDictionary<uint, SteamAppEdit> edits, Func<bool> canWrite) =>
            RewriteAppInfoCache(steam, edits, canWrite);
        public string? ConfiguredPath { get; set; }
        public Dictionary<uint, string?>? HiddenApps { get; init; }
        protected override string? ConfiguredSteamProgramPath => ConfiguredPath;
        public override ISteamConnectService Conn => throw new NotSupportedException();
        protected override string? StratSteamDefaultParameter => null;
        protected override bool IsRunSteamAdministrator => false;
        protected override Dictionary<uint, string?>? HideGameList => HiddenApps;
        protected override string? GetString(string name) => null;
    }
}
