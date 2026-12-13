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
    sealed class SingleInstancePipeline : IDisposable
    {
        /// <summary>
        /// 是否是第一个启动的本应用程序
        /// </summary>
        public bool IsFirstSelfApp { get; }

        public SingleInstancePipeline(Action<string> messageReceived)
        {
            IsFirstSelfApp = GetIsFirstSelfApp();
            if (IsFirstSelfApp)
            {
                cts = new CancellationTokenSource();
                _ = RunSingleInstancePipeServerAsync(messageReceived, cts.Token);
            }
        }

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
        /// 给主进程发送消息
        /// </summary>
        /// <param name="value"></param>
        public static bool SendMessage(string value)
        {
            var name = GetPipeName();
            try
            {
                using var pipeClient = new NamedPipeClientStream(".", name,
                    PipeDirection.Out, PipeOptions.None,
                    TokenImpersonationLevel.Impersonation);
                pipeClient.Connect(TimeSpan.FromSeconds(7.7D));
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
        }
    }
}
