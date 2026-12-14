using BD.WTTS.Settings;
using BD.WTTS.Settings.Abstractions;
using Microsoft.Extensions.Options;

namespace BD.WTTS.UnitTest;

public sealed class SettingsReloadTest
{
    [Test]
    public async Task FirstExternalResetAfterLocalSaveIsDelivered()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "GeneralSettings.json");
            IOptionsMonitor<GeneralSettings_> monitor = new ISettings<GeneralSettings_>.OptionsMonitor(path);
            var original = monitor.CurrentValue;
            var first = new TaskCompletionSource<GeneralSettings_>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var subscription = monitor.OnChange((model, _) => first.TrySetResult(model));
            original.CustomWebProxyModePort = 43210;
            SettingsExtensions.TrySave_____(monitor, true);
            SettingsExtensions.TrySave_____(monitor);

            var temp = Path.Combine(directory.FullName, "external.json");
            await File.WriteAllTextAsync(temp, """{"GeneralSettings":{}}""");
            File.Move(temp, path, overwrite: true);
            var updated = await first.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.That(updated.CustomWebProxyModePort, Is.EqualTo(new GeneralSettings_().CustomWebProxyModePort));
            Assert.That(updated, Is.SameAs(monitor.CurrentValue));
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Test]
    public async Task ListenersReceiveOneSnapshotOfEachFileChange()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "GeneralSettings.json");
            IOptionsMonitor<GeneralSettings_> monitor = new ISettings<GeneralSettings_>.OptionsMonitor(path, new());
            var first = new TaskCompletionSource<GeneralSettings_>(TaskCreationOptions.RunContinuationsAsynchronously);
            var second = new TaskCompletionSource<GeneralSettings_>(TaskCreationOptions.RunContinuationsAsynchronously);
            var disposedNotifications = 0;
            using var left = monitor.OnChange((model, _) => first.TrySetResult(model));
            using var right = monitor.OnChange((model, _) => second.TrySetResult(model));
            var removed = monitor.OnChange((_, _) => Interlocked.Increment(ref disposedNotifications));
            removed!.Dispose();

            var temp = Path.Combine(directory.FullName, "new.json");
            await File.WriteAllTextAsync(temp, """{"GeneralSettings":{"CustomWebProxyModePort":43210}}""");
            File.Move(temp, path);
            var snapshots = await Task.WhenAll(first.Task, second.Task).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Multiple(() =>
            {
                Assert.That(snapshots[0].CustomWebProxyModePort, Is.EqualTo(43210));
                Assert.That(snapshots[1], Is.SameAs(snapshots[0]));
                Assert.That(disposedNotifications, Is.Zero);
            });
        }
        finally
        {
            directory.Delete(true);
        }
    }
}
