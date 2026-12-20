// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services;

/// <summary>
/// 由平台实现的服务
/// </summary>
public partial interface IPlatformService : IPCPlatformService
{
    /// <summary>
    /// 从 Ioc 容器中获取由平台实现的服务
    /// </summary>
    static IPlatformService Instance => Ioc.Get<IPlatformService>();

    protected const string TAG = "PlatformS";

    static class IPCRoot
    {
        internal const string moduleName = "Administrator";
        internal const string args_PipeName = "-n";
        internal const string args_ProcessId = "-p";
        internal const string CommandName = "sudo";

        // Completion comes from the IPC receive thread. Never run plugin startup
        // inline there: its continuation may make synchronous IPC calls itself.
        static readonly object syncRoot = new();
        static TaskCompletionSource<IPCPlatformService> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        static Action? starter;
        static bool startRequested;

        internal static void SetStarter(Action? startAction)
        {
            Action? toInvoke = null;
            lock (syncRoot)
            {
                starter = startAction;
                if (startAction != null && startRequested && !tcs.Task.IsCompleted)
                    toInvoke = startAction;
            }
            toInvoke?.Invoke();
        }

        /// <summary>
        /// 从 IPC 框架中获取由管理员权限子进程实现的远程服务（首次访问时按需惰性启动）
        /// </summary>
        public static Task<IPCPlatformService> Instance
        {
            get
            {
                Task<IPCPlatformService> task;
                Action? toInvoke = null;
                lock (syncRoot)
                {
                    task = tcs.Task;
                    if (!startRequested && !task.IsCompleted)
                    {
                        startRequested = true;
                        toInvoke = starter;
                    }
                }
                toInvoke?.Invoke();
                return task;
            }
        }

        internal static bool IsCompleted
        {
            get
            {
                lock (syncRoot)
                    return tcs.Task.IsCompleted;
            }
        }

        internal static bool TryGetCompleted([NotNullWhen(true)] out IPCPlatformService? service)
        {
            lock (syncRoot)
            {
                if (tcs.Task.IsCompletedSuccessfully)
                {
                    service = tcs.Task.Result;
                    return true;
                }
            }
            service = null;
            return false;
        }

        internal static bool IsFaultedOrCanceled
        {
            get
            {
                lock (syncRoot)
                    return tcs.Task.IsFaulted || tcs.Task.IsCanceled;
            }
        }

        internal static bool ResetIfFailed()
        {
            lock (syncRoot)
            {
                if (!tcs.Task.IsFaulted && !tcs.Task.IsCanceled)
                    return false;
                tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
                startRequested = false;
                return true;
            }
        }

        internal static void ResetForTests()
        {
            lock (syncRoot)
            {
                tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
                starter = null;
                startRequested = false;
            }
        }

        internal static void FailInitialization(Exception exception)
        {
            TaskCompletionSource<IPCPlatformService> current;
            lock (syncRoot)
                current = tcs;
            current.TrySetException(exception);
        }

        internal static async Task SetIPC(IPCMainProcessService ipc)
        {
            TaskCompletionSource<IPCPlatformService> current;
            lock (syncRoot)
                current = tcs;
            try
            {
                var iPCPlatformService = await ipc.GetServiceAsync<IPCPlatformService>(moduleName);
                /*T: */
                iPCPlatformService.ThrowIsNull();
#if DEBUG
                try
                {
                    string debugStringIPC = null!;
                    debugStringIPC = iPCPlatformService.GetDebugString();
                    debugStringIPC = $"Pid: {Environment.ProcessId}, Exe: {Environment.ProcessPath}, Asm: {Assembly.GetAssembly(typeof(IPlatformService))?.FullName}{Environment.NewLine}{debugStringIPC}";
                    Console.WriteLine($"DebugString/IPCPlatformService: {debugStringIPC}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine(ex);
                }
#endif
                current.TrySetResult(iPCPlatformService);
            }
            catch (Exception ex)
            {
                current.TrySetException(ex);
                throw;
            }
        }
    }
}
