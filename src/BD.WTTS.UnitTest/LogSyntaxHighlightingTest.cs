using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Highlighting.Xshd;
using AvaloniaEdit.Rendering;
using BD.WTTS.UI;
using BD.WTTS.UI.Styling;
using FluentAvalonia.Styling;
using System.Xml;

[assembly: AvaloniaTestApplication(typeof(BD.WTTS.UnitTest.LogSyntaxHighlightingTest.HeadlessApp))]

namespace BD.WTTS.UnitTest;

public sealed class LogSyntaxHighlightingTest
{
    [TestCase("2026-11-15 10:20:30.123 +08:00 [INFO] 中文", "10:20:30.123 +08:00", "Date")]
    [TestCase("[Error] failure", "[Error]", "Error")]
    [TestCase("2026-11-15 10:20:30.123|Warn|Microsoft.Hosting.Lifetime|started", "Warn", "Warning")]
    [TestCase("2026-11-15 10:20:30.123|Warn|Microsoft.Hosting.Lifetime|started", "Microsoft.Hosting.Lifetime", "Category")]
    [TestCase("2026-11-15 10:20:30.123|Warn|Microsoft.Hosting.Lifetime|started", "|", "Separator")]
    [TestCase("value \"ERROR within a quoted string\"", "ERROR", "String")]
    [TestCase("   at Example.Run()", "   at Example.Run()", "Stack")]
    [TestCase("System.IO.IOException", "System.IO.IOException", "Exception")]
    [TestCase("https://example.invalid/path", "https://example.invalid/path", "Constant")]
    [TestCase("steam://run/730", "steam://run/730", "Constant")]
    [TestCase("ws://example.invalid/live", "ws://example.invalid/live", "Constant")]
    public void TokensRetainTheirLogMeaning(string text, string token, string colorName)
    {
        using var stream = typeof(LogSyntaxHighlightingTest).Assembly.GetManifestResourceStream("Log.xshd")!;
        using var reader = XmlReader.Create(stream);
        var definition = HighlightingLoader.Load(reader, HighlightingManager.Instance);
        using var highlighter = new DocumentHighlighter(new TextDocument(text), definition);
        var line = highlighter.HighlightLine(1);
        var start = text.IndexOf(token, StringComparison.Ordinal);
        Assert.That(line.Sections.Any(section => section.Offset <= start &&
            section.Offset + section.Length >= start + token.Length && section.Color.Name == colorName), Is.True);
    }

    [AvaloniaTest]
    public void ExistingLinksFollowLiveThemeChanges()
    {
        var editor = new TextEditor
        {
            Text = """
                https://example.invalid/path
                www.example.invalid
                mailto:reader@example.com
                steam://run/730
                ws://example.invalid/live
                """,
        };
        LogSyntaxHighlighting.Apply(editor);
        var view = editor.TextArea.TextView;
        Assert.That(BrushColor(view.LinkTextForegroundBrush), Is.Not.EqualTo(Colors.Blue));

        var window = new Window { Content = editor, Width = 500, Height = 220, RequestedThemeVariant = ThemeVariant.Dark };
        window.Show();
        try
        {
            AssertStandardPalette(view, "#75BEFF", "#202020");
            var darkLine = view.GetVisualLine(1);

            window.RequestedThemeVariant = ThemeVariant.Light;
            Assert.That(darkLine.IsDisposed, Is.True);
            AssertStandardPalette(view, "#00518F", "#F3F3F3");

            var highContrast = CustomTheme.HighContrastTheme;
            window.RequestedThemeVariant = highContrast;
            var resource = editor.FindResource(highContrast, "HyperlinkButtonForeground");
            Assert.That(view.LinkTextForegroundBrush, Is.SameAs(resource));
            Assert.That(editor.SyntaxHighlighting, Is.Null);
            var foreground = BrushColor(view.LinkTextForegroundBrush);
            var background = BrushColor(editor.FindResource(highContrast, "SolidBackgroundFillColorBaseBrush") as IBrush);
            var contrast = Contrast(foreground, background);
            TestContext.Out.WriteLine($"High Contrast link {foreground} on {background} gives {contrast:F2}:1.");
            Assert.That(contrast, Is.GreaterThanOrEqualTo(4.5));
            AssertRenderedLink(view, 1, foreground);

            window.RequestedThemeVariant = ThemeVariant.Dark;
            AssertStandardPalette(view, "#75BEFF", "#202020");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void HighContrastLinksFollowResourcesOfTheAttachedWindow()
    {
        var editor = new TextEditor { Text = "http://example.invalid/", Background = Brushes.Transparent };
        LogSyntaxHighlighting.Apply(editor);
        var highContrast = CustomTheme.HighContrastTheme;
        var resources = new ResourceDictionary
        {
            ["HyperlinkButtonForeground"] = Brushes.Yellow,
            ["TextFillColorPrimaryBrush"] = Brushes.White,
        };
        var window = new Window
        {
            Content = editor,
            Width = 500,
            Height = 220,
            Background = Brushes.Black,
            RequestedThemeVariant = highContrast,
        };
        window.Resources.ThemeDictionaries[highContrast] = resources;
        window.Show();
        try
        {
            var view = editor.TextArea.TextView;
            Assert.That(view.LinkTextForegroundBrush, Is.SameAs(Brushes.Yellow));
            AssertRenderedLink(view, 1, Colors.Yellow);
            var originalLine = view.GetVisualLine(1);

            resources["HyperlinkButtonForeground"] = Brushes.Cyan;
            Assert.That(view.LinkTextForegroundBrush, Is.SameAs(Brushes.Cyan));
            Assert.That(originalLine.IsDisposed, Is.True);
            AssertRenderedLink(view, 1, Colors.Cyan);
            Assert.That(Contrast(BrushColor(view.LinkTextForegroundBrush), BrushColor(window.Background)), Is.GreaterThanOrEqualTo(7));

            resources["HyperlinkButtonForeground"] = null;
            Assert.That(view.LinkTextForegroundBrush, Is.SameAs(Brushes.White));
            AssertRenderedLink(view, 1, Colors.White);
        }
        finally
        {
            window.Close();
        }
    }

    static void AssertStandardPalette(TextView view, string linkColor, string backgroundColor)
    {
        var foreground = Color.Parse(linkColor);
        var background = Color.Parse(backgroundColor);
        Assert.That(BrushColor(view.LinkTextForegroundBrush), Is.EqualTo(foreground));
        Assert.That(Contrast(foreground, background), Is.GreaterThanOrEqualTo(7));

        for (var line = 1; line <= 3; line++)
            AssertRenderedLink(view, line, foreground);

        // Steam and WebSocket URIs are styled by Log.xshd, which paints them as constants.
        for (var line = 4; line <= 5; line++)
        {
            var token = view.GetVisualLine(line).Elements.Single();
            Assert.That(token, Is.Not.InstanceOf<VisualLineLinkText>());
            Assert.That(Contrast(BrushColor(token.TextRunProperties.ForegroundBrush), background), Is.GreaterThanOrEqualTo(6));
        }
    }

    static void AssertRenderedLink(TextView view, int lineNumber, Color foreground)
    {
        view.EnsureVisualLines();
        var links = view.GetVisualLine(lineNumber).Elements.OfType<VisualLineLinkText>().ToArray();
        Assert.That(links, Is.Not.Empty);
        foreach (var link in links)
        {
            Assert.That(BrushColor(link.TextRunProperties.ForegroundBrush), Is.EqualTo(foreground));
            Assert.That(link.TextRunProperties.BackgroundBrush, Is.SameAs(Brushes.Transparent));
            Assert.That(link.TextRunProperties.TextDecorations, Is.EqualTo(TextDecorations.Underline));
        }
    }

    static Color BrushColor(IBrush? brush)
    {
        Assert.That(brush, Is.AssignableTo<ISolidColorBrush>());
        return ((ISolidColorBrush)brush!).Color;
    }

    static double Contrast(Color foreground, Color background)
    {
        var first = Luminance(foreground);
        var second = Luminance(background);
        return (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);

        static double Luminance(Color color) =>
            0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);

        static double Linear(byte channel)
        {
            var srgb = channel / 255.0;
            return srgb <= 0.04045 ? srgb / 12.92 : Math.Pow((srgb + 0.055) / 1.055, 2.4);
        }
    }

    public sealed class HeadlessApp : Application
    {
        public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<HeadlessApp>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions());

        [UnconditionalSuppressMessage("Trimming", "IL2026",
            Justification = "The untrimmed test host loads the AvaloniaEdit theme from package resources.")]
        public override void Initialize()
        {
            Styles.Add(new FluentAvaloniaTheme
            {
                PreferSystemTheme = false,
                PreferUserAccentColor = false,
                CustomAccentColor = Color.Parse("#101010"),
            });
            var editorTheme = new Uri("avares://AvaloniaEdit/Themes/Fluent/AvaloniaEdit.xaml");
            Styles.Add(new StyleInclude(editorTheme) { Source = editorTheme });
        }
    }
}
