namespace Misi.Native.Core.Experience;

/// <summary>Decides whether the first-run getting-started guide should be shown.</summary>
public static class OnboardingPolicy
{
    /// <summary>Bump when the guide content changes enough to warrant showing it again.</summary>
    public const int CurrentVersion = 1;

    /// <summary>
    /// Show on first readiness when onboarding was never completed, or was completed for an older
    /// onboarding version. Never show in <c>--smoke-exit</c> mode or before the window is ready.
    /// </summary>
    public static bool ShouldShow(UiPreferences? preferences, bool smokeExit, bool windowReady)
    {
        if (smokeExit || !windowReady) return false;
        var prefs = preferences ?? UiPreferences.Default;
        if (!prefs.OnboardingCompleted) return true;
        return prefs.OnboardingVersion < CurrentVersion;
    }
}
