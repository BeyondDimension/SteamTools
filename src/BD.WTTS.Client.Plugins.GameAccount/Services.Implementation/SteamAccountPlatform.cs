namespace BD.WTTS.Services.Implementation;

/// <summary>Shares Steam account state between the tray and the account switcher page.</summary>
sealed class SteamAccountPlatform : IDisposable
{
    readonly IDisposable pathSubscription;

    internal PlatformAccount Platform { get; } = new(ThirdpartyPlatform.Steam)
    {
        FullName = "Steam",
        Icon = "Steam",
    };

    internal SteamAccountPlatform()
    {
        pathSubscription = SteamSettings.SteamProgramPath.Subscribe(_ =>
        {
            Platform.RaisePropertyChanged(nameof(Platform.ExePath));
            Platform.RaisePropertyChanged(nameof(Platform.ExeName));
            Platform.RaisePropertyChanged(nameof(Platform.FolderPath));
            Platform.LoadUsers();
        }, notifyOnInitialValue: false);
        Platform.LoadUsers();
    }

    public void Dispose() => pathSubscription.Dispose();
}
