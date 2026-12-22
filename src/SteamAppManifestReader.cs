// <copyright file="SteamAppManifestReader.cs" company="江苏蒸汽凡星科技有限公司">
// Copyright (c) 江苏蒸汽凡星科技有限公司. All rights reserved.
// </copyright>

#if (WINDOWS || MACCATALYST || MACOS || LINUX) && !(IOS || ANDROID)
namespace BD.SteamClient.Services.Implementation;

using System.Globalization;

/// <summary>Reads Steam's ordinary quoted AppState manifests. Keep the full VDF reader for other syntax.</summary>
public abstract partial class SteamServiceImpl
{
    private const int ManifestLimit = 64 * 1024;

    /// <summary>Read the current files, including installed and still-downloading applications.</summary>
    /// <param name="directory">The configured Steam installation.</param>
    /// <param name="token">Cancellation for a bulk inventory read.</param>
    /// <param name="snapshot">Only shared by the two passes within a single inventory refresh.</param>
    /// <returns>New application objects ready for download tracking.</returns>
    internal List<SteamApp> ReadDownloadManifests(string? directory, CancellationToken token, ManifestSnapshot? snapshot = null)
    {
        var paths = this.GetLibraryPaths(directory);
        if (paths == null || paths.Length == 0)
        {
            return this.GetDownloadingAppList(directory);
        }

        var apps = new List<SteamApp>();
        byte[]? bytes = null;
        char[]? chars = null;
        try
        {
            foreach (var path in paths)
            {
                token.ThrowIfCancellationRequested();
                var folder = new DirectoryInfo(path);
                if (!folder.Exists)
                {
                    continue;
                }

                foreach (var file in folder.EnumerateFiles("*.acf"))
                {
                    token.ThrowIfCancellationRequested();
                    if (file.Length == 0)
                    {
                        continue;
                    }

                    SteamApp? app = snapshot?.Find(file);
                    if (app == null && file.Length <= ManifestLimit)
                    {
                        bytes ??= ArrayPool<byte>.Shared.Rent(ManifestLimit + 1);
                        chars ??= ArrayPool<char>.Shared.Rent(ManifestLimit);
                        app = TryReadManifest(file, bytes, chars);
                        if (app != null)
                        {
                            snapshot?.Remember(file, app);
                        }
                    }

                    // Unusual keys, missing fields, escaped names, partial writes and
                    // oversized files keep SteamClient's interpretation and diagnostics.
                    app ??= this.FileToAppInfo(file.FullName);
                    if (app != null)
                    {
                        apps.Add(app);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            this.logger.LogError(ex, "GetDownloadingAppList error.");
        }
        finally
        {
            if (bytes != null)
            {
                ArrayPool<byte>.Shared.Return(bytes, clearArray: true);
            }

            if (chars != null)
            {
                ArrayPool<char>.Shared.Return(chars, clearArray: true);
            }
        }

        return apps;
    }

    private static SteamApp? TryReadManifest(FileInfo file, byte[] buffer, char[] chars)
    {
        int length = (int)file.Length;
        try
        {
            // The extra byte detects growth between enumeration and opening the file.
            using var input = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1);
            if (input.ReadAtLeast(buffer.AsSpan(0, length + 1), length, throwOnEndOfStream: false) != length)
            {
                return null;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        int count = Encoding.UTF8.GetChars(buffer.AsSpan(0, length), chars);
        ReadOnlySpan<char> data = chars.AsSpan(0, count);
        if (data.StartsWith('\uFEFF'))
        {
            data = data[1..];
        }

        if (!TakeQuoted(ref data, out var section) || !section.SequenceEqual("AppState") || !data.StartsWith('{'))
        {
            return null;
        }

        // The common format contains a handful of scalar fields plus arbitrarily
        // many nested depots. Never look up a top-level value inside a child block.
        const int appId = 0, state = 1, size = 2, owner = 3, toDownload = 4, downloaded = 5;
        const int toStage = 6, staged = 7, updated = 8, nameField = 9, folderField = 10;
        const int allFields = (1 << (folderField + 1)) - 1;
        int depth = 1, seen = 0;
        Span<long> numbers = stackalloc long[nameField];
        string? title = null, folder = null;
        data = data[1..].TrimStart();
        while (!data.IsEmpty && depth != 0)
        {
            if (data[0] == '}')
            {
                depth--;
                data = data[1..].TrimStart();
                continue;
            }

            if (!TakeQuoted(ref data, out var key))
            {
                return null;
            }

            int index = depth != 1 ? -1 : key switch
            {
                "appid" or "appID" or "AppId" => appId,
                "StateFlags" => state,
                "SizeOnDisk" => size,
                "LastOwner" => owner,
                "BytesToDownload" => toDownload,
                "BytesDownloaded" => downloaded,
                "BytesToStage" => toStage,
                "BytesStaged" => staged,
                "LastUpdated" => updated,
                "name" => nameField,
                "installdir" => folderField,
                _ => -1,
            };

            if (index < 0 && data.StartsWith('{'))
            {
                depth++;
                data = data[1..].TrimStart();
                continue;
            }

            if (!TakeQuoted(ref data, out var value))
            {
                return null;
            }

            if (index < 0)
            {
                continue;
            }

            if ((seen & (1 << index)) != 0 || value.IsEmpty || value.Contains('\\'))
            {
                return null;
            }

            seen |= 1 << index;
            if (index == nameField)
            {
                title = value.ToString();
            }
            else if (index == folderField)
            {
                folder = value.ToString();
            }
            else if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out numbers[index]))
            {
                return null;
            }
        }

        if (depth != 0 || !data.IsEmpty || seen != allFields || title == null || folder == null ||
            numbers[appId] > uint.MaxValue || numbers[state] > int.MaxValue || numbers[updated] > uint.MaxValue)
        {
            return null;
        }

        return new SteamApp((uint)numbers[appId])
        {
            Name = title,
            InstalledDir = Path.Combine(file.DirectoryName!, "common", folder),
            State = (int)numbers[state],
            SizeOnDisk = numbers[size],
            LastOwner = numbers[owner],
            BytesToDownload = numbers[toDownload],
            BytesDownloaded = numbers[downloaded],
            BytesToStage = numbers[toStage],
            BytesStaged = numbers[staged],
            LastUpdated = numbers[updated].ToDateTimeS(),
        };
    }

    private static bool TakeQuoted(ref ReadOnlySpan<char> data, out ReadOnlySpan<char> value)
    {
        value = default;
        if (data.IsEmpty || data[0] != '"')
        {
            return false;
        }

        var end = data[1..].IndexOf('"');
        if (end < 0)
        {
            return false;
        }

        value = data.Slice(1, end);
        if (value.IndexOfAny('\0', '\r', '\n') >= 0)
        {
            return false;
        }

        // Ignore doubled slashes in e.g. LauncherPath. Quoted escapes require the VDF reader.
        var tail = value;
        while (tail.IndexOf('\\') is var slash && slash >= 0)
        {
            if (slash + 1 >= tail.Length || tail[slash + 1] != '\\')
            {
                return false;
            }

            tail = tail[(slash + 2)..];
        }

        data = data[(end + 2)..].TrimStart();
        return true;
    }

    private HashSet<uint> GetInventoryInstalledIds(string directory, CancellationToken token, ManifestSnapshot? snapshot)
    {
        var installed = new HashSet<uint>();
        foreach (var app in this.ReadDownloadManifests(directory, token, snapshot))
        {
            if (app.IsInstalled)
            {
                installed.Add(app.AppId);
                snapshot?.RememberInstalled(app);
            }
        }

        return installed;
    }

    /// <summary>
    /// Reuse ordinary AppState manifests only within one inventory refresh. Steam can
    /// add, modify or delete files while the application metadata is being decoded.
    /// General VDF results may depend on other files and are always read again.
    /// </summary>
    internal sealed class ManifestSnapshot
    {
        private readonly Dictionary<string, (long Size, DateTime Modified, SteamApp App)> files = new(StringComparer.Ordinal);
        private readonly Dictionary<uint, (SteamApp Manifest, SteamApp? Row)> installed = new();

        /// <summary>Return a previously parsed manifest with the same path, size and timestamp.</summary>
        /// <param name="file">Newly enumerated manifest.</param>
        /// <returns>Previous parse result or null to read the file again.</returns>
        internal SteamApp? Find(FileInfo file) =>
            this.files.TryGetValue(file.FullName, out var record) && record.Size == file.Length &&
            record.Modified == file.LastWriteTimeUtc ? record.App : null;

        /// <summary>Record a self-contained manifest.</summary>
        /// <param name="file">Source file as enumerated before the read.</param>
        /// <param name="app">Parsed download record.</param>
        internal void Remember(FileInfo file, SteamApp app) =>
            this.files[file.FullName] = (file.Length, file.LastWriteTimeUtc, app);

        /// <summary>Keep completed downloads for initializing the matching inventory rows.</summary>
        /// <param name="app">Installed application in the first pass.</param>
        internal void RememberInstalled(SteamApp app)
        {
            if (app.State == 4)
            {
                this.installed[app.AppId] = (app, null);
            }
        }

        /// <summary>Set the initial size and progress before a row is published.</summary>
        /// <param name="row">Unpublished inventory row.</param>
        /// <param name="useManifestDirectory">False when Steam supplies the installation directory.</param>
        internal void InitializeRow(SteamApp row, bool useManifestDirectory)
        {
            if (row.State == 4 && this.installed.TryGetValue(row.AppId, out var record))
            {
                SteamAppInventoryReader.CopyDownloadDetails(row, record.Manifest);
                if (useManifestDirectory)
                {
                    row.InstalledDir = record.Manifest.InstalledDir;
                }

                this.installed[row.AppId] = (record.Manifest, row);
            }
        }

        /// <summary>Find published rows whose installation data needs to be cleared.</summary>
        /// <param name="downloads">Final manifest list from the second pass.</param>
        /// <returns>Only the initially populated rows no longer present.</returns>
        internal IReadOnlyList<SteamApp> GetRemovedRows(List<SteamApp> downloads)
        {
            foreach (var app in downloads)
            {
                this.installed.Remove(app.AppId);
            }

            if (this.installed.Count == 0)
            {
                return Array.Empty<SteamApp>();
            }

            return this.installed.Values.Where(static x => x.Row != null).Select(static x => x.Row!).ToArray();
        }
    }
}
#endif
