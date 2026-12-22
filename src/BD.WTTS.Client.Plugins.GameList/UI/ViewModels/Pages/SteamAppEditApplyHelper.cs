using BD.Common;
using BD.Common.Enums;
using BD.SteamClient.Services;
using BD.WTTS.Client.Resources;

namespace BD.WTTS.UI.ViewModels;

internal sealed class SteamAppEditApplyHelper(
    Func<bool> isSteamRunning,
    Func<ValueTask<bool>> tryKillSteamProcess,
    Func<Task<bool>> saveAppInfosToSteam,
    Action startSteamWithParameter,
    Func<string, Task<bool>> confirmRestartAsync,
    Action<ToastIcon, string> showToast,
    Func<int, Task>? delayAsync = null)
{
    internal static SteamAppEditApplyHelper Shared { get; } = new(
        static () => ISteamService.Instance.IsRunningSteamProcess,
        static () => ISteamService.Instance.TryKillSteamProcess(),
        static () => ISteamService.Instance.SaveAppInfosToSteam(),
        static () => ISteamService.Instance.StartSteamWithParameter(),
        static async message => await MessageBox.ShowAsync(message, AssemblyInfo.Trademark, MessageBox.Button.OKCancel) == MessageBox.Result.OK,
        static (icon, message) => Toast.Show(icon, message));

    const int ExitPollIntervalMilliseconds = 150;
    const int MaxExitPollAttempts = 20;

    readonly Func<int, Task> waitForExitPollAsync = delayAsync ?? Task.Delay;
    int operationInProgress;

    internal Task ApplyAppInfoEditsAsync() => RunExclusivelyAsync(async () =>
    {
        var restartSteam = isSteamRunning();
        if (restartSteam)
        {
            if (!await confirmRestartAsync(Strings.L10nGames_ApplyRestartSteamConfirm))
                return;

            if (!await TryCloseSteamAsync())
                return;
        }

        if (!await saveAppInfosToSteam())
        {
            if (!restartSteam && isSteamRunning())
                showToast(ToastIcon.Warning, Strings.L10nGames_ExitSteamBeforeApply);
            else
                showToast(ToastIcon.Error, Strings.SaveEditedAppInfo_SaveToSteamFailed);
            return;
        }

        if (restartSteam)
        {
            startSteamWithParameter();
            showToast(ToastIcon.Success, Strings.L10nGames_SaveToSteamRestarting);
        }
        else
        {
            showToast(ToastIcon.Success, Strings.SaveEditedAppInfo_SaveToSteamSuccess);
        }
    });

    async Task<bool> TryCloseSteamAsync()
    {
        if (await tryKillSteamProcess())
        {
            for (var attempt = 0; attempt < MaxExitPollAttempts && isSteamRunning(); attempt++)
                await waitForExitPollAsync(ExitPollIntervalMilliseconds);

            if (!isSteamRunning())
                return true;
        }

        showToast(ToastIcon.Warning, Strings.L10nGames_CloseSteamFailed);
        return false;
    }

    async Task RunExclusivelyAsync(Func<Task> operation)
    {
        if (Interlocked.Exchange(ref operationInProgress, 1) != 0)
            return;

        try
        {
            await operation();
        }
        catch (Exception ex)
        {
            Log.Error(nameof(SteamAppEditApplyHelper), ex, "Unable to apply game edits or restart Steam.");
            showToast(ToastIcon.Error, Strings.SaveEditedAppInfo_SaveToSteamFailed);
        }
        finally
        {
            Interlocked.Exchange(ref operationInProgress, 0);
        }
    }
}
