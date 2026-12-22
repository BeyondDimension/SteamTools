using System.Runtime.CompilerServices;
using BD.SteamClient.Models;
using BD.WTTS.Enums;

namespace BD.WTTS.UI.ViewModels;

public sealed record SteamAppLocalizedNameItem(
    string LanguageKey,
    string LanguageLabel,
    string Name,
    bool IsCurrentLanguage);

public static class GameListDisplayHelper
{
    public static GridLayoutType LayoutIndexToType(int layoutIndex) => layoutIndex switch
    {
        0 => GridLayoutType.List,
        1 => GridLayoutType.CompactGrid,
        _ => GridLayoutType.Grid,
    };

    public static int LayoutTypeToIndex(GridLayoutType layoutType) => layoutType switch
    {
        GridLayoutType.List => 0,
        GridLayoutType.CompactGrid => 1,
        _ => 2,
    };

    // Typed comparisons avoid boxing two numeric keys on every comparison.
    static readonly InventoryComparer[] SortComparers = [new(0), new(1), new(2), new(3)];

    public static IComparer<SteamApp> CreateSortComparer(int sortIndex) =>
        SortComparers[(uint)sortIndex < (uint)SortComparers.Length ? sortIndex : 0];

    // Resolve the localized name once per row instead of twice per comparison. Keep these
    // references only for the duration of a bulk sort, including when a comparer throws.
    internal static void SortInventory(List<SteamApp> apps, IComparer<SteamApp> comparer)
    {
        if (apps.Count < 1024 || comparer == SortComparers[1] || comparer is not InventoryComparer byTitle)
        {
            apps.Sort(comparer);
            return;
        }

        var buffer = System.Buffers.ArrayPool<NamedApp>.Shared.Rent(apps.Count);
        try
        {
            for (var i = 0; i < apps.Count; i++)
                buffer[i] = new NamedApp(apps[i], apps[i].DisplayName);
            Array.Sort(buffer, 0, apps.Count, byTitle);
            for (var i = 0; i < apps.Count; i++)
                apps[i] = buffer[i].App;
        }
        finally
        {
            System.Buffers.ArrayPool<NamedApp>.Shared.Return(buffer, clearArray: true);
        }
    }

    readonly record struct NamedApp(SteamApp App, string Title);

    sealed class InventoryComparer(int mode) : IComparer<SteamApp>, IComparer<NamedApp>
    {
        public int Compare(SteamApp? x, SteamApp? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x == null) return -1;
            if (y == null) return 1;
            return mode == 1 ? x.AppId.CompareTo(y.AppId) : Compare(x, y, null, null);
        }

        public int Compare(NamedApp x, NamedApp y) => Compare(x.App, y.App, x.Title, y.Title);

        int Compare(SteamApp x, SteamApp y, string? left, string? right)
        {
            int result = mode switch
            {
                2 => y.SizeOnDisk.CompareTo(x.SizeOnDisk),
                3 => y.LastUpdated.CompareTo(x.LastUpdated),
                _ => 0,
            };
            if (result == 0)
                result = string.Compare(left ?? x.DisplayName, right ?? y.DisplayName, StringComparison.CurrentCulture);
            if (result == 0 && mode == 0)
                result = y.SizeOnDisk.CompareTo(x.SizeOnDisk);

            // Duplicate titles are common. Binary insertion and a full sort must agree.
            return result == 0 ? x.AppId.CompareTo(y.AppId) : result;
        }
    }

    public static string FormatOSList(string? osList)
    {
        if (string.IsNullOrWhiteSpace(osList))
            return string.Empty;

        var parts = osList.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var formatted = parts.Select(static p => p.ToLowerInvariant() switch
        {
            "windows" => "Windows",
            "linux" => "Linux",
            "macos" or "mac" => "macOS",
            _ => p,
        }).Distinct(StringComparer.OrdinalIgnoreCase);

        return string.Join(" / ", formatted);
    }

    // One predicate is consumed by one serialized inventory filter. Its scratch space is
    // proportional to the characters and title lengths in a query, not to the number of games.
    internal static Func<SteamApp, bool> CreateSearchPredicate(string? rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
            return static _ => true;

        var text = rawText.Trim();
        bool canMatchId = CanMatchId(text);
#if WINDOWS || LINUX
        // TinyPinyin never generates digits. Literal title matching still includes numbers.
        Func<string, string, bool>? pinyin = canMatchId ? null : new PinyinBuffer(text).Matches;
#else
        Func<string, string, bool> pinyin = static (title, query) => MatchesPinyin(title, query, Pinyin.GetPinyinArray(title));
#endif
        // Digits and unified Han characters are caseless. Use literal matching
        // even in titles containing other scripts (Latin queries still ignore case).
        var comparison = canMatchId || !text.AsSpan().ContainsAnyExceptInRange('\u4e00', '\u9fff')
            ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return app => MatchesSearchCore(app, text, canMatchId, pinyin, comparison);
    }

#if WINDOWS || LINUX
    // Desktop TinyPinyin transliterates each UTF-16 character independently.
    // Keep other platforms' phrase-aware conversion intact.
    sealed class PinyinBuffer(string text)
    {
        readonly string[][] characters = new string[256][];
        readonly ulong[]? letterPositions = BuildLetterPositions(text);
        readonly char prefix = char.IsAsciiLetter(text[0]) ? char.ToUpperInvariant(text[0]) : '\0';
        bool? canMatchInitials;
        string[][]? buffers;
        string[]? longTitle;
        char[]? longInitials;

        internal bool Matches(string title, string query)
        {
            if (letterPositions != null)
                return MatchesLetters(title, query, letterPositions);
            if (title.Length > 4096 && query.Length > 4096)
                return MatchesPinyin(title, query, Pinyin.GetPinyinArray(title));

            bool initials = canMatchInitials ??= CanMatchInitials(query);
            if (!initials && query[0] is >= '\u4e00' and <= '\u9fff' && query[0] != title[0])
                return false;

            // Each syllable consumes at least one input character. Keep one more for
            // SearchCompare's distinction between a separator and a trailing separator.
            if (prefix == default || GetSyllable(title[0]) is { Length: > 0 } first && char.ToUpperInvariant(first[0]) == prefix)
            {
                var parts = GetParts(Math.Min(title.Length, query.Length + 1));
                for (int i = 0; i < parts.Length; i++)
                    parts[i] = GetSyllable(title[i]);
                if (Pinyin.SearchCompare(query, title, parts))
                    return true;
            }

            if (!initials || query.Length > title.Length)
                return false;

            Span<char> buffer = title.Length <= 256
                ? stackalloc char[title.Length]
                : longInitials ??= new char[Math.Max(4096, query.Length * 2)];
            int count = 0;
            foreach (var c in title)
            {
                if (count == buffer.Length)
                {
                    if (((ReadOnlySpan<char>)buffer).Contains(query.AsSpan(), StringComparison.OrdinalIgnoreCase))
                        return true;
                    // Keep every possible start of a match that straddles two chunks.
                    count = query.Length - 1;
                    buffer[^count..].CopyTo(buffer);
                }
                if (GetSyllable(c) is { Length: > 0 } syllable)
                    buffer[count++] = syllable[0];
            }
            return ((ReadOnlySpan<char>)buffer[..count]).Contains(query.AsSpan(), StringComparison.OrdinalIgnoreCase);
        }

        // A transliterated Han character cannot appear literally in the initials.
        // TinyPinyin emits Latin initials or preserves the original character.
        bool CanMatchInitials(string query)
        {
            foreach (var c in query)
                if (c is >= '\u4e00' and <= '\u9fff' && GetSyllable(c) is { Length: > 0 } syllable && char.IsAsciiLetter(syllable[0]))
                    return false;
            return true;
        }

        // A 64-bit Shift-And matcher can test every start position of a short initials
        // query in one pass. A bit is set at each position where that letter occurs.
        static ulong[]? BuildLetterPositions(string query)
        {
            if (query.Length > 64)
                return null;
            foreach (var c in query)
                if (!char.IsAsciiLetter(c))
                    return null;
            var positions = new ulong[26];
            for (int i = 0; i < query.Length; i++)
                positions[(query[i] | 0x20) - 'a'] |= 1UL << i;
            return positions;
        }

        bool MatchesLetters(string title, ReadOnlySpan<char> query, ulong[] positions)
        {
            ulong matched = 0, last = 1UL << (query.Length - 1);
            int spelling = 0;
            foreach (var c in title)
            {
                var part = GetSyllable(c);
                if (part.Length == 0)
                {
                    spelling = -1;
                    continue;
                }

                // Initials can match anywhere. Full spelling always starts at the
                // first syllable. Stop decoding as soon as either one succeeds.
                int letter = (part[0] | 0x20) - 'a';
                matched = letter is >= 0 and < 26 ? ((matched << 1) | 1) & positions[letter] : 0;
                if ((matched & last) != 0)
                    return true;
                if (spelling < 0)
                    continue;
                if (letter != ((query[spelling] | 0x20) - 'a'))
                {
                    spelling = -1;
                    continue;
                }
                var length = Math.Min(part.Length, query.Length - spelling);
                if (length > 1 && !System.Text.Ascii.EqualsIgnoreCase(part.AsSpan(1, length - 1), query.Slice(spelling + 1, length - 1)))
                    spelling = -1;
                else if ((spelling += length) == query.Length)
                    return true;
            }
            // Preserve SearchCompare's acceptance of a prefix when the title ends first.
            return spelling >= 0;
        }

        string[] GetParts(int length)
        {
            buffers ??= new string[129][];
            if (length < buffers.Length)
                return buffers[length] ??= new string[length];
            if (longTitle?.Length != length)
                longTitle = new string[length];
            return longTitle;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        string GetSyllable(char c)
        {
            var page = characters[c >> 8] ??= new string[256];
            return page[c & 255] ??= Pinyin.GetPinyinArray(c.ToString())[0];
        }
    }
#endif

    public static bool MatchesSearch(
        SteamApp? app,
        string? rawText,
        ConditionalWeakTable<string, string[]> pinyinCache,
        Func<string, string[]>? pinyinProvider = null)
    {
        if (app == null)
            return false;
        if (string.IsNullOrWhiteSpace(rawText))
            return true;

        var text = rawText.Trim();
        return MatchesSearchCore(app, text, CanMatchId(text),
            (title, query) => MatchesPinyin(title, query, GetCachedPinyin(title)));

        string[] GetCachedPinyin(string title) => pinyinProvider == null
            ? pinyinCache.GetValue(title, static value => Pinyin.GetPinyinArray(value))
            : pinyinCache.GetValue(title, value => pinyinProvider(value));
    }

    static bool CanMatchId(string text) => text.Length <= 10 && !text.AsSpan().ContainsAnyExceptInRange('0', '9');

    static bool MatchesSearchCore(SteamApp app, string text, bool canMatchId, Func<string, string, bool>? pinyin,
        StringComparison comparison = StringComparison.OrdinalIgnoreCase)
    {
        if (canMatchId)
        {
            Span<char> appId = stackalloc char[10];
            if (app.AppId.TryFormat(appId, out var length) && appId[..length].IndexOf(text.AsSpan()) >= 0)
                return true;
        }

        // DisplayName selects the name, a translation or the decimal app ID.
        // Each is already searched, so avoid per-row culture and fallback resolution.
        var name = app.Name;
        if (!string.IsNullOrEmpty(name) && MatchesName(name, text, pinyin, comparison))
            return true;

        var baseName = app.BaseName;
        if (!string.IsNullOrEmpty(baseName) && baseName != name && MatchesName(baseName, text, pinyin, comparison))
            return true;

        if (app.LocalizedNames is SteamAppLocalizedNames compact)
        {
            foreach (var title in compact.SearchTitles)
                if (MatchesTranslation(title))
                    return true;
        }
        else if (app.LocalizedNames is { Count: > 0 } translations)
        {
            foreach (var title in translations.Values)
                if (MatchesTranslation(title))
                    return true;
        }
        return false;

        bool MatchesTranslation(string title) =>
            !string.IsNullOrEmpty(title) && title != name && title != baseName &&
            MatchesName(title, text, pinyin, comparison);
    }

    static bool MatchesName(string candidate, string query, Func<string, string, bool>? pinyin, StringComparison comparison)
    {
        if (candidate.Contains(query, comparison))
            return true;
        if (pinyin == null || System.Text.Ascii.IsValid(candidate))
            return false;

        try
        {
            return pinyin(candidate, query);
        }
        catch
        {
            return false;
        }
    }

    static bool MatchesPinyin(string title, string query, string[] parts) =>
        parts.Length > 0 && (MatchesPinyinInitials(parts, query) || Pinyin.SearchCompare(query, title, parts));

    static bool MatchesPinyinInitials(string[] pinyinArray, string query)
    {
        if (query.Length > pinyinArray.Length)
            return false;

        Span<char> initials = pinyinArray.Length <= 512
            ? stackalloc char[pinyinArray.Length]
            : new char[pinyinArray.Length];
        var count = 0;
        foreach (var syllable in pinyinArray)
        {
            if (!string.IsNullOrEmpty(syllable))
                initials[count++] = syllable[0];
        }

        return ((ReadOnlySpan<char>)initials[..count]).Contains(query.AsSpan(), StringComparison.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<SteamAppLocalizedNameItem> BuildLocalizedNameItems(
        SteamApp app,
        string? currentSteamLanguage,
        string defaultLabel)
    {
        var items = new List<SteamAppLocalizedNameItem>();
        var currentLang = string.IsNullOrWhiteSpace(currentSteamLanguage)
            ? SteamApp.ResolveSteamLanguage(System.Globalization.CultureInfo.CurrentUICulture)
            : currentSteamLanguage;

        if (app.LocalizedNames is { Count: > 0 } localizedNames)
        {
            foreach (var (key, value) in localizedNames)
            {
                if (string.IsNullOrWhiteSpace(value))
                    continue;

                var isCurrent = IsMatchingSteamLanguage(key, currentLang);
                items.Add(new SteamAppLocalizedNameItem(
                    key,
                    FormatSteamLanguageLabel(key),
                    value,
                    isCurrent));
            }
        }

        var defaultName = !string.IsNullOrWhiteSpace(app.BaseName) ? app.BaseName : app.Name;
        if (!string.IsNullOrWhiteSpace(defaultName)
            && !items.Any(x => string.Equals(x.Name, defaultName, StringComparison.Ordinal)))
        {
            items.Insert(0, new SteamAppLocalizedNameItem(
                "default",
                defaultLabel,
                defaultName,
                !items.Any(static x => x.IsCurrentLanguage)));
        }

        return items
            .OrderByDescending(static x => x.IsCurrentLanguage)
            .ThenBy(static x => GetLanguageSortRank(x.LanguageKey))
            .ThenBy(static x => x.LanguageLabel, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    static bool IsMatchingSteamLanguage(string key, string currentLang)
    {
        if (string.Equals(key, currentLang, StringComparison.OrdinalIgnoreCase))
            return true;

        return (key.ToLowerInvariant(), currentLang.ToLowerInvariant()) switch
        {
            ("sc_schinese", "schinese") or ("schinese", "sc_schinese") => true,
            ("latam", "spanish") or ("spanish", "latam") => true,
            ("brazilian", "portuguese") or ("portuguese", "brazilian") => true,
            _ => false,
        };
    }

    static int GetLanguageSortRank(string languageKey) => languageKey.ToLowerInvariant() switch
    {
        "default" => 0,
        "english" => 1,
        "schinese" => 2,
        "sc_schinese" => 3,
        "tchinese" => 4,
        "japanese" => 5,
        "koreana" => 6,
        "russian" => 7,
        "spanish" => 8,
        "latam" => 9,
        "french" => 10,
        "german" => 11,
        "italian" => 12,
        "portuguese" => 13,
        "brazilian" => 14,
        _ => 50,
    };

    public static string FormatSteamLanguageLabel(string languageKey) => languageKey.ToLowerInvariant() switch
    {
        "schinese" => "简体中文 (schinese)",
        "sc_schinese" => "简体中文 - 蒸汽平台 (sc_schinese)",
        "tchinese" => "繁體中文 (tchinese)",
        "english" => "English (english)",
        "japanese" => "日本語 (japanese)",
        "koreana" => "한국어 (koreana)",
        "russian" => "Русский (russian)",
        "spanish" => "Español (spanish)",
        "latam" => "Español - Latinoamérica (latam)",
        "italian" => "Italiano (italian)",
        "german" => "Deutsch (german)",
        "french" => "Français (french)",
        "portuguese" => "Português (portuguese)",
        "brazilian" => "Português - Brasil (brazilian)",
        "polish" => "Polski (polish)",
        "turkish" => "Türkçe (turkish)",
        "ukrainian" => "Українська (ukrainian)",
        "thai" => "ไทย (thai)",
        "vietnamese" => "Tiếng Việt (vietnamese)",
        "dutch" => "Nederlands (dutch)",
        "swedish" => "Svenska (swedish)",
        "danish" => "Dansk (danish)",
        "finnish" => "Suomi (finnish)",
        "norwegian" => "Norsk (norwegian)",
        "czech" => "Čeština (czech)",
        "hungarian" => "Magyar (hungarian)",
        "romanian" => "Română (romanian)",
        "bulgarian" => "Български (bulgarian)",
        "greek" => "Ελληνικά (greek)",
        "indonesian" => "Bahasa Indonesia (indonesian)",
        "arabic" => "العربية (arabic)",
        _ => languageKey,
    };
}
