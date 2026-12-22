#if WINDOWS
namespace BD.WTTS.Services;

public sealed partial class SteamConnectService
{
    readonly InventoryMemoryBudget inventoryMemory = new();

    internal static event Action? LargeInventoryReplaced;

    internal static TimeSpan InventoryCheckDelay(bool visible, bool foreground)
    {
        var quiet = TimeSpan.FromSeconds(foreground ? 20 : visible ? 10 : 4);
        return mCurrent.IsValueCreated ? mCurrent.Value.inventoryMemory.CheckDelay(Environment.TickCount64, quiet) : quiet;
    }

    // The main window checks focus and input first. Never initialize Steam,
    // collect during loading, or trigger a collection from a search.
    internal static void ReleaseIdleInventoryMemory(bool visible, bool foreground)
    {
        if (!mCurrent.IsValueCreated) return;
        var steam = mCurrent.Value;
        if (steam.disposedValue || steam.IsLoadingGameList ||
            System.Runtime.GCSettings.LatencyMode == System.Runtime.GCLatencyMode.NoGCRegion)
            return;

        var info = GC.GetGCMemoryInfo();
        var unused = info.TotalCommittedBytes - (info.HeapSizeBytes - info.FragmentedBytes);
        if (steam.inventoryMemory.TryReserve(steam.SteamApps.Count, Environment.TickCount64,
            GC.GetTotalAllocatedBytes(), unused, visible, GC.CollectionCount(GC.MaxGeneration), foreground))
        {
            // An ordinary collection can leave large empty segments committed. Request their
            // release while idle. There is no periodic timer or working-set trim.
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        }
    }

    internal sealed class InventoryMemoryBudget
    {
        internal const int LargeReplacement = 25_000;
        const long MiB = 1024 * 1024;
        long? lastRelease;
        long lastAllocated;
        int replacedAt = -1;

        long RemainingCooldown(long now) => lastRelease is long last ? 120_000 - (now - last) : 0;

        // A second refresh can finish during cooldown. Keep its one-shot timer
        // instead of firing too early and losing the only idle check. Allow
        // for timer resolution when scheduling against the tick count.
        internal TimeSpan CheckDelay(long now, TimeSpan quiet)
        {
            var remaining = RemainingCooldown(now);
            return remaining > 0 && remaining + 50 > quiet.TotalMilliseconds
                ? TimeSpan.FromMilliseconds(remaining + 50) : quiet;
        }

        // A cleared library can still be counted as live by GetGCMemoryInfo
        // until the first full collection after replacement. Never hold its rows.
        internal void RecordReplacement(int previousCount, int fullCollections)
        {
            if (previousCount >= LargeReplacement)
                Volatile.Write(ref replacedAt, fullCollections);
        }

        internal bool TryReserve(int games, long now, long allocated, long unused, bool visible = false,
            int fullCollections = -1, bool foreground = false)
        {
            var replaced = fullCollections >= 0 && Volatile.Read(ref replacedAt) == fullCollections;
            var minimumGames = foreground ? LargeReplacement : 10_000;
            var minimumUnused = foreground ? 64 : visible ? 48 : 24;
            if (games < minimumGames || (!replaced && unused < minimumUnused * MiB) ||
                allocated - lastAllocated < 64 * MiB ||
                RemainingCooldown(now) > 0)
                return false;

            if (replaced)
                Interlocked.CompareExchange(ref replacedAt, -1, fullCollections);
            lastRelease = now;
            lastAllocated = allocated;
            return true;
        }
    }
}
#endif
