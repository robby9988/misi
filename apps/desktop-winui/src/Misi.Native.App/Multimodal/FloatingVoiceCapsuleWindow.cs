using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Misi.Native.Core.Multimodal;
using Windows.UI;
using WinRT.Interop;

namespace Misi.Native.App.Multimodal;

/// <summary>
/// Frameless, topmost, non-focus-stealing floating voice capsule window
/// (WS_EX_NOACTIVATE | WS_EX_TOPMOST | WS_EX_TOOLWINDOW) shown during dictation/PTT.
/// </summary>
internal sealed class FloatingVoiceCapsuleWindow : Window
{
    private const int CapsuleLogicalWidth = 408;
    private const int CapsuleLogicalHeight = 76;
    private const int BottomMarginLogical = 28;

    private readonly Border _shell = new();
    private readonly Ellipse _statusDot = new() { Width = 10, Height = 10, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _statusText = new() { FontSize = 12, FontWeight = FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _partialText = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button _stopButton = NativeStyles.ApplyDanger(new Button { Content = "结束", FontSize = 11.5, MinHeight = 28, Padding = new Thickness(10, 4, 10, 4), CornerRadius = new CornerRadius(8) });
    private readonly Button _cancelButton = NativeStyles.ApplySecondary(new Button { Content = "取消", FontSize = 11.5, MinHeight = 28, Padding = new Thickness(10, 4, 10, 4), CornerRadius = new CornerRadius(8) });

    private readonly SolidColorBrush _shellBgBrush = new();
    private readonly SolidColorBrush _shellBorderBrush = new();
    private readonly SolidColorBrush _statusInkBrush = new();
    private readonly SolidColorBrush _partialInkBrush = new();
    private readonly SolidColorBrush _dotBrush = new();

    private IntPtr _hwnd;
    private bool _stylesConfigured;
    private bool _closed;
    private bool _colorsInitialized;
    private bool _lastDark;
    private VoiceSessionPhase _lastPhase;

    internal bool IsClosed => _closed;

    internal event Action? StopRequested;
    internal event Action? CancelRequested;

    internal FloatingVoiceCapsuleWindow()
    {
        Title = "Misi 语音输入";

        var textStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        textStack.Children.Add(_statusText);
        textStack.Children.Add(_partialText);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_stopButton, "结束语音输入");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_cancelButton, "取消语音输入");
        _stopButton.Click += (_, _) => StopRequested?.Invoke();
        _cancelButton.Click += (_, _) => CancelRequested?.Invoke();
        actions.Children.Add(_stopButton);
        actions.Children.Add(_cancelButton);

        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Grid.SetColumn(_statusDot, 0);
        Grid.SetColumn(textStack, 1);
        Grid.SetColumn(actions, 2);
        row.Children.Add(_statusDot);
        row.Children.Add(textStack);
        row.Children.Add(actions);

        _shell.CornerRadius = new CornerRadius(22);
        _shell.BorderThickness = new Thickness(1);
        _shell.Padding = new Thickness(14, 10, 12, 10);
        _shell.Background = _shellBgBrush;
        _shell.BorderBrush = _shellBorderBrush;
        _statusText.Foreground = _statusInkBrush;
        _partialText.Foreground = _partialInkBrush;
        _statusDot.Fill = _dotBrush;
        _shell.Child = row;
        Content = _shell;

        Closed += (_, _) => _closed = true;
    }

    internal void ApplySnapshot(VoiceCapsuleSnapshot snapshot, ElementTheme theme)
    {
        if (_closed) return;

        EnsureWindowConfigured();
        _shell.RequestedTheme = theme;
        ApplyColors(snapshot.Phase, theme);

        _statusText.Text = string.IsNullOrWhiteSpace(snapshot.StatusText) ? "语音输入" : snapshot.StatusText;
        _partialText.Text = string.IsNullOrWhiteSpace(snapshot.PartialText)
            ? (snapshot.Phase == VoiceSessionPhase.Listening ? "请开始说话…" : "")
            : snapshot.PartialText;
        _partialText.Visibility = string.IsNullOrWhiteSpace(_partialText.Text)
            ? Visibility.Collapsed
            : Visibility.Visible;

        _stopButton.Visibility = snapshot.ShowStopButton ? Visibility.Visible : Visibility.Collapsed;
        _cancelButton.Visibility = snapshot.ShowCancelButton ? Visibility.Visible : Visibility.Collapsed;

        if (!snapshot.IsVisible)
        {
            HideWithoutFocus();
            return;
        }

        ShowInactiveAtBottomCenter();
    }

    internal void HideWithoutFocus()
    {
        if (_closed || _hwnd == IntPtr.Zero) return;
        Win32MultimodalInterop.ShowWindow(_hwnd, Win32MultimodalInterop.SW_HIDE);
    }

    internal void CloseSafely()
    {
        if (_closed) return;
        _closed = true;
        try { Close(); } catch { /* ignore shutdown race */ }
    }

    private void EnsureWindowConfigured()
    {
        if (_stylesConfigured) return;
        _hwnd = WindowNative.GetWindowHandle(this);

        if (AppWindow is not null)
        {
            AppWindow.IsShownInSwitchers = false;
            if (AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.IsResizable = false;
                presenter.IsMaximizable = false;
                presenter.IsMinimizable = false;
                presenter.IsAlwaysOnTop = true;
                presenter.SetBorderAndTitleBar(false, false);
            }
        }

        if (_hwnd != IntPtr.Zero)
        {
            var exStyle = Win32MultimodalInterop.GetWindowLongPtr(_hwnd, Win32MultimodalInterop.GWL_EXSTYLE).ToInt64();
            exStyle |= Win32MultimodalInterop.WS_EX_NOACTIVATE
                | Win32MultimodalInterop.WS_EX_TOPMOST
                | Win32MultimodalInterop.WS_EX_TOOLWINDOW;
            Win32MultimodalInterop.SetWindowLongPtr(_hwnd, Win32MultimodalInterop.GWL_EXSTYLE, new IntPtr(exStyle));
        }

        _stylesConfigured = true;
    }

    private void ShowInactiveAtBottomCenter()
    {
        if (_hwnd == IntPtr.Zero || AppWindow is null) return;

        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var dpi = Win32MultimodalInterop.GetDpiForWindow(_hwnd);
        var scale = dpi > 0 ? dpi / 96.0 : 1.0;

        int width = Math.Min(area.Width, (int)Math.Round(CapsuleLogicalWidth * scale));
        int height = Math.Min(area.Height, (int)Math.Round(CapsuleLogicalHeight * scale));
        int margin = (int)Math.Round(BottomMarginLogical * scale);
        int x = area.X + (area.Width - width) / 2;
        int y = area.Y + area.Height - height - margin;

        Win32MultimodalInterop.SetWindowPos(
            _hwnd,
            Win32MultimodalInterop.HWND_TOPMOST,
            x,
            y,
            width,
            height,
            Win32MultimodalInterop.SWP_NOACTIVATE | Win32MultimodalInterop.SWP_SHOWWINDOW | Win32MultimodalInterop.SWP_FRAMECHANGED);
        Win32MultimodalInterop.ShowWindow(_hwnd, Win32MultimodalInterop.SW_SHOWNOACTIVATE);
    }

    private void ApplyColors(VoiceSessionPhase phase, ElementTheme theme)
    {
        bool dark = theme == ElementTheme.Dark;
        if (_colorsInitialized && dark == _lastDark && phase == _lastPhase) return;

        var palette = Misi.Native.Core.Experience.NativeThemePalette.For(dark);
        if (!_colorsInitialized || dark != _lastDark)
        {
            _shellBgBrush.Color = NativeMotion.FromRgb(palette.Card, 248);
            _shellBorderBrush.Color = NativeMotion.FromRgb(palette.Outline);
            _statusInkBrush.Color = NativeMotion.FromRgb(palette.Ink);
            _partialInkBrush.Color = NativeMotion.FromRgb(palette.Secondary);
            _lastDark = dark;
        }

        if (!_colorsInitialized || dark != _lastDark || phase != _lastPhase)
        {
            _dotBrush.Color = phase switch
            {
                VoiceSessionPhase.Listening => NativeMotion.FromRgb(palette.Danger),
                VoiceSessionPhase.Transcribing => NativeMotion.FromRgb(palette.OrangeIcon),
                VoiceSessionPhase.Completed => NativeMotion.FromRgb(palette.Positive),
                VoiceSessionPhase.Error => NativeMotion.FromRgb(palette.Danger),
                _ => NativeMotion.FromRgb(palette.Muted),
            };
            _lastPhase = phase;
        }

        _colorsInitialized = true;
    }
}
