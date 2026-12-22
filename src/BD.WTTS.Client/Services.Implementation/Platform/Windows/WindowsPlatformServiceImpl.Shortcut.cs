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

    const uint ASSOCF_NONE = 0;
    const uint ASSOCSTR_EXECUTABLE = 2;

    /// <summary>
    /// 查询系统当前为指定 URL 协议分配的 Win32 可执行文件路径。
    /// 若协议由 MSIX/AppX 接管，则通常返回 <see langword="null"/>。
    /// </summary>
    public static string? QueryProtocolExecutable(string scheme = Constants.CUSTOM_URL_SCHEME_NAME)
    {
        if (string.IsNullOrWhiteSpace(scheme))
            return null;

        try
        {
            uint length = 0;
            _ = AssocQueryString(ASSOCF_NONE, ASSOCSTR_EXECUTABLE, scheme, "open", null, ref length);
            if (length <= 1)
                return null;

            var buffer = new char[length];
            var hr = AssocQueryString(ASSOCF_NONE, ASSOCSTR_EXECUTABLE, scheme, "open", buffer, ref length);
            if (hr != 0 || length == 0)
                return null;

            var count = (int)Math.Min(length, (uint)buffer.Length);
            while (count > 0 && buffer[count - 1] == '\0')
                count--;

            return count > 0 ? new string(buffer, 0, count) : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 判断当前系统的 spp:// 协议是否会实际路由到当前运行的实例。
    /// 例如同机安装了 Microsoft Store (MSIX) 版时，Windows 的 AppX 协议关联会优先于非 Store 版的 HKCU 注册表项，
    /// 此时非 Store 版通过 spp:// 无法唤醒自身，应回退为直接启动参数。
    /// </summary>
    public static bool CanCustomUrlSchemeActivateCurrentApp(
        bool isRunningAsUwp,
        string? processPath,
        string? appExecutionAliasPath = null,
        string? resolvedProtocolExecutable = null)
    {
        var associatedExe = resolvedProtocolExecutable;
        if (isRunningAsUwp)
        {
            // Store (MSIX) 版由 AppX 接管 spp://，此时 AssocQueryString 通常返回 null；
            // 若未指向其他非当前应用的 Win32 exe，则可直接通过 spp:// 唤醒 Store 版。
            if (string.IsNullOrWhiteSpace(associatedExe))
                return true;

            return PathsEqual(associatedExe, processPath) || PathsEqual(associatedExe, appExecutionAliasPath);
        }

        return !string.IsNullOrWhiteSpace(associatedExe) && PathsEqual(associatedExe, processPath);
    }

    static bool PathsEqual(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
            return false;
        try
        {
            return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);
        }
    }

    [LibraryImport("shlwapi.dll", EntryPoint = "AssocQueryStringW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int AssocQueryString(
        uint flags,
        uint str,
        string pszAssoc,
        string? pszExtra,
        [Out] char[]? pszOut,
        ref uint pcchOut);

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