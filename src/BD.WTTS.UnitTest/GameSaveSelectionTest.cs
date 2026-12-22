extern alias GameList;

using Avalonia.Headless.NUnit;
using BD.SteamClient.Models;
using System.Collections.Specialized;
using Page = GameList::BD.WTTS.UI.ViewModels.GameSavesPageViewModel;
using Saves = GameList::BD.WTTS.GameList.Saves;

namespace BD.WTTS.UnitTest;

[NonParallelizable]
public sealed class GameSaveSelectionTest
{
    [AvaloniaTest]
    public async Task LargeSaveSearchPreservesCultureAndOrderWithoutCopyingEveryMatch()
    {
        var root = Directory.CreateTempSubdirectory("wtts-save-search-");
        var prior = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            var games = Enumerable.Range(100000, 16384).Select(id => new SteamApp((uint)id)
            {
                Name = $"游戏 {(id % 2 == 0 ? "İzmir" : "Istanbul")} {id} A\u00adB",
            }).ToArray();
            using var page = new Page(new Saves.GameSaveScanner(new Saves.GameSaveEnvironment
            {
                Platform = OSPlatform.Windows, SteamDirPath = root.FullName,
            }, games), new Saves.GameSaveBackupService(), new Saves.GameSaveSettingsStore(root.FullName));
            await page.RescanAsync();
            page.FilterIndex = 5;
            var ordered = page.FilteredGames.ToArray();
            Assert.That(ordered, Has.Length.EqualTo(games.Length));
            foreach (var query in new[] { "i", "ı", "AB", "100", "missing title", "103827" })
            {
                var expected = ordered.Where(row => row.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                    row.App.AppId.ToString(CultureInfo.InvariantCulture).Contains(query, StringComparison.Ordinal)).ToList();
                page.SearchText = query;
                Assert.That(page.FilteredGames, Is.EqualTo(expected), query);
            }
            var before = GC.GetAllocatedBytesForCurrentThread();
            page.SearchText = "游戏";
            var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.That(page.FilteredGames, Is.EqualTo(ordered));
            Assert.That(bytes, Is.LessThan(32 * 1024), "Reuse the pre-search order if every title matches.");
            page.SearchText = "";
            Assert.That(page.FilteredGames, Is.EqualTo(ordered));
        }
        finally
        {
            CultureInfo.CurrentCulture = prior;
            root.Delete(recursive: true);
        }
    }

    [AvaloniaTest]
    public async Task LargeEmptyLibraryReusesRowsAndPublishesBulkFiltersTogether()
    {
        var directory = Directory.CreateTempSubdirectory("wtts-save-many-");
        try
        {
            var apps = Enumerable.Range(1000, 2048).Select(id =>
                new SteamApp((uint)id) { Name = $"Game {id}" }).ToArray();
            using var page = new Page(new Saves.GameSaveScanner(new Saves.GameSaveEnvironment
            {
                Platform = OSPlatform.Windows,
                SteamDirPath = directory.FullName,
            }, apps), new Saves.GameSaveBackupService(), new Saves.GameSaveSettingsStore(directory.FullName));
            await page.RescanAsync();
            Assert.That(page.TotalDiscoveredGamesCount, Is.EqualTo(apps.Length));
            Assert.That(page.FilteredGames, Is.Empty);
            int changes = 0;
            int resets = 0;
            int appended = 0;
            ((INotifyCollectionChanged)page.FilteredGames).CollectionChanged += (_, change) =>
            {
                changes++;
                if (change.Action == NotifyCollectionChangedAction.Reset)
                    resets++;
                if (change.Action == NotifyCollectionChangedAction.Add)
                {
                    Assert.That(change.NewStartingIndex, Is.EqualTo(appended));
                    appended += change.NewItems!.Count;
                }
            };
            page.FilterIndex = 5;
            Assert.That(page.FilteredGames.Select(g => g.App.AppId), Is.EqualTo(apps.Select(g => g.AppId)));
            Assert.That(changes, Is.LessThan(5));
            var row = page.FilteredGames[17];
            int notifications = 0;
            row.PropertyChanged += (_, _) => notifications++;
            page.SearchText = " 1017 ";
            Assert.That(page.FilteredGames.Single(), Is.SameAs(row));
            page.SearchText = "";
            changes = resets = appended = 0;
            await page.RescanAsync();
            Assert.That(page.FilteredGames[17], Is.SameAs(row));
            Assert.That(notifications, Is.Zero);
            Assert.That(changes, Is.LessThan(64));
            Assert.That(resets, Is.LessThanOrEqualTo(1), "Existing covers must not be reloaded for every batch.");
            Assert.That(appended, Is.EqualTo(apps.Length));
            appended = 0;
            row.App.Name = "New title";
            await page.RescanAsync();
            Assert.That(notifications, Is.GreaterThan(0));
            Assert.That(page.FilteredGames[^1].Name, Is.EqualTo("New title"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [AvaloniaTest]
    public async Task ExpandingTheWholeLibraryOnlyCreatesDetailsForRowsThatAreRead()
    {
        var root = Directory.CreateTempSubdirectory("wtts-save-expand-");
        try
        {
            var apps = Enumerable.Range(5000, 4096).Select(i => new SteamApp((uint)i) { Name = $"Game {i}" }).ToArray();
            using var page = new Page(new Saves.GameSaveScanner(new Saves.GameSaveEnvironment
            {
                Platform = OSPlatform.Windows, SteamDirPath = root.FullName, SteamId32 = 2468, SteamId64 = 76561197960268196,
            }, apps), new Saves.GameSaveBackupService(), new Saves.GameSaveSettingsStore(root.FullName));
            page.FilterIndex = 5;
            await page.RescanAsync();
            var visible = page.FilteredGames[0];
            var updates = new List<string?>();
            visible.PropertyChanged += (_, args) => updates.Add(args.PropertyName);
            var start = GC.GetAllocatedBytesForCurrentThread();
            page.SetAllExpanded(true);
            var allocated = GC.GetAllocatedBytesForCurrentThread() - start;
            Assert.That(allocated, Is.LessThan(128 * 1024));
            Assert.That(page.FilteredGames.All(row => row.IsExpanded), Is.True);
            Assert.That(updates, Does.Contain(nameof(visible.IsExpanded)));
            Assert.That(updates, Does.Contain(nameof(visible.ExpandedDetails)));
            Assert.That(visible.ExpandedDetails, Is.SameAs(visible));
            Assert.That(visible.Locations.Single().Path, Is.EqualTo(Path.Combine(root.FullName, "userdata", "2468", "5000", "remote")));
            Assert.That(visible.ScreenshotTree!.Path, Does.EndWith(Path.Combine("5000", "screenshots")));
            var last = page.FilteredGames[^1];
            Assert.That(last.Locations.Single().Path, Does.EndWith(Path.Combine("9095", "remote")));
            page.SetAllExpanded(false);
            Assert.That(page.FilteredGames.All(row => row.ExpandedDetails == null), Is.True);
            visible.IsExpanded = true;
            var dir = Directory.CreateDirectory(visible.Locations.Single().Path!);
            File.WriteAllText(Path.Combine(dir.FullName, "example.sav"), "ok");
            await page.RescanAsync();
            Assert.That(visible.HasLocalSaves && visible.IsExpanded && visible.Locations.Single().CanOpen, Is.True);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [AvaloniaTest]
    public async Task SearchingAndClearingKeepsOriginalOrderWithoutCreatingAnotherLargeList()
    {
        var root = Directory.CreateTempSubdirectory("wtts-save-search-");
        try
        {
            var apps = Enumerable.Range(10000, 8192).Reverse().Select(id =>
                new SteamApp((uint)id) { Name = $"游戏 {id}", State = id == 10001 ? 4 : 0 }).ToArray();
            using var page = new Page(new Saves.GameSaveScanner(new Saves.GameSaveEnvironment
            {
                Platform = OSPlatform.Windows, SteamDirPath = root.FullName, SteamId32 = 2468, SteamId64 = 76561197960268196,
            }, apps), new Saves.GameSaveBackupService(), new Saves.GameSaveSettingsStore(root.FullName));
            await page.RescanAsync();
            Assert.That(page.FilteredGames, Is.Empty);
            Assert.That(page.TotalDiscoveredGamesCount, Is.EqualTo(apps.Length));
            page.FilterIndex = 1;
            Assert.That(page.FilteredGames.Single().App.AppId, Is.EqualTo(10001));
            apps[0].Name = "Changed after reading";
            var materializationStart = GC.GetAllocatedBytesForCurrentThread();
            page.FilterIndex = 5;
            var allRowsBytes = GC.GetAllocatedBytesForCurrentThread() - materializationStart;
            Assert.That(allRowsBytes, Is.LessThan(180L * apps.Length));
            var rows = page.FilteredGames.ToArray();
            Assert.That(rows[^1].Name, Is.EqualTo("游戏 18191"));
            Assert.That(rows[^1].App, Is.SameAs(apps[0]));
            rows[^1].IsExpanded = true;
            Assert.That(rows[^1].Locations.Single().Path, Does.EndWith(Path.Combine("18191", "remote")));
            Assert.That(rows[^1].ScreenshotTree!.Path, Does.EndWith(Path.Combine("18191", "screenshots")));
            Assert.That(rows[^1].Entry.Name, Is.EqualTo("游戏 18191"));
            Assert.That(rows[^1].Entry.App, Is.SameAs(apps[0]));
            Assert.That(rows[7].Entry.AppId, Is.EqualTo(10007));
            Assert.That(rows[7].Entry.SteamId32, Is.EqualTo(2468));
            Assert.That(rows[7].Entry.Locations.Single().ResolvedDirectory, Does.EndWith(Path.Combine("10007", "remote")));
            page.SearchText = "10002";
            Assert.That(page.FilteredGames.Single(), Is.SameAs(rows[2]));
            page.SearchText = "游戏 181";
            Assert.That(page.FilteredGames.Count, Is.EqualTo(92));
            var before = GC.GetAllocatedBytesForCurrentThread();
            page.SearchText = "";
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.That(allocated, Is.LessThan(32768));
            Assert.That(page.FilteredGames, Is.EqualTo(rows));
            page.SearchText = "100";
            page.FilterIndex = 1;
            page.SearchText = "";
            Assert.That(page.FilteredGames.Single(), Is.SameAs(rows[1]));
            page.FilterIndex = 5;
            page.SearchText = "10003";
            var data = Directory.CreateDirectory(Path.Combine(root.FullName, "userdata", "2468", "17117", "remote"));
            File.WriteAllText(Path.Combine(data.FullName, "new.sav"), "new");
            await page.RescanAsync();
            page.SearchText = "";
            Assert.That(page.FilteredGames[0].App.AppId, Is.EqualTo(17117));
            Assert.That(page.FilteredGames[0].HasLocalSaves, Is.True);
            Assert.That(page.FilteredGames.Select(row => row.App.AppId), Is.Unique);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [AvaloniaTest]
    public async Task CloudRulesWithMissingSavesUseTheRightGameWhenExpandedAfterEditing()
    {
        var root = Directory.CreateTempSubdirectory("wtts-cloud-rows-");
        try
        {
            var apps = Enumerable.Range(1000, 256).Select(id => new SteamApp((uint)id)
            {
                Name = $"Game {id}",
                SaveFiles = id % 2 == 0 ? [new((uint)id, "WinAppDataLocal", $"Game{id}/slot", "*.sav")] : null,
            }).ToArray();
            var folder = Directory.CreateDirectory(Path.Combine(root.FullName, "Local"));
            using var page = new Page(new Saves.GameSaveScanner(new Saves.GameSaveEnvironment
            {
                Platform = OSPlatform.Windows, SteamDirPath = root.FullName, SteamId32 = 2468, SteamId64 = 76561197960268196,
                LocalApplicationData = folder.FullName,
            }, apps), new Saves.GameSaveBackupService(), new Saves.GameSaveSettingsStore(root.FullName));
            await page.RescanAsync();
            Assert.That(page.FilteredGames, Is.Empty);
            apps[14].SaveFiles![0].Path = "New/slot";
            page.FilterIndex = 5;
            var row = page.FilteredGames.Single(game => game.App == apps[14]);
            row.IsExpanded = true;
            Assert.That(row.Locations.Select(item => item.Path), Is.EqualTo(new[]
            {
                Path.Combine(root.FullName, "userdata", "2468", "1014", "remote"),
                Path.Combine(folder.FullName, "Game1014", "slot"),
            }));
            Assert.That(row.Entry.Locations[1].AppId, Is.EqualTo(1014));
            Assert.That(page.FilteredGames.Single(game => game.App == apps[15]).Entry.Locations, Has.Count.EqualTo(1));
            await page.RescanAsync();
            Assert.That(row.IsExpanded, Is.True);
            Assert.That(row.Locations[1].Path, Is.EqualTo(Path.Combine(folder.FullName, "New", "slot")));
            var target = Directory.CreateDirectory(row.Locations[1].Path!);
            File.WriteAllText(Path.Combine(target.FullName, "test.sav"), "new content");
            await page.RescanAsync();
            Assert.That(row.HasLocalSaves && row.Locations[1].CanOpen, Is.True);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [AvaloniaTest]
    public async Task SwitchingBackupRootsRevealsOnlyTheMatchingEmptyGame()
    {
        var root = Directory.CreateTempSubdirectory("wtts-save-snapshots-");
        try
        {
            var apps = Enumerable.Range(7000, 512).Select(i => new SteamApp((uint)i) { Name = $"Game {i}" }).ToArray();
            var scanner = new Saves.GameSaveScanner(new Saves.GameSaveEnvironment
            {
                Platform = OSPlatform.Windows, SteamDirPath = root.FullName, SteamId32 = 2468, SteamId64 = 76561197960268196,
            }, apps);
            var backups = new Saves.GameSaveBackupService();
            using var page = new Page(scanner, backups, new Saves.GameSaveSettingsStore(root.FullName));
            await page.RescanAsync();
            page.FilterIndex = 4;
            Assert.That(page.FilteredGames, Is.Empty);
            var directory = Directory.CreateDirectory(Path.Combine(root.FullName, "userdata", "2468", "7201", "remote"));
            File.WriteAllText(Path.Combine(directory.FullName, "one.sav"), "snapshot");
            var entry = await scanner.RescanGameAsync(apps[201]);
            var backupRoot = Path.Combine(root.FullName, "backup");
            Assert.That((await backups.BackupGameAsync(entry, backupRoot)).Success, Is.True);
            await page.ChangeBackupRootAsync(backupRoot);
            var row = page.FilteredGames.Single();
            Assert.That(row.App, Is.SameAs(apps[201]));
            Assert.That(row.BackupCount, Is.EqualTo(1));
            Assert.That(row.HasLocalSaves, Is.False);
            row.IsExpanded = true;
            Assert.That(row.Backups.Single().Summary.AppId, Is.EqualTo(7201));
            Assert.That(row.Locations.Single().Path, Does.EndWith(Path.Combine("7201", "remote")));
            page.FilterIndex = 5;
            Assert.That(page.FilteredGames, Has.Count.EqualTo(apps.Length));
            Assert.That(page.FilteredGames.Single(item => item.HasBackups), Is.SameAs(row));
            await page.ChangeBackupRootAsync(Path.Combine(root.FullName, "empty"));
            Assert.That(page.FilteredGames.Any(item => item.HasBackups), Is.False);
            Assert.That(row.Backups, Is.Empty);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [AvaloniaTest]
    public async Task LeavingALargeSaveLibraryReleasesRowsAndRestoresOnlyValidSelections()
    {
        var root = Directory.CreateTempSubdirectory("wtts-save-navigation-");
        try
        {
            var apps = Enumerable.Range(1000, 6000).Select(i => new SteamApp((uint)i) { Name = $"Title {i}" }).ToArray();
            string WriteSave(string id)
            {
                var folder = Directory.CreateDirectory(Path.Combine(root.FullName, "userdata", "2468", id, "remote"));
                var path = Path.Combine(folder.FullName, "example.sav");
                File.WriteAllText(path, "save");
                return path;
            }

            WriteSave("1001");
            var removed = WriteSave("6001");
            using var page = new Page(new Saves.GameSaveScanner(new Saves.GameSaveEnvironment
            {
                Platform = OSPlatform.Windows, SteamDirPath = root.FullName, SteamId32 = 2468, SteamId64 = 76561197960268196,
            }, apps), new Saves.GameSaveBackupService(), new Saves.GameSaveSettingsStore(root.FullName));
            page.FilterIndex = 5;
            page.SortIndex = 4;
            await page.EnsureScannedAsync();
            var items = page.FilteredGames;
            var stale = items[1];
            page.SetAllSelected(true);
            items[^1].IsExpanded = true;
            page.SearchText = "6999";
            page.Detach();
            page.Detach();
            Assert.That(items, Is.Empty);
            Assert.That(page.HasSelectedGames || page.CanBatch, Is.False);
            // A quick tab switch may reuse a weak snapshot. A collection must be
            // able to drop it without losing the user's selection or expansion.
            GC.Collect();
            File.Delete(removed);
            WriteSave("6002");
            await page.EnsureScannedAsync();
            Assert.That(page.FilteredGames, Is.SameAs(items));
            Assert.That(items.Single().IsExpanded, Is.True);
            Assert.That(items.Single().App.AppId, Is.EqualTo(6999));
            Assert.That(page.FilterIndex, Is.EqualTo(5));
            Assert.That(page.SortIndex, Is.EqualTo(4));
            page.SearchText = "";
            Assert.That(items.Count, Is.EqualTo(apps.Length));
            Assert.That(items[1], Is.Not.SameAs(stale));
            Assert.That(items.Where(row => row.IsSelected).Select(row => row.App.AppId), Is.EqualTo(new uint[] { 1001 }));
            Assert.That(page.GamesWithSavesCount, Is.EqualTo(2));
            stale.IsSelected = false;
            Assert.That(page.HasSelectedGames && page.CanSelectAll, Is.True);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [AvaloniaTest]
    public async Task IncomingSaveBatchesMergeBySizeAndNameWithPreviouslyPublishedGames()
    {
        var root = Directory.CreateTempSubdirectory("wtts-save-merge-");
        try
        {
            var apps = Enumerable.Range(1000, 2048).Select(id =>
                new SteamApp((uint)id) { Name = $"Game {id}", State = id % 257 == 0 ? 4 : 0 }).ToArray();
            var sizes = new Dictionary<uint, int> { [1000] = 5, [1028] = 7, [1051] = 2, [1234] = 10, [2155] = 7, [3047] = 9 };
            foreach (var (id, size) in sizes)
            {
                var remote = Directory.CreateDirectory(Path.Combine(root.FullName, "userdata", "2468",
                    id.ToString(CultureInfo.InvariantCulture), "remote"));
                File.WriteAllBytes(Path.Combine(remote.FullName, "slot.sav"), new byte[size]);
            }
            using var page = new Page(new Saves.GameSaveScanner(new Saves.GameSaveEnvironment
            {
                Platform = OSPlatform.Windows, SteamDirPath = root.FullName, SteamId32 = 2468, SteamId64 = 76561197960268196,
            }, apps), new Saves.GameSaveBackupService(), new Saves.GameSaveSettingsStore(root.FullName));
            page.FilterIndex = 5;
            await page.RescanAsync();
            var bySize = apps.OrderByDescending(app => sizes.GetValueOrDefault(app.AppId)).ThenBy(app => app.AppId);
            Assert.That(page.FilteredGames.Select(row => row.App), Is.EqualTo(bySize));
            Assert.That(page.TotalSavesBytes, Is.EqualTo(sizes.Values.Sum()));
            page.SortIndex = 4;
            await page.RescanAsync();
            Assert.That(page.FilteredGames.Select(row => row.App), Is.EqualTo(apps));
            page.FilterIndex = 2;
            Assert.That(page.FilteredGames.Select(row => row.App.AppId), Is.EqualTo(sizes.Keys.Order()));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [AvaloniaTest]
    public async Task CountsSelectedGamesAcrossBackgroundBatchesFiltersAndRescans()
    {
        var directory = Directory.CreateTempSubdirectory("wtts-save-selection-");
        try
        {
            var environment = new Saves.GameSaveEnvironment
            {
                Platform = OSPlatform.Windows,
                SteamDirPath = directory.FullName,
                SteamId32 = 2468,
                SteamId64 = 76561197960268196,
            };
            var installed = new SteamApp(100) { Name = "Installed", State = 4 };
            var uninstalled = new SteamApp(200) { Name = "Uninstalled" };
            var apps = new List<SteamApp> { installed, uninstalled };
            string AddSave(SteamApp app)
            {
                var remote = Directory.CreateDirectory(Path.Combine(directory.FullName, "userdata", "2468",
                    app.AppId.ToString(CultureInfo.InvariantCulture), "remote"));
                var file = Path.Combine(remote.FullName, "example.sav");
                File.WriteAllText(file, "save");
                return file;
            }

            var installedSave = AddSave(installed);
            var uninstalledSave = AddSave(uninstalled);
            var page = new Page(new Saves.GameSaveScanner(environment, apps),
                new Saves.GameSaveBackupService(), new Saves.GameSaveSettingsStore(directory.FullName));
            await page.RescanAsync();
            Assert.That(page.FilteredGames.Count, Is.EqualTo(2));
            var installedRow = page.FilteredGames.Single(row => row.App == installed);
            var uninstalledRow = page.FilteredGames.Single(row => row.App == uninstalled);
            installedRow.IsSelected = true;
            Assert.That(page.HasSelectedGames && page.CanSelectAll, Is.True);
            page.FilterIndex = 1;
            page.SetAllSelected(true);
            Assert.That(page.FilteredGames.Count, Is.EqualTo(1));
            Assert.That(uninstalledRow.IsSelected && !page.CanSelectAll, Is.True);

            File.Delete(installedSave);
            await page.RescanAsync();
            Assert.That(installedRow.IsSelected, Is.False);
            Assert.That(page.HasSelectedGames && !page.CanSelectAll, Is.True);
            uninstalledRow.IsSelected = false;
            Assert.That(page.HasSelectedGames, Is.False);
            Assert.That(page.CanSelectAll, Is.True);

            // The old row can still receive a binding change after disappearing from the library.
            File.Delete(uninstalledSave);
            Directory.Delete(Path.Combine(directory.FullName, "userdata", "2468", "200"), recursive: true);
            apps.Remove(uninstalled);
            await page.RescanAsync();
            uninstalledRow.IsSelected = true;
            Assert.That(page.HasSelectedGames || page.CanSelectAll, Is.False);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
