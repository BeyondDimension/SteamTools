using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using BD.SteamClient.Enums;
using BD.SteamClient.Models;

namespace BD.WTTS.UI.Views.Controls;

/// <summary>Keep card bindings scoped to a realized element, even when the repeater reuses it.</summary>
public sealed class GameCard : Decorator
{
    GameListItem? item;
    bool attached;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DataContextProperty || change.Property == ChildProperty)
            UpdateItem();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        attached = true;
        UpdateItem();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        attached = false;
        UpdateItem();
        base.OnDetachedFromVisualTree(e);
    }

    void UpdateItem()
    {
        item?.Dispose();
        item = attached && Child != null && DataContext is SteamApp app ? new GameListItem(app) : null;
        if (Child != null)
            Child.DataContext = item;
    }
}

/// <summary>Only the realized game cards need bindings. Commands always use the original game.</summary>
public sealed class GameListItem : INotifyPropertyChanged, IDisposable
{
    readonly IDisposable subscription;
    public SteamApp App { get; }
    public uint AppId => App.AppId;
    public string DisplayName => App.DisplayName;
    public SteamAppType Type => App.Type;
    public string? Developer => App.Developer;
    public bool IsInstalled => App.IsInstalled;
    public bool IsCloudArchive => App.IsCloudArchive;
    public string? InstalledDrive => App.InstalledDrive;
    public long SizeOnDisk => App.SizeOnDisk;

    public event PropertyChangedEventHandler? PropertyChanged;

    internal GameListItem(SteamApp app)
    {
        App = app;
        subscription = SteamAppInventoryReader.ObserveDisplay(app, OnChanged);
    }

    void OnChanged(object? sender, PropertyChangedEventArgs args)
    {
        PropertyChanged?.Invoke(this, args);
        // ApplyAppInfoEdit invalidates DisplayName after applying all editable fields,
        // including Developer which has no notification of its own.
        if (args.PropertyName == nameof(DisplayName))
            PropertyChanged?.Invoke(this, new(nameof(Developer)));
    }

    public void Dispose() => subscription.Dispose();
}
