using AngleSharp.Dom;
using Avalonia.Input;
using BD.WTTS.Client.Resources;
using System.Drawing.Drawing2D;

namespace BD.WTTS.UI;

public sealed partial class App : Application
{
    const string TAG = "AvaApp";

    public App()
    {
        Name = AssemblyInfo.Trademark;
        CompositeDisposable.Add(trayMenuBindings);
        OpenBrowserCommand = ReactiveCommand.Create<object?>(OpenBrowserCommandCore);
        CopyToClipboardCommand = ReactiveCommand.Create<object?>(CopyToClipboardCommandCore);
#if MACOS
        InitializeMacOSNativeMenu();
#endif
    }

#if MACOS
    void InitializeMacOSNativeMenu()
    {
        var appMenu = new NativeMenu();
        var settingsItem = new NativeMenuItem
        {
            Header = Strings.Settings,
            Command = ReactiveCommand.Create(() =>
            {
                RestoreMainWindow();
                INavigationService.Instance.Navigate(typeof(SettingsPage));
            }),
        };
        var hideItem = new NativeMenuItem
        {
            Header = string.Format(GetMacMenuString("HideApp_", "Hide {0}"), Name),
            Gesture = KeyGesture.Parse("CMD+W"),
            Command = ReactiveCommand.Create(HideAllWindows),
        };
        var exitItem = new NativeMenuItem
        {
            Header = Strings.Exit,
            Gesture = KeyGesture.Parse("CMD+Q"),
            Command = ReactiveCommand.Create(() => Shutdown()),
        };
        appMenu.Add(settingsItem);
        appMenu.Add(hideItem);
        appMenu.Add(exitItem);

        NativeMenu.SetMenu(this, appMenu);
    }

    static string GetMacMenuString(string key, string fallback)
        => Strings.ResourceManager.GetString(key, Strings.Culture) ?? fallback;

    void HideAllWindows()
    {
        MainThread2.BeginInvokeOnMainThread(() =>
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                foreach (var window in desktop.Windows.Where(x => x.IsVisible))
                {
                    window.Hide();
                }
                return;
            }

            MainWindow?.Hide();
        });
    }
#endif

    /// <summary>
    /// 获取当前主窗口
    /// </summary>
    public Window? MainWindow { get; internal set; }

    public static event InitializeHandler? InitializeMainWindow;

    public delegate Window InitializeHandler(object sender);

    /// <summary>
    /// 获取任意第一个窗口，优先返回主窗口
    /// </summary>
    /// <returns></returns>
    public Window? GetFirstOrDefaultWindow()
    {
        var window = MainWindow;
        if (window == null)
        {
            if (ApplicationLifetime is ClassicDesktopStyleApplicationLifetime classicDesktopStyleApplicationLifetime)
            {
                window = classicDesktopStyleApplicationLifetime.Windows?.FirstOrDefault(x => x != null);
            }
        }

        return window;
    }

    public override void Initialize()
    {
        try
        {
            AvaloniaXamlLoader.Load(this);
            UpdateThemeFontFamily(UISettings.FontName.Value);

#if WINDOWS || LINUX || MACOS
            if (GeneralSettings.MinimizeOnStartup.Value)
                Startup.Instance.IsMinimize = true;

#if WINDOWS
            // The bundled Steamworks library is only available to Windows x64 processes.
            if (Startup.Instance.IsSteamRun && RuntimeInformation.ProcessArchitecture != Architecture.Arm64)
#else
            if (Startup.Instance.IsSteamRun)
#endif
            {
                try
                {
                    Steamworks.Dispatch.OnException = (e) =>
                    {
                        Log.Error(nameof(Steamworks), e, "Steamworks.SteamClient OnException.");
                    };

                    // Init Client
                    Steamworks.SteamClient.Init(2425030);

                    //if (Steamworks.SteamClient.IsValid)
                    //{
                    //    Steamworks.SteamFriends.SetRichPresence("steam_display", "#Status_AtMainMenu");
                    //    //var r = Steamworks.SteamFriends.GetRichPresence("steam_display");
                    //}
                }
                catch (Exception ex)
                {
                    Log.Error(nameof(Steamworks), ex, "Steamworks.SteamClient Init");
                }
            }
#endif
        }
        catch (Exception ex)
        {
            Startup.GlobalExceptionHandler.Handler(ex, "load App.Xaml fail.");
        }
    }

    public override void RegisterServices()
    {
        //if (!Design.IsDesignMode)
        //{
        //    AvaloniaLocator.CurrentMutable
        //        .Bind<IFontManagerImpl>().ToConstant(Ioc.Get<IFontManagerImpl>());
        //}

        base.RegisterServices();
    }

    internal static bool ShouldHideMainWindowToTrayOnStartup(bool isMinimize, bool trayIconEnabled)
        => isMinimize && trayIconEnabled;

    internal static bool ShouldMinimizeMainWindowToTaskbarOnStartup(bool isMinimize, bool trayIconEnabled)
        => isMinimize && !trayIconEnabled;

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            MainWindow = InitializeMainWindow?.Invoke(this) ?? new MainWindow();

            var trayIconEnabled = GeneralSettings.TrayIcon.Value;
            var hideToTray =
#if !UI_DEMO
                ShouldHideMainWindowToTrayOnStartup(Startup.Instance.IsMinimize, trayIconEnabled) && MainWindow is MainWindow;
#else
                false;
#endif
            var minimizeToTaskbar =
#if !UI_DEMO
                ShouldMinimizeMainWindowToTaskbarOnStartup(Startup.Instance.IsMinimize, trayIconEnabled) && MainWindow is MainWindow;
#else
                false;
#endif

            if (minimizeToTaskbar)
            {
                // 未启用托盘图标时禁止把主窗口设为 null 隐藏，改为最小化到任务栏，避免进程无入口可寻。
                MainWindow.WindowState = WindowState.Minimized;
            }

            desktop.MainWindow = hideToTray ? null : MainWindow;

            if ((hideToTray || minimizeToTaskbar) && MainWindow is AppWindow appWindow)
            {
                Task2.InBackground(() => appWindow.SplashScreen?.RunTasks(CancellationToken.None));
            }

            IPlatformService.Instance.SetSystemSessionEnding(() =>
            {
                Log.Info("System Shutdown", "Application SafeExit...");
                Shutdown();
            });
        }
        else if (ApplicationLifetime is ISingleViewApplicationLifetime singleView)
        {
            singleView.MainView = new MainView();
        }

        //SetThemeNotChangeValue(UISettings.Theme.Value);
        //SetThemeAccent(UISettings.UseSystemThemeAccent.Value ? bool.TrueString : UISettings.ThemeAccent.Value);
        base.OnFrameworkInitializationCompleted();
        #if WINDOWS && WTTS_NATIVE_AOT
        if (Ioc.Get_Nullable<INotificationService>() is INotificationService.ILifeCycle notificationLifecycle)
            notificationLifecycle.OnStartup();
        #endif
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime)
            Dispatcher.UIThread.Post(() => Startup.Instance.NotifyUIReady(this));
    }

    //#if WINDOWS
    //    /// <inheritdoc cref="IPlatformService.SetDesktopBackgroundToWindow(nint, int, int)"/>
    //    public void SetDesktopBackgroundWindow()
    //    {
    //        //try
    //        //{
    //        //    if (MainWindow is MainWindow window)
    //        //    {
    //        //        IPlatformService.Instance.SetDesktopBackgroundToWindow(
    //        //            window.BackHandle,
    //        //            Convert.ToInt32(window.Width),
    //        //            Convert.ToInt32(window.Height));
    //        //    }
    //        //}
    //        //catch (Exception ex)
    //        //{
    //        //    Log.Error(TAG, ex, "SetDesktopBackgroundToWindow fail.");
    //        //}
    //    }
    //#endif

    /// <summary>
    /// 设置当前打开窗口的 AvaloniaWindow 背景透明材质
    /// </summary>
    /// <param name="level"></param>
    public void SetAllWindowransparencyMateria(WindowBackgroundMaterial level)
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            foreach (var window in desktop.Windows)
            {
                window.TransparencyLevelHint = new WindowTransparencyLevel[] { level.ToWindowTransparencyLevel() };

                //if (window.TransparencyLevelHint == WindowTransparencyLevel.Transparent ||
                //    window.TransparencyLevelHint == WindowTransparencyLevel.Blur)
                //{
                //    ((IPseudoClasses)window.Classes).Set(":transparent", true);
                //}
                //else
                //{
                //    ((IPseudoClasses)window.Classes).Set(":transparent", false);
                //}
            }
        }
    }

    public bool Shutdown(int exitCode = 0)
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            MainThread2.BeginInvokeOnMainThread(() =>
            {
                desktop.Shutdown(exitCode);
            });
            return true;
        }

        return false;
    }

    public void InitSettingSubscribe()
    {
        GeneralSettings.TrayIcon.Subscribe(_ => MainThread2.BeginInvokeOnMainThread(InitTrayIcon));
        UISettings.UseSystemThemeAccent.Subscribe(useSystemThemeAccent
            => SetThemeAccent(useSystemThemeAccent ? bool.TrueString : UISettings.ThemeAccent.Value));
        UISettings.ThemeAccent.Subscribe(color
                => SetThemeAccent(
                    UISettings.UseSystemThemeAccent.Value ? bool.TrueString : UISettings.ThemeAccent.Value),
            !UISettings.UseSystemThemeAccent.Value);

        if (OperatingSystem.IsWindows())
        {
            GeneralSettings.AutoRunOnStartup.Subscribe(IApplication.SetBootAutoStart);
            if (!DesktopBridge.IsRunningAsUwp)
                GeneralSettings.SkipUacPrompt.Subscribe(OnSkipUacPromptChanged);
        }

        UISettings.WindowBackgroundMaterial.Subscribe(SetAllWindowransparencyMateria, false);
        UISettings.FontName.Subscribe(fontName => MainThread2.BeginInvokeOnMainThread(() => UpdateThemeFontFamily(fontName)), false);

        //#if WINDOWS
        //        UISettings.EnableDesktopBackground.Subscribe(x =>
        //        {
        //            if (x)
        //            {
        //                //var t = (WindowTransparencyLevel)UISettings.WindowBackgroundMateria.Value;
        //                //if (t == WindowTransparencyLevel.None ||
        //                //    t == WindowTransparencyLevel.Mica)
        //                //{
        //                //    UISettings.EnableDesktopBackground.Value = false;
        //                //    Toast.Show(string.Format(AppResources.Settings_UI_EnableDesktopBackground_Error_, t));
        //                //    return;
        //                //}
        //                SetDesktopBackgroundWindow();
        //            }
        //        }, false);
        //#endif
    }

    int skipUacReverting;

    async void OnSkipUacPromptChanged(bool isEnabled)
    {
        if (Volatile.Read(ref skipUacReverting) != 0)
            return;

        try
        {
            var ok = await IApplication.SetSkipUacAsync(isEnabled);
            if (!ok && isEnabled)
            {
                Interlocked.Exchange(ref skipUacReverting, 1);
                try
                {
                    MainThread2.BeginInvokeOnMainThread(() =>
                    {
                        try
                        {
                            GeneralSettings.SkipUacPrompt.Value = false;
                        }
                        finally
                        {
                            Interlocked.Exchange(ref skipUacReverting, 0);
                        }
                    });
                }
                catch
                {
                    Interlocked.Exchange(ref skipUacReverting, 0);
                }

                Toast.Show(ToastIcon.Error, Strings.Settings_General_SkipUacPrompt_Fail);
            }
        }
        catch (Exception ex)
        {
            Log.Error(TAG, ex, "OnSkipUacPromptChanged fail, isEnabled: {0}.", isEnabled);
        }
    }

    static FontFamily GetDefaultFontFamily()
    {
        try
        {
            //var fontFamily = IPlatformService.Instance.GetDefaultFontFamily();
            return FontFamily.Parse(DefaultFontFamilyName);
        }
        catch
        {
        }

        return FontFamily.Default;
    }

    public const string DefaultFontFamilyName =
        "avares://BD.WTTS.Client.Avalonia/UI/Assets/Fonts/HarmonyOS_Sans_SC_Regular.ttf#HarmonyOS Sans SC";

    static readonly Lazy<FontFamily> _DefaultFontFamily = new(GetDefaultFontFamily);

    public static FontFamily DefaultFontFamily => _DefaultFontFamily.Value;

    void UpdateThemeFontFamily(string? fontName)
    {
        Resources["ContentControlThemeFontFamily"] = Converters.NameToFontFamilyConverter.Resolve(fontName);
    }

    public ICommand OpenBrowserCommand { get; }

    public async void OpenBrowserCommandCore(object? url)
    {
        try
        {
            var urlString = url?.ToString();
            if (string.IsNullOrEmpty(urlString))
            {
                Toast.Show(ToastIcon.Warning, Strings.L10nApp_OpenLinkFailed);
                return;
            }

            try
            {
                Uri uri = new(urlString);
                if (uri.Host.EndsWith(Constants.Urls.OfficialWebsiteHost, StringComparison.OrdinalIgnoreCase) &&
                    uri.Query.EndsWith(Constants.Urls.Komaasharu_IsAuthQuery, StringComparison.OrdinalIgnoreCase))
                {
                    await UserService.Current.OpenAuthUrl(urlString);
                    return;
                }
            }
            catch
            {
            }

            Browser2.Open(urlString);
        }
        catch (Exception ex)
        {
            Toast.LogAndShowT(ex);
        }
    }

    public ICommand CopyToClipboardCommand { get; }

    public async void CopyToClipboardCommandCore(object? text)
    {
        try
        {
            if (text == null || string.IsNullOrEmpty(text.ToString()))
            {
                Toast.Show(ToastIcon.Warning, Strings.L10nApp_CopyFailed);
                return;
            }

            await Clipboard2.SetTextAsync(text.ToString());
            Toast.Show(ToastIcon.Success, Strings.CopyToClipboard);
        }
        catch (Exception ex)
        {
            Toast.LogAndShowT(ex);
        }
    }
}
