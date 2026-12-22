// <copyright file="SteamServiceImpl.Inventory.cs" company="江苏蒸汽凡星科技有限公司">
// Copyright (c) 江苏蒸汽凡星科技有限公司. All rights reserved.
// </copyright>

#if (WINDOWS || MACCATALYST || MACOS || LINUX) && !(IOS || ANDROID)
namespace BD.SteamClient.Services.Implementation;

using System.Buffers.Binary;

/// <summary>Steam application inventory access for the desktop client.</summary>
public abstract partial class SteamServiceImpl
{
    /// <summary>
    /// The single-file v3 cache has the same indexed KeyValues as a shard. Feed one bounded
    /// record at a time to the display reader. Keep the full SteamClient reader for older
    /// formats, editing, and records with unusual rules or existing edits.
    /// </summary>
    /// <param name="directory">Steam directory captured before scheduling the read.</param>
    /// <param name="publish">Receives one newly constructed, visible game.</param>
    /// <param name="token">Cancels the inventory read.</param>
    /// <param name="include">Optional ownership or ID check, run after hiding excluded applications.</param>
    /// <param name="snapshot">Manifest data to recheck at the end of this same refresh.</param>
    /// <param name="titles">Immutable title candidates from the current inventory, if any.</param>
    internal void ReadInventory(
        string? directory,
        Action<SteamApp> publish,
        CancellationToken token,
        Func<uint, bool>? include,
        ManifestSnapshot? snapshot,
        Dictionary<uint, SteamInventoryMetadata.Titles>? titles)
    {
        token.ThrowIfCancellationRequested();
        if (directory != null)
        {
            using var shards = EnumerateAppInfoShards(directory).GetEnumerator();
            if (shards.MoveNext())
            {
                var installed = this.GetInventoryInstalledIds(directory, token, snapshot);
                var hidden = this.HideGameList;
                var shared = new Dictionary<string, string>(StringComparer.Ordinal);
                var parser = new SteamInventoryMetadata(installed, shared, titles);
                Func<uint, bool> visible = id => id != 0 && hidden?.ContainsKey(id) != true && (include == null || include(id));
                Action<SteamApp> emit = app => PublishInventoryRow(app, shared, publish);
                do
                {
                    ReadInventoryShard(shards.Current, parser, visible, emit, token);
                }
                while (shards.MoveNext());
                return;
            }
        }

        if (directory == null || !this.TryReadIndexedInventory(directory, publish, token, include, snapshot, titles))
        {
            this.ReadAppInfos(directory, PublishLegacy, false, token);

            void PublishLegacy(SteamApp app)
            {
                if (include == null || include(app.AppId))
                {
                    publish(app);
                }
            }
        }
    }

    /// <summary>
    /// Checks after a no-op write need the original properties for edited IDs only.
    /// Use the writer's record bounds and shard-local keys, including for hidden games.
    /// </summary>
    /// <param name="directory">The same Steam directory used for the write attempt.</param>
    /// <param name="edits">Requested edits, including resets.</param>
    /// <returns>Matching records with editable properties, one at a time.</returns>
    protected static IEnumerable<SteamApp> ReadEditedAppInfos(string directory, IReadOnlyDictionary<uint, SteamAppEdit> edits)
    {
        if (edits.Count == 0)
        {
            yield break;
        }

        // The verification compares the actual launch properties, independently of installation state.
        var installed = new HashSet<uint>();
        var sharded = false;
        foreach (var path in EnumerateAppInfoShards(directory))
        {
            sharded = true;
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
            var header = new byte[ShardHeaderSize];
            var (count, indexSize, keyCount, keyBytes, dataBytes) = ReadInventoryHeader(file, header);
            using var owner = MemoryPool<byte>.Shared.Rent(indexSize);
            var index = owner.Memory[..indexSize];
            file.ReadExactly(index.Span);
            var dataStart = file.Position + keyBytes;
            string[]? keys = null;
            int position = 0;
            for (int i = 0; i < count; i++)
            {
                var (id, offset, length) = ReadAppInfoWriteShardEntry(index.Span, dataBytes, ref position);
                if (id == 0 || !edits.ContainsKey(id))
                {
                    continue;
                }

                if (keys == null)
                {
                    var strings = ReadAppInfoBytes(file, keyBytes);
                    ValidateAppInfoShardCrc(header, index.Span, strings);
                    keys = ReadShardStringTable(strings, keyCount);
                }

                file.Position = dataStart + offset;
                var entry = ReadAppInfoBytes(file, length);
                var properties = ReadAppInfoWriteProperties(entry, AppInfoSha1Size, keys, out var end);
                if (end != length)
                {
                    throw new InvalidDataException($"Invalid Steam appinfo shard property length for {id}.");
                }

                yield return SteamApp.FromShardedAppInfo(id, properties, installed, true);
            }

            if (position != index.Length)
            {
                throw new InvalidDataException("Unexpected bytes after the Steam appinfo shard index.");
            }
        }

        if (sharded)
        {
            yield break;
        }

        var legacy = Path.Combine(directory, "appcache", "appinfo.vdf");
        using var source = File.Open(legacy, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (source.Length == 0)
        {
            yield break;
        }

        using var reader = new BinaryReader(source, Encoding.UTF8, leaveOpen: true);
        var (metadataSize, recordsEnd, indexed) = ReadLegacyAppInfoWriteHeader(reader);
        string[]? pool = null;
        while (true)
        {
            var (id, length) = ReadLegacyAppInfoWriteEntry(reader, recordsEnd, metadataSize);
            if (id == 0)
            {
                yield break;
            }

            if (!edits.ContainsKey(id))
            {
                source.Position += length;
                continue;
            }

            if (indexed)
            {
                pool ??= ReadLegacyAppInfoWritePool(reader, recordsEnd).Strings;
            }

            var entry = ReadAppInfoBytes(source, length);
            var properties = ReadAppInfoWriteProperties(entry, metadataSize, pool, out _);
            yield return SteamApp.FromShardedAppInfo(id, properties, installed, true);
        }
    }

    private static void PublishInventoryRow(SteamApp app, Dictionary<string, string> shared, Action<SteamApp> publish)
    {
        app.Developer = ShareMetadataString(app.Developer, shared);
        app.Publisher = ShareMetadataString(app.Publisher, shared);
        app.OSList = ShareMetadataString(app.OSList, shared);
        if (app.SaveFiles is { } rules)
        {
            foreach (var rule in rules)
            {
                rule.Root = ShareMetadataString(rule.Root, shared);
                rule.Pattern = ShareMetadataString(rule.Pattern, shared);
            }
        }

        publish(app);
    }

    private static (int Count, int IndexSize, int KeyCount, int KeyBytes, int DataSize) ReadInventoryHeader(
        Stream file, Span<byte> header)
    {
        file.ReadExactly(header);
        var count = BinaryPrimitives.ReadUInt32LittleEndian(header[16..]);
        var indexSize = BinaryPrimitives.ReadUInt32LittleEndian(header[20..]);
        var keyCount = BinaryPrimitives.ReadUInt32LittleEndian(header[24..]);
        var keyBytes = BinaryPrimitives.ReadUInt32LittleEndian(header[28..]);
        var dataSize = BinaryPrimitives.ReadUInt32LittleEndian(header[32..]);
        var size = (long)indexSize + keyBytes + dataSize;
        if (BinaryPrimitives.ReadUInt32LittleEndian(header) != ShardedAppInfoMagic ||
            size > Array.MaxLength || size != file.Length - ShardHeaderSize ||
            count * (long)ShardIndexEntrySize > indexSize || keyCount > keyBytes)
        {
            throw new InvalidDataException("Invalid Steam inventory shard header.");
        }

        return ((int)count, (int)indexSize, (int)keyCount, (int)keyBytes, (int)dataSize);
    }

    private static void ReadInventoryShard(
        string path,
        SteamInventoryMetadata parser,
        Func<uint, bool> isVisible,
        Action<SteamApp> publish,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
        Span<byte> header = stackalloc byte[ShardHeaderSize];
        var (count, indexSize, keyCount, keyBytes, dataSize) = ReadInventoryHeader(file, header);

        // Small shards still take one body read. For large ones keep the index, key table
        // and a bounded window of consecutive records. Do not leave multi-MiB buffers
        // in a thread-local pool just because one file was unusually large.
        const int window = 256 * 1024;
        const int poolLimit = 1024 * 1024;
        var prefix = indexSize + keyBytes;
        var capacity = Math.Min(dataSize, window);
        var size = prefix + capacity;
        var buffer = size <= poolLimit ? ArrayPool<byte>.Shared.Rent(size) : GC.AllocateUninitializedArray<byte>(size);
        try
        {
            file.ReadExactly(buffer, 0, size);
            var index = buffer.AsSpan(0, indexSize);
            var keys = ReadShardStringTable(buffer.AsSpan(indexSize, keyBytes), keyCount);
            using var memory = new MemoryStream(buffer, 0, size, writable: false, publiclyVisible: true);
            using var reader = new BinaryReader(memory, Encoding.UTF8, leaveOpen: true);
            int position = 0, first = 0, end = capacity, previousEnd = 0;
            for (var i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                var (id, offset, length) = ReadAppInfoWriteShardEntry(index, dataSize, ref position);
                if (!isVisible(id))
                {
                    previousEnd = offset + length;
                    continue;
                }

                if (offset < first || offset + length > end)
                {
                    file.Position = (long)ShardHeaderSize + prefix + offset;
                    if (length > capacity)
                    {
                        var entry = ReadAppInfoBytes(file, length);
                        using var single = new MemoryStream(entry, 0, length, writable: false, publiclyVisible: true);
                        using var singleReader = new BinaryReader(single, Encoding.UTF8, leaveOpen: true);
                        publish(parser.ReadRow(singleReader, keys, id, AppInfoSha1Size, length));
                        previousEnd = offset + length;
                        continue;
                    }

                    // Out-of-order indexes should not force a full window read for every seek.
                    first = offset;
                    var bytes = previousEnd == offset ? Math.Min(capacity, dataSize - offset) : length;
                    file.ReadExactly(buffer, prefix, bytes);
                    end = first + bytes;
                }

                var start = prefix + (offset - first);
                publish(parser.ReadRow(reader, keys, id, start + AppInfoSha1Size, start + length));
                previousEnd = offset + length;
            }

            if (position != indexSize)
            {
                throw new InvalidDataException("Unexpected bytes after the Steam inventory index.");
            }
        }
        finally
        {
            if (size <= poolLimit)
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
    }

    private bool TryReadIndexedInventory(
        string directory,
        Action<SteamApp> publish,
        CancellationToken token,
        Func<uint, bool>? include,
        ManifestSnapshot? snapshot,
        Dictionary<uint, SteamInventoryMetadata.Titles>? titles)
    {
        var path = Path.Combine(directory, "appcache", "appinfo.vdf");
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536);
        using var input = new BinaryReader(file, Encoding.UTF8, leaveOpen: true);
        if (file.Length < sizeof(uint) || input.ReadUInt32() != MagicNumberV3)
        {
            return false;
        }

        // The writer and reader must agree about the record end and every key boundary.
        file.Position = 0;
        var (headerSize, table, _) = ReadLegacyAppInfoWriteHeader(input);
        token.ThrowIfCancellationRequested();
        var keys = ReadLegacyAppInfoWritePool(input, table).Strings;
        token.ThrowIfCancellationRequested();
        var installed = this.GetInventoryInstalledIds(directory, token, snapshot);
        var hidden = this.HideGameList;
        var shared = new Dictionary<string, string>(StringComparer.Ordinal);
        var parser = new SteamInventoryMetadata(installed, shared, titles);
        using var record = new MemoryStream();
        using var reader = new BinaryReader(record, Encoding.UTF8, leaveOpen: true);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var (id, length) = ReadLegacyAppInfoWriteEntry(input, table, headerSize);
            if (id == 0)
            {
                return true;
            }

            if (hidden?.ContainsKey(id) == true || (include != null && !include(id)))
            {
                file.Position += length;
                continue;
            }

            // Never retry a malformed row against the unbounded file stream. The next ID
            // may happen to look like a valid terminator for this record's property table.
            const int bufferLimit = 4 * 1024 * 1024;
            var recordEnd = file.Position + length;
            SteamApp app;
            try
            {
                if (length <= bufferLimit)
                {
                    record.SetLength(length);
                    file.ReadExactly(record.GetBuffer().AsSpan(0, length));
                    app = parser.ReadRow(reader, keys, id, headerSize, length, allowSuffix: true);
                }
                else
                {
                    // Do not retain an exceptional record's buffer for the rest of the library.
                    var entry = ReadAppInfoBytes(file, length);
                    using var single = new MemoryStream(entry, 0, length, writable: false, publiclyVisible: true);
                    using var singleReader = new BinaryReader(single, Encoding.UTF8, leaveOpen: true);
                    app = parser.ReadRow(singleReader, keys, id, headerSize, length, allowSuffix: true);
                }
            }
            catch (Exception ex) when (file.Position == recordEnd &&
                ex is InvalidDataException or EndOfStreamException or ArgumentException)
            {
                // Preserve SteamClient's per-game failure behavior, including the ID placeholder.
                Log.Error(nameof(SteamApp), ex, "Failed to read Steam inventory metadata for {0}.", id);
                app = new SteamApp(id);
            }

            PublishInventoryRow(app, shared, publish);
        }
    }
}
#endif
