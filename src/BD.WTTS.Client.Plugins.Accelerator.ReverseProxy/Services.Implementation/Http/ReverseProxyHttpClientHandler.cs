// https://github.com/dotnetcore/FastGithub/blob/2.1.4/FastGithub.Http/HttpClientHandler.cs

using HttpVersion = System.Net.HttpVersion;

// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

sealed partial class ReverseProxyHttpClientHandler : DelegatingHandler
{
    readonly IDomainConfig domainConfig;
    readonly IDomainResolver domainResolver;
    readonly IWebProxy webProxy;
    readonly bool throughProxy;
    static readonly TimeSpan connectTimeout = TimeSpan.FromSeconds(10);

    public ReverseProxyHttpClientHandler(IDomainConfig domainConfig, IDomainResolver domainResolver, IWebProxy webProxy)
    {
        this.domainConfig = domainConfig;
        this.domainResolver = domainResolver;
        this.webProxy = webProxy;
        throughProxy = !HttpNoProxy.IsNoProxy(webProxy);
        InnerHandler = CreateSocketsHttpHandler(ConnectCallback);
    }

    /// <summary>
    /// 发送请求
    /// </summary>
    /// <param name="request"></param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri ??
            throw new ApplicationException("The requested URI must be specified.");

        // 保留原始 authority（包括非默认端口），QUIC 连接到指定 IP 时也用它进行 SNI 和证书校验。
        request.Headers.Host = uri.Authority;
        var requestTimeout = domainConfig.Timeout;
        using var timeout = requestTimeout.HasValue
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken) : null;
        if (requestTimeout.HasValue && timeout != null)
        {
            timeout.CancelAfter(requestTimeout.Value);
            cancellationToken = timeout.Token;
        }

        if (request.Version.Major >= 3 || request.VersionPolicy == HttpVersionPolicy.RequestVersionOrHigher)
        {
            var response = await TrySendHttp3Async(request, uri, cancellationToken);
            if (response != null)
                return response;

            // 禁止 SocketsHttpHandler 根据缓存的 Alt-Svc 在 TCP 隧道之外另开 QUIC 连接。
            if (request.Version.Major >= 3)
            {
                if (request.VersionPolicy != HttpVersionPolicy.RequestVersionOrLower)
                    throw new HttpRequestException(HttpRequestError.VersionNegotiationError,
                        "The configured upstream route cannot use HTTP/3.");
                request.Version = HttpVersion.Version20;
            }
            else if (uri.Scheme == Uri.UriSchemeHttps)
            {
                request.VersionPolicy = request.Version.Major == 2
                    ? HttpVersionPolicy.RequestVersionExact : HttpVersionPolicy.RequestVersionOrLower;
                request.Version = HttpVersion.Version20;
            }
        }
        return await base.SendAsync(request, cancellationToken);
    }

    /// <summary>
    /// 创建转发代理的 <see cref="HttpMessageHandler"/>
    /// </summary>
    /// <returns></returns>
    static SocketsHttpHandler CreateSocketsHttpHandler(
        Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>>? connectCallback) => new()
    {
        Proxy = HttpNoProxy.Instance,
        UseProxy = false,
        PreAuthenticate = false,
        UseCookies = false,
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.None,
        ConnectCallback = connectCallback,
        EnableMultipleHttp2Connections = true,
        EnableMultipleHttp3Connections = true,
        RequestHeaderEncodingSelector = (_, _) => Encoding.UTF8,
        ResponseHeaderEncodingSelector = (_, _) => Encoding.UTF8,
    };

    private async ValueTask<Stream> ConnectThroughProxyAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        if (context.InitialRequestMessage.RequestUri == null)
        {
            throw new InvalidOperationException("Request URI is null");
        }
        var proxyUri = webProxy.GetProxy(context.InitialRequestMessage.RequestUri);
        if (proxyUri == null)
        {
            throw new InvalidOperationException("Proxy URI is null");
        }

        var proxyEndPoint = new DnsEndPoint(proxyUri.Host, proxyUri.Port);
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(connectTimeout);
            await socket.ConnectAsync(proxyEndPoint, timeout.Token);

            var networkStream = new NetworkStream(socket, ownsSocket: true);
            Stream stream = networkStream;
            switch (DetermineProxyType(proxyUri))
            {
                case ExternalProxyType.Http:
                    stream = await ConnectHttpProxyAsync(networkStream, context, timeout.Token);
                    break;
                case ExternalProxyType.Socks4:
                    await ConnectSocks4Proxy(networkStream, context, timeout.Token);
                    break;
                case ExternalProxyType.Socks5:
                    await ConnectSocks5Proxy(networkStream, context, timeout.Token);
                    break;
            }

            return await PrepareStreamAsync(stream, context, null, timeout.Token);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static ExternalProxyType DetermineProxyType(Uri proxyUri) => proxyUri.Scheme switch
    {
        "socks4" => ExternalProxyType.Socks4,
        "socks5" => ExternalProxyType.Socks5,
        _ => ExternalProxyType.Http,
    };

    private async Task<Stream> ConnectHttpProxyAsync(Stream stream, SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var credentials = webProxy.Credentials as NetworkCredential;
        var authHeader = credentials != null
            ? $"Proxy-Authorization: Basic {Convert.ToBase64String(Encoding.ASCII.GetBytes($"{credentials.UserName}:{credentials.Password}"))}\r\n"
            : string.Empty;

        var host = context.DnsEndPoint.Host;
        if (IPAddress.TryParse(host, out var ip) && ip.AddressFamily == AddressFamily.InterNetworkV6)
            host = $"[{host}]";
        var connectRequest = $"CONNECT {host}:{context.DnsEndPoint.Port} HTTP/1.1\r\n" +
                             $"Host: {host}:{context.DnsEndPoint.Port}\r\n" +
                             $"{authHeader}\r\n";

        var connectBytes = Encoding.ASCII.GetBytes(connectRequest);
        await stream.WriteAsync(connectBytes, cancellationToken);

        // Do not consume tunnel bytes past the CONNECT response headers.
        const int maxHeaderLength = 8192;
        var buffer = ArrayPool<byte>.Shared.Rent(maxHeaderLength);
        try
        {
            var length = 0;
            while (length < maxHeaderLength)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(length, maxHeaderLength - length), cancellationToken);
                if (read == 0)
                    break;
                length += read;
                // 头标记最多只会跨越本次读取前的最后 3 个字节。避免在碎片化响应下重复扫描整个缓冲区。
                var searchStart = Math.Max(0, length - read - 3);
                var headerEnd = buffer.AsSpan(searchStart, length - searchStart).IndexOf("\r\n\r\n"u8);
                if (headerEnd >= 0)
                {
                    headerEnd += searchStart + 4;
                    var statusLineLength = buffer.AsSpan(0, headerEnd).IndexOf((byte)'\n');
                    if (statusLineLength < 0)
                        statusLineLength = headerEnd;
                    var statusLine = Encoding.ASCII.GetString(buffer, 0, statusLineLength).TrimEnd('\r');
                    var status = statusLine.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
                    if (status.Length < 2 || !status[0].StartsWith("HTTP/1.", StringComparison.Ordinal) || status[1] != "200")
                        throw new IOException($"Proxy connection failed: {statusLine}");

                    var extraLength = length - headerEnd;
                    if (extraLength == 0)
                        return stream;

                    var prefix = ArrayPool<byte>.Shared.Rent(extraLength);
                    buffer.AsSpan(headerEnd, extraLength).CopyTo(prefix);
                    return new PrefixStream(stream, prefix, extraLength);
                }
            }

            var incompleteStatusLineLength = buffer.AsSpan(0, length).IndexOf((byte)'\n');
            if (incompleteStatusLineLength < 0)
                incompleteStatusLineLength = length;
            var incompleteStatusLine = Encoding.ASCII.GetString(buffer, 0, incompleteStatusLineLength).TrimEnd('\r');
            throw new IOException($"Proxy connection failed: {incompleteStatusLine}");
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: false);
        }
    }

    /// <summary>
    /// 保留 CONNECT 响应后跟随的隧道数据。批量读取响应头时，底层流可能会一起返回这些字节。
    /// </summary>
    sealed class PrefixStream(Stream inner, byte[] prefix, int prefixLength) : DelegatingStream(inner)
    {
        int prefixOffset;
        byte[]? rentedPrefix = prefix;

        public override int Read(byte[] buffer, int offset, int count)
        {
            ArgumentNullException.ThrowIfNull(buffer);
            return Read(buffer.AsSpan(offset, count));
        }

        public override int Read(Span<byte> buffer)
        {
            var prefix = rentedPrefix;
            if (prefix != null && prefixOffset < prefixLength)
            {
                var count = Math.Min(buffer.Length, prefixLength - prefixOffset);
                prefix.AsSpan(prefixOffset, count).CopyTo(buffer);
                prefixOffset += count;
                ReturnPrefixIfConsumed(prefix);
                return count;
            }
            return base.Read(buffer);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var prefix = rentedPrefix;
            if (prefix != null && prefixOffset < prefixLength)
            {
                var count = Math.Min(buffer.Length, prefixLength - prefixOffset);
                prefix.AsMemory(prefixOffset, count).CopyTo(buffer);
                prefixOffset += count;
                ReturnPrefixIfConsumed(prefix);
                return ValueTask.FromResult(count);
            }
            return base.ReadAsync(buffer, cancellationToken);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(buffer);
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (rentedPrefix is { } prefix)
                {
                    rentedPrefix = null;
                    ArrayPool<byte>.Shared.Return(prefix, clearArray: false);
                }
                Inner.Dispose();
            }
            base.Dispose(disposing);
        }

        public override ValueTask DisposeAsync()
        {
            if (rentedPrefix is { } prefix)
            {
                rentedPrefix = null;
                ArrayPool<byte>.Shared.Return(prefix, clearArray: false);
            }
            GC.SuppressFinalize(this);
            return Inner.DisposeAsync();
        }

        void ReturnPrefixIfConsumed(byte[] prefix)
        {
            if (prefixOffset < prefixLength)
                return;
            rentedPrefix = null;
            ArrayPool<byte>.Shared.Return(prefix, clearArray: false);
        }
    }

    private async Task ConnectSocks4Proxy(NetworkStream stream, SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var credentials = webProxy.Credentials as NetworkCredential;
        var userId = credentials?.UserName ?? string.Empty;

        var destinationAddress = await GetIPEndPointsAsync(context.DnsEndPoint, cancellationToken)
            .Where(x => x.AddressFamily == AddressFamily.InterNetwork).FirstAsync(cancellationToken);
        var userBytes = Encoding.ASCII.GetBytes(userId);
        var request = new byte[9 + userBytes.Length];
        request[0] = 0x04;
        request[1] = 0x01;
        request[2] = (byte)(context.DnsEndPoint.Port >> 8);
        request[3] = (byte)context.DnsEndPoint.Port;
        destinationAddress.Address.GetAddressBytes().CopyTo(request, 4);
        userBytes.CopyTo(request, 8);

        await stream.WriteAsync(request, cancellationToken);

        var response = new byte[8];
        await stream.ReadExactlyAsync(response, cancellationToken);

        if (response[1] != 0x5A)
        {
            throw new Exception($"SOCKS4 proxy connection failed: {response[1]}");
        }
    }

    private async Task ConnectSocks5Proxy(NetworkStream stream, SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var credentials = webProxy.Credentials as NetworkCredential;

        // SOCKS5 negotiation may arrive in multiple TCP segments.
        byte authMethod = credentials != null ? (byte)0x02 : (byte)0x00;
        await stream.WriteAsync(new byte[] { 0x05, 0x01, authMethod }, cancellationToken);

        var response = new byte[2];
        await stream.ReadExactlyAsync(response, cancellationToken);

        if (response[0] != 0x05 || response[1] != authMethod)
            throw new IOException("SOCKS5 handshake rejected the offered authentication method.");

        // 如果需要身份验证
        if (response[1] == 0x02 && credentials != null)
        {
            var userBytes = Encoding.ASCII.GetBytes(credentials.UserName);
            var passBytes = Encoding.ASCII.GetBytes(credentials.Password);
            if (userBytes.Length is 0 or > 255 || passBytes.Length is 0 or > 255)
                throw new ArgumentException("SOCKS5 credentials must contain 1 to 255 bytes each.");
            var authRequest = new byte[3 + userBytes.Length + passBytes.Length];
            authRequest[0] = 0x01;
            authRequest[1] = (byte)userBytes.Length;
            userBytes.CopyTo(authRequest, 2);
            authRequest[2 + userBytes.Length] = (byte)passBytes.Length;
            passBytes.CopyTo(authRequest, 3 + userBytes.Length);

            await stream.WriteAsync(authRequest, cancellationToken);

            var authResponse = new byte[2];
            await stream.ReadExactlyAsync(authResponse, cancellationToken);

            if (authResponse[0] != 0x01 || authResponse[1] != 0x00)
            {
                throw new Exception("SOCKS5 authentication failed");
            }
        }

        // 发送连接请求
        byte[] addressBytes;
        byte addressType;
        if (IPAddress.TryParse(context.DnsEndPoint.Host, out IPAddress? ipAddress))
        {
            addressBytes = ipAddress.GetAddressBytes();
            addressType = (byte)(ipAddress.AddressFamily == AddressFamily.InterNetwork ? 1 : 4);
        }
        else
        {
            addressBytes = Encoding.ASCII.GetBytes(context.DnsEndPoint.Host);
            addressType = 3; // 域名
        }

        if (addressType == 3 && addressBytes.Length is 0 or > 255)
            throw new ArgumentException("SOCKS5 host names must contain 1 to 255 bytes.");
        var addressLength = addressType == 3 ? 1 : 0;
        var request = new byte[4 + addressLength + addressBytes.Length + 2];
        request[0] = 0x05;
        request[1] = 0x01;
        request[3] = addressType;
        if (addressLength != 0)
            request[4] = (byte)addressBytes.Length;
        addressBytes.CopyTo(request, 4 + addressLength);
        request[^2] = (byte)(context.DnsEndPoint.Port >> 8);
        request[^1] = (byte)context.DnsEndPoint.Port;
        await stream.WriteAsync(request, cancellationToken);

        var connectResponse = new byte[258];
        await stream.ReadExactlyAsync(connectResponse.AsMemory(0, 4), cancellationToken);
        if (connectResponse[0] != 0x05 || connectResponse[1] != 0x00 || connectResponse[2] != 0)
            throw new IOException($"SOCKS5 connection failed: {connectResponse[1]}");
        var boundAddressLength = connectResponse[3] switch
        {
            1 => 4,
            4 => 16,
            3 => -1,
            _ => throw new IOException("Invalid SOCKS5 response address type."),
        };
        if (boundAddressLength == -1)
        {
            await stream.ReadExactlyAsync(connectResponse.AsMemory(0, 1), cancellationToken);
            boundAddressLength = connectResponse[0];
        }
        await stream.ReadExactlyAsync(connectResponse.AsMemory(0, boundAddressLength + 2), cancellationToken);
    }

    /// <summary>
    /// 连接回调
    /// </summary>
    /// <param name="context"></param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    async ValueTask<Stream> ConnectCallback(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        if (throughProxy)
        {
            return await ConnectThroughProxyAsync(context, cancellationToken);
        }

        var innerExceptions = new List<Exception>();
        var ipEndPoints = GetIPEndPointsAsync(context.DnsEndPoint, cancellationToken);
        if (context.InitialRequestMessage.Options.TryGetValue(quicFallbackEndPoint, out var preferred))
        {
            // 先在已解析的地址上尝试 TCP。此地址也不可用时才重新解析其他候选地址。
            ipEndPoints = ipEndPoints.Prepend(preferred).Distinct();
        }

        await foreach (var ipEndPoint in ipEndPoints)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(connectTimeout);
                return await ConnectAsync(context, ipEndPoint, timeout.Token);
            }
            catch (OperationCanceledException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                innerExceptions.Add(new TimeoutException(
                    $"HTTP connection to {ipEndPoint.Address} timed out."));
            }
            catch (Exception ex)
            {
                innerExceptions.Add(ex);
            }
        }

        throw new AggregateException("Could not find any IP that can be successfully connected.", innerExceptions);
    }

    /// <summary>
    /// 建立连接
    /// </summary>
    /// <param name="context"></param>
    /// <param name="ipEndPoint"></param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, IPEndPoint ipEndPoint, CancellationToken cancellationToken)
    {
        var socket = new Socket(ipEndPoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(ipEndPoint, cancellationToken);
            var stream = new NetworkStream(socket, ownsSocket: true);
            return await PrepareStreamAsync(stream, context, ipEndPoint.Address, cancellationToken);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    async ValueTask<Stream> PrepareStreamAsync(
        Stream stream, SocketsHttpConnectionContext context, IPAddress? address, CancellationToken cancellationToken)
    {
        var request = context.InitialRequestMessage;
        var uri = request.RequestUri!;
        if (uri.Scheme != Uri.UriSchemeHttps)
            return stream;

        var sni = domainConfig.GetTlsSniPattern().WithDomain(uri.Host).WithRandom();
        if (address != null)
            sni = sni.WithIPAddress(address);
        var host = context.DnsEndPoint.Host;
        var options = new SslClientAuthenticationOptions
        {
            TargetHost = sni.Value,
            RemoteCertificateValidationCallback = (_, cert, _, errors) => ValidateServerCertificate(host, cert, errors),
        };

        // SocketsHttpHandler reuses this authenticated stream, so the handshake must offer ALPN here.
        if (request.Version.Major == 2)
        {
            options.ApplicationProtocols = request.VersionPolicy == HttpVersionPolicy.RequestVersionExact
                ? [SslApplicationProtocol.Http2]
                : [SslApplicationProtocol.Http2, SslApplicationProtocol.Http11];
        }

        var sslStream = new SslStream(stream, leaveInnerStreamOpen: false);
        try
        {
            await sslStream.AuthenticateAsClientAsync(options, cancellationToken);
            return sslStream;
        }
        catch
        {
            await sslStream.DisposeAsync();
            throw;
        }
    }

    internal bool ValidateServerCertificate(string domain, X509Certificate? cert, SslPolicyErrors errors)
    {
        if ((errors & ~SslPolicyErrors.RemoteCertificateNameMismatch) != SslPolicyErrors.None)
            return false;
        // 自定义 SNI 下按原始主机验证 SAN，通配符只能覆盖一个域名标签。
        return errors == SslPolicyErrors.None || domainConfig.TlsIgnoreNameMismatch ||
            cert is X509Certificate2 leaf && leaf.MatchesHostname(domain, allowCommonName: false);
    }

    /// <summary>
    /// 解析为 <see cref="IPEndPoint"/>
    /// </summary>
    /// <param name="dnsEndPoint"></param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    async IAsyncEnumerable<IPEndPoint> GetIPEndPointsAsync(DnsEndPoint dnsEndPoint, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (IPAddress.TryParse(dnsEndPoint.Host, out var address))
        {
            yield return new IPEndPoint(address, dnsEndPoint.Port);
        }
        else
        {
            // 最常见的路径只有系统 DNS。保留它的零集合分配特性，额外候选源存在时才去重。
            if (domainConfig.IPAddress == null && domainConfig.ForwardDestination == null)
            {
                await foreach (var item in domainResolver.ResolveAsync(dnsEndPoint, cancellationToken))
                    yield return new IPEndPoint(item, dnsEndPoint.Port);
                yield break;
            }

            var seen = new HashSet<IPAddress>();
            if (domainConfig.IPAddress != null)
            {
                if (seen.Add(domainConfig.IPAddress))
                    yield return new IPEndPoint(domainConfig.IPAddress, dnsEndPoint.Port);
            }

            if (domainConfig.ForwardDestination != null)
            {
                await foreach (var item in domainResolver.ResolveAsync(new DnsEndPoint(domainConfig.ForwardDestination, dnsEndPoint.Port), cancellationToken))
                {
                    if (seen.Add(item))
                        yield return new IPEndPoint(item, dnsEndPoint.Port);
                }
            }

            await foreach (var item in domainResolver.ResolveAsync(dnsEndPoint, cancellationToken))
            {
                if (seen.Add(item))
                    yield return new IPEndPoint(item, dnsEndPoint.Port);
            }
        }
    }
}
