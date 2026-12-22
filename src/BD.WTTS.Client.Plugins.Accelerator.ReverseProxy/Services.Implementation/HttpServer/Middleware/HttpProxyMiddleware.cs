using System.Buffers;
using System.IO.Pipelines;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core.Internal.Http;
using KestrelMethod = Microsoft.AspNetCore.Server.Kestrel.Core.Internal.Http.HttpMethod;

// https://github.com/dotnetcore/FastGithub/blob/58f79ddc19410c92b18e8d4de1c4b61376e97be7/FastGithub.HttpServer/TcpMiddlewares/HttpProxyMiddleware.cs

// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

/// <summary>
/// 正向代理中间件
/// </summary>
sealed class HttpProxyMiddleware
{
    static readonly ReadOnlyMemory<byte> http200 = "HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray();
    static readonly ReadOnlyMemory<byte> http400 = "HTTP/1.1 400 Bad Request\r\n\r\n"u8.ToArray();

    readonly HttpParser<HttpRequestHandler> httpParser = new();

    /// <summary>
    /// 执行中间件
    /// </summary>
    /// <param name="next"></param>
    /// <param name="context"></param>
    /// <returns></returns>
    public async Task InvokeAsync(ConnectionDelegate next, ConnectionContext context)
    {
        var request = new HttpRequestHandler();
        var token = context.ConnectionClosed;
        try
        {
            if (!await ReadHeadersAsync(context.Transport.Input, request, token))
                return;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is Microsoft.AspNetCore.Http.BadHttpRequestException or FormatException or ArgumentException or InvalidDataException)
        {
            if (!token.IsCancellationRequested)
                await context.Transport.Output.WriteAsync(http400, token);
            return;
        }

        // 成功建立隧道后，后续的 TLS 或上游错误不能再向客户端写入明文 HTTP 状态。
        if (request.ProxyProtocol == ProxyProtocol.TunnelProxy)
            await context.Transport.Output.WriteAsync(http200, token);
        context.Features.Set<IHttpProxyFeature>(request);
        await next(context);
    }

    async Task<bool> ReadHeadersAsync(PipeReader input, HttpRequestHandler request, CancellationToken token)
    {
        // 这一层位于 Kestrel 的请求解析之前，单独限制请求行和请求头的等待时间及大小。
        const int maxHeaderBytes = 40 * 1024;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        while (true)
        {
            var result = await input.ReadAsync(timeout.Token);
            var buffer = result.Buffer;
            if (result.IsCanceled)
            {
                input.AdvanceTo(buffer.Start);
                return false;
            }

            // 同一个包中可能还包含请求体或 TLS ClientHello，只检查头部。
            var headers = buffer.Slice(0, Math.Min(buffer.Length, maxHeaderBytes));
            var tooLarge = buffer.Length >= maxHeaderBytes;
            var consumed = buffer.Start;
            var examined = buffer.End;
            try
            {
                if (ParseRequest(headers, request, out var headerEnd))
                {
                    if (request.ProxyProtocol == ProxyProtocol.TunnelProxy)
                        consumed = headerEnd;
                    examined = consumed;
                    return true;
                }
            }
            finally
            {
                input.AdvanceTo(consumed, examined);
            }
            if (tooLarge)
                throw new InvalidDataException("Proxy request headers too large.");
            if (result.IsCompleted)
                return false;
        }
    }

    bool ParseRequest(ReadOnlySequence<byte> headers, HttpRequestHandler request, out SequencePosition consumed)
    {
        var reader = new SequenceReader<byte>(headers);
        if (httpParser.ParseRequestLine(request, ref reader) &&
            httpParser.ParseHeaders(request, ref reader))
        {
            consumed = reader.Position;
            return true;
        }
        else
        {
            consumed = default;
            return false;
        }
    }

    /// <summary>
    /// 代理请求处理器
    /// </summary>
    private sealed class HttpRequestHandler : IHttpRequestLineHandler, IHttpHeadersHandler, IHttpProxyFeature
    {
        private KestrelMethod method;

        public HostString ProxyHost { get; private set; }

        public ProxyProtocol ProxyProtocol
        {
            get
            {
                if (ProxyHost.HasValue == false)
                {
                    return ProxyProtocol.None;
                }
                if (method == KestrelMethod.Connect)
                {
                    return ProxyProtocol.TunnelProxy;
                }
                return ProxyProtocol.HttpProxy;
            }
        }

        void IHttpRequestLineHandler.OnStartLine(HttpVersionAndMethod versionAndMethod, TargetOffsetPathLength targetPath, Span<byte> startLine)
        {
            method = versionAndMethod.Method;
            var host = Encoding.UTF8.GetString(startLine.Slice(targetPath.Offset, targetPath.Length));
            if (versionAndMethod.Method == KestrelMethod.Connect)
            {
                ProxyHost = HostString.FromUriComponent(host);
            }
            else if (Uri.TryCreate(host, UriKind.Absolute, out var uri))
            {
                ProxyHost = HostString.FromUriComponent(uri);
            }
        }

        void IHttpHeadersHandler.OnHeader(ReadOnlySpan<byte> name, ReadOnlySpan<byte> value)
        {
        }

        void IHttpHeadersHandler.OnHeadersComplete(bool endStream)
        {
        }

        void IHttpHeadersHandler.OnStaticIndexedHeader(int index)
        {
        }

        void IHttpHeadersHandler.OnStaticIndexedHeader(int index, ReadOnlySpan<byte> value)
        {
        }
    }
}
