using Avalonia;
using Avalonia.Controls;
using FluentAvalonia.UI.Controls;

namespace BD.WTTS.UI.Views.Controls;

public sealed class SteamGridItemsRepeater : FAItemsRepeater
{
    protected override Size ArrangeOverride(Size finalSize)
    {
        var arrangedSize = base.ArrangeOverride(finalSize);
        if (Layout is not FAUniformGridLayout layout || ItemsSourceView is not { Count: > 0 } items
            || finalSize.Width <= 0)
            return arrangedSize;

        // Fill rounds down each column and leaves empty slots on a partial row.
        // Keep the virtualized row positions, and distribute the full width across each row's cards.
        var spacing = layout.MinColumnSpacing;
        var columns = Math.Max(1, (int)((finalSize.Width + spacing) / (layout.MinItemWidth + spacing)));
        var scale = UseLayoutRounding ? TopLevel.GetTopLevel(this)?.RenderScaling ?? 1 : 0;
        foreach (var card in Children)
        {
            var index = GetElementIndex(card);
            if (index < 0 || index >= items.Count)
                continue;

            var column = index % columns;
            var cardsInRow = Math.Min(columns, items.Count - (index - column));
            var width = (finalSize.Width - (cardsInRow - 1) * spacing) / cardsInRow;
            var left = column * (width + spacing);
            var right = column == cardsInRow - 1 ? finalSize.Width : left + width;
            var slot = card.Bounds;
            left = RoundEdge(left);
            right = RoundEdge(right);
            card.Arrange(new Rect(left, slot.Y, right - left, slot.Height));
        }

        return arrangedSize;

        double RoundEdge(double edge) => scale == 0 ? edge : Math.Round(edge * scale) / scale;
    }
}
