#if WINDOWS

using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;

// ReSharper disable once CheckNamespace
namespace BD.WTTS;

public sealed class DesktopBridgeHelper : DesktopBridge
{
    DesktopBridgeHelper() => throw new NotSupportedException();

    internal static bool Init(int min_os_build = 17763)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, min_os_build))
            return false;
        try
        {
            var pkgName = Package.Current.Id.Name;
            if (string.IsNullOrWhiteSpace(pkgName))
                return false;
        }
        catch
        {
            return false;
        }
        IsRunningAsUwp = true;
        return true;
    }
    internal static string? TryGetPackageFamilyName()
    {
        if (!IsRunningAsUwp)
            return null;
        try
        {
            var familyName = Package.Current.Id.FamilyName;
            return string.IsNullOrWhiteSpace(familyName) ? null : familyName;
        }
        catch
        {
            return null;
        }
    }

    public static string? TryGetAppExecutionAliasPath(string aliasFileName = "Steam++.exe")
    {
        if (!IsRunningAsUwp || string.IsNullOrWhiteSpace(aliasFileName))
            return null;

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
            return null;

        var windowsAppsDir = Path.Combine(localAppData, "Microsoft", "WindowsApps");
        var familyName = TryGetPackageFamilyName();
        if (!string.IsNullOrWhiteSpace(familyName))
        {
            var packageScopedAlias = Path.Combine(windowsAppsDir, familyName, aliasFileName);
            if (File.Exists(packageScopedAlias))
                return packageScopedAlias;
        }

        var sharedAlias = Path.Combine(windowsAppsDir, aliasFileName);
        if (File.Exists(sharedAlias))
            return sharedAlias;

        return null;
    }
}
#endif