using System.Reactive.Concurrency;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using BD.WTTS.Models;

namespace BD.WTTS.UI;

// SetAccelerator and Dispose run on the same UI thread as the supplied scheduler.
sealed class TrayToolTipController(IScheduler uiScheduler, Action<string> updateToolTip, TimeSpan pollInterval) : IDisposable
{
    readonly SerialDisposable stateSubscription = new();
    IObservable<TrayToggleState>? stateSource;
    Func<TrayAccelerationSession?>? getSession;
    TrayToggleState state = TrayToggleState.Unavailable;
    TrayAccelerationSession? session;
    IDisposable? pollTimer;
    CancellationTokenSource? pollCancellation;
    TrayTrafficSample? traffic;
    string? lastToolTip;
    int readingTraffic;
    bool disposed;

    internal void SetAccelerator(TrayMenuItem? accelerator)
    {
        if (disposed)
            return;

        var source = accelerator?.ToggleState;
        getSession = accelerator?.GetAccelerationSession;
        if (ReferenceEquals(stateSource, source))
        {
            SetState(state);
            return;
        }

        stateSubscription.Disposable = null;
        stateSource = source;
        SetState(TrayToggleState.Unavailable);
        if (source != null)
            stateSubscription.Disposable = source.ObserveOn(uiScheduler).Subscribe(SetState);
    }

    void SetState(TrayToggleState current)
    {
        state = current;
        var next = current == TrayToggleState.On ? getSession?.Invoke() : null;
        var sessionChanged = !ReferenceEquals(session, next);
        if (sessionChanged)
        {
            StopPolling();
            session = next;
            traffic = null;
            if (next != null)
            {
                pollCancellation = new();
                pollTimer = Observable.Interval(pollInterval, uiScheduler).Subscribe(_ => PollTraffic());
            }
        }

        PublishToolTip();
        if (sessionChanged)
            PollTraffic();
    }

    void PollTraffic()
    {
        if (session is not { } active || pollCancellation is not { } cancellation ||
            Interlocked.CompareExchange(ref readingTraffic, 1, 0) != 0)
            return;

        _ = ReadTrafficAsync(active, cancellation.Token);
    }

    async Task ReadTrafficAsync(TrayAccelerationSession active, CancellationToken cancellation)
    {
        try
        {
            var sample = await Task.Run(active.ReadTraffic, cancellation).ConfigureAwait(false);
            if (sample is { } value && !cancellation.IsCancellationRequested)
            {
                uiScheduler.Schedule(() =>
                {
                    // The session can stop or change after the synchronous IPC read starts.
                    if (cancellation.IsCancellationRequested)
                        return;
                    traffic = value;
                    PublishToolTip();
                });
            }
        }
        catch (Exception ex)
        {
            if (!cancellation.IsCancellationRequested)
                Log.Error(nameof(TrayToolTipController), ex, "Could not read tray accelerator traffic.");
        }
        finally
        {
            Volatile.Write(ref readingTraffic, 0);
        }
    }

    void PublishToolTip()
    {
        var text = TrayToolTipFormatter.Format(state, traffic);
        if (text == lastToolTip)
            return;
        lastToolTip = text;
        updateToolTip(text);
    }

    void StopPolling()
    {
        pollTimer?.Dispose();
        pollTimer = null;
        pollCancellation?.Cancel();
        pollCancellation?.Dispose();
        pollCancellation = null;
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        StopPolling();
        stateSubscription.Dispose();
        stateSource = null;
        getSession = null;
        session = null;
    }
}
