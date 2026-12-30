using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Misi.Native.Core.Experience;
using Misi.Native.Core.Protocol;
using Windows.UI;

namespace Misi.Native.App;

/// <summary>One workspace visit owns the requests, feedback and palette of its two panes.</summary>
internal abstract class PreferenceSurface : UserControl
{
    protected readonly DshApiClient Api;
    protected readonly HostSettings Settings;
    protected readonly StackPanel Sidebar = new() { Spacing = 6, Margin = new Thickness(10, 10, 10, 16) };
    protected readonly StackPanel Body = new() { Spacing = 12 };
    protected readonly Grid Header = new();
    protected readonly TextBox Search = new() { FontSize = 14, CornerRadius = new(10), MinWidth = 0, MinHeight = 36 };
    protected readonly SolidColorBrush Surface = new(), Card = new(), Stroke = new(), Primary = new(),
        Secondary = new(), MutedText = new(), Accent = new(), PrimaryAction = new(), Danger = new(),
        Tint = new(), AccentText = new(), Muted = new(), Success = new(), Amber = new(), Blue = new(), Brick = new(),
        BlueTint = new(), GreenTint = new(), AmberTint = new(), BrickTint = new();
    protected readonly ScrollViewer Scroller;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly TextBlock _notice = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _feedback = new() { ColumnSpacing = 8, Margin = new Thickness(16, 8, 16, 8), Visibility = Visibility.Collapsed };
    private readonly ProgressRing _progress = new() { IsActive = false, Width = 26, Height = 26 };
    private readonly Button _retry = new() { Content = "刷新" };
    protected bool Dark => ActualTheme == ElementTheme.Dark;
    protected CancellationToken Token => _lifetime.Token;
    protected bool Compact { get; private set; }
    protected bool Busy { get; private set; }

    protected PreferenceSurface(DshApiClient api, int sidebarWidth, string searchHint, ScrollViewer? sharedScroller = null)
    {
        Api = api;
        Settings = new(api.Rpc);
        Search.PlaceholderText = searchHint;
        AutomationProperties.SetName(Search, searchHint);
        Scroller = sharedScroller ?? new ScrollViewer { Content = Body, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var main = new Grid();
        main.RowDefinitions.Add(new() { Height = GridLength.Auto });
        main.RowDefinitions.Add(new() { Height = GridLength.Auto });
        main.RowDefinitions.Add(new());
        main.Children.Add(Header);
        _feedback.ColumnDefinitions.Add(new());
        _feedback.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        _notice.Foreground = Primary;
        _feedback.Children.Add(_notice);
        NativeStyles.ApplySecondary(_retry);
        _retry.MinHeight = 28;
        _retry.Padding = new Thickness(10, 4, 10, 4);
        Add(_feedback, _retry, 1);
        _retry.Click += async (_, _) => await RefreshAsync();
        Add(main, _feedback, 0, 1);
        Add(main, sharedScroller == null ? Scroller : Body, 0, 2);
        Add(main, _progress, 0, 2);
        Palette();
        Loaded += (_, _) => Palette();
        ActualThemeChanged += (_, _) => Palette();
        Unloaded += (_, _) => _lifetime.Cancel();
        if (sharedScroller != null)
        {
            Content = main;
            return;
        }

        var layout = new Grid();
        var rail = new ColumnDefinition { Width = new(sidebarWidth) };
        layout.ColumnDefinitions.Add(rail);
        layout.ColumnDefinitions.Add(new());
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new());
        var side = new ScrollViewer
        {
            Content = Sidebar, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Visibility = sidebarWidth == 0 ? Visibility.Collapsed : Visibility.Visible,
        };
        Grid.SetRow(side, 1);
        layout.Children.Add(side);
        var panel = new Border
        {
            Background = Surface, CornerRadius = new(18), BorderBrush = Stroke, BorderThickness = new(1), Child = main,
        };
        Add(layout, panel, 1, 1);
        Content = layout;
        SizeChanged += (_, e) =>
        {
            Compact = e.NewSize.Width < 680;
            rail.Width = new(Compact ? 0 : sidebarWidth);
            Grid.SetRow(side, Compact ? 0 : 1);
            Grid.SetColumn(side, Compact ? 1 : 0);
            side.MaxHeight = Compact ? Math.Min(154, e.NewSize.Height * 0.36) : double.PositiveInfinity;
            ArrangeContent(Math.Max(0, e.NewSize.Width - rail.Width.Value - 2));
        };
    }

    protected virtual void ArrangeContent(double width) { }

    protected sealed class FilterPanel : Panel
    {
        protected override Windows.Foundation.Size MeasureOverride(Windows.Foundation.Size available)
        {
            foreach (var item in Children) item.Measure(available);
            return LayoutItems(available.Width, false);
        }

        protected override Windows.Foundation.Size ArrangeOverride(Windows.Foundation.Size finalSize)
        {
            LayoutItems(finalSize.Width, true);
            return finalSize;
        }

        private Windows.Foundation.Size LayoutItems(double width, bool arrange)
        {
            double left = 0, top = 0, height = 0, used = 0;
            foreach (var item in Children)
            {
                var size = item.DesiredSize;
                if (left > 0 && left + size.Width > width)
                {
                    top += height + 4;
                    left = height = 0;
                }
                if (arrange) item.Arrange(new Windows.Foundation.Rect(left, top, size.Width, size.Height));
                used = Math.Max(used, left + size.Width);
                left += size.Width + 4;
                height = Math.Max(height, size.Height);
            }
            return new(used, top + height);
        }
    }

    protected void BuildCatalogHeader(TextBlock title, Panel filters, Button refresh, Button create,
        ContentControl? editorActions = null)
    {
        Header.MaxWidth = Scroller.MaxWidth;
        Header.RowSpacing = 12;
        Header.ColumnSpacing = 12;
        Header.ColumnDefinitions.Add(new());
        Header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        for (int i = 0; i < 3; i++) Header.RowDefinitions.Add(new() { Height = GridLength.Auto });
        Header.Children.Add(title);
        var commands = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right, Children = { refresh, create },
        };
        Add(Header, commands, 1);
        if (editorActions != null) Add(Header, editorActions, 1);
        filters.HorizontalAlignment = HorizontalAlignment.Left;
        filters.VerticalAlignment = VerticalAlignment.Center;
        Add(Header, filters, 0, 1);
        Add(Header, Search, 1, 1);
        Header.SizeChanged += (_, e) =>
        {
            bool stack = e.NewSize.Width < 680;
            Grid.SetColumnSpan(filters, stack ? 2 : 1);
            Grid.SetRow(Search, stack ? 2 : 1);
            Grid.SetColumn(Search, stack ? 0 : 1);
            Grid.SetColumnSpan(Search, stack ? 2 : 1);
            Search.Width = stack ? double.NaN : 240;
            Search.HorizontalAlignment = stack ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
        };
    }

    protected void ArrangeCatalog(double width)
    {
        double inset = width < 560 ? 14 : 28;
        Header.Padding = new(inset, 20, inset, 0);
        Scroller.Padding = new(inset, 4, inset, 28);
    }

    private void Palette()
    {
        var p = NativeThemePalette.For(Dark);
        byte tintAlpha = Dark ? (byte)52 : (byte)30;
        Surface.Color = Paint(p.Surface);
        Card.Color = Paint(p.Card);
        Stroke.Color = Paint(p.Line);
        Primary.Color = Paint(p.Ink);
        Secondary.Color = Paint(p.Secondary);
        MutedText.Color = Paint(p.Muted);
        Accent.Color = Paint(p.Accent);
        PrimaryAction.Color = Paint(p.PrimaryAction);
        Danger.Color = Paint(p.Danger);
        Tint.Color = Paint(p.Tint);
        AccentText.Color = Paint(Dark ? p.FocusVisual : p.PaperAccent);
        Muted.Color = Paint(p.Tray);
        Success.Color = Paint(p.Positive);
        Amber.Color = Paint(p.OrangeIcon);
        Blue.Color = Paint(p.BlueIcon);
        Brick.Color = Paint(p.BrickIcon);
        BlueTint.Color = NativeMotion.FromRgb(p.BlueIcon, tintAlpha);
        GreenTint.Color = NativeMotion.FromRgb(p.GreenIcon, tintAlpha);
        AmberTint.Color = NativeMotion.FromRgb(p.OrangeIcon, tintAlpha);
        BrickTint.Color = NativeMotion.FromRgb(p.BrickIcon, tintAlpha);
    }

    protected static Color Paint(uint rgb) => Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    protected static void Add(Grid grid, FrameworkElement child, int column, int row = 0)
    {
        Grid.SetColumn(child, column);
        Grid.SetRow(child, row);
        grid.Children.Add(child);
    }

    protected TextBlock Label(string text, double size = 13, Brush? color = null, bool heading = false) => new()
    {
        Text = text, FontSize = size, Foreground = color ?? Primary, TextWrapping = TextWrapping.Wrap,
        FontWeight = heading ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
        LineHeight = size >= 20 ? size + 8 : size >= 14 ? 22 : size >= 13 ? 20 : 18,
        VerticalAlignment = VerticalAlignment.Center,
    };

    protected SolidColorBrush IconTone(string glyph) => glyph switch
    {
        "\uE8B7" or "\uE823" or "\uE787" or "\uE9D2" or "\uE7C1" or "\uE8F1" => Amber,
        "\uE716" or "\uE72D" or "\uE74C" or "\uE73E" or "\uE80A" or "\uE8CC" => Success,
        "\uEA18" or "\uE72E" or "\uE783" or "\uEA90" or "\uEB9F" => Brick,
        _ => Blue
    };

    protected SolidColorBrush IconTint(string glyph) => glyph switch
    {
        "\uE8B7" or "\uE823" or "\uE787" or "\uE9D2" or "\uE7C1" or "\uE8F1" => AmberTint,
        "\uE716" or "\uE72D" or "\uE74C" or "\uE73E" or "\uE80A" or "\uE8CC" => GreenTint,
        "\uEA18" or "\uE72E" or "\uE783" or "\uEA90" or "\uEB9F" => BrickTint,
        _ => BlueTint
    };

    protected Border IconTile(string glyph, double boxSize = 28, double glyphSize = 14, double radius = 8) =>
        NativeMotion.CreateDuotoneIconTile(glyph, IconTone(glyph), IconTint(glyph), null, boxSize, glyphSize, radius);

    protected Border EmptyStateCard(string glyph, string title, string detail, string? resetLabel = null, Action? onReset = null)
    {
        var stack = new StackPanel
        {
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(20, 24, 20, 24),
        };
        var icon = IconTile(glyph, 36, 18, 10);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        stack.Children.Add(icon);
        var heading = Label(title, 15, Primary, heading: true);
        heading.HorizontalAlignment = HorizontalAlignment.Center;
        stack.Children.Add(heading);
        if (detail.Length > 0)
        {
            var note = Label(detail, 13, MutedText);
            note.HorizontalAlignment = HorizontalAlignment.Center;
            note.TextAlignment = TextAlignment.Center;
            stack.Children.Add(note);
        }
        if (!string.IsNullOrWhiteSpace(resetLabel) && onReset is not null)
        {
            var action = NativeStyles.ApplySecondary(new Button
            {
                Content = resetLabel,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 6, 14, 6),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 4, 0, 0),
            });
            AutomationProperties.SetName(action, resetLabel);
            action.Click += (_, _) => onReset();
            stack.Children.Add(action);
        }
        return new Border
        {
            Background = Card,
            BorderBrush = Stroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Child = stack,
        };
    }

    protected Border Tray(UIElement content) => new()
    {
        Background = Muted, CornerRadius = new(16), Padding = new(8), Child = content
    };

    protected Button Segment(string text, string glyph, bool selected, Action select)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        content.Children.Add(new FontIcon { Glyph = glyph, FontSize = 13.5, Foreground = IconTone(glyph) });
        var label = Label(text, 13, selected ? Primary : Secondary, selected);
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(label, FontNumeralAlignment.Tabular);
        content.Children.Add(label);
        var button = new Button
        {
            Content = content,
            Padding = new Thickness(8, 0, 8, 0),
            Height = 32,
            MinHeight = 32,
            CornerRadius = new CornerRadius(8),
        };
        if (selected) NativeStyles.ApplySelectedPill(button);
        else NativeStyles.ApplyGhost(button);
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => select();
        return button;
    }

    protected Button Nav(string text, string glyph, Action select, bool active = false)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        line.Children.Add(new FontIcon { Glyph = glyph, FontSize = 15, Foreground = IconTone(glyph) });
        line.Children.Add(Label(text, 13, active ? Primary : Secondary, active));
        var button = new Button
        {
            Content = line,
            Height = 40,
            MinHeight = 40,
            Padding = new Thickness(8, 0, 8, 0),
            CornerRadius = new CornerRadius(10),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
        };
        if (active) NativeStyles.ApplySelectedPill(button);
        else NativeStyles.ApplyGhost(button);
        button.Click += (_, _) => select();
        AutomationProperties.SetName(button, text);
        return button;
    }

    public bool FocusSearch()
    {
        if (!IsLoaded || !Search.Focus(FocusState.Keyboard)) return false;
        Search.SelectAll();
        return true;
    }

    protected void Notice(string message, bool retry = false)
    {
        _notice.Text = message;
        _retry.Visibility = retry ? Visibility.Visible : Visibility.Collapsed;
        _feedback.Visibility = message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public Task RefreshAsync() => RunAsync(LoadAsync);
    protected abstract Task LoadAsync();

    protected async Task RunAsync(Func<Task> operation)
    {
        if (Busy || Token.IsCancellationRequested) return;
        Busy = true;
        Notice("");
        _progress.IsActive = true;
        IsEnabled = false;
        try { await operation(); }
        catch (OperationCanceledException) when (Token.IsCancellationRequested) { }
        catch (Exception)
        {
            if (!Token.IsCancellationRequested) Notice("无法确认当前状态，请刷新后重试", true);
        }
        finally
        {
            IsEnabled = true;
            _progress.IsActive = false;
            Busy = false;
        }
    }
}
