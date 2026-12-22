#if WINDOWS
using BD.WTTS.Helpers;
using static BD.WTTS.Services.IScheduledTaskService;

// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

sealed partial class ScheduledTaskServiceImpl : IScheduledTaskService
{
    bool IScheduledTaskService.SetBootAutoStart(bool isAutoStart, string name, bool? isPrivilegedProcess)
    {
        if (DesktopBridge.IsRunningAsUwp)
            return false;

        try
        {
            var (userName, userId, hasSid) = GetCurrentUserIdentity();
            var tdName = GetBootAutoStartTaskName(name, userId, hasSid);

            if (isAutoStart)
            {
                var executablePath = GetCurrentExecutablePath();
                var workingDirectory = GetWorkingDirectory(executablePath);
                var privileged = isPrivilegedProcess ?? WindowsPlatformServiceImpl.IsPrivilegedProcess;
                var xml = WindowsTaskScheduler.BuildBootAutoStartTaskXml(
                    GetDescription(name),
                    userName,
                    userId,
                    privileged,
                    executablePath,
                    IPlatformService.SystemBootRunArguments,
                    workingDirectory);
                WindowsTaskScheduler.RegisterTask(tdName, xml, WindowsTaskScheduler.TASK_LOGON_INTERACTIVE_TOKEN);
            }
            else
            {
                WindowsTaskScheduler.DeleteTask(name);
                WindowsTaskScheduler.DeleteTask(tdName);
            }

            return true;
        }
        catch (Exception e)
        {
            Log.Error(TAG, e,
                "SetBootAutoStart Fail, isAutoStart: {0}, name: {1}.", isAutoStart, name);
            return false;
        }
    }

    bool IScheduledTaskService.SetSkipUac(bool isEnabled, string name)
        => SetSkipUacCore(isEnabled, name);

    bool IScheduledTaskService.IsSkipUacActive(string name)
        => IsSkipUacActiveCore(name);

    internal static bool SetSkipUacCore(bool isEnabled, string name)
    {
        if (DesktopBridge.IsRunningAsUwp)
            return false;

        try
        {
            var (userId, hasSid) = GetCurrentUserId();
            var taskName = GetSkipUacTaskName(name, userId, hasSid);

            if (isEnabled)
            {
                if (!WindowsPlatformServiceImpl.IsPrivilegedProcess)
                    return false;

                var executablePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
                    return false;

                var workingDirectory = GetWorkingDirectory(executablePath);
                var xml = WindowsTaskScheduler.BuildSkipUacTaskXml(
                    GetSkipUacDescription(name),
                    userId,
                    executablePath,
                    workingDirectory);
                var sddl = hasSid ? WindowsTaskScheduler.BuildSkipUacSddl(userId) : null;
                WindowsTaskScheduler.RegisterTask(taskName, xml, WindowsTaskScheduler.TASK_LOGON_INTERACTIVE_TOKEN, sddl);
                return true;
            }

            return WindowsTaskScheduler.DeleteTask(taskName);
        }
        catch (Exception e)
        {
            Log.Error(TAG, e,
                "SetSkipUac Fail, isEnabled: {0}, name: {1}.", isEnabled, name);
            return false;
        }
    }

    internal static bool IsSkipUacActiveCore(string name)
    {
        if (DesktopBridge.IsRunningAsUwp)
            return false;

        try
        {
            var executablePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(executablePath))
                return false;

            var (userId, hasSid) = GetCurrentUserId();
            var taskName = GetSkipUacTaskName(name, userId, hasSid);
            if (!WindowsTaskScheduler.TryGetTaskXml(taskName, out var xml, out var enabled) || !enabled)
                return false;

            return WindowsTaskScheduler.ValidateSkipUacTaskXml(xml, executablePath, userId);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 在进程早期启动阶段尝试通过已注册的 SkipUAC 计划任务静默拉起高权限实例。
    /// </summary>
    internal static bool TryRunSkipUac(string name, IReadOnlyList<string>? args)
    {
        if (DesktopBridge.IsRunningAsUwp)
            return false;

        try
        {
            var executablePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
                return false;

            var (userId, hasSid) = GetCurrentUserId();
            var taskName = GetSkipUacTaskName(name, userId, hasSid);
            var arg0 = WindowsTaskScheduler.FormatSkipUacArguments(args);
            return WindowsTaskScheduler.TryRunValidatedSkipUacTask(taskName, executablePath, userId, arg0);
        }
        catch
        {
            return false;
        }
    }

    static (string userId, bool hasSid) GetCurrentUserId()
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (identity.User is { } sid && sid.IsAccountSid())
            return (sid.Value, true);

        return (identity.Name, false);
    }

    static (string userName, string userId, bool hasSid) GetCurrentUserIdentity()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var hasSid = identity.User?.IsAccountSid() ?? false;
        var userName = identity.Name;
        var userId = hasSid ? identity.User!.ToString() : userName;
        return (userName, userId, hasSid);
    }

    internal static string GetBootAutoStartTaskName(string name, string userId, bool hasSid)
    {
        var suffix = hasSid ? userId : userId.Replace(Path.DirectorySeparatorChar, '_');
        return $"{name}_{{{suffix}}}";
    }

    internal static string GetSkipUacTaskName(string name, string userId, bool hasSid)
    {
        var suffix = hasSid ? userId : userId.Replace(Path.DirectorySeparatorChar, '_');
        return $"{name}_SkipUAC_{{{suffix}}}";
    }

    static string GetCurrentExecutablePath()
    {
        var processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath))
            return processPath;

        return IApplication.ProgramName;
    }

    static string GetWorkingDirectory(string executablePath)
    {
        var dir = Path.GetDirectoryName(executablePath);
        return string.IsNullOrWhiteSpace(dir) ? AppContext.BaseDirectory : dir;
    }

    static string GetDescription(string name) => name + " System Boot Run";

    static string GetSkipUacDescription(string name) => name + " Skip UAC Elevation";
}
#endif
