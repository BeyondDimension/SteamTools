using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace BD.WTTS.UI.Views.Pages;

/// <summary>
/// 网络加速页面
/// </summary>
public partial class AcceleratorPage2 : PageBase<AcceleratorPageViewModel>
{
    readonly List<int> acceleratorTabsSelectedIndexs = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="AcceleratorPage2"/> class.
    /// </summary>
    public AcceleratorPage2()
    {
        // TabStrip 有 BUG 会导致界面初始化后值被重置，所以这里先保存一下
        var mode = ProxySettings.ProxyMode.Value;

        InitializeComponent();
        this.SetViewModel<AcceleratorPageViewModel>(true);

        for (int i = 0; i < AcceleratorTabs.Items.Count; i++)
        {
            var item = AcceleratorTabs.Items[i];
            if (item is Visual visual && visual.IsVisible)
            {
                acceleratorTabsSelectedIndexs.Add(i);
            }
        }
        var itemCount = AcceleratorTabs.ItemCount;
        var acceleratorTabsSelectedIndex = ProxySettings.AcceleratorTabsSelectedIndex.Value;
        if (acceleratorTabsSelectedIndex >= 0 && acceleratorTabsSelectedIndex < itemCount)
        {
            if (acceleratorTabsSelectedIndexs.Contains(acceleratorTabsSelectedIndex))
            {
                AcceleratorTabs.SelectedIndex = acceleratorTabsSelectedIndex;
            }
        }

        AcceleratorTabs.SelectionChanged += AcceleratorTabs_SelectionChanged;

        // 重置回保存的值
        ProxySettings.ProxyMode.Value = mode;
        this.WhenActivated(disposables =>
        {
            disposables.Add(
                ProxyService.Current.ObserveValue(nameof(ProxyService.ProxyStatus), static x => x.ProxyStatus).Skip(1)
                    .Subscribe(x =>
                    {
                        AcceleratorTabs.SelectedIndex = x ? 1 : 0;
                    }));

            if (XunYouSDK.IsSupported)
            {
                disposables.Add(
                    GameAcceleratorService.Current.ObserveValue(nameof(GameAcceleratorService.CurrentAcceleratorGame), static x => x.CurrentAcceleratorGame).Skip(1)
                        .Subscribe(_ => GameAccTabView.ScrollToTop()));
            }
            else
            {
                GameAccTab.IsVisible = false;
                AcceleratorTabs.SelectedIndex = 0;
            }
        });
    }

    void AcceleratorTabs_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        var value = AcceleratorTabs.SelectedIndex;
        if (acceleratorTabsSelectedIndexs.Contains(value))
        {
            ProxySettings.AcceleratorTabsSelectedIndex.Value = value;
        }
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        if (AcceleratorTabs.SelectedIndex == default && ProxyService.Current.ProxyStatus)
            AcceleratorTabs.SelectedIndex = 1;
    }

    async void OpenGameLibraryButton_Click(object? sender, RoutedEventArgs e)
    {
        await GameAccTabView.OpenGameLibraryAsync();
    }
}
