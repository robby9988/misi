using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Misi.Native.Core.Experience;
using Misi.Native.Core.Protocol;
using Windows.UI;

namespace Misi.Native.App;

public sealed partial class MainWindow
{
    private readonly SolidColorBrush _blueIcon = new();
    private readonly SolidColorBrush _greenIcon = new();
    private readonly SolidColorBrush _orangeIcon = new();
    private readonly SolidColorBrush _brickIcon = new();

    private SolidColorBrush ShellTone(string glyph) => glyph switch
    {
        "\uE8B7" or "\uE787" or "\uE823" => _orangeIcon,
        "\uE710" or "\uE73E" => _greenIcon,
        "\uEA18" => _brickIcon,
        _ => _blueIcon
    };

    private readonly SolidColorBrush _canvasBrush = new();
    private readonly SolidColorBrush _railBrush = new();
    private readonly SolidColorBrush _surfaceBrush = new();
    private readonly SolidColorBrush _cardBrush = new();
    private readonly SolidColorBrush _lineBrush = new();
    private readonly SolidColorBrush _outlineBrush = new();
    private readonly SolidColorBrush _inkBrush = new();
    private readonly SolidColorBrush _secondaryBrush = new();
    private readonly SolidColorBrush _mutedBrush = new();
    private readonly SolidColorBrush _accentBrush = new();
    private readonly SolidColorBrush _tintBrush = new();
    private readonly SolidColorBrush _washBrush = new();
    private readonly SolidColorBrush _clearBrush = new(Colors.Transparent);
    private readonly ContentControl _pageHost = new()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        VerticalContentAlignment = VerticalAlignment.Stretch, Visibility = Visibility.Collapsed,
    };
    private readonly SplitView _workspaceView = new() { OpenPaneLength = 216, CompactPaneLength = 0 };
    private readonly Grid _conversation = new();
    private readonly Grid _chatBody = new();
    private readonly Grid DocumentHost = new() { Visibility = Visibility.Collapsed };
    private readonly ColumnDefinition _documentColumn = new() { Width = new GridLength(0) };
    private readonly ColumnDefinition _chatColumn = new();
    private readonly TextBlock _sessionHeading = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly ProgressRing _startupProgress = new() { Width = 16, Height = 16, IsActive = true };
    private readonly TextBlock _startupLabel = new() { FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _startupBanner = new() { ColumnSpacing = 8 };
    private readonly TextBlock _notice = new()
    {
        Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 0, 12, 6),
    };
    private readonly StackPanel _intro = new() { Spacing = 16 };
    private readonly StackPanel _suggestions = new() { Orientation = Orientation.Horizontal, Spacing = 28 };
    private readonly StackPanel _composerGroup = new() { Spacing = 28, MaxWidth = 780 };
    private readonly ScrollViewer _composerViewport = new();
    private readonly RowDefinition _historyRow = new();
    private readonly RowDefinition _inputRow = new();
    private readonly FontIcon _themeIcon = new();
    private readonly Button _themeButton = new();
    private readonly Button _openDocument = new();
    // Four chips at Spacing 12 plus the card padding, measured from the rendered row.
    private const double SuggestionRowMinimum = 470;
    private bool _documentVisible;
    private bool _narrow;
    private bool _ready;

    private void RefreshShellColors()
    {
        bool dark = _rootGrid.ActualTheme == ElementTheme.Dark;
        Color Tone(uint light, uint night)
        {
            uint value = dark ? night : light;
            return Color.FromArgb(255, (byte)(value >> 16), (byte)(value >> 8), (byte)value);
        }
        _blueIcon.Color = Tone(0x416F9E, 0x92BCE7);
        _greenIcon.Color = Tone(0x337962, 0x7FC6AA);
        _orangeIcon.Color = Tone(0xB5612A, 0xEDA96E);
        _brickIcon.Color = Tone(0xA74E46, 0xE28B80);
        _canvasBrush.Color = Tone(0xF6F6F7, 0x121316);
        _railBrush.Color = Tone(0xFFFFFF, 0x1A1C21);
        _surfaceBrush.Color = Tone(0xFFFFFF, 0x191B20);
        _cardBrush.Color = Tone(0xFFFFFF, 0x21242B);
        _lineBrush.Color = Tone(0xE9EAED, 0x2B2F38);
        _outlineBrush.Color = Tone(0xD7D0C3, 0x3A404D);
        _inkBrush.Color = Tone(0x16181D, 0xF0F2F6);
        _secondaryBrush.Color = Tone(0x42464D, 0xC2C8D4);
        _mutedBrush.Color = Tone(0x6A7180, 0x9AA3B4);
        _accentBrush.Color = Tone(0x1684E6, 0xE53935);
        _tintBrush.Color = Tone(0xE9F4FE, 0x2D1A1C);
        _washBrush.Color = Tone(0xEDEEF0, 0x272B34);
        _themeIcon.Glyph = dark ? "\uE708" : "\uE706";
        LabelShellControl(_themeButton, T(AppStringKeys.NavTheme));
        AppWindow.TitleBar.ButtonForegroundColor = _secondaryBrush.Color;
        AppWindow.TitleBar.ButtonHoverForegroundColor = _inkBrush.Color;
        AppWindow.TitleBar.ButtonHoverBackgroundColor = _washBrush.Color;
    }

    private async Task ToggleThemeAsync()
    {
        var preference = _rootGrid.ActualTheme == ElementTheme.Dark ? "light" : "dark";
        _rootGrid.RequestedTheme = preference == "dark" ? ElementTheme.Dark : ElementTheme.Light;
        if (_rpc == null) return;
        _themeButton.IsEnabled = false;
        try
        {
            var settings = new HostSettings(_rpc);
            var current = await settings.AppearanceAsync(_windowLifetime.Token);
            if (current.Writable)
                ApplyAppearance(await settings.SaveAppearanceAsync(current with { Preference = preference }, _windowLifetime.Token));
            else ShellNotice("当前设置为只读，主题仅在此窗口生效");
        }
        catch (OperationCanceledException) when (_windowLifetime.IsCancellationRequested) { }
        catch (Exception) { ShellNotice("主题已切换，保存失败。请在设置中重试"); }
        finally { _themeButton.IsEnabled = true; }
    }

    private static void LabelShellControl(FrameworkElement control, string label)
    {
        AutomationProperties.SetName(control, label);
        ToolTipService.SetToolTip(control, label);
    }

    private Button ShellButton(string glyph, string label, Action? action = null, bool showText = false, Button? target = null)
    {
        var button = target ?? new Button();
        button.Background = _clearBrush;
        button.Foreground = _secondaryBrush;
        button.BorderThickness = new Thickness(0);
        button.CornerRadius = new CornerRadius(8);
        button.Padding = new Thickness(showText ? 8 : 0, 0, showText ? 8 : 0, 0);
        button.Height = 32;
        button.MinHeight = button.MinWidth = 0;
        var icon = new FontIcon { Glyph = glyph, FontSize = showText ? 14 : 16 };
        if (showText)
        {
            icon.Foreground = ShellTone(glyph);
            button.Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children = { icon, new TextBlock { Text = label, FontSize = 13 } },
            };
        }
        else
        {
            button.Width = 32;
            button.Content = icon;
        }
        LabelShellControl(button, label);
        if (action != null) button.Click += (_, _) => action();
        return button;
    }

    private void BuildLayout()
    {
        _rootGrid.Background = _canvasBrush;
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(36) });
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _rootGrid.RowDefinitions.Add(new RowDefinition());
        var drag = new Grid { Background = _clearBrush, Margin = new Thickness(144, 0, 144, 0) };
        _rootGrid.Children.Add(drag);
        _rootGrid.Children.Add(BuildTitleBar());
        BuildRecoveryBanner();
        _notice.Tapped += (_, _) => _notice.Visibility = Visibility.Collapsed;
        var topBanners = new StackPanel { Children = { _notice, _recoveryBanner } };
        Grid.SetRow(topBanners, 1);
        _rootGrid.Children.Add(topBanners);
        var body = new Grid { Margin = new Thickness(0, 0, 8, 8) };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
        body.ColumnDefinitions.Add(new ColumnDefinition());
        body.Children.Add(BuildNavigationRail());
        _workspaceView.PaneBackground = _canvasBrush;
        _workspaceView.Pane = BuildSidebar();
        _workspaceView.PaneClosed += (_, _) => { if (_narrow) _sidebarVisible = false; };
        _workspaceView.Content = BuildConversationSurface();
        Grid.SetColumn(_workspaceView, 1);
        Grid.SetColumn(_pageHost, 1);
        body.Children.Add(_workspaceView);
        body.Children.Add(_pageHost);
        Grid.SetRow(body, 2);
        _rootGrid.Children.Add(body);
        Content = _rootGrid;
        SetTitleBar(drag);
        ConfigureTranscriptRenderer();
        _rootGrid.ActualThemeChanged += (_, _) => RefreshShellColors();
        _rootGrid.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 860;
            if (narrow != _narrow) _sidebarVisible = !narrow;
            _narrow = narrow;
            _workspaceView.DisplayMode = narrow ? SplitViewDisplayMode.Overlay : SplitViewDisplayMode.Inline;
            _workspaceView.IsPaneOpen = _sidebarVisible;
            UpdateConversationColumns();
        };
        _conversation.SizeChanged += (_, _) => UpdateConversationColumns();
        RefreshShellColors();
        UpdateConversationLayout();
    }

    private string _startupLabelKey = AppStringKeys.StartupConnecting;
    private string? _statusKey;
    private string? _noticeKey;

    private void SetStartupLabel(string key)
    {
        _startupLabelKey = key;
        _startupLabel.Text = T(key);
    }

    private void LocalizedShellNotice(string key)
    {
        ShellNotice(T(key));
        _noticeKey = key;
    }

    private void ShellNotice(string message)
    {
        _noticeKey = null;
        _notice.Text = message;
        _notice.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowWorkspacePage(FrameworkElement page)
    {
        _pageHost.Content = page;
        _workspaceView.Visibility = Visibility.Collapsed;
        _pageHost.Visibility = Visibility.Visible;
        UpdateRailSelection();
    }

    private void CloseWorkspacePage()
    {
        if (_pageHost.Content is AutomationParityView && _activeSessionId == null) _ = RefreshScheduleSummaryAsync();
        _pageHost.Visibility = Visibility.Collapsed;
        _pageHost.Content = null;
        _workspaceView.Visibility = Visibility.Visible;
        UpdateRailSelection();
    }

    private void ToggleSidebar()
    {
        CloseWorkspacePage();
        _sidebarVisible = !_workspaceView.IsPaneOpen;
        _workspaceView.IsPaneOpen = _sidebarVisible;
    }

    private void SetDocumentVisible(bool visible)
    {
        _documentVisible = visible;
        if (visible) CloseWorkspacePage();
        DocumentHost.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        UpdateConversationColumns();
        UpdateRailSelection();
    }

    private void UpdateConversationColumns()
    {
        var available = _conversation.ActualWidth;
        var sidebar = _a2uiSidebarIds.Count > 0;
        var sidebarOnly = sidebar && available < 720;
        var sidebarWidth = sidebar ? Math.Clamp(available * 0.30, 320, 420) : 0;
        var showDocument = _documentVisible && !sidebarOnly;
        var showChat = !sidebarOnly && (!showDocument || available - sidebarWidth >= 760);
        _chatBody.Visibility = showChat ? Visibility.Visible : Visibility.Collapsed;
        DocumentHost.Visibility = showDocument ? Visibility.Visible : Visibility.Collapsed;
        _chatColumn.Width = showChat ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        _documentColumn.Width = showDocument ? new GridLength(1.2, GridUnitType.Star) : new GridLength(0);
        _a2uiSidebarColumn.Width = sidebarOnly ? new GridLength(1, GridUnitType.Star) : new GridLength(sidebarWidth);
    }

    private Grid BuildConversationSurface()
    {
        _conversation.CornerRadius = new CornerRadius(16);
        _conversation.Background = _surfaceBrush;
        _conversation.BorderBrush = _lineBrush;
        _conversation.BorderThickness = new Thickness(0);
        _conversation.ColumnDefinitions.Add(_chatColumn);
        _conversation.ColumnDefinitions.Add(_documentColumn);
        _chatBody.RowDefinitions.Add(new RowDefinition { Height = new GridLength(48) });
        _chatBody.RowDefinitions.Add(new RowDefinition());
        var header = new Grid { Padding = new Thickness(16, 0, 16, 0), BorderBrush = _lineBrush };
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _sessionHeading.VerticalAlignment = VerticalAlignment.Center;
        _sessionHeading.Foreground = _inkBrush;
        _sessionHeading.FontWeight = FontWeights.Medium;
        header.Children.Add(_sessionHeading);
        _sessionHeading.Visibility = Visibility.Collapsed;
        _startupBanner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _startupBanner.ColumnDefinitions.Add(new ColumnDefinition());
        _startupBanner.Children.Add(_startupProgress);
        _startupLabel.Text = T(_startupLabelKey);
        _startupLabel.Foreground = _inkBrush;
        _startupLabel.TextWrapping = TextWrapping.Wrap;
        Grid.SetColumn(_startupLabel, 1);
        _startupBanner.Children.Add(_startupLabel);
        header.Children.Add(_startupBanner);
        _sendButton.IsEnabled = false;
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        tools.Children.Add(RememberLocalized(ShellButton("\uE8A5", T(AppStringKeys.OpenDocuments), () =>
        {
            if (_documentVisible) CloseDocument();
            else _ = OpenDocumentAsync();
        }, target: _openDocument), AppStringKeys.OpenDocuments));
        Grid.SetColumn(tools, 1);
        header.Children.Add(tools);
        _chatBody.Children.Add(header);
        var area = BuildWorkspaceArea();
        Grid.SetRow(area, 1);
        _chatBody.Children.Add(area);
        Grid.SetColumn(DocumentHost, 1);
        _conversation.Children.Add(_chatBody);
        _conversation.Children.Add(DocumentHost);
        _chatBody.SizeChanged += (_, _) => UpdateComposerWidth();
        return _conversation;
    }

    private void UpdateConversationLayout()
    {
        bool home = _activeSessionId == null;
        _intro.Visibility = home ? Visibility.Visible : Visibility.Collapsed;
        _transcriptScroll.Visibility = home ? Visibility.Collapsed : Visibility.Visible;
        _historyRow.Height = home ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        _inputRow.Height = home ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        _composerGroup.VerticalAlignment = home ? VerticalAlignment.Center : VerticalAlignment.Bottom;
        _workspaceCombo.IsEnabled = home;
        _sessionHeading.Text = home ? "" : SessionLabel(_allSessions.FirstOrDefault(s => s.SessionId == _activeSessionId));
        _sessionListView.SelectedItem = _sessions.FirstOrDefault(s => s.SessionId == _activeSessionId);
        UpdateComposerWidth();
        UpdateRailSelection();
        RefreshHistoryButtons();
    }

    private void UpdateComposerWidth()
    {
        double width = _chatBody.ActualWidth;
        double composer = Math.Min(780, Math.Max(0, Math.Floor(width * .92)));
        bool compactToolbar = width < 530;
        _composerViewport.HorizontalAlignment = HorizontalAlignment.Center;
        _composerViewport.Width = composer;
        _homeActions.Visibility = _activeSessionId == null ? Visibility.Visible : Visibility.Collapsed;
        _homeActions.Orientation = composer < 630 ? Orientation.Vertical : Orientation.Horizontal;
        _composerViewport.MaxHeight = _activeSessionId == null ? double.PositiveInfinity : Math.Max(112, _chatBody.ActualHeight * .45);
        _intro.Visibility = _activeSessionId == null && _chatBody.ActualHeight >= 410 ? Visibility.Visible : Visibility.Collapsed;
        _composerGroup.Margin = _activeSessionId == null ? new Thickness(0, 8, 0, 56) : new Thickness(0, 4, 0, 16);
        _heading.FontSize = width < 430 ? 20 : 24;
        _attachButton.Content = compactToolbar ? _attachIcon : _attachLabel;
        _attachButton.Width = compactToolbar ? 32 : double.NaN;
        _permissionButton.Content = compactToolbar ? _permissionIcon : _permissionLabel;
        _permissionButton.Width = compactToolbar ? 32 : double.NaN;
        // The row cannot scroll or wrap inside the fixed-width viewport, so it appears only
        // once the composer is wide enough to hold all four chips at the tighter spacing.
        _suggestions.Spacing = composer < 640 ? 12 : 28;
        _suggestions.Visibility = _activeSessionId == null && composer >= SuggestionRowMinimum
            ? Visibility.Visible : Visibility.Collapsed;
        _openDocument.Content = width > 600 && _activeSessionId != null ? _documentLabel : _documentIcon;
        _openDocument.Width = width > 600 && _activeSessionId != null ? double.NaN : 32;
    }
}
