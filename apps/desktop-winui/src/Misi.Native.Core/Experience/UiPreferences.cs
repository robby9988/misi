using System.Text.Json;
using System.Text.Json.Serialization;

namespace Misi.Native.Core.Experience;

/// <summary>Persisted shell experience preferences: UI language and first-run onboarding state.</summary>
public sealed record UiPreferences
{
    public const string FileName = "ui-preferences.json";

    /// <summary>One of <c>system</c>, <c>zh-CN</c> or <c>en-US</c>.</summary>
    [JsonPropertyName("language")]
    public string Language { get; init; } = AppLocalization.SystemPreference;

    [JsonPropertyName("onboardingCompleted")]
    public bool OnboardingCompleted { get; init; }

    [JsonPropertyName("onboardingVersion")]
    public int OnboardingVersion { get; init; }

    public static UiPreferences Default => new();

    public UiPreferences Sanitize() => this with
    {
        Language = AppLocalization.NormalizePreference(Language),
        OnboardingVersion = Math.Max(0, OnboardingVersion),
    };

    /// <summary>Marks onboarding as seen for the current onboarding content version.</summary>
    public UiPreferences WithOnboardingCompleted() => this with
    {
        OnboardingCompleted = true,
        OnboardingVersion = OnboardingPolicy.CurrentVersion,
    };
}

/// <summary>Atomic JSON reader/writer for <see cref="UiPreferences"/> (<c>ui-preferences.json</c>).</summary>
public static class UiPreferencesStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    public static string GetFilePath(string profileDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileDirectory);
        return Path.Combine(profileDirectory, UiPreferences.FileName);
    }

    /// <summary>Loads preferences; a missing, unreadable or corrupt file falls back to defaults.</summary>
    public static UiPreferences Load(string? profileDirectory)
    {
        if (string.IsNullOrWhiteSpace(profileDirectory)) return UiPreferences.Default;
        try
        {
            var path = GetFilePath(profileDirectory);
            if (!File.Exists(path)) return UiPreferences.Default;
            var parsed = JsonSerializer.Deserialize<UiPreferences>(File.ReadAllText(path), JsonOptions);
            return parsed is null ? UiPreferences.Default : parsed.Sanitize();
        }
        catch (Exception)
        {
            return UiPreferences.Default;
        }
    }

    /// <summary>Atomically saves preferences. Returns false instead of throwing when the write fails.</summary>
    public static bool TrySave(string? profileDirectory, UiPreferences preferences)
    {
        if (string.IsNullOrWhiteSpace(profileDirectory) || preferences is null) return false;
        string? temp = null;
        try
        {
            Directory.CreateDirectory(profileDirectory);
            var path = GetFilePath(profileDirectory);
            temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(preferences.Sanitize(), JsonOptions) + Environment.NewLine);
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
        finally
        {
            if (temp is not null && File.Exists(temp))
            {
                try { File.Delete(temp); } catch { /* best-effort cleanup */ }
            }
        }
    }
}
