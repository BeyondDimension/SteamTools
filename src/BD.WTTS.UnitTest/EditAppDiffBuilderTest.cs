using BD.SteamClient.Models;
using BD.WTTS.Client.Resources;
using BD.WTTS.UI.ViewModels;

namespace BD.WTTS.UnitTest;

[TestFixture]
public sealed class EditAppDiffBuilderTest
{
    [Test]
    public void CapturesAllBasicFieldChangesAndRestoresBaselineOnUndo()
    {
        var app = new SteamApp(42)
        {
            Name = "Original game",
            SortAs = "Sort original",
            Developer = "Original studio",
            Publisher = "Original publisher",
        };
        app.ApplyAppInfoEdit(new()
        {
            Name = "Renamed game",
            SortAs = "Sort renamed",
            Developer = "New studio",
            Publisher = string.Empty,
        });

        var diff = EditAppDiffBuilder.Build(app);

        Assert.That(diff.Basic, Is.EqualTo(new[]
        {
            new BasicEditChange(EditAppField.Name, "Original game", "Renamed game"),
            new BasicEditChange(EditAppField.SortAs, "Sort original", "Sort renamed"),
            new BasicEditChange(EditAppField.Developer, "Original studio", "New studio"),
            new BasicEditChange(EditAppField.Publisher, "Original publisher", string.Empty),
        }));
        Assert.That(new BasicEditRowViewModel(diff.Basic[3]).NewValue, Is.EqualTo(Strings.L10nGames_EditEmptyValue));
        Assert.That(diff.Launch, Is.Empty);

        app.ApplyAppInfoEdit(new());
        Assert.That(EditAppDiffBuilder.Build(app).Basic, Is.Empty);
    }

    [Test]
    public void EmptyAndMissingBasicValuesAreEquivalent()
    {
        var diff = EditAppDiffBuilder.Build(new(), new() { Name = string.Empty, Publisher = "First publisher" });

        Assert.That(diff.Basic, Is.EqualTo(new[] { new BasicEditChange(EditAppField.Publisher, string.Empty, "First publisher") }));
        Assert.That(new BasicEditRowViewModel(diff.Basic[0]).OriginalValue, Is.EqualTo(Strings.L10nGames_EditEmptyValue));
        Assert.That(diff.Launch, Is.Empty);
    }

    [Test]
    public void ClassifiesAddedModifiedRemovedAndUnchangedLaunchOptions()
    {
        var unchanged = Launch("Play", "play.exe");
        var modified = Launch("Editor", "editor.exe", "--legacy");
        var removed = Launch("Old tool", "old.exe");
        var added = Launch("New tool", "new.exe");
        var replacement = modified with { Arguments = "--updated", WorkingDir = "tools", Platform = "linux" };

        var diff = EditAppDiffBuilder.Build(
            new() { LaunchItems = [unchanged, modified, removed] },
            new() { LaunchItems = [added, unchanged, replacement] });

        Assert.That(diff.Launch, Is.EqualTo(new[]
        {
            new LaunchEditChange(LaunchEditStatus.Added, null, added, null, 0),
            new LaunchEditChange(LaunchEditStatus.Unchanged, unchanged, unchanged, 0, 1),
            new LaunchEditChange(LaunchEditStatus.Modified, modified, replacement, 1, 2),
            new LaunchEditChange(LaunchEditStatus.Removed, removed, null, 2, null),
        }));
        var row = new LaunchEditRowViewModel(diff.Launch[2]);
        Assert.That(row.CommandDetails, Does.Contain("--legacy").And.Contain("--updated").And.Contain("tools").And.Contain("linux"));
    }

    [Test]
    public void KeepsTheExactDuplicateBeforeMatchingAnEditAndTracksRelativeReordering()
    {
        var first = Launch("Play", "game.exe", "--first");
        var second = Launch("Play", "game.exe", "--second");
        var third = Launch("Tool", "tool.exe");
        var edited = first with { Arguments = "--edited" };

        var diff = EditAppDiffBuilder.Build(
            new() { LaunchItems = [first, second, third] },
            new() { LaunchItems = [second, edited, third] });

        Assert.That(diff.Launch, Is.EqualTo(new[]
        {
            new LaunchEditChange(LaunchEditStatus.Modified, second, second, 1, 0),
            new LaunchEditChange(LaunchEditStatus.Modified, first, edited, 0, 1),
            new LaunchEditChange(LaunchEditStatus.Unchanged, third, third, 2, 2),
        }));
    }

    [Test]
    public void IdenticalLaunchListsHaveNoLaunchBranch()
    {
        var option = Launch("Play", "game.exe");
        var diff = EditAppDiffBuilder.Build(new() { LaunchItems = [option] }, new() { LaunchItems = [option] });

        Assert.That(diff.Launch, Is.Empty);
    }

    [Test]
    public void SearchMatchesDisplayNamesAppIdsAndBeforeOrAfterFieldText()
    {
        var items = CreateEditedGames();

        Assert.That(SelectIds(items, "  ALpHa "), Is.EqualTo(new[] { 20u }));
        Assert.That(SelectIds(items, "10"), Is.EqualTo(new[] { 10u }));
        Assert.That(SelectIds(items, "Quiet Studio"), Is.EqualTo(new[] { 20u }));
        Assert.That(SelectIds(items, Strings.Developer), Is.EqualTo(new[] { 30u, 20u }));
        Assert.That(SelectIds(items, "--older"), Is.EqualTo(new[] { 10u }));
        Assert.That(SelectIds(items, "--current"), Is.EqualTo(new[] { 10u }));
        Assert.That(SelectIds(items, "only-unchanged-on-launch"), Is.Empty);
        Assert.That(SelectIds(items, "no matches"), Is.Empty);
    }

    [Test]
    public void CombinesSearchAndFilterAndSortsWithDeterministicTies()
    {
        var items = CreateEditedGames();

        Assert.That(SelectIds(items), Is.EqualTo(new[] { 30u, 10u, 20u }));
        Assert.That(SelectIds(items, sort: EditAppSort.Name), Is.EqualTo(new[] { 20u, 30u, 10u }));
        Assert.That(SelectIds(items, sort: EditAppSort.AppId), Is.EqualTo(new[] { 10u, 20u, 30u }));
        Assert.That(SelectIds(items, filter: EditAppFilter.Basic), Is.EqualTo(new[] { 30u, 20u }));
        Assert.That(SelectIds(items, filter: EditAppFilter.Launch), Is.EqualTo(new[] { 10u }));
        Assert.That(SelectIds(items, "alpha", EditAppFilter.Launch), Is.Empty);
        Assert.That(SelectIds(items, "--current", EditAppFilter.Launch), Is.EqualTo(new[] { 10u }));
    }

    static SteamLaunchEdit Launch(string label, string executable, string? arguments = null) =>
        new(label, executable, arguments, null, "windows");

    static EditAppTreeItemViewModel[] CreateEditedGames()
    {
        var launch = Launch("Play", "game.exe", "--older");
        var unchanged = Launch("Tool", "tool.exe", "only-unchanged-on-launch");
        return
        [
            Game(30, new() { Name = "Beta" }, new() { Developer = "Example Developer", Publisher = "Example Publisher" }),
            Game(20, new() { Name = "Alpha", Developer = "Quiet Studio" }, new() { Developer = "New Studio" }),
            Game(10, new() { Name = "Zulu", LaunchItems = [launch, unchanged] },
                new() { LaunchItems = [launch with { Arguments = "--current" }, unchanged] }),
        ];
    }

    static EditAppTreeItemViewModel Game(uint id, SteamAppEdit original, SteamAppEdit edits)
    {
        var app = new SteamApp(id);
        original.ApplyTo(app);
        app.ApplyAppInfoEdit(edits);
        return new(app, EditAppDiffBuilder.Build(app));
    }

    static IEnumerable<uint> SelectIds(EditAppTreeItemViewModel[] games, string? search = null,
        EditAppFilter filter = EditAppFilter.All, EditAppSort sort = EditAppSort.ChangeCount) =>
        EditAppListQuery.SelectVisible(games, search, filter, sort).Select(game => game.AppId);
}
