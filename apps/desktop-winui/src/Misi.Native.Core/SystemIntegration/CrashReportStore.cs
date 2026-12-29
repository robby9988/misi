using System.Text;
using System.Text.RegularExpressions;

namespace Misi.Native.Core.SystemIntegration;

public enum CrashReportSource
{
    Host,
    Startup,
    UnhandledUi,
    UnhandledDomain,
    UnobservedTask,
}

public sealed record CrashReportInput(
    CrashReportSource Source,
    string Summary,
    Exception? Exception = null,
    string? HostDiagnostic = null,
    IReadOnlyList<string>? RecentDiagnostics = null,
    string? AppVersion = null,
    DateTimeOffset? TimestampUtc = null,
    IReadOnlyList<string>? KnownSecrets = null);

/// <summary>
/// Redacts desktop secrets, cookies, bearer tokens, and common credential patterns before
/// crash diagnostics are written to disk or surfaced in recovery UI.
/// </summary>
public static partial class CrashReportSanitizer
{
    [GeneratedRegex(@"(?i)(MISI_ATTACH_SECRET\s*[=:]\s*)([^\s""';,]+)", RegexOptions.CultureInvariant)]
    private static partial Regex EnvSecretRegex();

    [GeneratedRegex(@"(?i)(--attach-secret(?:\s+|=))([^\s""']+)", RegexOptions.CultureInvariant)]
    private static partial Regex ArgvSecretRegex();

    [GeneratedRegex(@"(?i)((?:Set-)?Cookie\s*:\s*)([^\r\n]+)", RegexOptions.CultureInvariant)]
    private static partial Regex CookieHeaderRegex();

    [GeneratedRegex(@"(?i)((?:dsh|misi)[_-]desktop[_-](?:secret|session)\s*=\s*)([^\s;,""']+)", RegexOptions.CultureInvariant)]
    private static partial Regex DesktopCookieRegex();

    [GeneratedRegex(@"(?i)(Authorization\s*:\s*Bearer\s+|Bearer\s+)([A-Za-z0-9._~+/=-]{8,})", RegexOptions.CultureInvariant)]
    private static partial Regex BearerTokenRegex();

    [GeneratedRegex(@"(?i)(""(?:secret|attachSecret|desktopSecret|token|accessToken|refreshToken|apiKey|api_key|password)""\s*:\s*"")([^""]+)("")", RegexOptions.CultureInvariant)]
    private static partial Regex JsonSecretRegex();

    [GeneratedRegex(@"(?i)\b((?:api[_-]?key|access[_-]?token|refresh[_-]?token|desktop[_-]?secret|attach[_-]?secret|password)\s*=\s*)([^\s&;,""']+)", RegexOptions.CultureInvariant)]
    private static partial Regex KeyValueSecretRegex();

    private static readonly object RuntimeSecretsLock = new();
    private static readonly HashSet<string> RuntimeSecrets = new(StringComparer.Ordinal);

    public static void RegisterRuntimeSecret(string? secret)
    {
        if (string.IsNullOrWhiteSpace(secret) || secret.Length < 8) return;
        lock (RuntimeSecretsLock)
        {
            RuntimeSecrets.Add(secret);
        }
    }

    public static void UnregisterRuntimeSecret(string? secret)
    {
        if (string.IsNullOrWhiteSpace(secret)) return;
        lock (RuntimeSecretsLock)
        {
            RuntimeSecrets.Remove(secret);
        }
    }

    public static string Sanitize(string? text, IEnumerable<string>? knownSecrets = null)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;

        var result = text;
        string[] registeredSecrets;
        lock (RuntimeSecretsLock)
        {
            registeredSecrets = RuntimeSecrets.Count == 0 ? Array.Empty<string>() : [.. RuntimeSecrets];
        }

        foreach (var secret in registeredSecrets)
        {
            result = result.Replace(secret, "[REDACTED]", StringComparison.Ordinal);
        }

        if (knownSecrets is not null)
        {
            foreach (var secret in knownSecrets)
            {
                if (!string.IsNullOrWhiteSpace(secret) && secret.Length >= 8)
                {
                    result = result.Replace(secret, "[REDACTED]", StringComparison.Ordinal);
                }
            }
        }

        result = EnvSecretRegex().Replace(result, "$1[REDACTED]");
        result = ArgvSecretRegex().Replace(result, "$1[REDACTED]");
        result = CookieHeaderRegex().Replace(result, "$1[REDACTED]");
        result = DesktopCookieRegex().Replace(result, "$1[REDACTED]");
        result = BearerTokenRegex().Replace(result, "$1[REDACTED]");
        result = JsonSecretRegex().Replace(result, "$1[REDACTED]$3");
        result = KeyValueSecretRegex().Replace(result, "$1[REDACTED]");
        return result;
    }
}

/// <summary>
/// Persists sanitized crash reports atomically under <c>crash-reports/</c> and retains only
/// the newest N reports.
/// </summary>
public sealed partial class CrashReportStore
{
    public const int DefaultMaxRetainedReports = 10;
    public const int MaxErrorSectionChars = 256 * 1024;
    public const int MaxDiagnosticsChars = 64 * 1024;

    [GeneratedRegex(@"^crash-\d{4}-\d{2}-\d{2}T\d{2}-\d{2}-\d{2}-\d{3}Z-[a-z-]+(?:-\d+)?\.log$", RegexOptions.CultureInvariant)]
    private static partial Regex ReportFileNameRegex();

    private readonly string _directory;
    private readonly int _maxRetainedReports;
    private readonly object _secretsLock = new();
    private readonly HashSet<string> _registeredSecrets = new(StringComparer.Ordinal);

    public string DirectoryPath => _directory;

    public void RegisterSecret(string? secret)
    {
        if (string.IsNullOrWhiteSpace(secret) || secret.Length < 8) return;
        lock (_secretsLock)
        {
            _registeredSecrets.Add(secret);
        }
    }

    private CrashReportInput MergeRegisteredSecrets(CrashReportInput input)
    {
        string[] registered;
        lock (_secretsLock)
        {
            if (_registeredSecrets.Count == 0) return input;
            registered = [.. _registeredSecrets];
        }
        if (input.KnownSecrets is null || input.KnownSecrets.Count == 0)
        {
            return input with { KnownSecrets = registered };
        }
        var merged = new List<string>(input.KnownSecrets.Count + registered.Length);
        merged.AddRange(input.KnownSecrets);
        merged.AddRange(registered);
        return input with { KnownSecrets = merged };
    }

    public CrashReportStore(string directory, int maxRetainedReports = DefaultMaxRetainedReports)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new ArgumentException("Crash report directory is required.", nameof(directory));
        }
        if (maxRetainedReports < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxRetainedReports), "Must retain at least 1 report.");
        }
        _directory = Path.GetFullPath(directory);
        _maxRetainedReports = maxRetainedReports;
    }

    public static string FormatSourceSlug(CrashReportSource source) => source switch
    {
        CrashReportSource.Host => "host",
        CrashReportSource.Startup => "startup",
        CrashReportSource.UnhandledUi => "unhandled-ui",
        CrashReportSource.UnhandledDomain => "unhandled-domain",
        CrashReportSource.UnobservedTask => "unobserved-task",
        _ => "unknown",
    };

    public static string BuildFileName(DateTimeOffset timestampUtc, CrashReportSource source)
    {
        var stamp = timestampUtc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH-mm-ss-fff'Z'");
        return $"crash-{stamp}-{FormatSourceSlug(source)}.log";
    }

    public static string RenderReport(CrashReportInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var time = (input.TimestampUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var sb = new StringBuilder();
        sb.AppendLine($"time: {time:O}");
        sb.AppendLine($"source: {FormatSourceSlug(input.Source)}");
        sb.AppendLine($"app: Misi Native {input.AppVersion ?? "dev"}");
        sb.AppendLine($"os: {Environment.OSVersion}");
        sb.AppendLine($"runtime: {Environment.Version}");
        sb.AppendLine($"pid: {Environment.ProcessId}");
        sb.AppendLine();
        sb.AppendLine("--- summary ---");
        sb.AppendLine(CrashReportSanitizer.Sanitize(input.Summary, input.KnownSecrets));
        sb.AppendLine();

        if (input.Exception is not null)
        {
            sb.AppendLine("--- exception ---");
            var rendered = CrashReportSanitizer.Sanitize(input.Exception.ToString(), input.KnownSecrets);
            sb.AppendLine(Truncate(rendered, MaxErrorSectionChars));
            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(input.HostDiagnostic))
        {
            sb.AppendLine("--- host diagnostic ---");
            var rendered = CrashReportSanitizer.Sanitize(input.HostDiagnostic, input.KnownSecrets);
            sb.AppendLine(Truncate(rendered, MaxErrorSectionChars));
            sb.AppendLine();
        }

        sb.AppendLine("--- recent diagnostics ---");
        if (input.RecentDiagnostics is { Count: > 0 })
        {
            var joined = string.Join(Environment.NewLine, input.RecentDiagnostics);
            var sanitized = CrashReportSanitizer.Sanitize(joined, input.KnownSecrets);
            sb.AppendLine(Truncate(sanitized, MaxDiagnosticsChars));
        }
        else
        {
            sb.AppendLine("(none)");
        }

        return sb.ToString();
    }

    public string? TryWriteReport(CrashReportInput input)
    {
        try
        {
            return WriteReport(input);
        }
        catch
        {
            return null;
        }
    }

    public string WriteReport(CrashReportInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        Directory.CreateDirectory(_directory);

        var effectiveInput = MergeRegisteredSecrets(input);
        var time = (effectiveInput.TimestampUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var baseName = BuildFileName(time, effectiveInput.Source);
        var destination = Path.Combine(_directory, baseName);
        var attempt = 1;
        while (File.Exists(destination))
        {
            var stem = Path.GetFileNameWithoutExtension(baseName);
            destination = Path.Combine(_directory, $"{stem}-{attempt}.log");
            attempt++;
        }

        var content = RenderReport(effectiveInput);
        var tempPath = Path.Combine(_directory, $".tmp-{Guid.NewGuid():N}.log");
        try
        {
            File.WriteAllText(tempPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tempPath, destination, overwrite: false);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { }
            }
        }

        PruneOldReports();
        return destination;
    }

    public int PruneOldReports()
    {
        if (!Directory.Exists(_directory)) return 0;

        var matching = Directory
            .EnumerateFiles(_directory, "crash-*.log", SearchOption.TopDirectoryOnly)
            .Where(path => ReportFileNameRegex().IsMatch(Path.GetFileName(path)))
            .OrderByDescending(Path.GetFileName, StringComparer.Ordinal)
            .ToList();

        var removed = 0;
        for (var i = _maxRetainedReports; i < matching.Count; i++)
        {
            try
            {
                File.Delete(matching[i]);
                removed++;
            }
            catch
            {
                // Best effort pruning.
            }
        }
        return removed;
    }

    private static string Truncate(string text, int maxChars)
    {
        if (text.Length <= maxChars) return text;
        return $"{text[..maxChars]}{Environment.NewLine}... (truncated at {maxChars} characters)";
    }
}
