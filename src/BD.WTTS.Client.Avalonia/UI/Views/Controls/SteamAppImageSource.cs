using System.ComponentModel;
using Avalonia.VisualTree;
using BD.Avalonia8.Image2;
using BD.SteamClient.Models;
using BD.SteamClient.Services;

namespace BD.WTTS.UI.Views.Controls;

/// <summary>Loads Steam covers only while their image control is attached.</summary>
public static class SteamAppImageSource
{
    public static readonly AttachedProperty<SteamApp?> AppProperty =
        AvaloniaProperty.RegisterAttached<Image2, SteamApp?>("App", typeof(SteamAppImageSource));

    public static readonly AttachedProperty<bool> IsHeaderProperty =
        AvaloniaProperty.RegisterAttached<Image2, bool>("IsHeader", typeof(SteamAppImageSource));

    static readonly AttachedProperty<ImageState?> StateProperty =
        AvaloniaProperty.RegisterAttached<Image2, ImageState?>("State", typeof(SteamAppImageSource));

    static readonly AttachedProperty<ScrollLoads?> ScrollLoadsProperty =
        AvaloniaProperty.RegisterAttached<ScrollViewer, ScrollLoads?>("ScrollLoads", typeof(SteamAppImageSource));

    static SteamAppImageSource()
    {
        AppProperty.Changed.AddClassHandler<Image2>((image, _) => GetState(image).Refresh());
        IsHeaderProperty.Changed.AddClassHandler<Image2>((image, _) => GetState(image).Refresh());
    }

    public static SteamApp? GetApp(Image2 image) => image.GetValue(AppProperty);
    public static void SetApp(Image2 image, SteamApp? app) => image.SetValue(AppProperty, app);
    public static bool GetIsHeader(Image2 image) => image.GetValue(IsHeaderProperty);
    public static void SetIsHeader(Image2 image, bool isHeader) => image.SetValue(IsHeaderProperty, isHeader);

    static ImageState GetState(Image2 image)
    {
        var state = image.GetValue(StateProperty);
        if (state == null)
        {
            state = new ImageState(image);
            image.SetValue(StateProperty, state);
        }
        return state;
    }

    // Use a single timer per scrolling surface, not a task for each transient app.
    // The first frame and isolated small scrolls can still start loading immediately.
    sealed class ScrollLoads
    {
        readonly HashSet<ImageState> waiting = [];
        readonly DispatcherTimer timer = new();
        SteamCoverScrollDelay delay;

        public ScrollLoads(ScrollViewer scroll)
        {
            scroll.PropertyChanged += OnScrolled;
            timer.Tick += OnTick;
        }

        void OnScrolled(object? sender, AvaloniaPropertyChangedEventArgs change)
        {
            if (change.Property != ScrollViewer.OffsetProperty || sender is not ScrollViewer scroll)
                return;

            var delta = change.GetNewValue<Vector>() - change.GetOldValue<Vector>();
            delay.Moved(Environment.TickCount64, Math.Abs(delta.Y) > Math.Max(96, scroll.Viewport.Height * .45));
        }

        public bool Defer(ImageState state)
        {
            var remaining = delay.Remaining(Environment.TickCount64);
            if (remaining <= 0)
                return false;
            waiting.Add(state);
            if (!timer.IsEnabled)
            {
                timer.Interval = TimeSpan.FromMilliseconds(remaining);
                timer.Start();
            }
            return true;
        }

        public void Remove(ImageState state)
        {
            if (waiting.Remove(state) && waiting.Count == 0)
                timer.Stop();
        }

        void OnTick(object? sender, EventArgs e)
        {
            var remaining = delay.Remaining(Environment.TickCount64);
            if (remaining > 0)
            {
                timer.Interval = TimeSpan.FromMilliseconds(remaining);
                return;
            }
            timer.Stop();
            foreach (var state in waiting)
                state.StartRequest();
            waiting.Clear();
        }
    }

    sealed class ImageState
    {
        readonly Image2 image;
        ScrollLoads? loads;
        SteamApp? subscribedApp;
        IDisposable? observation;
        CancellationTokenSource? request;
        bool attached;

        public ImageState(Image2 image)
        {
            this.image = image;
            attached = TopLevel.GetTopLevel(image) != null;
            image.AttachedToVisualTree += OnAttached;
            image.DetachedFromVisualTree += OnDetached;
        }

        void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
        {
            attached = true;
            Refresh();
        }

        void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
        {
            attached = false;
            Refresh();
            loads = null;
        }

        void OnAppPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (ReferenceEquals(subscribedApp, sender))
                        OnAppPropertyChanged(sender, e);
                });
                return;
            }

            var property = GetIsHeader(image)
                ? nameof(SteamApp.HeaderLogoStream)
                : nameof(SteamApp.LibraryGridStream);
            if (ReferenceEquals(subscribedApp, sender) &&
                (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == property))
                Refresh();
        }

        public void Refresh()
        {
            loads?.Remove(this);
            request?.Cancel();
            request = null;
            observation?.Dispose();
            observation = null;
            subscribedApp = null;
            image.Source = null!;

            if (!attached || GetApp(image) is not { } app)
                return;

            subscribedApp = app;
            observation = SteamAppInventoryReader.ObserveDisplay(app, OnAppPropertyChanged);
            if (loads == null && image.FindAncestorOfType<ScrollViewer>() is { } scroll)
            {
                loads = scroll.GetValue(ScrollLoadsProperty);
                if (loads == null)
                    scroll.SetValue(ScrollLoadsProperty, loads = new ScrollLoads(scroll));
            }
            if (loads?.Defer(this) != true)
                StartRequest();
        }

        public void StartRequest()
        {
            if (!attached || subscribedApp is not { } app || request != null)
                return;
            request = new CancellationTokenSource();
            var kind = GetIsHeader(image) ? SteamApp.LibCacheType.Header : SteamApp.LibCacheType.Library_Grid;
            _ = LoadAsync(app, kind, request);
        }

        async Task LoadAsync(SteamApp app, SteamApp.LibCacheType kind, CancellationTokenSource cancellation)
        {
            Stream? stream = null;
            try
            {
                stream = await Task.Run(() => ISteamService.Instance.GetAppImageAsync(app, kind, cancellation.Token), cancellation.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                Log.Error(nameof(SteamAppImageSource), ex, "Steam cover loading failed.");
            }

            try
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (ReferenceEquals(request, cancellation))
                    {
                        request = null;
                        if (attached && !cancellation.IsCancellationRequested && stream != null)
                        {
                            image.Source = stream;
                            stream = null;
                        }
                    }
                });
            }
            finally
            {
                stream?.Dispose();
                cancellation.Dispose();
            }
        }
    }
}
