using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Diagnostics;
using System.Runtime.InteropServices;


namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private Task WindowPreview()
    {
        var list = new StackPanel { Spacing = 5 };
        var picker = new ScrollViewer { Content = list, MaxHeight = 260, Visibility = Visibility.Collapsed };
        var preview = new Border { Height = Math.Clamp(ActualHeight - 385, 140, 360), Background = Muted, CornerRadius = new(12) };
        var empty = new StackPanel
        {
            Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Children = { new FontIcon { Glyph = "\uE7F4", FontSize = 36, Foreground = AccentText },
                Label("选择窗口查看实时画面", 14, Secondary) }
        };
        preview.Child = empty;
        var caption = Label("仅在本机显示，切换页面后停止。", 13, Secondary);
        var stop = new Button { Content = "停止预览", IsEnabled = false };
        var pause = new Button { Content = "暂停画面", IsEnabled = false };
        bool hidden = false;
        var focus = new Button { Content = "转到窗口", IsEnabled = false };
        NativePreview? active = null;
        pause.Click += (_, _) =>
        {
            hidden = !hidden;
            pause.Content = hidden ? "恢复画面" : "暂停画面";
            preview.Child = hidden ? Label("画面已隐藏，任务仍可继续") : null;
            if (preview.Child is TextBlock hint) hint.HorizontalAlignment = HorizontalAlignment.Center;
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
        var choose = new Button { Content = "选择窗口" };
        choose.Click += (_, _) =>
        {
            Stop();
            list.Children.Clear();
            picker.Visibility = Visibility.Visible;
            foreach (var target in NativePreview.Windows())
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

    internal static List<Target> Windows()
    {
        var targets = new List<Target>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.Id != Environment.ProcessId && process.MainWindowHandle != 0 && process.MainWindowTitle.Length > 0)
                        targets.Add(new(process.Id, process.MainWindowHandle, process.MainWindowTitle));
                }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // A process can exit or restrict access during enumeration.
                }
            }
        }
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

    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint handle, out int id);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint handle);
    [DllImport("dwmapi.dll")] private static extern int DwmRegisterThumbnail(nint owner, nint source, out nint thumbnail);
    [DllImport("dwmapi.dll")] private static extern int DwmUpdateThumbnailProperties(nint thumbnail, ref Properties properties);
    [DllImport("dwmapi.dll")] private static extern int DwmQueryThumbnailSourceSize(nint thumbnail, out global::Windows.Graphics.SizeInt32 size);
    [DllImport("dwmapi.dll")] private static extern int DwmUnregisterThumbnail(nint thumbnail);
}
