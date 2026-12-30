using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Misi.Native.Core.Multimodal;

namespace Misi.Native.App.Multimodal;

/// <summary>
/// Manages Win32 global hotkeys (<c>RegisterHotKey</c> via window subclassing) with zero idle wakeups.
/// Combo hotkeys (voice toggle, snap, and combo push-to-talk) use <c>WM_HOTKEY</c> + <c>MOD_NOREPEAT</c>;
/// combo PTT dynamically registers Raw Input (<c>RIDEV_INPUTSINK</c>) only while held to detect key-up
/// and immediately removes it (<c>RIDEV_REMOVE</c>) on release, cancel, or dispose.
/// A low-level keyboard hook (<c>WH_KEYBOARD_LL</c>) is installed only when the user explicitly enables
/// single-key PTT (such as Right Alt or Right Ctrl) that <c>RegisterHotKey</c> cannot express.
/// </summary>
internal sealed class GlobalHotkeyAndPttService : IDisposable
{
    private const int HotkeyIdVoice = 0x4D01;
    private const int HotkeyIdSnap = 0x4D02;
    private const int HotkeyIdPtt = 0x4D03;
    private static readonly UIntPtr SubclassId = new(0x4D10);

    private readonly IntPtr _hwnd;
    private readonly DispatcherQueue _dispatcher;
    private readonly Func<bool> _isVoiceActive;
    private readonly Win32MultimodalInterop.SubclassProc _subclassProc;
    private readonly Win32MultimodalInterop.LowLevelKeyboardProc _keyboardProc;

    private bool _subclassInstalled;
    private bool _voiceRegistered;
    private bool _snapRegistered;
    private bool _pttHotkeyRegistered;
    private bool _rawInputRegistered;
    private bool _comboPttHeld;
    private ParsedShortcut? _pttComboShortcut;
    private IntPtr _hookHandle;
    private uint _pttVk;
    private bool _pttEnabled;
    private readonly PttHookTracker _pttTracker = new();
    private bool _disposed;

    internal event Action? VoiceToggleTriggered;
    internal event Action? SnapTriggered;
    internal event Action? PttKeyDown;
    internal event Action? PttKeyUp;
    internal event Action<string>? PttCancelled;
    internal event Action? EscapePressedWhileActive;

    internal string? VoiceShortcutError { get; private set; }
    internal string? SnapShortcutError { get; private set; }
    internal string? PttShortcutError { get; private set; }
    internal bool PttHookActive => _hookHandle != IntPtr.Zero || _pttHotkeyRegistered;

    internal GlobalHotkeyAndPttService(IntPtr hwnd, DispatcherQueue dispatcher, Func<bool> isVoiceActive)
    {
        _hwnd = hwnd;
        _dispatcher = dispatcher;
        _isVoiceActive = isVoiceActive;
        _subclassProc = WindowSubclassCallback;
        _keyboardProc = LowLevelKeyboardCallback;

        if (_hwnd != IntPtr.Zero)
        {
            _subclassInstalled = Win32MultimodalInterop.SetWindowSubclass(_hwnd, _subclassProc, SubclassId, UIntPtr.Zero);
        }
    }

    internal void ApplyPreferences(MultimodalPreferences preferences)
    {
        if (_disposed) return;

        StopRawInputReleaseMonitor();
        ReleaseKeyboardHook();
        UnregisterHotkeys();
        VoiceShortcutError = null;
        SnapShortcutError = null;
        PttShortcutError = null;
        _pttComboShortcut = null;
        _comboPttHeld = false;

        var voiceParsed = string.IsNullOrWhiteSpace(preferences.VoiceToggleAccelerator)
            ? null
            : ShortcutParser.Parse(preferences.VoiceToggleAccelerator);
        var snapParsed = string.IsNullOrWhiteSpace(preferences.SnapAccelerator)
            ? null
            : ShortcutParser.Parse(preferences.SnapAccelerator);
        var comboPtt = preferences.Win32PttEnabled ? preferences.ResolvedPttComboShortcut : null;

        var bindings = new Dictionary<string, ParsedShortcut?>
        {
            ["voice"] = voiceParsed?.Success == true ? voiceParsed.Shortcut : null,
            ["snap"] = snapParsed?.Success == true ? snapParsed.Shortcut : null,
        };
        if (comboPtt is not null)
        {
            bindings["ptt"] = comboPtt;
        }
        var conflicts = ShortcutParser.DetectConflicts(bindings);

        if (voiceParsed is not null)
        {
            if (!voiceParsed.Success || voiceParsed.Shortcut is null)
            {
                VoiceShortcutError = voiceParsed.Error ?? "语音快捷键无效";
            }
            else if (_hwnd != IntPtr.Zero)
            {
                _voiceRegistered = Win32MultimodalInterop.RegisterHotKey(
                    _hwnd, HotkeyIdVoice, voiceParsed.Shortcut.Win32Modifiers, voiceParsed.Shortcut.VirtualKey);
                if (!_voiceRegistered)
                {
                    VoiceShortcutError = $"全局快捷键 {voiceParsed.Shortcut.Canonical} 已被其他程序占用";
                }
            }
        }

        if (snapParsed is not null)
        {
            if (!snapParsed.Success || snapParsed.Shortcut is null)
            {
                SnapShortcutError = snapParsed.Error ?? "截图快捷键无效";
            }
            else if (conflicts.Any(c => c.SecondName == "snap"))
            {
                SnapShortcutError = $"快捷键 {snapParsed.Shortcut.Canonical} 与语音快捷键冲突";
            }
            else if (_hwnd != IntPtr.Zero)
            {
                _snapRegistered = Win32MultimodalInterop.RegisterHotKey(
                    _hwnd, HotkeyIdSnap, snapParsed.Shortcut.Win32Modifiers, snapParsed.Shortcut.VirtualKey);
                if (!_snapRegistered)
                {
                    SnapShortcutError = $"全局快捷键 {snapParsed.Shortcut.Canonical} 已被其他程序占用";
                }
            }
        }

        _pttEnabled = preferences.Win32PttEnabled;
        _pttVk = MultimodalPreferences.GetVirtualKeyCode(preferences.ResolvedPttKey);
        _pttTracker.Reset();

        if (!_pttEnabled)
        {
            // Zero idle wakeups: neither WH_KEYBOARD_LL nor RIDEV_INPUTSINK is active when PTT is disabled.
            return;
        }

        if (comboPtt is not null)
        {
            if (conflicts.Any(c => c.SecondName == "ptt"))
            {
                PttShortcutError = $"按住说话快捷键 {comboPtt.Canonical} 与其他全局快捷键冲突";
                return;
            }
            if (_hwnd != IntPtr.Zero)
            {
                _pttHotkeyRegistered = Win32MultimodalInterop.RegisterHotKey(
                    _hwnd, HotkeyIdPtt, comboPtt.Win32Modifiers, comboPtt.VirtualKey);
                if (_pttHotkeyRegistered)
                {
                    _pttComboShortcut = comboPtt;
                }
                else
                {
                    PttShortcutError = $"按住说话快捷键 {comboPtt.Canonical} 已被其他程序占用";
                }
            }
            return;
        }

        // Single-key PTT (Right Alt / Right Ctrl) cannot be expressed by RegisterHotKey;
        // install WH_KEYBOARD_LL only when explicitly enabled by the user.
        EnsureKeyboardHook();
    }

    private void EnsureKeyboardHook()
    {
        if (_hookHandle != IntPtr.Zero || _disposed) return;
        var hMod = Win32MultimodalInterop.GetModuleHandle(null);
        _hookHandle = Win32MultimodalInterop.SetWindowsHookEx(
            Win32MultimodalInterop.WH_KEYBOARD_LL,
            _keyboardProc,
            hMod,
            0);
    }

    private void ReleaseKeyboardHook()
    {
        if (_hookHandle == IntPtr.Zero) return;
        Win32MultimodalInterop.UnhookWindowsHookEx(_hookHandle);
        _hookHandle = IntPtr.Zero;
        _pttTracker.Reset();
    }

    private bool StartRawInputReleaseMonitor()
    {
        if (_disposed || _hwnd == IntPtr.Zero) return false;
        if (_rawInputRegistered) return true;

        var devices = new[]
        {
            new Win32MultimodalInterop.RawInputDevice
            {
                UsagePage = Win32MultimodalInterop.HID_USAGE_PAGE_GENERIC,
                Usage = Win32MultimodalInterop.HID_USAGE_GENERIC_KEYBOARD,
                Flags = Win32MultimodalInterop.RIDEV_INPUTSINK,
                HwndTarget = _hwnd,
            },
        };
        _rawInputRegistered = Win32MultimodalInterop.RegisterRawInputDevices(
            devices,
            (uint)devices.Length,
            (uint)Marshal.SizeOf<Win32MultimodalInterop.RawInputDevice>());
        return _rawInputRegistered;
    }

    private void StopRawInputReleaseMonitor()
    {
        _comboPttHeld = false;
        if (!_rawInputRegistered) return;
        _rawInputRegistered = false;

        var devices = new[]
        {
            new Win32MultimodalInterop.RawInputDevice
            {
                UsagePage = Win32MultimodalInterop.HID_USAGE_PAGE_GENERIC,
                Usage = Win32MultimodalInterop.HID_USAGE_GENERIC_KEYBOARD,
                Flags = Win32MultimodalInterop.RIDEV_REMOVE,
                HwndTarget = IntPtr.Zero,
            },
        };
        _ = Win32MultimodalInterop.RegisterRawInputDevices(
            devices,
            (uint)devices.Length,
            (uint)Marshal.SizeOf<Win32MultimodalInterop.RawInputDevice>());
    }

    private void UnregisterHotkeys()
    {
        if (_hwnd == IntPtr.Zero) return;
        if (_voiceRegistered)
        {
            Win32MultimodalInterop.UnregisterHotKey(_hwnd, HotkeyIdVoice);
            _voiceRegistered = false;
        }
        if (_snapRegistered)
        {
            Win32MultimodalInterop.UnregisterHotKey(_hwnd, HotkeyIdSnap);
            _snapRegistered = false;
        }
        if (_pttHotkeyRegistered)
        {
            Win32MultimodalInterop.UnregisterHotKey(_hwnd, HotkeyIdPtt);
            _pttHotkeyRegistered = false;
        }
    }

    private IntPtr WindowSubclassCallback(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam, UIntPtr uIdSubclass, UIntPtr dwRefData)
    {
        if (!_disposed && uMsg == Win32MultimodalInterop.WM_HOTKEY)
        {
            int id = unchecked((int)wParam.ToInt64());
            if (id == HotkeyIdVoice)
            {
                _dispatcher.TryEnqueue(() => VoiceToggleTriggered?.Invoke());
                return IntPtr.Zero;
            }
            if (id == HotkeyIdSnap)
            {
                _dispatcher.TryEnqueue(() => SnapTriggered?.Invoke());
                return IntPtr.Zero;
            }
            if (id == HotkeyIdPtt)
            {
                if (!_comboPttHeld && _pttComboShortcut is not null && StartRawInputReleaseMonitor())
                {
                    _comboPttHeld = true;
                    _dispatcher.TryEnqueue(() => PttKeyDown?.Invoke());
                }
                return IntPtr.Zero;
            }
        }
        else if (!_disposed && uMsg == Win32MultimodalInterop.WM_INPUT && _rawInputRegistered)
        {
            ProcessRawInputMessage(lParam);
        }
        return Win32MultimodalInterop.DefSubclassProc(hWnd, uMsg, wParam, lParam);
    }

    private void ProcessRawInputMessage(IntPtr hRawInput)
    {
        var combo = _pttComboShortcut;
        if (!_comboPttHeld || combo is null || hRawInput == IntPtr.Zero) return;

        uint headerSize = (uint)Marshal.SizeOf<Win32MultimodalInterop.RawInputHeader>();
        uint requiredSize = 0;
        if (Win32MultimodalInterop.GetRawInputData(
                hRawInput,
                Win32MultimodalInterop.RID_INPUT,
                IntPtr.Zero,
                ref requiredSize,
                headerSize) != 0
            || requiredSize < Marshal.SizeOf<Win32MultimodalInterop.RawInputKeyboard>()
            || requiredSize > 1024)
        {
            return;
        }

        IntPtr buffer = Marshal.AllocHGlobal((int)requiredSize);
        try
        {
            uint read = Win32MultimodalInterop.GetRawInputData(
                hRawInput,
                Win32MultimodalInterop.RID_INPUT,
                buffer,
                ref requiredSize,
                headerSize);
            if (read == uint.MaxValue || read < Marshal.SizeOf<Win32MultimodalInterop.RawInputKeyboard>())
            {
                return;
            }

            var raw = Marshal.PtrToStructure<Win32MultimodalInterop.RawInputKeyboard>(buffer);
            if (raw.Header.Type != Win32MultimodalInterop.RIM_TYPEKEYBOARD) return;

            bool isBreak = (raw.Keyboard.Flags & Win32MultimodalInterop.RI_KEY_BREAK) != 0;
            var outcome = PttComboReleaseMatcher.Evaluate(combo, raw.Keyboard.VKey, isBreak);
            if (outcome == PttComboRawEvent.EscapeCancelled)
            {
                StopRawInputReleaseMonitor();
                _dispatcher.TryEnqueue(() => EscapePressedWhileActive?.Invoke());
            }
            else if (outcome == PttComboRawEvent.Released)
            {
                StopRawInputReleaseMonitor();
                _dispatcher.TryEnqueue(() => PttKeyUp?.Invoke());
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private IntPtr LowLevelKeyboardCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        // A low-level hook must always chain to the next hook; an escaping exception would
        // otherwise stall or drop keyboard input for the whole desktop.
        try
        {
            ProcessLowLevelKeyboardEvent(nCode, wParam, lParam);
        }
        catch (Exception)
        {
            // Swallow hook-side failures; input must keep flowing.
        }

        try
        {
            return Win32MultimodalInterop.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }
        catch (Exception)
        {
            return IntPtr.Zero;
        }
    }

    private void ProcessLowLevelKeyboardEvent(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0 || _disposed || lParam == IntPtr.Zero) return;

        uint msg = unchecked((uint)wParam.ToInt64());
        bool isDown = msg is Win32MultimodalInterop.WM_KEYDOWN or Win32MultimodalInterop.WM_SYSKEYDOWN;
        bool isUp = msg is Win32MultimodalInterop.WM_KEYUP or Win32MultimodalInterop.WM_SYSKEYUP;
        if (!isDown && !isUp) return;

        var info = Marshal.PtrToStructure<Win32MultimodalInterop.KbdLlHookStruct>(lParam);

        if (isDown && info.VkCode == Win32MultimodalInterop.VK_ESCAPE && _isVoiceActive())
        {
            // The PTT key may still be physically held; suppress its auto-repeat until the real key-up.
            _pttTracker.OnEscapeWhileActive();
            _dispatcher.TryEnqueue(() => EscapePressedWhileActive?.Invoke());
            return;
        }

        if (_pttEnabled)
        {
            HandlePttHookEvent(info, isDown, isUp);
        }
    }

    private void HandlePttHookEvent(Win32MultimodalInterop.KbdLlHookStruct info, bool isDown, bool isUp)
    {
        if (info.VkCode == _pttVk)
        {
            if (isDown)
            {
                // Detect AltGr (RightAlt paired with synthetic or pressed LCtrl).
                bool altGr = !_pttTracker.IsHeld
                    && !_pttTracker.IsSuppressedUntilKeyUp
                    && _pttVk == Win32MultimodalInterop.VK_RMENU
                    && (Win32MultimodalInterop.GetAsyncKeyState((int)Win32MultimodalInterop.VK_LCONTROL) & 0x8000) != 0;
                var signal = _pttTracker.OnPttKeyDown(altGr);
                if (signal == PttHookSignal.Pressed)
                {
                    _dispatcher.TryEnqueue(() => PttKeyDown?.Invoke());
                }
                else if (signal == PttHookSignal.Cancelled)
                {
                    _dispatcher.TryEnqueue(() => PttCancelled?.Invoke("altgr"));
                }
            }
            else if (isUp)
            {
                if (_pttTracker.OnPttKeyUp() == PttHookSignal.Released)
                {
                    _dispatcher.TryEnqueue(() => PttKeyUp?.Invoke());
                }
            }
            return;
        }

        // Any other non-injected key pressed while PTT key is held cancels PTT to avoid hijacking combos.
        if (isDown && _pttTracker.OnOtherKeyDown() == PttHookSignal.Cancelled)
        {
            bool isSyntheticAltGrCtrl = _pttVk == Win32MultimodalInterop.VK_RMENU
                && info.VkCode == Win32MultimodalInterop.VK_LCONTROL
                && (info.Flags & Win32MultimodalInterop.LLKHF_INJECTED) != 0;
            var reason = isSyntheticAltGrCtrl ? "altgr" : "combo";
            _dispatcher.TryEnqueue(() => PttCancelled?.Invoke(reason));
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopRawInputReleaseMonitor();
        ReleaseKeyboardHook();
        UnregisterHotkeys();
        if (_subclassInstalled && _hwnd != IntPtr.Zero)
        {
            Win32MultimodalInterop.RemoveWindowSubclass(_hwnd, _subclassProc, SubclassId);
            _subclassInstalled = false;
        }
    }
}
