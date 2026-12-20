#if WINDOWS
using System.Security.AccessControl;
#endif

// ReSharper disable once CheckNamespace
namespace BD.WTTS;

partial class Startup // 本应用程序单例管道
{
    SingleInstancePipeline? singleInstancePipeline;

    bool InitSingleInstancePipeline(Func<string>? sendMessage = null)
    {
        var isInitSingleInstancePipelineReset = false;
    initSingleInstancePipeline: singleInstancePipeline = new(OnMessageReceived);
        if (!singleInstancePipeline.IsFirstSelfApp)
        {
            if (SingleInstancePipeline.SendMessage(sendMessage?.Invoke() ?? (IsMainProcess ? key_show : "")))
            {
                return false;
            }
            else
            {
                if (!isInitSingleInstancePipelineReset &&
                    SingleInstancePipeline.TryKillCurrentAllProcess())
                {
                    isInitSingleInstancePipelineReset = true;
                    singleInstancePipeline.Dispose();
                    goto initSingleInstancePipeline;
                }
                else
                {
                    return false;
                }
            }
        }
        return true;
    }

    /// <summary>
    /// 本应用程序单例管道
    /// </summary>
    internal sealed class SingleInstancePipeline : IDisposable
    {
        /// <summary>
        /// 是否是第一个启动的本应用程序
        /// </summary>
        public bool IsFirstSelfApp { get; }

#if WINDOWS
        Mutex? instanceMutex;
#endif

        public SingleInstancePipeline(Action<string> messageReceived)
        {
#if WINDOWS
            IsFirstSelfApp = TryAcquireMainInstanceMutex(out instanceMutex);
#else
            IsFirstSelfApp = GetIsFirstSelfApp();
#endif
            if (IsFirstSelfApp)
            {
                cts = new CancellationTokenSource();
                _ = RunSingleInstancePipeServerAsync(messageReceived, cts.Token);
            }
        }

#if WINDOWS
        internal static string GetMutexName(string? pipeName = null)
            => @"Local\BD_WTTS_SI_" + (pipeName ?? GetPipeName());

        internal static bool TryAcquireMainInstanceMutex(out Mutex? mutex, string? mutexName = null)
        {
            var name = mutexName ?? GetMutexName();
            try
            {
                bool createdNew;
                if (WindowsPlatformServiceImpl.IsPrivilegedProcess)
                {
                    var sid = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null);
                    var security = new MutexSecurity();
                    security.AddAccessRule(new MutexAccessRule(
                        sid,
                        MutexRights.Synchronize | MutexRights.Modify,
                        AccessControlType.Allow));
                    mutex = MutexAcl.Create(initiallyOwned: false, name, out createdNew, security);
                }
                else
                {
                    mutex = new Mutex(initiallyOwned: false, name, out createdNew);
                }

                if (createdNew)
                    return true;

                mutex.Dispose();
                mutex = null;
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                // 高权限主进程已持有该互斥量
                mutex = null;
                return false;
            }
        }

        internal static bool IsMainInstanceMutexHeld(string? mutexName = null)
        {
            var name = mutexName ?? GetMutexName();
            try
            {
                if (Mutex.TryOpenExisting(name, out var existing))
                {
                    existing.Dispose();
                    return true;
                }
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return true;
            }
            catch
            {
                return false;
            }
        }
#endif

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static bool GetIsFirstSelfApp()
        {
            var query = GetCurrentAllProcess();
            var result = query.Any();
            return !result;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static IEnumerable<Process> GetCurrentAllProcess()
        {
            var current = Process.GetCurrentProcess();
#if DEBUG
            if (string.Equals("dotnet", Path.GetFileNameWithoutExtension(current.MainModule?.FileName), StringComparison.OrdinalIgnoreCase))
            {
                return Array.Empty<Process>();
            }
#endif
            var currentMainModule = current.TryGetMainModule();
            bool IsThisProgram(Process p, ProcessModule? pMainModule)
            {
                if (currentMainModule != null)
                {
                    if (pMainModule != null)
                    {
                        return pMainModule.FileName == currentMainModule.FileName &&
                            pMainModule.ModuleName == currentMainModule.ModuleName;
                    }
                    else
                    {
#if WINDOWS
                        var path = Interop.Kernel32.QueryFullProcessImageName(p);
                        return path == currentMainModule.FileName;
#else
                        return false;
#endif
                    }
                }
                return true;
            }
            var query = from p in Process.GetProcessesByName(current.ProcessName)
                        let pMainModule = p.TryGetMainModule()
                        where p.Id != current.Id &&
                            p.ProcessName == current.ProcessName && IsThisProgram(p, pMainModule)
                        select p;
            return query;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryKillCurrentAllProcess()
        {
            foreach (var p in GetCurrentAllProcess())
            {
                try
                {
#if NETSTANDARD
                    p.Kill();
#else
                    p.Kill(true);
#endif
                    p.WaitForExit(TimeSpan.FromSeconds(15));
                }
                catch
                {
                }
            }
            return GetIsFirstSelfApp();
        }

        #region Pipes

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static string GetPipeName()
        {
            var processPath = Environment.ProcessPath ?? string.Empty;
            return AssemblyInfo.APPLICATION_ID + "_v" + AssemblyInfo.InformationalVersion + "_" + Hashs.String.Crc32(processPath);
        }

        CancellationTokenSource? cts;

        static async Task RunSingleInstancePipeServerAsync(Action<string> messageReceived, CancellationToken cancellationToken)
        {
            var name = GetPipeName();

            NamedPipeServerStream GetNamedPipeServerStream()
            {
                const PipeDirection direction = PipeDirection.In;
                const int maxNumberOfServerInstances = 5;
                const PipeTransmissionMode transmissionMode = PipeTransmissionMode.Byte;
                const PipeOptions options = PipeOptions.Asynchronous;
                const int inBufferSize = 0;
                const int outBufferSize = 0;
#if WINDOWS
                if (WindowsPlatformServiceImpl.IsPrivilegedProcess)
                {
                    // https://github.com/dotnet-campus/dotnetCampus.Ipc/blob/2.0.0-alpha403/src/dotnetCampus.Ipc/Internals/IpcPipeServerMessageProvider.cs#L99
                    SecurityIdentifier securityIdentifier = new(WellKnownSidType.AuthenticatedUserSid, null);
                    PipeSecurity pipeSecurity = new();
                    pipeSecurity.AddAccessRule(new PipeAccessRule(securityIdentifier,
                        PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance,
                        AccessControlType.Allow));

                    var result = NamedPipeServerStreamAcl.Create(name, direction, maxNumberOfServerInstances, transmissionMode, options, inBufferSize, outBufferSize, pipeSecurity);
                    return result;
                }
#endif
                return new NamedPipeServerStream(name, direction, maxNumberOfServerInstances, transmissionMode, options);
            }

            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    using var pipeServer = GetNamedPipeServerStream();
                    await pipeServer.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                    using var sr = new StreamReader(pipeServer);
                    try
                    {
                        var line = await sr.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                        if (line != null && !cancellationToken.IsCancellationRequested)
                            messageReceived(line);
                    }
                    catch (IOException)
                    {
                        // The sender disconnected before completing the request.
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    GlobalExceptionHandler.Handler(ex, nameof(RunSingleInstancePipeServerAsync));
                    return;
                }
            }
        }

        /// <summary>
        /// 若已有同路径主进程实例在运行，直接发送消息唤醒/控制它，无需再次提权或初始化进程。
        /// </summary>
        public static bool TryForwardToRunningInstance(string value)
        {
#if WINDOWS
            // 使用命名互斥量 O(1) 判断真实 UI 主进程是否存活，避免枚举进程表或误判正在退出的提权引导进程/-clt 子进程。
            if (!IsMainInstanceMutexHeld())
                return false;

            return SendMessage(value, timeoutMs: 1500);
#else
            if (GetIsFirstSelfApp())
                return false;

            return SendMessage(value);
#endif
        }

        /// <summary>
        /// 给主进程发送消息
        /// </summary>
        /// <param name="value"></param>
        /// <param name="timeoutMs"></param>
        public static bool SendMessage(string value, int timeoutMs = 2000)
        {
            var name = GetPipeName();
            try
            {
                using var pipeClient = new NamedPipeClientStream(".", name,
                    PipeDirection.Out, PipeOptions.None,
                    TokenImpersonationLevel.Impersonation);
                pipeClient.Connect(timeoutMs);
                using StreamWriter sw = new StreamWriter(pipeClient);
                sw.WriteLine(value);
                return true;
            }
            catch
            {
                return false;
            }
        }

        #endregion

        public void Dispose()
        {
            using var source = Interlocked.Exchange(ref cts, null);
            source?.Cancel();
#if WINDOWS
            var mutex = Interlocked.Exchange(ref instanceMutex, null);
            mutex?.Dispose();
#endif
        }
    }
}
