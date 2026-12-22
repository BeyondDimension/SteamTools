using AppResources = BD.WTTS.Client.Resources.Strings;

namespace BD.WTTS.Services;

public interface IPlatformSwitcher
{
    ValueTask<bool> SwapToAccount(IAccount? account, PlatformAccount platform);

    ValueTask<bool> ClearCurrentLoginUser(PlatformAccount platform);

    ValueTask<bool> KillPlatformProcess(PlatformAccount platform);

    bool RunPlatformProcess(PlatformAccount platform, bool isAdmin);

    ValueTask NewUserLogin(PlatformAccount platform);

    ValueTask<bool> CurrnetUserAdd(string name, PlatformAccount platform);

    string GetCurrentAccountId(PlatformAccount platform);

    void ChangeUserRemark(IAccount account)
    {
        if (!string.IsNullOrEmpty(account.AccountId))
            GameAccountSettings.AccountRemarks.Add($"{account.PlatformName}-{account.AccountId}", account.AliasName);
        else
            Toast.Show(ToastIcon.Error, AppResources.Error_AccountIdIsEmpty);
    }

    bool SetPlatformPath(PlatformAccount platform);

    Task<bool> DeleteAccountInfo(IAccount account, PlatformAccount platform);

    Task<IEnumerable<IAccount>?> GetUsers(PlatformAccount platform, Action? refreshUsers = null);

    public void CreateSystemProtocol(string targetPath)
    {
#if WINDOWS
        BD.WTTS.Services.Implementation.WindowsPlatformServiceImpl.RegisterCustomUrlSchemeProtocol(targetPath);
#endif
    }

    public async Task<bool> CreateLoginShortcut(
        string pathLink,
        string targetPath,
        string? arguments,
        string? description,
        string? hotkey,
        string? iconLocation,
        string? workingDirectory,
        CancellationToken cancellationToken = default)
    {
#if WINDOWS
        try
        {
            BD.WTTS.Services.Implementation.WindowsPlatformServiceImpl.CreateShortcut(pathLink, targetPath, arguments, description, hotkey, iconLocation, workingDirectory);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            var s = await IPlatformService.IPCRoot.Instance;
            s.CreateShortcut(pathLink, targetPath, arguments, description, hotkey, iconLocation, workingDirectory);
            return true;
        }
#else
        await Task.CompletedTask;
        return false;
#endif
    }
}
