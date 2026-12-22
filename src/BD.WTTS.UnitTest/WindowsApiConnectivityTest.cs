#if WINDOWS
using System.Net.NetworkInformation;
using BD.WTTS.Services.Implementation;
using Moq;

namespace BD.WTTS.UnitTest;

public sealed class WindowsApiConnectivityTest
{
    static NetworkInterface Adapter(NetworkInterfaceType type, OperationalStatus status,
        bool ipv4 = true, bool ipv6 = false)
    {
        var adapter = new Mock<NetworkInterface>();
        adapter.SetupGet(x => x.NetworkInterfaceType).Returns(type);
        adapter.SetupGet(x => x.OperationalStatus).Returns(status);
        adapter.Setup(x => x.Supports(NetworkInterfaceComponent.IPv4)).Returns(ipv4);
        adapter.Setup(x => x.Supports(NetworkInterfaceComponent.IPv6)).Returns(ipv6);
        return adapter.Object;
    }

    [Test]
    public void DisconnectedAdaptersDoNotTriggerRetriesAndReconnectIsVisibleImmediately()
    {
        var loopback = Adapter(NetworkInterfaceType.Loopback, OperationalStatus.Up);
        var offline = Adapter(NetworkInterfaceType.Wireless80211, OperationalStatus.Down);
        NetworkInterface[] adapters = [loopback, offline];
        bool CanSend() => WindowsClientHttpPlatformHelperServiceImpl.CanSendToApi(
            Constants.Urls.BaseUrl_API_Production, () => adapters);

        Assert.That(CanSend(), Is.False);
        adapters = [loopback, Adapter(NetworkInterfaceType.Wireless80211, OperationalStatus.Up)];
        Assert.That(CanSend(), Is.True);
    }

    [Test]
    public void UnboundWindowsInterfacesDoNotCountAsConnectivity()
    {
        var loopback = Adapter(NetworkInterfaceType.Loopback, OperationalStatus.Up);
        var ethernet = Adapter(NetworkInterfaceType.Ethernet, OperationalStatus.Unknown, ipv4: false);
        var tunnel = Adapter(NetworkInterfaceType.Tunnel, OperationalStatus.Unknown, ipv4: false);
        Assert.That(WindowsClientHttpPlatformHelperServiceImpl.CanSendToApi(
            Constants.Urls.BaseUrl_API_Production, () => [loopback, ethernet, tunnel]), Is.False);
        var ipv6 = Adapter(NetworkInterfaceType.Tunnel, OperationalStatus.Unknown, ipv4: false, ipv6: true);
        Assert.That(WindowsClientHttpPlatformHelperServiceImpl.CanSendToApi(
            Constants.Urls.BaseUrl_API_Production, () => [loopback, ethernet, tunnel, ipv6]), Is.True);
    }

    [TestCase(NetworkInterfaceType.Tunnel, OperationalStatus.Up)]
    [TestCase(NetworkInterfaceType.Ppp, OperationalStatus.Dormant)]
    [TestCase(NetworkInterfaceType.Ethernet, OperationalStatus.Unknown)]
    public void PotentiallyUsableInterfacesAllowRequests(NetworkInterfaceType type, OperationalStatus status)
    {
        Assert.That(WindowsClientHttpPlatformHelperServiceImpl.CanSendToApi(
            Constants.Urls.BaseUrl_API_Production, () => [Adapter(type, status)]), Is.True);
    }

    [Test]
    public void LocalDevelopmentAndFailedEnumerationAllowRequests()
    {
        Assert.That(WindowsClientHttpPlatformHelperServiceImpl.CanSendToApi(
            Constants.Urls.BaseUrl_API_Debug, () => []), Is.True);
        Assert.That(WindowsClientHttpPlatformHelperServiceImpl.CanSendToApi(
            Constants.Urls.BaseUrl_API_Production, () => throw new NetworkInformationException()), Is.True);
    }
}
#endif
