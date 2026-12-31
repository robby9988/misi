namespace Misi.Native.Core.SystemIntegration;

/// <summary>
/// Pure registry read-before-write coordinator for HKCU URL protocol registration.
/// Reads existing values first and performs zero write operations when all entries already match.
/// </summary>
public static class ProtocolRegistrationSync
{
    public static bool ShouldRegisterExecutable(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath)) return false;
        var fileName = GetExecutableFileName(executablePath);
        return !fileName.Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<(string SubKey, string ValueName, string ExpectedValue)> BuildEntries(
        string scheme,
        string description,
        string exePath)
    {
        var root = $@"Software\Classes\{scheme}";
        return
        [
            (root, string.Empty, description),
            (root, "URL Protocol", string.Empty),
            ($@"{root}\DefaultIcon", string.Empty, $"\"{exePath}\",0"),
            ($@"{root}\shell\open\command", string.Empty, $"\"{exePath}\" \"%1\""),
        ];
    }

    /// <summary>
    /// Compares all required protocol entries via <paramref name="readStringValue"/> and invokes
    /// <paramref name="writeStringValue"/> only for entries that are missing or differ.
    /// Returns <see langword="true"/> when at least one write occurred, or <see langword="false"/>
    /// when registration was already up to date.
    /// </summary>
    public static bool EnsureMatches(
        string scheme,
        string description,
        string exePath,
        Func<string, string, string?> readStringValue,
        Action<string, string, string> writeStringValue)
    {
        ArgumentNullException.ThrowIfNull(readStringValue);
        ArgumentNullException.ThrowIfNull(writeStringValue);

        var entries = BuildEntries(scheme, description, exePath);
        List<(string SubKey, string ValueName, string ExpectedValue)>? pending = null;

        foreach (var entry in entries)
        {
            var current = readStringValue(entry.SubKey, entry.ValueName);
            if (!string.Equals(current, entry.ExpectedValue, StringComparison.Ordinal))
            {
                pending ??= [];
                pending.Add(entry);
            }
        }

        if (pending is null)
        {
            return false;
        }

        foreach (var entry in pending)
        {
            writeStringValue(entry.SubKey, entry.ValueName, entry.ExpectedValue);
        }
        return true;
    }

    private static string GetExecutableFileName(string executablePath)
    {
        var trimmed = executablePath.TrimEnd('\\', '/');
        var separator = trimmed.LastIndexOfAny(['\\', '/']);
        return separator >= 0 ? trimmed[(separator + 1)..] : trimmed;
    }
}
