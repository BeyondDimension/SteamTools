#if DESIGNER
using Moq;
#endif

#if WTTS_SIMD_SKIA
using SimdSkia.Avalonia;
#endif

// ReSharper disable once CheckNamespace
namespace BD.WTTS;

[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)]
partial class Program
{
    [STAThread]
    static int Main(string[] args) // Main 函数需要 STA 线程不可更改为 async Task
    {
        #region 尝试修正 AppContext.BaseDirectory

#if MACOS && WTTS_NATIVE_AOT
        var executableDirectory = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        var packageDirectory = SharedSqliteNativeLibrary.GetPackageDirectory(executableDirectory);
        if (packageDirectory != executableDirectory)
            AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", packageDirectory + Path.DirectorySeparatorChar);
#else
        try
        {
            var appCtxBaseDir = AppContext.BaseDirectory;
            var parentDirInfo = Directory.GetParent(appCtxBaseDir);
            if (parentDirInfo != null)
            {
                if (string.Equals(parentDirInfo.Name, "assemblies", StringComparison.OrdinalIgnoreCase))
                {
                    if (parentDirInfo.FullName ==
                        Directory.GetParent(typeof(Program).Assembly.Location)?.FullName)
                    {
                        parentDirInfo = parentDirInfo.Parent;
                        if (parentDirInfo != null)
                        {
                            AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", parentDirInfo.FullName);
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine(ex);
        }
#endif

        #endregion

        if (TryRunHeadlessIdle(args, out var idleExitCode))
            return idleExitCode;

        instance = new(args);
        var exitCode = instance.StartAsync().GetAwaiter().GetResult();
        return CompleteExit(exitCode);
    }

    /// <summary>
    /// 自定义 .NET Host 入口点
    /// <para>https://github.com/dotnet/runtime/blob/v7.0.3/docs/design/features/native-hosting.md#loading-and-calling-managed-components</para>
    /// </summary>
    /// <param name="args"></param>
    /// <param name="sizeBytes"></param>
    /// <returns></returns>
#pragma warning disable IDE0079 // 请删除不必要的忽略
#pragma warning disable IDE0060 // 删除未使用的参数
    public static int CustomEntryPoint(nint args, int sizeBytes)
#pragma warning restore IDE0060 // 删除未使用的参数
#pragma warning restore IDE0079 // 请删除不必要的忽略
    {
        var appCtxBaseDir = Path.GetDirectoryName(Environment.ProcessPath);
        if (string.IsNullOrWhiteSpace(appCtxBaseDir))
            throw new ArgumentOutOfRangeException(nameof(appCtxBaseDir),
                appCtxBaseDir ?? "null", null);
        AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", appCtxBaseDir);
        // The legacy native host passes no managed argument payload. The process command line
        // includes the host executable; unlike Main's args, its first element must be removed.
        var commandLineArgs = Environment.GetCommandLineArgs();
        var managedArgs = commandLineArgs.Length > 0 ? commandLineArgs[1..] : Array.Empty<string>();
        if (TryRunHeadlessIdle(managedArgs, out var idleExitCode))
            return idleExitCode;
        instance = new(managedArgs) { IsCustomEntryPoint = true, };
        var exitCode = instance.StartAsync().GetAwaiter().GetResult();
        return CompleteExit(exitCode);
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static AppBuilder BuildAvaloniaApp()
    {
#if DESIGNER
        static object? Fallback(Type serviceType, bool required)
        {
            var moq = (Mock)Activator.CreateInstance(typeof(Mock<>).MakeGenericType(serviceType))!;
            return moq.Object;
        }
        Ioc.Fallback = Fallback;
#endif
        try
        {
            Common.UI.Helpers.UIFrameworkHelper.Init(isAvaloniaUI: true);

            if (instance == null)
            {
                instance = new() { IsDesignMode = true, };
                instance.StartAsync().GetAwaiter().GetResult();
                instance.RunUIApplication(AppServicesLevel.UI);
            }

#if DEBUG && WINDOWS
            if (!instance.IsDesignMode)
            {
                var apartmentState = Thread.CurrentThread.GetApartmentState();
                if (apartmentState != ApartmentState.STA)
                {
                    throw new ArgumentOutOfRangeException("CurrentThread != ApartmentState.STA");
                }
            }
#endif

            try
            {
                var builder = AppBuilder.Configure(() => UI.App.Instance)
#if WTTS_SIMD_SKIA
                    .UseSimdSkiaDesktop(static options =>
                    {
                        if (IApplication.DisableGPU || !GeneralSettings.GPU.Value)
                            options.UseCpu();
                    })
#else
#if WINDOWS
                                        .UseWin32()
#elif MACCATALYST || MACOS
                                        .UseAvaloniaNative()
#elif LINUX
                    .UseX11()
#endif
                    .UseSkia()
                    .UseHarfBuzz()
#endif
#if DEBUG
                    .LogToTextWriter(Console.Error)
#else
                                        .LogToTrace()
#endif
                    .UseReactiveUI(_ => { });
                builder.With(new FontManagerOptions
                {
                    DefaultFamilyName = UI.App.DefaultFontFamilyName,
                    FontFallbacks = new[]
                    {
                        new FontFallback { FontFamily = UI.App.DefaultFontFamily, },
                        new FontFallback { FontFamily = FontFamily.Default, },
                    },
                });
#if DEBUG
                builder.WithDeveloperTools();
#endif

#if !WTTS_SIMD_SKIA
                var useGpu = !IApplication.DisableGPU && GeneralSettings.GPU.Value;
#if WINDOWS
                var useWgl = IApplication.UseWgl || GeneralSettings.NativeOpenGL.Value;
#endif
#if WINDOWS
                IEnumerable<Win32RenderingMode> GetRenderingMode()
                {
                    if (useGpu)
                        yield return Win32RenderingMode.AngleEgl;
                    if (useWgl)
                        yield return Win32RenderingMode.Wgl;
                    yield return Win32RenderingMode.Software;
                }
#elif MACOS
                IEnumerable<AvaloniaNativeRenderingMode> GetRenderingMode()
                {
                    if (useGpu)
                        yield return AvaloniaNativeRenderingMode.OpenGl;
                    yield return AvaloniaNativeRenderingMode.Software;
                }
#elif LINUX
                IEnumerable<X11RenderingMode> GetRenderingMode()
                {
                    if (useGpu)
                    {
                        yield return X11RenderingMode.Glx;
                        yield return X11RenderingMode.Egl;
                    }

                    yield return X11RenderingMode.Software;
                }
#endif
#endif

#if MACOS
                builder.With(new AvaloniaNativePlatformOptions
                {
#if WTTS_SIMD_SKIA
                    RenderingMode = [AvaloniaNativeRenderingMode.Software],
#else
                    RenderingMode = GetRenderingMode().ToArray(),
#endif
                });
                builder.With(new MacOSPlatformOptions
                {
                    DisableDefaultApplicationMenuItems = true,
                });
#elif LINUX
                builder.With(new X11PlatformOptions
                {
                    WmClass = Constants.HARDCODED_APP_NAME,
#if WTTS_SIMD_SKIA
                    RenderingMode = [X11RenderingMode.Software],
#else
                    RenderingMode = GetRenderingMode().ToArray(),
#endif
                    EnableMultiTouch = true,
                    UseDBusMenu = true,
                    EnableIme = true,
                });
#elif WINDOWS
                var options = new Win32PlatformOptions
                {
#if WTTS_SIMD_SKIA
                    RenderingMode = [Win32RenderingMode.Software],
#else
                    RenderingMode = GetRenderingMode().ToArray(),
#endif
                    WinUICompositionBackdropCornerRadius = 8f,
                };

                builder.With(options);

#if !WTTS_SIMD_SKIA
                var skiaOptions = new SkiaOptions
                {
                    MaxGpuResourceSizeBytes = 64 * 1024 * 1024,
                };

                builder.With(skiaOptions);
#endif
#else
                throw new PlatformNotSupportedException("Avalonia.Desktop package was referenced on non-desktop platform or it isn't supported");
#endif
                return builder;
            }
            catch (Exception ex)
            {
#if DEBUG
                throw new Exception(
                    $"Design.IsDesignMode: {Design.IsDesignMode}, " +
                    $"CallingAssemblyName: {Assembly.GetCallingAssembly().GetName().Name}, " +
                    $"ExecutingAssemblyName: {Assembly.GetExecutingAssembly()}",
                    ex);
#else
                throw;
#endif
            }
        }
        catch (Exception? ex)
        {
#if DESIGNER
            byte counter = 0;
            StringBuilder builder = new();
            do
            {
                if (counter++ == sbyte.MaxValue) break;
                builder.AppendLine(ex.ToString());
                builder.AppendLine();
                ex = ex.InnerException;
            } while (ex != null);
            var errorString = builder.ToString();
            Debug.WriteLine(errorString);
            Console.Error.WriteLine(errorString);
            Console.Error.Flush();
            var bytes = Encoding.UTF8.GetBytes(errorString);
            using (var fileStream = new FileStream(
                Path.Combine(ProjectUtils.GetProjectPath(typeof(Program).Assembly.Location), "designer.log"),
                FileMode.OpenOrCreate,
                FileAccess.Write,
                FileShare.ReadWrite | FileShare.Delete))
            {
                fileStream.Write(bytes);
                fileStream.Flush();
                fileStream.SetLength(fileStream.Position);
            }
#endif
            throw;
        }
    }

    protected override void StartUIApplication()
    {
        if (!Environment.UserInteractive)
            return;

        var previousSyncContext = SynchronizationContext.Current;
        try
        {
            var builder = BuildAvaloniaApp();
#if MACOS
            nativeUiInitialized = true;
#endif
            builder.StartWithClassicDesktopLifetime(
                Array.Empty<string>(),
                ShutdownMode.OnLastWindowClose);
        }
        finally
        {
            // Avalonia 在退出 MainLoop 后仍将 AvaloniaSynchronizationContext 留在主线程上，
            // 必须恢复原上下文，否则后续退出阶段的异步 await 会把续体投递到已停止的 Dispatcher 而永久死锁。
            SynchronizationContext.SetSynchronizationContext(previousSyncContext);
        }
    }
}
