#if WINDOWS
using Microsoft.Win32.SafeHandles;

// ReSharper disable once CheckNamespace
namespace BD.WTTS.Services.Implementation;

partial class WindowsPlatformServiceImpl
{
    const string Themes_Personalize = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    const string AppsUseLightTheme = "AppsUseLightTheme";

    internal static bool? DecodeAppTheme(object? value) => value switch
    {
        1 or "1" => true,
        0 or "0" => false,
        _ => null,
    };

    public bool? IsLightOrDarkTheme
    {
        get
        {
            if (!OperatingSystem2.IsWindows10AtLeast()) return null;
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(Themes_Personalize);
                return DecodeAppTheme(key?.GetValue(AppsUseLightTheme));
            }
            catch (Exception e) when (IsRegistryError(e))
            {
                return null;
            }
        }
    }

    static bool IsRegistryError(Exception e) =>
        e is IOException or UnauthorizedAccessException or System.Security.SecurityException;

    ThemeWatcher? isLightOrDarkThemeWatch;

    public void SetLightOrDarkThemeFollowingSystem(bool enable)
    {
        if (!enable)
        {
            Interlocked.Exchange(ref isLightOrDarkThemeWatch, null)?.Dispose();
            return;
        }

        if (disposedValue || isLightOrDarkThemeWatch != null ||
            !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18282)) return;

        try
        {
            var key = Registry.CurrentUser.OpenSubKey(Themes_Personalize);
            if (key == null) return;
            var watcher = new ThemeWatcher(key);
            try
            {
                if (watcher.Start() && Interlocked.CompareExchange(ref isLightOrDarkThemeWatch, watcher, null) == null)
                    return;
            }
            catch
            {
                watcher.Dispose();
                throw;
            }
            watcher.Dispose();
        }
        catch (Exception e) when (IsRegistryError(e))
        {
            // A restricted account can still use fixed themes.
        }
    }

    sealed partial class ThemeWatcher(RegistryKey key) : IDisposable
    {
        const uint ChangeLastSet = 0x4, ThreadAgnostic = 0x10000000;
        readonly AutoResetEvent signal = new(false);
        readonly object gate = new();
        RegisteredWaitHandle? wait;
        bool? previous;

        [LibraryImport("advapi32.dll")]
        private static partial int RegNotifyChangeKeyValue(SafeRegistryHandle key, int subtree,
            uint filter, SafeWaitHandle changed, int asynchronous);

        bool Arm() => RegNotifyChangeKeyValue(key.Handle, 0, ChangeLastSet | ThreadAgnostic, signal.SafeWaitHandle, 1) == 0;

        internal bool Start()
        {
            lock (gate)
            {
                if (!Arm()) return false;
                previous = DecodeAppTheme(key.GetValue(AppsUseLightTheme));
                wait = ThreadPool.RegisterWaitForSingleObject(signal, OnChange, null, Timeout.Infinite, false);
                return true;
            }
        }

        void OnChange(object? state, bool timedOut)
        {
            lock (gate)
            {
                if (wait == null) return;
                try
                {
                    // Notifications are one-shot. Re-arm before reading so a second
                    // change is not lost. Other values in Personalize also signal.
                    if (Arm())
                    {
                        var light = DecodeAppTheme(key.GetValue(AppsUseLightTheme));
                        if (previous == light) return;
                        previous = light;
                        if (light.HasValue) MainThread2.BeginInvokeOnMainThread(Apply);
                        return;
                    }
                }
                catch (Exception e) when (IsRegistryError(e))
                {
                }
                Dispose();
            }
        }

        void Apply()
        {
            bool? light;
            lock (gate)
            {
                if (wait == null) return;
                light = previous;
            }
            if (light.HasValue && IApplication.Instance is { Theme: AppTheme.FollowingSystem } app)
                app.SetThemeNotChangeValue(IApplication.GetAppThemeByIsLightOrDarkTheme(light.Value));
        }

        public void Dispose()
        {
            lock (gate)
            {
                wait?.Unregister(null);
                wait = null;
                key.Dispose();
                signal.Dispose();
            }
        }
    }
}
#endif
