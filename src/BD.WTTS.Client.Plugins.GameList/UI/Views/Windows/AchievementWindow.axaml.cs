using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;

namespace BD.WTTS.UI.Views.Windows;

public partial class AchievementWindow : ReactiveAppWindow<AchievementAppPageViewModel>
{
    public AchievementWindow()
    {
        InitializeComponent();
    }

    public AchievementWindow(int appid) : this()
    {
        DataContext ??= new AchievementAppPageViewModel(appid);
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        ViewModel?.RefreshStats_Click();
    }

    void OnSelectAllHeaderAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        ((ToggleSwitch)sender!).FindAncestorOfType<DataGridColumnHeader>()?.Classes.Add("unlockSortHeader");
    }

    void OnIconHeaderAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (((TextBlock)sender!).FindAncestorOfType<DataGridColumnHeader>() is { } header)
            header.Resources["DataGridSortIconMinWidth"] = 0d;
    }

    void OnAchievementGridVerticalScroll(object? sender, ScrollEventArgs e)
    {
        // New wrapped rows can change the estimated extent without changing the viewport's desired size.
        // Re-measure the grid, not just the rows presenter, so the scrollbar tracks that estimate.
        AchievementGrid.InvalidateMeasure();
    }
}
