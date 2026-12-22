// <copyright file="SteamAppLocalizedNames.cs" company="江苏蒸汽凡星科技有限公司">
// Copyright (c) 江苏蒸汽凡星科技有限公司. All rights reserved.
// </copyright>

#if (WINDOWS || MACCATALYST || MACOS || LINUX) && !(IOS || ANDROID)
namespace BD.SteamClient.Models;

using System.Collections;
using System.Diagnostics.CodeAnalysis;

/// <summary>
/// Read-only Steam translations. Games commonly have the same languages in the same order,
/// and several languages frequently use the game's original title.
/// </summary>
public abstract class SteamAppLocalizedNames : IReadOnlyDictionary<string, string>
{
    private readonly Layout layout;

    private SteamAppLocalizedNames(Layout layout) => this.layout = layout;

    /// <inheritdoc/>
    public int Count => this.layout.Languages.Length;

    /// <summary>Gets the stored titles for allocation-free inventory searches.</summary>
    public abstract ReadOnlySpan<string> SearchTitles { get; }

    /// <inheritdoc/>
    public IEnumerable<string> Keys
    {
        get
        {
            foreach (var key in this.layout.Languages)
            {
                yield return key;
            }
        }
    }

    /// <inheritdoc/>
    public IEnumerable<string> Values
    {
        get
        {
            for (int i = 0; i < this.Count; i++)
            {
                yield return this.GetTitle(i);
            }
        }
    }

    /// <inheritdoc/>
    public string this[string key] => this.TryGetValue(key, out var value) ? value : throw new KeyNotFoundException(key);

    /// <inheritdoc/>
    public bool ContainsKey(string key) => this.TryGetValue(key, out _);

    /// <inheritdoc/>
    public bool TryGetValue(string key, [MaybeNullWhen(false)] out string value)
    {
        ArgumentNullException.ThrowIfNull(key);
        for (int i = 0; i < this.Count; i++)
        {
            if (string.Equals(key, this.layout.Languages[i], StringComparison.OrdinalIgnoreCase))
            {
                value = this.GetTitle(i);
                return true;
            }
        }

        value = null;
        return false;
    }

    /// <inheritdoc/>
    public IEnumerator<KeyValuePair<string, string>> GetEnumerator()
    {
        for (int i = 0; i < this.Count; i++)
        {
            yield return new(this.layout.Languages[i], this.GetTitle(i));
        }
    }

    /// <inheritdoc/>
    IEnumerator IEnumerable.GetEnumerator() => this.GetEnumerator();

    /// <summary>Checks an incoming language at the same position in the previous record.</summary>
    /// <param name="index">Position in the new record.</param>
    /// <param name="key">Exact spelling of the incoming language.</param>
    /// <returns>The candidate title, or null on any layout change.</returns>
    internal string? GetCandidate(int index, string key) =>
        (uint)index < this.Count && this.layout.Languages[index] == key ? this.GetTitle(index) : null;

    /// <summary>Seeds the mutable scratch dictionary when a later title or language has changed.</summary>
    /// <param name="names">Scratch dictionary for the record being read.</param>
    /// <param name="count">Number of consecutive matching language and title pairs.</param>
    internal void CopyPrefixTo(Dictionary<string, string> names, int count)
    {
        for (int i = 0; i < count; i++)
        {
            names.Add(this.layout.Languages[i], this.GetTitle(i));
        }
    }

    private string GetTitle(int index)
    {
        var titles = this.SearchTitles;
        return titles[titles.Length == this.Count ? index : this.layout.TitleIndices[index]];
    }

    // Dictionary iteration order and the original spelling of each language key are
    // observable. Only an exact match may reuse the full immutable collection.
    private bool Matches(Dictionary<string, string> names)
    {
        if (this.Count != names.Count)
        {
            return false;
        }

        int i = 0;
        foreach (var pair in names)
        {
            if (this.layout.Languages[i] != pair.Key || this.GetTitle(i) != pair.Value)
            {
                return false;
            }

            i++;
        }

        return true;
    }

    /// <summary>Scoped to one inventory read. Never intern game or account data globally.</summary>
    public sealed class Builder
    {
        /// <summary>Limit the size of a linear lookup.</summary>
        internal const int MaxLanguages = 32;

        private const int LayoutsPerLength = 4;
        private readonly Layout?[] layouts = new Layout[(MaxLanguages + 1) * LayoutsPerLength];
        private readonly string[] unique = new string[MaxLanguages];

        /// <summary>Replace the parser's ordinary translation dictionary with an immutable copy.</summary>
        /// <param name="app">Newly read game, before publishing the batch.</param>
        public void Compact(SteamApp app)
        {
            if (app.LocalizedNames is not Dictionary<string, string> { Count: > 0 and <= MaxLanguages } names ||
                names.Comparer != StringComparer.OrdinalIgnoreCase)
            {
                return;
            }

            app.LocalizedNames = this.Copy(names, app.Name);
        }

        /// <summary>Copy the current row without retaining the parser's reusable dictionary.</summary>
        /// <param name="names">Nonempty translation dictionary with at most 32 languages.</param>
        /// <param name="name">Original name to share with identical translations.</param>
        /// <param name="previous">Optional immutable candidate for an exact match.</param>
        /// <returns>Independent titles with a shared language layout.</returns>
        internal SteamAppLocalizedNames Copy(Dictionary<string, string> names, string? name, SteamAppLocalizedNames? previous = null)
        {
            if (previous?.Matches(names) == true)
            {
                return previous;
            }

            Span<byte> indices = stackalloc byte[names.Count];
            int count = 0, index = 0;
            foreach (var title in names.Values)
            {
                var position = Array.IndexOf(this.unique, title, 0, count);
                if (position < 0)
                {
                    position = count++;
                    this.unique[position] = name == title ? name : title;
                }

                indices[index++] = (byte)position;
            }

            var layout = this.GetLayout(names, indices);
            if (!indices.SequenceEqual(layout.TitleIndices))
            {
                // A rare duplication pattern shares just the language keys. Its dense
                // vector costs less than retaining another layout and index per game.
                var dense = new string[names.Count];
                for (int i = 0; i < dense.Length; i++)
                {
                    dense[i] = this.unique[indices[i]];
                }

                return new LargeSet(layout, dense);
            }

            var values = this.unique.AsSpan(0, count);
            return count switch
            {
                <= 2 => new Pair(layout, values),
                <= 5 => new SmallSet(layout, values),
                _ => new LargeSet(layout, values.ToArray()),
            };
        }

        // Share only keys and the mapping to each game's own titles. The bounded
        // cache handles interleaved translation sets without interning user data.
        private Layout GetLayout(Dictionary<string, string> names, ReadOnlySpan<byte> indices)
        {
            int start = names.Count * LayoutsPerLength;
            for (int i = start; i < start + LayoutsPerLength && this.layouts[i] is { } layout; i++)
            {
                if (indices.SequenceEqual(layout.TitleIndices) && layout.HasKeys(names))
                {
                    return layout;
                }
            }

            if (this.layouts[start + LayoutsPerLength - 1] != null)
            {
                for (int i = start; i < start + LayoutsPerLength; i++)
                {
                    if (this.layouts[i]!.HasKeys(names))
                    {
                        return this.layouts[i]!;
                    }
                }
            }

            Array.Copy(this.layouts, start, this.layouts, start + 1, LayoutsPerLength - 1);
            return this.layouts[start] = new Layout(names.Keys.ToArray(), indices.ToArray());
        }
    }

    // A layout knows how many distinct titles each of its rows has. Store small
    // vectors directly in the row, with no per-game array or length field.
    private sealed class Pair : SteamAppLocalizedNames
    {
        private readonly Titles values;

        internal Pair(Layout layout, ReadOnlySpan<string> titles)
            : base(layout)
            => titles.CopyTo(this.values);

        public override ReadOnlySpan<string> SearchTitles => this.values[..this.layout.TitleCount];

        [System.Runtime.CompilerServices.InlineArray(2)]
        private struct Titles
        {
            private string first;
        }
    }

    private sealed class SmallSet : SteamAppLocalizedNames
    {
        private readonly Titles values;

        internal SmallSet(Layout layout, ReadOnlySpan<string> titles)
            : base(layout)
            => titles.CopyTo(this.values);

        public override ReadOnlySpan<string> SearchTitles => this.values[..this.layout.TitleCount];

        [System.Runtime.CompilerServices.InlineArray(5)]
        private struct Titles
        {
            private string first;
        }
    }

    private sealed class LargeSet(Layout layout, string[] titles) : SteamAppLocalizedNames(layout)
    {
        public override ReadOnlySpan<string> SearchTitles => titles;
    }

    private sealed class Layout(string[] languages, byte[] titleIndices)
    {
        internal string[] Languages { get; } = languages;

        internal byte[] TitleIndices { get; } = titleIndices;

        internal int TitleCount { get; } = titleIndices.Max() + 1;

        internal bool HasKeys(Dictionary<string, string> names)
        {
            int i = 0;
            foreach (var key in names.Keys)
            {
                if (this.Languages[i++] != key)
                {
                    return false;
                }
            }

            return true;
        }
    }
}
#endif
