namespace Misi.Native.Core.WorkspaceParity;

/// <summary>
/// Pure workspace-file helpers: path joins, listing presentation order, default
/// search exclusions, and exclusion-rule validation mirroring the web client.
/// </summary>
public static class WorkspaceParityFileRules
{
    /// <summary>Exclusion names applied to a new workspace search, matching the web client defaults.</summary>
    public static readonly IReadOnlyList<string> DefaultExcludedPaths =
    [
        ".git", ".hg", ".next", ".pnpm-store", ".svn", ".turbo", ".yarn",
        "build", "coverage", "dist", "node_modules",
        ".DS_Store", ".Spotlight-V100", ".Trashes", ".fseventsd",
        "Thumbs.db", "desktop.ini", "$RECYCLE.BIN", "System Volume Information",
    ];

    /// <summary>Default exclusion rules shown as editable lines.</summary>
    public static string DefaultExcludedText => string.Join("\n", DefaultExcludedPaths);

    /// <summary>Whether a listing name is hidden by the dot prefix rule.</summary>
    public static bool IsHiddenName(string name) => name.StartsWith(".", StringComparison.Ordinal);

    /// <summary>Presentation order of a listing: directories, files, others; then case-insensitive name order.</summary>
    public static IReadOnlyList<WorkspaceParityEntry> SortEntries(
        IReadOnlyList<WorkspaceParityEntry> entries,
        bool showHidden)
    {
        var ordered = entries
            .Where(entry => showHidden || !IsHiddenName(entry.Name))
            .OrderBy(entry => KindOrder(entry.Kind))
            .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.Name, StringComparer.Ordinal)
            .ToList();
        return ordered;
    }

    /// <summary>Join one child name to a workspace-relative directory path.</summary>
    public static string JoinPath(string parent, string child)
    {
        if (string.IsNullOrEmpty(parent)) return child;
        return parent.TrimEnd('/') + "/" + child;
    }

    /// <summary>Parent of a workspace-relative path; empty for the root and top-level entries.</summary>
    public static string ParentPath(string path)
    {
        var trimmed = path.TrimEnd('/');
        var slash = trimmed.LastIndexOf('/');
        return slash <= 0 ? "" : trimmed[..slash];
    }

    /// <summary>Segments of a workspace-relative path for breadcrumbs, root omitted.</summary>
    public static IReadOnlyList<string> Segments(string path)
    {
        var list = new List<string>();
        if (string.IsNullOrEmpty(path)) return list;
        foreach (var part in path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            list.Add(part);
        }
        return list;
    }

    /// <summary>Display label of a search match or path: the last segment, or the root marker.</summary>
    public static string LeafName(string path)
    {
        if (string.IsNullOrEmpty(path)) return "";
        var slash = path.LastIndexOfAny(['/', '\\']);
        return slash >= 0 ? path[(slash + 1)..] : path;
    }

    /// <summary>Parse and normalize exclusion rules typed one per line; returns a Chinese error for the first invalid rule.</summary>
    public static bool TryParseExcludedPaths(string input, out IReadOnlyList<string> paths, out string? error)
    {
        var result = new List<string>();
        error = null;
        foreach (var line in (input ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!TryNormalizeRulePath(line, out var normalized, out var reason))
            {
                error = reason;
                paths = [];
                return false;
            }
            if (normalized.Length == 0) continue;
            if (!result.Contains(normalized)) result.Add(normalized);
        }
        paths = result;
        return true;
    }

    /// <summary>Normalize one typed exclusion rule, or return why it is refused.</summary>
    public static bool TryNormalizeRulePath(string input, out string normalized, out string? reason)
    {
        normalized = "";
        reason = null;
        var slashed = (input ?? "").Trim().Replace('\\', '/');
        if (slashed.Length == 0)
        {
            reason = "排除规则不能为空";
            return false;
        }
        if (slashed.Contains('\0'))
        {
            reason = "排除规则不能包含空字符";
            return false;
        }
        while (slashed.StartsWith("./", StringComparison.Ordinal)) slashed = slashed[2..];
        slashed = slashed.Trim();
        if (slashed.Length == 0)
        {
            reason = "排除规则不能为空";
            return false;
        }
        if (slashed.StartsWith("/", StringComparison.Ordinal)
            || slashed == "~"
            || slashed.StartsWith("~/", StringComparison.Ordinal)
            || (slashed.Length >= 2 && slashed[1] == ':' && char.IsLetter(slashed[0])))
        {
            reason = "排除规则必须是相对于工作区的路径或名称";
            return false;
        }
        while (slashed.Contains("//", StringComparison.Ordinal)) slashed = slashed.Replace("//", "/");
        slashed = slashed.TrimEnd('/');
        if (slashed.Length == 0)
        {
            reason = "排除规则不能为空";
            return false;
        }
        foreach (var ch in slashed)
        {
            if (ch is '*' or '?' or '[' or ']' or '{' or '}' or '!')
            {
                reason = "排除规则按字面路径匹配，不能包含通配符";
                return false;
            }
        }
        foreach (var segment in slashed.Split('/'))
        {
            if (segment is "." or "..")
            {
                reason = "排除规则不能包含 . 或 .. 路径段";
                return false;
            }
            if (segment.Length == 0)
            {
                reason = "排除规则格式无效";
                return false;
            }
        }
        normalized = slashed;
        return true;
    }

    /// <summary>Human byte label for a listing row.</summary>
    public static string SizeLabel(long? bytes)
    {
        if (bytes is not { } size) return "";
        if (size < 1024) return size + " B";
        if (size < 1024 * 1024) return (size / 1024.0).ToString("0.#") + " KB";
        if (size < 1024L * 1024 * 1024) return (size / (1024.0 * 1024)).ToString("0.#") + " MB";
        return (size / (1024.0 * 1024 * 1024)).ToString("0.#") + " GB";
    }

    private static int KindOrder(string kind) => kind switch
    {
        "directory" => 0,
        "file" => 1,
        _ => 2,
    };
}
