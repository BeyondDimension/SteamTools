namespace BD.WTTS.Services.Implementation;

/// <summary>
/// 每个加速服务共享一个回收定时器。淘汰只阻止新的借用，已开始的转发（包括响应体）可以继续。
/// </summary>
sealed class HttpHandlerPool : IDisposable
{
    static readonly TimeSpan maxLifetime = TimeSpan.FromSeconds(100);

    readonly record struct Key(string Domain, IDomainConfig Config)
    {
        public bool Equals(Key other) => ReferenceEquals(Config, other.Config) &&
            string.Equals(Domain, other.Domain, StringComparison.OrdinalIgnoreCase);

        public override int GetHashCode() => HashCode.Combine(
            StringComparer.OrdinalIgnoreCase.GetHashCode(Domain), RuntimeHelpers.GetHashCode(Config));
    }

    sealed class Entry(Key key, HttpMessageHandler handler, long now)
    {
        int references = 1; // 连接池本身持有一个引用。
        public readonly Key Key = key;
        public readonly HttpMessageHandler Handler = handler;
        public readonly long Created = now;
        public long LastUsed = now;

        public void Retain() => Interlocked.Increment(ref references);

        public void Release()
        {
            if (Interlocked.Decrement(ref references) == 0)
                Handler.Dispose();
        }
    }

    sealed class Lease(Entry entry) : ReverseProxyHttpClient(entry.Handler, disposeHandler: false)
    {
        Entry? owner = entry;

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
                Interlocked.Exchange(ref owner, null)?.Release();
        }
    }

    readonly Lock sync = new();
    readonly Dictionary<Key, LinkedListNode<Entry>> entries = new();
    readonly LinkedList<Entry> usage = new();
    readonly Func<IDomainConfig, HttpMessageHandler> create;
    readonly int capacity;
    readonly TimeSpan idleTimeout;
    readonly Timer timer;
    bool disposed;

    public HttpHandlerPool(Func<IDomainConfig, HttpMessageHandler> create, int capacity = 256, TimeSpan? idleTimeout = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        this.create = create;
        this.capacity = capacity;
        this.idleTimeout = idleTimeout ?? TimeSpan.FromSeconds(30);
        // 工厂可能由第一个请求创建，不要让计时器保留它的执行上下文。
        using var suppression = ExecutionContext.SuppressFlow();
        timer = new Timer(_ => TrimIdle(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public ReverseProxyHttpClient Rent(string domain, IDomainConfig config)
    {
        var key = new Key(domain, config);
        Entry? retired = null;
        Entry entry;
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var now = Environment.TickCount64;
            entries.TryGetValue(key, out var node);
            // 定期轮换活跃连接池，重新解析 DNS、探测 HTTP/3。
            if (node != null && now - node.Value.Created < maxLifetime.TotalMilliseconds &&
                now - node.Value.LastUsed < idleTimeout.TotalMilliseconds)
            {
                entry = node.Value;
                entry.LastUsed = now;
                if (usage.Last != node)
                {
                    usage.Remove(node);
                    usage.AddLast(node);
                }
            }
            else
            {
                entry = new Entry(key, create(config), now);
                if (node != null || entries.Count >= capacity)
                    retired = Remove(node ?? usage.First!);
                if (entries.Count == 0)
                    timer.Change(idleTimeout, idleTimeout);
                entries.Add(key, usage.AddLast(entry));
            }
            entry.Retain();
        }
        retired?.Release();
        return new Lease(entry);
    }

    Entry Remove(LinkedListNode<Entry> node)
    {
        usage.Remove(node);
        entries.Remove(node.Value.Key);
        return node.Value;
    }

    void TrimIdle()
    {
        List<Entry>? retired = null;
        lock (sync)
        {
            if (disposed)
                return;
            var now = Environment.TickCount64;
            while (usage.First is { } first && now - first.Value.LastUsed >= idleTimeout.TotalMilliseconds)
                (retired ??= []).Add(Remove(first));
            if (entries.Count == 0)
                timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
        if (retired != null)
            foreach (var entry in retired)
                entry.Release();
    }

    public void Dispose()
    {
        lock (sync)
        {
            if (disposed)
                return;
            disposed = true;
            timer.Dispose();
            entries.Clear();
        }
        foreach (var entry in usage)
            entry.Release();
        usage.Clear();
    }
}
