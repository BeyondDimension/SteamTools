// https://github.com/dotnetcore/FastGithub/blob/2.1.4/FastGithub.HttpServer/HttpReverseProxyMiddleware.cs

using Microsoft.AspNetCore.Http;
using Yarp.ReverseProxy.Forwarder;
using HttpVersion = System.Net.HttpVersion;

// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

/// <summary>
/// 反向代理中间件
/// </summary>
sealed partial class HttpReverseProxyMiddleware
{
    static readonly IDomainConfig defaultDomainConfig = new DomainConfig() { TlsSni = true, };
    static readonly ReadOnlyMemory<byte> scriptXmlStart = Encoding.ASCII.GetBytes($"<script type=\"text/javascript\" src=\"{IReverseProxyService.Constants.InjectScriptPathPrefix}");
    static readonly ReadOnlyMemory<byte> scriptXmlEnd = ".js\"></script>"u8.ToArray();

    readonly IHttpForwarder httpForwarder;
    readonly IReverseProxyHttpClientFactory httpClientFactory;
    readonly IReverseProxyConfig reverseProxyConfig;
    readonly IPCToastService toast;
    readonly ILogger<HttpReverseProxyMiddleware> logger;

    public HttpReverseProxyMiddleware(
        IHttpForwarder httpForwarder,
        IReverseProxyHttpClientFactory httpClientFactory,
        IReverseProxyConfig reverseProxyConfig,
        IPCToastService toast,
        ILogger<HttpReverseProxyMiddleware> logger)
    {
        this.httpForwarder = httpForwarder;
        this.httpClientFactory = httpClientFactory;
        this.toast = toast;
        this.reverseProxyConfig = reverseProxyConfig;
        this.logger = logger;
    }

    static readonly ForwarderRequestConfig http10 = new() { Version = HttpVersion.Version10, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
    static readonly ForwarderRequestConfig http11 = new() { Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
    static readonly ForwarderRequestConfig http2 = new() { Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionOrLower };
    static readonly ForwarderRequestConfig http3 = new() { Version = HttpVersion.Version30, VersionPolicy = HttpVersionPolicy.RequestVersionOrLower };

    static ForwarderRequestConfig GetRequestConfig(string protocol)
    {
        if (HttpProtocol.IsHttp3(protocol))
            return http3;
        if (HttpProtocol.IsHttp2(protocol))
            return http2;
        return HttpProtocol.IsHttp10(protocol) ? http10 : http11;
    }

    /// <summary>
    /// 处理请求
    /// </summary>
    /// <param name="context"></param>
    /// <param name="next"></param>
    /// <returns></returns>
    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var url = context.Request.GetDisplayUrl();

        if (TryGetDomainConfig(url[(context.Request.Scheme.Length + 3)..], context.Request.Host.Host, out var domainConfig, out var unknownHost) == false)
        {
            if (reverseProxyConfig.Service.TwoLevelAgentEnable)
            {
                using var httpClient = httpClientFactory.CreateHttpClient("GlobalProxy", defaultDomainConfig);
                var destinationPrefix = GetDestinationPrefix(context.Request.Scheme, context.Request.Host, null);
                var forwarderRequestConfig = GetRequestConfig(context.Request.Protocol);
                var error = await httpForwarder.SendAsync(context, destinationPrefix, httpClient, forwarderRequestConfig, HttpTransformer.Empty);
                if (error != ForwarderError.None)
                {
                    await HandleErrorAsync(context, error);
                }
            }
            else
            {
                await next(context);
            }
            return;
        }

        if (unknownHost != null && !reverseProxyConfig.Service.OnlyEnableProxyScript)
        {
            // 部分运营商将奇怪的域名解析到 127.0.0.1 再此排除这些不支持的代理域名
            var ip = await reverseProxyConfig.DnsAnalysis.AnalysisDomainIpAsync(context.Request.Host.Host, IDnsAnalysisService.DNS_Dnspods, context.RequestAborted).FirstOrDefaultAsync(context.RequestAborted);
            if (ip == null || IPAddress.IsLoopback(ip))
            {
                var template = await toast.GetTextAsync(IPCToastService.ToastText.CommunityFix_DnsPollutionResponse)
                    ?? BD.WTTS.Client.Resources.ProxyStrings.DnsPollution(null);
                var warning = string.Format(template, unknownHost);
                logger.LogWarning("{DnsWarning}", warning);
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                await context.Response.WriteAsync(warning, Encoding.UTF8, context.RequestAborted);
                return;
            }
        }

        if (domainConfig.Items.Any_Nullable())
            domainConfig = RecursionMatchDomainConfig(url, domainConfig);

        if (domainConfig.Response == null)
        {
            if (reverseProxyConfig.Service.EnableHttpProxyToHttps && context.Request.Scheme == Uri.UriSchemeHttp)
            {
                context.Response.Redirect(Uri.UriSchemeHttps + "://" + context.Request.Host.Host + context.Request.RawUrl());
                return;
            }

            var destination = domainConfig.Destination;
            if (domainConfig.Destination?.AbsoluteUri.Contains("@") == true)
            {
                var newUrl = domainConfig.Destination.AbsoluteUri.Replace("@domain", context.Request.Host.Host);
                newUrl = newUrl.Replace("@uri", context.Request.RawUrl());
                destination = new Uri(newUrl);
            }

            var settings = reverseProxyConfig.Service;
            IEnumerable<IScriptConfig>? scriptConfigs = null;
            var injectScripts = settings.IsEnableScript && context.Request.Method == HttpMethods.Get
                && ScriptUserAgentMatcher.IsAllowed(context.Request.UserAgent(), settings.ScriptInjectScopeMode,
                    settings.ScriptUserAgentPresets, settings.ScriptCustomUserAgents, settings.IsOnlyWorkSteamBrowser)
                && reverseProxyConfig.TryGetScriptConfig(url, out scriptConfigs);

            var destinationPrefix = GetDestinationPrefix(context.Request.Scheme, context.Request.Host, destination);
            using var httpClient = httpClientFactory.CreateHttpClient(context.Request.Host.ToString(), domainConfig);
            if (!string.IsNullOrEmpty(domainConfig.UserAgent))
            {
                context.Request.Headers.UserAgent = domainConfig.UserAgent.Replace("${origin}", context.Request.Headers.UserAgent, StringComparison.OrdinalIgnoreCase);
            }

            if (domainConfig.IsServerSideProxy)
                SetWattHeaders(context, reverseProxyConfig.Service.ServerSideProxyToken);
            var forwarderRequestConfig = domainConfig.IsServerSideProxy ? http3 : GetRequestConfig(context.Request.Protocol);

            var originalBody = context.Response.Body;
            using var scripts = injectScripts ? new ScriptTransformer() : null;
            ForwarderError error;
            try
            {
                error = await httpForwarder.SendAsync(context, destinationPrefix, httpClient, forwarderRequestConfig, scripts ?? HttpTransformer.Empty);
            }
            finally
            {
                if (scripts?.Body != null)
                    context.Response.Body = originalBody;
            }
            if (error != ForwarderError.None)
                await HandleErrorAsync(context, error);
            else if (scripts?.Body?.Buffered is { } html)
                await HandleScriptInject(context, scriptConfigs!, html, originalBody);
        }
        else
        {
            context.Response.StatusCode = (int)domainConfig.Response.StatusCode;
            context.Response.ContentType = domainConfig.Response.ContentType;
            if (domainConfig.Response.ContentValue != null)
            {
                await context.Response.WriteAsync(domainConfig.Response.ContentValue);
            }
        }
    }

    /// <summary>
    /// 递归匹配子域名配置
    /// </summary>
    /// <param name="url"></param>
    /// <param name="domainConfig"></param>
    /// <returns></returns>
    static IDomainConfig RecursionMatchDomainConfig(string url, IDomainConfig domainConfig)
    {
        if (domainConfig.Items.Any_Nullable())
        {
            var item = domainConfig.Items.FirstOrDefault(s => s.Key.IsMatch(url)).Value;
            if (item != null)
                return RecursionMatchDomainConfig(url, item);
        }
        return domainConfig;
    }

    bool TryGetDomainConfig(string uri, string host, [MaybeNullWhen(false)] out IDomainConfig domainConfig, out string? unknownHost)
    {
        domainConfig = null;
        unknownHost = null;

        if (!reverseProxyConfig.Service.OnlyEnableProxyScript && reverseProxyConfig.TryGetDomainConfig(uri, out domainConfig) == true)
        {
            return true;
        }

        // 未配置的域名，但仍然被解析到本机 IP 的域名
        if (IsDomain(host))
        {
            unknownHost = host;
            domainConfig = defaultDomainConfig;
            return true;
        }
        return false;
    }

    /// <summary>
    /// 是否为域名
    /// </summary>
    /// <param name="host"></param>
    /// <returns></returns>
    static bool IsDomain(string host) => !IPAddress.TryParse(host, out _) && host.Contains('.');

    /// <summary>
    /// 获取目标前缀
    /// </summary>
    /// <param name="scheme"></param>
    /// <param name="host"></param>
    /// <param name="destination"></param>
    /// <returns></returns>
    string GetDestinationPrefix(string scheme, HostString host, Uri? destination)
    {
        var defaultValue = $"{scheme}://{host}/";
        if (destination == null)
        {
            return defaultValue;
        }

        var baseUri = new Uri(defaultValue);
        var result = new Uri(baseUri, destination).ToString();
        logger.LogInformation("{defaultValue} => {result}", defaultValue, result);
        return result;
    }

    /// <summary>
    /// 处理错误信息
    /// </summary>
    /// <param name="context"></param>
    /// <param name="error"></param>
    /// <returns></returns>
    static async Task HandleErrorAsync(HttpContext context, ForwarderError error)
    {
        if (!context.Response.HasStarted && !context.RequestAborted.IsCancellationRequested)
            await context.Response.WriteAsync($"{error}:{context.GetForwarderErrorFeature()?.Exception?.Message}", context.RequestAborted);
    }

    sealed class ScriptTransformer : HttpTransformer, IDisposable
    {
        public ScriptResponseBuffer? Body { get; private set; }

        public override async ValueTask<bool> TransformResponseAsync(HttpContext context, HttpResponseMessage? proxyResponse,
            CancellationToken cancellationToken)
        {
            var forward = await base.TransformResponseAsync(context, proxyResponse, cancellationToken);
            var response = context.Response;
            if (forward && proxyResponse != null && !response.HasStarted &&
                ScriptResponseBuffer.CanBuffer(response.StatusCode, response.ContentType,
                    response.Headers.ContentEncoding.ToString().ToLowerInvariant(), response.ContentLength))
            {
                Body = new ScriptResponseBuffer(response.Body);
                response.Body = Body;
            }
            return forward;
        }

        public void Dispose() => Body?.Dispose();
    }

    async Task HandleScriptInject(HttpContext context, IEnumerable<IScriptConfig> scripts, MemoryStream body, Stream originalBody)
    {
        var response = context.Response;
        var token = context.RequestAborted;
        var compression = response.Headers.ContentEncoding.ToString().ToLowerInvariant();
        using var rewritten = new MemoryStream();
        var result = body;
        try
        {
            if (ScriptResponseBuffer.CanBuffer(response.StatusCode, response.ContentType, compression, body.Length)
                && await TryRewriteAsync())
                result = rewritten;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "Could not inject scripts for {Host}", context.Request.Host);
        }

        // 改写失败时完整保留原始响应。写入客户端之后不可再次发送。
        token.ThrowIfCancellationRequested();
        if (result == rewritten)
        {
            response.Headers.Remove("Content-Security-Policy");
            response.Headers.Remove("ETag");
            response.Headers.Remove("Content-MD5");
        }
        response.ContentLength = result.Length;
        result.Position = 0;
        await result.CopyToAsync(originalBody, token);

        async Task<bool> TryRewriteAsync()
        {
            body.Position = 0;
            using var decoder = GetStreamByContentCompression(body, compression, CompressionMode.Decompress, true);
            ReadOnlyMemory<byte>? data = decoder == null
                ? body.GetBuffer().AsMemory(0, (int)body.Length)
                : await ScriptResponseBuffer.ReadDecodedAsync(decoder, token);
            if (!data.HasValue)
                return false;

            var encoding = response.ContentTextEncoding();
            if (encoding == null && !TryDetectEncoding(data.Value.Span, out encoding))
                encoding = Encoding.UTF8;
            var found = IsGithubHost(context.Request.Host.Host)
                ? FindScriptInjectInsertPositionForGithub(data.Value, encoding, out var buffer, out var position)
                : FindScriptInjectInsertPosition(data.Value, encoding, out buffer, out position);
            if (!found)
                return false;

            await using var encoder = GetStreamByContentCompression(rewritten, compression, CompressionMode.Compress, true);
            var output = encoder ?? rewritten;
            await output.WriteAsync(buffer[..position], token);
            foreach (var script in scripts)
            {
                await output.WriteAsync(scriptXmlStart, token);
                await output.WriteAsync(encoding.GetBytes(script.LocalId.ToString()), token);
                await output.WriteAsync(scriptXmlEnd, token);
            }
            await output.WriteAsync(buffer[position..], token);
            return true;
        }

        static bool IsGithubHost(string? host)
        {
            if (string.IsNullOrWhiteSpace(host))
                return false;

            return host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith(".github.com", StringComparison.OrdinalIgnoreCase);
        }
    }

    static Stream? GetStreamByContentCompression(Stream stream, string contentCompression, CompressionMode mode, bool leaveOpen) => contentCompression switch
    {
        "gzip" => new GZipStream(stream, mode, leaveOpen),
        "deflate" => new DeflateStream(stream, mode, leaveOpen),
        "br" => new BrotliStream(stream, mode, leaveOpen),
        _ => null,
    };

    static bool TryDetectEncoding(ReadOnlySpan<byte> data, [NotNullWhen(true)] out Encoding? encoding/*, out int preambleLength*/)
    {
        // https://github.com/dotnet/runtime/blob/v6.0.6/src/libraries/System.Net.Http/src/System/Net/Http/HttpContent.cs#L773

        const int offset = 0;
        var dataLength = data.Length;

        if (dataLength >= 2)
        {
            int first2Bytes = data[offset + 0] << 8 | data[offset + 1];

            switch (first2Bytes)
            {
                case UTF8PreambleFirst2Bytes:
                    if (dataLength >= UTF8PreambleLength && data[offset + 2] == UTF8PreambleByte2)
                    {
                        encoding = Encoding.UTF8;
                        //preambleLength = UTF8PreambleLength;
                        return true;
                    }
                    break;

                case UTF32OrUnicodePreambleFirst2Bytes:
                    // UTF32 not supported on Phone
                    if (dataLength >= UTF32PreambleLength && data[offset + 2] == UTF32PreambleByte2 && data[offset + 3] == UTF32PreambleByte3)
                    {
                        encoding = Encoding.UTF32;
                        //preambleLength = UTF32PreambleLength;
                    }
                    else
                    {
                        encoding = Encoding.Unicode;
                        //preambleLength = UnicodePreambleLength;
                    }
                    return true;

                case BigEndianUnicodePreambleFirst2Bytes:
                    encoding = Encoding.BigEndianUnicode;
                    //preambleLength = BigEndianUnicodePreambleLength;
                    return true;
            }
        }

        encoding = null;
        //preambleLength = 0;
        return false;
    }

    static void SetWattHeaders(HttpContext context, string? token)
    {
        context.Request.Headers.TryAdd("X-Watt-Origin-Dest-Scheme", context.Request.Scheme);
        context.Request.Headers.TryAdd("X-Watt-Origin-Dest-Host", context.Request.Host.ToString());
        context.Request.Headers.TryAdd("X-Watt-Origin-Dest-PathAndQuery", context.Request.GetEncodedPathAndQuery());

        context.Request.Headers.TryAdd("X-Watt-Token", token ?? string.Empty);
    }

    const int UTF8PreambleLength = 3;
    const byte UTF8PreambleByte2 = 0xBF;
    const int UTF8PreambleFirst2Bytes = 0xEFBB;

    const int UTF32PreambleLength = 4;
    const byte UTF32PreambleByte2 = 0x00;
    const byte UTF32PreambleByte3 = 0x00;
    const int UTF32OrUnicodePreambleFirst2Bytes = 0xFFFE;

    //const int UnicodePreambleLength = 2;

    //const int BigEndianUnicodePreambleLength = 2;
    const int BigEndianUnicodePreambleFirst2Bytes = 0xFEFF;
}
