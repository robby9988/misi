using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Misi.Native.App;

internal static class ShellBrand
{
    internal static FrameworkElement Create()
    {
        var mark = new Image { Height = 52, Width = 52 };
        var name = new TextBlock
        {
            Text = "Misi", CharacterSpacing = 120, HorizontalAlignment = HorizontalAlignment.Center,
        };
        var brand = new StackPanel { Spacing = 6, Children = { mark, name } };
        void Refresh()
        {
            var dark = brand.ActualTheme == ElementTheme.Dark;
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Brand", dark ? "misi-dark.png" : "misi-light.png");
            mark.Source = File.Exists(path) ? new BitmapImage(new Uri(path)) : null;
            mark.Visibility = mark.Source == null ? Visibility.Collapsed : Visibility.Visible;
            name.FontSize = mark.Source == null ? 24 : 12;
            name.Opacity = mark.Source == null ? 1 : 0.7;
        }
        brand.Loaded += (_, _) => Refresh();
        brand.ActualThemeChanged += (_, _) => Refresh();
        return brand;
    }
}
