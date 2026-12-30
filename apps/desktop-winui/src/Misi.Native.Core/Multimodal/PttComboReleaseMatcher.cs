namespace Misi.Native.Core.Multimodal;

/// <summary>Outcome of inspecting one Raw Input keyboard packet while a combo PTT hotkey is held.</summary>
public enum PttComboRawEvent
{
    None,
    Released,
    EscapeCancelled,
}

/// <summary>
/// Evaluates Raw Input keyboard transitions (<c>RAWKEYBOARD</c>) to detect release or Esc cancellation
/// of a combo push-to-talk hotkey registered via <c>RegisterHotKey</c>.
/// </summary>
public static class PttComboReleaseMatcher
{
    private const ushort VkShift = 0x10;
    private const ushort VkControl = 0x11;
    private const ushort VkMenu = 0x12;
    private const ushort VkEscape = 0x1B;
    private const ushort VkLWin = 0x5B;
    private const ushort VkRWin = 0x5C;
    private const ushort VkLShift = 0xA0;
    private const ushort VkRShift = 0xA1;
    private const ushort VkLControl = 0xA2;
    private const ushort VkRControl = 0xA3;
    private const ushort VkLMenu = 0xA4;
    private const ushort VkRMenu = 0xA5;

    public static PttComboRawEvent Evaluate(ParsedShortcut shortcut, ushort rawVKey, bool isKeyBreak)
    {
        ArgumentNullException.ThrowIfNull(shortcut);
        if (!isKeyBreak && rawVKey == VkEscape)
        {
            return PttComboRawEvent.EscapeCancelled;
        }
        if (!isKeyBreak)
        {
            return PttComboRawEvent.None;
        }
        if (rawVKey == shortcut.VirtualKey)
        {
            return PttComboRawEvent.Released;
        }
        if ((shortcut.Modifiers & ShortcutModifiers.Alt) != 0 && rawVKey is VkMenu or VkLMenu or VkRMenu)
        {
            return PttComboRawEvent.Released;
        }
        if ((shortcut.Modifiers & ShortcutModifiers.Control) != 0 && rawVKey is VkControl or VkLControl or VkRControl)
        {
            return PttComboRawEvent.Released;
        }
        if ((shortcut.Modifiers & ShortcutModifiers.Shift) != 0 && rawVKey is VkShift or VkLShift or VkRShift)
        {
            return PttComboRawEvent.Released;
        }
        if ((shortcut.Modifiers & ShortcutModifiers.Win) != 0 && rawVKey is VkLWin or VkRWin)
        {
            return PttComboRawEvent.Released;
        }
        return PttComboRawEvent.None;
    }
}
