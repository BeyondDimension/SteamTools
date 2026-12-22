using BD.WTTS.UI.Styling;

namespace BD.WTTS.UI;

partial class App
{
    const AppTheme _DefaultActualTheme = AppTheme.FollowingSystem;

    AppTheme IApplication.DefaultActualTheme => _DefaultActualTheme;

    AppTheme? mTheme;

    public AppTheme Theme
    {
        get => mTheme ?? _DefaultActualTheme;
        set
        {
            if (value == mTheme) return;
            if (value == AppTheme.FollowingSystem)
            {
                var platform = IPlatformService.Instance;
                // Subscribe before the first read, including startup in automatic mode.
                platform.SetLightOrDarkThemeFollowingSystem(true);
                if (platform.IsLightOrDarkTheme is bool light)
                    SetThemeNotChangeValue(IApplication.GetAppThemeByIsLightOrDarkTheme(light));
                else
                    RequestedThemeVariant = ThemeVariant.Default;
            }
            else
            {
                if (mTheme == AppTheme.FollowingSystem)
                    IPlatformService.Instance.SetLightOrDarkThemeFollowingSystem(false);
                // A fixed selection must stay fixed even when it matches today's OS mode.
                SetThemeNotChangeValue(value);
            }
            mTheme = value;
        }
    }

    public void SetThemeNotChangeValue(AppTheme value)
    {
        var mode = value switch
        {
            AppTheme.HighContrast => CustomTheme.HighContrastTheme,
            AppTheme.Light => ThemeVariant.Light,
            _ => ThemeVariant.Dark,
        };

        RequestedThemeVariant = mode;

    }

    public static void SetThemeAccent(string? colorHex)
    {
        if (colorHex == null)
        {
            return;
        }

        //var thm = Ioc.Get<FluentAvaloniaTheme>()!;

        var thm = App.Current?.Styles.OfType<FluentAvaloniaTheme>().FirstOrDefault();

        if (thm == null)
        {
            return;
        }

        if (Color.TryParse(colorHex, out var color))
        {
            thm.CustomAccentColor = color;
            thm.PreferUserAccentColor = false;
        }
        else if (colorHex.Equals(bool.TrueString, StringComparison.OrdinalIgnoreCase))
        {
            thm.CustomAccentColor = null;
            thm.PreferUserAccentColor = true;
        }

        //if (OperatingSystem.IsWindows())
        //{
        //    if (OperatingSystem.IsWindowsVersionAtLeast(6, 2))
        //        thm.PreferUserAccentColor = true;
        //    else
        //        thm.PreferUserAccentColor = false;
        //}
        //else
        //{
        //  thm.PreferUserAccentColor = true;
        //}
    }
}
