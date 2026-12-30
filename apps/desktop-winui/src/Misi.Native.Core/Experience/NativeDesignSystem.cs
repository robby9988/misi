using System.Globalization;

namespace Misi.Native.Core.Experience;

/// <summary>
/// Platform-agnostic visual tokens for Fluent Light and Mecha Dark themes, aligned to WCAG AA contrast
/// and strict semantic separation between destructive stop actions and constructive approvals.
/// </summary>
public sealed record NativeThemePalette(
    uint ShellCanvas,
    uint Surface,
    uint Tray,
    uint Card,
    uint Rail,
    uint Line,
    uint Outline,
    uint Ink,
    uint Secondary,
    uint Muted,
    uint Accent,
    uint PrimaryAction,
    uint Positive,
    uint Danger,
    uint FocusVisual,
    uint Tint,
    uint Wash,
    uint BlueIcon,
    uint GreenIcon,
    uint OrangeIcon,
    uint BrickIcon,
    uint PaperCanvas,
    uint PaperAccent,
    uint PaperAccentBorder)
{
    public static NativeThemePalette Light { get; } = new(
        ShellCanvas: 0xEDF2F8,
        Surface: 0xFFFFFF,
        Tray: 0xF4F7FB,
        Card: 0xFFFFFF,
        Rail: 0xFFFFFF,
        Line: 0xDAE2ED,
        Outline: 0xBDCADB,
        Ink: 0x16253A,
        Secondary: 0x344860,
        Muted: 0x54677E,
        Accent: 0x225DB5,
        PrimaryAction: 0x215EBA,
        Positive: 0x2D775E,
        Danger: 0xC82323,
        FocusVisual: 0x225DB5,
        Tint: 0xDBEBFF,
        Wash: 0xE0E9F4,
        BlueIcon: 0x285CA1,
        GreenIcon: 0x2D775E,
        OrangeIcon: 0xBA6328,
        BrickIcon: 0xA84D45,
        PaperCanvas: 0xF1F4F9,
        PaperAccent: 0x0C66B8,
        PaperAccentBorder: 0xBDE0FC);

    public static NativeThemePalette Dark { get; } = new(
        ShellCanvas: 0x0D141F,
        Surface: 0x131E2D,
        Tray: 0x101A28,
        Card: 0x1C2A3B,
        Rail: 0x182638,
        Line: 0x2D4056,
        Outline: 0x445C76,
        Ink: 0xF0F5FC,
        Secondary: 0xC5D3E5,
        Muted: 0x99ADC5,
        Accent: 0xE53935,
        PrimaryAction: 0x2D775E,
        Positive: 0x7AC7AA,
        Danger: 0xE53935,
        FocusVisual: 0x8FBBE8,
        Tint: 0x203B56,
        Wash: 0x233449,
        BlueIcon: 0x8FBBE8,
        GreenIcon: 0x7AC7AA,
        OrangeIcon: 0xEDA96E,
        BrickIcon: 0xE38A7F,
        PaperCanvas: 0x0F1927,
        PaperAccent: 0x8FBBE8,
        PaperAccentBorder: 0x36516C);

    public static NativeThemePalette For(bool dark) => dark ? Dark : Light;

    /// <summary>Computes WCAG 2.x relative luminance for a 24-bit sRGB color (0xRRGGBB).</summary>
    public static double RelativeLuminance(uint rgb)
    {
        static double Linear(byte channel)
        {
            var s = channel / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        var r = (byte)((rgb >> 16) & 0xFF);
        var g = (byte)((rgb >> 8) & 0xFF);
        var b = (byte)(rgb & 0xFF);
        return 0.2126 * Linear(r) + 0.7152 * Linear(g) + 0.0722 * Linear(b);
    }

    /// <summary>Computes WCAG 2.x contrast ratio between two 24-bit sRGB colors (1.0 to 21.0).</summary>
    public static double ContrastRatio(uint foreground, uint background)
    {
        var l1 = RelativeLuminance(foreground);
        var l2 = RelativeLuminance(background);
        var lighter = Math.Max(l1, l2);
        var darker = Math.Min(l1, l2);
        return (lighter + 0.05) / (darker + 0.05);
    }
}

/// <summary>
/// Decomposes a hero metric or KPI string into optical typography runs so currency prefixes,
/// decimals, and units step down in scale and ink weight relative to the integer core.
/// </summary>
public sealed record OpticalNumeralParts(string Prefix, string Core, string Suffix)
{
    public static OpticalNumeralParts Split(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return new("", "", "");
        var text = raw.Trim();

        int firstDigit = -1;
        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsDigit(text[i]))
            {
                firstDigit = i;
                break;
            }
        }

        if (firstDigit < 0) return new("", text, "");

        var prefix = text[..firstDigit];
        int coreEnd = firstDigit;
        while (coreEnd < text.Length && (char.IsDigit(text[coreEnd]) || text[coreEnd] == ',' || text[coreEnd] == ':'))
        {
            coreEnd++;
        }

        // Keep trailing clock separator only when digits follow it; avoid orphan punctuation in Core.
        while (coreEnd > firstDigit && (text[coreEnd - 1] == ',' || text[coreEnd - 1] == ':'))
        {
            coreEnd--;
        }

        var core = text[firstDigit..coreEnd];
        var suffix = text[coreEnd..];
        return new(prefix, core, suffix);
    }
}

/// <summary>Pure 24-hour clock stepping logic for the schedule editor time stepper controls.</summary>
public static class ClockTimeStepper
{
    public const string DefaultTime = "09:00";

    public static bool TryParse(string? text, out int hour, out int minute, out int? second)
    {
        hour = 9;
        minute = 0;
        second = null;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Trim().Split(':');
        if (parts.Length is not (2 or 3)) return false;
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var h) || h is < 0 or > 23)
            return false;
        if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var m) || m is < 0 or > 59)
            return false;
        if (parts.Length == 3)
        {
            if (!int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var s) || s is < 0 or > 59)
                return false;
            second = s;
        }

        hour = h;
        minute = m;
        return true;
    }

    public static string StepHours(string? text, int deltaHours)
    {
        if (!TryParse(text, out var h, out var m, out var s))
        {
            h = 9;
            m = 0;
            s = null;
        }

        var nextHour = ((h + deltaHours) % 24 + 24) % 24;
        return Format(nextHour, m, s);
    }

    public static string StepMinutes(string? text, int deltaMinutes)
    {
        if (!TryParse(text, out var h, out var m, out var s))
        {
            h = 9;
            m = 0;
            s = null;
        }

        var totalMinutes = ((h * 60 + m + deltaMinutes) % 1440 + 1440) % 1440;
        return Format(totalMinutes / 60, totalMinutes % 60, s);
    }

    public static string Format(int hour, int minute, int? second = null)
    {
        var h = ((hour % 24) + 24) % 24;
        var m = ((minute % 60) + 60) % 60;
        return second.HasValue
            ? $"{h:D2}:{m:D2}:{Math.Clamp(second.Value, 0, 59):D2}"
            : $"{h:D2}:{m:D2}";
    }
}
