// https://github.com/dotnetcore/FastGithub/blob/2.1.4/FastGithub.HttpServer/KestrelServerOptionsExtensions.cs

// ReSharper disable once CheckNamespace
namespace Microsoft.AspNetCore.Hosting;

public static class KestrelServerOptionsExtensions
{
    /// <summary>
    /// 无限制
    /// </summary>
    /// <param name="options"></param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void NoLimit(this KestrelServerOptions options)
    {
        options.Limits.MaxRequestBodySize = null;
        options.Limits.MinResponseDataRate = null;
        options.Limits.MinRequestBodyDataRate = null;
    }

    /// <summary>
    /// 监听 Http 代理
    /// </summary>
    /// <param name="options"></param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void ListenHttpProxy(this KestrelServerOptions options)
    {
        var reverseProxyConfig = options.ApplicationServices.GetRequiredService<IReverseProxyConfig>();
        var httpProxyPort = reverseProxyConfig.HttpProxyPort;

        options.Listen(IReverseProxyService.Constants.Instance.ProxyIp, httpProxyPort, listen =>
        {
            // CONNECT 建立的是 TCP 隧道，不能把本地代理端口作为源站的 QUIC 端口发布给客户端。
            listen.Protocols = HttpProtocols.Http1AndHttp2;
            var proxyMiddleware = options.ApplicationServices.GetRequiredService<HttpProxyMiddleware>();
            var tunnelPassThroughMiddleware = options.ApplicationServices.GetRequiredService<TunnelPassThroughMiddleware>();
            var tunnelMiddleware = options.ApplicationServices.GetRequiredService<TunnelMiddleware>();

            listen.UseFlowAnalyze();
            listen.Use(next => context => proxyMiddleware.InvokeAsync(next, context));
            listen.Use(next => context => tunnelPassThroughMiddleware.InvokeAsync(next, context));
            listen.UseTls();
            listen.Use(next => context => tunnelMiddleware.InvokeAsync(next, context));
        });

        options.GetLogger().LogInformation(
            "Configuring HTTP proxy listener at {ProxyIp}:{httpProxyPort}.",
            IReverseProxyService.Constants.Instance.ProxyIp, httpProxyPort);
    }

#if WINDOWS
    /// <summary>
    /// 监听 SSH 反向代理
    /// </summary>
    /// <param name="options"></param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void ListenSshReverseProxy(this KestrelServerOptions options)
    {
        var sshPort = IReverseProxyConfig.SshPort;
        options.ListenLocalhost(sshPort, listen =>
        {
            listen.UseFlowAnalyze();
            listen.UseConnectionHandler<GithubSshReverseProxyHandler>();
        });

        var logger = options.GetLogger();
        logger.LogInformation(
            "Listened ssh://localhost:{sshPort}, the SSH reverse proxy service of GitHub is started.", sshPort);
    }
#endif

#if WINDOWS
    /// <summary>
    /// 监听 Git 反向代理
    /// </summary>
    /// <param name="options"></param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void ListenGitReverseProxy(this KestrelServerOptions options)
    {
        var gitPort = IReverseProxyConfig.GitPort;
        options.ListenLocalhost(gitPort, listen =>
        {
            listen.UseFlowAnalyze();
            listen.UseConnectionHandler<GithubGitReverseProxyHandler>();
        });

        var logger = options.GetLogger();
        logger.LogInformation(
            "Listened git://localhost:{gitPort}, the Git reverse proxy service of GitHub has been started.", gitPort);
    }
#endif

    /// <summary>
    /// 监听 HTTP 反向代理
    /// </summary>
    /// <param name="options"></param>
    /// <param name="httpPort">监听端口，为 <see langword="null"/> 时使用 <see cref="IReverseProxyConfig.HttpPort"/> 自动选择的可用端口</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void ListenHttpReverseProxy(this KestrelServerOptions options, int? httpPort = null)
    {
        var port = httpPort ?? IReverseProxyConfig.HttpPort;
        options.Listen(IReverseProxyService.Constants.Instance.ProxyIp, port);

        var logger = options.GetLogger();
        logger.LogInformation(
            "Listened http://{ProxyIp}:{httpPort}, HTTP reverse proxy service startup completed.",
            IReverseProxyService.Constants.Instance.ProxyIp, port);
    }

    /// <summary>
    /// 监听 HTTPS 反向代理
    /// </summary>
    /// <param name="options"></param>
    /// <param name="httpsPort">监听端口，为 <see langword="null"/> 时使用 <see cref="IReverseProxyConfig.HttpsPort"/> 自动选择的可用端口</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void ListenHttpsReverseProxy(this KestrelServerOptions options, int? httpsPort = null)
    {
        var domainResolver = options.ApplicationServices.GetRequiredService<IDomainResolver>();
        domainResolver.CheckIpv6SupportAsync();

        var port = httpsPort ?? IReverseProxyConfig.HttpsPort;
        options.Listen(IReverseProxyService.Constants.Instance.ProxyIp, port, listen =>
        {
            listen.Protocols = HttpProtocols.Http1AndHttp2AndHttp3;
            listen.UseFlowAnalyze();
            listen.UseTls();
        });

        var logger = options.GetLogger();
        logger.LogInformation(
            "Listened https://{ProxyIp}:{httpsPort}, HTTPS reverse proxy service startup completed.",
            IReverseProxyService.Constants.Instance.ProxyIp, port);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static ILogger GetLogger(this KestrelServerOptions kestrel)
    {
        var loggerFactory = kestrel.ApplicationServices.GetRequiredService<ILoggerFactory>();
        return loggerFactory.CreateLogger(TAG);
    }

    const string TAG = "KestrelServerOptEx";

}
