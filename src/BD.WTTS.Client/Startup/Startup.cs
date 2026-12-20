#if (WINDOWS || MACCATALYST || MACOS || LINUX) && !(IOS || ANDROID)
using System.CommandLine;
#endif
#if WINDOWS
using BD.WTTS.Helpers;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
#endif

// ReSharper disable once CheckNamespace
namespace BD.WTTS;

/// <summary>
/// 应用程序启动
/// </summary>
public abstract partial class Startup
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void SetConsoleTitle(string title)
    {
        try
        {
            Console.Title = title;
        }
        catch
        {

        }
    }

#if (WINDOWS || MACCATALYST || MACOS || LINUX) && !(IOS || ANDROID)
    string[]? args;
    string? pendingProtocolUrl;
#if WINDOWS
    bool launchedBySkipUac;
#endif

    public Startup(string[]? args = null)
    {
        // 从 Main 函数中启动传递 string[] args，从其他地方启动传递 null
        this.args = args;
        instance = this;
    }

#if WINDOWS
    /// <summary>
    /// 处理协议激活参数
    /// </summary>
    /// <param name="args"></param>
    /// <returns></returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static string? GetProtocolActivationUriString(IProtocolActivatedEventArgs args)
    {
        var uri = args.Uri;
        if (uri == null)
            return null;

        return !string.IsNullOrEmpty(uri.OriginalString)
            ? uri.OriginalString
            : uri.AbsoluteUri;
    }
#endif

    /// <summary>
    /// 获取命令行参数，返回 <see langword="null"/> 时执行退出
    /// </summary>
    /// <returns></returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    string[]? GetCommandLineArgs()
    {
        if (IsDesignMode)
            return Array.Empty<string>();

#if WINDOWS
        if (DesktopBridge.IsRunningAsUwp)
        {
            try
            {
                var activatedArgs = AppInstance.GetActivatedEventArgs();
                if (activatedArgs != null)
                {
                    switch (activatedArgs.Kind)
                    {
                        case ActivationKind.Protocol:
                            if (activatedArgs is IProtocolActivatedEventArgs protocolActivatedEventArgs)
                            {
                                var urlString = GetProtocolActivationUriString(protocolActivatedEventArgs);
                                if (!string.IsNullOrWhiteSpace(urlString))
                                {
                                    var handledArgs = GetArgsByCustomUrlScheme(urlString);
                                    if (handledArgs != null)
                                        this.args = handledArgs;
                                    else if (IsMainProcessProtocolUrl(urlString))
                                        pendingProtocolUrl = urlString;
                                }
                            }
                            break;
                        case ActivationKind.StartupTask:
                            this.args = IPlatformService.SystemBootRunArguments.Split(' ');
                            break;
                    }
                }
            }
            catch
            {
            }
        }
#endif

        Span<string> args;
        if (this.args != null)
        {
            args = this.args.AsSpan();
        }
        else
        {
            // Environment.GetCommandLineArgs()[0] 为程序启动进程文件路径
            args = Environment.GetCommandLineArgs().AsSpan();
            args = args[1..];
        }

        if (args.Length >= 1)
        {
            #region CUSTOM_URL_SCHEME

            var argsByCustomUrlScheme = GetArgsByCustomUrlScheme(args[0]);
            if (argsByCustomUrlScheme != null)
            {
                args = argsByCustomUrlScheme;
            }
            else if (IsMainProcessProtocolUrl(args[0]))
            {
                pendingProtocolUrl = args[0];
                args = Span<string>.Empty;
            }

            #endregion
        }

        IsMainProcess = args.IsEmpty;
        IsConsoleLineToolProcess = !IsMainProcess &&
            string.Equals(args[0], clt_, StringComparison.OrdinalIgnoreCase);

        if (IsConsoleLineToolProcess) // 命令行模式
        {
            if (args.Length == 2 &&
                string.Equals(args[1], command_main,
                StringComparison.OrdinalIgnoreCase))
            {
                // -clt main 禁止使用此参数
                return null;
            }
            else
            {
                args = args[1..];
                if (args.IsEmpty)
                {
                    // 无参数且不为主进程的清空使用 help 参数
                    return new[] { help_ };
                }
                return args.ToArray();
            }
        }
        else
        {
            // 返回启动主进程的参数
            return new[] { command_main };
        }
    }

    #region 自定义协议

    const string customUrlSchemeArgs = $"{Constants.CUSTOM_URL_SCHEME}args";
    const string customUrlSchemeArgs2 = $"{Constants.CUSTOM_URL_SCHEME}args/";

    public static bool IsMainProcessProtocolUrl(string? urlString) =>
        !string.IsNullOrWhiteSpace(urlString) &&
        urlString.Trim().StartsWith(Constants.UrlSchemes.Login, StringComparison.OrdinalIgnoreCase);

    public static string[]? GetArgsByCustomUrlScheme(string? urlString)
    {
        if (string.IsNullOrWhiteSpace(urlString))
            return null;

        urlString = urlString.Trim();
        if (urlString.StartsWith(customUrlSchemeArgs2, StringComparison.OrdinalIgnoreCase))
        {
            return GetArgsByCustomUrlSchemeCore(urlString[customUrlSchemeArgs2.Length..]);
        }
        else if (urlString.StartsWith(customUrlSchemeArgs, StringComparison.OrdinalIgnoreCase))
        {
            return GetArgsByCustomUrlSchemeCore(urlString[customUrlSchemeArgs.Length..]);
        }
        else if (TryDecodeSchemePayload(urlString, Constants.UrlSchemes.SwitchAccount, out var account))
        {
            return [clt_, "steam", "-account", account];
        }
        else if (TryDecodeSchemePayload(urlString, Constants.UrlSchemes.FakeApp, out var fakeAppId))
        {
            return [clt_, "app", "-id", fakeAppId];
        }
        else if (TryDecodeSchemePayload(urlString, Constants.UrlSchemes.SteamAchievement, out var achievementAppId))
        {
            return [clt_, "app", "-id", achievementAppId, "-achievement"];
        }
        else if (TryDecodeSchemePayload(urlString, Constants.UrlSchemes.SteamCloudManager, out var cloudAppId))
        {
            return [clt_, "app", "-id", cloudAppId, "-cloudmanager"];
        }
        return null;
    }

    static bool TryDecodeSchemePayload(string urlString, string prefix, out string payload)
    {
        payload = string.Empty;
        if (!urlString.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return false;

        var raw = urlString[prefix.Length..].TrimEnd('/');
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        payload = HttpUtility.UrlDecode(raw).Trim();
        return !string.IsNullOrWhiteSpace(payload);
    }

    static string[] GetArgsByCustomUrlSchemeCore(string value)
    {
        var decoded = HttpUtility.UrlDecode(value.TrimEnd('/'));
        return SplitCommandLineArguments(decoded);
    }

    static string[] SplitCommandLineArguments(string commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
            return Array.Empty<string>();

        var result = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;
        var hasToken = false;

        for (var i = 0; i < commandLine.Length; i++)
        {
            var c = commandLine[i];
            if (c == '\\' && i + 1 < commandLine.Length && commandLine[i + 1] == '"')
            {
                current.Append('"');
                hasToken = true;
                i++;
                continue;
            }
            if (c == '"')
            {
                inQuotes = !inQuotes;
                hasToken = true;
                continue;
            }
            if (char.IsWhiteSpace(c) && !inQuotes)
            {
                if (hasToken || current.Length > 0)
                {
                    result.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }
                continue;
            }
            current.Append(c);
            hasToken = true;
        }

        if (hasToken || current.Length > 0)
        {
            result.Add(current.ToString());
        }

        return result.ToArray();
    }

    #endregion

    /// <summary>
    /// 启动应用程序
    /// </summary>
    /// <returns></returns>
    public virtual async Task<int> StartAsync()
    {
#if DEBUG
        Console.WriteLine("BaseDirectory: " + AppContext.BaseDirectory);
#endif
#if DEBUG && WINDOWS
        if (!IsDesignMode)
        {
            var apartmentState = Thread.CurrentThread.GetApartmentState();
            if (apartmentState != ApartmentState.STA)
            {
                throw new ArgumentOutOfRangeException("CurrentThread != ApartmentState.STA");
            }
        }

#endif

#if WINDOWS
        var isRunningAsUwp = DesktopBridgeHelper.Init();
        var rawArgsForElevation = this.args ?? GetProcessCommandLineArgsWithoutExecutable();
        var cleanedRawArgs = WindowsTaskScheduler.StripSkipUacInternalArgs(rawArgsForElevation, out launchedBySkipUac);
        if (this.args != null || launchedBySkipUac || cleanedRawArgs.Length != rawArgsForElevation.Length)
            this.args = cleanedRawArgs;
#endif

        var skipTeardown = false;
        try
        {
#if STARTUP_WATCH_TRACE || DEBUG
            WatchTrace.Start();
#endif

            var args = GetCommandLineArgs();
            if (args == null)
            {
                skipTeardown = true;
                return 0;
            }

#if WINDOWS
            if (await TryHandleWindowsSelfElevationAsync(args, cleanedRawArgs, isRunningAsUwp, launchedBySkipUac))
            {
                skipTeardown = true;
                return 0;
            }
#endif

            if (args.FirstOrDefault() == IPlatformService.IPCRoot.CommandName)
            {
                ModuleName = IPlatformService.IPCRoot.moduleName;
            }

            #region PlatformPrerequisite 平台先决条件

            if (!IsDesignMode) // 仅在非设计器中执行
            {
#if WINDOWS // Windows 需要检查兼容性
                if (args.Length == 0 && !IsCustomEntryPoint && !CompatibilityCheck(AppContext.BaseDirectory))
                    return 0;
#elif MACOS // macOS 需要初始化 NSApplication
                NSApplication.Init();
#endif
#if STARTUP_WATCH_TRACE || DEBUG
                WatchTrace.Record("PlatformPrerequisite");
#endif
            }

            #endregion

            #region CustomAppDomain 自定义应用程序域

#if WINDOWS || LINUX
#if WINDOWS && !WTTS_NATIVE_AOT
            GlobalDllImportResolver.RegisterJitResolver();
#else
            // 监听当前应用程序域的程序集加载
            AppDomain.CurrentDomain.AssemblyLoad += (_, args)
                => CurrentDomain_AssemblyLoad(args.LoadedAssembly);
            static void CurrentDomain_AssemblyLoad(Assembly loadedAssembly)
            {
#if WTTS_NATIVE_AOT
                var asmName = loadedAssembly.GetName().Name;
                if (string.IsNullOrEmpty(asmName) ||
                    asmName.StartsWith("System.", StringComparison.Ordinal) ||
                    asmName.StartsWith("Microsoft.", StringComparison.Ordinal) ||
                    asmName is "mscorlib" or "netstandard" or "WindowsBase")
                {
                    return;
                }
#endif
#if DEBUG
                if (DebugConsole.WriteAssemblyLoad)
                {
                    DebugConsole.WriteLine($"loadasm: {loadedAssembly}, location: {loadedAssembly.Location}");
                }
#endif
                // 使用 native 文件夹导入解析本机库
                try
                {
                    NativeLibrary.SetDllImportResolver(loadedAssembly, GlobalDllImportResolver.Delegate);
                }
                catch
                {
                    // ArgumentNullException assembly 或 resolver 为 null。
                    // ArgumentException 已为此程序集设置解析程序。
                    // 此每程序集解析程序是第一次尝试解析此程序集启动的本机库加载。
                    // 此方法的调用方应仅为自己的程序集注册解析程序。
                    // 每个程序集只能注册一个解析程序。 尝试注册第二个解析程序失败并出现 InvalidOperationException。
                    // https://learn.microsoft.com/zh-cn/dotnet/api/system.runtime.interopservices.nativelibrary.setdllimportresolver
                }
            }
            var assemblies = AppDomain.CurrentDomain.GetAssemblies();
            foreach (var assembly in assemblies)
                CurrentDomain_AssemblyLoad(assembly);
#endif
#if STARTUP_WATCH_TRACE || DEBUG
            WatchTrace.Record("CustomAppDomain.AssemblyLoad");
#endif

#if !WTTS_NATIVE_AOT
            // 自定义当前应用程序域程序集解析
            static string GetAssemblyLocation()
            {
                try
                {
                    var value = typeof(Startup).Assembly.Location;
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        value = Path.GetDirectoryName(value);
                        if (!string.IsNullOrWhiteSpace(value))
                        {
                            return value;
                        }
                    }
                }
                catch
                {

                }
                return AppContext.BaseDirectory;
            }
            var assemblyLocation = GetAssemblyLocation();
            AppDomain.CurrentDomain.AssemblyResolve += (_, args) =>
            {
                try
                {
                    var fileNameWithoutEx = args.Name.Split(',',
                    StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                    if (!string.IsNullOrEmpty(fileNameWithoutEx))
                    {
                        var isResources = fileNameWithoutEx.EndsWith(".resources");
                        if (isResources)
                        {
                            // System.Composition.Convention.resources
                            // 已包含默认资源，通过反射调用已验证成功
                            // typeof(ConventionBuilder).Assembly.GetType("System.SR").GetProperty("ArgumentOutOfRange_InvalidEnumInSet", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null)
                            goto RENULL;
                        }
                        // 当前根目录下搜索程序集
                        var fileName = $"{fileNameWithoutEx}.dll";
                        var filePath = Path.Combine(assemblyLocation, fileName);
                        if (File.Exists(filePath))
                            return Assembly.LoadFrom(filePath);
                    }
                }
                catch
                {

                }
#if DEBUG
                if (DebugConsole.WriteAssemblyResolve)
                {
                    DebugConsole.WriteLine($"asm-resolve fail, name: {args.Name}");
                }
#endif
            RENULL: return null;
            };
#if STARTUP_WATCH_TRACE || DEBUG
            WatchTrace.Record("CustomAppDomain.AssemblyResolve");
#endif
#endif
#endif

            #endregion

            #region RuntimeConfiguration 运行时配置

            // 注册 MemoryPack 某些自定义类型的格式化，如 Cookie, IPAddress, RSAParameters
#if WTTS_NATIVE_AOT
            MemoryPackFormatterProvider.Register<MemoryPackFormatters>();
#else
            HashSet<Type> types = new();
            MemoryPackFormatters.OnRegister = type => types.Add(type);
            MemoryPackFormatterProvider.Register<MemoryPackFormatters>();
            MemoryPackFormatters.OnRegister = null;
            InitNJsonSerializer(types);
#endif

            // 添加 .NET Framework 中可用的代码页提供对编码提供程序
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

            // fix The request was aborted: Could not create SSL/TLS secure channel
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | SecurityProtocolType.Tls13;

#if STARTUP_WATCH_TRACE || DEBUG
            WatchTrace.Record("RuntimeConfiguration");
#endif

            #endregion

            #region InitFileSystem 初始化文件系统

            // 设置 IOPath.AppDataDirectory 与 IOPath.CacheDirectory 的路径
            try
            {
#if MACOS || MACCATALYST || IOS
                MacCatalystFileSystem.InitFileSystem();
#elif LINUX
                LinuxFileSystem.InitFileSystem();
#elif WINDOWS
                if (isRunningAsUwp)
                {
                    WindowsRuntimeFileSystem.InitFileSystem();
                }
                else
                {
                    WindowsFileSystem.InitFileSystem();
                }
#elif ANDROID
                FileSystemEssentials.InitFileSystem();
#else
                FileSystem2.InitFileSystem();
#endif
            }
            catch (UnauthorizedAccessException ex)
            {
#if WINDOWS
                var mbText =
$"""
Failed to initialize FileSystem, access denied.
{ex}
""";
                GlobalExceptionHandler.ShowApplicationCrash(mbText);
#endif
                return 401;
            }

            // 设置仓储层数据库文件存放路径
            Repository.DataBaseDirectory = IOPath.AppDataDirectory;
#if STARTUP_WATCH_TRACE || DEBUG
            WatchTrace.Record("InitFileSystem");
#endif

            #endregion

            #region InitLog 初始化日志

            string? logDirPath = null, mainProcessModuleName = null;
            switch (ModuleName)
            {
                case IPlatformService.IPCRoot.moduleName:
                    mainProcessModuleName = IPlatformService.IPCRoot.moduleName;
                    break;
            }
            IPCSubProcessFileSystem.InitLog(
                ref logDirPath,
                mainProcessModuleName
#if STARTUP_WATCH_TRACE || DEBUG
#pragma warning disable IDE0079 // 请删除不必要的忽略
#pragma warning disable SA1001 // Commas should be spaced correctly
#pragma warning disable SA1115 // Parameter should follow comma
#pragma warning disable SA1113 // Comma should be on the same line as previous parameter
                , watchTrace: true
#pragma warning restore SA1113 // Comma should be on the same line as previous parameter
#pragma warning restore SA1115 // Parameter should follow comma
#pragma warning restore SA1001 // Commas should be spaced correctly
#pragma warning restore IDE0079 // 请删除不必要的忽略
#endif
                );
            IApplication.LogDirPath = logDirPath!;

            #endregion

            #region InitGlobalExceptionHandler 初始化全局异常处理

            GlobalExceptionHandler.Init();

            #endregion

            #region InitSettings 初始化设置项

            if (!IsDesignMode)
            {
#if DBREEZE
                throw new NotImplementedException("TODO");
                SettingsProviderV3.Migrate();
                if (isTrace) StartWatchTrace.Record("SettingsHost.Migrate");
                PreferencesPlatformServiceImplV2.Migrate();
                if (isTrace) StartWatchTrace.Record("Preferences.Migrate");
#endif
            }

            #endregion

#if STARTUP_WATCH_TRACE || DEBUG
            WatchTrace.StopWriteTotal();
#endif
            if (IsDesignMode)
                return 0;

            int exitCode;
            if (TryDispatchFastPathCommand(args))
            {
                exitCode = 0;
            }
            else
            {
                // https://docs.microsoft.com/zh-cn/archive/msdn-magazine/2019/march/net-parse-the-command-line-with-system-commandline
                var rootCommand = new RootCommand(Strings.L10nCore_CommandLineTools);
                ConfigureCommands(rootCommand, args);

                exitCode = rootCommand.Parse(args).InvokeAsync().GetAwaiter().GetResult();
            }

            if (TryGetPlugins(out var plugins))
            {
                foreach (var plugin in plugins)
                {
                    try
                    {
                        await plugin.OnExit().ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        GlobalExceptionHandler.Handler(ex,
                            $"{plugin.UniqueEnglishName}{nameof(IPlugin.OnExit)}");
                    }
                }
            }

            return exitCode;
        }
        catch (Exception ex)
        {
            GlobalExceptionHandler.Handler(ex, nameof(StartAsync));
            throw;
        }
        finally
        {
            try
            {
                if (!IsDesignMode && !skipTeardown)
                {
                    try
                    {
                        await DisposeAppAsync().ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        GlobalExceptionHandler.Handler(ex, nameof(DisposeAppAsync));
                    }

                    try
                    {
#if MACOS
                        Ioc.Dispose();
#else
                        await Ioc.DisposeAsync().ConfigureAwait(false);
#endif
                    }
                    catch (Exception ex)
                    {
                        const string _name = $"{nameof(Ioc)}.{nameof(Ioc.DisposeAsync)}";
                        GlobalExceptionHandler.Handler(ex, _name);
                    }

                    try
                    {
                        NLogManager.Shutdown();
                    }
                    catch
                    {

                    }

#if WINDOWS || LINUX || APP_REVERSE_PROXY
                    try
                    {
                        VisualStudioAppCenterSDK.UtilsImpl.Instance.OnExit(null, EventArgs.Empty);
                    }
                    catch
                    {

                    }
#endif

                    switch (ModuleName)
                    {
                        case IPlatformService.IPCRoot.moduleName:
#if WINDOWS
                            try
                            {
                                // 退出时执行覆盖更新
                                IAppUpdateService.OverwriteUpgrade();
                            }
                            catch
                            {
                                // 此处写不了日志
                            }
#endif
                            break;
                    }
                }
            }
            finally
            {
                // 延迟到应用与容器释放完成后再释放单实例互斥量，避免退出清理未完成时新实例并发抢占资源。
                singleInstancePipeline?.Dispose();
            }
        }
    }

#if WINDOWS
    static string[] GetProcessCommandLineArgsWithoutExecutable()
    {
        var cmdArgs = Environment.GetCommandLineArgs();
        return cmdArgs.Length > 1 ? cmdArgs[1..] : Array.Empty<string>();
    }

    internal static bool RequiresWindowsSelfElevation(
        bool isMainProcess,
        bool isConsoleLineToolProcess,
        string[] parsedArgs,
        string? pendingProtocolUrl,
        out string? existingInstanceMessage)
    {
        if (isMainProcess)
        {
            existingInstanceMessage = !string.IsNullOrWhiteSpace(pendingProtocolUrl)
                ? pendingProtocolUrl
                : key_show;
            return true;
        }

        if (isConsoleLineToolProcess && parsedArgs.Length > 0)
        {
            var command = parsedArgs[0];
            if (string.Equals(command, "c", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(command, "devtools", StringComparison.OrdinalIgnoreCase))
            {
                existingInstanceMessage = key_show;
                return true;
            }

            if (string.Equals(command, key_proxy, StringComparison.OrdinalIgnoreCase))
            {
                var on = false;
                var off = false;
                for (var i = 1; i < parsedArgs.Length; i++)
                {
                    if (string.Equals(parsedArgs[i], "-on", StringComparison.OrdinalIgnoreCase))
                        on = true;
                    else if (string.Equals(parsedArgs[i], "-off", StringComparison.OrdinalIgnoreCase))
                        off = true;
                }

                var status = on ? OnOffToggle.On : (off ? OnOffToggle.Off : OnOffToggle.Toggle);
                existingInstanceMessage = $"{key_proxy} {status}";
                return true;
            }
        }

        existingInstanceMessage = null;
        return false;
    }

    async ValueTask<bool> TryHandleWindowsSelfElevationAsync(
        string[] parsedArgs,
        string[] cleanedRawArgs,
        bool isRunningAsUwp,
        bool launchedBySkipUac)
    {
        if (IsDesignMode || isRunningAsUwp || !Environment.UserInteractive || WindowsPlatformServiceImpl.IsPrivilegedProcess)
            return false;

        if (!RequiresWindowsSelfElevation(IsMainProcess, IsConsoleLineToolProcess, parsedArgs, pendingProtocolUrl, out var existingInstanceMessage))
            return false;

        // 若已有同路径高权限实例在运行，直接通过单实例管道唤醒或转发命令，无需触发提权。
        if (!string.IsNullOrEmpty(existingInstanceMessage) &&
            SingleInstancePipeline.TryForwardToRunningInstance(existingInstanceMessage))
        {
            return true;
        }

        // 优先尝试通过预注册的 SkipUAC 计划任务静默提权（防循环守卫避免无限重启）。
        if (!launchedBySkipUac &&
            ScheduledTaskServiceImpl.TryRunSkipUac(Constants.HARDCODED_APP_NAME, cleanedRawArgs))
        {
            return true;
        }

        // 附加调试器时保持当前进程以便直接调试，不强制弹窗重启。
        if (Debugger.IsAttached)
            return false;

        var arguments = cleanedRawArgs.Length == 0
            ? string.Empty
            : string.Join(' ', cleanedRawArgs.Select(WindowsTaskScheduler.QuoteCommandLineArgument));
        _ = await RunSelfAsAdministrator(arguments);
        return true;
    }
#endif
#endif
}
