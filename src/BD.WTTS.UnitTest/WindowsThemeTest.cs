#if WINDOWS
using BD.WTTS.Services.Implementation;

namespace BD.WTTS.UnitTest;

public sealed class WindowsThemeTest
{
    [TestCase(1, true)]
    [TestCase("1", true)]
    [TestCase(0, false)]
    [TestCase("0", false)]
    [TestCase(2, null)]
    [TestCase("", null)]
    [TestCase(null, null)]
    public void OnlyRecognizedWindowsAppModesOverrideTheTheme(object? value, bool? light) =>
        Assert.That(WindowsPlatformServiceImpl.DecodeAppTheme(value), Is.EqualTo(light));

    [Test]
    [System.Diagnostics.CodeAnalysis.RequiresUnreferencedCode("This test inspects the untrimmed client assembly.")]
    public void ClientCanFollowSystemThemeWithoutLoadingWmi()
    {
        var references = typeof(WindowsPlatformServiceImpl).Assembly.GetReferencedAssemblies();
        Assert.That(references.Select(x => x.Name), Does.Not.Contain("System.Management"));
    }
}
#endif
