using Misi.Native.Core.Experience;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Misi.Native.Core.Protocol;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    protected override void ArrangeContent(double width)
    {
        var gap = width < 610 ? 16 : 32;
        Body.Width = Math.Min(880, Math.Max(0, width - 8));
        Body.Padding = new(gap, width < 610 ? 16 : 40, gap, 32);
    }

    private Border SurfaceCard(UIElement child, bool selected = false) => new()
    {
        Background = selected ? Tint : Card, BorderBrush = selected ? Accent : Stroke,
        BorderThickness = new(1), Padding = new(16), CornerRadius = new(16), Child = child,
    };

    private Border Feature(string glyph, string title, string description, FrameworkElement? action = null, bool selected = false)
    {
        var row = new Grid { ColumnSpacing = 12, RowSpacing = 8 };
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new());
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.RowDefinitions.Add(new() { Height = GridLength.Auto });
        row.RowDefinitions.Add(new() { Height = GridLength.Auto });
        row.Children.Add(new Border
        {
            Width = 40, Height = 40, CornerRadius = new(12), Background = selected ? Accent : Tint,
            Child = new FontIcon { Glyph = glyph, FontSize = 18, Foreground = selected ? new SolidColorBrush(Microsoft.UI.Colors.White) : IconTone(glyph) },
        });
        var copy = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        copy.Children.Add(Label(title, 15, heading: true));
        if (description.Length > 0) copy.Children.Add(Label(description, 13, Secondary));
        Add(row, copy, 1);
        if (action != null)
        {
            Add(row, action, 2);
            row.SizeChanged += (_, e) =>
            {
                var narrow = e.NewSize.Width < 440;
                Grid.SetColumn(action, narrow ? 0 : 2);
                Grid.SetColumnSpan(action, narrow ? 3 : 1);
                Grid.SetRow(action, narrow ? 1 : 0);
                action.HorizontalAlignment = narrow ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
            };
        }
        return SurfaceCard(row, selected);
    }

    private Button Command(string text, Func<Task> action, bool primary = false)
    {
        var button = new Button { Content = text, CornerRadius = new(10), Padding = new(16, 8, 16, 8),
            BorderThickness = new(0), Background = Muted, Foreground = Primary };
        if (primary)
        {
            button.Background = AccentText;
            button.Foreground = new SolidColorBrush(Microsoft.UI.Colors.White);
        }
        AutomationProperties.SetName(button, text);
        button.Click += async (_, _) => await RunAsync(() => Request(action));
        return button;
    }

    private Button ConfirmButton(string title, string detail, Func<Task> action, bool primary = false) =>
        Command(title, async () =>
        {
            var dialog = new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = ActualTheme,
                Title = title, Content = detail, PrimaryButtonText = "确认", CloseButtonText = "取消" };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && !Token.IsCancellationRequested)
                await action();
        }, primary);

    private async Task OfferBundle(string name, string title, string description, string glyph, ExtensionCatalog? known = null)
    {
        var catalog = known ?? await Settings.ExtensionsAsync(Api.Mux, Token);
        var bundle = catalog.Bundles.FirstOrDefault(item => item.Name == name);
        if (bundle == null || !catalog.CanManage || !bundle.CanToggle || bundle.Enabled)
        {
            Body.Children.Add(Feature(glyph, title, bundle?.Enabled == true
                ? "服务尚未就绪，请重启应用后刷新。" : "请在扩展中检查安装状态与管理权限。"));
            return;
        }
        var enable = ConfirmButton("启用" + title, description, async () =>
        {
            var result = await Settings.SetExtensionAsync(Api.Mux, bundle, true, Token);
            if (result == "applied")
            {
                var latest = await Settings.ExtensionsAsync(Api.Mux, Token);
                if (latest.Bundles.Any(item => item.Name == name && item.Enabled)) await LoadAsync();
                else Notice(AppStrings.Current[AppStringKeys.NativeExtensionActivationUnconfirmedRefreshToCheck], true);
            }
            else Notice(result == "restart-required" ? "重启后生效" : "启用未完成，请检查扩展状态", true);
        }, true);
        Body.Children.Add(Feature(glyph, title, description, enable));
    }
}
