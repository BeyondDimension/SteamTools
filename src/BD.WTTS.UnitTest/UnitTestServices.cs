using Avalonia.Threading;
using BD.Common.Enums;
using Moq;

namespace BD.WTTS.UnitTest;

[SetUpFixture]
public sealed class UnitTestServices
{
    ServiceProvider services = null!;
    internal static BD.SteamClient.Services.ISteamService? ImageTestService { get; set; }

    [OneTimeSetUp]
    public void RegisterFallbackServices()
    {
        var collection = new ServiceCollection();
        collection.AddPinyin();
        services = collection
            .AddLogging()
            .AddOptions()
            .AddSingleton<IMainThreadPlatformService, HeadlessMainThread>()
            .AddSingleton(Mock.Of<IToast>())
            .AddSingleton(Mock.Of<IWindowManager>())
            .BuildServiceProvider();

        // Individual fixtures can still register their own services in the primary provider.
        Ioc.Fallback = (type, _) => type == typeof(BD.SteamClient.Services.ISteamService) && ImageTestService != null
            ? ImageTestService : services.GetService(type);
    }

    [OneTimeTearDown]
    public void ReleaseFallbackServices()
    {
        Ioc.Fallback = null;
        services.Dispose();
    }

    sealed class HeadlessMainThread : IMainThreadPlatformService
    {
        public bool PlatformIsMainThread => Dispatcher.UIThread.CheckAccess();

        public void PlatformBeginInvokeOnMainThread(Action action, ThreadingDispatcherPriority priority)
            => Dispatcher.UIThread.Post(action);
    }
}
