namespace BD.WTTS.UI.Views.Controls;

/// <summary>
/// Lays out a small collection of cards in equal-width columns that wrap with the available width.
/// </summary>
public sealed class ResponsiveCardPanel : Panel
{
    public static readonly StyledProperty<double> MinItemWidthProperty =
        AvaloniaProperty.Register<ResponsiveCardPanel, double>(nameof(MinItemWidth), 200, validate: IsPositiveFinite);

    public static readonly StyledProperty<double> MinItemHeightProperty =
        AvaloniaProperty.Register<ResponsiveCardPanel, double>(nameof(MinItemHeight), 120, validate: IsPositiveFinite);

    public static readonly StyledProperty<double> SpacingProperty =
        AvaloniaProperty.Register<ResponsiveCardPanel, double>(nameof(Spacing), validate: value => double.IsFinite(value) && value >= 0);

    public static readonly StyledProperty<bool> PreserveAspectRatioProperty =
        AvaloniaProperty.Register<ResponsiveCardPanel, bool>(nameof(PreserveAspectRatio));

    static ResponsiveCardPanel() =>
        AffectsMeasure<ResponsiveCardPanel>(MinItemWidthProperty, MinItemHeightProperty, SpacingProperty, PreserveAspectRatioProperty);

    public double MinItemWidth
    {
        get => GetValue(MinItemWidthProperty);
        set => SetValue(MinItemWidthProperty, value);
    }

    public double MinItemHeight
    {
        get => GetValue(MinItemHeightProperty);
        set => SetValue(MinItemHeightProperty, value);
    }

    public double Spacing
    {
        get => GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    public bool PreserveAspectRatio
    {
        get => GetValue(PreserveAspectRatioProperty);
        set => SetValue(PreserveAspectRatioProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count == 0)
            return default;

        var (columns, itemSize) = GetColumns(availableSize.Width);
        foreach (var child in Children)
            child.Measure(itemSize);

        var rows = 1 + (Children.Count - 1) / columns;
        return new Size(
            columns * itemSize.Width + (columns - 1) * Spacing,
            rows * itemSize.Height + (rows - 1) * Spacing);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (columns, itemSize) = GetColumns(finalSize.Width);
        for (var i = 0; i < Children.Count; i++)
        {
            var x = (i % columns) * (itemSize.Width + Spacing);
            var y = (i / columns) * (itemSize.Height + Spacing);
            Children[i].Arrange(new Rect(new Point(x, y), itemSize));
        }

        return finalSize;
    }

    (int Columns, Size ItemSize) GetColumns(double width)
    {
        if (double.IsPositiveInfinity(width))
            return (Math.Max(1, Children.Count), new Size(MinItemWidth, MinItemHeight));

        var columns = (int)Math.Clamp(Math.Floor((width + Spacing) / (MinItemWidth + Spacing)), 1, int.MaxValue);
        var itemWidth = (width - (columns - 1) * Spacing) / columns;
        var itemHeight = PreserveAspectRatio ? MinItemHeight * (itemWidth / MinItemWidth) : MinItemHeight;
        return (columns, new Size(itemWidth, itemHeight));
    }

    static bool IsPositiveFinite(double value) => double.IsFinite(value) && value > 0;
}
