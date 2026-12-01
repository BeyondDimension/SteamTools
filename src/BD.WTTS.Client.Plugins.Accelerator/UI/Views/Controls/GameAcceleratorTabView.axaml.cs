using Avalonia.Controls;
using Avalonia.Layout;
using BD.WTTS.UI.Views.Pages;
using FluentAvalonia.UI.Controls;

namespace BD.WTTS.UI.Views.Controls;

public partial class GameAcceleratorTabView : UserControl
{
    readonly GameAcceleratorPageViewModel viewModel;

    public GameAcceleratorTabView()
    {
        InitializeComponent();
        viewModel = new GameAcceleratorPageViewModel();
        DataContext = viewModel;
        viewModel.ShowGameLibraryDialogAsync = ShowGameLibraryDialogCoreAsync;
    }

    public void ScrollToTop() => GameScrollViewer.ScrollToHome();

    public Task OpenGameLibraryAsync(string? initialSearch = null)
        => viewModel.OpenGameLibraryAsync(initialSearch);

    async Task<XunYouGameViewModel?> ShowGameLibraryDialogCoreAsync(GameLibraryDialogViewModel vm)
    {
        var root = TopLevel.GetTopLevel(this) ?? (IApplication.Instance is App app ? app.MainWindow : null);
        if (root == null)
            return null;

        var contentHeight = root.Bounds.Height > 0 ? Math.Clamp(root.Bounds.Height - 200, 360, 500) : 480;

        var view = new GameLibraryDialogView
        {
            DataContext = vm,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Height = contentHeight,
        };

        var dialog = new TaskDialogEx
        {
            Title = Strings.GameAccelerator_AddGame,
            Header = Strings.GameAccelerator_AddGame,
            Content = view,
            XamlRoot = root,
            FooterVisibility = TaskDialogFooterVisibility.Never,
        };
        dialog.Classes.Add("disableScroll");
        dialog.Classes.Add("wide");
        dialog.Buttons.Add(new TaskDialogButton(Strings.Close, TaskDialogStandardResult.Close));

        void OnRequestClose() => dialog.Hide(TaskDialogStandardResult.Close);

        object? result = null;
        vm.RequestClose += OnRequestClose;
        try
        {
            result = await dialog.ShowAsync(true);
        }
        catch (NullReferenceException) when (result != null)
        {
        }
        finally
        {
            vm.RequestClose -= OnRequestClose;
        }

        return vm.PendingAccelerateGame;
    }
}
