using System.Net.Quic;
using HttpVersion = System.Net.HttpVersion;

// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

sealed partial class ReverseProxyHttpClientHandler
{
    // 与 TCP 共用加速规则和生命周期，按最终 authority 隔离 QUIC 连接及探测结果。
    static readonly HttpRequestOptionsKey<IPEndPoint> quicFallbackEndPoint = new(nameof(quicFallbackEndPoint));
    const int maxHttp3Routes = 128;
    readonly Dictionary<string, Http3Route> http3Routes = new(StringComparer.OrdinalIgnoreCase);

    async ValueTask<HttpResponseMessage?> TrySendHttp3Async(
        HttpRequestMessage request, Uri uri, CancellationToken cancellationToken)
    {
        // QUIC 不经过 ConnectCallback，无法复用 CONNECT/SOCKS 隧道或自定义 SNI。
        if (throughProxy || uri.Scheme != Uri.UriSchemeHttps ||
            !domainConfig.GetTlsSniPattern().WithDomain(uri.Host).Value.Equals(uri.Host, StringComparison.OrdinalIgnoreCase) ||
            !QuicConnection.IsSupported)
            return null;

        var required = request.Version.Major >= 3 && request.VersionPolicy != HttpVersionPolicy.RequestVersionOrLower;
        var safeToRetry = request.Content == null && (request.Method == HttpMethod.Get || request.Method == HttpMethod.Head);
        Http3Route? route;
        IPEndPoint? endpoint;
        Http3Route? evicted = null;
        lock (http3Routes)
        {
            if (!http3Routes.TryGetValue(uri.Authority, out route))
            {
                // 冷启动只允许一个无正文的读请求探测。其他请求直接走 TCP，避免阻塞或重放 POST。
                if (!required && (!safeToRetry || request.Version.Major < 3))
                    return null;
                if (http3Routes.Count >= maxHttp3Routes && !TryEvictRoute(out evicted))
                    return null;
                http3Routes.Add(uri.Authority, route = new Http3Route());
            }
            else if (route.Retired || (!required && route.EndPoint == null))
            {
                // 同一连接池内有探测正在进行或已经失败。
                return null;
            }
            route.Acquire();
            endpoint = route.EndPoint;
        }
        evicted?.Dispose();

        var probe = !required && endpoint == null;
        var version = request.Version;
        var policy = request.VersionPolicy;
        try
        {
            endpoint ??= await GetIPEndPointsAsync(new DnsEndPoint(uri.IdnHost, uri.Port), cancellationToken)
                .FirstOrDefaultAsync(cancellationToken);
            if (endpoint == null)
                return null;

            // 保留 Host 和未经重复规范化的路径。只允许此连接池发送 HTTP/3，TCP 回退交给原连接池。
            request.RequestUri = new Uri($"https://{endpoint}{uri.PathAndQuery}",
                new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true });
            request.Version = HttpVersion.Version30;
            request.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
            var response = await route.SendAsync(request, probe, cancellationToken);
            var reuse = CanReuseHttp3Route(response, endpoint.Port);
            lock (http3Routes)
            {
                route.Retired |= !reuse;
                route.EndPoint = endpoint;
            }
            return response;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && route.IsConnectionFailure(ex))
        {
            lock (http3Routes)
                route.EndPoint = null;
            if (required || !safeToRetry)
                throw;
            if (endpoint != null)
                request.Options.Set(quicFallbackEndPoint, endpoint);
            return null;
        }
        finally
        {
            request.RequestUri = uri;
            request.Version = version;
            request.VersionPolicy = policy;
            lock (http3Routes)
                route.Release();
        }
    }

    bool TryEvictRoute(out Http3Route? evicted)
    {
        evicted = null;
        string? evictedAuthority = null;
        foreach (var (authority, route) in http3Routes)
        {
            // 只有没有建立成功连接的失败路由可以立即淘汰。成功路由可能仍在向调用方流式返回响应体。
            if (route.Active != 0 || route.EndPoint != null ||
                (evicted != null && route.LastUsed >= evicted.LastUsed))
                continue;
            evicted = route;
            evictedAuthority = authority;
        }

        return evictedAuthority != null && http3Routes.Remove(evictedAuthority);
    }

    // SocketsHttpHandler 会缓存 Alt-Svc 并在重连时优先使用它，即使请求指定了 HTTP/3 Exact。
    // 仅复用仍指向加速器所选 IP 和端口的连接池，避免下次连接改用系统 DNS 或其他端口。
    internal static bool CanReuseHttp3Route(HttpResponseMessage response, int port)
    {
        if (!response.Headers.NonValidated.TryGetValues("Alt-Svc", out var values))
            return true;

        var expected = $"\":{port}\"";
        foreach (var value in values)
        {
            foreach (var item in value.Split(','))
            {
                var separator = item.IndexOf(';');
                var service = separator < 0 ? item : item[..separator];
                if (!System.Net.Http.Headers.NameValueHeaderValue.TryParse(service, out var alternative) ||
                    alternative.Name.Equals("clear", StringComparison.OrdinalIgnoreCase) ||
                    (alternative.Name == "h3" && alternative.Value != expected))
                    return false;
            }
        }
        return true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            lock (http3Routes)
            {
                foreach (var route in http3Routes.Values)
                    route.Dispose();
                http3Routes.Clear();
            }
        }
        base.Dispose(disposing);
    }

    sealed class Http3Route : IDisposable
    {
        readonly HttpMessageInvoker client;
        readonly Lock handshakeLock = new();
        CancellationTokenSource? probeTimeout;
        volatile bool receivedCertificate;
        public IPEndPoint? EndPoint { get; set; }
        public bool Retired { get; set; }
        public int Active { get; private set; }
        public long LastUsed { get; private set; }

        public Http3Route()
        {
            var handler = CreateSocketsHttpHandler(null);
            handler.ConnectTimeout = connectTimeout;
            handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, errors) =>
            {
                // QUIC 收到证书后便不再受首次探测时限约束。保持系统证书链和主机名校验。
                receivedCertificate = true;
                lock (handshakeLock)
                    probeTimeout?.CancelAfter(Timeout.InfiniteTimeSpan);
                return errors == SslPolicyErrors.None;
            };
            client = new HttpMessageInvoker(handler);
            LastUsed = Environment.TickCount64;
        }

        public void Acquire()
        {
            Active++;
            LastUsed = Environment.TickCount64;
        }

        public void Release() => Active--;

        public bool IsConnectionFailure(Exception error) => error switch
        {
            // 服务端拒绝 QUIC ALPN 也会报告 SecureConnectionError，证书校验失败则不允许降级。
            HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } => !receivedCertificate,
            HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError or HttpRequestError.VersionNegotiationError } => true,
            OperationCanceledException => true,
            _ => false,
        };

        public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, bool probe, CancellationToken cancellationToken)
        {
            if (!probe)
                return await client.SendAsync(request, cancellationToken);

            // MsQuic 清理未完成的握手可能额外耗时数秒，直接取消等待连接的请求。
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            lock (handshakeLock)
            {
                probeTimeout = timeout;
                timeout.CancelAfter(TimeSpan.FromSeconds(1));
            }
            try
            {
                return await client.SendAsync(request, timeout.Token);
            }
            finally
            {
                lock (handshakeLock)
                    probeTimeout = null;
            }
        }

        public void Dispose() => client.Dispose();
    }
}
