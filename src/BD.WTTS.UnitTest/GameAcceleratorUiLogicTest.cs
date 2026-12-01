using BD.Common;
using BD.WTTS.Client.Resources;
using BD.WTTS.Helpers;
using BD.WTTS.Models;
using BD.WTTS.Services;
using BD.WTTS.Settings;
using BD.WTTS.UI.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Mobius.Models;
using Moq;
using System.Text.Json;

namespace BD.WTTS.UnitTest;

public sealed class GameAcceleratorUiLogicTest
{
    [OneTimeSetUp]
    public void ConfigureViewModelServices()
    {
        Ioc.ConfigureServices(services =>
        {
            services.AddPinyin();
            services.AddSingleton(Mock.Of<IWindowManager>());
        });
    }

    [TestCase("Counter-Strike 2", "Counter-Strike 2", true)]
    [TestCase("Counter-Strike 2", "  sTRIKE  ", true)]
    [TestCase("英雄联盟", "联盟", true)]
    [TestCase("英雄联盟", "YXLM", true)]
    [TestCase("英雄联盟", "yingxionglianmeng", true)]
    [TestCase("英雄联盟", "starcraft", false)]
    [TestCase("英雄联盟", "  ", true)]
    [TestCase("英雄联盟", null, true)]
    [TestCase(null, null, false)]
    [TestCase("", "", false)]
    [TestCase("  ", " ", false)]
    public void MatchesQuerySupportsNamesAndPinyin(string? name, string? query, bool expected)
    {
        var cache = new Dictionary<string, string[]>();
        Assert.That(GameAcceleratorCatalogHelper.MatchesQuery(name, query, cache), Is.EqualTo(expected));
    }

    [Test]
    public void CatalogPreservesCategoryOrderAndMergesMembershipById()
    {
        var all = new[] { Game(1, "One"), Game(2, "Two"), Game(4, "Four"), Game(1, "Duplicate") };
        var hot = new[] { Game(2, "Two (hot)"), Game(3, "Three"), Game(1, "One (hot)"), Game(2, "Duplicate") };

        var catalog = GameAcceleratorCatalogHelper.BuildCatalogEntries(all, hot);
        var addedIds = new HashSet<int> { 2 };
        int[] Filter(int category, bool hideAdded = false, string? query = null) =>
            GameAcceleratorCatalogHelper.FilterCatalogEntries(catalog, category, hideAdded, addedIds, query)
                .Select(entry => entry.Game.Id).ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(Filter(0), Is.EqualTo(new[] { 2, 3, 1 }));
            Assert.That(Filter(1), Is.EqualTo(new[] { 1, 2, 4, 3 }));
            Assert.That(Filter(0, hideAdded: true), Is.EqualTo(new[] { 3, 1 }));
            Assert.That(Filter(1, hideAdded: true), Is.EqualTo(new[] { 1, 4, 3 }));
            Assert.That(Filter(1, query: "fOuR"), Is.EqualTo(new[] { 4 }));
            Assert.That(Filter(0, query: "fOuR"), Is.Empty);
            Assert.That(catalog[1].Game, Is.SameAs(all[1]));
            Assert.That(catalog[1].IsHot, Is.True);
            Assert.That(catalog[2].IsHot, Is.False);
            Assert.That(catalog[3].Game, Is.SameAs(hot[1]));
            Assert.That(catalog[3].IsHot, Is.True);
            Assert.That(GameAcceleratorCatalogHelper.BuildCatalogEntries(null, hot).Select(entry => entry.Game.Id),
                Is.EqualTo(new[] { 2, 3, 1 }));
            Assert.That(GameAcceleratorCatalogHelper.BuildCatalogEntries(null, null), Is.Empty);
        });
    }

    [Test]
    public void MyGamesRecentFilterUsesActualAccelerationAndCombinesWithSearch()
    {
        var idle = new XunYouGameViewModel(Game(1, "Idle"));
        var recent = new XunYouGameViewModel(Game(2, "Recent")) { LastAccelerateTime = DateTimeOffset.UtcNow };
        var active = new XunYouGameViewModel(Game(3, "Active")) { IsAccelerated = true };
        var connecting = new XunYouGameViewModel(Game(4, "Connecting")) { IsAccelerating = true };
        var games = new[] { idle, recent, active, connecting };

        Assert.Multiple(() =>
        {
            Assert.That(GameAcceleratorCatalogHelper.FilterMyGames(games, 0, null), Is.EqualTo(games));
            Assert.That(GameAcceleratorCatalogHelper.FilterMyGames(games, 1, " "), Is.EqualTo(new[] { recent, active, connecting }));
            Assert.That(GameAcceleratorCatalogHelper.FilterMyGames(games, 1, "ACT"), Is.EqualTo(new[] { active }));
            Assert.That(GameAcceleratorCatalogHelper.FilterMyGames(games, 1, "Idle"), Is.Empty);
        });
    }

    [Test]
    public void ModelNotifiesDerivedImagesRegionAndTelemetry()
    {
        var app = new XunYouGameViewModel(new XunYouGame { PicUrl = "fallback-cover", IconUrl = "fallback-icon" });
        var changed = new List<string?>();
        app.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        Assert.Multiple(() =>
        {
            Assert.That(app.CoverImageUrl, Is.EqualTo("fallback-cover"));
            Assert.That(app.HeroCoverImageUrl, Is.EqualTo("fallback-cover"));
            Assert.That(app.BestIconUrl, Is.EqualTo("fallback-icon"));
            Assert.That(app.AreaDisplayText, Is.EqualTo(Strings.GameAccelerator_AreaNotSelected));
            Assert.That(app.PingDisplayText, Is.EqualTo("-- ms"));
            Assert.That(app.IsActive, Is.False);
            Assert.That(app.ShowStart, Is.False);
        });

        app.PicInfo = new XunYouPicInfo
        {
            Icon = new() { Url = "icon" },
            Small = new() { Url = "small" },
            Large = new() { Url = "large" },
        };
        Assert.Multiple(() =>
        {
            Assert.That(app.CoverImageUrl, Is.EqualTo("small"));
            Assert.That(app.HeroCoverImageUrl, Is.EqualTo("large"));
            Assert.That(app.BestIconUrl, Is.EqualTo("icon"));
            Assert.That(changed, Does.Contain(nameof(app.CoverImageUrl)).And.Contain(nameof(app.HeroCoverImageUrl))
                .And.Contain(nameof(app.BestIconUrl)));
        });
        app.PicInfo = new XunYouPicInfo { Large = new() { Url = "large-only" } };
        Assert.That(app.CoverImageUrl, Is.EqualTo("large-only"));
        app.PicInfo = new XunYouPicInfo { Small = new() { Url = "small-only" } };
        Assert.That(app.HeroCoverImageUrl, Is.EqualTo("small-only"));

        changed.Clear();
        app.SelectedArea = new() { Name = "EU" };
        Assert.That(app.AreaDisplayText, Is.EqualTo("EU"));
        app.SelectedServer = new() { Name = "Paris" };
        Assert.Multiple(() =>
        {
            Assert.That(app.AreaDisplayText, Is.EqualTo("EU · Paris"));
            Assert.That(changed.Count(name => name == nameof(app.AreaDisplayText)), Is.EqualTo(2));
        });

        changed.Clear();
        app.IsAccelerating = true;
        Assert.Multiple(() =>
        {
            Assert.That(app.IsActive, Is.True);
            Assert.That(app.StatusBadgeText, Is.EqualTo(Strings.GameAccelerator_Status_Connecting));
            Assert.That(changed, Does.Contain(nameof(app.IsActive)).And.Contain(nameof(app.StatusBadgeText)));
        });

        app.IsAccelerating = false;
        app.IsAccelerated = true;
        changed.Clear();
        app.GameInfo = new() { ShowStart = true };
        app.AccelerationStartedAt = DateTimeOffset.UtcNow;
        app.SetPingValue(36);
        app.PingSpeedLoss = 2.5f;
        Assert.Multiple(() =>
        {
            Assert.That(app.ShowStart, Is.True);
            Assert.That(app.IsActive, Is.True);
            Assert.That(app.PingDisplayText, Is.EqualTo("36 ms"));
            Assert.That(app.PingLossDisplayText, Is.EqualTo($"{2.5f:0.#}%"));
            Assert.That(app.StatusBadgeText, Is.EqualTo($"{Strings.GameAccelerator_Status_Accelerated} · 36 ms"));
            Assert.That(changed, Does.Contain(nameof(app.ShowStart)).And.Contain(nameof(app.AccelerationStartedAt))
                .And.Contain(nameof(app.PingDisplayText)).And.Contain(nameof(app.PingLossDisplayText))
                .And.Contain(nameof(app.StatusBadgeText)));
        });

        changed.Clear();
        app.SetPingValue(1000);
        Assert.Multiple(() =>
        {
            Assert.That(app.PingValueIsInvalid, Is.True);
            Assert.That(app.PingValue, Is.Zero);
            Assert.That(app.PingDisplayText, Is.EqualTo("-- ms"));
            Assert.That(app.StatusBadgeText, Is.EqualTo(Strings.GameAccelerator_Status_Accelerated));
            Assert.That(changed, Does.Contain(nameof(app.PingDisplayText)).And.Contain(nameof(app.StatusBadgeText)));
        });

        app.SetPingValue(999);
        Assert.That(app.PingValueIsInvalid, Is.False);
        Assert.That(app.PingDisplayText, Is.EqualTo("999 ms"));
        app.IsAccelerated = false;
        Assert.That(app.ShowStart, Is.False);
        Assert.That(app.IsActive, Is.False);
    }

    [Test]
    public void PersistedGameRetainsItsExistingJsonFields()
    {
        var app = new XunYouGameViewModel(Game(1, "Saved game"))
        {
            LastAccelerateTime = DateTimeOffset.UtcNow,
            SelectedArea = new() { Id = 12, Name = "Region" },
            SelectedServer = new() { Id = 34, Name = "Node" },
            AccelerationStartedAt = DateTimeOffset.UtcNow,
            IsAccelerated = true,
        };
        var gameType = GameAcceleratorSettingsContext.Default.XunYouGameViewModel;
        var json = SystemTextJsonSerializer.Serialize(app, gameType);
        using var document = JsonDocument.Parse(json);
        var restored = SystemTextJsonSerializer.Deserialize(json, gameType)!;

        Assert.Multiple(() =>
        {
            Assert.That(document.RootElement.EnumerateObject().Select(property => property.Name),
                Is.EqualTo(new[] { "Model", "LastAccelerateTime", "SelectedArea", "SelectedServer" }));
            Assert.That(restored.Id, Is.EqualTo(app.Id));
            Assert.That(restored.LastAccelerateTime, Is.EqualTo(app.LastAccelerateTime));
            Assert.That(restored.SelectedArea?.Id, Is.EqualTo(12));
            Assert.That(restored.SelectedServer?.Id, Is.EqualTo(34));
            Assert.That(restored.AccelerationStartedAt, Is.Null);
            Assert.That(restored.IsActive, Is.False);
        });
    }

    [Test]
    public void LibraryItemNotifiesBothAddedBindings()
    {
        var entry = new GameAcceleratorCatalogHelper.CatalogEntry(Game(1, "Game"), HotOrder: 0);
        var item = new GameLibraryItemViewModel(entry, isAdded: false);
        var changed = new List<string?>();
        item.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        item.IsAdded = true;
        Assert.Multiple(() =>
        {
            Assert.That(item.IsAdded, Is.True);
            Assert.That(item.IsNotAdded, Is.False);
            Assert.That(changed, Does.Contain(nameof(item.IsAdded)).And.Contain(nameof(item.IsNotAdded)));
        });
    }

    [Test]
    public void RegionPickerRestoresIdsFiltersBothPanesAndAppliesOnlyAcceptedSelections()
    {
        var paris = new XunYouGameServer { Id = 10, Name = "Paris" };
        var berlin = new XunYouGameServer { Id = 20, Name = "Berlin" };
        var tokyo = new XunYouGameServer { Id = 30, Name = "Tokyo" };
        var europe = new XunYouGameArea { Id = 1, Name = "Europe", Servers = [paris, berlin] };
        var asia = new XunYouGameArea { Id = 2, Name = "Asia", Servers = [tokyo] };
        var automatic = new XunYouGameArea { Id = 3, Name = "Automatic", Servers = [] };
        var app = new XunYouGameViewModel(Game(1, "Game"))
        {
            GameInfo = new() { Areas = [europe, asia, automatic] },
            SelectedArea = new() { Id = europe.Id, Name = "Old Europe" },
            SelectedServer = new() { Id = berlin.Id, Name = "Old Berlin" },
        };

        bool? closeResult = null;
        using var vm = new GameInfoPageViewModel(app) { Close = result => closeResult = result };
        Assert.Multiple(() =>
        {
            Assert.That(vm.SelectedArea, Is.SameAs(europe));
            Assert.That(vm.SelectedServer, Is.SameAs(berlin));
            Assert.That(vm.FilteredServers, Is.EqualTo(new[] { paris, berlin }));
            Assert.That(vm.ShowServersPane, Is.True);
            Assert.That(vm.CanConfirm, Is.True);
        });

        vm.SelectedServer = null;
        Assert.That(vm.ShowServersPane, Is.True);
        Assert.That(vm.CanConfirm, Is.False);

        vm.SelectedArea = asia;
        Assert.Multiple(() =>
        {
            Assert.That(vm.SelectedServer, Is.SameAs(tokyo));
            Assert.That(vm.FilteredServers, Is.EqualTo(new[] { tokyo }));
            Assert.That(vm.ServersHeaderText, Does.Contain("Asia"));
        });

        vm.SelectedArea = europe;
        vm.SearchText = "euRO";
        Assert.That(vm.FilteredAreas, Is.EqualTo(new[] { europe }));
        Assert.That(vm.FilteredServers, Is.EqualTo(new[] { paris, berlin }));
        vm.SearchText = "Paris";
        Assert.That(vm.FilteredAreas, Is.EqualTo(new[] { europe }));
        Assert.That(vm.FilteredServers, Is.EqualTo(new[] { paris }));
        Assert.That(vm.SelectedServer, Is.SameAs(paris));
        vm.SearchText = "Tokyo";
        Assert.Multiple(() =>
        {
            Assert.That(vm.FilteredAreas, Is.EqualTo(new[] { asia }));
            Assert.That(vm.SelectedArea, Is.SameAs(asia));
            Assert.That(vm.FilteredServers, Is.EqualTo(new[] { tokyo }));
            Assert.That(vm.SelectedServer, Is.SameAs(tokyo));
            Assert.That(vm.ShowEmptyServersSearch, Is.False);
            Assert.That(vm.CanConfirm, Is.True);
        });

        vm.SearchText = "NoSuchNode";
        Assert.Multiple(() =>
        {
            Assert.That(vm.FilteredAreas, Is.Empty);
            Assert.That(vm.SelectedArea, Is.Null);
            Assert.That(vm.FilteredServers, Is.Empty);
            Assert.That(vm.SelectedServer, Is.Null);
            Assert.That(vm.ShowServersPane, Is.False);
            Assert.That(vm.ShowEmptyServersSearch, Is.False);
            Assert.That(vm.CanConfirm, Is.False);
        });

        vm.ClearSearchCommand.Execute(null);
        Assert.That(vm.SelectedArea, Is.SameAs(europe));
        Assert.That(vm.SelectedServer, Is.SameAs(berlin));
        Assert.That(vm.CanConfirm, Is.True);
        var changed = new List<string?>();
        vm.PropertyChanged += (_, args) => changed.Add(args.PropertyName);
        vm.SelectedArea = automatic;
        Assert.Multiple(() =>
        {
            Assert.That(changed, Does.Contain(nameof(vm.ShowServersPane)));
            Assert.That(vm.ShowServersPane, Is.False);
            Assert.That(vm.ShowNoServersHint, Is.True);
            Assert.That(vm.ShowEmptyServersSearch, Is.False);
            Assert.That(vm.SelectedServer, Is.Null);
            Assert.That(vm.CanConfirm, Is.True);
        });
        vm.CancelCommand.Execute(null);
        Assert.That(app.SelectedServer?.Name, Is.EqualTo("Old Berlin"));
        Assert.That(closeResult, Is.False);

        vm.SaveOnlyCommand.Execute(null);
        Assert.Multiple(() =>
        {
            Assert.That(vm.ResultAction, Is.EqualTo(GameInfoDialogAction.SaveOnly));
            Assert.That(app.SelectedArea, Is.SameAs(automatic));
            Assert.That(app.SelectedServer, Is.Null);
            Assert.That(closeResult, Is.True);
        });

        vm.SelectedArea = asia;
        vm.ImmediatelyAccelerate();
        Assert.Multiple(() =>
        {
            Assert.That(vm.ResultAction, Is.EqualTo(GameInfoDialogAction.SaveAndAccelerate));
            Assert.That(app.SelectedArea, Is.SameAs(asia));
            Assert.That(app.SelectedServer, Is.SameAs(tokyo));
        });

        vm.SelectedArea = europe;
        vm.ApplySelectionToGame();
        Assert.That(app.SelectedArea, Is.SameAs(europe));
        Assert.That(app.SelectedServer, Is.SameAs(paris));
    }

    [Test]
    public void RegionPickerHidesNodesAndAllowsSelectionWhenNoRegionHasNodes()
    {
        var europe = new XunYouGameArea { Id = 1, Name = "Europe" };
        var asia = new XunYouGameArea { Id = 2, Name = "Asia", Servers = [] };
        var app = new XunYouGameViewModel { GameInfo = new() { Areas = [europe, asia] } };
        using var vm = new GameInfoPageViewModel(app);

        Assert.Multiple(() =>
        {
            Assert.That(vm.SelectedArea, Is.SameAs(europe));
            Assert.That(vm.ShowServersPane, Is.False);
            Assert.That(vm.ShowNoServersHint, Is.True);
            Assert.That(vm.CanConfirm, Is.True);
        });

        vm.SearchText = "Asia";
        Assert.Multiple(() =>
        {
            Assert.That(vm.SelectedArea, Is.SameAs(asia));
            Assert.That(vm.SelectedServer, Is.Null);
            Assert.That(vm.ShowServersPane, Is.False);
            Assert.That(vm.ShowNoServersHint, Is.True);
            Assert.That(vm.ShowEmptyServersSearch, Is.False);
            Assert.That(vm.CanConfirm, Is.True);
        });
    }

    [Test]
    public void RegionPickerDefaultsToFirstAreaAndNodeWhenSavedAreaIsUnavailable()
    {
        var first = new XunYouGameArea { Id = 1, Name = "First", Servers = [new() { Id = 12, Name = "Node" }] };
        var app = new XunYouGameViewModel { GameInfo = new() { Areas = [first] }, SelectedArea = new() { Id = 99 } };
        using var vm = new GameInfoPageViewModel(app, allowSaveOnly: false) { Close = _ => { } };

        Assert.That(vm.SelectedArea, Is.SameAs(first));
        Assert.That(vm.SelectedServer, Is.SameAs(first.Servers[0]));
        vm.SaveOnlyCommand.Execute(null);
        Assert.That(vm.ResultAction, Is.EqualTo(GameInfoDialogAction.Cancel));
        Assert.That(app.SelectedArea.Id, Is.EqualTo(99));
    }

    [TestCase(-1, "00:00:00")]
    [TestCase(3661, "01:01:01")]
    [TestCase(90061, "25:01:01")]
    public void AccelerationDurationClampsNegativeTimeAndKeepsTotalHours(int seconds, string expected)
    {
        Assert.That(GameAcceleratorService.FormatAccelerationDuration(TimeSpan.FromSeconds(seconds)), Is.EqualTo(expected));
    }

    [Test]
    public void LastAccelerateTimeComparerSortsConnectingActiveThenDescendingHistory()
    {
        var now = DateTimeOffset.UtcNow;
        var idle = new XunYouGameViewModel(Game(1, "Idle"));
        var old = new XunYouGameViewModel(Game(2, "Old")) { LastAccelerateTime = now.AddDays(-1) };
        var recent = new XunYouGameViewModel(Game(3, "Recent")) { LastAccelerateTime = now };
        var accelerated = new XunYouGameViewModel(Game(4, "Accelerated")) { IsAccelerated = true };
        var connecting = new XunYouGameViewModel(Game(5, "Connecting")) { IsAccelerating = true };
        var laterConnecting = new XunYouGameViewModel(Game(6, "Connecting later"))
        {
            IsAccelerating = true,
            LastAccelerateTime = now,
        };
        var comparer = new LastAccelerateTimeComparer();

        Assert.Multiple(() =>
        {
            Assert.That(new[] { idle, recent, connecting, old, accelerated, laterConnecting }.Order(comparer),
                Is.EqualTo(new[] { laterConnecting, connecting, accelerated, recent, old, idle }));
            Assert.That(comparer.Compare(connecting, connecting), Is.Zero);
            Assert.That(comparer.Compare(connecting, laterConnecting), Is.GreaterThan(0));
        });
    }

    static XunYouGame Game(int id, string name) => new() { Id = id, Name = name };
}
