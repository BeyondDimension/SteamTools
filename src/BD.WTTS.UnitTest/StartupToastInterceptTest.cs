using BD.WTTS.Services.Implementation;
using Microsoft.Extensions.Logging;
using Moq;

namespace BD.WTTS.UnitTest;

public sealed class StartupToastInterceptTest
{
    [Test]
    public void RepeatedStartupNotificationsAreLoggedOnceUntilTheMessageChanges()
    {
        var logger = new Mock<ILogger<StartupToastIntercept>>();
        var intercept = new StartupToastIntercept(logger.Object);

        intercept.Log("Connection interrupted");
        intercept.Log("Connection interrupted");
        intercept.Log("Cache unavailable");
        intercept.Log("Connection interrupted");

        var logs = logger.Invocations.Where(x => x.Method.Name == nameof(ILogger.Log)).ToArray();
        Assert.That(logs.Select(x => x.Arguments[2].ToString()), Is.EqualTo(new[]
        {
            "Connection interrupted", "Cache unavailable", "Connection interrupted",
        }));
        Assert.That(logs.Select(x => x.Arguments[0]), Is.All.EqualTo(LogLevel.Warning));
    }
}
