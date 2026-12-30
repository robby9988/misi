using System.Diagnostics;
using Microsoft.Win32;
using Misi.Native.Core.SystemIntegration;

namespace Misi.Native.App.SystemIntegration;

/// <summary>
/// Idempotently registers the <c>misi://</c> URL protocol under HKCU for the current user so
/// browser OAuth completion links and external <c>misi://</c> deep links launch or activate Misi Native.
/// Reads existing values first and skips opening write keys when registration is already up to date.
/// </summary>
public static class ProtocolRegistrationHelper
{
    public static bool EnsureCurrentUserRegistered(string? executablePath = null)
    {
        if (!OperatingSystem.IsWindows()) return false;

        try
        {
            var exe = string.IsNullOrWhiteSpace(executablePath)
                ? Environment.ProcessPath
                : executablePath;

            if (!ProtocolRegistrationSync.ShouldRegisterExecutable(exe) || !File.Exists(exe))
            {
                return false;
            }

            ProtocolRegistrationSync.EnsureMatches(
                "misi",
                "URL:Misi Protocol",
                exe!,
                ReadCurrentUserString,
                WriteCurrentUserString);
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Protocol registration skipped: {ex.GetType().Name}");
            return false;
        }
    }

    private static string? ReadCurrentUserString(string subKey, string valueName)
    {
        using var key = Registry.CurrentUser.OpenSubKey(subKey, writable: false);
        if (key is null) return null;
        if (key.GetValue(valueName) is not string value) return null;
        try
        {
            return key.GetValueKind(valueName) == RegistryValueKind.String ? value : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static void WriteCurrentUserString(string subKey, string valueName, string value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(subKey);
        key?.SetValue(valueName, value, RegistryValueKind.String);
    }
}
