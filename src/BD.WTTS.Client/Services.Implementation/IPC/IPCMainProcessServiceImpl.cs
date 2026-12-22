using dotnetCampus.Ipc.CompilerServices.GeneratedProxies;
using dotnetCampus.Ipc.Context;
using dotnetCampus.Ipc.Pipes;
using dotnetCampus.Ipc.Utils.Logging;
using Windows.Win32;
using IPCLogLevel = dotnetCampus.Ipc.Utils.Logging.LogLevel;
using MSEXLogLevel = Microsoft.Extensions.Logging.LogLevel;

// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

/// <summary>
/// 主进程的 IPC 服务实现
/// </summary>
public sealed partial class IPCMainProcessServiceImpl : IPCMainProcessService
{
    int disposedState;
    bool IsDisposed => Volatile.Read(ref disposedState) != 0;
    IpcProvider? ipcProvider;
    readonly ILogger logger;
    readonly List<string> moduleNames = new();
    readonly ILoggerFactory loggerFactory;

    public IPCMainProcessServiceImpl(ILoggerFactory loggerFactory)
    {
        this.loggerFactory = loggerFactory;
        logger = loggerFactory.CreateLogger<IPCMainProcessServiceImpl>();
    }

    sealed class IpcLogger_ : IpcLogger
    {
        readonly ILogger logger;

        public IpcLogger_(ILoggerFactory loggerFactory, string name) : base(name)
        {
            logger = loggerFactory.CreateLogger(name);
        }

        static MSEXLogLevel Convert(IPCLogLevel logLevel)
        {
            if (logLevel <= IPCLogLevel.Debug)
                return MSEXLogLevel.Debug;
            return (MSEXLogLevel)logLevel;
        }

        protected override void Log<TState>(
            IPCLogLevel logLevel,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            logger.Log(Convert(logLevel), default, state, exception, formatter);
        }
    }

    readonly ConcurrentDictionary<string, Process> subProcesses = new();
    readonly ConcurrentDictionary<string, PeerProxy> connectedPeers = new();
    readonly ConcurrentDictionary<string, Func<IPCMainProcessService, ValueTask<Process?>>> startSubProcesses = new();
    readonly ConcurrentBag<string> isReconnected = new();

    void AddSubProcess(string moduleName, Process? process)
    {
        if (process == null)
            return;

        if (IsDisposed)
        {
            TryTerminateProcess(process);
            return;
        }

        if (subProcesses.TryGetValue(moduleName, out var process1))
        {
            bool hasExited = false;
            try
            {
                hasExited = process1.HasExited;
            }
            catch
            {

            }
            if (!hasExited)
            {
                try
                {
                    subProcesses.TryRemove(moduleName, out var _);
                    process1.KillEntireProcessTree();
                }
                catch
                {

                }
            }
            subProcesses[moduleName] = process;
        }
        else
        {
            subProcesses.TryAdd(moduleName, process);
        }

        // 若 AddSubProcess 与 DisposeAsyncCore 并发交叉，确保不会漏掉刚登记的子进程。
        if (IsDisposed && subProcesses.TryRemove(moduleName, out var raceProcess))
        {
            TryTerminateProcess(raceProcess);
        }
    }

    static void TryTerminateProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.KillEntireProcessTree();
        }
        catch
        {
        }
        finally
        {
            try
            {
                process.Dispose();
            }
            catch
            {
            }
        }
    }

    public Process? AddDaemonWithStartSubProcess(string moduleName, Func<IPCMainProcessService, Process?> @delegate)
    {
        if (IsDisposed)
            return null;

        ValueTask<Process?> StartSubProcessDelegate(IPCMainProcessService ipc)
        {
            var process = @delegate(ipc);
            return ValueTask.FromResult(process);
        }

        if (startSubProcesses.ContainsKey(moduleName))
        {
            startSubProcesses[moduleName] = StartSubProcessDelegate;
        }
        else
        {
            startSubProcesses.TryAdd(moduleName, StartSubProcessDelegate);
        }
        var process = @delegate?.Invoke(this);
        AddSubProcess(moduleName, process);
        return process;
    }

    public async ValueTask<Process?> AddDaemonWithStartSubProcessAsync(string moduleName, Func<IPCMainProcessService, ValueTask<Process?>> @delegate)
    {
        if (IsDisposed)
            return null;

        if (startSubProcesses.ContainsKey(moduleName))
        {
            startSubProcesses[moduleName] = @delegate;
        }
        else
        {
            startSubProcesses.TryAdd(moduleName, @delegate);
        }
        var process = await @delegate.Invoke(this);
        AddSubProcess(moduleName, process);
        return process;
    }

    public async ValueTask<Process?> StartSubProcessAsync(
        string fileName,
        bool isAdministrator = false,
        Action<ProcessStartInfo>? configure = null)
    {
        var pipeName = ipcProvider.ThrowIsNull().IpcContext.PipeName;
        var pid = Environment.ProcessId;
        //        const bool useShellExecute =
        //#if DEBUG
        //            true; // 调试模式下此子进程与主进程不使用同一个控制台窗口
        //#else
        //            false;
        //#endif
        // System.InvalidOperationException: The Process object must have the UseShellExecute property set to false in order to use environment variables.
        const bool useShellExecute = false;
        const bool createNoWindow =
#if DEBUG
            false; // 调试模式下显示窗口
#else
            true;
#endif

        if (OSShuttingDownHelper.IsSystemShuttingDown())
        {
            return null;
        }

#if LINUX 
        // 构建要执行的 shell 命令
        var shellStr =
            $"if [ -x \"{fileName}\" ]; then echo \"文件具有执行权限。\"; else chmod +x \"{fileName}\"; echo \"文件没有执行权限。\"; fi";
        // Linux 启动子模块前需要判断是否有 Exec 执行权限 
        Process.Start(Process2.BinBash, new string[]
        {
            "-c",
            shellStr,
        }).WaitForExit();

#endif

        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = useShellExecute,
            CreateNoWindow = createNoWindow,
        };
        psi.ArgumentList.Add(pipeName);
        psi.ArgumentList.Add(pid.ToString());
        psi.ArgumentList.Add(mSubProcessArgumentIndex2Model.Value);
        configure?.Invoke(psi);
#if !MACOS
        DotNetRuntimeHelper.AddEnvironment(psi);
#endif
        var nativeLibraryPath = Startup.NativeLibraryPath;
        if (!string.IsNullOrWhiteSpace(nativeLibraryPath))
        {
            psi.Environment.TryAdd(
                IPCSubProcessService.EnvKey_NativeLibraryPath,
                nativeLibraryPath);
        }
        if (isAdministrator
#if WINDOWS
            && !WindowsPlatformServiceImpl.IsPrivilegedProcess
#endif
            )
        {
#if WINDOWS
            // 若此前提权失败/被取消，重置状态；随后 StartProcessAsAdministratorAsync 访问 IPCRoot.Instance 时按需启动。
            IPlatformService.IPCRoot.ResetIfFailed();
#endif
            var psi_ = Serializable.SMP2(psi);
            var startPid = await IPlatformService.Instance.StartProcessAsAdministratorAsync(psi_);
            if (startPid == default)
                return default;
            try
            {
                var process = Process.GetProcessById(startPid);
                return process;
            }
            catch
            {
                return default;
            }
        }
        else
        {
            var process = Process.Start(psi);
            return process;
        }
    }

    readonly Lazy<string> mSubProcessArgumentIndex2Model = new(() =>
    {
        var m = new SubProcessArgumentIndex2Model
        {
            AppDataDirectory = IOPath.AppDataDirectory,
            CacheDirectory = IOPath.CacheDirectory,
        };
        var b = Serializable.SMP2(m);
        var s = b.Base64UrlEncode();
        return s;
    });

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static string _()
    {
#if DEBUG
        return "000";
#else
        return Random2.GenerateRandomString(randomChars: String2.LowerCaseLetters);
#endif
    }

    public void Run()
    {
        var tickCount64 = Environment.TickCount64;
        var pid = Environment.ProcessId;
        var ipcCfg = new IpcConfiguration
        {
            AutoReconnectPeers = true, // 允许重连
            IpcLoggerProvider = _ => new IpcLogger_(loggerFactory, nameof(IPCMainProcessServiceImpl)),
        };
#if WTTS_NATIVE_AOT
        ipcCfg.IpcObjectSerializer = dotnetCampus.Ipc.Serialization.GeneratedIpcJsonSerializer.Instance;
#endif
        ipcCfg.NamedPipeClientConnecting += IPCSubProcessServiceImpl.ValidateNamedPipeClientConnection;
        ipcProvider = new IpcProvider($"ipc_{_()}{tickCount64}{pid / 3}{pid % 3}", ipcCfg);
        ConfigureServices();
        ipcProvider.PeerConnected += IpcProvider_PeerConnected;
        ipcProvider.StartServer();

#if WINDOWS
        // 注册按需惰性启动回调：已提权或未触发管理员专属操作时不常驻额外的 -clt sudo 进程，节省内存与启动耗时。
        IPlatformService.IPCRoot.SetStarter(StartAdministratorServiceInBackground);
#endif
    }

#if WINDOWS
    void StartAdministratorServiceInBackground()
    {
        Task2.InBackground(async () =>
        {
            try
            {
                var processPath = Environment.ProcessPath;
                processPath.ThrowIsNull();
                var pipeName = ipcProvider.ThrowIsNull().IpcContext.PipeName;
                var pid = Environment.ProcessId;
                const string arguments_ =
                    $"-clt {IPlatformService.IPCRoot.CommandName} {IPlatformService.IPCRoot.args_PipeName} {{0}} {IPlatformService.IPCRoot.args_ProcessId} {{1}}";
                var arguments = string.Format(arguments_, pipeName, pid);
                var wasCanceled = false;
                var process = await AddDaemonWithStartSubProcessAsync(IPlatformService.IPCRoot.moduleName, async _ =>
                {
                    // 非管理员进程需要弹出 UAC（如 MSIX 商店版），绝不在用户取消或失败时连续重试弹框，避免多次 UAC 骚扰。
                    var maxAttempts = WindowsPlatformServiceImpl.IsPrivilegedProcess ? 4 : 1;
                    for (var attempt = 0; attempt < maxAttempts; attempt++)
                    {
                        if (OSShuttingDownHelper.IsSystemShuttingDown())
                            return null;
                        var (started, canceled) = WindowsPlatformServiceImpl.StartAsAdministratorWithStatus(processPath, arguments);
                        if (canceled)
                        {
                            wasCanceled = true;
                            return null;
                        }
                        if (started != null)
                            return started;
                    }
                    return null;
                });
                if (process == null)
                {
                    var message = wasCanceled
                        ? "The administrator service elevation was canceled by the user."
                        : "The administrator service could not be started.";
                    throw new InvalidOperationException(message);
                }
                try
                {
                    process.EnableRaisingEvents = true;
                    process.Exited += (_, _) => AdministratorExited(process);
                    if (process.HasExited)
                        AdministratorExited(process);
                }
                catch (Win32Exception)
                {
                    // Medium IL 句柄无法监听高权限子进程退出时依赖 IPC 连接状态。
                }
            }
            catch (Exception ex)
            {
                IPlatformService.IPCRoot.FailInitialization(ex);
                logger.LogError(ex, "Administrator service startup failed.");
            }
        });

        void AdministratorExited(Process process)
        {
            if (IsDisposed || IPlatformService.IPCRoot.IsCompleted)
                return;
            int exitCode;
            try
            {
                exitCode = process.ExitCode;
            }
            catch
            {
                exitCode = -1;
            }
            var exception = new InvalidOperationException($"The administrator service exited before IPC connected (exit {exitCode}).");
            IPlatformService.IPCRoot.FailInitialization(exception);
            logger.LogError(exception, "Administrator IPC initialization failed.");
        }
    }
#endif

    async void IpcProvider_PeerConnected(object? sender, PeerConnectedArgs e)
    {
#if DEBUG
        logger.LogInformation("收到 {peerName} 连接", e.Peer.PeerName);
#endif
        var pipeName = ipcProvider?.IpcContext.PipeName;
        if (IsDisposed || string.IsNullOrEmpty(pipeName))
            return;
        var moduleName = e.Peer.PeerName.TrimStart($"{pipeName}_");
        connectedPeers[moduleName] = e.Peer;

        var isReconnected = this.isReconnected.Contains(moduleName);
        if (!isReconnected) this.isReconnected.Add(moduleName);

        switch (moduleName)
        {
            case IPlatformService.IPCRoot.moduleName:
                if (!isReconnected)
                {
                    await IPlatformService.IPCRoot.SetIPC(this);
                }
                return;
        }

        if (Startup.Instance.TryGetPlugins(out var plugins))
        {
            foreach (var plugin in plugins)
            {
                if (plugin.UniqueEnglishName != moduleName)
                    continue;
                try
                {
                    await plugin.OnPeerConnected(isReconnected);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "IpcProvider_PeerConnected fail.");
                }
            }
        }
    }

    readonly HashSet<int> peerHashCodes = new();
    //readonly ConcurrentDictionary<string, DateTime> peerConnectionBrokenTimer = new();

    public async ValueTask<T?> GetServiceAsync<T>(string moduleName) where T : class
    {
        if (ipcProvider == null)
            return default;

        try
        {
            var peerName = IPCSubProcessModuleService.Constants.GetClientPipeName(
                moduleName, ipcProvider.IpcContext.PipeName);
            var peer = await ipcProvider.GetAndConnectToPeerAsync(peerName);

            if (peer != null)
            {
                var peerHashCode = peer.GetHashCode();
                if (peerHashCodes.Add(peerHashCode)) // peer 委托避免重复 +=
                {
#if DEBUG
                    peer.MessageReceived += (_, e) =>
                    {

                    };
                    peer.PeerReconnected += (_, _) =>
                    {
#if DEBUG
                        logger.LogError("断开重连 {peerName}", peer.PeerName);
#endif
                    };
#endif

                    peer.PeerConnectionBroken += async (_, _) =>
                    {
                        if (IsDisposed || ipcProvider == null)
                            return; // 被释放或者 ipc 提供者为 null 则跳过
#if DEBUG
                        logger.LogError("连接断开 {peerName}", peer.PeerName);
#endif
                        //try
                        //{
                        //    if (peerConnectionBrokenTimer.TryGetValue(moduleName, out var time))
                        //    {
                        //        if ((DateTime.Now - time).TotalMilliseconds >= 3700.5D)
                        //        {
                        //            // 4.7s 内多次触发不执行重新启动进程
                        //            return;
                        //        }
                        //    }
                        //}
                        //finally
                        //{
                        //    // 记录此模块当前断开连接的时间
                        //    peerConnectionBrokenTimer.AddOrUpdate(moduleName,
                        //        static _ => DateTime.Now,
                        //        static (_, _) => DateTime.Now);
                        //}

                        if (subProcesses.TryGetValue(moduleName, out var subProcess))
                        {
                            subProcesses.TryRemove(moduleName, out var _);
                            try
                            {
                                if (!subProcess.HasExited)
                                {
                                    subProcess.WaitForExit(3700);
                                    if (!subProcess.HasExited)
                                    {
                                        subProcess.KillEntireProcessTree();
                                    }
                                }
                            }
                            catch
                            {

                            }
                        }

                        if (!IsDisposed && startSubProcesses.TryGetValue(moduleName, out var startSubProcess))
                        {
                            // 连接断开时重新启动进程
                            await startSubProcess.Invoke(this);
                        }
                    };
                }

                var s = ipcProvider.CreateIpcProxy<T>(peer);
                return s;
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "get service fail, moduleName: {moduleName}, T: {t}.",
                moduleName,
                typeof(T));
        }

        return default;
    }

    async Task<(bool result, string moduleName)> ExitModuleCoreAsync(string moduleName)
    {
        try
        {
            var module = await GetServiceAsync<IPCSubProcessModuleService>(moduleName);
            module.ThrowIsNull().Dispose();

            return (true, moduleName);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "exit module fail, moduleName: {moduleName}.", moduleName);
            return (false, moduleName);
        }
    }

    public Task StartModule(string moduleName)
    {
        moduleNames.Add(moduleName);
        return Task.CompletedTask;
    }

    public async Task<bool> ExitModule(string moduleName)
    {
        (var r, var _) = await ExitModuleCoreAsync(moduleName);
        if (r) moduleNames.Remove(moduleName);
        return r;
    }

    public async Task<bool> ExitModules(IEnumerable<string> moduleNames)
    {
        var tasks = moduleNames.Select(ExitModuleCoreAsync);
        var result = await Task.WhenAll(tasks);
        foreach ((bool r, string moduleName) in result)
        {
            if (r) this.moduleNames.Remove(moduleName);
        }
        return result.All(static x => x.result);
    }

    public void WriteMessage(string? moduleName, byte[] bytes)
    {
#if !ANDROID && !IOS
        LogConsoleService.Current.WriteMessage(moduleName, bytes);
#endif
    }

    /// <summary>
    /// 配置服务
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void ConfigureServices()
    {
        RegisterService<IPCPlatformService, IPlatformService>();
#if (WINDOWS || MACCATALYST || MACOS || LINUX) && !(IOS || ANDROID)
        IHostsFileService? hostsFileService = Ioc.Get_Nullable<IHostsFileService>();
        if (hostsFileService != null)
            RegisterService(hostsFileService);
#endif
        RegisterService<IPCToastService>(this);

        var s = Startup.Instance;
        if (s.TryGetPlugins(out var plugins))
        {

            foreach (var plugin in plugins)
            {
                try
                {
                    plugin.ConfigureServices(ipcProvider!, s);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Plugin {name} IPC registration failed.", plugin.UniqueEnglishName);
                }
            }
        }
    }

    /// <summary>
    /// 注册 IPC 调用服务
    /// </summary>
    /// <typeparam name="T"></typeparam>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void RegisterService<T>()
        where T : class
        => ipcProvider!.CreateIpcJoint(Ioc.Get<T>());

    /// <summary>
    /// 注册 IPC 调用服务
    /// </summary>
    /// <typeparam name="T"></typeparam>
    /// <typeparam name="TImpl"></typeparam>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void RegisterService<T, TImpl>()
        where T : class
        where TImpl : T
        => ipcProvider!.CreateIpcJoint<T>(Ioc.Get<TImpl>());

    /// <summary>
    /// 注册 IPC 调用服务
    /// </summary>
    /// <typeparam name="T"></typeparam>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void RegisterService<T>(T value)
        where T : class
        => ipcProvider!.CreateIpcJoint(value);

    public async ValueTask DisposeAsync()
    {
        await DisposeAsyncCore().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }

    async ValueTask DisposeAsyncCore()
    {
        if (Interlocked.Exchange(ref disposedState, 1) != 0)
            return;

        // 先置释放标志并清空拉起委托，防止关闭管道触发 PeerConnectionBroken 时重新拉起子进程。
        startSubProcesses.Clear();
#if WINDOWS
        IPlatformService.IPCRoot.SetStarter(null);
        IPlatformService.IPCRoot.FailInitialization(new OperationCanceledException("IPC main process is shutting down."));
#endif

        var peers = connectedPeers.ToArray();
        connectedPeers.Clear();
        var processes = subProcesses.ToArray();
        subProcesses.Clear();

        var provider = ipcProvider;
        if (provider != null && peers.Length > 0)
        {
            // 先通过 IPC 优雅通知已连接子进程退出（在 MSIX 中等权限主进程 -> 高权限子进程下同样有效）。
            var notifyTasks = new Task[peers.Length];
            for (var i = 0; i < peers.Length; i++)
            {
                var peer = peers[i].Value;
                notifyTasks[i] = Task.Run(() =>
                {
                    try
                    {
                        provider.CreateIpcProxy<IPCSubProcessModuleService>(peer).Dispose();
                    }
                    catch
                    {
                    }
                });
            }

            try
            {
                await Task.WhenAll(notifyTasks).WaitAsync(TimeSpan.FromMilliseconds(800)).ConfigureAwait(false);
            }
            catch
            {
            }
        }

        // 释放托管状态(托管对象)
        provider = Interlocked.Exchange(ref ipcProvider, null);
        try
        {
            provider?.Dispose();
        }
        catch (InvalidOperationException)
        {
            // Unhandled exception. System.InvalidOperationException: 未启动之前，不能获取 IpcServerService 属性的值
            // at dotnetCampus.Ipc.Pipes.IpcProvider.get_IpcServerService()
            // at dotnetCampus.Ipc.Pipes.IpcProvider.Dispose()
            // at BD.WTTS.Services.Implementation.IPCServiceImpl.Dispose(Boolean disposing)
        }

        // 短暂等待子进程自然退出，超时仍残留则直接清理整个进程树。
        if (processes.Length > 0)
        {
            var deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency;
            foreach (var (_, process) in processes)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        var remainingMs = (int)Math.Max(0, (deadline - Stopwatch.GetTimestamp()) * 1000 / Stopwatch.Frequency);
                        if (remainingMs > 0)
                            process.WaitForExit(remainingMs);
                        if (!process.HasExited)
                            process.KillEntireProcessTree();
                    }
                }
                catch
                {
                }
                finally
                {
                    try
                    {
                        process.Dispose();
                    }
                    catch
                    {
                    }
                }
            }
        }
    }
}
