using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Misi.Native.Core.Protocol;
using Windows.Storage.Streams;

namespace Misi.Native.App;

/// <summary>Renders manifest artwork as an image. External URLs never leave the application.</summary>
internal static class ExtensionIconFactory
{
    internal static FrameworkElement Create(ExtensionBundle bundle, bool dark)
    {
        var brand = bundle.Official ? bundle.Name switch
        {
            "@deepseek-ai/dsh-office-frame-forwarding-bundle" => "ext-01-word-assistant-96.png",
            "@deepseek-ai/dsh-experimental-voice-input-bundle" => "ext-06-meeting-notes-96.png",
            "@deepseek-ai/dsh-experimental-session-search" => "ext-07-web-research-96.png",
            _ => null,
        } : null;
        if (brand is not null)
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Brand", brand);
            if (File.Exists(path)) return new Image { Source = new BitmapImage(new Uri(path)), Width = 32, Height = 32 };
        }
        var tile = new Grid { Width = 40, Height = 40 };
        var fallback = new FontIcon { Glyph = "\uE74C", FontSize = 18 };
        tile.Children.Add(fallback);
        if (bundle.Icon is { } icon) _ = LoadAsync(tile, fallback, icon);
        return tile;
    }

    private static async Task LoadAsync(Grid tile, FontIcon fallback, string icon)
    {
        var separator = icon.IndexOf(',');
        if (separator < 0) return;
        var mime = icon[..separator];
        if (mime is not ("data:image/svg+xml;base64" or "data:image/png;base64" or "data:image/jpeg;base64")) return;
        try
        {
            var bytes = Convert.FromBase64String(icon[(separator + 1)..]);
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream))
            {
                writer.WriteBytes(bytes);
                await writer.StoreAsync();
                writer.DetachStream();
            }
            stream.Seek(0);
            ImageSource source;
            if (mime == "data:image/svg+xml;base64")
            {
                var svg = new SvgImageSource { RasterizePixelWidth = 48, RasterizePixelHeight = 48 };
                if (await svg.SetSourceAsync(stream) != SvgImageSourceLoadStatus.Success) return;
                source = svg;
            }
            else
            {
                var bitmap = new BitmapImage { DecodePixelWidth = 48 };
                await bitmap.SetSourceAsync(stream);
                source = bitmap;
            }
            tile.Children.Add(new Image { Source = source, Width = 22, Height = 22, Stretch = Stretch.Uniform });
            fallback.Visibility = Visibility.Collapsed;
        }
        catch (Exception)
        {
            // An unreadable package icon keeps the native extension glyph.
            fallback.Visibility = Visibility.Visible;
        }
    }
}
