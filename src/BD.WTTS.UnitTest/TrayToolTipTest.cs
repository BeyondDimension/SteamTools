using System.Globalization;
using System.Reactive.Concurrency;
using System.Reactive.Subjects;
using System.Threading.Channels;
using BD.WTTS.Client.Resources;
using BD.WTTS.Models;
using BD.WTTS.UI;

namespace BD.WTTS.UnitTest;

[NonParallelizable]
public sealed class TrayToolTipTest
{
    const string Title = $"Watt Toolkit v{AssemblyInfo.Version}";
    const string Traffic = "↑ 1.2 MB/s · 45.6 MB\n↓ 8.4 MB/s · 312.5 MB";
    const string Active = $"{Title}\nNetwork routing: On\n{Traffic}";
    const string AwaitingTraffic = $"{Title}\nNetwork routing: On\n↑ —\n↓ —";
    const string Inactive = $"{Title}\nNetwork routing: Off";
    const string Unavailable = $"{Title}\nNetwork routing: Accelerator unavailable";
    static readonly TrayTrafficSample sample = new(47_815_066, 327_680_000, 1.2 * 1024 * 1024, 8.4 * 1024 * 1024);
    static readonly TimeSpan timeout = TimeSpan.FromSeconds(8);
    static readonly TimeSpan pollInterval = TimeSpan.FromMilliseconds(40);
    CultureInfo? previousResourceCulture;
    CultureInfo previousNumberCulture = null!;

    [SetUp]
    public void UseEnglishResources()
    {
        previousResourceCulture = Strings.Culture;
        previousNumberCulture = CultureInfo.CurrentCulture;
        Strings.Culture = CultureInfo.GetCultureInfo("en");
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
    }

    [TearDown]
    public void RestoreCulture()
    {
        Strings.Culture = previousResourceCulture;
        CultureInfo.CurrentCulture = previousNumberCulture;
    }

    [TestCase(TrayToggleState.Unavailable, "Accelerator unavailable")]
    [TestCase(TrayToggleState.Loading, "Waiting for the accelerator…")]
    [TestCase(TrayToggleState.Preparing, "Loading settings…")]
    [TestCase(TrayToggleState.Off, "Off")]
    [TestCase(TrayToggleState.Starting, "Starting acceleration…")]
    [TestCase(TrayToggleState.Stopping, "Stopping acceleration…")]
    public void InactiveStatesOmitTraffic(TrayToggleState state, string status)
        => Assert.That(TrayToolTipFormatter.Format(state, sample), Is.EqualTo($"{Title}\nNetwork routing: {status}"));

    [TestCase("en", "Network routing: On")]
    [TestCase("zh-Hans", "网络加速: 开")]
    public void ActiveToolTipUsesLocalizedStateAndCompleteTrafficRows(string culture, string status)
    {
        Strings.Culture = CultureInfo.GetCultureInfo(culture);
        var text = TrayToolTipFormatter.Format(TrayToggleState.On, sample);

        Assert.That(text, Is.EqualTo($"{Title}\n{status}\n{Traffic}"));
        Assert.That(text.Length, Is.LessThanOrEqualTo(127));
        TestContext.Out.WriteLine($"{culture} ({text.Length} UTF-16 code units)\n{text}");
    }

    [Test]
    public void ActiveWithoutSampleUsesPlaceholders()
        => Assert.That(TrayToolTipFormatter.Format(TrayToggleState.On, null), Is.EqualTo(AwaitingTraffic));

    [TestCase("3.4.0+ca1ffee", "3.4.0.0", "v3.4.0")]
    [TestCase(" V3.4.0-rc.1+ca1ffee ", "3.4.0.0", "v3.4.0-rc.1")]
    [TestCase("vv3.4.0", "3.4.0.0", "v3.4.0")]
    [TestCase("+ca1ffee", "v3.4.0.0+build", "v3.4.0.0")]
    [TestCase(null, "3.4.0.0", "v3.4.0.0")]
    public void VersionHasOnePrefixAndNoBuildMetadata(string? informationalVersion, string fileVersion, string expected)
        => Assert.That(TrayToolTipFormatter.NormalizeVersion(informationalVersion, fileVersion), Is.EqualTo(expected));

    [Test]
    public void WindowsLimitPreservesCompleteSurrogatePairs()
    {
        var fittingPair = new string('a', 125) + "🌐";
        var splitPair = new string('a', 126) + "🌐";

        Assert.That(TrayToolTipFormatter.LimitToWindowsLength(fittingPair), Is.EqualTo(fittingPair));
        Assert.That(TrayToolTipFormatter.LimitToWindowsLength(fittingPair + "a"), Is.EqualTo(fittingPair));
        Assert.That(TrayToolTipFormatter.LimitToWindowsLength(splitPair), Is.EqualTo(new string('a', 126)));
        Assert.That(TrayToolTipFormatter.LimitToWindowsLength(new string('a', 128)).Length, Is.EqualTo(127));
    }

    [Test]
    public void OversizedLocalizedLabelLeavesCompleteStatusAndTraffic()
    {
        var label = string.Concat(Enumerable.Repeat("网络🌐", 100));
        var text = TrayToolTipFormatter.Format(label, "开", TrayToggleState.On, sample);

        Assert.That(text, Is.EqualTo($"{Title}\n开\n{Traffic}"));
        Assert.That(text.Length, Is.LessThanOrEqualTo(127));
    }

    [Test]
    public void OversizedLocalizedStatusFallsBackToCompleteStateName()
    {
        var status = string.Concat(Enumerable.Repeat("开启🌐", 100));
        var text = TrayToolTipFormatter.Format("Network routing", status, TrayToggleState.On, sample);

        Assert.That(text, Is.EqualTo(Active));
        Assert.That(text.Length, Is.LessThanOrEqualTo(127));
    }

    [Test]
    public void OversizedRateUsesACompletePlaceholderPair()
    {
        var text = TrayToolTipFormatter.Format(TrayToggleState.On, sample with { UploadBytesPerSecond = double.MaxValue });

        Assert.That(text, Is.EqualTo(AwaitingTraffic));
    }

    [Test]
    public async Task PollingStopsWhenOffAndWhenDisposed()
    {
        var reads = 0;
        await using var tray = new ControllerHarness(() =>
        {
            Interlocked.Increment(ref reads);
            return sample;
        });

        Assert.That(await tray.NextToolTipAsync(), Is.EqualTo(Unavailable));
        await tray.ChangeStateAsync(TrayToggleState.Off);
        Assert.That(await tray.NextToolTipAsync(), Is.EqualTo(Inactive));
        await tray.WaitSeveralPollIntervalsAsync();
        Assert.That(Volatile.Read(ref reads), Is.Zero);

        await tray.ChangeStateAsync(TrayToggleState.On);
        Assert.That(await tray.NextToolTipAsync(), Is.EqualTo(AwaitingTraffic));
        Assert.That(await tray.NextToolTipAsync(), Is.EqualTo(Active));
        await tray.ChangeStateAsync(TrayToggleState.Off);
        Assert.That(await tray.NextToolTipAsync(), Is.EqualTo(Inactive));
        var stoppedAt = Volatile.Read(ref reads);
        await tray.WaitSeveralPollIntervalsAsync();
        Assert.That(Volatile.Read(ref reads), Is.EqualTo(stoppedAt));

        await tray.ChangeStateAsync(TrayToggleState.On);
        Assert.That(await tray.NextToolTipAsync(), Is.EqualTo(AwaitingTraffic));
        Assert.That(await tray.NextToolTipAsync(), Is.EqualTo(Active));
        await tray.DisposeControllerAsync();
        var disposedAt = Volatile.Read(ref reads);
        await tray.ChangeStateAsync(TrayToggleState.Off);
        await tray.ChangeStateAsync(TrayToggleState.On);
        await tray.WaitSeveralPollIntervalsAsync();
        Assert.That(Volatile.Read(ref reads), Is.EqualTo(disposedAt));
        Assert.That(tray.IsObservingState, Is.False);
        Assert.That(tray.HasPendingToolTip, Is.False);
    }

    [Test]
    public async Task DifferentSamplesWithIdenticalTextDoNotRepeatToolTipUpdate()
    {
        var secondRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        await using var tray = new ControllerHarness(() =>
        {
            var read = Interlocked.Increment(ref reads);
            if (read == 2)
                secondRead.SetResult();
            return sample with { UploadedBytes = sample.UploadedBytes + read };
        });

        Assert.That(await tray.NextToolTipAsync(), Is.EqualTo(Unavailable));
        await tray.ChangeStateAsync(TrayToggleState.On);
        Assert.That(await tray.NextToolTipAsync(), Is.EqualTo(AwaitingTraffic));
        Assert.That(await tray.NextToolTipAsync(), Is.EqualTo(Active));
        await secondRead.Task.WaitAsync(timeout);
        await tray.WaitSeveralPollIntervalsAsync();
        Assert.That(tray.HasPendingToolTip, Is.False);
    }

    [Test]
    public async Task PollingRecoversWhenReadTrafficThrows()
    {
        var reads = 0;
        await using var tray = new ControllerHarness(() => Interlocked.Increment(ref reads) == 1
            ? throw new IOException("Traffic IPC failed.")
            : sample);

        Assert.That(await tray.NextToolTipAsync(), Is.EqualTo(Unavailable));
        await tray.ChangeStateAsync(TrayToggleState.On);
        Assert.That(await tray.NextToolTipAsync(), Is.EqualTo(AwaitingTraffic));
        Assert.That(await tray.NextToolTipAsync(), Is.EqualTo(Active));
        Assert.That(Volatile.Read(ref reads), Is.GreaterThanOrEqualTo(2));
    }

    [Test]
    public async Task InFlightReadDoesNotOverlapOrPublishAfterAnOffOnTransition()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var reads = 0;
        await using var tray = new ControllerHarness(() =>
        {
            if (Interlocked.Increment(ref reads) != 1)
                return sample;
            entered.SetResult();
            if (!release.Wait(timeout))
                throw new TimeoutException("The test did not release the pending traffic read.");
            return default(TrayTrafficSample);
        });

        try
        {
            Assert.That(await tray.NextToolTipAsync(), Is.EqualTo(Unavailable));
            await tray.ChangeStateAsync(TrayToggleState.On);
            Assert.That(await tray.NextToolTipAsync(), Is.EqualTo(AwaitingTraffic));
            await entered.Task.WaitAsync(timeout);
            await tray.ChangeStateAsync(TrayToggleState.Off);
            Assert.That(await tray.NextToolTipAsync(), Is.EqualTo(Inactive));
            await tray.ChangeStateAsync(TrayToggleState.On);
            Assert.That(await tray.NextToolTipAsync(), Is.EqualTo(AwaitingTraffic));
            await tray.WaitSeveralPollIntervalsAsync();
            Assert.That(Volatile.Read(ref reads), Is.EqualTo(1));
        }
        finally
        {
            release.Set();
        }

        Assert.That(await tray.NextToolTipAsync(), Is.EqualTo(Active));
    }

    sealed class ControllerHarness : IAsyncDisposable
    {
        readonly EventLoopScheduler scheduler = new();
        readonly Subject<TrayToggleState> states = new();
        readonly Channel<string> updates = Channel.CreateUnbounded<string>();
        readonly TrayToolTipController controller;
        readonly Task attached;

        public ControllerHarness(Func<TrayTrafficSample?> readTraffic)
        {
            controller = new(scheduler, text => updates.Writer.TryWrite(text), pollInterval);
            var session = new TrayAccelerationSession(0, [], readTraffic);
            attached = OnSchedulerAsync(() => controller.SetAccelerator(new TrayMenuItem
            {
                ToggleState = states,
                GetAccelerationSession = () => session,
            }));
        }

        public bool HasPendingToolTip => updates.Reader.TryPeek(out _);
        public bool IsObservingState => states.HasObservers;

        public async Task ChangeStateAsync(TrayToggleState state)
        {
            await attached;
            await OnSchedulerAsync(() => states.OnNext(state));
        }

        public Task<string> NextToolTipAsync() => updates.Reader.ReadAsync().AsTask().WaitAsync(timeout);

        public Task WaitSeveralPollIntervalsAsync() => OnSchedulerAsync(static () => { }, pollInterval * 6);

        public Task DisposeControllerAsync() => OnSchedulerAsync(controller.Dispose);

        Task OnSchedulerAsync(Action action, TimeSpan delay = default)
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            scheduler.Schedule(delay, () =>
            {
                try
                {
                    action();
                    completion.SetResult();
                }
                catch (Exception ex)
                {
                    completion.SetException(ex);
                }
            });
            return completion.Task.WaitAsync(timeout);
        }

        public async ValueTask DisposeAsync()
        {
            await DisposeControllerAsync();
            states.Dispose();
            scheduler.Dispose();
        }
    }
}
