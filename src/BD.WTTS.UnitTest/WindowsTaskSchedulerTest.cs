#if WINDOWS
using BD.WTTS.Helpers;
using BD.WTTS.Settings;
using BD.WTTS.Settings.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;
using System.Xml.Linq;

namespace BD.WTTS.UnitTest;

public sealed class WindowsTaskSchedulerTest
{
    const string SampleSid = "S-1-5-21-3623811015-3361044348-30300820-1013";
    const string SampleExe = @"C:\Program Files\Watt Toolkit\Steam++.exe";
    const string SampleWorkDir = @"C:\Program Files\Watt Toolkit";

    [Test]
    public void BuildBootAutoStartTaskXml_ProducesValidTaskXmlAndEscapesSpecialChars()
    {
        var xml = WindowsTaskScheduler.BuildBootAutoStartTaskXml(
            "Steam++ & Tools",
            @"PC\User&1",
            SampleSid,
            isPrivileged: true,
            @"C:\Apps\Watt & Toolkit\Steam++.exe",
            "-clt c -silence",
            @"C:\Apps\Watt & Toolkit");

        var doc = XDocument.Parse(xml);
        var ns = doc.Root!.Name.Namespace;

        Assert.Multiple(() =>
        {
            Assert.That(doc.Root.Element(ns + "RegistrationInfo")?.Element(ns + "Description")?.Value, Is.EqualTo("Steam++ & Tools"));
            Assert.That(doc.Root.Element(ns + "Triggers")?.Element(ns + "LogonTrigger")?.Element(ns + "UserId")?.Value, Is.EqualTo(@"PC\User&1"));
            Assert.That(doc.Root.Element(ns + "Principals")?.Element(ns + "Principal")?.Element(ns + "UserId")?.Value, Is.EqualTo(SampleSid));
            Assert.That(doc.Root.Element(ns + "Principals")?.Element(ns + "Principal")?.Element(ns + "RunLevel")?.Value, Is.EqualTo("HighestAvailable"));
            Assert.That(doc.Root.Element(ns + "Settings")?.Element(ns + "MultipleInstancesPolicy")?.Value, Is.EqualTo("IgnoreNew"));
            Assert.That(doc.Root.Element(ns + "Actions")?.Element(ns + "Exec")?.Element(ns + "Command")?.Value, Is.EqualTo(@"C:\Apps\Watt & Toolkit\Steam++.exe"));
            Assert.That(doc.Root.Element(ns + "Actions")?.Element(ns + "Exec")?.Element(ns + "Arguments")?.Value, Is.EqualTo("-clt c -silence"));
        });
    }

    [Test]
    public void BuildSkipUacTaskXml_ValidatesAgainstMatchingExecutableAndUser()
    {
        var xml = WindowsTaskScheduler.BuildSkipUacTaskXml(
            "Steam++ Skip UAC Elevation",
            SampleSid,
            SampleExe,
            SampleWorkDir);

        var doc = XDocument.Parse(xml);
        var ns = doc.Root!.Name.Namespace;

        Assert.Multiple(() =>
        {
            Assert.That(doc.Root.Element(ns + "Triggers")?.Elements(), Is.Empty);
            Assert.That(doc.Root.Element(ns + "Settings")?.Element(ns + "MultipleInstancesPolicy")?.Value, Is.EqualTo("Parallel"));
            Assert.That(doc.Root.Element(ns + "Settings")?.Element(ns + "AllowStartOnDemand")?.Value, Is.EqualTo("true"));
            Assert.That(doc.Root.Element(ns + "Actions")?.Element(ns + "Exec")?.Element(ns + "Arguments")?.Value, Is.EqualTo("$(Arg0)"));
            Assert.That(WindowsTaskScheduler.ValidateSkipUacTaskXml(xml, SampleExe, SampleSid), Is.True);
            Assert.That(WindowsTaskScheduler.ValidateSkipUacTaskXml(xml, SampleExe.ToLowerInvariant(), SampleSid.ToLowerInvariant()), Is.True);
        });
    }

    [Test]
    public void ValidateSkipUacTaskXml_RejectsMismatchedOrWeakenedDefinitions()
    {
        var validXml = WindowsTaskScheduler.BuildSkipUacTaskXml("Steam++ Skip UAC", SampleSid, SampleExe, SampleWorkDir);

        Assert.Multiple(() =>
        {
            Assert.That(WindowsTaskScheduler.ValidateSkipUacTaskXml(validXml, @"D:\Portable\Steam++.exe", SampleSid), Is.False);
            Assert.That(WindowsTaskScheduler.ValidateSkipUacTaskXml(validXml, SampleExe, "S-1-5-21-1-2-3-500"), Is.False);
            Assert.That(WindowsTaskScheduler.ValidateSkipUacTaskXml(validXml.Replace("<Enabled>true</Enabled>", "<Enabled>false</Enabled>"), SampleExe, SampleSid), Is.False);
            Assert.That(WindowsTaskScheduler.ValidateSkipUacTaskXml(validXml.Replace("HighestAvailable", "LeastPrivilege"), SampleExe, SampleSid), Is.False);
            Assert.That(WindowsTaskScheduler.ValidateSkipUacTaskXml(validXml.Replace("InteractiveToken", "S4U"), SampleExe, SampleSid), Is.False);
            Assert.That(WindowsTaskScheduler.ValidateSkipUacTaskXml(validXml.Replace("$(Arg0)", "-clt c"), SampleExe, SampleSid), Is.False);
            Assert.That(WindowsTaskScheduler.ValidateSkipUacTaskXml("<not-valid-xml", SampleExe, SampleSid), Is.False);
        });
    }

    [Test]
    public void BuildSkipUacSddl_AcceptsValidSidAndRejectsUnsafeInput()
    {
        Assert.Multiple(() =>
        {
            Assert.That(
                WindowsTaskScheduler.BuildSkipUacSddl(SampleSid),
                Is.EqualTo($"D:(A;;FA;;;SY)(A;;FA;;;BA)(A;;GRGX;;;{SampleSid})"));
            Assert.That(WindowsTaskScheduler.BuildSkipUacSddl(null), Is.Null);
            Assert.That(WindowsTaskScheduler.BuildSkipUacSddl(@"PC\User"), Is.Null);
            Assert.That(WindowsTaskScheduler.BuildSkipUacSddl($"{SampleSid})(A;;FA;;;WD"), Is.Null);
        });
    }

    [Test]
    public void SkipUacArgumentFormattingAndStripping_RoundTripsCleanlyAndPreventsLoop()
    {
        var emptyFormatted = WindowsTaskScheduler.FormatSkipUacArguments(Array.Empty<string>());
        Assert.That(emptyFormatted, Is.EqualTo(WindowsTaskScheduler.SkipUacGuardArg));

        var formatted = WindowsTaskScheduler.FormatSkipUacArguments(["-clt", "steam", "-account", "my \"user\" name\\"]);
        Assert.That(formatted, Is.EqualTo($"{WindowsTaskScheduler.SkipUacGuardArg} -clt steam -account \"my \\\"user\\\" name\\\\\""));

        var stripped = WindowsTaskScheduler.StripSkipUacInternalArgs(
            [WindowsTaskScheduler.SkipUacGuardArg, "-clt", "c", "-silence", WindowsTaskScheduler.TaskArg0Placeholder],
            out var launchedBySkipUac);
        Assert.Multiple(() =>
        {
            Assert.That(launchedBySkipUac, Is.True);
            Assert.That(stripped, Is.EqualTo(new[] { "-clt", "c", "-silence" }));
        });

        var untouched = WindowsTaskScheduler.StripSkipUacInternalArgs(["-clt", "proxy", "-on"], out var launchedNormal);
        Assert.Multiple(() =>
        {
            Assert.That(launchedNormal, Is.False);
            Assert.That(untouched, Is.EqualTo(new[] { "-clt", "proxy", "-on" }));
        });
    }

    [Test]
    public void RequiresWindowsSelfElevation_ClassifiesCommandsAndMessages()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Startup.RequiresWindowsSelfElevation(true, false, ["main"], null, out var mainMsg), Is.True);
            Assert.That(mainMsg, Is.EqualTo("show"));

            Assert.That(Startup.RequiresWindowsSelfElevation(true, false, ["main"], "spp://login/token123", out var loginMsg), Is.True);
            Assert.That(loginMsg, Is.EqualTo("spp://login/token123"));

            Assert.That(Startup.RequiresWindowsSelfElevation(false, true, ["c", "-silence"], null, out var commonMsg), Is.True);
            Assert.That(commonMsg, Is.EqualTo("show"));

            Assert.That(Startup.RequiresWindowsSelfElevation(false, true, ["devtools"], null, out var devtoolsMsg), Is.True);
            Assert.That(devtoolsMsg, Is.EqualTo("show"));

            Assert.That(Startup.RequiresWindowsSelfElevation(false, true, ["proxy", "-on"], null, out var proxyOnMsg), Is.True);
            Assert.That(proxyOnMsg, Is.EqualTo("proxy On"));

            Assert.That(Startup.RequiresWindowsSelfElevation(false, true, ["proxy"], null, out var proxyToggleMsg), Is.True);
            Assert.That(proxyToggleMsg, Is.EqualTo("proxy Toggle"));

            Assert.That(Startup.RequiresWindowsSelfElevation(false, true, ["shutdown"], null, out var shutdownMsg), Is.False);
            Assert.That(shutdownMsg, Is.Null);

            Assert.That(Startup.RequiresWindowsSelfElevation(false, true, ["app", "-id", "730"], null, out _), Is.False);
            Assert.That(Startup.RequiresWindowsSelfElevation(false, true, ["show", "-cert"], null, out _), Is.False);
            Assert.That(Startup.RequiresWindowsSelfElevation(false, true, ["sudo", "-n", "pipe", "-p", "1"], null, out _), Is.False);
            Assert.That(Startup.RequiresWindowsSelfElevation(false, true, ["steam", "-account", "foo"], null, out _), Is.False);
        });
    }

    [Test]
    public void GeneralSettings_SkipUacPrompt_DefaultsFalseAndPersists()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "GeneralSettings.json");
            var model = new GeneralSettings_();
            Assert.That(model.SkipUacPrompt, Is.False);

            model.SkipUacPrompt = true;
            SettingsFile<GeneralSettings_>.Save(path, model, skipComparison: true);
            var loaded = SettingsFile<GeneralSettings_>.Load(path, out var invalid);
            Assert.Multiple(() =>
            {
                Assert.That(invalid, Is.False);
                Assert.That(loaded.SkipUacPrompt, Is.True);
            });
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Test]
    [Platform("Win")]
    public void TaskSchedulerCom_NonExistentTaskQueryReturnsFalseWithoutThrowing()
    {
        var randomTaskName = $"Steam++_UnitTest_Missing_{Guid.NewGuid():N}";
        var found = WindowsTaskScheduler.TryGetTaskXml(randomTaskName, out var xml, out var enabled);
        Assert.Multiple(() =>
        {
            Assert.That(found, Is.False);
            Assert.That(xml, Is.Null);
            Assert.That(enabled, Is.False);
        });
    }

    [Test]
    [Platform("Win")]
    public void IpcProcessImagePath_QueryLimitedInformationResolvesCurrentExecutable()
    {
        using var current = Process.GetCurrentProcess();
        var path = IPCSubProcessServiceImpl.TryGetProcessImagePath(current);
        var limitedPath = IPCSubProcessServiceImpl.TryQueryWindowsProcessImagePath(current.Id);
        Assert.Multiple(() =>
        {
            Assert.That(path, Is.Not.Null.And.Not.Empty);
            Assert.That(limitedPath, Is.Not.Null.And.Not.Empty);
            Assert.That(Path.GetFullPath(limitedPath!), Is.EqualTo(Path.GetFullPath(Environment.ProcessPath!)).IgnoreCase);
            Assert.That(IPCSubProcessServiceImpl.CheckBePid(current.Id), Is.True);
        });
    }

    [Test]
    public void IpcRoot_StartsLazilyOnFirstAccessAndRestartsAfterReset()
    {
        IPlatformService.IPCRoot.ResetForTests();
        try
        {
            var starts = 0;
            IPlatformService.IPCRoot.SetStarter(() => starts++);

            Assert.Multiple(() =>
            {
                Assert.That(starts, Is.EqualTo(0));
                Assert.That(IPlatformService.IPCRoot.IsCompleted, Is.False);
                Assert.That(IPlatformService.IPCRoot.TryGetCompleted(out var service), Is.False);
                Assert.That(service, Is.Null);
                Assert.That(starts, Is.EqualTo(0));
            });

            _ = IPlatformService.IPCRoot.Instance;
            _ = IPlatformService.IPCRoot.Instance;
            Assert.That(starts, Is.EqualTo(1));

            IPlatformService.IPCRoot.FailInitialization(new InvalidOperationException("canceled"));
            Assert.Multiple(() =>
            {
                Assert.That(IPlatformService.IPCRoot.IsCompleted, Is.True);
                Assert.That(IPlatformService.IPCRoot.IsFaultedOrCanceled, Is.True);
                Assert.That(IPlatformService.IPCRoot.TryGetCompleted(out _), Is.False);
                Assert.That(IPlatformService.IPCRoot.ResetIfFailed(), Is.True);
            });

            // Reset clears the failure without eagerly spawning until the next demand.
            Assert.That(starts, Is.EqualTo(1));
            _ = IPlatformService.IPCRoot.Instance;
            Assert.That(starts, Is.EqualTo(2));
        }
        finally
        {
            IPlatformService.IPCRoot.ResetForTests();
        }
    }

    [Test]
    [Platform("Win")]
    public void SingleInstanceMutex_AcquiresImmediatelyAndDetectsExistingHolder()
    {
        var mutexName = Startup.SingleInstancePipeline.GetMutexName($"unittest_{Guid.NewGuid():N}");
        Mutex? first = null;
        Mutex? second = null;
        try
        {
            Assert.That(Startup.SingleInstancePipeline.IsMainInstanceMutexHeld(mutexName), Is.False);

            var sw = Stopwatch.StartNew();
            var acquiredFirst = Startup.SingleInstancePipeline.TryAcquireMainInstanceMutex(out first, mutexName);
            sw.Stop();

            Assert.Multiple(() =>
            {
                Assert.That(acquiredFirst, Is.True);
                Assert.That(first, Is.Not.Null);
                Assert.That(sw.ElapsedMilliseconds, Is.LessThan(500));
                Assert.That(Startup.SingleInstancePipeline.IsMainInstanceMutexHeld(mutexName), Is.True);
            });

            var acquiredSecond = Startup.SingleInstancePipeline.TryAcquireMainInstanceMutex(out second, mutexName);
            Assert.Multiple(() =>
            {
                Assert.That(acquiredSecond, Is.False);
                Assert.That(second, Is.Null);
            });

            first!.Dispose();
            first = null;

            Assert.That(Startup.SingleInstancePipeline.IsMainInstanceMutexHeld(mutexName), Is.False);
            Assert.That(Startup.SingleInstancePipeline.TryAcquireMainInstanceMutex(out second, mutexName), Is.True);
        }
        finally
        {
            first?.Dispose();
            second?.Dispose();
        }
    }

    [Test]
    [Platform("Win")]
    public async Task IpcMainProcessService_DisposeTerminatesTrackedSubProcessAndIgnoresLateRegistration()
    {
        var ipc = new IPCMainProcessServiceImpl(NullLoggerFactory.Instance);
        Process? child = null;
        try
        {
            child = ipc.AddDaemonWithStartSubProcess("UnitTestDummy", _ => Process.Start(new ProcessStartInfo
            {
                FileName = "ping.exe",
                Arguments = "-n 30 127.0.0.1",
                UseShellExecute = false,
                CreateNoWindow = true,
            }));

            Assert.That(child, Is.Not.Null);
            var childPid = child!.Id;

            await ipc.DisposeAsync();

            using var check = TryGetProcess(childPid);
            if (check != null)
            {
                Assert.That(check.WaitForExit(3000), Is.True, "Tracked subprocess should be terminated on IPC dispose.");
            }

            var lateInvoked = false;
            var late = ipc.AddDaemonWithStartSubProcess("UnitTestLate", _ =>
            {
                lateInvoked = true;
                return null;
            });

            Assert.Multiple(() =>
            {
                Assert.That(late, Is.Null);
                Assert.That(lateInvoked, Is.False);
            });
        }
        finally
        {
            try
            {
                if (child != null && !child.HasExited)
                    child.Kill(entireProcessTree: true);
            }
            catch
            {
            }
            child?.Dispose();
        }

        static Process? TryGetProcess(int pid)
        {
            try
            {
                return Process.GetProcessById(pid);
            }
            catch (ArgumentException)
            {
                return null;
            }
        }
    }

    sealed class StoppedSyncContext : SynchronizationContext
    {
        public int PostCount;
        public override void Post(SendOrPostCallback d, object? state) => Interlocked.Increment(ref PostCount);
    }

    [Test]
    public void RestoringSyncContext_PreventsDeadlockDuringPostUiAsyncTeardown()
    {
        var previous = SynchronizationContext.Current;
        var stopped = new StoppedSyncContext();
        try
        {
            // Simulate Avalonia leaving its SynchronizationContext installed after MainLoop exits.
            SynchronizationContext.SetSynchronizationContext(stopped);
            SynchronizationContext.SetSynchronizationContext(previous);

            var task = RunAsyncTeardownAsync();
            Assert.Multiple(() =>
            {
                Assert.That(task.Wait(TimeSpan.FromSeconds(3)), Is.True);
                Assert.That(Volatile.Read(ref stopped.PostCount), Is.EqualTo(0));
            });
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        static async Task RunAsyncTeardownAsync()
        {
            await Task.Delay(20);
        }
    }
}
#endif
