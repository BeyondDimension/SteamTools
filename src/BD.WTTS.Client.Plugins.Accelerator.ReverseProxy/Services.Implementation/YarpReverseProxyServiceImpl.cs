using Microsoft.AspNetCore.HostFiltering;
using NLog.Web;

// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

sealed partial class YarpReverseProxyServiceImpl : ReverseProxyServiceImpl, IReverseProxyService, IReverseProxySettings, IAsyncDisposable
{
    static readonly string RootPath = Path.Combine(IOPath.AppDataDirectory, "Yarp");

    readonly SemaphoreSlim lifecycle = new(1, 1);
    volatile WebApplication? app;
    volatile IFlowAnalyzer? flowAnalyzer;
    CancellationTokenSource? renewal;
    bool disposed;
    readonly IPCSubProcessService ipc;
    readonly IPCToastService toast;
    readonly IPCPlatformService platformService;

    public YarpReverseProxyServiceImpl(
        IPCSubProcessService ipc,
        DnsAnalysisServiceImpl dnsAnalysisServiceImpl,
        DnsDohAnalysisService dnsDohAnalysisService,
        ICertificateManager certificateManager) : base(dnsAnalysisServiceImpl, dnsDohAnalysisService)
    {
        this.ipc = ipc;
        platformService = GetIPCService<IPCPlatformService>(nameof(platformService));
        toast = GetIPCService<IPCToastService>(nameof(toast));
        CertificateManager = (CertificateManagerImpl)certificateManager;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    TIPCService GetIPCService<TIPCService>(string paramName) where TIPCService : class
    {
        var ipcService = ipc.GetService<TIPCService>() ?? throw new ArgumentNullException(paramName);
        ipcAddSingletonServices += s =>
        {
            s.AddSingleton(ipcService);
        };
        return ipcService;
    }

    public override CertificateManagerImpl CertificateManager { get; }

    public override bool ProxyRunning => app != null;

    public async Task<StartProxyResult> StartProxyAsync(byte[] reverseProxySettings)
    {
        await lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (app != null)
                return StartProxyResultCode.Ok;
            return await StartFromSettingsAsync(reverseProxySettings).ConfigureAwait(false);
        }
        finally
        {
            lifecycle.Release();
        }
    }

    protected override StartProxyResultCode CheckRootCertificate() =>
        CertificateManager.IsRootCertificateInstalled
            ? StartProxyResultCode.Ok
            : CertificateManager.SetupRootCertificateWithResult();

    async Task WatchCertificateAsync(CancellationToken token)
    {
        try
        {
            DateTimeOffset lastExpiry = DateTimeOffset.MinValue;
            while (!token.IsCancellationRequested)
            {
                using (var certificate = CertificateManager.GetPublicRootCertificate())
                {
                    if (certificate == null || certificate.NotAfter.ToUniversalTime() <= lastExpiry.UtcDateTime)
                        return;
                    lastExpiry = certificate.NotAfter.ToUniversalTime();
                }
                await CertificateValidation.WaitForExpiryAsync(lastExpiry, TimeProvider.System, token).ConfigureAwait(false);
                await lifecycle.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    token.ThrowIfCancellationRequested();
                    // 叶证书的到期时间不会晚于根证书，下一次握手会自动载入新证书。
                    // 无需重启 Kestrel，也不应中断下载、清空脚本设置。
                    if (CertificateManager.SetupRootCertificateWithResult() != StartProxyResultCode.Ok)
                        return;
                }
                finally
                {
                    lifecycle.Release();
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            OnException(ex);
        }
    }

    protected override Task<StartProxyResult> StartProxyImpl() => StartProxyCoreAsync();

    readonly string[] allowedHosts = ["*",];

#if WINDOWS
    /// <summary>
    /// https://learn.microsoft.com/zh-cn/dotnet/core/extensions/globalization-icu#determine-if-your-app-is-using-icu
    /// </summary>
    /// <returns></returns>
    static bool ICUMode()
    {
        SortVersion sortVersion = CultureInfo.InvariantCulture.CompareInfo.Version;
        byte[] bytes = sortVersion.SortId.ToByteArray();
        int version = bytes[3] << 24 | bytes[2] << 16 | bytes[1] << 8 | bytes[0];
        return version != 0 && version == sortVersion.FullVersion;
    }

    static bool IcuTest(IEnumerable<string> incoming)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362) && ICUMode())
        {
            // https://learn.microsoft.com/zh-cn/dotnet/core/extensions/globalization-icu#icu-on-windows
            // 与 .NET 6 和 .NET 5 相比，.NET 7 及更高版本能够在早期 Windows 版本上加载 ICU
            // 通常问题出在 1703 ~ 1903 之间的 Windows 版本
            try
            {
                // https://github.com/dotnet/aspnetcore/blob/v9.0.2/src/Middleware/HostFiltering/src/MiddlewareConfigurationManager.cs#L67
                foreach (var entry in incoming)
                {
                    // Punycode. Http.Sys requires you to register Unicode hosts, but the headers contain punycode.
                    var host = new HostString(entry).ToUriComponent();
                }
                return true;
            }
            catch
            {
                return false;
            }
        }
        else
        {
            return true;
        }
    }
#endif

    async Task<StartProxyResult> StartProxyCoreAsync()
    {
#if WINDOWS
        if (!IcuTest(allowedHosts))
        {
            return StartProxyResultCode.IcuTestFail;
        }
#endif
        // https://github.com/dotnetcore/FastGithub/blob/2.1.4/FastGithub/Program.cs#L29
        WebApplication? starting = null;
        try
        {
            IOPath.DirCreateByNotExists(RootPath);

            var applicationOptions = new WebApplicationOptions
            {
                ContentRootPath = RootPath,
                WebRootPath = RootPath,
            };
#if WTTS_NATIVE_AOT
            var builder = WebApplication.CreateSlimBuilder(applicationOptions);
            // The slim host omits these transports; acceleration still needs TLS and HTTP/3.
            builder.WebHost.UseKestrelHttpsConfiguration().UseQuic();
#else
            var builder = WebApplication.CreateBuilder(applicationOptions);
#endif

            builder.Logging.ClearProviders();
            builder.Logging.AddProvider(new LogConsoleService.Utf8StringLoggerProvider(AssemblyInfo.Accelerator));

            builder.Services.AddHostFiltering(o =>
            {
                o.AllowEmptyHosts = true;
                o.AllowedHosts = allowedHosts;
            });

            builder.Host.UseNLog();
            StartupConfigureServices(builder.Services);
            builder.WebHost.UseShutdownTimeout(TimeSpan.FromSeconds(1d));
            builder.WebHost.UseKestrel(options =>
            {
                options.AddServerHeader = false;
                options.RequestHeaderEncodingSelector = _ => Encoding.UTF8;
                options.ResponseHeaderEncodingSelector = _ => Encoding.UTF8;
                options.NoLimit();
#if WINDOWS
#if !NET7_0_OR_GREATER
                if (OperatingSystem2.IsWindows7())
                {
                    //https://github.com/dotnet/aspnetcore/issues/22563
                    options.ConfigureHttpsDefaults(httpsOptions =>
                    {
                        httpsOptions.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13;
                    });
                }
#endif
                //options.ListenSshReverseProxy();
                //options.ListenGitReverseProxy();
#endif

                if (ProxyMode is ProxyMode.System or ProxyMode.PAC or ProxyMode.VPN)
                {
                    options.ListenHttpProxy();
                }
                else
                {
                    // Hosts 模式通过 Hosts 记录访问，记录只映射 IP、不携带端口，客户端只会访问 443/80 默认端口，
                    // 若沿用 IReverseProxyConfig 自动挑选的端口（443 被占用时会变成 444 等）加速将不生效，因此固定端口；
                    // 其他模式（阻包拦截等）由自身完成端口重定向，仍沿用自动选择的可用端口。
                    var isHostsMode = ProxyMode is ProxyMode.Hosts;
                    int? httpsPort = isHostsMode ? 443 : null;
                    int? httpPort = isHostsMode ? 80 : null;
                    options.ListenHttpsReverseProxy(httpsPort);
                    if (EnableHttpProxyToHttps)
                        options.ListenHttpReverseProxy(httpPort);
                }
            });

            starting = builder.Build();
            starting.UseHostFiltering();
            StartupConfigure(starting);

            await starting.StartAsync().ConfigureAwait(false);
            flowAnalyzer = starting.Services.GetRequiredService<IFlowAnalyzer>();
            app = starting;
            renewal = new CancellationTokenSource();
            _ = WatchCertificateAsync(renewal.Token);
            return StartProxyResultCode.Ok;
        }
        catch (Exception ex)
        {
            OnException(ex);
            if (starting != null)
            {
                try
                {
                    await starting.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception disposeException)
                {
                    OnException(disposeException);
                }
            }
            return IsListenerBindFailure(ex)
                ? new StartProxyResult(StartProxyResultCode.ListenerBindFailed, ex.ToString())
                : ex;
        }
    }

    static bool IsListenerBindFailure(Exception exception)
    {
        for (Exception? current = exception; current != null; current = current.InnerException)
        {
            if (current is System.Net.Sockets.SocketException socketException &&
                socketException.SocketErrorCode is System.Net.Sockets.SocketError.AccessDenied or System.Net.Sockets.SocketError.AddressAlreadyInUse)
                return true;
        }
        return false;
    }

    public void Exit()
    {
        ipc.Dispose();
    }

    public Task StopProxyAsync() => StopCoreAsync(disposing: false);

    async Task StopCoreAsync(bool disposing)
    {
        await lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            disposed |= disposing;
            renewal?.Cancel();
            renewal?.Dispose();
            renewal = null;
            var running = app;
            app = null;
            flowAnalyzer = null;
            Scripts = null;
            if (running != null)
            {
                try
                {
                    await running.StopAsync().ConfigureAwait(false);
                }
                finally
                {
                    await running.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
        finally
        {
            lifecycle.Release();
        }
    }

    public byte[]? GetFlowStatistics_Bytes()
    {
        var analyzer = flowAnalyzer;
        return analyzer == null ? null : Serializable.SMP2(analyzer.GetFlowStatistics());
    }

    static readonly Guid logStreamId = Guid.NewGuid();

    public Task<ProxyLogUpdate?> GetLogUpdateAsync(Guid streamId, long offset)
    {
        var (end, reset, utf8) = LogConsoleService.Builder.ReadSince(streamId == logStreamId ? offset : -1);
        return Task.FromResult<ProxyLogUpdate?>(reset || utf8.Length != 0
            ? new(logStreamId, end, reset, utf8)
            : null);
    }

    protected override void DisposeCore() => StopCoreAsync(disposing: true).GetAwaiter().GetResult();

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await StopCoreAsync(disposing: true).ConfigureAwait(false);
        Dispose(disposing: false);
        GC.SuppressFinalize(this);
    }
}
