// <copyright file="SteamAppInventoryReader.cs" company="江苏蒸汽凡星科技有限公司">
// Copyright (c) 江苏蒸汽凡星科技有限公司. All rights reserved.
// </copyright>

#if (WINDOWS || MACCATALYST || MACOS || LINUX) && !(IOS || ANDROID)
namespace BD.SteamClient.Models;

using System.ComponentModel;
using System.Runtime.CompilerServices;
using BD.SteamClient.Services.Implementation;
using ReactiveUI.Reactive;

/// <summary>
/// The cache reader constructs new SteamApp objects before handing each batch to its caller.
/// A notification here would allocate ReactiveUI's change tracking state even for games that
/// are never shown. Enable regular notifications before the first external access to a row.
/// </summary>
public static class SteamAppInventoryReader
{
    // A normal PropertyChanged subscription permanently initializes ReactiveUI's tracking
    // state on the row. Delay it for short-lived card bindings until the first mutation.
    // Only currently displayed, unchanged games have entries in this table.
    private static readonly ConditionalWeakTable<SteamApp, PendingObservers> Pending = new();

    // All file parsing is synchronous on our worker. This scope cannot flow into another
    // task and is always off while client code inspects or publishes a batch.
    [ThreadStatic]
    private static bool initializing;

    /// <summary>Build download rows without allocating notification state before their first use.</summary>
    /// <param name="reader">The desktop installation to inspect.</param>
    /// <returns>All current download and installation manifests.</returns>
    public static List<SteamApp> ReadDownloads(SteamServiceImpl reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var directory = reader.SteamDirPath;
        var previous = initializing;
        initializing = true;
        try
        {
            return reader.ReadDownloadManifests(directory, default);
        }
        finally
        {
            initializing = previous;
        }
    }

    /// <summary>Read the inventory in batches, with ordinary live models in each callback.</summary>
    /// <param name="reader">Service that owns the Steam installation and cache reader.</param>
    /// <param name="onBatch">Consumes a batch before the reader reuses its list.</param>
    /// <param name="cancellationToken">Cancels the underlying read.</param>
    /// <param name="onDownloads">Return the current manifests and any published rows whose manifests disappeared.</param>
    /// <param name="previousGames">Optional source of immutable titles to compare against the new records.</param>
    /// <returns>A task that completes when all batches have been consumed.</returns>
    public static Task ReadAsync(
        SteamServiceImpl reader,
        Action<IReadOnlyList<SteamApp>> onBatch,
        CancellationToken cancellationToken = default,
        Action<List<SteamApp>, IReadOnlyList<SteamApp>>? onDownloads = null,
        Func<IEnumerable<SteamApp>>? previousGames = null) =>
        ReadCoreAsync(reader, null, null, onBatch, cancellationToken, onDownloads, previousGames);

    /// <summary>Resolve a subset of the visible inventory for features such as saves and shader caches.</summary>
    /// <param name="service">Service that owns the Steam installation and cache reader.</param>
    /// <param name="include">Check a visible application ID on the inventory worker.</param>
    /// <param name="onMatch">Consume a matching row with ordinary notifications enabled.</param>
    /// <param name="cancellationToken">Cancels the underlying read.</param>
    /// <returns>A task that completes after delivering all matching records.</returns>
    public static Task ReadMatchingAsync(ISteamService service, Func<uint, bool> include,
        Action<SteamApp> onMatch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(include);
        ArgumentNullException.ThrowIfNull(onMatch);
        cancellationToken.ThrowIfCancellationRequested();
        var reader = service as SteamServiceImpl;
        return reader == null
            ? service.ReadAppInfosInBatchesAsync(Consume, cancellationToken)
            : ReadCoreAsync(reader, null, null, Consume, cancellationToken, null, null, include);

        void Consume(IReadOnlyList<SteamApp> batch)
        {
            foreach (var game in batch)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // Custom services expose batches only. Desktop readers have already
                // checked the ID, before parsing the record wherever the format allows.
                if (reader != null || include(game.AppId))
                {
                    onMatch(game);
                }
            }
        }
    }

    /// <summary>Use the same availability check as the desktop client's batch ownership API.</summary>
    /// <param name="account">Connected local Steam interface.</param>
    /// <returns>Whether individual lookups can be used before decoding a record.</returns>
    public static bool CanFilterOwnership(ISteamworksLocalApiService account) =>
        account is SteamworksLocalApiServiceImpl { SteamClient.SteamApps008: not null, SteamClient.SteamApps001: not null };

    /// <summary>Read only games owned by a connected account whose individual lookups are available.</summary>
    /// <param name="reader">Reader for the configured desktop Steam installation.</param>
    /// <param name="account">Local interface supporting ownership, installation and type lookups.</param>
    /// <param name="checkSession">Check the session even when whole batches are skipped.</param>
    /// <param name="onBatch">Consumes each nonempty batch in name order.</param>
    /// <param name="cancellationToken">Cancels the underlying read.</param>
    /// <param name="onDownloads">Return the current manifests and any published rows whose manifests disappeared.</param>
    /// <param name="previousGames">Optional source of immutable titles to compare against the new records.</param>
    /// <returns>A task that completes after all matching records have been published.</returns>
    public static Task ReadOwnedAsync(
        SteamServiceImpl reader,
        ISteamworksLocalApiService account,
        Action checkSession,
        Action<IReadOnlyList<SteamApp>> onBatch,
        CancellationToken cancellationToken,
        Action<List<SteamApp>, IReadOnlyList<SteamApp>>? onDownloads = null,
        Func<IEnumerable<SteamApp>>? previousGames = null)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(checkSession);
        return ReadCoreAsync(reader, account, checkSession, onBatch, cancellationToken, onDownloads, previousGames);
    }

    /// <summary>Copy installation metrics without overriding the caller's installation state or location.</summary>
    /// <param name="target">Inventory or download row.</param>
    /// <param name="source">Current manifest details.</param>
    public static void CopyDownloadDetails(SteamApp target, SteamApp source)
    {
        if (target.SizeOnDisk != source.SizeOnDisk)
        {
            target.SizeOnDisk = source.SizeOnDisk;
        }

        target.LastOwner = source.LastOwner;
        target.BytesToDownload = source.BytesToDownload;
        target.BytesDownloaded = source.BytesDownloaded;
        target.BytesToStage = source.BytesToStage;
        target.BytesStaged = source.BytesStaged;
        target.LastUpdated = source.LastUpdated;
    }

    /// <summary>Watch a realized card until it is recycled. Use NotifyDisplayChange for manual invalidations.</summary>
    /// <param name="app">The visible game.</param>
    /// <param name="handler">Handler for the game's ordinary PropertyChanged event.</param>
    /// <returns>A registration that must be disposed when the card is unbound.</returns>
    public static IDisposable ObserveDisplay(SteamApp app, PropertyChangedEventHandler handler)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(handler);
        lock (Pending)
        {
            var group = Pending.GetValue(app, static _ => new PendingObservers());
            group.Handlers += handler;
            return new DisplaySubscription(app, group, handler);
        }
    }

    /// <summary>Invalidate a property updated outside the SteamApp setters, such as downloaded artwork.</summary>
    /// <param name="app">Game that changed.</param>
    /// <param name="propertyName">Name of the property to invalidate.</param>
    public static void NotifyDisplayChange(SteamApp app, string? propertyName)
    {
        AttachPendingObservers(app);
        IReactiveObjectExtensions.RaisePropertyChanged(app, propertyName);
    }

    /// <summary>Forward all notifications except those raised during initial parsing.</summary>
    /// <param name="app">The game whose property changed.</param>
    /// <param name="propertyName">Property that changed.</param>
    internal static void RaisePropertyChanged(this SteamApp app, [CallerMemberName] string? propertyName = null)
    {
        if (!initializing)
        {
            NotifyDisplayChange(app, propertyName);
        }
    }

    /// <summary>Use ReactiveUI change tracking, including delayed events, for every published row.</summary>
    /// <typeparam name="T">Property value type.</typeparam>
    /// <param name="app">The game being updated.</param>
    /// <param name="field">Backing field for the property.</param>
    /// <param name="value">New property value.</param>
    /// <param name="propertyName">Property being updated.</param>
    /// <returns>The value supplied by the caller.</returns>
    internal static T RaiseAndSetIfChanged<T>(
        this SteamApp app,
        ref T field,
        T value,
        [CallerMemberName] string? propertyName = null)
    {
        if (!initializing)
        {
            AttachPendingObservers(app);
            return IReactiveObjectExtensions.RaiseAndSetIfChanged(app, ref field, value, propertyName);
        }

        field = value;
        return value;
    }

    private static Task ReadCoreAsync(
        SteamServiceImpl reader,
        ISteamworksLocalApiService? account,
        Action? checkSession,
        Action<IReadOnlyList<SteamApp>> onBatch,
        CancellationToken cancellationToken,
        Action<List<SteamApp>, IReadOnlyList<SteamApp>>? onDownloads,
        Func<IEnumerable<SteamApp>>? previousGames,
        Func<uint, bool>? include = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(onBatch);
        var directory = reader.SteamDirPath;
        return Task.Run(Read, cancellationToken);

        void Read()
        {
            const int batchSize = 128;
            var batch = new List<SteamApp>(batchSize);
            Comparison<int>? byName = account == null ? null : (left, right) =>
            {
                var comparison = string.Compare(batch[left].Name, batch[right].Name, StringComparison.CurrentCulture);
                return comparison == 0 ? left.CompareTo(right) : comparison;
            };
            var candidates = 0;
            var snapshot = onDownloads == null ? null : new SteamServiceImpl.ManifestSnapshot();
            var titles = previousGames == null ? null : SteamInventoryMetadata.CaptureTitles(previousGames(), cancellationToken);
            initializing = true;
            try
            {
                Func<uint, bool>? select = account != null ? IsOwned : include != null ? IsRequested : null;
                reader.ReadInventory(directory, Append, cancellationToken, select, snapshot, titles);
                cancellationToken.ThrowIfCancellationRequested();
                if (batch.Count != 0)
                {
                    Flush();
                }

                if (onDownloads != null)
                {
                    var downloads = reader.ReadDownloadManifests(directory, cancellationToken, snapshot);
                    cancellationToken.ThrowIfCancellationRequested();
                    initializing = false;
                    onDownloads(downloads, snapshot!.GetRemovedRows(downloads));
                }
            }
            finally
            {
                initializing = false;
            }

            bool IsRequested(uint id)
            {
                // Selection can access live rows. Keep notification suppression private
                // to the parser even on a read where every candidate is skipped.
                initializing = false;
                var selected = include!(id);
                initializing = true;
                return selected;
            }

            bool IsOwned(uint id)
            {
                // Preserve the original 128-candidate batch boundaries and never run
                // client callbacks under the initial property-notification suppression.
                if (candidates == batchSize)
                {
                    if (batch.Count != 0)
                    {
                        Flush();
                    }

                    candidates = 0;
                }

                initializing = false;
                if (candidates++ == 0)
                {
                    checkSession!();
                    cancellationToken.ThrowIfCancellationRequested();
                }

                var owned = account!.OwnsApps(id);
                initializing = true;
                return owned;
            }

            void Append(SteamApp app)
            {
                snapshot?.InitializeRow(app, account == null);
                batch.Add(app);
                if (batch.Count == batchSize)
                {
                    Flush();
                }
            }

            void Flush()
            {
                cancellationToken.ThrowIfCancellationRequested();
                initializing = false;
                if (account == null)
                {
                    onBatch(batch);
                }
                else
                {
                    // Mirror SteamworksLocalApiServiceImpl.OwnsApps without querying ownership twice.
                    checkSession!();

                    // A batch contains at most 128 rows. Sort their indices on the
                    // stack, preserving input order for equal names as OrderBy does.
                    Span<int> order = stackalloc int[batch.Count];
                    for (int i = 0; i < order.Length; i++)
                    {
                        order[i] = i;
                    }

                    order.Sort(byName!);
                    var owned = new SteamApp[batch.Count];
                    for (int i = 0; i < order.Length; i++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var app = owned[i] = batch[order[i]];
                        if (account.IsAppInstalled(app.AppId))
                        {
                            app.State = 4;
                        }

                        if (string.IsNullOrEmpty(app.InstalledDir))
                        {
                            app.InstalledDir = account.GetAppInstallDir(app.AppId);
                        }

                        app.Type = Enum.TryParse<SteamAppType>(account.GetAppData(app.AppId, "type"), true, out var type)
                            ? type : SteamAppType.Unknown;
                    }

                    onBatch(owned);
                }

                initializing = true;
                batch.Clear();
                cancellationToken.ThrowIfCancellationRequested();
            }
        }
    }

    // Attach before raising the real event. ReactiveUI still handles equality checks,
    // change suppression, batching and notifications for other subscribers as usual.
    private static void AttachPendingObservers(SteamApp app)
    {
        lock (Pending)
        {
            if (Pending.TryGetValue(app, out var group))
            {
                app.PropertyChanged += group.Handlers;
                group.Attached = true;
                group.Handlers = null;
                Pending.Remove(app);
            }
        }
    }

    private sealed class PendingObservers
    {
        internal PropertyChangedEventHandler? Handlers { get; set; }

        internal bool Attached { get; set; }
    }

    private sealed class DisplaySubscription(SteamApp app, PendingObservers group, PropertyChangedEventHandler handler) : IDisposable
    {
        private bool disposed;

        public void Dispose()
        {
            lock (Pending)
            {
                if (this.disposed)
                {
                    return;
                }

                this.disposed = true;
                if (group.Attached)
                {
                    app.PropertyChanged -= handler;
                }
                else
                {
                    group.Handlers -= handler;
                    if (group.Handlers is null)
                    {
                        Pending.Remove(app);
                    }
                }
            }
        }
    }
}
#endif
