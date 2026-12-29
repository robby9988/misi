using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Misi.Native.App.SystemIntegration;

/// <summary>
/// Native Win32 system tray icon via Shell_NotifyIconW + comctl32 window subclassing.
/// Supports left-click activation, context menu (show/hide, new task, close-to-tray toggle, exit),
/// automatic recovery on Explorer TaskbarCreated broadcasts, and guaranteed NIM_DELETE on dispose.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private const uint WmApp = 0x8000;
    private const uint WmTrayIcon = WmApp + 0x420;
    private const uint WmLButtonUp = 0x0202;
    private const uint WmLButtonDblClk = 0x0203;
    private const uint WmRButtonUp = 0x0205;
    private const uint WmContextMenu = 0x007B;
    private const uint WmNull = 0x0000;

    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;
    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;

    private const uint ImageIcon = 1;
    private const uint LrLoadFromFile = 0x00000010;
    private const uint LrDefaultSize = 0x00000040;
    private const nint IdiApplication = 32512;

    private const uint MfString = 0x00000000;
    private const uint MfSeparator = 0x00000800;
    private const uint MfChecked = 0x00000008;
    private const uint MfUnchecked = 0x00000000;
    private const uint TpmRightButton = 0x0002;
    private const uint TpmReturnCmd = 0x0100;
    private const uint TpmBottomAlign = 0x0020;

    private const uint IdmToggleWindow = 1001;
    private const uint IdmNewTask = 1002;
    private const uint IdmCloseToTray = 1003;
    private const uint IdmExit = 1004;
    private const uint TrayIconId = 1;
    private const nuint SubclassId = 0x4D535452; // "MSTR"

    private delegate nint SubclassProc(nint hWnd, uint uMsg, nuint wParam, nint lParam, nuint uIdSubclass, nuint dwRefData);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint cbSize;
        public nint hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public nint hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public nint hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NotifyIconData lpData);

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint hWnd, SubclassProc pfnSubclass, nuint uIdSubclass, nuint dwRefData);

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint hWnd, SubclassProc pfnSubclass, nuint uIdSubclass);

    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hWnd, uint uMsg, nuint wParam, nint lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint LoadImageW(nint hInst, string name, uint type, int cx, int cy, uint fuLoad);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint LoadIconW(nint hInstance, nint lpIconName);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint hIcon);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AppendMenuW(nint hMenu, uint uFlags, nuint uIDNewItem, string? lpNewItem);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint TrackPopupMenuEx(nint hMenu, uint uFlags, int x, int y, nint hwnd, nint lptpm);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyMenu(nint hMenu);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint lpPoint);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint hWnd, uint msg, nuint wParam, nint lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterWindowMessageW(string lpString);

    private readonly nint _hwnd;
    private readonly Func<bool> _isWindowVisible;
    private readonly Func<bool> _isCloseToTrayEnabled;
    private readonly SubclassProc _subclassProc;
    private readonly uint _taskbarCreatedMsg;
    private nint _hIcon;
    private bool _ownsIcon;
    private bool _subclassed;
    private bool _iconAdded;
    private int _disposed;

    public bool IsCreated => Volatile.Read(ref _disposed) == 0 && _iconAdded;

    public event Action? ActivateRequested;
    public event Action? ToggleWindowRequested;
    public event Action? NewTaskRequested;
    public event Action? ToggleCloseToTrayRequested;
    public event Action? ExitRequested;

    /// <summary>Optional provider of localized context-menu labels, evaluated each time the menu opens.</summary>
    public Func<TrayMenuLabels>? MenuLabelsProvider { get; set; }

    public TrayIconService(
        nint hwnd,
        string? iconPath,
        Func<bool> isWindowVisible,
        Func<bool> isCloseToTrayEnabled)
    {
        _hwnd = hwnd;
        _isWindowVisible = isWindowVisible;
        _isCloseToTrayEnabled = isCloseToTrayEnabled;
        _subclassProc = WindowProc;
        _taskbarCreatedMsg = RegisterWindowMessageW("TaskbarCreated");

        LoadTrayIcon(iconPath);
        if (_hwnd != 0)
        {
            _subclassed = SetWindowSubclass(_hwnd, _subclassProc, SubclassId, 0);
            AddIcon("Misi");
        }
    }

    public void UpdateTooltip(string tooltip)
    {
        if (Volatile.Read(ref _disposed) != 0 || !_iconAdded || _hwnd == 0) return;
        var nid = CreateNotifyIconData(tooltip);
        nid.uFlags = NifTip;
        Shell_NotifyIconW(NimModify, ref nid);
    }

    private void LoadTrayIcon(string? iconPath)
    {
        if (!string.IsNullOrWhiteSpace(iconPath) && File.Exists(iconPath))
        {
            _hIcon = LoadImageW(0, iconPath, ImageIcon, 0, 0, LrLoadFromFile | LrDefaultSize);
            if (_hIcon != 0)
            {
                _ownsIcon = true;
                return;
            }
        }
        _hIcon = LoadIconW(0, IdiApplication);
        _ownsIcon = false;
    }

    private void AddIcon(string tooltip)
    {
        if (_hwnd == 0 || Volatile.Read(ref _disposed) != 0) return;
        var nid = CreateNotifyIconData(tooltip);
        nid.uFlags = NifMessage | NifIcon | NifTip;
        _iconAdded = Shell_NotifyIconW(NimAdd, ref nid);
    }

    private NotifyIconData CreateNotifyIconData(string tooltip)
    {
        var safeTip = string.IsNullOrWhiteSpace(tooltip) ? "Misi" : tooltip;
        if (safeTip.Length > 127) safeTip = safeTip[..127];
        return new NotifyIconData
        {
            cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
            hWnd = _hwnd,
            uID = TrayIconId,
            uCallbackMessage = WmTrayIcon,
            hIcon = _hIcon,
            szTip = safeTip,
            szInfo = string.Empty,
            szInfoTitle = string.Empty,
        };
    }

    private nint WindowProc(nint hWnd, uint uMsg, nuint wParam, nint lParam, nuint uIdSubclass, nuint dwRefData)
    {
        try
        {
            if (Volatile.Read(ref _disposed) == 0)
            {
                if (uMsg == WmTrayIcon)
                {
                    var mouseMsg = (uint)(lParam.ToInt64() & 0xFFFF);
                    if (mouseMsg is WmLButtonUp or WmLButtonDblClk)
                    {
                        ActivateRequested?.Invoke();
                    }
                    else if (mouseMsg is WmRButtonUp or WmContextMenu)
                    {
                        ShowContextMenu();
                    }
                    return 0;
                }

                if (_taskbarCreatedMsg != 0 && uMsg == _taskbarCreatedMsg)
                {
                    AddIcon("Misi");
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"TrayIcon WindowProc error: {ex.GetType().Name}");
        }

        return DefSubclassProc(hWnd, uMsg, wParam, lParam);
    }

    private void ShowContextMenu()
    {
        var menu = CreatePopupMenu();
        if (menu == 0) return;

        try
        {
            TrayMenuLabels? labels = null;
            try { labels = MenuLabelsProvider?.Invoke(); } catch (Exception) { labels = null; }
            labels ??= TrayMenuLabels.Default;
            var toggleLabel = _isWindowVisible() ? labels.Hide : labels.Show;
            var closeToTrayFlags = MfString | (_isCloseToTrayEnabled() ? MfChecked : MfUnchecked);

            AppendMenuW(menu, MfString, IdmToggleWindow, toggleLabel);
            AppendMenuW(menu, MfString, IdmNewTask, labels.NewTask);
            AppendMenuW(menu, MfSeparator, 0, null);
            AppendMenuW(menu, closeToTrayFlags, IdmCloseToTray, labels.CloseToTray);
            AppendMenuW(menu, MfSeparator, 0, null);
            AppendMenuW(menu, MfString, IdmExit, labels.Exit);

            GetCursorPos(out var pt);
            SetForegroundWindow(_hwnd);
            var cmd = TrackPopupMenuEx(menu, TpmRightButton | TpmReturnCmd | TpmBottomAlign, pt.X, pt.Y, _hwnd, 0);
            PostMessageW(_hwnd, WmNull, 0, 0);

            switch (cmd)
            {
                case IdmToggleWindow:
                    ToggleWindowRequested?.Invoke();
                    break;
                case IdmNewTask:
                    NewTaskRequested?.Invoke();
                    break;
                case IdmCloseToTray:
                    ToggleCloseToTrayRequested?.Invoke();
                    break;
                case IdmExit:
                    ExitRequested?.Invoke();
                    break;
            }
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        if (_iconAdded && _hwnd != 0)
        {
            var nid = CreateNotifyIconData("Misi");
            Shell_NotifyIconW(NimDelete, ref nid);
            _iconAdded = false;
        }

        if (_subclassed && _hwnd != 0)
        {
            RemoveWindowSubclass(_hwnd, _subclassProc, SubclassId);
            _subclassed = false;
        }

        if (_ownsIcon && _hIcon != 0)
        {
            DestroyIcon(_hIcon);
            _hIcon = 0;
            _ownsIcon = false;
        }
    }
}

/// <summary>Localized labels for the tray context menu.</summary>
public sealed record TrayMenuLabels(string Show, string Hide, string NewTask, string CloseToTray, string Exit)
{
    public static TrayMenuLabels Default { get; } = new("显示主窗口", "隐藏主窗口", "新建任务", "关闭窗口时最小化到托盘", "退出 Misi");
}
