using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Styling;
using Avalonia.Threading;
using BD.Avalonia8.Image2;
using BD.WTTS.Settings;
using EnumConverter = BD.WTTS.Converters.EnumConverter;

namespace BD.WTTS.UnitTest;

[NonParallelizable]
public sealed class WindowBackgroundImageTest
{
    [AvaloniaTest]
    public void BackgroundLoadsOnlyWhileEnabledAndUsesTheLatestPath()
    {
        var path = UISettings.WindowBackgroundCustomImagePath;
        var saved = (Path: path.Value, AutoSave: path.AutoSave);
        var window = new Window();
        var resources = Application.Current!.Resources;
        var hadConverter = resources.TryGetValue("EnumConverter", out var originalConverter);
        using var image = new Image2();
        try
        {
            path.AutoSave = false;
            path.Value = "avares://BD.WTTS.Client.Avalonia/UI/Assets/back.png";

            var uri = new Uri("avares://BD.WTTS.Client.Avalonia/UI/Styling/Window.axaml");
            var styles = new ResourceInclude(uri) { Source = uri };
            resources["EnumConverter"] = new EnumConverter();
            window.Resources.MergedDictionaries.Add(styles);
            image.Theme = (ControlTheme)styles.Loaded["WindowBackgroundImageTheme"]!;
            window.Content = image;
            window.Show();
            Assert.That(image.IsVisible, Is.EqualTo(UISettings.WindowBackgroundCustomImage.Value));
            void Check(bool visible, string? source)
            {
                Dispatcher.UIThread.RunJobs();
                Assert.That(image.IsVisible, Is.EqualTo(visible));
                Assert.That(image.Source, Is.EqualTo(source));
            }

            image.IsVisible = false;
            Check(false, null);
            image.IsVisible = true;
            Check(true, path.Value);
            path.Value = "avares://BD.WTTS.Client.Avalonia/UI/Assets/page_bg.jpg";
            Check(true, path.Value);
            image.IsVisible = false;
            Check(false, null);
            path.Value = "avares://BD.WTTS.Client.Avalonia/UI/Assets/back.png";
            Check(false, null);
            image.IsVisible = true;
            Check(true, path.Value);
        }
        finally
        {
            window.Close();
            if (hadConverter)
                resources["EnumConverter"] = originalConverter;
            else
                resources.Remove("EnumConverter");
            path.Value = saved.Path;
            path.AutoSave = saved.AutoSave;
        }
    }
}
