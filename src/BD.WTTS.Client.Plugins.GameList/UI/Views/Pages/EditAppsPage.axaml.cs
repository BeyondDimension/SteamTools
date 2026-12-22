using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace BD.WTTS.UI.Views.Pages;

public partial class EditAppsPage : PageBase<EditAppsPageViewModel>
{
    bool undoInProgress;

    public EditAppsPage()
    {
        InitializeComponent();
        if (!Design.IsDesignMode)
            DataContext ??= new EditAppsPageViewModel();
    }

    void EditGame_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: EditAppTreeItemViewModel game })
            GameListPageViewModel.EditAppInfoClick(game.App);
    }

    async void UndoGameEdit_Click(object? sender, RoutedEventArgs e)
    {
        if (undoInProgress || sender is not Button { DataContext: EditAppTreeItemViewModel game }
            || ViewModel is not { } viewModel || TopLevel.GetTopLevel(this) is not { } owner)
            return;

        undoInProgress = true;
        try
        {
            var dialog = new ContentDialog
            {
                Title = Strings.L10nGames_EditUndoTitle,
                Content = new TextBlock
                {
                    Text = string.Format(Strings.L10nGames_EditUndoConfirm, game.DisplayName),
                    TextWrapping = TextWrapping.Wrap,
                },
                PrimaryButtonText = Strings.L10nGames_EditUndo,
                CloseButtonText = Strings.Cancel,
                DefaultButton = ContentDialogButton.Close,
            };
            if (await dialog.ShowAsync(owner) == ContentDialogResult.Primary)
                await viewModel.UndoEditAsync(game.App);
        }
        catch (Exception ex)
        {
            Log.Error(nameof(EditAppsPage), ex, "Unable to undo the local game edit.");
            Toast.Show(ToastIcon.Error, Strings.L10nGames_EditUndoFailed);
        }
        finally
        {
            undoInProgress = false;
        }
    }
}
