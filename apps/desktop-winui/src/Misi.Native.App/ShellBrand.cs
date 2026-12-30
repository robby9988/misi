using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Misi.Native.Core.Experience;

namespace Misi.Native.App;

internal static class ShellBrand
{
    private static readonly Dictionary<string, BitmapImage?> BrandBitmapCache = new(StringComparer.OrdinalIgnoreCase);

    private static BitmapImage? CachedBrandBitmap(string path)
    {
        if (BrandBitmapCache.TryGetValue(path, out var cached)) return cached;
        var bitmap = File.Exists(path) ? new BitmapImage(new Uri(path)) : null;
        BrandBitmapCache[path] = bitmap;
        return bitmap;
    }

    /// <summary>Shows the brand mark next to the home heading or the compact sidebar name.</summary>
    internal static FrameworkElement Create(bool compact = false)
    {
        var fallbackBack = new SolidColorBrush();
        var fallbackStroke = new SolidColorBrush();
        var inkBrush = new SolidColorBrush();
        var mutedBrush = new SolidColorBrush();

        var markSize = compact ? 24d : 46d;
        var compactMark = new BitmapIcon
        {
            Width = markSize, Height = markSize, ShowAsMonochrome = true, Opacity = 0.72,
            Foreground = mutedBrush,
            Visibility = Visibility.Collapsed,
        };
        var mark = new Image
        {
            Width = markSize,
            Height = markSize,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var fallback = new Border
        {
            Width = markSize,
            Height = markSize,
            CornerRadius = new CornerRadius(compact ? 6 : 10),
            Background = fallbackBack,
            BorderBrush = fallbackStroke,
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            Child = new TextBlock
            {
                Text = "M",
                FontSize = compact ? 12 : 17,
                FontWeight = FontWeights.Medium,
                Foreground = inkBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        var emblem = new Grid
        {
            Width = markSize,
            Height = markSize,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { mark, compactMark, fallback },
        };

        var name = new TextBlock
        {
            Text = "Misi",
            FontSize = 16,
            FontWeight = FontWeights.Medium,
            CharacterSpacing = -16,
            Foreground = inkBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var brand = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = compact ? HorizontalAlignment.Left : HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { emblem },
        };

        if (compact) brand.Children.Add(name);

        void Refresh()
        {
            var dark = brand.ActualTheme == ElementTheme.Dark;
            var palette = NativeThemePalette.For(dark);
            fallbackBack.Color = NativeMotion.FromRgb(palette.Tray);
            fallbackStroke.Color = NativeMotion.FromRgb(palette.Line);
            inkBrush.Color = NativeMotion.FromRgb(palette.Ink);
            mutedBrush.Color = NativeMotion.FromRgb(palette.Muted);

            var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Brand", dark ? "misi-dark.png" : "misi-light.png");
            compactMark.Visibility = Visibility.Collapsed;
            var bitmap = CachedBrandBitmap(path);
            if (compact && bitmap is not null)
            {
                var uri = new Uri(path);
                if (compactMark.UriSource != uri) compactMark.UriSource = uri;
                compactMark.Visibility = Visibility.Visible;
                mark.Visibility = fallback.Visibility = Visibility.Collapsed;
            }
            else if (bitmap is not null)
            {
                mark.Source = bitmap;
                mark.Visibility = Visibility.Visible;
                fallback.Visibility = Visibility.Collapsed;
            }
            else
            {
                mark.Source = null;
                mark.Visibility = Visibility.Collapsed;
                fallback.Visibility = Visibility.Visible;
            }
        }

        brand.Loaded += (_, _) => Refresh();
        brand.ActualThemeChanged += (_, _) => Refresh();
        if (!compact) NativeMotion.AttachInteractiveLift(emblem, -1.5f);
        return brand;
    }
}
