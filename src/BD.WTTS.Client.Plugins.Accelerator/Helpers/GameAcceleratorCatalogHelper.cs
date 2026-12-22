namespace BD.WTTS.Helpers;

public static class GameAcceleratorCatalogHelper
{
    public sealed record CatalogEntry(XunYouGame Game, int? HotOrder)
    {
        public bool IsHot => HotOrder.HasValue;
    }

    public static bool MatchesQuery(string? name, string? query, IDictionary<string, string[]>? pinyinCache = null)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;
        if (string.IsNullOrWhiteSpace(query))
            return true;

        var text = query.Trim();
        if (name.Contains(text, StringComparison.OrdinalIgnoreCase))
            return true;
        if (name.All(char.IsAscii))
            return false;

        string[] syllables;
        try
        {
            if (pinyinCache == null)
                syllables = Pinyin.GetPinyinArray(name);
            else
                lock (pinyinCache)
                    syllables = Pinyin.GetPinyin(name, pinyinCache);
        }
        catch (Exception ex)
        {
            Log.Debug(nameof(GameAcceleratorCatalogHelper), ex, "Could not get game name pinyin.");
            return false;
        }

        if (Pinyin.SearchCompare(text, name, syllables))
            return true;

        var initials = string.Concat(syllables.Where(static syllable => syllable.Length != 0)
            .Select(static syllable => syllable[0]));
        return initials.Contains(text, StringComparison.OrdinalIgnoreCase)
            || string.Concat(syllables).Contains(text, StringComparison.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<CatalogEntry> BuildCatalogEntries(
        IEnumerable<XunYouGame>? allGames,
        IEnumerable<XunYouGame>? hotGames)
    {
        var hot = Enumerable.DistinctBy(hotGames ?? [], static game => game.Id).ToArray();
        var hotOrder = hot.Select((game, index) => (game.Id, index)).ToDictionary(static item => item.Id, static item => item.index);

        return Enumerable.DistinctBy((allGames ?? []).Concat(hot), static game => game.Id)
            .Select(game => new CatalogEntry(
                game,
                hotOrder.TryGetValue(game.Id, out var hotIndex) ? hotIndex : null))
            .ToArray();
    }

    internal static IEnumerable<CatalogEntry> SelectCategory(IEnumerable<CatalogEntry> entries, int category)
        => category == 0 ? entries.Where(static entry => entry.IsHot).OrderBy(static entry => entry.HotOrder) : entries;

    public static IReadOnlyList<CatalogEntry> FilterCatalogEntries(
        IEnumerable<CatalogEntry> entries, int category, bool hideAdded, IReadOnlySet<int> addedIds,
        string? searchText, IDictionary<string, string[]>? pinyinCache = null, CancellationToken cancellationToken = default)
    {
        var result = new List<CatalogEntry>();
        foreach (var entry in SelectCategory(entries, category))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if ((!hideAdded || !addedIds.Contains(entry.Game.Id)) && MatchesQuery(entry.Game.Name, searchText, pinyinCache))
                result.Add(entry);
        }
        return result;
    }

    public static IEnumerable<XunYouGameViewModel> FilterMyGames(
        IEnumerable<XunYouGameViewModel> games, int filter, string? searchText, IDictionary<string, string[]>? pinyinCache = null)
        => games.Where(game => MatchesMyGame(game, filter, searchText, pinyinCache));

    internal static bool IsRecent(XunYouGameViewModel game) => game.IsActive || game.LastAccelerateTime.HasValue;

    internal static bool MatchesMyGame(XunYouGameViewModel game, int filter, string? searchText, IDictionary<string, string[]>? pinyinCache)
        => (filter != 1 || IsRecent(game)) && MatchesQuery(game.Name, searchText, pinyinCache);
}
