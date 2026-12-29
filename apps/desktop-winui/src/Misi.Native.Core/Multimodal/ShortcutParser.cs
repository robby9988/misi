using System.Text;

namespace Misi.Native.Core.Multimodal;

/// <summary>Win32 RegisterHotKey modifier bitmask values.</summary>
[Flags]
public enum ShortcutModifiers : uint
{
    None = 0x0000,
    Alt = 0x0001,
    Control = 0x0002,
    Shift = 0x0004,
    Win = 0x0008,
}

/// <summary>Normalized global shortcut ready for Win32 RegisterHotKey.</summary>
public sealed record ParsedShortcut(
    ShortcutModifiers Modifiers,
    uint VirtualKey,
    string KeyName,
    string Canonical)
{
    /// <summary>Win32 MOD_NOREPEAT flag to avoid repeated WM_HOTKEY firing while held.</summary>
    public const uint ModNoRepeat = 0x4000;

    public uint Win32Modifiers => (uint)Modifiers | ModNoRepeat;
}

/// <summary>Result of parsing a user-provided global shortcut string.</summary>
public sealed record ShortcutParseResult(bool Success, ParsedShortcut? Shortcut, string? Error)
{
    public static ShortcutParseResult Ok(ParsedShortcut shortcut) => new(true, shortcut, null);
    public static ShortcutParseResult Fail(string error) => new(false, null, error);
}

/// <summary>Conflict report when two named shortcut bindings map to the same key combination.</summary>
public sealed record ShortcutConflict(string FirstName, string SecondName, string Canonical);

/// <summary>Parses, normalizes, validates, and checks conflicts for global keyboard shortcuts.</summary>
public static class ShortcutParser
{
    public const int MaxAcceleratorLength = 64;

    private static readonly Dictionary<string, (uint Vk, string Canonical, bool AllowBare)> NamedKeys =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["Space"] = (0x20, "Space", false),
            ["Enter"] = (0x0D, "Enter", false),
            ["Return"] = (0x0D, "Enter", false),
            ["Tab"] = (0x09, "Tab", false),
            ["Backspace"] = (0x08, "Backspace", false),
            ["Insert"] = (0x2D, "Insert", false),
            ["Delete"] = (0x2E, "Delete", false),
            ["Home"] = (0x24, "Home", false),
            ["End"] = (0x23, "End", false),
            ["PageUp"] = (0x21, "PageUp", false),
            ["PageDown"] = (0x22, "PageDown", false),
            ["Up"] = (0x26, "Up", false),
            ["Down"] = (0x28, "Down", false),
            ["Left"] = (0x25, "Left", false),
            ["Right"] = (0x27, "Right", false),
            ["PrintScreen"] = (0x2C, "PrintScreen", true),
            ["Pause"] = (0x13, "Pause", true),
        };

    static ShortcutParser()
    {
        for (int i = 1; i <= 24; i++)
        {
            NamedKeys[$"F{i}"] = ((uint)(0x70 + i - 1), $"F{i}", true);
        }
    }

    public static ShortcutParseResult Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return ShortcutParseResult.Fail("快捷键不能为空");
        }

        var trimmed = raw.Trim();
        if (trimmed.Length > MaxAcceleratorLength)
        {
            return ShortcutParseResult.Fail($"快捷键长度不能超过 {MaxAcceleratorLength} 个字符");
        }

        if (trimmed.Any(char.IsControl))
        {
            return ShortcutParseResult.Fail("快捷键包含非法控制字符");
        }

        var parts = trimmed.Split('+', StringSplitOptions.TrimEntries);
        if (parts.Any(p => p.Length == 0))
        {
            return ShortcutParseResult.Fail("快捷键格式无效，存在空键名");
        }

        var modifiers = ShortcutModifiers.None;
        uint? primaryVk = null;
        string? primaryCanonical = null;
        bool allowBare = false;

        foreach (var token in parts)
        {
            if (TryParseModifier(token, out var mod))
            {
                if ((modifiers & mod) != 0)
                {
                    return ShortcutParseResult.Fail($"快捷键包含重复修饰键：{token}");
                }
                modifiers |= mod;
                continue;
            }

            if (primaryVk.HasValue)
            {
                return ShortcutParseResult.Fail("快捷键只能包含一个主键");
            }

            if (!TryParsePrimaryKey(token, out var vk, out var canonicalKey, out var bareAllowed))
            {
                return ShortcutParseResult.Fail($"不支持的按键：{token}");
            }

            primaryVk = vk;
            primaryCanonical = canonicalKey;
            allowBare = bareAllowed;
        }

        if (!primaryVk.HasValue || primaryCanonical is null)
        {
            return ShortcutParseResult.Fail("快捷键必须包含一个主键");
        }

        if (modifiers == ShortcutModifiers.None && !allowBare)
        {
            return ShortcutParseResult.Fail("全局快捷键必须包含修饰键（Ctrl/Alt/Shift/Win），或使用功能键（F1-F24）");
        }

        var canonical = BuildCanonical(modifiers, primaryCanonical);
        return ShortcutParseResult.Ok(new ParsedShortcut(modifiers, primaryVk.Value, primaryCanonical, canonical));
    }

    public static IReadOnlyList<ShortcutConflict> DetectConflicts(IReadOnlyDictionary<string, ParsedShortcut?> bindings)
    {
        ArgumentNullException.ThrowIfNull(bindings);
        var conflicts = new List<ShortcutConflict>();
        var seen = new Dictionary<(ShortcutModifiers, uint), string>();

        foreach (var (name, shortcut) in bindings)
        {
            if (shortcut is null) continue;
            var key = (shortcut.Modifiers, shortcut.VirtualKey);
            if (seen.TryGetValue(key, out var existing))
            {
                conflicts.Add(new ShortcutConflict(existing, name, shortcut.Canonical));
            }
            else
            {
                seen[key] = name;
            }
        }

        return conflicts;
    }

    private static bool TryParseModifier(string token, out ShortcutModifiers modifier)
    {
        if (token.Equals("Ctrl", StringComparison.OrdinalIgnoreCase)
            || token.Equals("Control", StringComparison.OrdinalIgnoreCase)
            || token.Equals("CommandOrControl", StringComparison.OrdinalIgnoreCase))
        {
            modifier = ShortcutModifiers.Control;
            return true;
        }

        if (token.Equals("Alt", StringComparison.OrdinalIgnoreCase)
            || token.Equals("Option", StringComparison.OrdinalIgnoreCase))
        {
            modifier = ShortcutModifiers.Alt;
            return true;
        }

        if (token.Equals("Shift", StringComparison.OrdinalIgnoreCase))
        {
            modifier = ShortcutModifiers.Shift;
            return true;
        }

        if (token.Equals("Win", StringComparison.OrdinalIgnoreCase)
            || token.Equals("Super", StringComparison.OrdinalIgnoreCase)
            || token.Equals("Meta", StringComparison.OrdinalIgnoreCase))
        {
            modifier = ShortcutModifiers.Win;
            return true;
        }

        modifier = ShortcutModifiers.None;
        return false;
    }

    private static bool TryParsePrimaryKey(string token, out uint vk, out string canonical, out bool allowBare)
    {
        if (token.Length == 1)
        {
            var ch = char.ToUpperInvariant(token[0]);
            if (ch is >= 'A' and <= 'Z')
            {
                vk = ch;
                canonical = ch.ToString();
                allowBare = false;
                return true;
            }
            if (ch is >= '0' and <= '9')
            {
                vk = ch;
                canonical = ch.ToString();
                allowBare = false;
                return true;
            }
        }

        if (NamedKeys.TryGetValue(token, out var named))
        {
            vk = named.Vk;
            canonical = named.Canonical;
            allowBare = named.AllowBare;
            return true;
        }

        vk = 0;
        canonical = string.Empty;
        allowBare = false;
        return false;
    }

    private static string BuildCanonical(ShortcutModifiers modifiers, string keyName)
    {
        var sb = new StringBuilder();
        if ((modifiers & ShortcutModifiers.Control) != 0) sb.Append("Ctrl+");
        if ((modifiers & ShortcutModifiers.Alt) != 0) sb.Append("Alt+");
        if ((modifiers & ShortcutModifiers.Shift) != 0) sb.Append("Shift+");
        if ((modifiers & ShortcutModifiers.Win) != 0) sb.Append("Win+");
        sb.Append(keyName);
        return sb.ToString();
    }
}
