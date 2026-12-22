using AvaloniaEdit;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Highlighting.Xshd;
using System.Xml;

namespace BD.WTTS.UI;

public static class LogSyntaxHighlighting
{
    static readonly Lazy<IHighlightingDefinition> dark = new(() => Load(lightTheme: false));
    static readonly Lazy<IHighlightingDefinition> light = new(() => Load(lightTheme: true));

    // Keep links readable with any accent color.
    static readonly IBrush darkLinkBrush = new ImmutableSolidColorBrush(Color.FromUInt32(0xFF75BEFF));
    static readonly IBrush lightLinkBrush = new ImmutableSolidColorBrush(Color.FromUInt32(0xFF00518F));

    static IHighlightingDefinition Load(bool lightTheme)
    {
        using var stream = AssetLoader.Open(new Uri("avares://BD.WTTS.Client.Avalonia/UI/Assets/Log.xshd"));
        using var reader = XmlReader.Create(stream);
        var syntax = HighlightingLoader.LoadXshd(reader);
        if (lightTheme)
        {
            // Both palettes use the same token rules and emphasis.
            foreach (var color in syntax.Elements.OfType<XshdColor>())
            {
                var foreground = color.Name switch
                {
                    "Debug" or "Constant" => 0xFF215A9A,
                    "Info" => 0xFF17643B,
                    "Warning" => 0xFF8A4B00,
                    "Error" or "Exception" => 0xFFB42329,
                    "Category" => 0xFF455B75,
                    "Separator" => 0xFF647286,
                    "String" => 0xFF784321,
                    _ => 0xFF506078,
                };
                color.Foreground = new SimpleHighlightingBrush(Color.FromUInt32(foreground));
            }
        }
        return HighlightingLoader.Load(syntax, HighlightingManager.Instance);
    }

    public static void Apply(TextEditor editor)
    {
        editor.ActualThemeVariantChanged += static (sender, _) => UpdatePalette((TextEditor)sender!);
        editor.AttachedToVisualTree += static (sender, _) => UpdatePalette((TextEditor)sender!);
        editor.ResourcesChanged += static (sender, _) => UpdatePalette((TextEditor)sender!);
        UpdatePalette(editor);
    }

    static void UpdatePalette(TextEditor editor)
    {
        var variant = editor.ActualThemeVariant;
        var highContrast = variant == Styling.CustomTheme.HighContrastTheme;
        // Use the system text brush for syntax tokens in high contrast.
        editor.SyntaxHighlighting = highContrast ? null
            : variant == ThemeVariant.Dark ? dark.Value : light.Value;

        var textView = editor.TextArea.TextView;
        textView.LinkTextForegroundBrush = highContrast
            ? editor.FindResource(variant, "HyperlinkButtonForeground") as IBrush
                ?? editor.FindResource(variant, "TextFillColorPrimaryBrush") as IBrush
                ?? editor.Foreground
                ?? Brushes.Yellow
            : variant == ThemeVariant.Dark ? darkLinkBrush : lightLinkBrush;
        textView.LinkTextBackgroundBrush = Brushes.Transparent;
        textView.LinkTextUnderline = true;
    }
}
