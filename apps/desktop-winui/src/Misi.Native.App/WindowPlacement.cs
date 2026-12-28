using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;
using WinRT.Interop;

namespace Misi.Native.App;

/// <summary>Converts the initial logical size to physical pixels on the window's monitor.</summary>
internal static class WindowPlacement
{
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    internal static void Center(Window window, int width, int height)
    {
        var appWindow = window.AppWindow;
        var work = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        var dpi = GetDpiForWindow(WindowNative.GetWindowHandle(window));
        if (dpi == 0 || work.Width <= 0 || work.Height <= 0) return;
        var scale = dpi / 96.0;
        var w = Math.Min(work.Width, (int)Math.Round(width * scale));
        var h = Math.Min(work.Height, (int)Math.Round(height * scale));
        appWindow.MoveAndResize(new RectInt32(work.X + (work.Width - w) / 2,
            work.Y + (work.Height - h) / 2, w, h));
    }
}
