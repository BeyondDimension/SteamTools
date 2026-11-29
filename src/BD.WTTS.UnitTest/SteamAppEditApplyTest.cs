using BD.WTTS.Client.Resources;
using BD.WTTS.UI.ViewModels;

namespace BD.WTTS.UnitTest;

[TestFixture]
public sealed class SteamAppEditApplyTest
{
    [Test]
    public async Task RunningSteamClosesBeforeApplyingAndRestartsAfterSuccess()
    {
        var steam = new SteamSession();

        await steam.Helper.ApplyAppInfoEditsAsync();

        Assert.That(steam.Calls, Is.EqualTo(new[]
        {
            $"Confirm: {Strings.L10nGames_ApplyRestartSteamConfirm}", "TryKillSteamProcess", "SaveAppInfosToSteam", "StartSteamWithParameter",
            $"Success: {Strings.L10nGames_SaveToSteamRestarting}",
        }));
    }

    [Test]
    public async Task CancelingApplyFromEditTabStopsAfterConfirmation()
    {
        var steam = new SteamSession { Confirmation = Task.FromResult(false) };

        await steam.Helper.ApplyAppInfoEditsAsync();

        Assert.That(steam.Calls, Is.EqualTo(new[] { $"Confirm: {Strings.L10nGames_ApplyRestartSteamConfirm}" }));
    }

    [TestCase(false, 0)]
    [TestCase(true, 20)]
    public async Task FailureToCloseSteamStopsBeforeApplying(bool killSucceeds, int expectedExitPolls)
    {
        var steam = new SteamSession { KillSucceeds = killSucceeds, PollsBeforeExit = int.MaxValue };

        await steam.Helper.ApplyAppInfoEditsAsync();

        Assert.That(steam.Calls, Is.EqualTo(new[]
        {
            $"Confirm: {Strings.L10nGames_ApplyRestartSteamConfirm}", "TryKillSteamProcess",
            $"Warning: {Strings.L10nGames_CloseSteamFailed}",
        }));
        Assert.That(steam.ExitPollDelays, Is.EqualTo(Enumerable.Repeat(150, expectedExitPolls)));
    }

    [Test]
    public async Task ApplyingWaitsForSteamToExitAfterTheKillSucceeds()
    {
        var steam = new SteamSession { PollsBeforeExit = 2 };

        await steam.Helper.ApplyAppInfoEditsAsync();

        Assert.That(steam.ExitPollDelays, Is.EqualTo(new[] { 150, 150 }));
        Assert.That(steam.Calls, Does.Contain("SaveAppInfosToSteam"));
        Assert.That(steam.Calls, Does.Not.Contain("SaveAppInfosToSteam (Steam running)"));
    }

    [Test]
    public async Task FailedWriteAfterClosingSteamShowsErrorWithoutRestarting()
    {
        var steam = new SteamSession { SaveSucceeds = false };

        await steam.Helper.ApplyAppInfoEditsAsync();

        Assert.That(steam.Calls, Is.EqualTo(new[]
        {
            $"Confirm: {Strings.L10nGames_ApplyRestartSteamConfirm}", "TryKillSteamProcess", "SaveAppInfosToSteam",
            $"Error: {Strings.SaveEditedAppInfo_SaveToSteamFailed}",
        }));
    }

    [Test]
    public async Task ClosedSteamAppliesImmediatelyAndStaysClosed()
    {
        var steam = new SteamSession { IsRunning = false };

        await steam.Helper.ApplyAppInfoEditsAsync();

        Assert.That(steam.Calls, Is.EqualTo(new[] { "SaveAppInfosToSteam", $"Success: {Strings.SaveEditedAppInfo_SaveToSteamSuccess}" }));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task FailedWriteWhileSteamWasClosedReportsWhetherItStartedDuringTheWrite(bool startsDuringSave)
    {
        var steam = new SteamSession { IsRunning = false, SaveSucceeds = false, StartsDuringSave = startsDuringSave };

        await steam.Helper.ApplyAppInfoEditsAsync();

        var message = startsDuringSave
            ? $"Warning: {Strings.L10nGames_ExitSteamBeforeApply}"
            : $"Error: {Strings.SaveEditedAppInfo_SaveToSteamFailed}";
        Assert.That(steam.Calls, Is.EqualTo(new[] { "SaveAppInfosToSteam", message }));
    }

    [Test]
    public async Task PendingConfirmationPreventsAnotherApplyAndAllowsRetry()
    {
        var confirmation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var steam = new SteamSession { Confirmation = confirmation.Task };
        var firstApply = steam.Helper.ApplyAppInfoEditsAsync();
        var secondApply = steam.Helper.ApplyAppInfoEditsAsync();

        confirmation.SetResult(false);
        await Task.WhenAll(firstApply, secondApply);

        Assert.That(steam.Calls, Is.EqualTo(new[] { $"Confirm: {Strings.L10nGames_ApplyRestartSteamConfirm}" }));
        steam.IsRunning = false;
        await steam.Helper.ApplyAppInfoEditsAsync();
        Assert.That(steam.Calls, Is.EqualTo(new[]
        {
            $"Confirm: {Strings.L10nGames_ApplyRestartSteamConfirm}", "SaveAppInfosToSteam",
            $"Success: {Strings.SaveEditedAppInfo_SaveToSteamSuccess}",
        }));
    }

    sealed class SteamSession
    {
        public List<string> Calls { get; } = [];
        public List<int> ExitPollDelays { get; } = [];
        public SteamAppEditApplyHelper Helper { get; }
        public bool IsRunning { get; set; } = true;
        public bool KillSucceeds { get; init; } = true;
        public bool SaveSucceeds { get; init; } = true;
        public bool StartsDuringSave { get; init; }
        public int PollsBeforeExit { get; set; }
        public Task<bool> Confirmation { get; init; } = Task.FromResult(true);

        public SteamSession() => Helper = new(
            () => IsRunning, TryKillSteamProcess, SaveAppInfosToSteam, () => Calls.Add("StartSteamWithParameter"),
            ConfirmAsync, (icon, message) => Calls.Add($"{icon}: {message}"), WaitForExitPollAsync);

        Task<bool> ConfirmAsync(string prompt)
        {
            Calls.Add($"Confirm: {Strings.L10nGames_ApplyRestartSteamConfirm}");
            return Confirmation;
        }

        ValueTask<bool> TryKillSteamProcess()
        {
            Calls.Add("TryKillSteamProcess");
            if (KillSucceeds && PollsBeforeExit == 0)
                IsRunning = false;
            return ValueTask.FromResult(KillSucceeds);
        }

        Task<bool> SaveAppInfosToSteam()
        {
            Calls.Add(IsRunning ? "SaveAppInfosToSteam (Steam running)" : "SaveAppInfosToSteam");
            if (StartsDuringSave)
                IsRunning = true;
            return Task.FromResult(SaveSucceeds);
        }

        Task WaitForExitPollAsync(int milliseconds)
        {
            ExitPollDelays.Add(milliseconds);
            if (--PollsBeforeExit == 0)
                IsRunning = false;
            return Task.CompletedTask;
        }
    }
}
