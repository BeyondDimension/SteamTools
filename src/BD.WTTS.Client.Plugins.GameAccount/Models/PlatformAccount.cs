using Avalonia.Platform;
using Avalonia.Threading;
using BD.WTTS.Properties;
using FluentAvalonia.Interop;
using SkiaSharp;
using AppResources = BD.WTTS.Client.Resources.Strings;

namespace BD.WTTS.Models;

public sealed partial class PlatformAccount
{
    readonly IPlatformSwitcher platformSwitcher;

    public PlatformAccount(ThirdpartyPlatform platform)
    {
        Accounts = new ObservableCollection<IAccount>();
        var platformSwitchers = Ioc.Get<IEnumerable<IPlatformSwitcher>>();

        FullName = platform.ToString();
        Platform = platform;
        platformSwitcher = Platform switch
        {
            ThirdpartyPlatform.Steam => platformSwitchers.OfType<SteamPlatformSwitcher>().First(),
            _ => platformSwitchers.OfType<BasicPlatformSwitcher>().First(),
        };

        var swapCommand = ReactiveCommand.CreateFromTask<IAccount>(async acc =>
        {
            if (await platformSwitcher.SwapToAccount(acc, this))
                Toast.Show(ToastIcon.Success, AppResources.Success_SwitchAccount__.Format(FullName, acc.DisplayName));
        });
        swapCommand.ThrownExceptions.Subscribe(ex => ex.LogAndShowT(nameof(PlatformAccount)));
        SwapToAccountCommand = swapCommand;

        OpenUrlToBrowserCommand = ReactiveCommand.Create<IAccount>(acc =>
        {
            //Browser2.Open(acc);
        });

        DeleteAccountCommand = ReactiveCommand.Create<IAccount>(async acc =>
        {
            if (await platformSwitcher.DeleteAccountInfo(acc, this))
                Toast.Show(ToastIcon.Success, Strings.Success_DeletePlatformAccount__.Format(FullName, acc.DisplayName));
        });

        SetAccountAvatarCommand = ReactiveCommand.Create<IAccount>(async acc =>
        {
            await FilePicker2.PickAsync((path) =>
            {
                if (!string.IsNullOrEmpty(path) && !string.IsNullOrEmpty(acc.AccountName))
                {
                    var imagePath = Path.Combine(PlatformLoginCache, acc.AccountName, "avatar.png");
                    File.Copy(path, imagePath, true);
                    acc.ImagePath = "";
                    acc.ImagePath = imagePath;
                }
            }, IFilePickerFileType.Images());
        });

        EditRemarkCommand = ReactiveCommand.Create<IAccount>(async acc =>
        {
            var text = await TextBoxWindowViewModel.ShowDialogAsync(new()
            {
                Value = acc.AliasName,
                Title = AppResources.UserChange_EditRemark,
            });
            //可将名字设置为空字符串重置
            if (text == null)
                return;
            acc.AliasName = text;
            platformSwitcher.ChangeUserRemark(acc);
        });

        CopyCommand = ReactiveCommand.Create<string>(async text => await Clipboard2.SetTextAsync(text));

        OpenLinkCommand = ReactiveCommand.Create<string>(async url => await Browser2.OpenAsync(url));

        if (!Directory.Exists(PlatformLoginCache))
            Directory.CreateDirectory(PlatformLoginCache);

        CreateShortcutCommand = ReactiveCommand.Create<IAccount>(acc => CreateShortcut(acc));

        if (platformSwitcher is SteamPlatformSwitcher steamSwitcher)
            steamSwitcher.RegisterTrayAccounts(this);
    }

    int loadingUsers;

    public void LoadUsers()
    {
        if (Interlocked.Exchange(ref loadingUsers, 1) != 0)
            return;

        Task2.InBackground(async () =>
        {
            HasLoadedUsers = false;
            UsersLoadException = null;
            var loadedSteamPath = IsSteamPlatform ? ExePath : null;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                IsLoading = true;
                Accounts.Clear();
            });
            try
            {
                var users = await platformSwitcher.GetUsers(this, () =>
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (Accounts.Any_Nullable())
                            foreach (var user in Accounts)
                            {
                                if (user is SteamAccount su)
                                {
                                    su.RaisePropertyChanged(nameof(su.ImagePath));
                                    su.RaisePropertyChanged(nameof(su.AvatarFramePath));
                                }
                            }
                    });
                });

                if (!IsSteamPlatform || string.Equals(loadedSteamPath, ExePath, StringComparison.Ordinal))
                {
                    var ordered = users.Any_Nullable()
                        ? new ObservableCollection<IAccount>(users.OrderByDescending(x => x.LastLoginTime))
                        : new ObservableCollection<IAccount>();
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        Accounts = ordered;
                        HasLoadedUsers = true;
                    });
                }
            }
            catch (Exception ex)
            {
                UsersLoadException = ex;
                ex.LogAndShowT(nameof(PlatformAccount));
            }
            finally
            {
                await Dispatcher.UIThread.InvokeAsync(() => IsLoading = false);
                Volatile.Write(ref loadingUsers, 0);
                if (IsSteamPlatform && !string.Equals(loadedSteamPath, ExePath, StringComparison.Ordinal))
                    LoadUsers();
            }
        });
    }

    public async ValueTask<bool> CurrnetUserAdd(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            await platformSwitcher.NewUserLogin(this);
            return true;
        }
        return await platformSwitcher.CurrnetUserAdd(name, this);
    }

    public async void CreateShortcut(IAccount acc)
    {
#if WINDOWS
    try
    {
        var gear = new[] { 512, 256, 128, 96, 64, 48, 32, 24, 16 };
        using var avatarImgBitmap = await Decode(acc.AvatarMedium);
        var iconSize = GetImgResolutionPower(Math.Min(avatarImgBitmap.Width, avatarImgBitmap.Height), gear);
        using var fBitmap = DrawIcon(avatarImgBitmap, SKBitmap.Decode(IApplication.Login_512), iconSize.Max());
        SKBitmap[]? bitmaps = new[] { fBitmap }.Concat(iconSize.Where(x => x != iconSize.Max())
            .Select(x => fBitmap.Resize(new SKSizeI { Height = x, Width = x }, SKSamplingOptions.Default)))
            .ToArray();
        try
        {
            var localCachePath = Path.Combine(PlatformLoginCache, acc.AccountName!, "Icon");
            IOPath.DirTryDelete(localCachePath);
            Directory.CreateDirectory(localCachePath);

            var savePath = Path.Combine(localCachePath, $"{Guid.NewGuid()}.ico");
            using (var fs = new FileStream(savePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
            {
                IcoEncoder.Encode(fs, bitmaps);
                fs.Flush();
            }
            var shortcutFileName = SanitizeShortcutFileName(acc.DisplayName ?? acc.AccountName ?? acc.AccountId ?? "SteamAccount");
            var deskTopPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                $"{shortcutFileName}.lnk");

            var processPath = Environment.ProcessPath;
            processPath.ThrowIsNull();
            if (!DesktopBridge.IsRunningAsUwp)
            {
                platformSwitcher.CreateSystemProtocol(processPath);
            }

            var accountName = acc.AccountName ?? acc.AccountId ?? string.Empty;
            var appExecutionAliasPath = DesktopBridge.IsRunningAsUwp ? DesktopBridgeHelper.TryGetAppExecutionAliasPath() : null;
            var explorerPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            var canUseProtocol = BD.WTTS.Services.Implementation.WindowsPlatformServiceImpl.CanCustomUrlSchemeActivateCurrentApp(
                DesktopBridge.IsRunningAsUwp,
                processPath,
                appExecutionAliasPath,
                BD.WTTS.Services.Implementation.WindowsPlatformServiceImpl.QueryProtocolExecutable());
            var (targetPath, shortcutArgs) = ResolveAccountShortcutTarget(
                accountName,
                processPath,
                DesktopBridge.IsRunningAsUwp,
                appExecutionAliasPath,
                File.Exists(explorerPath) ? explorerPath : null,
                canUseProtocol);

            await platformSwitcher.CreateLoginShortcut(
                deskTopPath,
                targetPath,
                shortcutArgs,
                null,
                null,
                savePath,
                null);
            Toast.Show(ToastIcon.Success, Strings.CreateShortcutInfo);
        }
        finally
        {
            if (bitmaps != null)
                bitmaps.ForEach(x => x.Dispose());
        }
        }
        catch (Exception ex)
        {
            ex.LogAndShowT(nameof(PlatformAccount));
        }
#endif
    }

    public static (string TargetPath, string Arguments) ResolveAccountShortcutTarget(
        string accountName,
        string processPath,
        bool isRunningAsUwp,
        string? appExecutionAliasPath,
        string? explorerPath,
        bool canUseCustomUrlScheme = true)
    {
        var cliArgs = $"-clt steam -account {QuoteShortcutArgument(accountName)}";

        // 统一优先使用 spp:// 协议：通过 explorer.exe 触发 ShellExecute，
        // Store (MSIX) 版走 AppX 协议激活（无需 HKCR\spp\shell\open\command），
        // 非 Store 版在系统确实把 spp:// 路由给当前程序时走 HKCU\Software\Classes\spp。
        if (canUseCustomUrlScheme && !string.IsNullOrWhiteSpace(explorerPath))
        {
            var protocolUri = $"{Constants.CUSTOM_URL_SCHEME}args/{Uri.EscapeDataString(cliArgs)}";
            return (explorerPath, $"\"{protocolUri}\"");
        }

        // 仅当 spp:// 无法路由到当前程序（例如同机安装了 Store 版导致 AppX 接管 spp://）
        // 或 explorer.exe 不可用时，才回退到直接启动参数
        if (isRunningAsUwp && !string.IsNullOrWhiteSpace(appExecutionAliasPath))
        {
            return (appExecutionAliasPath, cliArgs);
        }

        return (processPath, cliArgs);
    }

    public static string SanitizeShortcutFileName(string name)
    {
        var invalidChars = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
        {
            sb.Append(Array.IndexOf(invalidChars, ch) >= 0 ? '_' : ch);
        }
        var sanitized = sb.ToString().Trim().TrimEnd('.');
        return string.IsNullOrWhiteSpace(sanitized) ? "SteamAccount" : sanitized;
    }

    static string QuoteShortcutArgument(string value)
    {
        if (string.IsNullOrEmpty(value))
            return "\"\"";
        return value.Any(char.IsWhiteSpace) || value.Contains('"')
            ? $"\"{value.Replace("\"", "\\\"")}\""
            : value;
    }

    async Task<SKBitmap> Decode(string? avatarImgPath)
    {
        SKBitmap? bitmap = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(avatarImgPath))
            {
                if (avatarImgPath.StartsWith("https"))
                {
                    using var client = new HttpClient();
                    using var rspimg = await client.GetStreamAsync(avatarImgPath);
                    bitmap = SKBitmap.Decode(rspimg);
                }
                else
                {
                    bitmap = SKBitmap.Decode(avatarImgPath);
                }
            }
        }
        catch (Exception)
        {
        }

        if (bitmap != null && Math.Min(bitmap.Width, bitmap.Height) >= 16)
            return bitmap;

        bitmap?.Dispose();
        using var stream = AssetLoader.Open(new Uri("avares://BD.WTTS.Client.Avalonia/UI/Assets/avatar.jpg"));
        return SKBitmap.Decode(stream) ?? throw new InvalidOperationException("Failed to decode the default avatar.");
    }

    SKBitmap DrawIcon(SKBitmap originalBitmap, SKBitmap loginIcon, int iconSize)
    {
        using var resizedLoginIcon = loginIcon.Resize(new SKSizeI(iconSize / 3, iconSize / 3), SKSamplingOptions.Default);
        SKBitmap avatarImgBitmap = new(iconSize, iconSize);

        using SKCanvas canvas = new(avatarImgBitmap);
        using SKPaint paint = new();
        using var resizedOriginal = originalBitmap.Resize(new SKSizeI(iconSize, iconSize), SKSamplingOptions.Default);
        canvas.DrawBitmap(resizedOriginal, new SKRect(0, 0, iconSize, iconSize), paint);

        canvas.DrawBitmap(resizedLoginIcon, new SKRect(0, 0, resizedLoginIcon.Width, resizedLoginIcon.Height));
        return avatarImgBitmap;
    }

    IEnumerable<int> GetImgResolutionPower(int size, int[] rp)
    {
        foreach (var item in rp)
        {
            if (item <= size) yield return item;
        }
    }
}
