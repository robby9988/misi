using Misi.Native.Core.Experience;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Misi.Native.Core.Protocol;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private Border SectionTray(string? heading, string? subtitle, params UIElement[] children)
    {
        var inner = new StackPanel { Spacing = 12 };
        if (!string.IsNullOrWhiteSpace(heading) || !string.IsNullOrWhiteSpace(subtitle))
        {
            var top = new StackPanel { Spacing = 4, Margin = new Thickness(8, 4, 8, 4) };
            if (!string.IsNullOrWhiteSpace(heading)) top.Children.Add(Label(heading, 16, Primary, heading: true));
            if (!string.IsNullOrWhiteSpace(subtitle)) top.Children.Add(Label(subtitle, 13, MutedText));
            inner.Children.Add(top);
        }
        foreach (var child in children) inner.Children.Add(child);
        return Tray(inner);
    }

    private static ScrollViewer ActionBar(params FrameworkElement[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var button in buttons) row.Children.Add(button);
        return new ScrollViewer
        {
            Content = row,
            HorizontalScrollMode = ScrollMode.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
    }

    private Border EmptyCard(
        string glyph,
        string title,
        string detail,
        string? primaryLabel = null,
        Action? primaryAction = null,
        string? secondaryLabel = null,
        Action? secondaryAction = null)
    {
        var stack = new StackPanel
        {
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(24, 24, 24, 24),
            MaxWidth = 520,
        };
        var tile = IconTile(glyph, 40, 20, 12);
        tile.HorizontalAlignment = HorizontalAlignment.Center;
        stack.Children.Add(tile);
        var titleBlock = Label(title, 16, Primary, heading: true);
        titleBlock.HorizontalAlignment = HorizontalAlignment.Center;
        titleBlock.TextAlignment = TextAlignment.Center;
        stack.Children.Add(titleBlock);
        if (detail.Length > 0)
        {
            var detailBlock = Label(detail, 13, MutedText);
            detailBlock.HorizontalAlignment = HorizontalAlignment.Center;
            detailBlock.TextAlignment = TextAlignment.Center;
            stack.Children.Add(detailBlock);
        }
        if (!string.IsNullOrWhiteSpace(primaryLabel) && primaryAction is not null
            || !string.IsNullOrWhiteSpace(secondaryLabel) && secondaryAction is not null)
        {
            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 6, 0, 0),
            };
            if (!string.IsNullOrWhiteSpace(primaryLabel) && primaryAction is not null)
            {
                var btn = NativeStyles.ApplyPrimary(new Button
                {
                    Content = primaryLabel,
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(14, 6, 14, 6),
                });
                AutomationProperties.SetName(btn, primaryLabel);
                btn.Click += (_, _) => primaryAction();
                actions.Children.Add(btn);
            }
            if (!string.IsNullOrWhiteSpace(secondaryLabel) && secondaryAction is not null)
            {
                var btn = NativeStyles.ApplySecondary(new Button
                {
                    Content = secondaryLabel,
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(14, 6, 14, 6),
                });
                AutomationProperties.SetName(btn, secondaryLabel);
                btn.Click += (_, _) => secondaryAction();
                actions.Children.Add(btn);
            }
            stack.Children.Add(actions);
        }
        return Tray(new Border
        {
            Background = Card,
            BorderBrush = Stroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Child = stack,
        });
    }

    private Border MetricStrip(params (string Title, string Value, string Glyph)[] items)
    {
        var grid = new Grid { ColumnSpacing = 6, RowSpacing = 6 };
        for (int i = 0; i < items.Length; i++)
        {
            grid.ColumnDefinitions.Add(new());
            var (title, value, glyph) = items[i];
            var cardContent = new StackPanel { Spacing = 8 };
            var head = new Grid();
            head.Children.Add(Label(title, 12.5, MutedText));
            var badge = IconTile(glyph, 24, 13, 6);
            badge.HorizontalAlignment = HorizontalAlignment.Right;
            head.Children.Add(badge);
            cardContent.Children.Add(head);
            cardContent.Children.Add(NativeMotion.CreateOpticalNumeral(value, 28, Primary, MutedText, lightCore: true));
            var card = SurfaceCard(cardContent);
            NativeMotion.AttachInteractiveLift(card, -1.5f);
            Add(grid, card, i);
        }
        grid.SizeChanged += (_, e) =>
        {
            var stackVertical = e.NewSize.Width < 520;
            grid.RowDefinitions.Clear();
            for (int r = 0; r < (stackVertical ? items.Length : 1); r++)
                grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            for (int i = 0; i < grid.Children.Count; i++)
            {
                var child = (FrameworkElement)grid.Children[i];
                Grid.SetColumn(child, stackVertical ? 0 : i);
                Grid.SetColumnSpan(child, stackVertical ? items.Length : 1);
                Grid.SetRow(child, stackVertical ? i : 0);
            }
        };
        return Tray(grid);
    }

    private Border SurfaceCard(UIElement child, bool selected = false) => new()
    {
        Background = selected ? Tint : Card, BorderBrush = selected ? PrimaryAction : Stroke,
        BorderThickness = new(1), Padding = new(16), CornerRadius = new(14), Child = child,
    };

    private Border Feature(string glyph, string title, string description, FrameworkElement? action = null, bool selected = false)
    {
        var row = new Grid { ColumnSpacing = 12, RowSpacing = 8 };
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new());
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.RowDefinitions.Add(new() { Height = GridLength.Auto });
        row.RowDefinitions.Add(new() { Height = GridLength.Auto });
        row.Children.Add(selected
            ? new Border
            {
                Width = 36, Height = 36, CornerRadius = new(10), Background = PrimaryAction,
                Child = new FontIcon { Glyph = glyph, FontSize = 17, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) },
            }
            : IconTile(glyph, 36, 17, 10));
        var copy = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        copy.Children.Add(Label(title, 15, heading: true));
        if (description.Length > 0) copy.Children.Add(Label(description, 13, MutedText));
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

    private Button Command(string text, Func<Task> action, bool primary = false, bool destructive = false)
    {
        var button = new Button
        {
            Content = text,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 6, 14, 6),
        };
        if (destructive) NativeStyles.ApplyDanger(button);
        else if (primary) NativeStyles.ApplyPrimary(button);
        else NativeStyles.ApplySecondary(button);
        AutomationProperties.SetName(button, text);
        button.Click += async (_, _) => await RunAsync(() => Request(action));
        return button;
    }

    private Button ConfirmButton(string title, string detail, Func<Task> action, bool primary = false, bool destructive = false) =>
        Command(title, async () =>
        {
            var dialog = new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = ActualTheme,
                Title = title, Content = detail, PrimaryButtonText = "确认", CloseButtonText = "取消" };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && !Token.IsCancellationRequested)
                await action();
        }, primary, destructive);

    private async Task OfferBundle(string name, string title, string description, string glyph, ExtensionCatalog? known = null)
    {
        var catalog = known ?? await Settings.ExtensionsAsync(Api.Mux, Token);
        var bundle = catalog.Bundles.FirstOrDefault(item => item.Name == name);
        if (bundle == null || !catalog.CanManage || !bundle.CanToggle || bundle.Enabled)
        {
            Body.Children.Add(Feature(glyph, title, bundle?.Enabled == true
                ? "已开启，服务尚未就绪。请退出并重新打开 Misi。" : "请在扩展中检查安装状态与管理权限。"));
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
            else if (result == "restart-required")
            {
                await LoadAsync();
                Notice($"已保存“{title}”设置，重启 Misi 后生效");
            }
            else Notice("启用未完成，请检查扩展状态", true);
        }, true);
        Body.Children.Add(Feature(glyph, title, description, enable));
    }
}
