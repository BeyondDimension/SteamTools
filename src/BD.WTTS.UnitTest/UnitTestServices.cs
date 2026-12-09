using Moq;

namespace BD.WTTS.UnitTest;

[SetUpFixture]
public sealed class UnitTestServices
{
    ServiceProvider services = null!;

    [OneTimeSetUp]
    public void RegisterFallbackServices()
    {
        services = new ServiceCollection()
            .AddLogging()
            .AddOptions()
            .AddSingleton(Mock.Of<IWindowManager>())
            .BuildServiceProvider();

        // Individual fixtures can still register their own services in the primary provider.
        Ioc.Fallback = (type, _) => services.GetService(type);
    }

    [OneTimeTearDown]
    public void ReleaseFallbackServices()
    {
        Ioc.Fallback = null;
        services.Dispose();
    }
}
