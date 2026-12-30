using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Runtime.InteropServices;


namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private Task WindowPreview()
    {
        var list = new StackPanel { Spacing = 5 };
        var picker = new ScrollViewer { Content = list, MaxHeight = 260, Visibility = Visibility.Collapsed };
        var preview = new Border { Height = Math.Clamp(Scroller.ActualHeight - 385, 140, 360), Background = Muted, CornerRadius = new(12) };
        var empty = new StackPanel
        {
            Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Children = { new FontIcon { Glyph = "\uE7F4", FontSize = 36, Foreground = AccentText },
                Label("选择窗口查看实时画面", 14, Secondary) }
        };
        preview.Child = empty;
        var caption = Label("仅在本机显示，切换页面后停止。", 13, Secondary);
        var stop = new Button { Content = "停止预览", IsEnabled = false, Foreground = Danger, BorderBrush = Stroke, BorderThickness = new(1), CornerRadius = new(8) };
        var pause = new Button { Content = "暂停画面", IsEnabled = false, CornerRadius = new(8) };
        bool hidden = false;
        var focus = new Button { Content = "转到窗口", IsEnabled = false, CornerRadius = new(8) };
        NativePreview? active = null;
        pause.Click += (_, _) =>
        {
            hidden = !hidden;
            pause.Content = hidden ? "恢复画面" : "暂停画面";
            if (hidden)
            {
                var curtain = new StackPanel
                {
                    Spacing = 8,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        IconTile("\uE769", 36, 18, 10),
                        Label("画面已暂停", 14, Primary, heading: true),
                        Label("后台任务仍可继续运行，点击“恢复画面”重新查看", 12.5, MutedText),
                    },
                };
                foreach (var child in curtain.Children)
                    if (child is FrameworkElement fe) fe.HorizontalAlignment = HorizontalAlignment.Center;
                preview.Child = curtain;
                NativeMotion.AnimateEnter(curtain, 6f);
            }
            else preview.Child = null;
            Place();
        };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        void Stop()
        {
            active?.Dispose();
            active = null;
            hidden = false;
            pause.Content = "暂停画面";
            pause.IsEnabled = false;
            preview.Child = empty;
            caption.Text = "仅在本机显示，切换页面后停止。";
            stop.IsEnabled = focus.IsEnabled = false;
        }
        int enumGeneration = 0;
        var choose = new Button { Content = "选择窗口" };
        choose.Click += async (_, _) =>
        {
            var generation = ++enumGeneration;
            Stop();
            list.Children.Clear();
            picker.Visibility = Visibility.Visible;
            var targets = await Task.Run(NativePreview.Windows);
            if (generation != enumGeneration || !picker.IsLoaded) return;
            list.Children.Clear();
            foreach (var target in targets)
            {
                var select = new Button { Content = Label(target.Title), HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(select, target.Title);
                select.Click += (_, _) =>
                {
                    picker.Visibility = Visibility.Collapsed;
                    try
                    {
                        var owner = Microsoft.UI.Win32Interop.GetWindowFromWindowId(XamlRoot.ContentIslandEnvironment.AppWindowId);
                        active = new NativePreview(owner, target);
                        preview.Child = null;
                        caption.Text = target.Title;
                        stop.IsEnabled = focus.IsEnabled = pause.IsEnabled = true;
                        Notice("");
                        preview.UpdateLayout();
                        preview.StartBringIntoView();
                        Place();
                    }
                    catch (COMException) { Stop(); Notice("无法预览此窗口，请重新选择"); }
                };
                list.Children.Add(select);
            }
            if (list.Children.Count == 0) list.Children.Add(Label("没有可用窗口"));
        };
        actions.Children.Add(choose);
        actions.Children.Add(focus);
        actions.Children.Add(pause);
        actions.Children.Add(stop);
        stop.Click += (_, _) => Stop();
        focus.Click += (_, _) =>
        {
            if (active?.Focus() != true) Notice("无法切换，请通过任务栏打开窗口");
        };
        void Place()
        {
            if (active == null || preview.XamlRoot == null) return;
            var root = preview.XamlRoot;
            var point = preview.TransformToVisual(root.Content).TransformPoint(default);
            var scale = root.RasterizationScale;
            var origin = Scroller.TransformToVisual(root.Content).TransformPoint(default);
            var visible = !hidden && point.Y >= origin.Y - 1 && point.Y + preview.ActualHeight <= origin.Y + Scroller.ActualHeight + 1;
            if (!active.Place(point.X, point.Y, preview.ActualWidth, preview.ActualHeight, scale, visible))
            {
                Stop();
                Notice("预览窗口已关闭或不可用");
            }
        }
        void Scroll(object? sender, ScrollViewerViewChangedEventArgs e) => Place();
        void ResizePreview(object sender, SizeChangedEventArgs args) =>
            preview.Height = Math.Clamp(args.NewSize.Height - 245, 140, 360);
        preview.Loaded += (_, _) =>
        {
            preview.Height = Math.Clamp(Scroller.ActualHeight - 245, 140, 360);
            Scroller.SizeChanged += ResizePreview;
            Scroller.ViewChanged += Scroll;
        };
        preview.Unloaded += (_, _) =>
        {
            enumGeneration++;
            Scroller.SizeChanged -= ResizePreview;
            Scroller.ViewChanged -= Scroll;
            Stop();
        };
        preview.SizeChanged += (_, _) => Place();
        picker.SizeChanged += (_, _) => Place();
        Body.Children.Add(caption);
        Body.Children.Add(picker);
        Body.Children.Add(new ScrollViewer { Content = actions, HorizontalScrollMode = ScrollMode.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });
        var desk = new Grid { ColumnSpacing = 12, RowSpacing = 10 };
        desk.ColumnDefinitions.Add(new());
        desk.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        desk.RowDefinitions.Add(new() { Height = GridLength.Auto });
        desk.RowDefinitions.Add(new() { Height = GridLength.Auto });
        preview.VerticalAlignment = VerticalAlignment.Top;
        desk.Children.Add(preview);
        var controls = BuildSteps();
        desk.Children.Add(controls);
        desk.SizeChanged += (_, e) =>
        {
            bool narrow = e.NewSize.Width < 700;
            controls.Width = narrow ? double.NaN : 270;
            Grid.SetColumn(controls, narrow ? 0 : 1);
            Grid.SetRow(controls, narrow ? 1 : 0);
            Place();
        };
        Body.Children.Add(desk);
        return Task.CompletedTask;
    }
}

internal sealed class NativePreview : IDisposable
{
    internal sealed record Target(int Id, nint Handle, string Title);
    private nint _thumbnail;
    private readonly Target _target;

    private const uint DwmwaCloaked = 14;

    internal static List<Target> Windows()
    {
        var targets = new List<Target>();
        var currentPid = Environment.ProcessId;
        var titleBuffer = new char[512];

        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            if (GetWindowThreadProcessId(hwnd, out var pid) == 0 || pid == currentPid) return true;
            var length = GetWindowTextLengthW(hwnd);
            if (length <= 0) return true;
            if (DwmGetWindowAttribute(hwnd, DwmwaCloaked, out var cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;

            if (length + 1 > titleBuffer.Length) titleBuffer = new char[length + 1];
            var copied = GetWindowTextW(hwnd, titleBuffer, titleBuffer.Length);
            if (copied > 0)
            {
                targets.Add(new Target(pid, hwnd, new string(titleBuffer, 0, copied)));
            }
            return true;
        }, 0);

        return targets;
    }

    internal NativePreview(nint owner, Target target)
    {
        _target = target;
        if (!Exists()) throw new COMException();
        Marshal.ThrowExceptionForHR(DwmRegisterThumbnail(owner, target.Handle, out _thumbnail));
    }

    private bool Exists() => GetWindowThreadProcessId(_target.Handle, out var id) != 0 && id == _target.Id;
    internal bool Focus() => Exists() && SetForegroundWindow(_target.Handle);

    internal bool Place(double x, double y, double width, double height, double scale, bool visible)
    {
        if (!Exists() || DwmQueryThumbnailSourceSize(_thumbnail, out var size) != 0 || size.Width <= 0 || size.Height <= 0)
            return false;
        var ratio = Math.Min(width / size.Width, height / size.Height);
        var left = (int)((x + (width - ratio * size.Width) / 2) * scale);
        var top = (int)((y + (height - ratio * size.Height) / 2) * scale);
        var properties = new Properties
        {
            Flags = 1 | 8, Visible = visible ? 1 : 0,
            Left = left, Top = top, Right = left + (int)(ratio * size.Width * scale),
            Bottom = top + (int)(ratio * size.Height * scale),
        };
        return DwmUpdateThumbnailProperties(_thumbnail, ref properties) == 0;
    }

    public void Dispose()
    {
        if (_thumbnail != 0) DwmUnregisterThumbnail(_thumbnail);
        _thumbnail = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Properties
    {
        public uint Flags;
        public int Left, Top, Right, Bottom;
        public int SourceLeft, SourceTop, SourceRight, SourceBottom;
        public byte Opacity;
        public int Visible, ClientOnly;
    }

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, nint lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint handle);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLengthW(nint handle);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(nint handle, [Out] char[] lpString, int nMaxCount);

    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint handle, out int id);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint handle);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, uint dwAttribute, out int pvAttribute, int cbAttribute);
    [DllImport("dwmapi.dll")] private static extern int DwmRegisterThumbnail(nint owner, nint source, out nint thumbnail);
    [DllImport("dwmapi.dll")] private static extern int DwmUpdateThumbnailProperties(nint thumbnail, ref Properties properties);
    [DllImport("dwmapi.dll")] private static extern int DwmQueryThumbnailSourceSize(nint thumbnail, out global::Windows.Graphics.SizeInt32 size);
    [DllImport("dwmapi.dll")] private static extern int DwmUnregisterThumbnail(nint thumbnail);
}
