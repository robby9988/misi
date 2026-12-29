using System.Diagnostics;
using Microsoft.Win32;

namespace Misi.Native.App.SystemIntegration;

/// <summary>
/// Idempotently registers the <c>misi://</c> URL protocol under HKCU for the current user so
/// browser OAuth completion links and external <c>misi://</c> deep links launch or activate Misi Native.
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

            if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe)) return false;

            var fileName = Path.GetFileName(exe);
            if (fileName.Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            RegisterScheme("misi", "URL:Misi Protocol", exe);
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Protocol registration skipped: {ex.GetType().Name}");
            return false;
        }
    }

    private static void RegisterScheme(string scheme, string description, string exePath)
    {
        using var root = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{scheme}");
        if (root is null) return;

        root.SetValue(string.Empty, description, RegistryValueKind.String);
        root.SetValue("URL Protocol", string.Empty, RegistryValueKind.String);

        using (var iconKey = root.CreateSubKey("DefaultIcon"))
        {
            iconKey?.SetValue(string.Empty, $"\"{exePath}\",0", RegistryValueKind.String);
        }

        using (var commandKey = root.CreateSubKey(@"shell\open\command"))
        {
            commandKey?.SetValue(string.Empty, $"\"{exePath}\" \"%1\"", RegistryValueKind.String);
        }
    }
}
