using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Misi.Native.Core.Kernel;

public static class NativeChatSessionConfig
{
    public static string EncodeSegment(string raw) => raw switch
    {
        "." => "~002E",
        ".." => "~002E~002E",
        _ => Encode(raw, project: false)
    };

    public static string ProjectKey(string cwd)
    {
        var slug = Encode(cwd, project: true).TrimStart('-');
        if (slug.Length == 0) slug = "root";
        return $"--{slug[..Math.Min(slug.Length, 251)]}--";
    }

    // Session V4 escapes individual UTF-16 code units, including each half of a surrogate pair.
    private static string Encode(string raw, bool project)
    {
        ArgumentException.ThrowIfNullOrEmpty(raw);
        var result = new StringBuilder();
        bool separator = false;
        foreach (var ch in raw)
        {
            if (project && ch is '/' or '\\' or ':')
            {
                if (!separator) result.Append('-');
                separator = true;
                continue;
            }
            separator = false;
            if (char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '-') result.Append(ch);
            else result.Append('~').Append(((int)ch).ToString("X4"));
        }
        return result.ToString();
    }

    public static string SessionDirectory(string sessionsRoot, string? cwd, string sessionId) =>
        Path.Combine(sessionsRoot, cwd == null ? "_no-cwd" : ProjectKey(cwd), EncodeSegment(sessionId));

    public static string? ResolveApiKey(string home, string? stdin = null, Func<string, string?>? environment = null) =>
        NonBlank(stdin) ?? ReadApiKey(home) ?? NonBlank((environment ?? Environment.GetEnvironmentVariable)("DEEPSEEK_API_KEY"));

    public static string ResolveBaseUrl(string? value) =>
        NonBlank(value) ?? NonBlank(Environment.GetEnvironmentVariable("DEEPSEEK_BASE_URL")) ?? "https://api.deepseek.com";

    public static string ResolveModel(string? value) =>
        NonBlank(value) ?? NonBlank(Environment.GetEnvironmentVariable("DEEPSEEK_MODEL")) ?? "deepseek-chat";

    private static string? NonBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Read only direct scalar entries in the block mapping emitted for refs.</summary>
    public static string? ReadApiKey(string home)
    {
        try
        {
            string? key = null;
            bool inRefs = false;
            var sections = new HashSet<string>();
            int indent = 0;
            var names = new HashSet<string>();
            foreach (var line in File.ReadLines(Path.Combine(home, ".credentials.yaml"), new UTF8Encoding(false, true)))
            {
                var entry = line.TrimStart(' ');
                if (string.IsNullOrWhiteSpace(entry) || entry.StartsWith('#')) continue;
                if (entry.StartsWith('\t')) return null;
                var depth = line.Length - entry.Length;
                if (depth == 0)
                {
                    if (!Regex.IsMatch(entry, @"^[\w.-]+:(?:\s|$)")) return null;
                    var section = entry[..entry.IndexOf(':')];
                    if (!sections.Add(section)) return null;
                    if (section == "version" && !Regex.IsMatch(entry, @"^version:\s+1(?:\s+#.*)?\s*$")) return null;
                    inRefs = section == "refs";
                    if (!inRefs) continue;
                    if (!Regex.IsMatch(entry, @"^refs:\s*(#.*)?$")) return null;
                    continue;
                }
                if (!inRefs) continue;
                if (indent == 0) indent = depth;
                var colon = entry.IndexOf(':');
                if (depth != indent || colon < 1 || colon + 1 >= entry.Length || !char.IsWhiteSpace(entry[colon + 1]))
                    return null;
                var name = entry[..colon];
                if (!Regex.IsMatch(name, "^[A-Za-z_][A-Za-z0-9_]*$") || !names.Add(name)) return null;
                var value = Scalar(entry[(colon + 1)..].Trim());
                if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl)) return null;
                if (name == "DEEPSEEK_API_KEY") key = value;
            }
            return key;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or JsonException)
        {
            return null;
        }
    }

    private static string? Scalar(string raw)
    {
        if (raw.Length == 0) return null;
        if (raw[0] is '\'' or '"')
        {
            var match = Regex.Match(raw, """^('(?:[^']|'')*'|"(?:[^"\\]|\\.)*")(?:\s+#.*)?$""");
            if (!match.Success) return null;
            var quoted = match.Groups[1].Value;
            return raw[0] == '\'' ? quoted[1..^1].Replace("''", "'") : JsonSerializer.Deserialize<string>(quoted);
        }
        var value = Regex.Split(raw, @"\s+#", RegexOptions.None)[0];
        if ("#[]{}!&*|>@%".Contains(raw[0]) || Regex.IsMatch(value, @"^[-?](\s|$)|:(\s|$)") ||
            value.ToLowerInvariant() is "null" or "~" or "true" or "false" || double.TryParse(value, out _)) return null;
        return value;
    }
}
