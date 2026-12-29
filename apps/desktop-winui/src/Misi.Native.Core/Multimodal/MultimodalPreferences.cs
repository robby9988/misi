using System.Text.Json;
using System.Text.Json.Serialization;

namespace Misi.Native.Core.Multimodal;

/// <summary>Supported Win32 low-level push-to-talk trigger keys.</summary>
public enum PttKey
{
    RightAlt,
    RightCtrl,
}

/// <summary>Persisted multimodal shortcut and push-to-talk preferences for Misi Native.</summary>
public sealed record MultimodalPreferences
{
    public const string FileName = "multimodal.json";
    public const string DefaultVoiceToggleAccelerator = "Alt+Space";
    public const string DefaultSnapAccelerator = "Alt+Shift+A";

    [JsonPropertyName("voiceToggleAccelerator")]
    public string VoiceToggleAccelerator { get; init; } = DefaultVoiceToggleAccelerator;

    [JsonPropertyName("snapAccelerator")]
    public string SnapAccelerator { get; init; } = DefaultSnapAccelerator;

    [JsonPropertyName("win32PttEnabled")]
    public bool Win32PttEnabled { get; init; } = true;

    [JsonPropertyName("win32PttKey")]
    public string Win32PttKey { get; init; } = "right_alt";

    [JsonIgnore]
    public PttKey ResolvedPttKey => ParsePttKey(Win32PttKey);

    public static MultimodalPreferences Default => new();

    public static PttKey ParsePttKey(string? raw) =>
        string.Equals(raw?.Trim(), "right_ctrl", StringComparison.OrdinalIgnoreCase)
            ? PttKey.RightCtrl
            : PttKey.RightAlt;

    public static string FormatPttKey(PttKey key) => key switch
    {
        PttKey.RightCtrl => "right_ctrl",
        _ => "right_alt",
    };

    public static uint GetVirtualKeyCode(PttKey key) => key switch
    {
        PttKey.RightCtrl => 0xA3u, // VK_RCONTROL
        _ => 0xA5u,                // VK_RMENU
    };

    public MultimodalPreferences Sanitize()
    {
        var voice = VoiceToggleAccelerator?.Trim() ?? string.Empty;
        if (voice.Length > ShortcutParser.MaxAcceleratorLength)
        {
            voice = DefaultVoiceToggleAccelerator;
        }
        else if (voice.Length > 0 && !ShortcutParser.Parse(voice).Success)
        {
            voice = DefaultVoiceToggleAccelerator;
        }

        var snap = SnapAccelerator?.Trim() ?? string.Empty;
        if (snap.Length > ShortcutParser.MaxAcceleratorLength)
        {
            snap = DefaultSnapAccelerator;
        }
        else if (snap.Length > 0 && !ShortcutParser.Parse(snap).Success)
        {
            snap = DefaultSnapAccelerator;
        }

        return new MultimodalPreferences
        {
            VoiceToggleAccelerator = voice.Length > 0 ? ShortcutParser.Parse(voice).Shortcut!.Canonical : string.Empty,
            SnapAccelerator = snap.Length > 0 ? ShortcutParser.Parse(snap).Shortcut!.Canonical : string.Empty,
            Win32PttEnabled = Win32PttEnabled,
            Win32PttKey = FormatPttKey(ParsePttKey(Win32PttKey)),
        };
    }
}

/// <summary>Atomic JSON reader/writer for <see cref="MultimodalPreferences"/> under the app profile directory.</summary>
public static class MultimodalPreferencesStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    public static string GetFilePath(string profileDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileDirectory);
        return Path.Combine(profileDirectory, MultimodalPreferences.FileName);
    }

    public static MultimodalPreferences Load(string profileDirectory)
    {
        if (string.IsNullOrWhiteSpace(profileDirectory))
        {
            return MultimodalPreferences.Default;
        }

        var path = GetFilePath(profileDirectory);
        if (!File.Exists(path))
        {
            return MultimodalPreferences.Default;
        }

        try
        {
            var raw = File.ReadAllText(path);
            var parsed = JsonSerializer.Deserialize<MultimodalPreferences>(raw, JsonOptions);
            return parsed is null ? MultimodalPreferences.Default : parsed.Sanitize();
        }
        catch (Exception)
        {
            return MultimodalPreferences.Default;
        }
    }

    public static MultimodalPreferences Save(string profileDirectory, MultimodalPreferences preferences)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileDirectory);
        ArgumentNullException.ThrowIfNull(preferences);

        var sanitized = preferences.Sanitize();
        Directory.CreateDirectory(profileDirectory);
        var path = GetFilePath(profileDirectory);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var json = JsonSerializer.Serialize(sanitized, JsonOptions) + Environment.NewLine;
            File.WriteAllText(temp, json);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                try { File.Delete(temp); } catch { /* best-effort cleanup */ }
            }
        }
        return sanitized;
    }
}
