using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Misi.Native.Core.Multimodal;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using WinRT.Interop;

namespace Misi.Native.App.Multimodal;

/// <summary>
/// Full virtual-desktop frozen-screen capture & annotation overlay window.
/// Supports box selection, Rectangle / Arrow / Pen / Highlight / Mosaic tools,
/// undo/redo, clipboard copy, and direct PNG attachment to the MainWindow composer.
/// </summary>
internal sealed class SnapOverlayWindow : Window
{
    private readonly VirtualDesktopMapper _mapper;
    private readonly SnapImageBuffer _buffer;
    private readonly SnapAnnotationSession _session;
    private readonly string _profileDirectory;
    private readonly Action<string> _onAttachPng;
    private readonly Action<string> _onStatusNotice;
    private readonly Action _onClosed;

    private readonly Grid _root = new();
    private readonly Image _frozenImage = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
    private readonly Canvas _canvas = new() { Background = new SolidColorBrush(Colors.Transparent) };
    private readonly Canvas _committedLayer = new() { IsHitTestVisible = false };
    private readonly TextBlock _hintText = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _undoButton = new() { Content = "撤销", FontSize = 12 };
    private readonly Button _redoButton = new() { Content = "重做", FontSize = 12 };
    private readonly Dictionary<SnapToolKind, Button> _toolButtons = new();

    // Cached brushes reused across all 60-120Hz pointer moves and redraws.
    private readonly SolidColorBrush _dimMaskBrush = new(Color.FromArgb(110, 0, 0, 0));
    private readonly SolidColorBrush _selectionBorderBrush = new();
    private readonly SolidColorBrush _mosaicFillBrush = new(Color.FromArgb(145, 24, 24, 27));
    private readonly SolidColorBrush _mosaicStrokeBrush = new(Color.FromArgb(200, 161, 161, 170));
    private readonly SolidColorBrush _toolActiveBrush = new();
    private readonly SolidColorBrush _transparentBrush = new(Colors.Transparent);
    private readonly Dictionary<SnapColor, SolidColorBrush> _annotationBrushes = new();

    // Persistent selection mask and active-drag shapes updated in place during PointerMoved.
    private readonly Rectangle _maskTop;
    private readonly Rectangle _maskBottom;
    private readonly Rectangle _maskLeft;
    private readonly Rectangle _maskRight;
    private readonly Rectangle _selectionBorder;
    private readonly Rectangle _activeRect = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly Line _activeArrowShaft = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly Line _activeArrowLeft = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly Line _activeArrowRight = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly Polyline _activePen = new() { StrokeLineJoin = PenLineJoin.Round, IsHitTestVisible = false, Visibility = Visibility.Collapsed };

    private SnapToolKind _activeTool = SnapToolKind.Select;
    private bool _dragging;
    private SnapPoint _dragStart;
    private readonly List<SnapPoint> _dragPoints = [];
    private Button? _copyButton;
    private Button? _attachButton;

    // "Close requested" and "close completion delivered" are tracked separately so the
    // owner is notified exactly once no matter how the window is closed.
    private int _closeRequested;
    private int _closeNotified;

    private int _exporting;

    internal SnapOverlayWindow(
        VirtualDesktopMapper mapper,
        SnapImageBuffer buffer,
        string profileDirectory,
        ElementTheme theme,
        Action<string> onAttachPng,
        Action<string> onStatusNotice,
        Action onClosed)
    {
        _mapper = mapper;
        _buffer = buffer;
        _session = new SnapAnnotationSession(buffer.Width, buffer.Height);
        _profileDirectory = profileDirectory;
        _onAttachPng = onAttachPng;
        _onStatusNotice = onStatusNotice;
        _onClosed = onClosed;

        Title = "Misi 截图标注";

        var bitmap = new WriteableBitmap(buffer.Width, buffer.Height);
        using (var stream = bitmap.PixelBuffer.AsStream())
        {
            stream.Write(buffer.Pixels, 0, buffer.Pixels.Length);
        }
        _frozenImage.Source = bitmap;

        _maskTop = new Rectangle { Fill = _dimMaskBrush, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        _maskBottom = new Rectangle { Fill = _dimMaskBrush, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        _maskLeft = new Rectangle { Fill = _dimMaskBrush, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        _maskRight = new Rectangle { Fill = _dimMaskBrush, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        _selectionBorder = new Rectangle
        {
            Stroke = _selectionBorderBrush,
            StrokeThickness = 2,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };
        _canvas.Children.Add(_maskTop);
        _canvas.Children.Add(_maskBottom);
        _canvas.Children.Add(_maskLeft);
        _canvas.Children.Add(_maskRight);
        _canvas.Children.Add(_selectionBorder);
        _canvas.Children.Add(_committedLayer);
        _canvas.Children.Add(_activeRect);
        _canvas.Children.Add(_activeArrowShaft);
        _canvas.Children.Add(_activeArrowLeft);
        _canvas.Children.Add(_activeArrowRight);
        _canvas.Children.Add(_activePen);

        _canvas.PointerPressed += OnCanvasPointerPressed;
        _canvas.PointerMoved += OnCanvasPointerMoved;
        _canvas.PointerReleased += OnCanvasPointerReleased;
        _canvas.SizeChanged += (_, _) => RedrawAll();

        _root.RequestedTheme = theme;
        _root.KeyDown += OnRootKeyDown;
        _root.Children.Add(_frozenImage);
        _root.Children.Add(_canvas);
        _root.Children.Add(BuildToolbar(theme));

        Content = _root;
        Closed += (_, _) => NotifyClosed();

        ConfigureFullscreenTopmost();
        SelectTool(SnapToolKind.Select);
        UpdateHistoryButtons();
    }

    /// <summary>True once the overlay has been asked to close or has finished closing.</summary>
    internal bool IsClosed => Volatile.Read(ref _closeRequested) != 0 || Volatile.Read(ref _closeNotified) != 0;

    internal void Open()
    {
        if (IsClosed) return;
        Activate();
        var hwnd = WindowNative.GetWindowHandle(this);
        if (hwnd != IntPtr.Zero)
        {
            Win32MultimodalInterop.SetWindowPos(
                hwnd,
                Win32MultimodalInterop.HWND_TOPMOST,
                _mapper.VirtualLeft,
                _mapper.VirtualTop,
                _mapper.VirtualWidth,
                _mapper.VirtualHeight,
                Win32MultimodalInterop.SWP_SHOWWINDOW | Win32MultimodalInterop.SWP_FRAMECHANGED);
        }
        RedrawAll();
    }

    internal void CloseSafely()
    {
        if (Interlocked.Exchange(ref _closeRequested, 1) == 0)
        {
            try { Close(); } catch { /* ignore shutdown race */ }
        }

        // Closed normally delivers the notification; if Close failed or did not raise it, deliver it here.
        // NotifyClosed is idempotent, so the owner is informed exactly once.
        NotifyClosed();
    }

    private void NotifyClosed()
    {
        if (Interlocked.Exchange(ref _closeNotified, 1) != 0) return;
        Interlocked.Exchange(ref _closeRequested, 1);
        try { _onClosed(); } catch { /* owner cleanup must not break window teardown */ }
    }

    private void ConfigureFullscreenTopmost()
    {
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
    }

    private Border BuildToolbar(ElementTheme theme)
    {
        var palette = Misi.Native.Core.Experience.NativeThemePalette.For(theme == ElementTheme.Dark);
        _selectionBorderBrush.Color = _toolActiveBrush.Color = NativeMotion.FromRgb(palette.FocusVisual);
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };

        AddToolButton(panel, SnapToolKind.Select, "框选");
        AddToolButton(panel, SnapToolKind.Rectangle, "矩形");
        AddToolButton(panel, SnapToolKind.Arrow, "箭头");
        AddToolButton(panel, SnapToolKind.Pen, "画笔");
        AddToolButton(panel, SnapToolKind.Highlight, "高亮");
        AddToolButton(panel, SnapToolKind.Mosaic, "马赛克");

        _undoButton.Click += (_, _) => { if (_session.Undo()) { UpdateHistoryButtons(); RebuildCommittedAnnotations(); } };
        _redoButton.Click += (_, _) => { if (_session.Redo()) { UpdateHistoryButtons(); RebuildCommittedAnnotations(); } };
        var resetButton = new Button { Content = "重置", FontSize = 12 };
        resetButton.Click += (_, _) =>
        {
            _session.ClearAnnotations();
            _session.ResetSelection();
            UpdateHistoryButtons();
            RedrawAll();
        };

        var copyButton = new Button { Content = "复制", FontSize = 12 };
        copyButton.Click += (_, _) => _ = CopyToClipboardAsync();
        _copyButton = copyButton;

        var attachButton = NativeStyles.ApplyPrimary(new Button { Content = "附加到输入框", FontSize = 13 });
        attachButton.Click += (_, _) => _ = CommitAttachToComposerAsync();
        _attachButton = attachButton;

        var cancelButton = new Button { Content = "取消 (Esc)", FontSize = 12 };
        cancelButton.Click += (_, _) => CloseSafely();

        _hintText.Text = "拖拽框选或标注 · Enter 附加 · Esc 取消";
        _hintText.Foreground = new SolidColorBrush(NativeMotion.FromRgb(palette.Secondary));

        panel.Children.Add(_undoButton);
        panel.Children.Add(_redoButton);
        panel.Children.Add(resetButton);
        panel.Children.Add(copyButton);
        panel.Children.Add(attachButton);
        panel.Children.Add(cancelButton);
        panel.Children.Add(_hintText);

        return new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 18, 0, 0),
            Padding = new Thickness(12, 8, 12, 8),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(NativeMotion.FromRgb(palette.Card, 248)),
            BorderBrush = new SolidColorBrush(NativeMotion.FromRgb(palette.Outline)),
            Child = new ScrollViewer
            {
                Content = panel, HorizontalScrollMode = ScrollMode.Enabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            },
        };
    }

    private void AddToolButton(StackPanel panel, SnapToolKind kind, string label)
    {
        var btn = new Button { Content = label, FontSize = 12 };
        btn.Click += (_, _) => SelectTool(kind);
        _toolButtons[kind] = btn;
        panel.Children.Add(btn);
    }

    private void SelectTool(SnapToolKind kind)
    {
        _activeTool = kind;
        foreach (var (tool, button) in _toolButtons)
        {
            bool active = tool == kind;
            button.BorderThickness = new Thickness(active ? 2 : 1);
            button.BorderBrush = active ? _toolActiveBrush : _transparentBrush;
        }
    }

    private void UpdateHistoryButtons()
    {
        _undoButton.IsEnabled = _session.CanUndo;
        _redoButton.IsEnabled = _session.CanRedo;
    }

    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            CloseSafely();
            return;
        }

        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            _ = CommitAttachToComposerAsync();
            return;
        }

        bool ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(CoreVirtualKeyStates.Down);
        if (ctrl && e.Key == VirtualKey.Z)
        {
            e.Handled = true;
            if (_session.Undo()) { UpdateHistoryButtons(); RebuildCommittedAnnotations(); }
        }
        else if (ctrl && e.Key == VirtualKey.Y)
        {
            e.Handled = true;
            if (_session.Redo()) { UpdateHistoryButtons(); RebuildCommittedAnnotations(); }
        }
        else if (ctrl && e.Key == VirtualKey.C)
        {
            e.Handled = true;
            _ = CopyToClipboardAsync();
        }
    }

    private void OnCanvasPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(_canvas);
        if (!point.Properties.IsLeftButtonPressed) return;

        _canvas.CapturePointer(e.Pointer);
        _dragging = true;
        _dragStart = DipToImagePoint(point.Position);
        _dragPoints.Clear();
        _dragPoints.Add(_dragStart);
        HideActivePreview();
        if (_activeTool == SnapToolKind.Pen)
        {
            _activePen.Points.Clear();
            _activePen.Stroke = GetAnnotationBrush(SnapColor.Red);
            _activePen.StrokeThickness = 3;
            _activePen.Points.Add(ImageToDipPoint(_dragStart));
            _activePen.Visibility = Visibility.Visible;
        }
    }

    private void OnCanvasPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        var current = DipToImagePoint(e.GetCurrentPoint(_canvas).Position);
        if (_activeTool == SnapToolKind.Pen)
        {
            if (_dragPoints.Count == 0 || _dragPoints[^1] != current)
            {
                _dragPoints.Add(current);
                _activePen.Points.Add(ImageToDipPoint(current));
            }
            return;
        }

        if (_dragPoints.Count == 1) _dragPoints.Add(current);
        else _dragPoints[^1] = current;

        if (_activeTool == SnapToolKind.Select)
        {
            var activeSelection = SnapRect.FromPoints(_dragStart, current).ClampTo(_buffer.Width, _buffer.Height);
            UpdateSelectionMask(activeSelection);
        }
        else
        {
            UpdateActiveAnnotationPreview();
        }
    }

    private void OnCanvasPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        _canvas.ReleasePointerCapture(e.Pointer);
        HideActivePreview();

        var end = DipToImagePoint(e.GetCurrentPoint(_canvas).Position);
        if (_activeTool == SnapToolKind.Select)
        {
            _session.SetSelection(_dragStart, end);
            UpdateSelectionMask(_session.Selection);
        }
        else
        {
            if (_dragPoints.Count == 1) _dragPoints.Add(end);
            else _dragPoints[^1] = end;

            var color = _activeTool == SnapToolKind.Highlight ? SnapColor.HighlightYellow : SnapColor.Red;
            int thickness = _activeTool == SnapToolKind.Mosaic ? 5 : 3;
            _session.AddAnnotation(new SnapAnnotation(_activeTool, color, thickness, _dragPoints.ToArray()));
            UpdateHistoryButtons();
            RebuildCommittedAnnotations();
        }

        _dragPoints.Clear();
    }

    private bool TryBeginExport()
    {
        if (IsClosed) return false;
        if (Interlocked.CompareExchange(ref _exporting, 1, 0) != 0) return false;
        SetExportButtonsEnabled(false);
        return true;
    }

    private void EndExport()
    {
        Interlocked.Exchange(ref _exporting, 0);
        if (!IsClosed) SetExportButtonsEnabled(true);
    }

    private void SetExportButtonsEnabled(bool enabled)
    {
        if (_attachButton is not null) _attachButton.IsEnabled = enabled;
        if (_copyButton is not null) _copyButton.IsEnabled = enabled;
    }

    /// <summary>Snapshots the selection on the UI thread, then crops and encodes PNG on a worker thread.</summary>
    private Task<byte[]> EncodeSelectionPngAsync()
    {
        var selection = _session.Selection;
        var annotations = _session.Annotations.ToArray();
        var buffer = _buffer;
        return Task.Run(() =>
        {
            var rendered = buffer.RenderCroppedWithAnnotations(selection, annotations);
            return rendered.EncodePng();
        });
    }

    private async Task CommitAttachToComposerAsync()
    {
        if (!TryBeginExport()) return;
        try
        {
            var pngBytes = await EncodeSelectionPngAsync();
            if (IsClosed) return;
            var path = await Task.Run(() => SnapFileHelper.SaveTempPng(_profileDirectory, pngBytes));
            if (IsClosed)
            {
                TryDeleteTempFile(path);
                return;
            }
            CloseSafely();
            _onAttachPng(path);
        }
        catch (Exception)
        {
            if (!IsClosed) _onStatusNotice("截图标注导出失败，请重试");
        }
        finally
        {
            EndExport();
        }
    }

    private async Task CopyToClipboardAsync()
    {
        if (!TryBeginExport()) return;
        try
        {
            var pngBytes = await EncodeSelectionPngAsync();
            if (IsClosed) return;

            var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(pngBytes.AsBuffer());
            stream.Seek(0);

            var package = new DataPackage();
            package.SetBitmap(RandomAccessStreamReference.CreateFromStream(stream));
            Clipboard.SetContent(package);
            Clipboard.Flush();
            _onStatusNotice("已复制截图标注到剪贴板");
            CloseSafely();
        }
        catch (Exception)
        {
            if (!IsClosed) _onStatusNotice("无法复制截图到剪贴板，请尝试直接附加到输入框");
        }
        finally
        {
            EndExport();
        }
    }

    private static void TryDeleteTempFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* best-effort cleanup */ }
    }

    private SnapPoint DipToImagePoint(Point dip)
    {
        double cw = Math.Max(1.0, _canvas.ActualWidth);
        double ch = Math.Max(1.0, _canvas.ActualHeight);
        int x = Math.Clamp((int)Math.Round(dip.X * _buffer.Width / cw), 0, _buffer.Width - 1);
        int y = Math.Clamp((int)Math.Round(dip.Y * _buffer.Height / ch), 0, _buffer.Height - 1);
        return new SnapPoint(x, y);
    }

    private Point ImageToDipPoint(SnapPoint pt)
    {
        double cw = Math.Max(1.0, _canvas.ActualWidth);
        double ch = Math.Max(1.0, _canvas.ActualHeight);
        return new Point(pt.X * cw / _buffer.Width, pt.Y * ch / _buffer.Height);
    }

    private SolidColorBrush GetAnnotationBrush(SnapColor color)
    {
        if (_annotationBrushes.TryGetValue(color, out var cached)) return cached;
        var brush = new SolidColorBrush(Color.FromArgb(color.A, color.R, color.G, color.B));
        _annotationBrushes[color] = brush;
        return brush;
    }

    private void RedrawAll()
    {
        if (_canvas.ActualWidth <= 0 || _canvas.ActualHeight <= 0) return;

        var activeSelection = _dragging && _activeTool == SnapToolKind.Select && _dragPoints.Count >= 2
            ? SnapRect.FromPoints(_dragStart, _dragPoints[^1]).ClampTo(_buffer.Width, _buffer.Height)
            : _session.Selection;

        UpdateSelectionMask(activeSelection);
        RebuildCommittedAnnotations();

        if (_dragging && _activeTool != SnapToolKind.Select && _dragPoints.Count >= 2)
        {
            UpdateActiveAnnotationPreview();
        }
        else
        {
            HideActivePreview();
        }
    }

    private void HideActivePreview()
    {
        _activeRect.Visibility = Visibility.Collapsed;
        _activeArrowShaft.Visibility = Visibility.Collapsed;
        _activeArrowLeft.Visibility = Visibility.Collapsed;
        _activeArrowRight.Visibility = Visibility.Collapsed;
        _activePen.Visibility = Visibility.Collapsed;
        _activePen.Points.Clear();
    }

    private void UpdateSelectionMask(SnapRect selection)
    {
        double cw = _canvas.ActualWidth;
        double ch = _canvas.ActualHeight;
        if (cw <= 0 || ch <= 0) return;

        var topLeft = ImageToDipPoint(new SnapPoint(selection.X, selection.Y));
        var bottomRight = ImageToDipPoint(new SnapPoint(selection.Right, selection.Bottom));
        double sx = topLeft.X;
        double sy = topLeft.Y;
        double sw = Math.Max(0, bottomRight.X - topLeft.X);
        double sh = Math.Max(0, bottomRight.Y - topLeft.Y);

        UpdateMaskRect(_maskTop, 0, 0, cw, sy);
        UpdateMaskRect(_maskBottom, 0, sy + sh, cw, Math.Max(0, ch - (sy + sh)));
        UpdateMaskRect(_maskLeft, 0, sy, sx, sh);
        UpdateMaskRect(_maskRight, sx + sw, sy, Math.Max(0, cw - (sx + sw)), sh);

        _selectionBorder.Width = sw;
        _selectionBorder.Height = sh;
        Canvas.SetLeft(_selectionBorder, sx);
        Canvas.SetTop(_selectionBorder, sy);
        _selectionBorder.Visibility = Visibility.Visible;
    }

    private static void UpdateMaskRect(Rectangle rect, double x, double y, double w, double h)
    {
        if (w <= 0 || h <= 0)
        {
            rect.Visibility = Visibility.Collapsed;
            return;
        }
        rect.Width = w;
        rect.Height = h;
        Canvas.SetLeft(rect, x);
        Canvas.SetTop(rect, y);
        rect.Visibility = Visibility.Visible;
    }

    private void UpdateActiveAnnotationPreview()
    {
        if (_dragPoints.Count < 2 || _canvas.ActualWidth <= 0 || _canvas.ActualHeight <= 0) return;

        var previewColor = _activeTool == SnapToolKind.Highlight ? SnapColor.HighlightYellow : SnapColor.Red;
        var strokeBrush = GetAnnotationBrush(previewColor);

        switch (_activeTool)
        {
            case SnapToolKind.Rectangle:
            case SnapToolKind.Highlight:
            case SnapToolKind.Mosaic:
            {
                var p1 = ImageToDipPoint(_dragPoints[0]);
                var p2 = ImageToDipPoint(_dragPoints[^1]);
                double x = Math.Min(p1.X, p2.X);
                double y = Math.Min(p1.Y, p2.Y);
                double w = Math.Abs(p2.X - p1.X);
                double h = Math.Abs(p2.Y - p1.Y);

                _activeRect.Width = w;
                _activeRect.Height = h;
                if (_activeTool == SnapToolKind.Rectangle)
                {
                    _activeRect.Fill = null;
                    _activeRect.Stroke = strokeBrush;
                    _activeRect.StrokeThickness = 3;
                }
                else if (_activeTool == SnapToolKind.Highlight)
                {
                    _activeRect.Stroke = null;
                    _activeRect.StrokeThickness = 0;
                    _activeRect.Fill = strokeBrush;
                }
                else
                {
                    _activeRect.Fill = _mosaicFillBrush;
                    _activeRect.Stroke = _mosaicStrokeBrush;
                    _activeRect.StrokeThickness = 1;
                }
                Canvas.SetLeft(_activeRect, x);
                Canvas.SetTop(_activeRect, y);
                _activeRect.Visibility = Visibility.Visible;
                break;
            }
            case SnapToolKind.Arrow:
            {
                var p1 = ImageToDipPoint(_dragPoints[0]);
                var p2 = ImageToDipPoint(_dragPoints[^1]);
                UpdateLine(_activeArrowShaft, p1, p2, strokeBrush, 3);

                double angle = Math.Atan2(p2.Y - p1.Y, p2.X - p1.X);
                const double head = 14;
                const double spread = Math.PI / 6.0;
                var left = new Point(p2.X - head * Math.Cos(angle - spread), p2.Y - head * Math.Sin(angle - spread));
                var right = new Point(p2.X - head * Math.Cos(angle + spread), p2.Y - head * Math.Sin(angle + spread));
                UpdateLine(_activeArrowLeft, p2, left, strokeBrush, 3);
                UpdateLine(_activeArrowRight, p2, right, strokeBrush, 3);
                break;
            }
            case SnapToolKind.Pen:
            {
                _activePen.Points.Clear();
                _activePen.Stroke = strokeBrush;
                _activePen.StrokeThickness = 3;
                foreach (var pt in _dragPoints) _activePen.Points.Add(ImageToDipPoint(pt));
                _activePen.Visibility = Visibility.Visible;
                break;
            }
        }
    }

    private static void UpdateLine(Line line, Point a, Point b, Brush brush, double thickness)
    {
        line.X1 = a.X;
        line.Y1 = a.Y;
        line.X2 = b.X;
        line.Y2 = b.Y;
        line.Stroke = brush;
        line.StrokeThickness = thickness;
        line.Visibility = Visibility.Visible;
    }

    private void RebuildCommittedAnnotations()
    {
        _committedLayer.Children.Clear();
        if (_canvas.ActualWidth <= 0 || _canvas.ActualHeight <= 0) return;

        foreach (var item in _session.Annotations)
        {
            DrawCommittedAnnotation(item);
        }
    }

    private void DrawCommittedAnnotation(SnapAnnotation item)
    {
        if (item.Points.Count < 2) return;
        var strokeBrush = GetAnnotationBrush(item.Color);

        switch (item.Kind)
        {
            case SnapToolKind.Rectangle:
            case SnapToolKind.Highlight:
            case SnapToolKind.Mosaic:
            {
                var p1 = ImageToDipPoint(item.Points[0]);
                var p2 = ImageToDipPoint(item.Points[^1]);
                double x = Math.Min(p1.X, p2.X);
                double y = Math.Min(p1.Y, p2.Y);
                double w = Math.Abs(p2.X - p1.X);
                double h = Math.Abs(p2.Y - p1.Y);

                var rect = new Rectangle
                {
                    Width = w,
                    Height = h,
                    IsHitTestVisible = false,
                };
                if (item.Kind == SnapToolKind.Rectangle)
                {
                    rect.Stroke = strokeBrush;
                    rect.StrokeThickness = Math.Max(2, item.Thickness);
                }
                else if (item.Kind == SnapToolKind.Highlight)
                {
                    rect.Fill = strokeBrush;
                }
                else
                {
                    rect.Fill = _mosaicFillBrush;
                    rect.Stroke = _mosaicStrokeBrush;
                    rect.StrokeThickness = 1;
                }
                Canvas.SetLeft(rect, x);
                Canvas.SetTop(rect, y);
                _committedLayer.Children.Add(rect);
                break;
            }
            case SnapToolKind.Arrow:
            {
                var p1 = ImageToDipPoint(item.Points[0]);
                var p2 = ImageToDipPoint(item.Points[^1]);
                AddCommittedLine(p1, p2, strokeBrush, Math.Max(2, item.Thickness));

                double angle = Math.Atan2(p2.Y - p1.Y, p2.X - p1.X);
                const double head = 14;
                const double spread = Math.PI / 6.0;
                var left = new Point(p2.X - head * Math.Cos(angle - spread), p2.Y - head * Math.Sin(angle - spread));
                var right = new Point(p2.X - head * Math.Cos(angle + spread), p2.Y - head * Math.Sin(angle + spread));
                AddCommittedLine(p2, left, strokeBrush, Math.Max(2, item.Thickness));
                AddCommittedLine(p2, right, strokeBrush, Math.Max(2, item.Thickness));
                break;
            }
            case SnapToolKind.Pen:
            {
                var poly = new Polyline
                {
                    Stroke = strokeBrush,
                    StrokeThickness = Math.Max(2, item.Thickness),
                    StrokeLineJoin = PenLineJoin.Round,
                    IsHitTestVisible = false,
                };
                foreach (var pt in item.Points)
                {
                    poly.Points.Add(ImageToDipPoint(pt));
                }
                _committedLayer.Children.Add(poly);
                break;
            }
        }
    }

    private void AddCommittedLine(Point a, Point b, Brush brush, double thickness)
    {
        _committedLayer.Children.Add(new Line
        {
            X1 = a.X,
            Y1 = a.Y,
            X2 = b.X,
            Y2 = b.Y,
            Stroke = brush,
            StrokeThickness = thickness,
            IsHitTestVisible = false,
        });
    }
}
