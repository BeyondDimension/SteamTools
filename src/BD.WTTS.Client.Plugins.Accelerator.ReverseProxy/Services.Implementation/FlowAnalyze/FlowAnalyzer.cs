// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

sealed class FlowAnalyzer : IFlowAnalyzer
{
    readonly FlowWindow reads = new();
    readonly FlowWindow writes = new();

    public void OnFlow(FlowType flowType, int length)
    {
        if (length > 0)
            (flowType == FlowType.Read ? reads : writes).Add(length);
    }

    public FlowStatistics GetFlowStatistics()
    {
        var read = reads.Snapshot();
        var write = writes.Snapshot();
        return new()
        {
            TotalRead = read.Total,
            TotalWrite = write.Total,
            ReadRate = read.Rate,
            WriteRate = write.Rate,
        };
    }

    // 5 秒滑动窗口。按 50 ms 汇总，内存和快照开销不随吞吐量增长。
    sealed class FlowWindow
    {
        const int seconds = 5;
        const int bucketMilliseconds = 50;
        readonly (long Tick, long Bytes)[] buckets = new (long, long)[seconds * 1000 / bucketMilliseconds];
        readonly Lock sync = new();
        long total;

        public void Add(int length)
        {
            lock (sync)
            {
                var tick = Environment.TickCount64 / bucketMilliseconds;
                ref var bucket = ref buckets[tick % buckets.Length];
                if (bucket.Tick != tick)
                    bucket = (tick, 0);
                bucket.Bytes += length;
                total += length;
            }
        }

        public (long Total, double Rate) Snapshot()
        {
            lock (sync)
            {
                var cutoff = Environment.TickCount64 / bucketMilliseconds - buckets.Length;
                long recent = 0;
                foreach (var bucket in buckets)
                    if (bucket.Tick > cutoff)
                        recent += bucket.Bytes;
                return (total, recent / (double)seconds);
            }
        }
    }
}
