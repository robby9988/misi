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
    private readonly SolidColorBrush _blueTint = new();
    private readonly SolidColorBrush _greenTint = new();
    private readonly SolidColorBrush _orangeTint = new();
    private readonly SolidColorBrush _brickTint = new();

    private SolidColorBrush ShellTone(string glyph) => glyph switch
    {
        "\uE8B7" or "\uE787" or "\uE823" or "\uE7C1" or "\uE9D2" or "\uE8F1" => _orangeIcon,
        "\uECA5" or "\uE710" or "\uE73E" or "\uE80A" or "\uE74C" => _greenIcon,
        "\uE715" or "\uEA18" or "\uE72E" or "\uE783" => _brickIcon,
        _ => _blueIcon
    };

    private SolidColorBrush ShellToneTint(string glyph) => glyph switch
    {
        "\uE8B7" or "\uE787" or "\uE823" or "\uE7C1" or "\uE9D2" or "\uE8F1" => _orangeTint,
        "\uECA5" or "\uE710" or "\uE73E" or "\uE80A" or "\uE74C" => _greenTint,
        "\uE715" or "\uEA18" or "\uE72E" or "\uE783" => _brickTint,
        _ => _blueTint
    };

    private readonly SolidColorBrush _canvasBrush = new();
    private readonly SolidColorBrush _trayBrush = new();
    private readonly SolidColorBrush _railBrush = new();
    private readonly SolidColorBrush _surfaceBrush = new();
    private readonly SolidColorBrush _cardBrush = new();
    private readonly SolidColorBrush _lineBrush = new();
    private readonly SolidColorBrush _outlineBrush = new();
    private readonly SolidColorBrush _inkBrush = new();
    private readonly SolidColorBrush _secondaryBrush = new();
    private readonly SolidColorBrush _mutedBrush = new();
    private readonly SolidColorBrush _accentBrush = new();
    private readonly SolidColorBrush _primaryActionBrush = new();
    private readonly SolidColorBrush _positiveBrush = new();
    private readonly SolidColorBrush _dangerBrush = new();
    private readonly SolidColorBrush _focusBrush = new();
    private readonly SolidColorBrush _tintBrush = new();
    private readonly SolidColorBrush _washBrush = new();
    private readonly SolidColorBrush _toastBgBrush = new();
    private readonly SolidColorBrush _toastInkBrush = new();
    private readonly SolidColorBrush _clearBrush = new(Colors.Transparent);
    private readonly Border _toastHost = new()
    {
        Visibility = Visibility.Collapsed,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(16, 0, 16, 18),
        Padding = new Thickness(14, 8, 10, 8),
        CornerRadius = new CornerRadius(12),
        BorderThickness = new Thickness(1),
        MaxWidth = 520,
    };
    private readonly TextBlock _toastText = new()
    {
        FontSize = 12.5,
        TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly Button _toastUndo = new()
    {
        Visibility = Visibility.Collapsed,
        FontSize = 12,
        Padding = new Thickness(8, 2, 8, 2),
        MinHeight = 24,
        MinWidth = 0,
        CornerRadius = new CornerRadius(6),
        BorderThickness = new Thickness(0),
    };
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(4.2) };
    private Action? _toastUndoAction;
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
    private readonly Grid _intro = new() { ColumnSpacing = 12, Margin = new Thickness(0, 0, 0, 8) };
    private readonly Border _homeBackground = new() { IsHitTestVisible = false };
    private readonly GradientStop _homeTint = new();
    private readonly GradientStop _homeFade = new() { Offset = 1 };
    private readonly StackPanel _composerGroup = new() { Spacing = 20, MaxWidth = 780 };
    private readonly ScrollViewer _composerViewport = new() { MaxWidth = 808 };
    private readonly RowDefinition _historyRow = new();
    private readonly RowDefinition _inputRow = new();
    private readonly FontIcon _themeIcon = new();
    private readonly Button _themeButton = new();
    private readonly Button _openDocument = new();
    private bool _documentVisible;
    private bool _narrow;
    private bool _ready;

    private void RefreshShellColors()
    {
        bool dark = _rootGrid.ActualTheme == ElementTheme.Dark;
        var palette = NativeThemePalette.For(dark);
        byte tintAlpha = dark ? (byte)52 : (byte)32;
        _blueIcon.Color = NativeMotion.FromRgb(palette.BlueIcon);
        _greenIcon.Color = NativeMotion.FromRgb(palette.GreenIcon);
        _orangeIcon.Color = NativeMotion.FromRgb(palette.OrangeIcon);
        _brickIcon.Color = NativeMotion.FromRgb(palette.BrickIcon);
        _blueTint.Color = NativeMotion.FromRgb(palette.BlueIcon, tintAlpha);
        _greenTint.Color = NativeMotion.FromRgb(palette.GreenIcon, tintAlpha);
        _orangeTint.Color = NativeMotion.FromRgb(palette.OrangeIcon, tintAlpha);
        _brickTint.Color = NativeMotion.FromRgb(palette.BrickIcon, tintAlpha);
        _canvasBrush.Color = NativeMotion.FromRgb(palette.ShellCanvas);
        _homeTint.Color = NativeMotion.FromRgb(palette.BlueIcon, dark ? (byte)36 : (byte)26);
        _homeFade.Color = NativeMotion.FromRgb(palette.BlueIcon, 0);
        _trayBrush.Color = NativeMotion.FromRgb(palette.Tray);
        _railBrush.Color = NativeMotion.FromRgb(palette.Rail);
        _surfaceBrush.Color = NativeMotion.FromRgb(palette.Surface);
        _cardBrush.Color = NativeMotion.FromRgb(palette.Card);
        _lineBrush.Color = NativeMotion.FromRgb(palette.Line);
        _outlineBrush.Color = NativeMotion.FromRgb(palette.Outline);
        _inkBrush.Color = NativeMotion.FromRgb(palette.Ink);
        _secondaryBrush.Color = NativeMotion.FromRgb(palette.Secondary);
        _mutedBrush.Color = NativeMotion.FromRgb(palette.Muted);
        _accentBrush.Color = NativeMotion.FromRgb(palette.Accent);
        _primaryActionBrush.Color = NativeMotion.FromRgb(palette.PrimaryAction);
        _positiveBrush.Color = NativeMotion.FromRgb(palette.Positive);
        _dangerBrush.Color = NativeMotion.FromRgb(palette.Danger);
        _focusBrush.Color = NativeMotion.FromRgb(palette.FocusVisual);
        _tintBrush.Color = NativeMotion.FromRgb(palette.Tint);
        _washBrush.Color = NativeMotion.FromRgb(palette.Wash);
        _toastBgBrush.Color = dark ? NativeMotion.FromRgb(0x252A34, 245) : NativeMotion.FromRgb(0x1C2029, 244);
        _toastInkBrush.Color = NativeMotion.FromRgb(0xF5F7FA);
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
        var button = NativeStyles.ApplyGhost(target ?? new Button());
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
                Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center,
                Children = { icon, new TextBlock { Text = label, FontSize = 13, VerticalAlignment = VerticalAlignment.Center } },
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
        body.Children.Add(new Border
        {
            Background = _railBrush, CornerRadius = new CornerRadius(16),
            Margin = new Thickness(4, 0, 0, 0), Child = BuildNavigationRail(),
        });
        _workspaceView.PaneBackground = _canvasBrush;
        _workspaceView.Pane = BuildSidebar();
        _workspaceView.PaneClosed += (_, _) => { if (_narrow) _sidebarVisible = false; };
        _taskDrawer.Content = BuildConversationSurface();
        _taskDrawer.PaneBackground = _canvasBrush;
        _taskDrawer.SizeChanged += (_, _) => ArrangeTaskDrawer();
        _taskDrawer.PaneClosed += (_, _) =>
        {
            if (!_taskDrawer.IsPaneOpen) CloseTaskDrawer();
        };
        _workspaceView.Content = _taskDrawer;
        Grid.SetColumn(_workspaceView, 1);
        Grid.SetColumn(_pageHost, 1);
        body.Children.Add(_workspaceView);
        body.Children.Add(_pageHost);
        Grid.SetRow(body, 2);
        _rootGrid.Children.Add(body);
        BuildToastOverlay();
        Grid.SetRow(_toastHost, 2);
        _rootGrid.Children.Add(_toastHost);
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

    private void BuildToastOverlay()
    {
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _toastText.Foreground = _toastInkBrush;
        AutomationProperties.SetLiveSetting(_toastText, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        row.Children.Add(_toastText);
        NativeStyles.ApplyGhost(_toastUndo);
        _toastUndo.Foreground = _focusBrush;
        _toastUndo.Click += (_, _) =>
        {
            var action = _toastUndoAction;
            HideShellToast();
            action?.Invoke();
        };
        Grid.SetColumn(_toastUndo, 1);
        row.Children.Add(_toastUndo);
        var dismiss = NativeStyles.ApplyGhost(new Button
        {
            Content = new FontIcon { Glyph = "\uE711", FontSize = 11, Foreground = _toastInkBrush },
            Width = 24,
            Height = 24,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            Opacity = 0.78,
        });
        LabelShellControl(dismiss, "关闭提示");
        dismiss.Click += (_, _) => HideShellToast();
        Grid.SetColumn(dismiss, 2);
        row.Children.Add(dismiss);
        _toastHost.Background = _toastBgBrush;
        _toastHost.BorderBrush = _outlineBrush;
        _toastHost.Child = row;
        _toastTimer.Tick += (_, _) => HideShellToast();
    }

    private void HideShellToast()
    {
        _toastTimer.Stop();
        _toastUndoAction = null;
        _toastUndo.Visibility = Visibility.Collapsed;
        _toastHost.Visibility = Visibility.Collapsed;
    }

    internal void ShowShellToast(string message, string? undoLabel = null, Action? undoAction = null)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            HideShellToast();
            return;
        }
        _toastText.Text = message;
        _toastUndoAction = undoAction;
        if (!string.IsNullOrWhiteSpace(undoLabel) && undoAction is not null)
        {
            _toastUndo.Content = undoLabel;
            _toastUndo.Visibility = Visibility.Visible;
        }
        else
        {
            _toastUndo.Visibility = Visibility.Collapsed;
        }
        _toastHost.Visibility = Visibility.Visible;
        NativeMotion.AnimateDrawerOpen(_toastHost, 14f);
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void ShellNotice(string message)
    {
        _noticeKey = null;
        _notice.Visibility = Visibility.Collapsed;
        ShowShellToast(message);
    }

    private void ShowWorkspacePage(FrameworkElement page)
    {
        CloseTaskDrawer();
        _pageHost.Content = page;
        _workspaceView.Visibility = Visibility.Collapsed;
        _pageHost.Visibility = Visibility.Visible;
        NativeMotion.AnimateEnter(page, 8f);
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
        if (visible)
        {
            CloseTaskDrawer();
            CloseWorkspacePage();
        }
        DocumentHost.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (visible) NativeMotion.AnimateEnter(DocumentHost, 8f);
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
        _conversation.CornerRadius = new CornerRadius(18);
        _conversation.Background = _surfaceBrush;
        _conversation.BorderBrush = _lineBrush;
        _conversation.BorderThickness = new Thickness(1);
        _conversation.ColumnDefinitions.Add(_chatColumn);
        _conversation.ColumnDefinitions.Add(_documentColumn);
        _chatBody.RowDefinitions.Add(new RowDefinition { Height = new GridLength(44) });
        _chatBody.RowDefinitions.Add(new RowDefinition());
        var header = new Grid { Padding = new Thickness(16, 0, 16, 0) };
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _sessionHeading.VerticalAlignment = VerticalAlignment.Center;
        _sessionHeading.Foreground = _inkBrush;
        _sessionHeading.FontWeight = FontWeights.SemiBold;
        _sessionHeading.FontSize = 16;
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
        tools.Children.Add(RememberLocalized(ShellButton("\uE8A1", T(AppStringKeys.TaskDetails),
            ToggleTaskDrawer, true, _taskDetailsButton), AppStringKeys.TaskDetails));
        Grid.SetColumn(tools, 1);
        header.Children.Add(tools);
        var wash = new RadialGradientBrush
        {
            Center = new Windows.Foundation.Point(.3, .2),
            GradientOrigin = new Windows.Foundation.Point(.3, .2),
            RadiusX = .75,
            RadiusY = .68,
            GradientStops = { _homeTint, _homeFade },
        };
        _homeBackground.Background = wash;
        Grid.SetRowSpan(_homeBackground, 2);
        _chatBody.Children.Add(_homeBackground);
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
        _taskDetailsButton.Visibility = home ? Visibility.Collapsed : Visibility.Visible;
        _taskAccessButton.Visibility = home ? Visibility.Collapsed : Visibility.Visible;
        _homeBackground.Visibility = home ? Visibility.Visible : Visibility.Collapsed;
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
        double gutter = Math.Min(14, width * .04);
        double composer = Math.Min(780, Math.Floor(width - 2 * gutter));
        bool compactToolbar = composer < 590;
        _homeActions.Visibility = _activeSessionId == null ? Visibility.Visible : Visibility.Collapsed;
        _composerViewport.MaxHeight = _activeSessionId == null ? double.PositiveInfinity : Math.Max(112, _chatBody.ActualHeight * .45);
        _intro.Visibility = _activeSessionId == null && _chatBody.ActualHeight >= 410 ? Visibility.Visible : Visibility.Collapsed;
        _composerGroup.Margin = _activeSessionId == null ? new Thickness(gutter, 8, gutter, 24) : new Thickness(gutter, 4, gutter, 16);
        _heading.FontSize = width < 430 ? 22 : 30;
        _attachButton.Content = compactToolbar ? _attachIcon : _attachLabel;
        _attachButton.Width = compactToolbar ? 32 : double.NaN;
        _attachButton.Padding = compactToolbar ? new Thickness(0) : new Thickness(8, 0, 8, 0);
        _permissionButton.Content = compactToolbar ? _permissionIcon : _permissionLabel;
        _permissionButton.Width = compactToolbar ? 32 : double.NaN;
        _permissionButton.Padding = compactToolbar ? new Thickness(0) : new Thickness(8, 0, 8, 0);
        _workspaceCombo.MaxWidth = Math.Clamp(composer - (compactToolbar ? 230 : 410), 96, 180);
        _openDocument.Content = width > 600 && _activeSessionId != null ? _documentLabel : _documentIcon;
        _openDocument.Width = width > 600 && _activeSessionId != null ? double.NaN : 32;
    }
}
