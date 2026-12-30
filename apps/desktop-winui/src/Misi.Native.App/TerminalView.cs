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
    private const int MaxBrushCacheEntries = 1024;

    private readonly record struct SpanSpec(
        int Start,
        int Columns,
        string Text,
        int ForegroundRgb,
        int? BackgroundRgb,
        bool Bold,
        bool Underline);

    private sealed class SpanVisual
    {
        public Border Box { get; }
        public TextBlock TextBlock { get; }
        public SpanSpec LastSpec;
        public bool HasSpec;

        public SpanVisual(FontFamily fontFamily, double fontSize, double height)
        {
            TextBlock = new TextBlock
            {
                FontFamily = fontFamily,
                FontSize = fontSize,
                TextWrapping = TextWrapping.NoWrap,
            };
            Box = new Border
            {
                Height = height,
                Child = TextBlock,
            };
        }
    }

    private sealed class RowVisual
    {
        public Canvas Container { get; } = new();
        public List<SpanVisual> Spans { get; } = [];
        public List<SpanSpec> RenderedSpans { get; } = [];
        public bool RenderedInitialized;
    }

    private readonly Canvas _surface = new() { Background = new SolidColorBrush(Colors.Transparent) };
    private readonly Dictionary<int, SolidColorBrush> _brushCache = new();
    private readonly List<RowVisual> _rowPool = [];
    private readonly List<SpanSpec> _scratchSpans = [];
    private readonly StringBuilder _scratchText = new();
    private readonly Border _cursorRect;
    private readonly double _width, _height;
    private int _offset;
    private bool _queued;
    private bool _forceRedrawAll = true;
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
        _cursorRect = new Border { Width = _width, Height = _height, Opacity = 0.4, Visibility = Visibility.Collapsed };
        Canvas.SetZIndex(_cursorRect, 1);
        _surface.Children.Add(_cursorRect);
        SizeChanged += (_, args) =>
        {
            _surface.Clip = new RectangleGeometry { Rect = new Rect(0, 0, args.NewSize.Width, args.NewSize.Height) };
            if (ActualWidth >= _width * 2 && ActualHeight >= _height) _terminal?.Resize(Columns, Rows);
            _forceRedrawAll = true;
            Refresh();
        };
        ActualThemeChanged += (_, _) =>
        {
            _forceRedrawAll = true;
            Refresh();
        };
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
        _forceRedrawAll = true;
        HideAllRows();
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

    private SolidColorBrush Brush(int rgb)
    {
        if (_brushCache.TryGetValue(rgb, out var cached)) return cached;
        if (_brushCache.Count >= MaxBrushCacheEntries) _brushCache.Clear();
        var brush = new SolidColorBrush(Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        _brushCache[rgb] = brush;
        return brush;
    }

    private void HideAllRows()
    {
        for (int i = 0; i < _rowPool.Count; i++)
        {
            var row = _rowPool[i];
            row.Container.Visibility = Visibility.Collapsed;
            row.RenderedSpans.Clear();
            row.RenderedInitialized = false;
        }
        _cursorRect.Visibility = Visibility.Collapsed;
    }

    private RowVisual EnsureRow(int y)
    {
        while (_rowPool.Count <= y)
        {
            var row = new RowVisual();
            Canvas.SetTop(row.Container, _rowPool.Count * _height);
            _surface.Children.Add(row.Container);
            _rowPool.Add(row);
        }
        return _rowPool[y];
    }

    private static bool SpansEqual(List<SpanSpec> a, List<SpanSpec> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            if (a[i] != b[i]) return false;
        }
        return true;
    }

    private void Draw()
    {
        if (_terminal?.Screen is not { } screen || ActualHeight < _height)
        {
            HideAllRows();
            return;
        }
        _offset = Math.Min(_offset, screen.HistoryCount);
        bool dark = ActualTheme == ElementTheme.Dark;
        int foreground = dark ? 0xf0f0f0 : 0x151515, background = dark ? 0x151515 : 0xf0f0f0;
        int maxColumns = Columns;
        int maxRows = Rows;
        bool forceAll = _forceRedrawAll;
        _forceRedrawAll = false;

        int y = 0;
        foreach (var line in screen.Viewport(_offset))
        {
            _scratchSpans.Clear();
            int x = 0;
            int limit = Math.Min(line.Length, maxColumns);
            while (x < limit)
            {
                int start = x;
                var style = line[x].Style;
                _scratchText.Clear();
                do
                {
                    if (!line[x].Continuation) _scratchText.Append(line[x].Text ?? " ");
                    x++;
                } while (x < line.Length && line[x].Style == style && !line[x - 1].Continuation &&
                    (line[x].Continuation || x + 1 == line.Length || !line[x + 1].Continuation));
                int? fg = style.Foreground, bg = style.Background;
                if (style.Inverse) (fg, bg) = (bg ?? background, fg ?? foreground);
                string raw = _scratchText.ToString();
                string content = style.Underline ? raw : raw.TrimEnd();
                if (content.Length == 0 && bg == null && !style.Underline) continue;
                _scratchSpans.Add(new SpanSpec(start, x - start, content, fg ?? foreground, bg, style.Bold, style.Underline));
            }

            var rowVisual = EnsureRow(y);
            if (forceAll || !rowVisual.RenderedInitialized || !SpansEqual(rowVisual.RenderedSpans, _scratchSpans))
            {
                rowVisual.RenderedSpans.Clear();
                rowVisual.RenderedSpans.AddRange(_scratchSpans);
                rowVisual.RenderedInitialized = true;
                UpdateRowVisual(rowVisual, _scratchSpans);
            }
            rowVisual.Container.Visibility = _scratchSpans.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            if (++y >= maxRows) break;
        }

        for (int i = y; i < _rowPool.Count; i++)
        {
            var unused = _rowPool[i];
            if (unused.Container.Visibility != Visibility.Collapsed)
            {
                unused.Container.Visibility = Visibility.Collapsed;
                unused.RenderedSpans.Clear();
                unused.RenderedInitialized = false;
            }
        }

        if (_offset == 0 && screen.CursorVisible && _terminal.Writable)
        {
            _cursorRect.Background = Brush(foreground);
            Canvas.SetLeft(_cursorRect, screen.X * _width);
            Canvas.SetTop(_cursorRect, screen.Y * _height);
            _cursorRect.Visibility = Visibility.Visible;
        }
        else
        {
            _cursorRect.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateRowVisual(RowVisual row, List<SpanSpec> specs)
    {
        for (int i = 0; i < specs.Count; i++)
        {
            var spec = specs[i];
            SpanVisual visual;
            if (i < row.Spans.Count)
            {
                visual = row.Spans[i];
            }
            else
            {
                visual = new SpanVisual(FontFamily, FontSize, _height);
                row.Spans.Add(visual);
                row.Container.Children.Add(visual.Box);
            }

            if (!visual.HasSpec || visual.LastSpec != spec)
            {
                visual.TextBlock.Text = spec.Text;
                visual.TextBlock.FontWeight = spec.Bold ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal;
                visual.TextBlock.Foreground = Brush(spec.ForegroundRgb);
                visual.TextBlock.TextDecorations = spec.Underline ? TextDecorations.Underline : TextDecorations.None;
                visual.Box.Width = spec.Columns * _width;
                visual.Box.Background = spec.BackgroundRgb is int rgb ? Brush(rgb) : null;
                Canvas.SetLeft(visual.Box, spec.Start * _width);
                visual.LastSpec = spec;
                visual.HasSpec = true;
            }
            visual.Box.Visibility = Visibility.Visible;
        }

        for (int i = specs.Count; i < row.Spans.Count; i++)
        {
            row.Spans[i].Box.Visibility = Visibility.Collapsed;
        }
    }
}
