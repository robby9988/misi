using System.Text;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Misi.Native.Core.Terminal;
using Windows.Foundation;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Text;

namespace Misi.Native.App;

/// <summary>Fixed-pitch VT viewport. The adjacent line editor also accepts paste and IME input.</summary>
internal sealed class TerminalView : UserControl
{
    private readonly Canvas _surface = new() { Background = new SolidColorBrush(Colors.Transparent) };
    private readonly double _width, _height;
    private int _offset;
    private bool _queued;
    private TerminalAttachment? _terminal;
    private char? _high;
    public int Columns => Math.Max(2, (int)(ActualWidth / _width));
    public int Rows => Math.Max(1, (int)(ActualHeight / _height));

    public TerminalView(FontFamily font)
    {
        IsTabStop = true;
        Content = _surface;
        FontFamily = font;
        FontSize = 12;
        var sample = new TextBlock { Text = new string('M', 100), FontFamily = font, FontSize = FontSize };
        sample.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        _width = Math.Max(1, sample.DesiredSize.Width / 100);
        _height = Math.Max(1, sample.DesiredSize.Height);
        SizeChanged += (_, args) =>
        {
            _surface.Clip = new RectangleGeometry { Rect = new Rect(0, 0, args.NewSize.Width, args.NewSize.Height) };
            if (ActualWidth >= _width * 2 && ActualHeight >= _height) _terminal?.Resize(Columns, Rows);
            Refresh();
        };
        ActualThemeChanged += (_, _) => Refresh();
        PointerPressed += (_, _) => Focus(FocusState.Pointer);
        PointerWheelChanged += (_, args) =>
        {
            if (_terminal?.Screen is not { } screen) return;
            int delta = args.GetCurrentPoint(this).Properties.MouseWheelDelta;
            _offset = Math.Clamp(_offset + Math.Sign(delta) * 3, 0, screen.HistoryCount);
            args.Handled = true;
            Refresh();
        };
        PreviewKeyDown += OnKey;
        CharacterReceived += (_, args) =>
        {
            char c = args.Character;
            if (char.IsControl(c)) return;
            args.Handled = true;
            if (char.IsHighSurrogate(c)) { _high = c; return; }
            Write(_high is char high && char.IsLowSurrogate(c) ? new string([high, c]) : c.ToString());
            _high = null;
        };
    }

    public void Bind(TerminalAttachment? attachment)
    {
        _terminal = attachment;
        _high = null;
        _offset = 0;
        _surface.Children.Clear();
        Refresh();
    }

    public bool Write(string data)
    {
        if (_terminal?.Write(data) != true) return false;
        _offset = 0;
        Refresh();
        return true;
    }

    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (_terminal?.Writable != true) return;
        string prefix = _terminal.Screen!.ApplicationCursor ? "\u001bO" : "\u001b[";
        bool control = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);
        string? data = e.Key switch
        {
            VirtualKey.Enter => "\r",
            VirtualKey.Back => "\u007f",
            VirtualKey.Escape => "\u001b",
            VirtualKey.Tab when !InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down) => "\t",
            VirtualKey.Up => prefix + "A",
            VirtualKey.Down => prefix + "B",
            VirtualKey.Right => prefix + "C",
            VirtualKey.Left => prefix + "D",
            VirtualKey.Home => prefix + "H",
            VirtualKey.End => prefix + "F",
            VirtualKey.Delete => "\u001b[3~",
            VirtualKey.PageUp => "\u001b[5~",
            VirtualKey.PageDown => "\u001b[6~",
            >= VirtualKey.A and <= VirtualKey.Z when control && e.Key != VirtualKey.J =>
                ((char)((int)e.Key - (int)VirtualKey.A + 1)).ToString(),
            _ => null,
        };
        if (data != null) e.Handled = Write(data);
    }

    public void Refresh()
    {
        if (_queued) return;
        _queued = DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _queued = false;
            Draw();
        });
    }

    private static SolidColorBrush Brush(int rgb) =>
        new(Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));

    private void Draw()
    {
        _surface.Children.Clear();
        if (_terminal?.Screen is not { } screen || ActualHeight < _height) return;
        _offset = Math.Min(_offset, screen.HistoryCount);
        bool dark = ActualTheme == ElementTheme.Dark;
        int foreground = dark ? 0xf0f0f0 : 0x151515, background = dark ? 0x151515 : 0xf0f0f0;
        int y = 0;
        var text = new StringBuilder();
        foreach (var line in screen.Viewport(_offset))
        {
            int x = 0;
            while (x < Math.Min(line.Length, Columns))
            {
                int start = x;
                var style = line[x].Style;
                text.Clear();
                do
                {
                    if (!line[x].Continuation) text.Append(line[x].Text ?? " ");
                    x++;
                } while (x < line.Length && line[x].Style == style && !line[x - 1].Continuation &&
                    (line[x].Continuation || x + 1 == line.Length || !line[x + 1].Continuation));
                int? fg = style.Foreground, bg = style.Background;
                if (style.Inverse) (fg, bg) = (bg ?? background, fg ?? foreground);
                string content = text.ToString().TrimEnd();
                if (content.Length == 0 && bg == null && !style.Underline) continue;
                var block = new TextBlock
                {
                    Text = style.Underline ? text.ToString() : content,
                    FontFamily = FontFamily,
                    FontSize = FontSize,
                    FontWeight = style.Bold ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal,
                    Foreground = Brush(fg ?? foreground),
                    TextDecorations = style.Underline ? TextDecorations.Underline : TextDecorations.None,
                    TextWrapping = TextWrapping.NoWrap,
                };
                var run = new Border { Width = (x - start) * _width, Height = _height, Child = block };
                if (bg is int rgb) run.Background = Brush(rgb);
                Place(run, start, y);
            }
            if (++y >= Rows) break;
        }
        if (_offset == 0 && screen.CursorVisible && _terminal.Writable)
            Place(new Border { Width = _width, Height = _height, Background = Brush(foreground), Opacity = 0.4 }, screen.X, screen.Y);
    }

    private void Place(UIElement item, int x, int y)
    {
        Canvas.SetLeft(item, x * _width);
        Canvas.SetTop(item, y * _height);
        _surface.Children.Add(item);
    }
}
