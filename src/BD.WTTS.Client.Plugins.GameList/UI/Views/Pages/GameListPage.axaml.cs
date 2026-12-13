using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.VisualTree;
using BD.SteamClient.Constants;
using BD.WTTS.Client.Resources;
using BD.WTTS.UI.Views.Controls;
using FluentAvalonia.UI.Controls;

namespace BD.WTTS.UI.Views.Pages;

public partial class GameListPage : PageBase<GameListPageViewModel>
{
    GameListPageViewModel? _subscribedViewModel;
    GridLayoutType? _appliedLayoutType;

    public GameListPage()
    {
        InitializeComponent();
        DataContext ??= new GameListPageViewModel();
        SyncViewModelSubscription();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        SyncViewModelSubscription();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        SyncViewModelSubscription();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        UnsubscribeViewModel();
        base.OnDetachedFromVisualTree(e);
    }

    void SyncViewModelSubscription()
    {
        var vm = ViewModel;
        if (!ReferenceEquals(_subscribedViewModel, vm))
        {
            UnsubscribeViewModel();
            if (vm != null)
            {
                _subscribedViewModel = vm;
                vm.PropertyChanged += OnViewModelPropertyChanged;
            }
        }

        if (vm != null)
        {
            ApplyLayout(vm.LayoutType);
        }
    }

    void UnsubscribeViewModel()
    {
        if (_subscribedViewModel != null)
        {
            _subscribedViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _subscribedViewModel = null;
        }
    }

    void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(GameListPageViewModel.LayoutType) or nameof(GameListPageViewModel.LayoutIndex)
            && sender is GameListPageViewModel vm)
        {
            ApplyLayout(vm.LayoutType);
        }
    }

    void ApplyLayout(GridLayoutType layoutType)
    {
        if (AppsRepeater == null || _appliedLayoutType == layoutType)
            return;

        var templateKey = layoutType switch
        {
            GridLayoutType.List => "ListItemTemplate",
            GridLayoutType.CompactGrid => "CompactGridItemTemplate",
            _ => "GridItemTemplate",
        };

        if (Resources.TryGetValue(templateKey, out var resource) && resource is IDataTemplate template)
        {
            AppsRepeater.ItemTemplate = template;
        }

        AppsRepeater.Layout = layoutType switch
        {
            GridLayoutType.List => new FAStackLayout
            {
                Orientation = Orientation.Vertical,
                Spacing = 6,
            },
            GridLayoutType.CompactGrid => new FAUniformGridLayout
            {
                ItemsJustification = FAUniformGridLayoutItemsJustification.Start,
                ItemsStretch = FAUniformGridLayoutItemsStretch.Fill,
                MinColumnSpacing = 10,
                MinRowSpacing = 10,
                MinItemWidth = 340,
                MinItemHeight = 96,
            },
            _ => new FAUniformGridLayout
            {
                ItemsJustification = FAUniformGridLayoutItemsJustification.Start,
                ItemsStretch = FAUniformGridLayoutItemsStretch.Uniform,
                MinColumnSpacing = 10,
                MinRowSpacing = 10,
                MinItemWidth = 150,
                MinItemHeight = 310,
            },
        };

        _appliedLayoutType = layoutType;
    }

    private void GameItem_Tapped(object? sender, TappedEventArgs e)
    {
        if (e.Handled || sender is not Control container || container.DataContext is not GameListItem { App: var app })
            return;

        if (IsInteractiveDescendant(e.Source as Visual, container))
            return;

        e.Handled = true;
        ViewModel?.ShowAppDetailCommand.Execute(app);
    }

    static bool IsInteractiveDescendant(Visual? source, Visual stopAt)
    {
        var current = source;
        while (current != null && current != stopAt)
        {
            if (current is Button or MenuFlyoutPresenter)
                return true;
            current = current.GetVisualParent();
        }
        return false;
    }

    private void AppOpenLink_MenuItem_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem item && item.DataContext is GameListItem { App: var app })
        {
            var url = item.Tag switch
            {
                "steamdb" => string.Format(SteamApiUrls.STEAMDBINFO_APP_URL, app.AppId),
                "steamcardexchange" => string.Format(SteamApiUrls.STEAMCARDEXCHANGE_APP_URL, app.AppId),
                _ => string.Format(SteamApiUrls.STEAMSTORE_APP_URL, app.AppId),
            };
            ViewModel?.OpenLinkUrlCommand.Execute(url);
        }
    }
}
