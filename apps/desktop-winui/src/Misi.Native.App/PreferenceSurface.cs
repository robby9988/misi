using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Misi.Native.Core.Protocol;
using Windows.UI;

namespace Misi.Native.App;

/// <summary>One workspace visit owns the requests, feedback and palette of its two panes.</summary>
internal abstract class PreferenceSurface : UserControl
{
    protected readonly DshApiClient Api;
    protected readonly HostSettings Settings;
    protected readonly StackPanel Sidebar = new() { Spacing = 4, Margin = new Thickness(8, 8, 8, 12) };
    protected readonly StackPanel Body = new() { Spacing = 12 };
    protected readonly Grid Header = new();
    protected readonly TextBox Search = new() { FontSize = 13, CornerRadius = new(8), MinWidth = 0 };
    protected readonly SolidColorBrush Surface = new(), Card = new(), Stroke = new(), Primary = new(),
        Secondary = new(), Accent = new(), Tint = new(), AccentText = new(), Muted = new(), Success = new(), Amber = new(), Blue = new(), Brick = new();
    protected readonly ScrollViewer Scroller = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly TextBlock _notice = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _feedback = new() { ColumnSpacing = 8, Margin = new Thickness(16, 8, 16, 8), Visibility = Visibility.Collapsed };
    private readonly ProgressRing _progress = new() { IsActive = false, Width = 26, Height = 26 };
    private readonly Button _retry = new() { Content = "刷新" };
    protected bool Dark => ActualTheme == ElementTheme.Dark;
    protected CancellationToken Token => _lifetime.Token;
    protected bool Compact { get; private set; }
    protected bool Busy { get; private set; }

    protected PreferenceSurface(DshApiClient api, int sidebarWidth, string searchHint)
    {
        Api = api;
        Settings = new(api.Rpc);
        Search.PlaceholderText = searchHint;
        AutomationProperties.SetName(Search, searchHint);
        var layout = new Grid { Background = Muted };
        var rail = new ColumnDefinition { Width = new(sidebarWidth) };
        layout.ColumnDefinitions.Add(rail);
        layout.ColumnDefinitions.Add(new());
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new());
        var side = new ScrollViewer { Content = Sidebar };
        Grid.SetRow(side, 1);
        layout.Children.Add(side);
        Scroller.Content = Body;
        Scroller.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        var main = new Grid();
        main.RowDefinitions.Add(new() { Height = GridLength.Auto });
        main.RowDefinitions.Add(new() { Height = GridLength.Auto });
        main.RowDefinitions.Add(new());
        main.Children.Add(Header);
        _feedback.ColumnDefinitions.Add(new());
        _feedback.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        _notice.Foreground = Primary;
        _feedback.Children.Add(_notice);
        Add(_feedback, _retry, 1);
        _retry.Click += async (_, _) => await RefreshAsync();
        Add(main, _feedback, 0, 1);
        Add(main, Scroller, 0, 2);
        Add(main, _progress, 0, 2);
        var panel = new Border
        {
            Background = Surface, CornerRadius = new(16), Child = main,
        };
        Add(layout, panel, 1, 1);
        Content = layout;
        Palette();
        Loaded += (_, _) => Palette();
        ActualThemeChanged += (_, _) => Palette();
        Unloaded += (_, _) => _lifetime.Cancel();
        SizeChanged += (_, e) =>
        {
            Compact = e.NewSize.Width < 680;
            rail.Width = new(Compact ? 0 : sidebarWidth);
            Grid.SetRow(side, Compact ? 0 : 1);
            Grid.SetColumn(side, Compact ? 1 : 0);
            side.MaxHeight = Compact ? Math.Min(154, e.NewSize.Height * 0.36) : double.PositiveInfinity;
            ArrangeContent(e.NewSize.Width - rail.Width.Value);
        };
    }

    protected virtual void ArrangeContent(double width) { }

    private void Palette()
    {
        void Set(SolidColorBrush brush, uint light, uint dark) => brush.Color = Paint(Dark ? dark : light);
        Set(Surface, 0xffffff, 0x191b20);
        Set(Card, 0xffffff, 0x21242b);
        Set(Stroke, 0xe9eaed, 0x2b2f38);
        Set(Primary, 0x16181d, 0xf0f2f6);
        Set(Secondary, 0x44484f, 0xc2c8d4);
        Set(Accent, 0x1684e6, 0xe53935);
        Set(Tint, 0xe9f4fe, 0x2d1a1c);
        Set(AccentText, 0x0c66b8, 0xf25b57);
        Set(Muted, 0xf6f6f7, 0x15171b);
        Set(Success, 0x337962, 0x7fc6aa);
        Set(Amber, 0xc16c32, 0xeda96e);
        Set(Blue, 0x416f9e, 0x92bce7);
        Set(Brick, 0xa74e46, 0xe28b80);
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
        FontWeight = heading ? Microsoft.UI.Text.FontWeights.Medium : Microsoft.UI.Text.FontWeights.Normal,
        LineHeight = size >= 20 ? 28 : size >= 14 ? 22 : size >= 13 ? 20 : 18,
        VerticalAlignment = VerticalAlignment.Center,
    };

    protected SolidColorBrush IconTone(string glyph) => glyph switch
    {
        "\uE8B7" or "\uE823" or "\uE787" or "\uE9D2" or "\uE7C1" or "\uE8F1" => Amber,
        "\uE716" or "\uE72D" or "\uE74C" or "\uE73E" or "\uE80A" or "\uE8CC" => Success,
        "\uEA18" or "\uE72E" or "\uE783" or "\uEA90" or "\uEB9F" => Brick,
        _ => Blue
    };

    protected Border Tray(UIElement content) => new()
    {
        Background = Muted, CornerRadius = new(20), Padding = new(8), Child = content
    };

    protected Button Segment(string text, string glyph, bool selected, Action select)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        content.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14, Foreground = IconTone(glyph) });
        content.Children.Add(Label(text, 13, selected ? Primary : Secondary, selected));
        var button = new Button
        {
            Content = content, Padding = new(8, 0, 8, 0), Height = 32, CornerRadius = new(12),
            Background = selected ? Card : null, BorderThickness = new(1), BorderBrush = selected ? Stroke : null
        };
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => select();
        return button;
    }

    protected Button Nav(string text, string glyph, Action select, bool active = false)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        line.Children.Add(new FontIcon { Glyph = glyph, FontSize = 15, Foreground = IconTone(glyph) });
        line.Children.Add(Label(text, 13, active ? Primary : Secondary));
        var button = new Button
        {
            Content = line, Height = 36, Padding = new(12, 0, 12, 0), CornerRadius = new(18),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
            Background = active ? Card : null,
            BorderThickness = new(active ? 1 : 0), BorderBrush = active ? Stroke : null,
        };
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
