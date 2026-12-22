#if WINDOWS
using System.Net.NetworkInformation;

// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

internal sealed class WindowsClientHttpPlatformHelperServiceImpl : ClientHttpPlatformHelperServiceImpl
{
    static readonly Lazy<string> mUserAgent = new(() =>
    {
        var v = Environment.OSVersion.Version;
        var value = $"Mozilla/5.0 (Windows NT {v.Major}.{v.Minor}{(Environment.Is64BitOperatingSystem ? "; Win64; x64" : null)}) AppleWebKit/" +
        AppleWebKitCompatVersion +
        " (KHTML, like Gecko) Chrome/" +
        ChromiumVersion +
        " Safari/" +
        AppleWebKitCompatVersion;
        return value;
    });

    long connectedUntil;

    protected override bool IsConnected
    {
        get
        {
            // Share a positive result across a burst of API calls. Never cache an offline result.
            var now = Environment.TickCount64;
            if (now < Volatile.Read(ref connectedUntil))
                return true;
            if (!CanSendToApi(Constants.Urls.ApiBaseUrl, NetworkInterface.GetAllNetworkInterfaces))
                return false;

            Volatile.Write(ref connectedUntil, now + 1000);
            return true;
        }
    }

    internal static bool CanSendToApi(string apiBaseUrl, Func<NetworkInterface[]> getAdapters)
    {
        if (apiBaseUrl == Constants.Urls.BaseUrl_API_Debug)
            return true;

        // Only rule out a remote request when every external adapter is definitely unavailable.
        // A VPN or a network without Windows Internet status can still reach the API.
        try
        {
            return getAdapters().Any(static adapter =>
                adapter.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                adapter.OperationalStatus switch
                {
                    OperationalStatus.Down or OperationalStatus.LowerLayerDown or OperationalStatus.NotPresent => false,
                    // Windows also enumerates unbound virtual interfaces when completely offline.
                    OperationalStatus.Unknown => adapter.Supports(NetworkInterfaceComponent.IPv4) ||
                                                 adapter.Supports(NetworkInterfaceComponent.IPv6),
                    _ => true,
                });
        }
        catch (NetworkInformationException)
        {
            return true;
        }
    }

    public override string UserAgent => mUserAgent.Value;
}
#endif
