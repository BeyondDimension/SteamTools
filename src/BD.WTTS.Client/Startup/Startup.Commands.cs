#if (WINDOWS || MACCATALYST || MACOS || LINUX) && !(IOS || ANDROID)
using dotnetCampus.Ipc.CompilerServices.GeneratedProxies;
using System.CommandLine;
using Command = System.CommandLine.Command;
#endif

// ReSharper disable once CheckNamespace
namespace BD.WTTS;

partial class Startup // 自定义控制台命令参数
{
#if (WINDOWS || MACCATALYST || MACOS || LINUX) && !(IOS || ANDROID)
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    bool TryDispatchFastPathCommand(string[] args)
    {
        if (args is [command_main])
        {
            var url = pendingProtocolUrl;
            RunUIApplication(sendMessage: string.IsNullOrWhiteSpace(url) ? null : () => url);
            return true;
        }
        if (args is ["c"] or ["c", "-silence"] or ["c", "-steamrun"])
        {
            IsMinimize = args.Length == 2 && args[1] == "-silence";
            IsSteamRun = args.Length == 2 && args[1] == "-steamrun";
            IsMainProcess = true;
            IsConsoleLineToolProcess = false;
            RunUIApplication();
            return true;
        }
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void ConfigureCommands(RootCommand rootCommand, string[] args)
    {
        // Normal launches only need their own command. Keep the complete tree for help,
        // completion, diagnostics and all other command lines.
        if (args is [command_main])
        {
            rootCommand.Subcommands.Add(CreateMainCommand());
            return;
        }
        if (args is ["c"] or ["c", "-silence"] or ["c", "-steamrun"])
        {
            rootCommand.Subcommands.Add(CreateCommonCommand());
            return;
        }

#if DEBUG
        // -clt debug -args 730
        var debug_args = new Option<string>("-args")
        {
            DefaultValueFactory = _ => "",
            Description = Strings.L10nCore_CmdTestArgs,
        };
        var debug = new Command("debug", Strings.L10nCore_CmdDebug)
        {
            debug_args,
        };
        debug.SetAction(parseResult =>
        {
            var args = parseResult.GetValue(debug_args);

            //Console.WriteLine("-clt debug -args " + args);
            // OutputType WinExe 导致控制台输入不会显示，只能附加一个新的控制台窗口显示内容，不合适
            // 如果能取消 管理员权限要求，改为运行时管理员权限，
            // 则可尝试通过 Windows Terminal 或直接 Host 进行命令行模式
            IsMainProcess = true;
            IsConsoleLineToolProcess = false;

            RunUIApplication();
        });
        rootCommand.Subcommands.Add(debug);
#endif

        rootCommand.Subcommands.Add(CreateMainCommand());

        // -clt devtools
        // -clt devtools -disable_gpu
        // -clt devtools -use_wgl
        var devtools_disable_gpu = new Option<bool>("-disable_gpu")
        {
            DefaultValueFactory = _ => false,
            Description = Strings.L10nCore_CmdDisableGpu,
        };
        var devtools_use_wgl = new Option<bool>("-use_wgl")
        {
            DefaultValueFactory = _ => false,
            Description = Strings.L10nCore_CmdNativeOpenGl,
        };
        var devtools_use_localhost = new Option<bool>("-use_localhost")
        {
            DefaultValueFactory = _ => false,
            Description = Strings.L10nCore_CmdLocalServer,
        };
        var devtools_steamrun = new Option<bool>("-steamrun")
        {
            DefaultValueFactory = _ => false,
            Description = Strings.L10nCore_CmdSteamRun,
        };
        var devtools = new Command("devtools")
        {
            devtools_disable_gpu, devtools_use_wgl, devtools_use_localhost, devtools_steamrun,
        };
        devtools.SetAction(parseResult =>
        {
            var disable_gpu = parseResult.GetValue(devtools_disable_gpu);
            var use_wgl = parseResult.GetValue(devtools_use_wgl);
            var use_localhost = parseResult.GetValue(devtools_use_localhost);
            var steamrun = parseResult.GetValue(devtools_steamrun);

#if DEBUG
            AppSettings.UseLocalhostApiBaseUrl = use_localhost;
#endif
            IsMainProcess = true;
            IsConsoleLineToolProcess = false;
            IsSteamRun = steamrun;

            overrideLoggerMinLevel = LogLevel.Debug;
            IApplication.EnableDevtools = true;
            IApplication.DisableGPU = disable_gpu;
            IApplication.UseWgl = use_wgl;

            RunUIApplication();
        });
        rootCommand.Subcommands.Add(devtools);

        rootCommand.Subcommands.Add(CreateCommonCommand());

        // -clt steam -account
        var steamuser_account = new Option<string>("-account")
        {
            Description = Strings.L10nCore_CmdSteamAccount,
        };
        var steamuser = new Command("steam", Strings.L10nCore_CmdSteam)
        {
            steamuser_account,
        };
        steamuser.SetAction(async parseResult =>
        {
            var account = parseResult.GetValue(steamuser_account);

            if (!string.IsNullOrEmpty(account))
            {
#if WINDOWS
                if (!WindowsPlatformServiceImpl.IsPrivilegedProcess)
                {
                    if (!launchedBySkipUac && !DesktopBridge.IsRunningAsUwp &&
                        ScheduledTaskServiceImpl.TryRunSkipUac(Constants.HARDCODED_APP_NAME, [clt_, "steam", "-account", account]))
                        return;

                    // 优先尝试管理员权限执行；Store (MSIX) 下若无法直接提权则回退当前进程直接切换
                    var quotedAccount = account.Any(char.IsWhiteSpace) || account.Contains('"')
                        ? $"\"{account.Replace("\"", "\\\"")}\""
                        : account;
                    var elevated = await RunSelfAsAdministrator($"-clt steam -account {quotedAccount}");
                    if (elevated != null || !DesktopBridge.IsRunningAsUwp)
                        return;
                }
#endif

                RunUIApplication(AppServicesLevel.Steam);

                await WaitConfiguredServices;

                FileStream switchLock;
                try
                {
                    Directory.CreateDirectory(IOPath.CacheDirectory);
                    var lockPath = Path.Combine(IOPath.CacheDirectory, "steam-account-switch.lock");
                    switchLock = File.Open(lockPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
                }
                catch (IOException ex)
                {
                    Log.Error(nameof(Startup), ex, "Could not acquire the Steam account switch lock.");
                    return;
                }

                using (switchLock)
                    await SwitchSavedSteamAccountAsync(ISteamService.Instance, account);
            }
        });
        rootCommand.Subcommands.Add(steamuser);

        // -clt app -id 282800 -achievement
        var run_SteamApp = CreateSteamAppCommand(async (id, achievement, cloudmanager, silence) =>
        {
            int exitCode = default;
            if (cloudmanager || achievement)
            {
                RunUIApplication(AppServicesLevel.UI |
                    AppServicesLevel.Steam |
                    AppServicesLevel.HttpClientFactory, null,
                    loadModules: AssemblyInfo.GameList);
                await WaitConfiguredServices;

                if (TryGetPlugins(out var plugins) && plugins.Any_Nullable())
                {
                    await plugins.First().OnCommandRun(id.ToString(), achievement ? nameof(achievement) : nameof(cloudmanager));
                    StartUIApplication();
                }
                else
                {
                    // 找不到插件，可能该插件已被删除
                    INotificationService.Instance.Notify(Strings.GameList + " plugin does not exist.", NotificationType.Message);
                    return 404;
                }
            }
            else
            {
                return HeadlessSteamIdleWorker.Run(id);
            }

            return exitCode;
        }, out _, out _);
        rootCommand.Subcommands.Add(run_SteamApp);

        // -clt show -config -cert
        var show_cert = new Option<bool>("-cert")
        {
            Description = Strings.L10nCore_CmdCertificateInfo,
        };
        var show = new Command("show", Strings.L10nCore_CmdShowInfo)
        {
            show_cert,
        };
        //show.AddOption(new Option<bool>("-config", "显示 Config.mpo 值"));
        show.SetAction(async parseResult =>
        {
            var cert = parseResult.GetValue(show_cert);

#if WINDOWS
            if (!IsDesignMode)
            {
                if (!PInvoke.Kernel32.AttachConsole(-1))
                    PInvoke.Kernel32.AllocConsole();
            }
#endif

            //if (config)
            //{
            //    Console.WriteLine("Config: ");
            //    try
            //    {
            //        SettingsHost.Load();
            //        var configValue = SettingsHostBase.Local.ToJsonString();
            //        Console.WriteLine(configValue);
            //    }
            //    catch (Exception e)
            //    {
            //        Console.WriteLine(e.ToString());
            //    }
            //    Console.WriteLine();
            //}

            if (cert)
            {
                Console.WriteLine("RootCertificate: ");
                try
                {
                    using X509Certificate2 rootCert = new(CertificateConstants.DefaultPfxFilePath, (string?)null, X509KeyStorageFlags.Exportable);
                    Console.WriteLine("Subject：");
                    Console.WriteLine(rootCert.Subject);
                    Console.WriteLine("SerialNumber：");
                    Console.WriteLine(rootCert.SerialNumber);
                    Console.WriteLine("PeriodValidity：");
                    Console.Write(rootCert.GetEffectiveDateString());
                    Console.Write(" ~ ");
                    Console.Write(rootCert.GetExpirationDateString());
                    Console.WriteLine();
                    Console.WriteLine("SHA256：");
                    Console.WriteLine(rootCert.GetCertHashStringCompat(HashAlgorithmName.SHA256));
                    Console.WriteLine("SHA1：");
                    Console.WriteLine(rootCert.GetCertHashStringCompat(HashAlgorithmName.SHA1));
                }
                catch (Exception e)
                {
                    Console.WriteLine(e.ToString());
                }
                Console.WriteLine();
            }

            Console.WriteLine("Press any key to exit");
            Console.ReadKey();

#if WINDOWS
            if (!IsDesignMode)
            {
                PInvoke.Kernel32.FreeConsole();
            }
#endif
        });
        rootCommand.Subcommands.Add(show);

        //#if MACOS
        //        var macOS = new Command("macoscert", "Mac 平台 Root 权限 操作指令");
        //        macOS.AddOption(new Option<string>("-i", "安装证书 参数为用户名 因为 Root 启动无法获取指定用户名"));
        //        macOS.AddOption(new Option<string>("-d", "删除证书"));
        //        macOS.Handler = CommandHandler.Create((string i, string d) =>
        //        {
        //            if (string.IsNullOrWhiteSpace(i) || string.IsNullOrWhiteSpace(i))
        //                return (int)CommandExitCode.HttpStatusBadRequest;
        //            if (!string.IsNullOrWhiteSpace(i))
        //            {

        //                return (int)CommandExitCode.HttpStatusBadRequest;
        //            }
        //            if (!string.IsNullOrWhiteSpace(d))
        //            {
        //                using var rootCert = X509CertificatePackable.CreateX509Certificate2(CertificateConstants.DefaultPfxFilePath, (string?)null, X509KeyStorageFlags.Exportable);
        //                return MacCatalystPlatformServiceImpl.RemoveCertificate(rootCert);
        //            }
        //            return (int)CommandExitCode.HttpStatusBadRequest;
        //        });
        //#endif

#if LINUX
        // -clt linux -ceri/-cerd AppDataDirectory
        var linux_ceri = new Option<string>("-ceri")
        {
            Description = Strings.L10nCore_CmdInstallCert,
        };
        var linux_cerd = new Option<string>("-cerd")
        {
            Description = Strings.L10nCore_CmdRemoveCert,
        };
        var linux = new Command("linux", Strings.L10nCore_CmdLinuxRoot)
        {
            linux_ceri, linux_cerd,
        };
        linux.SetAction(parseResult =>
        {
            var installDirectory = parseResult.GetValue(linux_ceri);
            var removeDirectory = parseResult.GetValue(linux_cerd);
            var install = !string.IsNullOrWhiteSpace(installDirectory);
            var remove = !string.IsNullOrWhiteSpace(removeDirectory);
            if (install == remove)
                return 2;

            var certificateArgument = install ? installDirectory! : removeDirectory!;
            return LinuxPlatformServiceImpl.ChangeSystemCertificate(certificateArgument, install) ? 0 : 1;
        });
        rootCommand.Subcommands.Add(linux);
#endif

        // -clt proxy -on
        var proxy_on = new Option<bool>("-on")
        {
            Description = Strings.L10nCore_CmdProxyOn,
        };
        var proxy_off = new Option<bool>("-off")
        {
            Description = Strings.L10nCore_CmdProxyOff,
        };
        var proxy = new Command(key_proxy, Strings.L10nCore_CmdProxySilent)
        {
            proxy_on, proxy_off,
        };
        proxy.SetAction(async parseResult =>
        {
            var on = parseResult.GetValue(proxy_on);
            var off = parseResult.GetValue(proxy_off);

            // 开关为可选，都不传或都为 false 则执行 toggle
            // 检查当前是否已启动程序
            // 已启动，进行 IPC 通信传递开关
            // 未启动，执行类似 -silence 逻辑
            IsMinimize = true;
            IsProxyService = true;
            ProxyServiceStatus = on ? OnOffToggle.On : (off ? OnOffToggle.Off : OnOffToggle.Toggle);
            var sendMessage = () => $"{key_proxy} {ProxyServiceStatus}";
            RunUIApplication(sendMessage: sendMessage);
        });
        rootCommand.Subcommands.Add(proxy);

        // -clt shutdown
        var shutdown = new Command(key_shutdown, Strings.L10nCore_CmdShutdown)
        {
        };
        shutdown.SetAction(async parseResult =>
        {
            InitSingleInstancePipeline(() => key_shutdown);
        });
        rootCommand.Subcommands.Add(shutdown);

#if WINDOWS
        // -clt sudo
        var sudo_n = new Option<string>(IPlatformService.IPCRoot.args_PipeName)
        {
            Description = Strings.L10nCore_CmdPipeName,
        };
        var sudo_p = new Option<string>(IPlatformService.IPCRoot.args_ProcessId)
        {
            Description = Strings.L10nCore_CmdProcessId,
        };
        var sudo = new Command(IPlatformService.IPCRoot.CommandName, Strings.L10nCore_CmdSudo)
        {
            sudo_n, sudo_p,
        };
        sudo.SetAction(async parseResult =>
        {
            var n = parseResult.GetValue(sudo_n);
            var p = parseResult.GetValue(sudo_p);

            if (string.IsNullOrWhiteSpace(n) || p == default)
                return 400;
            if (!WindowsPlatformServiceImpl.IsPrivilegedProcess)
                return 401;
            if (ModuleName != IPlatformService.IPCRoot.moduleName)
                return 402;

            if (!int.TryParse(p, out var pid) || pid <= 0)
                return (int)CommandExitCode.NotFoundMainProcessId;

#if DEBUG
            Log.Info(nameof(IPCSubProcessServiceImpl), "客户端正在校验服务端进程，{pid}", pid);
#endif
            // 验证要连接的服务端进程是否为自己的程序
            var ckPid = IPCSubProcessServiceImpl.CheckBePid(pid);
            if (!ckPid)
                return (int)CommandExitCode.MainProcessIdIncorrect;


            RunUIApplication(AppServicesLevel.IPCRoot | AppServicesLevel.Hosts);
            await WaitConfiguredServices;

            try
            {
                var exitCode = await IPCSubProcessService.MainAsync(IPlatformService.IPCRoot.moduleName, null, ConfigureServices, static ipcProvider =>
                {
                    // 添加平台服务（供主进程的 IPC 远程访问）
                    var platformService = IPlatformService.Instance;
                    IHostsFileService hostsFileService = IHostsFileService.Constants.Instance;
#if DEBUG
                    Console.WriteLine(platformService.GetDebugString());
#endif
                    ipcProvider.CreateIpcJoint<IPCPlatformService>(platformService);
                    ipcProvider.CreateIpcJoint(hostsFileService);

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
                                //GlobalExceptionHandler.Handler(ex, $"{plugin.UniqueEnglishName}.ConfigureRequiredServices");
                            }
                        }
                    }

                }, [n, p.ToString()]);

                return exitCode;
            }
            catch (Exception ex)
            {
                Console.WriteLine(ex.ToString());
                Console.ReadLine();
                return 500;
            }
        });
        rootCommand.Subcommands.Add(sudo);
#endif

        // -clt plugins -l {AppServicesLevel} -m {插件名} -n {PipeName} -p {ProcessId} -a {插件需要解析的参数}
        var plugins_l = new Option<uint>("-l")
        {
            Description = "AppServicesLevel",
        };
        var plugins_m = new Option<string>("-m")
        {
            Description = Strings.L10nCore_CmdModuleName,
        };
        var plugins_a = new Option<string>("-a")
        {
            Description = Strings.L10nCore_CmdModuleArgs,
        };
        var plugins_n = new Option<string>(IPlatformService.IPCRoot.args_PipeName)
        {
            Description = Strings.L10nCore_CmdPipeName,
        };
        var plugins_p = new Option<string>(IPlatformService.IPCRoot.args_ProcessId)
        {
            Description = Strings.L10nCore_CmdProcessId,
        };
        var plugins = new Command("plugins", Strings.L10nCore_CmdPluginIpc)
        {
            plugins_l, plugins_m, plugins_a, plugins_n, plugins_p,
        };
        plugins.SetAction(async parseResult =>
        {
            var l = parseResult.GetValue(plugins_l);
            string m = parseResult.GetValue(plugins_m) ?? "";
            var a = parseResult.GetValue(plugins_a);
            var n = parseResult.GetValue(plugins_n);
            var p = parseResult.GetValue(plugins_p);

            if (string.IsNullOrWhiteSpace(n) ||
                string.IsNullOrWhiteSpace(p))
                return (int)CommandExitCode.HttpStatusBadRequest;

            var level = (AppServicesLevel)l;
            RunUIApplication(level, loadModules: m);
            await WaitConfiguredServices;

            if (!TryGetPlugins(out var plugins))
                return (int)CommandExitCode.GetPluginsFail;

            var plugin = plugins.FirstOrDefault(x => x.UniqueEnglishName == m);
            if (plugin == null)
                return (int)CommandExitCode.GetPluginFail;

            var exitCode = await plugin.RunSubProcessMainAsync(m, n, p, a);
            return exitCode;
        });
        rootCommand.Subcommands.Add(plugins);

        //        // -clt types
        //        var types = new Command("types", "显示所有类型")
        //        {
        //            Handler = CommandHandler.Create(() =>
        //            {
        //                int exitCode = default;
        //                using var assemblies_stream = new FileStream(Path.Combine(
        //                    IOPath.CacheDirectory, "assemblies.txt"),
        //                    FileMode.OpenOrCreate,
        //                    FileAccess.Write,
        //                    FileShare.ReadWrite | FileShare.Delete);
        //                using var types_stream = new FileStream(Path.Combine(
        //                    IOPath.CacheDirectory, "types.txt"),
        //                    FileMode.OpenOrCreate,
        //                    FileAccess.Write,
        //                    FileShare.ReadWrite | FileShare.Delete);
        //                try
        //                {
        //                    var assemblies_ = AppDomain.CurrentDomain.GetAssemblies();
        //                    HashSet<Assembly> assemblies = new(assemblies_);
        //                    AppDomain.CurrentDomain.AssemblyLoad += (_, args) =>
        //                    {
        //                        var assembly = args.LoadedAssembly;
        //                        if (assemblies.Add(assembly))
        //                        {
        //                            ShowAssembly(assembly);
        //                        }
        //                    };
        //                    foreach (var assembly in assemblies_)
        //                    {
        //                        ShowAssembly(assembly);
        //                    }

        //                    void ShowAssembly(Assembly assembly)
        //                    {
        //                        lock (types_stream)
        //                        {
        //                            var assemblyName = assembly.FullName;
        //                            if (!string.IsNullOrWhiteSpace(assemblyName))
        //                            {
        //                                assemblies_stream.Write(Encoding.UTF8.GetBytes(assemblyName));
        //                                assemblies_stream.Write("\r\n"u8);
        //                            }
        //                            var types = assembly.GetTypes();
        //                            foreach (var type in types)
        //                            {
        //                                var fullName = type.FullName;
        //                                if (!string.IsNullOrWhiteSpace(fullName))
        //                                {
        //                                    types_stream.Write(Encoding.UTF8.GetBytes(fullName));
        //                                    types_stream.Write("\r\n"u8);
        //                                }
        //                            }
        //                        }
        //                    }
        //                    return exitCode = (int)CommandExitCode.HttpStatusCodeOk;
        //                }
        //                catch (Exception ex)
        //                {
        //                    Console.WriteLine(ex);
        //                    return exitCode = (int)CommandExitCode.HttpStatusCodeInternalServerError;
        //                }
        //                finally
        //                {
        //                    types_stream.SetLength(types_stream.Position);
        //                    types_stream.Flush();
        //                    types_stream.Dispose();
        //                    assemblies_stream.SetLength(assemblies_stream.Position);
        //                    assemblies_stream.Flush();
        //                    assemblies_stream.Dispose();
        //                    Console.WriteLine($"ExitCode: {exitCode}");
        //#if DEBUG
        //                    Console.ReadLine();
        //#endif
        //                }
        //            }),
        //        };
        //        rootCommand.Subcommands.Add(types);
    }

    static Command CreateSteamAppCommand(
        Func<int, bool, bool, bool, Task<int>> action,
        out Option<bool> achievement,
        out Option<bool> cloudmanager)
    {
        var id = new Option<int>("-id")
        {
            Required = true,
            Description = Strings.L10nCore_CmdGameId,
        };
        achievement = new Option<bool>("-achievement")
        {
            Description = Strings.L10nCore_CmdAchievements,
        };
        cloudmanager = new Option<bool>("-cloudmanager")
        {
            Description = Strings.L10nCore_CmdCloudManager,
        };
        var silence = new Option<bool>("-silence")
        {
            DefaultValueFactory = _ => false,
            Description = Strings.L10nCore_CmdIdle,
        };
        var command = new Command("app", Strings.L10nCore_CmdRunGame)
        {
            id, achievement, cloudmanager, silence,
        };
        var achievementOption = achievement;
        var cloudmanagerOption = cloudmanager;
        command.SetAction(async parseResult =>
        {
            var appId = parseResult.GetValue(id);
            if (appId <= 0)
            {
                Console.Error.WriteLine("-id must be a positive 32-bit Steam AppID.");
                return -1;
            }
            return await action(appId,
                parseResult.GetValue(achievementOption),
                parseResult.GetValue(cloudmanagerOption),
                parseResult.GetValue(silence));
        });
        return command;
    }

    static async Task SwitchSavedSteamAccountAsync(ISteamService steamService, string account)
    {
        if (!steamService.TryGetRememberUserList(out var users))
            return;

        var selected = users.FirstOrDefault(user => user.AccountName == account);
        if (selected is null || !await steamService.TryKillSteamProcess())
            return;

        foreach (var user in users)
        {
            user.MostRecent = user == selected;
            user.AutoLogin = user.MostRecent;
        }

        steamService.UpdateLocalUserData(users);
        await steamService.SetSteamCurrentUserAsync(account);
        steamService.StartSteamWithParameter();
    }

    Command CreateMainCommand()
    {
        var command = new Command(command_main);
        command.SetAction(_ =>
        {
            var url = pendingProtocolUrl;
            RunUIApplication(sendMessage: string.IsNullOrWhiteSpace(url) ? null : () => url);
        });
        return command;
    }

    Command CreateCommonCommand()
    {
        var silence = new Option<bool>("-silence")
        {
            DefaultValueFactory = _ => false,
            Description = Strings.L10nCore_CmdSilent,
        };
        var steamrun = new Option<bool>("-steamrun")
        {
            DefaultValueFactory = _ => false,
            Description = Strings.L10nCore_CmdSteamRun,
        };
        var command = new Command("c", "common") { silence, steamrun };
        command.SetAction(result =>
        {
            IsMinimize = result.GetValue(silence);
            IsSteamRun = result.GetValue(steamrun);
            IsMainProcess = true;
            IsConsoleLineToolProcess = false;
            RunUIApplication();
        });
        return command;
    }

    /// <summary>Dispatches plain Steam idling before application services are initialized.</summary>
    public static bool TryRunHeadlessIdle(string[] args, out int exitCode)
    {
        exitCode = 0;
        if (args.Length != 0)
            args = GetArgsByCustomUrlScheme(args[0]) ?? args;
        if (args.Length < 2 || !string.Equals(args[0], clt_, StringComparison.OrdinalIgnoreCase) ||
            args[1] != "app")
            return false;

        // The game library emits this exact form for each idle process.
        if (args is [_, _, "-silence", "-id", var value] &&
            int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var appId) && appId > 0)
        {
            exitCode = HeadlessSteamIdleWorker.Run(appId);
            return true;
        }

        try
        {
            var command = CreateSteamAppCommand(
                static (id, _, _, _) => Task.FromResult(HeadlessSteamIdleWorker.Run(id)),
                out var achievement, out var cloudmanager);
            var root = new RootCommand { command };
            var result = root.Parse(args[1..]);
            if (result.Errors.Count == 0 &&
                (result.GetValue(achievement) || result.GetValue(cloudmanager)))
                return false;
            exitCode = result.InvokeAsync().GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            exitCode = 1;
        }
        return true;
    }
#endif

#if WINDOWS
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    async ValueTask<Process?> RunSelfAsAdministrator(string arguments)
    {
        var processPath = (DesktopBridge.IsRunningAsUwp ? DesktopBridgeHelper.TryGetAppExecutionAliasPath() : null)
            ?? Environment.ProcessPath;
        processPath.ThrowIsNull();
        var process = await WindowsPlatformServiceImpl.StartAsAdministrator(processPath, arguments);
        return process;
    }
#endif
}
