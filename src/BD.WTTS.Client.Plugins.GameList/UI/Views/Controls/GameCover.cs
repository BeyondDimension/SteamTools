using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace BD.WTTS.UI.Views.Controls;

/// <summary>The list templates share a single decoded placeholder while a cover is realized.</summary>
public static class GameCover
{
    static WeakReference<Bitmap>? placeholder;

    // Avalonia creates all these templates on its UI thread. Image borrows the bitmap,
    // whereas Image2 owns and disposes every fallback it decodes from an asset URI.
    public static Bitmap Placeholder
    {
        get
        {
            if (placeholder != null && placeholder.TryGetTarget(out var shared))
                return shared;

            using var png = AssetLoader.Open(new Uri("avares://BD.WTTS.Client.Plugins.GameList/UI/Assets/defaultappimage.png"));
            var bitmap = new Bitmap(png);
            placeholder = new(bitmap);
            return bitmap;
        }
    }
}
