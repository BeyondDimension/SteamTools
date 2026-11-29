using System.Runtime.CompilerServices;
using BD.SteamClient.Models;
using BD.WTTS.Enums;
using DynamicData.Binding;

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

    public static IComparer<SteamApp> CreateSortComparer(int sortIndex) => sortIndex switch
    {
        1 => SortExpressionComparer<SteamApp>.Ascending(static x => x.AppId),
        2 => SortExpressionComparer<SteamApp>.Descending(static x => x.SizeOnDisk)
            .ThenByAscending(static x => x.DisplayName),
        3 => SortExpressionComparer<SteamApp>.Descending(static x => x.LastUpdated)
            .ThenByAscending(static x => x.DisplayName),
        _ => SortExpressionComparer<SteamApp>.Ascending(static x => x.DisplayName)
            .ThenByDescending(static x => x.SizeOnDisk),
    };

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

        // App IDs have at most ten decimal digits; avoid temporary strings during search.
        Span<char> appId = stackalloc char[10];
        if (app.AppId.TryFormat(appId, out var length) &&
            ((ReadOnlySpan<char>)appId[..length]).Contains(text.AsSpan(), StringComparison.OrdinalIgnoreCase))
            return true;

        var displayName = app.DisplayName;
        if (MatchesName(displayName, text, pinyinCache, pinyinProvider))
            return true;

        if (!string.IsNullOrEmpty(app.Name)
            && !string.Equals(app.Name, displayName, StringComparison.Ordinal)
            && MatchesName(app.Name, text, pinyinCache, pinyinProvider))
            return true;

        if (!string.IsNullOrEmpty(app.BaseName)
            && !string.Equals(app.BaseName, displayName, StringComparison.Ordinal)
            && !string.Equals(app.BaseName, app.Name, StringComparison.Ordinal)
            && MatchesName(app.BaseName, text, pinyinCache, pinyinProvider))
            return true;

        if (app.LocalizedNames is { Count: > 0 } localizedNames)
        {
            foreach (var localizedName in localizedNames.Values)
            {
                if (string.IsNullOrEmpty(localizedName)
                    || string.Equals(localizedName, displayName, StringComparison.Ordinal)
                    || string.Equals(localizedName, app.Name, StringComparison.Ordinal)
                    || string.Equals(localizedName, app.BaseName, StringComparison.Ordinal))
                    continue;

                if (MatchesName(localizedName, text, pinyinCache, pinyinProvider))
                    return true;
            }
        }

        return false;
    }

    static bool MatchesName(
        string candidate,
        string query,
        ConditionalWeakTable<string, string[]> pinyinCache,
        Func<string, string[]>? pinyinProvider)
    {
        if (candidate.Contains(query, StringComparison.OrdinalIgnoreCase))
            return true;

        if (!ContainsNonAscii(candidate))
            return false;

        string[] pinyinArray;
        try
        {
            pinyinArray = pinyinProvider != null
                ? pinyinCache.GetValue(candidate, value => pinyinProvider(value))
                : pinyinCache.GetValue(candidate, static value => Pinyin.GetPinyinArray(value));
        }
        catch
        {
            return false;
        }
        if (pinyinArray.Length == 0)
            return false;

        if (MatchesPinyinInitials(pinyinArray, query))
            return true;

        return Pinyin.SearchCompare(query, candidate, pinyinArray);
    }

    static bool MatchesPinyinInitials(string[] pinyinArray, string query)
    {
        if (query.Length > pinyinArray.Length)
            return false;

        Span<char> initials = pinyinArray.Length <= 128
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

    static bool ContainsNonAscii(string value)
    {
        foreach (var c in value)
        {
            if (c > 0x7F)
                return true;
        }
        return false;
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
