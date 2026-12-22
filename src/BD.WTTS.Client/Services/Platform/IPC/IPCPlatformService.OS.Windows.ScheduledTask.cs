// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services;

partial interface IPCPlatformService
{
    /// <inheritdoc cref="IScheduledTaskService.SetBootAutoStart(bool, string, bool?)"/>
    [SupportedOSPlatform("windows")]
    void SetBootAutoStart(bool isAutoStart, string name, bool? isPrivilegedProcess = null)
    {
#if !LIB_CLIENT_IPC && WINDOWS
        IScheduledTaskService.Instance?.SetBootAutoStart(isAutoStart, name, isPrivilegedProcess);
#else
#endif
    }

    /// <inheritdoc cref="IScheduledTaskService.SetSkipUac(bool, string)"/>
    [SupportedOSPlatform("windows")]
    bool SetSkipUac(bool isEnabled, string name)
    {
#if !LIB_CLIENT_IPC && WINDOWS
        return IScheduledTaskService.Instance?.SetSkipUac(isEnabled, name) ?? false;
#else
        return false;
#endif
    }
}