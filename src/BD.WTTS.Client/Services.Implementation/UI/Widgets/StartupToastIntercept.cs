// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

public sealed class StartupToastIntercept : IToastIntercept
{
    readonly ILogger logger;
    string? lastMessage;

    public StartupToastIntercept(ILogger<StartupToastIntercept> logger)
    {
        this.logger = logger;
        if (!IApplication.IsDesktop())
        {
            IsStartuped = true;
        }
    }

    public bool IsStartuped { get; private set; }

    public void Log(string msg)
    {
        // Several independent requests can surface the same offline notification at startup.
        if (Interlocked.Exchange(ref lastMessage, msg) != msg)
            logger.LogWarning("{StartupMessage}", msg);
    }

    public bool OnShowExecuting(ToastIcon icon, string text, int? duration = null)
    {
        if (IsStartuped)
        {
            return false;
        }

        Log(text);
        return true;
    }

    public static void OnStartuped()
    {
        var startupToastIntercept = Ioc.Get_Nullable<StartupToastIntercept>();
        if (startupToastIntercept != null)
        {
            startupToastIntercept.IsStartuped = true;
            Interlocked.Exchange(ref startupToastIntercept.lastMessage, null);
        }
    }
}
