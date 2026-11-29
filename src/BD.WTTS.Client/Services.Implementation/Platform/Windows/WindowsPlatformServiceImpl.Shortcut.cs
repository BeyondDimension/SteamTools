#if WINDOWS
using BD.WTTS.Helpers;

// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

partial class WindowsPlatformServiceImpl
{
    /// <summary>
    /// 创建快捷方式
    /// </summary>
    /// <param name="pathLink">快捷方式的保存路径</param>
    /// <param name="targetPath">快捷方式的目标路径</param>
    /// <param name="arguments">参数</param>
    /// <param name="description">快捷键描述</param>
    /// <param name="hotkey">设置快捷键</param>
    /// <param name="iconLocation">快捷键方式图标路径</param>
    /// <param name="workingDirectory">应用程序工作目录</param>
    public static void CreateShortcut(
        string pathLink,
        string targetPath,
        string? arguments = null,
        string? description = null,
        string? hotkey = null,
        string? iconLocation = null,
        string? workingDirectory = null)
    {
        if (string.Equals(Path.GetExtension(pathLink), ".url", StringComparison.OrdinalIgnoreCase))
        {
            CreateInternetShortcut(pathLink, targetPath, iconLocation);
            return;
        }

        try
        {
            CreateShortcutCore(pathLink, targetPath, arguments, description, hotkey, iconLocation, workingDirectory);
        }
        catch (Exception)
        {
            // pathLink 存在 emoji 字符时无法创建快捷方式，需要先创建临时文件再移动
            var dirPath = Path.GetDirectoryName(pathLink);
            if (dirPath != null)
            {
                var ext = Path.GetExtension(pathLink);
                if (string.IsNullOrEmpty(ext))
                    ext = ".lnk";
                var pathLink2 = Path.Combine(dirPath, $"{Guid.NewGuid():N}{ext}");
                try
                {
                    CreateShortcutCore(pathLink2, targetPath, arguments, description, hotkey, iconLocation, workingDirectory);
                    System.IO.File.Move(pathLink2, pathLink, true);
                    return;
                }
                catch
                {
                    IOPath.FileTryDelete(pathLink2);
                    throw;
                }
            }

            throw;
        }
    }

    static void CreateInternetShortcut(string pathLink, string url, string? iconLocation)
    {
        var sb = new StringBuilder();
        sb.AppendLine("[InternetShortcut]");
        sb.Append("URL=").AppendLine(url);
        if (!string.IsNullOrWhiteSpace(iconLocation))
        {
            sb.AppendLine("IconIndex=0");
            sb.Append("IconFile=").AppendLine(iconLocation);
        }
        File.WriteAllText(pathLink, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    const string UserUrlProtocolSubKey = $@"Software\Classes\{Constants.CUSTOM_URL_SCHEME_NAME}";

    /// <summary>
    /// 在当前用户注册表 (HKCU\Software\Classes\spp) 注册 spp:// 协议，无需管理员权限。
    /// Store (MSIX) 版由 AppxManifest.xml 接管协议激活，不应写入传统 HKCU 协议键。
    /// </summary>
    public static void RegisterCustomUrlSchemeProtocol(string targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath))
            return;

        using var key = Registry.CurrentUser.CreateSubKey(UserUrlProtocolSubKey);
        key.SetValue("URL Protocol", string.Empty);
        using var shellKey = key.CreateSubKey("shell");
        using var openKey = shellKey.CreateSubKey("open");
        using var commandKey = openKey.CreateSubKey("command");
        commandKey.SetValue(string.Empty, $"\"{targetPath}\" \"%1\"");
    }

    /// <summary>
    /// 启动时维护 Windows spp:// 协议状态：
    /// 非 Store 版自动刷新 HKCU 协议指向当前进程；
    /// Store (MSIX) 版清理已失效的残留 HKCU 协议键，避免遮蔽 AppX 协议激活。
    /// </summary>
    internal static void EnsureCustomUrlSchemeProtocol(bool isRunningAsUwp, string? processPath = null)
    {
        try
        {
            if (isRunningAsUwp)
            {
                CleanupStaleUserCustomUrlSchemeProtocol();
                return;
            }

            var exePath = processPath ?? Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exePath))
            {
                RegisterCustomUrlSchemeProtocol(exePath);
            }
        }
        catch (Exception ex)
        {
            Log.Warn(nameof(WindowsPlatformServiceImpl), ex, "EnsureCustomUrlSchemeProtocol failed.");
        }
    }

    static void CleanupStaleUserCustomUrlSchemeProtocol()
    {
        using var commandKey = Registry.CurrentUser.OpenSubKey($@"{UserUrlProtocolSubKey}\shell\open\command");
        var command = commandKey?.GetValue(string.Empty) as string;
        if (string.IsNullOrWhiteSpace(command))
            return;

        var registeredExe = ExtractExecutableFromShellCommand(command);
        if (!string.IsNullOrWhiteSpace(registeredExe) && !File.Exists(registeredExe))
        {
            Registry.CurrentUser.DeleteSubKeyTree(UserUrlProtocolSubKey, throwOnMissingSubKey: false);
        }
    }

    internal static string? ExtractExecutableFromShellCommand(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
            return null;

        var trimmed = command.Trim();
        if (trimmed[0] == '"')
        {
            var endQuote = trimmed.IndexOf('"', 1);
            return endQuote > 1 ? trimmed[1..endQuote] : null;
        }

        var firstSpace = trimmed.IndexOf(' ');
        return firstSpace > 0 ? trimmed[..firstSpace] : trimmed;
    }

    static void CreateShortcutCore(
        string pathLink,
        string targetPath,
        string? arguments = null,
        string? description = null,
        string? hotkey = null,
        string? iconLocation = null,
        string? workingDirectory = null)
    {
        WindowsShellShortcut.Create(pathLink, targetPath, arguments, description, hotkey, iconLocation, workingDirectory);
    }

    void IPCPlatformService.CreateShortcut(
        string pathLink,
        string targetPath,
        string? arguments,
        string? description,
        string? hotkey,
        string? iconLocation,
        string? workingDirectory)
    {
        CreateShortcut(pathLink, targetPath, arguments, description, hotkey, iconLocation, workingDirectory);
    }
}
#endif