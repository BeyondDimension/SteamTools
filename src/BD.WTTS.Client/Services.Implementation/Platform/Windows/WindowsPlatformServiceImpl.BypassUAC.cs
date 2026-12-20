#if WINDOWS
// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

partial class WindowsPlatformServiceImpl
{
    // https://msdn.microsoft.com/en-us/library/windows/desktop/bb530717.aspx
    struct TOKEN_ELEVATION
    {
        public BOOL TokenIsElevated;
    }

    /// <summary>
    /// Blittable version of Windows BOOL type. It is convenient in situations where
    /// manual marshalling is required, or to avoid overhead of regular bool marshalling.
    /// </summary>
    /// <remarks>
    /// Some Windows APIs return arbitrary integer values although the return type is defined
    /// as BOOL. It is best to never compare BOOL to TRUE. Always use bResult != BOOL.FALSE
    /// or bResult == BOOL.FALSE .
    /// </remarks>
    enum BOOL : int
    {
        FALSE = 0,
        TRUE = 1,
    }

    public bool IsAdministrator =>
#if NET8_0_OR_GREATER
        Environment.IsPrivilegedProcess;

    public static bool IsPrivilegedProcess => Environment.IsPrivilegedProcess;
#else
        _IsAdministrator.Value;

    static readonly Lazy<bool> _IsAdministrator = new(() =>
    {
        var isPrivilegedProcess = IsProcessElevated(Process.GetCurrentProcess());
        return isPrivilegedProcess;
    });

    public static bool IsPrivilegedProcess => _IsAdministrator.Value;
#endif

    /// <summary>
    /// 检查指定的进程是否以管理员权限运行
    /// </summary>
    /// <param name="process"></param>
    /// <returns></returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static unsafe bool IsProcessElevated(Process process)
    {
        try
        {
            var handle = process.Handle;

            // IsPrivilegedProcess
            // https://github.com/dotnet/runtime/pull/77355/files#diff-1c6f0e5208d48036e96fcc9c0243d93595f3ce16f2d1a50f51ba604d930ca69dR87
            PInvoke.Kernel32.SafeObjectHandle? token = null;
            try
            {
                if (PInvoke.AdvApi32.OpenProcessToken(handle,
                    PInvoke.AdvApi32.TokenAccessRights.TOKEN_READ,
                    out token))
                {
                    TOKEN_ELEVATION elevation = default;
                    if (PInvoke.AdvApi32.GetTokenInformation(
                        token,
                        PInvoke.AdvApi32.TOKEN_INFORMATION_CLASS.TokenElevation,
                        &elevation,
                        sizeof(TOKEN_ELEVATION),
                        out _))
                    {
                        return elevation.TokenIsElevated != BOOL.FALSE;
                    }
                }
            }
            finally
            {
                token?.Dispose();
            }

            var error = Marshal.GetLastPInvokeError();
            throw new Win32Exception(error);

            //using WindowsIdentity identity = new(handle);
            //WindowsPrincipal principal = new(identity);
            //return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Win32Exception ex)
        {
            /* “process.Handle”引发了类型“System.ComponentModel.Win32Exception”的异常
             * Data: {System.Collections.ListDictionaryInternal}
             * ErrorCode: -2147467259
             * HResult: -2147467259
             * HelpLink: null
             * InnerException: null
             * Message: "拒绝访问。"
             * NativeErrorCode: 5
             * Source: "System.Diagnostics.Process"
             */
            if (ex.NativeErrorCode == 5)
                return true;
        }
        return false;
    }

    const int ERROR_CANCELLED = 1223;

    /// <summary>
    /// 以管理员权限启动进程，并区分“用户取消 UAC”与其他启动失败。
    /// </summary>
    internal static (Process? Process, bool WasCanceled) StartAsAdministratorWithStatus(string fileName, string? arguments = null)
    {
#if !DEBUG
        if (IsPrivilegedProcess)
            return (Process2.Start(fileName, arguments), false);
#endif

        var (process, wasCanceled) = TryStartRunAs(fileName, arguments);
        if (process != null || wasCanceled)
            return (process, wasCanceled);

        // MSIX 打包环境下若直接对 WindowsApps 内路径触发 runas 失败（非用户取消），尝试回退到 AppExecutionAlias。
        if (DesktopBridge.IsRunningAsUwp &&
            string.Equals(fileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
        {
            var aliasPath = DesktopBridgeHelper.TryGetAppExecutionAliasPath();
            if (!string.IsNullOrWhiteSpace(aliasPath) &&
                !string.Equals(aliasPath, fileName, StringComparison.OrdinalIgnoreCase))
            {
                return TryStartRunAs(aliasPath, arguments);
            }
        }

        return (null, false);

        static (Process? Process, bool WasCanceled) TryStartRunAs(string targetFileName, string? targetArguments)
        {
            try
            {
                ProcessStartInfo psi = new()
                {
                    FileName = targetFileName,
                    Arguments = targetArguments,
                    UseShellExecute = true,
                    Verb = "runas",
                };
                var process_runas = Process.Start(psi);
                return (process_runas, false);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == ERROR_CANCELLED)
            {
                return (null, true);
            }
            catch
            {
                return (null, false);
            }
        }
    }

    /// <summary>
    /// 以管理员权限启动进程
    /// </summary>
    /// <param name="fileName"></param>
    /// <param name="arguments"></param>
    /// <returns></returns>
    internal static ValueTask<Process?> StartAsAdministrator(string fileName, string? arguments = null/*, IReadOnlyDictionary<string, string>? environment = null*/)
    {
        var (process, _) = StartAsAdministratorWithStatus(fileName, arguments);
        return ValueTask.FromResult(process);
    }
}
#endif