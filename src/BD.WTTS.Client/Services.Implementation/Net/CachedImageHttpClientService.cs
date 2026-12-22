using System.IO.FileFormats;
using ClientFactory = System.Net.Http.Client.IHttpClientFactory;
using static System.Net.Http.IImageHttpClientService;

namespace BD.WTTS.Services.Implementation;

/// <summary>Cache-first covers use the existing disk cache and shared HTTP transport.</summary>
sealed class CachedImageHttpClientService(
    ILoggerFactory logs,
    IHttpPlatformHelperService platform,
    ClientFactory factory,
    IRequestCacheRepository? repository = null) : IImageHttpClientService
{
    readonly ImageHttpClientService otherImages = new(logs, platform, factory);
    readonly Lazy<HttpClient> transport = new(() => factory.CreateClient(TAG, HttpHandlerCategory.Default));
    readonly ILogger logger = logs.CreateLogger(TAG);
    // One grid viewport and adjacent rows can be in flight together.
    readonly SemaphoreSlim downloads = new(24);
    readonly Dictionary<string, Pending> requests = new(StringComparer.Ordinal);
#if WINDOWS
    static readonly string SteamCoverHost = new Uri(BD.SteamClient.Constants.SteamApiUrls.STEAMAPP_LIBRARY_URL).Host;
    Task<bool>? connectivity;

    Task<bool> CheckConnectivityAsync()
    {
        // Windows can enumerate adapters synchronously. Share only outstanding
        // work across a viewport, so a reconnect is visible on the next request.
        lock (requests)
        {
            if (connectivity is not { IsCompleted: false })
                connectivity = Task.Run(platform.IsConnectedAsync);
            return connectivity;
        }
    }
#endif

    // Each card owns its stream position. The underlying unmodified bytes and the
    // transfer are shared only until the last waiting card leaves or receives them.
    sealed class Pending
    {
        public readonly CancellationTokenSource Lifetime = new();
        public readonly Lazy<Task<byte[]?>> Result;
        public int Users;

        public Pending(CachedImageHttpClientService service, string url)
            => Result = new(() => service.ReadAsync(url, Lifetime.Token));
    }

    public Task<MemoryStream?> GetImageMemoryStreamAsync(string requestUri, bool isPolly = true,
        bool cache = false, bool cacheFirst = false, HttpHandlerCategory category = DefaultHttpHandlerCategory,
        CancellationToken cancellationToken = default)
    {
        if (!cache || !cacheFirst || category != HttpHandlerCategory.UserInitiated || repository == null)
            return otherImages.GetImageMemoryStreamAsync(requestUri, isPolly, cache, cacheFirst, category, cancellationToken);

        return !cancellationToken.IsCancellationRequested && String2.IsHttpUrl(requestUri)
            ? GetCachedAsync(requestUri, cancellationToken)
            : Task.FromResult<MemoryStream?>(null);
    }

    async Task<MemoryStream?> GetCachedAsync(string url, CancellationToken token)
    {
        Pending pending;
        lock (requests)
        {
            if (!requests.TryGetValue(url, out pending!))
                requests.Add(url, pending = new(this, url));
            pending.Users++;
        }

        var task = pending.Result.Value;
        var released = false;
        // Remove a cancelled waiter immediately. Waiting for an async continuation here
        // lets just-freed transfer slots dispatch other cards from the discarded view.
        using var registration = token.Register(Release);
        try
        {
            var bytes = await task.WaitAsync(token).ConfigureAwait(false);
            return bytes == null || token.IsCancellationRequested ? null : new MemoryStream(bytes, writable: false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            Release();
        }

        void Release()
        {
            bool last;
            lock (requests)
            {
                if (released)
                    return;
                released = true;
                last = --pending.Users == 0;
                if (last)
                    requests.Remove(url);
            }

            if (last)
            {
                using var lifetime = pending.Lifetime;
                if (!task.IsCompleted)
                    lifetime.Cancel();
            }
        }
    }

    async Task<byte[]?> ReadAsync(string url, CancellationToken token)
    {
        try
        {
            using var request = new ImageHttpClientService.ImageHttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Accept.ParseAdd(platform.AcceptImages);
            request.Headers.UserAgent.ParseAdd(platform.UserAgent);

            // RequestCacheRepository derives its key from the original URI and headers.
            // A disk hit must not queue behind network requests for other covers.
            try
            {
                var cached = await repository!.FetchAsync(request, string.Empty, token).ConfigureAwait(false);
                if (IsImage(cached))
                    return cached;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogDebug(ex, "Could not read the cached image.");
            }

#if WINDOWS
            // Only the remote Steam CDN needs an external adapter. The Windows
            // helper allows VPNs and unknown routes, and never caches a disconnect.
            if (request.RequestUri?.Host == SteamCoverHost && !await CheckConnectivityAsync().WaitAsync(token).ConfigureAwait(false))
                return null;
#endif
            await downloads.WaitAsync(token).ConfigureAwait(false);
            try
            {
                token.ThrowIfCancellationRequested();
                // The generic rate-limited handler creates a queue and several copies of
                // the body per request. Here the semaphore and cache belong to all cards.
                using var response = await transport.Value.SendAsync(request,
                    HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                    return null;

                var bytes = await ReadBodyAsync(response.Content, token).ConfigureAwait(false);
                if (!IsImage(bytes))
                    return null;

                token.ThrowIfCancellationRequested();
                try
                {
                    await repository!.SaveImageAsync(request, bytes, token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogDebug(ex, "Could not cache the downloaded image.");
                }
                return bytes;
            }
            finally
            {
                downloads.Release();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not load the image.");
            return null;
        }
    }

    static async Task<byte[]> ReadBodyAsync(HttpContent content, CancellationToken token)
    {
        // Bound speculative allocation from the header. Chunked, compressed or very
        // large images still have the same general streaming fallback as before.
        if (content.Headers.ContentLength is > 0 and <= 8 * 1024 * 1024 and long length)
        {
            var stream = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var bytes = GC.AllocateUninitializedArray<byte>((int)length);
            await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
            return bytes;
        }

        return await content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
    }

    static bool IsImage(byte[]? bytes) => bytes is { Length: > 4 } && FileFormat.IsImage(bytes.AsMemory(), out _);
}
