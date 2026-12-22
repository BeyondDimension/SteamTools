// <copyright file="SteamInventoryMetadata.cs" company="江苏蒸汽凡星科技有限公司">
// Copyright (c) 江苏蒸汽凡星科技有限公司. All rights reserved.
// </copyright>

#if (WINDOWS || MACCATALYST || MACOS || LINUX) && !(IOS || ANDROID)
namespace BD.SteamClient.Services.Implementation;

using System.Buffers.Binary;

/// <summary>
/// Reads inventory metadata without allocating a tree of temporary properties.
/// The state is private to a single read. Neither the input bytes nor the temporary
/// dictionary may be retained by published games.
/// </summary>
/// <param name="installed">Installed games that also require their launch configurations.</param>
/// <param name="shared">Metadata strings already published during this inventory read.</param>
/// <param name="previous">Only immutable titles, never the old models, from the inventory being replaced.</param>
internal sealed class SteamInventoryMetadata(IReadOnlySet<uint> installed, Dictionary<string, string> shared,
    Dictionary<uint, SteamInventoryMetadata.Titles>? previous)
{
    private readonly SteamAppLocalizedNames.Builder builder = new();
    private readonly Dictionary<string, string> translations = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> ruleKeys = new();
    private readonly List<SteamAppSaveFile> rules = new();
    private readonly List<string> launchKeys = new();
    private readonly List<SteamAppLaunchItem> launches = new();

    private enum Section : byte
    {
        Ignore,
        Root,
        App,
        Common,
        Names,
        Extended,
        Cloud,
        SaveFiles,
        Rule,
        Config,
        Launch,
        LaunchItem,
        LaunchConfig,
    }

    /// <summary>Snapshot only immutable titles on the worker before publishing the first batch.</summary>
    /// <param name="games">Previously displayed games.</param>
    /// <param name="token">Cancels a large snapshot when the session changes.</param>
    /// <returns>Refresh-local candidates to check against the newly decoded strings.</returns>
    internal static Dictionary<uint, Titles> CaptureTitles(IEnumerable<SteamApp> games, CancellationToken token)
    {
        games.TryGetNonEnumeratedCount(out var count);
        var titles = new Dictionary<uint, Titles>(count);
        foreach (var app in games)
        {
            token.ThrowIfCancellationRequested();
            titles[app.AppId] = new Titles(app);
        }

        return titles;
    }

    /// <summary>Read exactly one indexed KeyValues record, falling back to SteamClient for complex rows.</summary>
    /// <param name="reader">Reader over a zero-based, publicly visible memory stream.</param>
    /// <param name="keys">Key names from this file's string table.</param>
    /// <param name="id">Application ID in the index.</param>
    /// <param name="start">First byte of the property list.</param>
    /// <param name="end">Exclusive end of this record.</param>
    /// <param name="allowSuffix">Legacy indexed records may have opaque bytes after the property table.</param>
    /// <returns>One newly constructed display row.</returns>
    internal SteamApp ReadRow(BinaryReader reader, string[] keys, uint id, int start, int end, bool allowSuffix = false)
    {
        var memory = (MemoryStream)reader.BaseStream;
        var local = installed.Contains(id);
        if (this.TryRead(keys, id, memory.GetBuffer().AsSpan(start, end - start), allowSuffix, local) is { } app)
        {
            return app;
        }

        memory.Position = start;
        var properties = reader.ReadAppInfoMetadata(keys, end, local);
        if (memory.Position > end || (!allowSuffix && memory.Position != end))
        {
            throw new InvalidDataException($"Invalid Steam inventory record length for {id}.");
        }

        return SteamApp.FromShardedAppInfo(id, properties, installed, false);
    }

    private static string ReadTitle(ReadOnlySpan<byte> bytes, string? candidate)
    {
        if (candidate == null || candidate.Length > bytes.Length || bytes.Length > 512)
        {
            return Encoding.UTF8.GetString(bytes);
        }

        if (candidate.Length == bytes.Length && Ascii.Equals(bytes, candidate))
        {
            return candidate;
        }

        Span<char> text = stackalloc char[bytes.Length];
        text = text[..Encoding.UTF8.GetChars(bytes, text)];
        return text.SequenceEqual(candidate) ? candidate : new string(text);
    }

    private static Section Child(Section parent, string key, bool local) => parent switch
    {
        Section.Root when key == "appinfo" => Section.App,
        Section.App when key == "common" => Section.Common,
        Section.App when key == "extended" => Section.Extended,
        Section.App when key == "ufs" => Section.Cloud,
        Section.Common when key == "name_localized" => Section.Names,
        Section.Cloud when key == "savefiles" => Section.SaveFiles,
        Section.SaveFiles => Section.Rule,
        Section.App when local && key == "config" => Section.Config,
        Section.Config when key == "launch" => Section.Launch,
        Section.Launch => Section.LaunchItem,
        Section.LaunchItem when key == "config" => Section.LaunchConfig,
        _ => Section.Ignore,
    };

    private static int ScalarSize(SteamAppPropertyType kind) => kind switch
    {
        SteamAppPropertyType.Int32 or SteamAppPropertyType.Float => 4,
        SteamAppPropertyType.Uint64 => 8,
        SteamAppPropertyType.Color => 3,
        _ => 0,
    };

    // Depot manifests can dominate a record. Once a whole subtree is irrelevant
    // to the inventory, validate its boundaries without looking up every key name.
    private static bool SkipTable(ref ReadOnlySpan<byte> data, int keys, int limit)
    {
        int depth = 1;
        while (!data.IsEmpty && depth < limit)
        {
            var kind = (SteamAppPropertyType)data[0];
            if (kind == SteamAppPropertyType._EndOfTable_)
            {
                data = data[1..];
                if (--depth == 0)
                {
                    return true;
                }

                continue;
            }

            if (data.Length < 5 || BinaryPrimitives.ReadUInt32LittleEndian(data[1..]) >= keys)
            {
                return false;
            }

            data = data[5..];
            if (kind == SteamAppPropertyType.Table)
            {
                depth++;
                continue;
            }

            var size = kind == SteamAppPropertyType.String ? data.IndexOf((byte)0) + 1 : ScalarSize(kind);
            if (size == 0 || size > data.Length)
            {
                return false;
            }

            data = data[size..];
        }

        return false;
    }

    // SteamClient uses a stable, case-insensitive ordering of the string keys.
    // Bound insertion cost by using the ordinary reader for unusually large tables.
    private static int InsertKey(List<string> keys, string key)
    {
        var position = keys.Count;
        while (position > 0 && StringComparer.OrdinalIgnoreCase.Compare(keys[position - 1], key) > 0)
        {
            position--;
        }

        keys.Insert(position, key);
        return position;
    }

    private string ReadMetadataString(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > 256)
        {
            return Encoding.UTF8.GetString(bytes);
        }

        // The publisher records new values. Look up common studios and platform
        // lists without constructing a throwaway UTF-16 string for every game.
        Span<char> text = stackalloc char[bytes.Length];
        text = text[..Encoding.UTF8.GetChars(bytes, text)];
        return shared.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(text, out var value)
            ? value : new string(text);
    }

    private SteamApp? TryRead(string[] keys, uint id, ReadOnlySpan<byte> data, bool allowSuffix, bool local)
    {
        Titles old = default;
        previous?.Remove(id, out old);
        var matched = 0;
        Span<Section> path = stackalloc Section[64];
        path[0] = Section.Root;
        int depth = 0, visited = 0;
        string? name = null, sort = null, type = null, systems = null, developer = null, publisher = null;
        int? quota = null, maxFiles = null;
        uint? parentId = null;
        var ruleKey = string.Empty;
        SteamAppLaunchItem? launch = null;
        string? root = null, savePath = null, pattern = null;
        bool? recursive = null;
        ReadOnlySpan<byte> original = default;
        ReadOnlySpan<byte> alternateBytes = default;
        string? alternate = null;
        this.translations.Clear();
        this.ruleKeys.Clear();
        this.rules.Clear();
        this.launchKeys.Clear();
        this.launches.Clear();
        while (!data.IsEmpty)
        {
            var kind = (SteamAppPropertyType)data[0];
            data = data[1..];
            if (kind == SteamAppPropertyType._EndOfTable_)
            {
                if (depth != 0)
                {
                    if (path[depth] == Section.Rule)
                    {
                        var position = InsertKey(this.ruleKeys, ruleKey);
                        this.rules.Insert(position, new SteamAppSaveFile(id, root, savePath, pattern) { Recursive = recursive ?? false });
                    }

                    depth--;
                    continue;
                }

                if ((!data.IsEmpty && !allowSuffix) || name == null || type == null)
                {
                    return null;
                }

                var appType = type == "game" ? SteamAppType.Game :
                    Enum.TryParse<SteamAppType>(type, true, out var parsed) ? parsed : SteamAppType.Unknown;
                var installedApp = local && appType is SteamAppType.Application or SteamAppType.Game or SteamAppType.Tool or SteamAppType.Demo;
                var unchanged = matched > 0 && matched == old.Translations!.Count;
                if (matched > 0 && !unchanged)
                {
                    // A previously longer record now ends after a matching prefix.
                    old.Translations!.CopyPrefixTo(this.translations, matched);
                }

                return new SteamApp(id)
                {
                    Name = name,
                    BaseName = name,
                    SortAs = string.IsNullOrEmpty(sort) || sort == name ? name : sort,
                    Type = appType,
                    State = installedApp ? 4 : 0,
                    LaunchItems = installedApp && (visited & (1 << (int)Section.Launch)) != 0 ? new(this.launches) : null,
                    OSList = systems ?? string.Empty,
                    Developer = developer ?? string.Empty,
                    Publisher = publisher ?? string.Empty,
                    LocalizedNames = unchanged ? old.Translations :
                        this.translations.Count == 0 ? null : this.builder.Copy(this.translations, name, old.Translations),
                    CloudQuota = quota ?? 0,
                    CloudMaxnumFiles = maxFiles ?? 0,
                    ParentId = parentId ?? 0,

                    // The collection constructor copies the scratch list, including an explicitly empty table.
                    SaveFiles = (visited & (1 << (int)Section.SaveFiles)) == 0 ? null : new(this.rules),
                };
            }

            if (data.Length < sizeof(uint))
            {
                return null;
            }

            var index = BinaryPrimitives.ReadUInt32LittleEndian(data);
            data = data[sizeof(uint)..];
            if (index >= keys.Length)
            {
                return null;
            }

            var key = keys[index];
            var parent = path[depth];

            // The original reader takes the first property with a given name, even
            // when its type is unexpected. Do not accidentally pick a later duplicate.
            if (parent switch
            {
                Section.Root when key == "appinfo" => kind != SteamAppPropertyType.Table,
                Section.App when key is "common" or "extended" or "ufs" => kind != SteamAppPropertyType.Table,
                Section.App when local && key == "config" => kind != SteamAppPropertyType.Table,
                Section.App => key == "steam_edit",
                Section.Common when key is "name" or "type" or "sortas" or "oslist" => kind != SteamAppPropertyType.String,
                Section.Common when key == "name_localized" => kind != SteamAppPropertyType.Table,
                Section.Common when key == "parent" => kind != SteamAppPropertyType.Int32,
                Section.Extended when key is "developer" or "publisher" => kind != SteamAppPropertyType.String,
                Section.Cloud when key is "quota" or "maxnumfiles" => kind != SteamAppPropertyType.Int32,
                Section.Cloud when key == "savefiles" => kind != SteamAppPropertyType.Table,
                Section.Rule when key is "root" or "path" or "pattern" => kind != SteamAppPropertyType.String,
                Section.Rule when key == "recursive" => kind != SteamAppPropertyType.Int32,
                Section.Config when key == "launch" => kind != SteamAppPropertyType.Table,
                Section.LaunchItem when key == "config" => kind != SteamAppPropertyType.Table,
                Section.LaunchItem when key is "description" or "executable" or "arguments" or "workingdir" => kind != SteamAppPropertyType.String,
                Section.LaunchConfig when key == "oslist" => kind != SteamAppPropertyType.String,
                _ => false,
            })
            {
                return null;
            }

            if (kind == SteamAppPropertyType.Table)
            {
                var child = Child(parent, key, local);
                if (child == Section.Ignore)
                {
                    if (!SkipTable(ref data, keys.Length, path.Length - depth))
                    {
                        return null;
                    }

                    continue;
                }

                if (child == Section.Rule)
                {
                    if (this.rules.Count >= 64)
                    {
                        return null;
                    }

                    ruleKey = key;
                    root = savePath = pattern = null;
                    recursive = null;
                }
                else if (child == Section.LaunchItem)
                {
                    if (this.launches.Count >= 64)
                    {
                        return null;
                    }

                    visited &= ~(1 << (int)Section.LaunchConfig);
                    launch = new();
                    this.launches.Insert(InsertKey(this.launchKeys, key), launch);
                }

                var flag = child is Section.Rule or Section.LaunchItem ? 0 : 1 << (int)child;
                if (++depth >= path.Length || (visited & flag) != 0)
                {
                    return null;
                }

                visited |= flag;
                path[depth] = child;
                continue;
            }

            if (kind == SteamAppPropertyType.String)
            {
                var length = data.IndexOf((byte)0);
                if (length < 0)
                {
                    return null;
                }

                var bytes = data[..length];
                data = data[(length + 1)..];
                switch (parent)
                {
                    case Section.Common:
                        if (key == "name" && name == null)
                        {
                            name = ReadTitle(bytes, old.Name);
                            original = bytes;
                        }
                        else if (key == "type")
                        {
                            type ??= bytes.SequenceEqual("game"u8) ? "game" : Encoding.UTF8.GetString(bytes);
                        }
                        else if (key == "sortas")
                        {
                            sort ??= name != null && bytes.SequenceEqual(original) ? name : Encoding.UTF8.GetString(bytes);
                        }
                        else if (key == "oslist")
                        {
                            systems ??= this.ReadMetadataString(bytes);
                        }

                        break;
                    case Section.Extended when key == "developer":
                        developer ??= this.ReadMetadataString(bytes);
                        break;
                    case Section.Extended when key == "publisher":
                        publisher ??= this.ReadMetadataString(bytes);
                        break;
                    case Section.Rule when key == "root":
                        root ??= this.ReadMetadataString(bytes);
                        break;
                    case Section.Rule when key == "path":
                        savePath ??= Encoding.UTF8.GetString(bytes);
                        break;
                    case Section.Rule when key == "pattern":
                        pattern ??= this.ReadMetadataString(bytes);
                        break;
                    case Section.LaunchItem when key == "description":
                        launch!.Label ??= Encoding.UTF8.GetString(bytes);
                        break;
                    case Section.LaunchItem when key == "executable":
                        launch!.Executable ??= Encoding.UTF8.GetString(bytes);
                        break;
                    case Section.LaunchItem when key == "arguments":
                        launch!.Arguments ??= Encoding.UTF8.GetString(bytes);
                        break;
                    case Section.LaunchItem when key == "workingdir":
                        launch!.WorkingDir ??= Encoding.UTF8.GetString(bytes);
                        break;
                    case Section.LaunchConfig when key == "oslist":
                        launch!.Platform ??= this.ReadMetadataString(bytes);
                        break;
                    case Section.Names:
                        var expected = old.Translations?.GetCandidate(matched, key);

                        // Regional variants often share the same translation. Reuse it
                        // even when copies of the original occur between two variants.
                        string title;
                        if (name != null && bytes.SequenceEqual(original))
                        {
                            title = name;
                        }
                        else if (alternate != null && bytes.SequenceEqual(alternateBytes))
                        {
                            title = alternate;
                        }
                        else
                        {
                            alternateBytes = bytes;
                            var candidate = expected;
                            if (candidate == null)
                            {
                                old.Translations?.TryGetValue(key, out candidate);
                            }

                            title = alternate = ReadTitle(bytes, candidate);
                        }

                        if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(title))
                        {
                            // Most refreshes see exactly the same ordered translations.
                            // Defer hashing and copying until the first difference.
                            if (title == expected)
                            {
                                matched++;
                                break;
                            }

                            if (matched > 0)
                            {
                                old.Translations!.CopyPrefixTo(this.translations, matched);
                            }

                            matched = -1;
                            this.translations[key] = title;
                            if (this.translations.Count > SteamAppLocalizedNames.Builder.MaxLanguages)
                            {
                                return null;
                            }
                        }

                        break;
                }

                continue;
            }

            var size = ScalarSize(kind);
            if (size == 0 || data.Length < size)
            {
                return null;
            }

            if (parent == Section.Cloud && kind == SteamAppPropertyType.Int32)
            {
                if (key == "quota")
                {
                    quota ??= BinaryPrimitives.ReadInt32LittleEndian(data);
                }
                else if (key == "maxnumfiles")
                {
                    maxFiles ??= BinaryPrimitives.ReadInt32LittleEndian(data);
                }
            }
            else if (parent == Section.Rule && key == "recursive")
            {
                // Use the same typed getter as ExtractReaderProperty. SteamClient checks
                // the declared property type instead of casting an arbitrary integer.
                recursive ??= new SteamAppProperty(key, kind, BinaryPrimitives.ReadInt32LittleEndian(data)).GetValue<bool>();
            }
            else if (parent == Section.Common && key == "parent")
            {
                parentId ??= new SteamAppProperty(key, kind, BinaryPrimitives.ReadInt32LittleEndian(data)).GetValue<uint>();
            }

            data = data[size..];
        }

        return null;
    }

    /// <summary>Candidate strings for one application, independent of its mutable state.</summary>
    /// <param name="app">A previously published row.</param>
    internal readonly struct Titles(SteamApp app)
    {
        /// <summary>Gets the original title from Steam, before local overrides.</summary>
        internal string? Name { get; } = app.BaseName;

        /// <summary>Gets a previously compacted, immutable collection, if available.</summary>
        internal SteamAppLocalizedNames? Translations { get; } = app.LocalizedNames as SteamAppLocalizedNames;
    }
}
#endif
