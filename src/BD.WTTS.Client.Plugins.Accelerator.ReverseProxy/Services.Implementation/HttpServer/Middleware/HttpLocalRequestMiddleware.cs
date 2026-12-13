using System.Net;
using MediaTypeHeaderValue = System.Net.Http.Headers.MediaTypeHeaderValue;

// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

/// <summary>
/// Http 代理策略中间件
/// </summary>
sealed class HttpLocalRequestMiddleware
{
    readonly IReverseProxyConfig reverseProxyConfig;
    readonly CookieHttpClient cookieHttpClient;

    public HttpLocalRequestMiddleware(
        IReverseProxyConfig reverseProxyConfig,
        CookieHttpClient cookieHttpClient)
    {
        this.reverseProxyConfig = reverseProxyConfig;
        this.cookieHttpClient = cookieHttpClient;
    }

    /// <summary>
    /// 处理请求
    /// </summary>
    /// <param name="context"></param>
    /// <param name="next"></param>
    /// <returns></returns>
    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        if (TryGetInjectScriptLocalId(context.Request.Path, out var injectScriptLid))
        {
            await HandleScriptRequestAsync(context, injectScriptLid);
            return;
        }

        if (HttpMethods.IsOptions(context.Request.Method) && context.Request.Headers.ContainsKey("Access-Control-Request-Private-Network"))
        {
            // https://wicg.github.io/private-network-access/
            context.Response.Headers["Access-Control-Allow-Private-Network"] = "true";
        }

        if (context.Request.Host.Host.Equals(IReverseProxyService.Constants.LocalDomain, StringComparison.OrdinalIgnoreCase))
        {
            if (HttpMethods.IsOptions(context.Request.Method))
            {
                context.Response.Headers.AccessControlAllowOrigin = context.Request.Headers.Origin.Count == 0 ? "*" : context.Request.Headers.Origin;
                context.Response.Headers.AccessControlAllowHeaders = "*";
                context.Response.Headers.AccessControlAllowMethods = "*";
                context.Response.Headers.AccessControlAllowCredentials = "true";

                await context.Response.WriteAsync(string.Empty);
                return;
            }

            var type = context.Request.Headers["requestType"];
            switch (type)
            {
                case "status":
                    context.Response.StatusCode = StatusCodes.Status200OK;
                    await context.Response.WriteAsync("OK");
                    return;
                case "xhr":
                    await HandleHttpRequestAsync(context);
                    return;
                default: //默认处理脚本匹配
                    if (!int.TryParse(context.Request.Path.Value?.Trim('/'), out var lid) || lid <= 0)
                    {
                        await Handle404NotFoundAsync(context);
                        return;
                    }
                    await HandleScriptRequestAsync(context, lid);
                    return;
            }
        }

        await next(context);
    }

    static bool TryGetInjectScriptLocalId(PathString path, out int localId)
    {
        localId = default;
        var pathValue = path.Value;
        if (string.IsNullOrEmpty(pathValue))
            return false;

        var prefix = IReverseProxyService.Constants.InjectScriptPathPrefix;
        if (!pathValue.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return false;

        var idPart = pathValue[prefix.Length..];
        if (!idPart.EndsWith(".js", StringComparison.OrdinalIgnoreCase))
            return false;

        idPart = idPart[..^3];
        return int.TryParse(idPart, out localId) && localId > 0;
    }

    async Task HandleScriptRequestAsync(HttpContext context, int lid)
    {
        if (reverseProxyConfig.TryGetScriptContent(lid, out var content) && !string.IsNullOrEmpty(content))
        {
            context.Response.Headers.ContentType = "application/javascript;charset=UTF-8";
            await context.Response.WriteAsync(content);
            return;
        }

        await Handle404NotFoundAsync(context);
    }

    /// <summary>
    /// 处理脚本所需要的 HTTP 请求
    /// </summary>
    /// <param name="context"></param>
    /// <returns></returns>
    async Task HandleHttpRequestAsync(HttpContext context)
    {
        try
        {
            var url = context.Request.QueryString.Value;
            if (string.IsNullOrEmpty(url))
                return;
            url = HttpUtility.UrlDecode(url.Replace("?request=", ""));
            Uri requestUri;
            try
            {
                requestUri = new Uri(url);
            }
            catch
            {
                return;
            }

            var isPost = HttpMethods.IsPost(context.Request.Method);
            if (!isPost && !HttpMethods.IsGet(context.Request.Method))
            {
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                return;
            }

            context.Response.Headers.AccessControlAllowOrigin = context.Request.Headers.Origin.Count == 0 ? "*" : context.Request.Headers.Origin;
            context.Response.Headers.AccessControlAllowHeaders = "*";
            context.Response.Headers.AccessControlAllowMethods = "*";
            context.Response.Headers.AccessControlAllowCredentials = "true";

            using var request = new HttpRequestMessage(isPost ? HttpMethod.Post : HttpMethod.Get, requestUri);
            if (isPost)
            {
                // HttpRequestMessage 释放自身内容时，不应关闭 Kestrel 持有的请求管道。
                request.Content = new StreamContent(context.Request.BodyReader.AsStream(leaveOpen: true));
                if (MediaTypeHeaderValue.TryParse(context.Request.ContentType, out var contentType))
                    request.Content.Headers.ContentType = contentType;
                request.Content.Headers.ContentLength = context.Request.ContentLength;
            }

            const string suffix = "-steamtool";
            foreach (var header in context.Request.Headers)
            {
                if (header.Key.Length > suffix.Length && header.Key.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    request.Headers.TryAddWithoutValidation(header.Key[..^suffix.Length], (IEnumerable<string?>)header.Value);
            }
            request.Headers.TryAddWithoutValidation("User-Agent", (IEnumerable<string?>)context.Request.Headers.UserAgent);

            using var client = cookieHttpClient.HttpClient;
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, context.RequestAborted);
            if (!response.IsSuccessStatusCode)
            {
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                return;
            }

            context.Response.StatusCode = StatusCodes.Status200OK;
            context.Response.ContentType = response.Content.Headers.ContentType?.ToString() ?? context.Request.ContentType;
            await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
        catch (Exception error) when (!context.Response.HasStarted && !context.RequestAborted.IsCancellationRequested)
        {
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            await context.Response.WriteAsync(error.Message, context.RequestAborted);
        }
    }

    static async Task HandleStatusCodeAsync(HttpContext context, int statusCode)
    {
        context.Response.StatusCode = statusCode;
        await context.Response.WriteAsync(string.Empty, context.RequestAborted);
    }

    /// <summary>
    /// 返回未匹配信息
    /// </summary>
    /// <param name="context"></param>
    /// <returns></returns>
    static Task Handle404NotFoundAsync(HttpContext context)
        => HandleStatusCodeAsync(context, StatusCodes.Status404NotFound);
}
