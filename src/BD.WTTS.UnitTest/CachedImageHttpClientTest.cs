using System.Net;
using System.Net.Http;
using BD.Common.Services;
using BD.WTTS.Repositories.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ClientFactory = System.Net.Http.Client.IHttpClientFactory;

namespace BD.WTTS.UnitTest;

[NonParallelizable]
public sealed class CachedImageHttpClientTest
{
    const string Cover = "https://image.example.test/123/library_600x900.jpg";
    static readonly byte[] Jpeg = Convert.FromHexString("FFD8FFE000104A46494600010100000100010000FFD9");

    [Test]
    public async Task CacheHitReturnsIndependentStreamsWithoutCallingTransport()
    {
        using var env = new Fixture { Cached = Jpeg };
        using var first = await env.Fetch();
        using var second = await env.Fetch();
        Assert.That(first, Is.Not.Null);
        Assert.That(second, Is.Not.SameAs(first));
        Assert.That(first!.ReadByte(), Is.EqualTo(255));
        Assert.That(second!.Position, Is.Zero);
        Assert.That(second.ToArray(), Is.EqualTo(Jpeg));
        Assert.That(second.CanWrite, Is.False);
        Assert.That(env.Handler.Sent, Is.Zero);
        Assert.That(env.Saved, Is.Empty);
    }

#if WINDOWS
    [Test]
    public async Task VisibleCoversShareOnlyAnInFlightConnectivityCheck()
    {
        using var env = new Fixture();
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var probes = 0;
        env.Probe = () =>
        {
            Interlocked.Increment(ref probes);
            started.TrySetResult();
            return answer.Task;
        };

        var covers = Enumerable.Range(0, 20).Select(i => env.Fetch(url:
            new BD.SteamClient.Models.SteamApp((uint)(1000 + i)).LibraryGridUrl)).ToArray();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        answer.SetResult(false);
        var results = await Task.WhenAll(covers).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.That(results, Is.All.Null);
        Assert.That(probes, Is.EqualTo(1));
        env.Probe = () => Task.FromResult(true);
        using var next = await env.Fetch(url: new BD.SteamClient.Models.SteamApp(1000).LibraryGridUrl);
        Assert.That(next?.ToArray(), Is.EqualTo(Jpeg));
    }

    [Test]
    public async Task DisconnectedSteamCoverChecksCacheAndRetriesImmediatelyAfterReconnection()
    {
        using var env = new Fixture { Connected = false };
        var url = new BD.SteamClient.Models.SteamApp(1000127).LibraryGridUrl;
        using var offline = await env.Fetch(url: url);
        Assert.That(offline, Is.Null);
        Assert.That(env.Handler.Sent, Is.Zero);
        env.Cached = Jpeg;
        using var local = await env.Fetch(url: url);
        Assert.That(local!.ToArray(), Is.EqualTo(Jpeg));
        Assert.That(env.Handler.Sent, Is.Zero);
        env.Cached = null;
        env.Connected = true;
        using var online = await env.Fetch(url: url);
        Assert.That(online!.ToArray(), Is.EqualTo(Jpeg));
        Assert.That(env.Handler.Sent, Is.EqualTo(1));
        env.Cached = null;
        env.Connected = false;
        using var loopback = await env.Fetch(url: "http://localhost/cover.jpg");
        Assert.That(loopback!.ToArray(), Is.EqualTo(Jpeg));
        Assert.That(env.Handler.Sent, Is.EqualTo(2));
    }
#endif

    [TestCase(HttpStatusCode.OK, true, true)]
    [TestCase(HttpStatusCode.NotFound, true, false)]
    [TestCase(HttpStatusCode.OK, false, false)]
    public async Task ReplacesCorruptCacheOnlyWithValidImageAndDisposesResponse(
        HttpStatusCode status, bool validPayload, bool success)
    {
        using var env = new Fixture { Cached = "bad cache"u8.ToArray() };
        var payload = new TrackedBytes(validPayload ? Jpeg : "<html>Error</html>"u8.ToArray());
        env.Handler.Respond = (_, _) => Task.FromResult(new HttpResponseMessage(status) { Content = payload });
        using var first = await env.Fetch();
        Assert.That(env.Handler.Sent, Is.EqualTo(1));
        Assert.That(payload.Disposed, Is.True);
        Assert.That(first?.ToArray(), Is.EqualTo(success ? Jpeg : null));
        Assert.That(env.Saved, Has.Count.EqualTo(success ? 1 : 0));
        if (success)
        {
            Assert.That(env.Saved[0], Is.EqualTo(Jpeg));
            Assert.That(env.SavedUri, Is.EqualTo(Cover));
            Assert.That(env.Headers, Is.EqualTo("image/jpeg,image/png|WattToolkit/Test"));
            using var next = await env.Fetch();
            Assert.That(next!.ToArray(), Is.EqualTo(Jpeg));
            Assert.That(env.Handler.Sent, Is.EqualTo(1));
        }
    }

    [Test]
    public async Task ADeclaredImageLengthDoesNotRequireAnotherCopyForCaching()
    {
        using var env = new Fixture();
        using var warmup = await env.Fetch();
        env.Cached = null;
        var payload = new byte[1024 * 1024];
        Jpeg.CopyTo(payload, 0);
        env.Handler.Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(payload),
        });
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var pending = env.Fetch();
        var cost = GC.GetAllocatedBytesForCurrentThread() - allocated;
        // The fixture is entirely synchronous, including the in-memory cache.
        Assert.That(pending.IsCompletedSuccessfully, Is.True);
        using var image = await pending;
        Assert.That(image?.Length, Is.EqualTo(payload.Length));
        Assert.That(env.Cached, Is.EqualTo(payload));
        Assert.That(cost, Is.LessThan(payload.Length + 128 * 1024));
    }

    [Test]
    public async Task TruncatedCoverIsNotWrittenToCache()
    {
        using var env = new Fixture();
        var payload = new ByteArrayContent(Jpeg);
        payload.Headers.ContentLength = Jpeg.Length + 32;
        env.Handler.Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = payload });
        using var image = await env.Fetch();
        Assert.That(image, Is.Null);
        Assert.That(env.Saved, Is.Empty);
    }

    [Test]
    public async Task CacheFailureDoesNotHideAValidImage()
    {
        using var env = new Fixture { FailingCache = true };
        using var image = await env.Fetch();
        Assert.That(image?.ToArray(), Is.EqualTo(Jpeg));
        Assert.That(env.Handler.Sent, Is.EqualTo(1));
    }

    [Test]
    public async Task SharedFetchCancelsOnlyWhenTheLastCardLeaves()
    {
        using var env = new Fixture();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        env.Handler.Respond = async (_, token) =>
        {
            using var registration = token.Register(() => cancelled.TrySetResult());
            ready.TrySetResult();
            await finish.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            return Success();
        };
        using var firstLifetime = new CancellationTokenSource();
        var first = env.Fetch(firstLifetime.Token);
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var second = env.Fetch();
        firstLifetime.Cancel();
        Assert.That(await first.WaitAsync(TimeSpan.FromSeconds(3)), Is.Null);
        Assert.That(cancelled.Task.IsCompleted, Is.False);
        Assert.That(env.Handler.Sent, Is.EqualTo(1));
        finish.SetResult();
        using var image = await second.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.That(image!.ToArray(), Is.EqualTo(Jpeg));

        var lastRequest = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        env.Cached = null;
        env.Handler.Respond = async (_, token) =>
        {
            using var registration = token.Register(() => cancelled.TrySetResult());
            lastRequest.TrySetResult();
            await Task.Delay(TimeSpan.FromSeconds(5), token);
            return Success();
        };
        using var lastLifetime = new CancellationTokenSource();
        var last = env.Fetch(lastLifetime.Token);
        await lastRequest.Task.WaitAsync(TimeSpan.FromSeconds(3));
        lastLifetime.Cancel();
        Assert.That(await last.WaitAsync(TimeSpan.FromSeconds(3)), Is.Null);
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(3));
        env.Handler.Respond = (_, _) => Task.FromResult(Success());
        using var again = await env.Fetch();
        Assert.That(again!.ToArray(), Is.EqualTo(Jpeg));
        Assert.That(env.Handler.Sent, Is.EqualTo(3));
    }

    [Test]
    public async Task BoundsConcurrentDownloadsAndCancelsQueuedCovers()
    {
        using var env = new Fixture();
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        env.Handler.Respond = async (_, token) =>
        {
            await pending.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            return Success();
        };
        using var lifetime = new CancellationTokenSource();
        var frames = Enumerable.Range(0, 96).Select(i => env.Fetch(lifetime.Token, Cover + "?index=" + i)).ToArray();
        try
        {
            Assert.That(env.Handler.Sent, Is.InRange(1, 24));
        }
        finally
        {
            lifetime.Cancel();
            pending.TrySetResult();
        }

        var results = await Task.WhenAll(frames).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.That(results, Is.All.Null);
        Assert.That(env.Saved, Is.Empty);
        Assert.That(env.Handler.Sent, Is.LessThanOrEqualTo(24));
    }

    static HttpResponseMessage Success() => new(HttpStatusCode.OK) { Content = new ByteArrayContent(Jpeg) };

    sealed class TrackedBytes(byte[] bytes) : ByteArrayContent(bytes)
    {
        public bool Disposed { get; private set; }
        protected override void Dispose(bool disposing)
        {
            if (disposing) Disposed = true;
            base.Dispose(disposing);
        }
    }

    sealed class Transport : HttpMessageHandler
    {
        public int Sent;
        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Respond = (_, _) => Task.FromResult(Success());
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Interlocked.Increment(ref Sent);
            return Respond(request, token);
        }
    }

    sealed class Fixture : IDisposable
    {
        readonly HttpClient client;
        readonly ServiceProvider provider;
        readonly IImageHttpClientService images;
        public Transport Handler { get; } = new();
        public List<byte[]> Saved { get; } = [];
        public byte[]? Cached { get; set; }
        public string? SavedUri { get; private set; }
        public string? Headers { get; private set; }
        public bool FailingCache { get; init; }
        public bool Connected { get; set; } = true;
        public Func<Task<bool>>? Probe { get; set; }

        public Fixture()
        {
            client = new(Handler);
            var factory = new Mock<ClientFactory>();
            factory.Setup(f => f.CreateClient(It.IsAny<string>(), It.IsAny<HttpHandlerCategory>())).Returns(client);
            var platform = new Mock<IHttpPlatformHelperService>();
            platform.SetupGet(s => s.UserAgent).Returns("WattToolkit/Test");
            platform.SetupGet(s => s.AcceptImages).Returns("image/jpeg,image/png");
            platform.Setup(s => s.IsConnectedAsync()).Returns(() => Probe?.Invoke() ?? Task.FromResult(Connected));
            var cache = new Mock<IRequestCacheRepository>();
            cache.Setup(s => s.FetchAsync(It.IsAny<HttpRequestMessage>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns(() => FailingCache ? Task.FromException<byte[]?>(new IOException()) : Task.FromResult(Cached));
            cache.Setup(s => s.SaveImageAsync(It.IsAny<HttpRequestMessage>(), It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
                .Returns<HttpRequestMessage, byte[], CancellationToken>((request, bytes, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    if (FailingCache) throw new IOException();
                    SavedUri = IRequestCacheRepository.GetOriginalRequestUri(request);
                    Headers = string.Join(",", request.Headers.Accept) + "|" + request.Headers.UserAgent;
                    Cached = bytes;
                    Saved.Add(bytes);
                    return Task.CompletedTask;
                });
            provider = new ServiceCollection()
                .AddSingleton<Microsoft.Extensions.Logging.ILoggerFactory>(NullLoggerFactory.Instance)
                .AddSingleton(factory.Object).AddSingleton(platform.Object).AddSingleton(cache.Object)
                .TryImageHttpClientService().BuildServiceProvider();
            images = provider.GetRequiredService<IImageHttpClientService>();
        }

        public Task<MemoryStream?> Fetch(CancellationToken token = default, string url = Cover) =>
            images.GetImageMemoryStreamAsync(url, cache: true, cacheFirst: true, cancellationToken: token);

        public void Dispose()
        {
            provider.Dispose();
            client.Dispose();
        }
    }
}
