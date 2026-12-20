#if WINDOWS
using System.Runtime.InteropServices.Marshalling;
using System.Security;
using System.Xml.Linq;

namespace BD.WTTS.Helpers;

/// <summary>
/// 基于 Windows Task Scheduler 2.0 COM 接口的计划任务管理（NativeAOT 兼容，无需调用 powershell.exe）
/// </summary>
internal static partial class WindowsTaskScheduler
{
    internal const string SkipUacGuardArg = "--wtts-skip-uac";
    internal const string TaskArg0Placeholder = "$(Arg0)";

    const int TASK_CREATE_OR_UPDATE = 6; // TASK_CREATE (2) | TASK_UPDATE (4)
    internal const int TASK_LOGON_INTERACTIVE_TOKEN = 3;
    const int TASK_RUN_IGNORE_CONSTRAINTS = 2;

    const int ERROR_FILE_NOT_FOUND_HR = unchecked((int)0x80070002);
    const int ERROR_PATH_NOT_FOUND_HR = unchecked((int)0x80070003);
    const int RPC_E_CHANGED_MODE = unchecked((int)0x80010106);

    static readonly Guid ClsidTaskScheduler = new("0f87369f-a4e5-4cfc-bd3e-73e6154572dd");
    static readonly Guid IidTaskService = new("2faba4c7-4da9-4013-9697-20cc3fd40f85");

    static readonly StrategyBasedComWrappers wrappers = new();

    static readonly XNamespace TaskXmlNamespace = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    /// <summary>
    /// 生成开机自启计划任务 XML
    /// </summary>
    internal static string BuildBootAutoStartTaskXml(
        string description,
        string userName,
        string userId,
        bool isPrivileged,
        string executablePath,
        string arguments,
        string workingDirectory)
    {
        var desc = SecurityElement.Escape(description) ?? string.Empty;
        var triggerUser = SecurityElement.Escape(string.IsNullOrWhiteSpace(userName) ? userId : userName) ?? string.Empty;
        var principalUser = SecurityElement.Escape(userId) ?? string.Empty;
        var runLevel = isPrivileged ? "HighestAvailable" : "LeastPrivilege";
        var command = SecurityElement.Escape(executablePath) ?? string.Empty;
        var args = SecurityElement.Escape(arguments) ?? string.Empty;
        var workDir = SecurityElement.Escape(workingDirectory) ?? string.Empty;

        return $"<?xml version=\"1.0\" encoding=\"UTF-16\"?>" +
            "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">" +
            $"<RegistrationInfo><Description>{desc}</Description></RegistrationInfo>" +
            $"<Triggers><LogonTrigger><Enabled>true</Enabled><UserId>{triggerUser}</UserId></LogonTrigger></Triggers>" +
            $"<Principals><Principal id=\"Author\"><UserId>{principalUser}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>{runLevel}</RunLevel></Principal></Principals>" +
            "<Settings>" +
            "<MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>" +
            "<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>" +
            "<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>" +
            "<AllowHardTerminate>false</AllowHardTerminate>" +
            "<StartWhenAvailable>false</StartWhenAvailable>" +
            "<RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>" +
            "<IdleSettings><Duration>PT10M</Duration><WaitTimeout>PT1H</WaitTimeout><StopOnIdleEnd>true</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>" +
            "<AllowStartOnDemand>true</AllowStartOnDemand>" +
            "<Enabled>true</Enabled>" +
            "<Hidden>false</Hidden>" +
            "<RunOnlyIfIdle>false</RunOnlyIfIdle>" +
            "<WakeToRun>false</WakeToRun>" +
            "<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>" +
            "<Priority>5</Priority>" +
            "</Settings>" +
            $"<Actions Context=\"Author\"><Exec><Command>{command}</Command><Arguments>{args}</Arguments><WorkingDirectory>{workDir}</WorkingDirectory></Exec></Actions>" +
            "</Task>";
    }

    /// <summary>
    /// 生成按需跳过 UAC 的高权限计划任务 XML（与 Mem Reduct 原理一致）
    /// </summary>
    internal static string BuildSkipUacTaskXml(
        string description,
        string userId,
        string executablePath,
        string workingDirectory)
    {
        var desc = SecurityElement.Escape(description) ?? string.Empty;
        var principalUser = SecurityElement.Escape(userId) ?? string.Empty;
        var command = SecurityElement.Escape(executablePath) ?? string.Empty;
        var workDir = SecurityElement.Escape(workingDirectory) ?? string.Empty;

        return $"<?xml version=\"1.0\" encoding=\"UTF-16\"?>" +
            "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">" +
            $"<RegistrationInfo><Description>{desc}</Description></RegistrationInfo>" +
            "<Triggers />" +
            $"<Principals><Principal id=\"Author\"><UserId>{principalUser}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>" +
            "<Settings>" +
            "<MultipleInstancesPolicy>Parallel</MultipleInstancesPolicy>" +
            "<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>" +
            "<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>" +
            "<AllowHardTerminate>false</AllowHardTerminate>" +
            "<StartWhenAvailable>false</StartWhenAvailable>" +
            "<RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>" +
            "<IdleSettings><Duration>PT10M</Duration><WaitTimeout>PT1H</WaitTimeout><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>" +
            "<AllowStartOnDemand>true</AllowStartOnDemand>" +
            "<Enabled>true</Enabled>" +
            "<Hidden>false</Hidden>" +
            "<RunOnlyIfIdle>false</RunOnlyIfIdle>" +
            "<WakeToRun>false</WakeToRun>" +
            "<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>" +
            "<Priority>5</Priority>" +
            "</Settings>" +
            $"<Actions Context=\"Author\"><Exec><Command>{command}</Command><Arguments>{TaskArg0Placeholder}</Arguments><WorkingDirectory>{workDir}</WorkingDirectory></Exec></Actions>" +
            "</Task>";
    }

    /// <summary>
    /// 构建最小权限 SDDL：仅允许 SYSTEM/管理员完全控制，允许当前用户 SID（包括未提权令牌）读取与执行该任务。
    /// </summary>
    internal static string? BuildSkipUacSddl(string? userSid)
    {
        if (string.IsNullOrWhiteSpace(userSid))
            return null;

        userSid = userSid.Trim();
        if (!userSid.StartsWith("S-", StringComparison.OrdinalIgnoreCase))
            return null;

        for (var i = 2; i < userSid.Length; i++)
        {
            var c = userSid[i];
            if (!char.IsAsciiDigit(c) && c != '-')
                return null;
        }

        return $"D:(A;;FA;;;SY)(A;;FA;;;BA)(A;;GRGX;;;{userSid})";
    }

    /// <summary>
    /// 校验已注册的 SkipUAC 任务 XML 是否启用、为最高权限交互式任务，且指向当前进程路径。
    /// </summary>
    internal static bool ValidateSkipUacTaskXml(
        string? xml,
        string expectedExecutablePath,
        string? expectedUserId = null)
    {
        if (string.IsNullOrWhiteSpace(xml) || string.IsNullOrWhiteSpace(expectedExecutablePath))
            return false;

        try
        {
            var doc = XDocument.Parse(xml);
            var root = doc.Root;
            if (root == null)
                return false;

            var ns = root.Name.Namespace;
            if (ns == XNamespace.None)
                ns = TaskXmlNamespace;

            var settingsEnabled = root.Element(ns + "Settings")?.Element(ns + "Enabled")?.Value?.Trim();
            if (string.Equals(settingsEnabled, "false", StringComparison.OrdinalIgnoreCase))
                return false;

            var principal = root.Element(ns + "Principals")?.Element(ns + "Principal");
            if (principal == null)
                return false;

            var runLevel = principal.Element(ns + "RunLevel")?.Value?.Trim();
            if (!string.Equals(runLevel, "HighestAvailable", StringComparison.OrdinalIgnoreCase))
                return false;

            var logonType = principal.Element(ns + "LogonType")?.Value?.Trim();
            if (!string.Equals(logonType, "InteractiveToken", StringComparison.OrdinalIgnoreCase))
                return false;

            if (!string.IsNullOrWhiteSpace(expectedUserId))
            {
                var taskUserId = principal.Element(ns + "UserId")?.Value?.Trim();
                if (!string.Equals(taskUserId, expectedUserId.Trim(), StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            var exec = root.Element(ns + "Actions")?.Element(ns + "Exec");
            var command = exec?.Element(ns + "Command")?.Value?.Trim();
            if (string.IsNullOrWhiteSpace(command))
                return false;

            command = command.Trim('"');
            if (!PathsEqual(command, expectedExecutablePath))
                return false;

            var arguments = exec?.Element(ns + "Arguments")?.Value;
            if (string.IsNullOrWhiteSpace(arguments) ||
                !arguments.Contains(TaskArg0Placeholder, StringComparison.OrdinalIgnoreCase))
                return false;

            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 组装透传给 SkipUAC 计划任务 $(Arg0) 的命令行参数，并附加防循环守卫参数。
    /// </summary>
    internal static string FormatSkipUacArguments(IReadOnlyList<string>? args)
    {
        if (args == null || args.Count == 0)
            return SkipUacGuardArg;

        var sb = new StringBuilder(SkipUacGuardArg);
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (string.IsNullOrEmpty(arg) ||
                string.Equals(arg, SkipUacGuardArg, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(arg, TaskArg0Placeholder, StringComparison.OrdinalIgnoreCase))
                continue;

            sb.Append(' ');
            sb.Append(QuoteCommandLineArgument(arg));
        }

        return sb.ToString();
    }

    /// <summary>
    /// 按 Windows CommandLineToArgvW 规则转义单个命令行参数。
    /// </summary>
    internal static string QuoteCommandLineArgument(string argument)
    {
        if (string.IsNullOrEmpty(argument))
            return "\"\"";

        var needsQuotes = false;
        for (var i = 0; i < argument.Length; i++)
        {
            var c = argument[i];
            if (char.IsWhiteSpace(c) || c == '"')
            {
                needsQuotes = true;
                break;
            }
        }

        if (!needsQuotes)
            return argument;

        var sb = new StringBuilder(argument.Length + 4);
        sb.Append('"');
        var backslashes = 0;
        for (var i = 0; i < argument.Length; i++)
        {
            var c = argument[i];
            if (c == '\\')
            {
                backslashes++;
            }
            else if (c == '"')
            {
                sb.Append('\\', backslashes * 2 + 1);
                sb.Append('"');
                backslashes = 0;
            }
            else
            {
                if (backslashes > 0)
                {
                    sb.Append('\\', backslashes);
                    backslashes = 0;
                }
                sb.Append(c);
            }
        }

        if (backslashes > 0)
            sb.Append('\\', backslashes * 2);

        sb.Append('"');
        return sb.ToString();
    }

    /// <summary>
    /// 剥离 SkipUAC 内部守卫参数与未替换的 $(Arg0) 占位符，返回清理后的参数数组。
    /// </summary>
    internal static string[] StripSkipUacInternalArgs(string[]? args, out bool launchedBySkipUac)
    {
        launchedBySkipUac = false;
        if (args == null || args.Length == 0)
            return Array.Empty<string>();

        List<string>? filtered = null;
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (string.Equals(arg, SkipUacGuardArg, StringComparison.OrdinalIgnoreCase))
            {
                launchedBySkipUac = true;
                filtered ??= CreatePrefixList(args, i);
                continue;
            }

            if (string.Equals(arg, TaskArg0Placeholder, StringComparison.OrdinalIgnoreCase))
            {
                filtered ??= CreatePrefixList(args, i);
                continue;
            }

            filtered?.Add(arg);
        }

        return filtered != null ? filtered.ToArray() : args;

        static List<string> CreatePrefixList(string[] source, int count)
        {
            var list = new List<string>(source.Length);
            for (var j = 0; j < count; j++)
                list.Add(source[j]);
            return list;
        }
    }

    /// <summary>
    /// 在计划任务根目录 \ 注册或更新指定 XML 的计划任务。
    /// </summary>
    internal static void RegisterTask(
        string taskName,
        string xml,
        int logonType = TASK_LOGON_INTERACTIVE_TOKEN,
        string? sddl = null)
    {
        ExecuteInRootFolder((folder) =>
        {
            using var sddlVariant = ScopedBstrVariant.Create(sddl);
            var hr = folder.RegisterTask(
                taskName,
                xml,
                TASK_CREATE_OR_UPDATE,
                default,
                default,
                logonType,
                sddlVariant.Value,
                out var registeredTaskPtr);
            if (registeredTaskPtr != 0)
                Marshal.Release(registeredTaskPtr);
            if (hr < 0)
                Marshal.ThrowExceptionForHR(hr);
            return true;
        });
    }

    /// <summary>
    /// 删除计划任务根目录 \ 下的指定任务（任务不存在时视为成功）。
    /// </summary>
    internal static bool DeleteTask(string taskName)
    {
        return ExecuteInRootFolder((folder) =>
        {
            var hr = folder.DeleteTask(taskName, 0);
            if (hr == 0 || hr == ERROR_FILE_NOT_FOUND_HR || hr == ERROR_PATH_NOT_FOUND_HR)
                return true;
            Marshal.ThrowExceptionForHR(hr);
            return false;
        });
    }

    /// <summary>
    /// 查询计划任务根目录 \ 下指定任务的启用状态与 XML 定义。
    /// </summary>
    internal static bool TryGetTaskXml(string taskName, out string? xml, out bool isEnabled)
    {
        string? capturedXml = null;
        bool capturedEnabled = false;

        var found = ExecuteInRootFolder((folder) =>
        {
            var hr = folder.GetTask(taskName, out var taskPtr);
            if (hr < 0 || taskPtr == 0)
                return false;

            ComObject? taskObj = null;
            try
            {
                taskObj = WrapOwnedPointer(taskPtr);
                var task = (IRegisteredTaskNative)(object)taskObj;

                var enabledHr = task.GetEnabled(out var enabled);
                if (enabledHr < 0)
                    return false;
                capturedEnabled = enabled != 0;

                var xmlHr = task.GetXml(out var taskXml);
                if (xmlHr < 0 || string.IsNullOrWhiteSpace(taskXml))
                    return false;

                capturedXml = taskXml;
                return true;
            }
            finally
            {
                taskObj?.FinalRelease();
            }
        });

        xml = capturedXml;
        isEnabled = capturedEnabled;
        return found;
    }

    /// <summary>
    /// 验证并运行指定 SkipUAC 计划任务。
    /// </summary>
    internal static bool TryRunValidatedSkipUacTask(
        string taskName,
        string expectedExecutablePath,
        string? expectedUserId,
        string arg0)
    {
        return ExecuteInRootFolder((folder) =>
        {
            var hr = folder.GetTask(taskName, out var taskPtr);
            if (hr < 0 || taskPtr == 0)
                return false;

            ComObject? taskObj = null;
            try
            {
                taskObj = WrapOwnedPointer(taskPtr);
                var task = (IRegisteredTaskNative)(object)taskObj;

                if (task.GetEnabled(out var enabled) < 0 || enabled == 0)
                    return false;

                if (task.GetXml(out var taskXml) < 0 ||
                    !ValidateSkipUacTaskXml(taskXml, expectedExecutablePath, expectedUserId))
                    return false;

                using var paramsVariant = ScopedBstrVariant.Create(arg0);
                var runHr = task.RunEx(paramsVariant.Value, TASK_RUN_IGNORE_CONSTRAINTS, 0, null, out var runningTaskPtr);
                if (runningTaskPtr != 0)
                    Marshal.Release(runningTaskPtr);

                if (runHr >= 0)
                    return true;

                // 某些系统策略下 RunEx 可能返回失败，回退尝试标准 Run
                var fallbackHr = task.Run(paramsVariant.Value, out var fallbackRunningTaskPtr);
                if (fallbackRunningTaskPtr != 0)
                    Marshal.Release(fallbackRunningTaskPtr);
                return fallbackHr >= 0;
            }
            finally
            {
                taskObj?.FinalRelease();
            }
        });
    }

    static T ExecuteInRootFolder<T>(Func<ITaskFolderNative, T> action)
    {
        var initialized = CoInitializeEx(0, 2 /* COINIT_APARTMENTTHREADED */);
        if (initialized < 0 && initialized != RPC_E_CHANGED_MODE)
            Marshal.ThrowExceptionForHR(initialized);

        ComObject? serviceObj = null;
        ComObject? folderObj = null;
        try
        {
            var clsid = ClsidTaskScheduler;
            var iid = IidTaskService;
            Marshal.ThrowExceptionForHR(CoCreateInstance(in clsid, 0, 1 /* CLSCTX_INPROC_SERVER */, in iid, out var servicePtr));
            serviceObj = WrapOwnedPointer(servicePtr);
            var service = (ITaskServiceNative)(object)serviceObj;

            var connectHr = service.Connect(default, default, default, default);
            if (connectHr < 0)
                Marshal.ThrowExceptionForHR(connectHr);

            var folderHr = service.GetFolder("\\", out var folderPtr);
            if (folderHr < 0 || folderPtr == 0)
                Marshal.ThrowExceptionForHR(folderHr < 0 ? folderHr : unchecked((int)0x80004005));

            folderObj = WrapOwnedPointer(folderPtr);
            var folder = (ITaskFolderNative)(object)folderObj;
            return action(folder);
        }
        finally
        {
            folderObj?.FinalRelease();
            serviceObj?.FinalRelease();
            if (initialized >= 0)
                CoUninitialize();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeVariant
    {
        public const ushort VT_EMPTY = 0;
        public const ushort VT_BSTR = 8;

        public ushort Vt;
        public ushort Reserved1;
        public ushort Reserved2;
        public ushort Reserved3;
        public nint Data1;
        public nint Data2;
    }

    ref struct ScopedBstrVariant
    {
        public NativeVariant Value;

        public static ScopedBstrVariant Create(string? text)
        {
            if (string.IsNullOrEmpty(text))
                return default;

            return new ScopedBstrVariant
            {
                Value = new NativeVariant
                {
                    Vt = NativeVariant.VT_BSTR,
                    Data1 = Marshal.StringToBSTR(text),
                },
            };
        }

        public void Dispose()
        {
            if (Value.Vt == NativeVariant.VT_BSTR && Value.Data1 != 0)
            {
                Marshal.FreeBSTR(Value.Data1);
                Value.Data1 = 0;
                Value.Vt = NativeVariant.VT_EMPTY;
            }
        }
    }

    static bool PathsEqual(string left, string right)
    {
        try
        {
            return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);
        }
    }

    static ComObject WrapOwnedPointer(nint pointer)
    {
        try
        {
            return (ComObject)wrappers.GetOrCreateObjectForComInstance(pointer, CreateObjectFlags.UniqueInstance);
        }
        finally
        {
            Marshal.Release(pointer);
        }
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(nint reserved, uint flags);

    [LibraryImport("ole32.dll")]
    private static partial void CoUninitialize();

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid classId, nint outer, uint context, in Guid interfaceId, out nint instance);
}

[GeneratedComInterface]
[Guid("2faba4c7-4da9-4013-9697-20cc3fd40f85")]
internal partial interface ITaskServiceNative : IDispatchNative
{
    [PreserveSig]
    int GetFolder([MarshalAs(UnmanagedType.BStr)] string? path, out nint folder);

    [PreserveSig]
    int GetRunningTasks(int flags, out nint runningTasks);

    [PreserveSig]
    int NewTask(uint flags, out nint definition);

    [PreserveSig]
    int Connect(
        WindowsTaskScheduler.NativeVariant serverName,
        WindowsTaskScheduler.NativeVariant user,
        WindowsTaskScheduler.NativeVariant domain,
        WindowsTaskScheduler.NativeVariant password);
}

[GeneratedComInterface]
[Guid("8cfac062-a080-4c15-9a88-aa7c2af80dfc")]
internal partial interface ITaskFolderNative : IDispatchNative
{
    [PreserveSig]
    int GetName([MarshalAs(UnmanagedType.BStr)] out string? name);

    [PreserveSig]
    int GetPath([MarshalAs(UnmanagedType.BStr)] out string? path);

    [PreserveSig]
    int GetFolder([MarshalAs(UnmanagedType.BStr)] string path, out nint folder);

    [PreserveSig]
    int GetFolders(int flags, out nint folders);

    [PreserveSig]
    int CreateFolder([MarshalAs(UnmanagedType.BStr)] string subFolderName, WindowsTaskScheduler.NativeVariant sddl, out nint folder);

    [PreserveSig]
    int DeleteFolder([MarshalAs(UnmanagedType.BStr)] string subFolderName, int flags);

    [PreserveSig]
    int GetTask([MarshalAs(UnmanagedType.BStr)] string path, out nint task);

    [PreserveSig]
    int GetTasks(int flags, out nint tasks);

    [PreserveSig]
    int DeleteTask([MarshalAs(UnmanagedType.BStr)] string name, int flags);

    [PreserveSig]
    int RegisterTask(
        [MarshalAs(UnmanagedType.BStr)] string path,
        [MarshalAs(UnmanagedType.BStr)] string xmlText,
        int flags,
        WindowsTaskScheduler.NativeVariant userId,
        WindowsTaskScheduler.NativeVariant password,
        int logonType,
        WindowsTaskScheduler.NativeVariant sddl,
        out nint task);
}

[GeneratedComInterface]
[Guid("9c86f320-dee3-4dd1-b972-a303f26b061e")]
internal partial interface IRegisteredTaskNative : IDispatchNative
{
    [PreserveSig]
    int GetName([MarshalAs(UnmanagedType.BStr)] out string? name);

    [PreserveSig]
    int GetPath([MarshalAs(UnmanagedType.BStr)] out string? path);

    [PreserveSig]
    int GetState(out int state);

    [PreserveSig]
    int GetEnabled(out short enabled);

    [PreserveSig]
    int SetEnabled(short enabled);

    [PreserveSig]
    int Run(WindowsTaskScheduler.NativeVariant parameters, out nint runningTask);

    [PreserveSig]
    int RunEx(
        WindowsTaskScheduler.NativeVariant parameters,
        int flags,
        int sessionId,
        [MarshalAs(UnmanagedType.BStr)] string? user,
        out nint runningTask);

    [PreserveSig]
    int GetInstances(int flags, out nint runningTasks);

    [PreserveSig]
    int GetLastRunTime(out double lastRunTime);

    [PreserveSig]
    int GetLastTaskResult(out int lastTaskResult);

    [PreserveSig]
    int GetNumberOfMissedRuns(out int numberOfMissedRuns);

    [PreserveSig]
    int GetNextRunTime(out double nextRunTime);

    [PreserveSig]
    int GetDefinition(out nint definition);

    [PreserveSig]
    int GetXml([MarshalAs(UnmanagedType.BStr)] out string? xml);
}
#endif
