using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia.Threading;
using BD.SteamClient.Enums;
using BD.SteamClient.Models;

namespace BD.WTTS.UI.ViewModels;

/// <summary>
/// One background reader owns the sorted snapshot. While Steam is reading the inventory,
/// show an initial batch, periodic progress and the final batch without queuing the intervening
/// change sets or replaying individual inserts on the UI thread.
/// </summary>
internal sealed class GameLibraryProjection : IDisposable
{
    readonly IObservableCache<SteamApp, uint> source;
    readonly Action<IReadOnlyDictionary<SteamAppType, int>> publishCounts;
    readonly IDisposable subscription;
    readonly object gate = new();
    readonly InventoryRows rows;
    readonly List<SteamApp> sorted = new();
    // The unfiltered view can use sorted directly. Allocate a second list of
    // references only when a predicate actually excludes a game.
    readonly List<SteamApp> matches = new();
    bool filtered;
    readonly Dictionary<SteamAppType, int> counts = new();

    Func<SteamApp, bool>? filter;
    IComparer<SteamApp>? order;
    bool reload = true, resort = true, refilter = true, running;
    // Download progress and multi-edit changes are usually small. Keep two bounded
    // sets of IDs, so a refresh never retains an old SteamApp or a whole change set.
    const int MaxIncremental = 32;
    HashSet<uint> pending = [];
    HashSet<uint> changed = [];
    long nextProgress;
    int revision;
    volatile bool disposed;

    internal GameLibraryProjection(SteamConnectService steam, Action<IReadOnlyDictionary<SteamAppType, int>> publishCounts, InventoryRows rows)
        : this(steam.SteamApps, () => steam.IsLoadingGameList, publishCounts, rows, steam.SteamAppUpdates)
    {
    }

    internal GameLibraryProjection(IObservableCache<SteamApp, uint> source, Func<bool> isLoading,
        Action<IReadOnlyDictionary<SteamAppType, int>> publishCounts, InventoryRows? rows = null,
        IObservable<IChangeSet<SteamApp, uint>>? updates = null)
    {
        this.source = source;
        this.publishCounts = publishCounts;
        this.rows = rows ?? new();
        // Subscribe before taking the initial snapshot so an edit during navigation is never lost.
        subscription = (updates ?? source.Connect()).Subscribe(changes =>
        {
            lock (gate)
            {
                if (!reload)
                {
                    if (changes.Count > MaxIncremental)
                        reload = true;
                    else
                    {
                        foreach (var change in changes)
                        {
                            pending.Add(change.Key);
                            if (pending.Count <= MaxIncremental)
                                continue;

                            reload = true;
                            break;
                        }
                    }
                }

                if (isLoading())
                {
                    var now = Environment.TickCount64;
                    if (now < nextProgress && changes.Removes == 0)
                        return;
                    nextProgress = now + 350;
                }
                RequestUpdate();
            }
        });
    }

    internal ReadOnlyObservableCollection<SteamApp> Items => rows.View;

    internal void SetView(Func<SteamApp, bool> predicate, IComparer<SteamApp> comparer)
    {
        lock (gate)
        {
            refilter = true;
            filter = predicate;
            resort |= order != comparer;
            order = comparer;
            RequestUpdate();
        }
    }

    internal void FinishLoading()
    {
        lock (gate)
        {
            nextProgress = 0;
            if (reload || pending.Count != 0)
                RequestUpdate();
        }
    }

    void RequestUpdate()
    {
        revision++;
        if (running || filter == null || disposed)
            return;

        running = true;
        _ = Task.Run(UpdateAsync);
    }

    async Task UpdateAsync()
    {
        while (true)
        {
            Func<SteamApp, bool> predicate;
            IComparer<SteamApp> comparer;
            bool readAll, sort, filterAll;
            int version;
            lock (gate)
            {
                if (disposed)
                    return;
                version = revision;
                predicate = filter!;
                comparer = order!;
                readAll = reload;
                sort = resort;
                filterAll = refilter || readAll || sort;
                (changed, pending) = (pending, changed);
                pending.Clear();
                reload = resort = refilter = false;
            }

            try
            {
                // Never acquire the cache lock under gate. Connect callbacks run under the cache lock.
                if (readAll)
                {
                    sorted.Clear();
                    sorted.AddRange(source.Items);
                    ReleaseExcess(sorted, sorted.Count);
                }
                else if (changed.Count != 0)
                {
                    // Refreshed objects may already have new sort keys. Remove them
                    // all before doing any binary search in the remaining sequence.
                    RemoveChanged(sorted);
                    if (!filterAll && filtered)
                        RemoveChanged(matches);

                    foreach (var id in changed)
                    {
                        var app = source.Lookup(id);
                        if (!app.HasValue)
                            continue;

                        if (!filterAll)
                        {
                            if (!predicate(app.Value))
                                StartFiltering(sorted.Count);
                            else if (filtered)
                                InsertRow(matches, app.Value, comparer);
                        }
                        InsertRow(sorted, app.Value, sort ? null : comparer);
                    }
                    if (!filterAll && filtered && matches.Count == sorted.Count)
                    {
                        matches.Clear();
                        filtered = false;
                    }
                }

                if (sort || readAll)
                    GameListDisplayHelper.SortInventory(sorted, comparer);

                if (readAll || changed.Count != 0)
                    CountTypes();

                if (filterAll)
                {
                    matches.Clear();
                    filtered = false;
                    ReleaseExcess(matches, sorted.Count);
                    for (var i = 0; i < sorted.Count; i++)
                    {
                        // Do not finish an obsolete full-library search while new input waits.
                        // A single edit can also supersede this pass, in which case the next
                        // update must rebuild the partially populated list before publishing it.
                        if ((i & 63) == 0 && (disposed || version != Volatile.Read(ref revision)))
                        {
                            lock (gate) refilter = true;
                            break;
                        }

                        var app = sorted[i];
                        if (!predicate(app))
                            StartFiltering(i);
                        else if (filtered)
                        {
                            if (matches.Count >= 1024 && sorted.Count > matches.Capacity)
                                matches.EnsureCapacity(sorted.Count);
                            matches.Add(app);
                        }
                    }
                }

                if (!disposed && version == Volatile.Read(ref revision))
                {
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (disposed || version != Volatile.Read(ref revision))
                            return;
                        rows.Apply(filtered ? matches : sorted, sorted.Count);
                        publishCounts(counts);
                    }).GetTask().ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                lock (gate) reload = true;
                Log.Error(nameof(GameLibraryProjection), ex, "Failed to update the Steam library view.");
            }

            lock (gate)
            {
                if (revision == version || disposed)
                {
                    running = false;
                    return;
                }
            }
        }
    }

    void StartFiltering(int includedPrefix)
    {
        if (filtered) return;
        filtered = true;
        if (includedPrefix >= 1024)
            matches.EnsureCapacity(sorted.Count);
        matches.AddRange(CollectionsMarshal.AsSpan(sorted)[..includedPrefix]);
    }

    void CountTypes()
    {
        // SteamAppType has a byte backing type. A single in-place edit can
        // change it, so recount without keeping a per-game map of old values.
        Span<int> totals = stackalloc int[byte.MaxValue + 1];
        totals.Clear();
        foreach (var app in sorted)
            totals[(byte)app.Type]++;
        counts.Clear();
        for (var i = 0; i < totals.Length; i++)
            if (totals[i] != 0)
                counts[(SteamAppType)i] = totals[i];
    }

    void RemoveChanged(List<SteamApp> items)
    {
        if (changed.Count > 1)
        {
            items.RemoveAll(app => changed.Contains(app.AppId));
            return;
        }

        var id = changed.First();
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i].AppId != id) continue;
            items.RemoveAt(i);
            break;
        }
    }

    static void InsertRow(List<SteamApp> items, SteamApp next, IComparer<SteamApp>? comparer)
    {
        var position = comparer == null ? items.Count : items.BinarySearch(next, comparer);
        items.Insert(position < 0 ? ~position : position, next);
    }

    // A search returning no results should not throw away capacity, but switching accounts should.
    static void ReleaseExcess(List<SteamApp> items, int librarySize)
    {
        if (items.Capacity > 4096 && librarySize < items.Capacity / 4)
            items.Capacity = Math.Max(items.Count, librarySize);
    }

    public void Dispose()
    {
        disposed = true;
        subscription.Dispose();
    }

    // Keep a stable ItemsSource. Single adds, removes and replacements preserve realized covers;
    // only a large reorder or filter change needs a Reset.
    internal sealed class InventoryRows : ObservableCollection<SteamApp>
    {
        internal InventoryRows() => View = new(this);

        internal ReadOnlyObservableCollection<SteamApp> View { get; }

        internal void Apply(List<SteamApp> next, int librarySize)
        {
            if (Items is List<SteamApp> backing && Count <= librarySize)
                ReleaseExcess(backing, librarySize);
            var prefix = 0;
            int end = Math.Min(Count, next.Count);
            while (prefix < end && ReferenceEquals(this[prefix], next[prefix]))
                prefix++;

            if (prefix == end && Count == next.Count)
                return;

            var suffix = 0;
            while (suffix < end - prefix && ReferenceEquals(this[Count - 1 - suffix], next[next.Count - 1 - suffix]))
                suffix++;
            if (prefix + suffix == end)
            {
                if (next.Count == Count + 1) { Insert(prefix, next[prefix]); return; }
                if (next.Count == Count - 1) { RemoveAt(prefix); return; }
            }
            if (Count == next.Count && prefix + suffix == Count - 1)
            {
                this[prefix] = next[prefix];
                return;
            }
            if (Count == next.Count)
            {
                var last = Count - suffix - 1;
                if (ReferenceEquals(this[prefix], next[last]) && SameRange(next, prefix + 1, prefix, last - prefix))
                {
                    Move(prefix, last);
                    return;
                }
                if (ReferenceEquals(this[last], next[prefix]) && SameRange(next, prefix, prefix + 1, last - prefix))
                {
                    Move(last, prefix);
                    return;
                }
            }

            CheckReentrancy();
            Items.Clear();
            if (Items is List<SteamApp> list)
            {
                ReleaseExcess(list, librarySize);
                list.AddRange(next);
            }
            else
                foreach (var item in next) Items.Add(item);
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }

        bool SameRange(List<SteamApp> next, int from, int to, int length)
        {
            for (int i = 0; i < length; i++)
                if (!ReferenceEquals(this[from + i], next[to + i]))
                    return false;
            return true;
        }
    }
}
