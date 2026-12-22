using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Connections;

namespace BD.WTTS.UnitTest;

public sealed class AcceleratorLifetimeTest
{
    sealed class AdvancingClock : TimeProvider
    {
        DateTimeOffset now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Assert.That(dueTime, Is.GreaterThan(TimeSpan.Zero).And.LessThanOrEqualTo(TimeSpan.FromMilliseconds(int.MaxValue)));
            now += dueTime;
            return new Timer(callback, state, TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        }
    }

    [Test]
    public async Task RenewalWaitsTheFullLifetimeOfALongLivedCertificate()
    {
        var clock = new AdvancingClock();
        var expiry = clock.GetUtcNow().AddDays(300);
        await CertificateValidation.WaitForExpiryAsync(expiry, clock, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(clock.GetUtcNow(), Is.EqualTo(expiry));
    }

    [Test]
    public async Task StoppingCancelsPendingRenewal()
    {
        using var stopping = new CancellationTokenSource();
        var pending = CertificateValidation.WaitForExpiryAsync(DateTimeOffset.UtcNow.AddDays(300), TimeProvider.System, stopping.Token);
        stopping.Cancel();
        await Assert.CatchAsync<OperationCanceledException>(async () => await pending.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [TestCase("same.test/api/a", "same.test/other")]
    [TestCase("same.test/other", "same.test/api/a")]
    public void DomainCachePreservesPathOrderAndPort(string first, string second)
    {
        var api = new DomainConfig();
        var alternate = new DomainConfig();
        var common = new DomainConfig();
        var matcher = new DomainConfigMatcher(new SortedDictionary<DomainPattern, IDomainConfig>
        {
            [new("/^same[.]test/api/") { Order = 1 }] = api,
            [new("same.test:8443") { Order = 2 }] = alternate,
            [new("same.test") { Order = 3 }] = common,
            [new("/^same[.]test/other") { Order = 4 }] = alternate,
        });
        Assert.That(matcher.Match(first), Is.SameAs(first.Contains("/api/") ? api : common));
        Assert.That(matcher.Match(second), Is.SameAs(second.Contains("/api/") ? api : common));
        Assert.That(matcher.Match("SAME.test:8443/other"), Is.SameAs(alternate));
        Assert.That(matcher.Match("another.test/"), Is.Null);
        Assert.That(matcher.Match(first), Is.SameAs(first.Contains("/api/") ? api : common));
    }

    [TestCase(200, "text/html; charset=utf-8", "br", 1024, true)]
    [TestCase(200, "text/html", "", null, true)]
    [TestCase(206, "text/html", "gzip", 100, false)]
    [TestCase(200, "text/event-stream", "", null, false)]
    [TestCase(200, "application/octet-stream", "", null, false)]
    [TestCase(200, "text/html", "zstd", 100, false)]
    [TestCase(200, "text/html", "", 10_000_000, false)]
    public void OnlySmallHtmlCandidatesNeedBuffering(int status, string type, string encoding, int? length, bool expected)
        => Assert.That(ScriptResponseBuffer.CanBuffer(status, type, encoding, length), Is.EqualTo(expected));

    [Test]
    public async Task OversizedChunkedHtmlSwitchesToStreamingOnce()
    {
        using var sink = new MemoryStream();
        using var body = new ScriptResponseBuffer(sink);
        await body.WriteAsync("head"u8.ToArray());
        Assert.That(sink.Length, Is.Zero);
        var block = new byte[64 * 1024];
        for (int i = 0; i < 80; ++i)
        {
            block[0] = (byte)i;
            await body.WriteAsync(block.AsMemory());
        }
        await body.WriteAsync("tail"u8.ToArray(), 0, 4);
        Assert.That(body.Buffered, Is.Null);
        Assert.That(sink.Length, Is.EqualTo(80 * 65536 + 8));
        var bytes = sink.GetBuffer();
        for (int i = 0; i < 80; ++i)
            Assert.That(bytes[i * 65536 + 4], Is.EqualTo(i));
        Assert.That(bytes.AsSpan(0, 4).SequenceEqual("head"u8), Is.True);
        Assert.That(bytes.AsSpan((int)sink.Length - 4, 4).SequenceEqual("tail"u8), Is.True);
    }

    [Test]
    public async Task DecodeLimitStopsCompressedResponseExpansion()
    {
        using var content = new MemoryStream(new byte[9 * 1024 * 1024]);
        Assert.That(await ScriptResponseBuffer.ReadDecodedAsync(content, CancellationToken.None), Is.Null);
        Assert.That(content.Position, Is.LessThan(content.Length));
    }

    sealed class TrackingHandler : HttpMessageHandler
    {
        public int Disposals { get; private set; }
        public TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(Disposals != 0, this);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Disposals++;
                Released.TrySetResult();
            }
            base.Dispose(disposing);
        }
    }

    [Test]
    public async Task HandlerEvictionDrainsActiveDownloadsAndBoundsIdleDomains()
    {
        var handlers = new List<TrackingHandler>();
        using var pool = new HttpHandlerPool(_ =>
        {
            var handler = new TrackingHandler();
            handlers.Add(handler);
            return handler;
        }, capacity: 2);
        var config = new DomainConfig();
        using var download = pool.Rent("first.test", config);
        pool.Rent("first.test", config).Dispose();
        Assert.That(handlers, Has.Count.EqualTo(1));
        pool.Rent("second.test", config).Dispose();
        pool.Rent("third.test", config).Dispose();
        pool.Rent("fourth.test", config).Dispose();
        Assert.That(handlers[1].Disposals, Is.EqualTo(1));
        Assert.That(handlers[0].Disposals, Is.Zero);
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://first.test/");
        using var response = await download.SendAsync(request, CancellationToken.None);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        download.Dispose();
        Assert.That(handlers[0].Disposals, Is.EqualTo(1));
        pool.Dispose();
        Assert.That(handlers.Select(x => x.Disposals), Is.All.EqualTo(1));
        Assert.Throws<ObjectDisposedException>(() => pool.Rent("closed.test", config));
    }

    [Test]
    public void HandlerPoolIsolatesConfigsAndSharesConcurrentRequests()
    {
        int created = 0;
        using var pool = new HttpHandlerPool(_ =>
        {
            Interlocked.Increment(ref created);
            return new TrackingHandler();
        });
        var config = new DomainConfig();
        Parallel.For(0, 1000, i => pool.Rent(i % 2 == 0 ? "same.test" : "SAME.TEST", config).Dispose());
        pool.Rent("same.test", new DomainConfig()).Dispose();
        Assert.That(created, Is.EqualTo(2));
    }

    [Test]
    public async Task IdleHandlersAreDisposedWithoutMoreTrafficOrGc()
    {
        var handler = new TrackingHandler();
        using var pool = new HttpHandlerPool(_ => handler, idleTimeout: TimeSpan.FromMilliseconds(50));
        pool.Rent("idle.test", new DomainConfig()).Dispose();
        await handler.Released.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.That(handler.Disposals, Is.EqualTo(1));
    }

    sealed class Tunnel(PipeReader input, PipeWriter output) : IDuplexPipe
    {
        public PipeReader Input => input;
        public PipeWriter Output => output;
    }

    [Test]
    public async Task SplitConnectHeaderLeavesCoalescedTunnelPayloadUntouched()
    {
        var incoming = new Pipe();
        var outgoing = new Pipe();
        await using var connection = new DefaultConnectionContext
        {
            Transport = new Tunnel(incoming.Reader, outgoing.Writer),
        };
        var payload = new byte[48 * 1024];
        payload[0] = 0x16;
        payload[^1] = 42;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var received = new byte[payload.Length];
        await incoming.Writer.WriteAsync("CONNECT example.test:443 HTTP/1.1\r\nHost: exa"u8.ToArray());
        var accept = new HttpProxyMiddleware().InvokeAsync(async ctx =>
        {
            await ctx.Transport.Input.AsStream(leaveOpen: true).ReadExactlyAsync(received, timeout.Token);
        }, connection);
        await incoming.Writer.WriteAsync("mple\r\n\r\n"u8.ToArray().Concat(payload).ToArray());
        await incoming.Writer.CompleteAsync();
        await accept.WaitAsync(timeout.Token);
        Assert.That(received, Is.EqualTo(payload));
        await incoming.Reader.CompleteAsync();
        await outgoing.Writer.CompleteAsync();
        await outgoing.Reader.CompleteAsync();
    }

    [Test]
    public async Task EstablishedTunnelNeverWritesASecondHttpStatus()
    {
        var incoming = new Pipe();
        var outgoing = new Pipe();
        await using var connection = new DefaultConnectionContext
        {
            Transport = new Tunnel(incoming.Reader, outgoing.Writer),
        };
        await incoming.Writer.WriteAsync("CONNECT example.test:443 HTTP/1.1\r\nHost: example.test\r\n\r\n"u8.ToArray());
        await incoming.Writer.CompleteAsync();
        var proxy = new HttpProxyMiddleware();
        try
        {
            await proxy.InvokeAsync(_ => throw new IOException("upstream closed"), connection);
        }
        catch (IOException) { }
        await outgoing.Writer.CompleteAsync();
        using var reader = new StreamReader(outgoing.Reader.AsStream());
        Assert.That(await reader.ReadToEndAsync(), Is.EqualTo("HTTP/1.1 200 Connection Established\r\n\r\n"));
        await incoming.Reader.CompleteAsync();
    }

    [Test]
    public async Task OversizedConnectHeadersAreRejectedBeforeOpeningTunnel()
    {
        var incoming = new Pipe();
        var outgoing = new Pipe();
        await using var connection = new DefaultConnectionContext
        {
            Transport = new Tunnel(incoming.Reader, outgoing.Writer),
        };
        var request = "CONNECT example.test:443 HTTP/1.1\r\nX-Test: " + new string('x', 50_000) + "\r\n\r\n";
        await incoming.Writer.WriteAsync(Encoding.ASCII.GetBytes(request));
        await incoming.Writer.CompleteAsync();
        bool opened = false;
        await new HttpProxyMiddleware().InvokeAsync(_ =>
        {
            opened = true;
            return Task.CompletedTask;
        }, connection);
        await outgoing.Writer.CompleteAsync();
        using var reader = new StreamReader(outgoing.Reader.AsStream());
        Assert.That(opened, Is.False);
        Assert.That(await reader.ReadToEndAsync(), Does.StartWith("HTTP/1.1 4"));
        await incoming.Reader.CompleteAsync();
    }

    [Test]
    public async Task ClientHalfCloseStillReceivesTheReply()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var token = timeout.Token;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        await socket.ConnectAsync(listener.LocalEndpoint, token);
        using var upstream = await listener.AcceptSocketAsync(token);
        using var stream = new NetworkStream(socket);
        var input = new Pipe();
        var output = new Pipe();
        await input.Writer.WriteAsync("ping"u8.ToArray(), token);
        await input.Writer.CompleteAsync();
        var relay = TunnelRelay.CopyAsync(stream, new Tunnel(input.Reader, output.Writer), token);
        using var server = new NetworkStream(upstream);
        var buffer = new byte[4];
        await server.ReadExactlyAsync(buffer, token);
        Assert.That(buffer, Is.EqualTo("ping"u8.ToArray()));
        Assert.That(await server.ReadAsync(buffer, token), Is.Zero);
        await server.WriteAsync("pong"u8.ToArray(), token);
        upstream.Shutdown(SocketShutdown.Send);
        await relay.WaitAsync(token);
        await output.Writer.CompleteAsync();
        await output.Reader.AsStream().ReadExactlyAsync(buffer, token);
        Assert.That(buffer, Is.EqualTo("pong"u8.ToArray()));
        await input.Reader.CompleteAsync();
        await output.Reader.CompleteAsync();
    }

    [Test]
    public async Task TunnelCancellationIsObservedByBothCopies()
    {
        using var cancel = new CancellationTokenSource();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        await socket.ConnectAsync(listener.LocalEndpoint);
        using var upstream = await listener.AcceptSocketAsync();
        using var stream = new NetworkStream(socket);
        var input = new Pipe();
        var output = new Pipe();
        var relay = TunnelRelay.CopyAsync(stream, new Tunnel(input.Reader, output.Writer), cancel.Token);
        cancel.Cancel();
        await Assert.CatchAsync<OperationCanceledException>(async () => await relay.WaitAsync(TimeSpan.FromSeconds(3)));
        await input.Writer.CompleteAsync();
        await input.Reader.CompleteAsync();
        await output.Writer.CompleteAsync();
        await output.Reader.CompleteAsync();
    }

    [Test]
    public void FlowRatesDoNotOverflowOnFastLinks()
    {
        var flow = new FlowAnalyzer();
        Parallel.For(0, 4096, _ =>
        {
            flow.OnFlow(FlowType.Read, 1024 * 1024);
            flow.OnFlow(FlowType.Wirte, 512 * 1024);
        });
        var snapshot = flow.GetFlowStatistics();
        Assert.That(snapshot.TotalRead, Is.EqualTo(4294967296L));
        Assert.That(snapshot.TotalWrite, Is.EqualTo(2147483648L));
        Assert.That(snapshot.ReadRate, Is.EqualTo(4294967296d / 5));
        Assert.That(snapshot.WriteRate, Is.EqualTo(2147483648d / 5));
    }

    [Test]
    public void FlowAccountingDoesNotAllocatePerRead()
    {
        var flow = new FlowAnalyzer();
        flow.OnFlow(FlowType.Read, 1);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100_000; i++)
            flow.OnFlow(FlowType.Read, 1024);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.That(allocated, Is.LessThan(4096));
        Assert.That(flow.GetFlowStatistics().TotalRead, Is.EqualTo(102400001));
    }
}
