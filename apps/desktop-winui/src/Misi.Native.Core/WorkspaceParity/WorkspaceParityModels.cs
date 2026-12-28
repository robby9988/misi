using System.Text.Json;

namespace Misi.Native.Core.WorkspaceParity;

/// <summary>One Workspace projected from the Host workspace registry.</summary>
public sealed record WorkspaceParityWorkspace(
    string WorkspaceId,
    string Title,
    string Path,
    IReadOnlyList<string> SessionIds,
    string CreatedAt,
    string UpdatedAt);

/// <summary>One Session list row with the fields the Workspace browser needs.</summary>
public sealed record WorkspaceParitySession(
    string SessionId,
    string Title,
    string? Cwd,
    long UpdatedAt,
    bool Running,
    bool Blank,
    string? ParentSessionId,
    string? Origin,
    bool AgentAvailable,
    string? FormatStatus);

/// <summary>Choose which archived rows a Workspace view shows.</summary>
public enum WorkspaceArchivedFilter
{
    /// <summary>Hide archived Sessions, matching the default browser view.</summary>
    Default,
    /// <summary>Mix archived Sessions into their kept slots.</summary>
    Show,
    /// <summary>Show only archived Sessions.</summary>
    Only,
}

/// <summary>Result of adopting or resolving a Workspace directory.</summary>
public sealed record WorkspaceParityCreateResult(WorkspaceParityWorkspace Workspace, bool Created);

/// <summary>One child entry of a workspace directory listing.</summary>
public sealed record WorkspaceParityEntry(string Name, string Kind, long? Size);

/// <summary>Direct children of one directory in a Session workspace.</summary>
public sealed record WorkspaceParityDirectoryListing(
    string Path,
    IReadOnlyList<WorkspaceParityEntry> Entries,
    bool Truncated);

/// <summary>One line page of a workspace text file.</summary>
public sealed record WorkspaceParityFileText(
    string AbsolutePath,
    string Version,
    long Bytes,
    int Offset,
    string Text,
    int Lines,
    bool Eof);

/// <summary>One workspace search hit by entry name or workspace-relative path.</summary>
public sealed record WorkspaceParityFileMatch(string Path, string Kind);

/// <summary>Result of one workspace file search.</summary>
public sealed record WorkspaceParityFileSearch(
    IReadOnlyList<WorkspaceParityFileMatch> Matches,
    bool Truncated,
    bool Incomplete);

/// <summary>One content search hit returned by <c>session/search</c>.</summary>
public sealed record WorkspaceParitySessionHit(string SessionId, string Snippet);

/// <summary>Result of one Session content search.</summary>
public sealed record WorkspaceParitySessionSearch(IReadOnlyList<WorkspaceParitySessionHit> Items, bool HasMore);

/// <summary>One changed target reported by the workspace file watch stream.</summary>
public sealed record WorkspaceParityFileChange(string AbsolutePath, string? Version, bool Absent);

/// <summary>One frame of the workspace file watch stream.</summary>
public sealed record WorkspaceParityWatchFrame(bool Ready, WorkspaceParityFileChange? Change);

/// <summary>Reads the wire values of the Workspace, Session and WorkspaceFiles endpoints.</summary>
public static class WorkspaceParityJson
{
    /// <summary>Parse one Workspace view; returns false when the identity is missing.</summary>
    public static bool TryParseWorkspace(JsonElement value, out WorkspaceParityWorkspace workspace)
    {
        workspace = null!;
        if (value.ValueKind != JsonValueKind.Object) return false;
        var id = ReadString(value, "workspaceId");
        if (string.IsNullOrEmpty(id)) return false;
        var title = ReadString(value, "title") ?? "";
        var path = ReadString(value, "path") ?? "";
        var createdAt = ReadString(value, "createdAt") ?? "";
        var updatedAt = ReadString(value, "updatedAt") ?? "";
        workspace = new WorkspaceParityWorkspace(id, title, path, ReadStringList(value, "sessionIds"), createdAt, updatedAt);
        return true;
    }

    /// <summary>Parse one Session list row; returns false when the identity is missing.</summary>
    public static bool TryParseSession(JsonElement value, out WorkspaceParitySession session)
    {
        session = null!;
        if (value.ValueKind != JsonValueKind.Object) return false;
        var id = ReadString(value, "sessionId");
        if (string.IsNullOrEmpty(id)) return false;
        var updatedAt = value.TryGetProperty("updatedAt", out var up) && up.TryGetInt64(out var u) ? u : 0L;
        var running = value.TryGetProperty("running", out var r) && r.ValueKind == JsonValueKind.True;
        var blank = value.TryGetProperty("blank", out var b) && b.ValueKind == JsonValueKind.True;
        var agentAvailable = !value.TryGetProperty("agentAvailable", out var aa) || aa.ValueKind == JsonValueKind.True;
        var formatStatus = ReadString(value, "formatStatus");
        var parentSessionId = ReadString(value, "parentSessionId");
        var origin = ReadString(value, "origin");
        var cwd = ReadString(value, "cwd");
        var title = ReadProjectionTitle(value) ?? "";
        session = new WorkspaceParitySession(
            id, title, string.IsNullOrEmpty(cwd) ? null : cwd, updatedAt, running, blank,
            string.IsNullOrEmpty(parentSessionId) ? null : parentSessionId,
            string.IsNullOrEmpty(origin) ? null : origin, agentAvailable, formatStatus);
        return true;
    }

    /// <summary>Read the durable title projection of one Session list row.</summary>
    public static string? ReadProjectionTitle(JsonElement item)
    {
        if (!item.TryGetProperty("projections", out var projections)
            || projections.ValueKind != JsonValueKind.Object
            || !projections.TryGetProperty("values", out var values)
            || values.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        if (!values.TryGetProperty("title", out var title) && !values.TryGetProperty("sessionTitle", out title))
        {
            return null;
        }
        if (title.ValueKind == JsonValueKind.String) return title.GetString();
        if (title.ValueKind == JsonValueKind.Object && title.TryGetProperty("title", out var nested))
        {
            return nested.ValueKind == JsonValueKind.String ? nested.GetString() : null;
        }
        return null;
    }

    /// <summary>Parse a complete Workspace follow baseline value.</summary>
    public static bool TryParseBaseline(
        JsonElement value,
        out IReadOnlyList<WorkspaceParityWorkspace> items,
        out IReadOnlyList<string> archivedSessionIds,
        out IReadOnlyList<string> pinnedSessionIds)
    {
        items = [];
        archivedSessionIds = [];
        pinnedSessionIds = [];
        if (value.ValueKind != JsonValueKind.Object) return false;
        var list = new List<WorkspaceParityWorkspace>();
        if (value.TryGetProperty("items", out var array) && array.ValueKind == JsonValueKind.Array)
        {
            foreach (var element in array.EnumerateArray())
            {
                if (TryParseWorkspace(element, out var workspace)) list.Add(workspace);
            }
        }
        items = list;
        archivedSessionIds = ReadStringList(value, "archivedSessionIds");
        pinnedSessionIds = ReadStringList(value, "pinnedSessionIds");
        return true;
    }

    /// <summary>Parse a <c>session/list</c> value, skipping malformed rows.</summary>
    public static IReadOnlyList<WorkspaceParitySession> ParseSessionList(JsonElement value)
    {
        var list = new List<WorkspaceParitySession>();
        if (value.ValueKind == JsonValueKind.Object
            && value.TryGetProperty("items", out var items)
            && items.ValueKind == JsonValueKind.Array)
        {
            foreach (var element in items.EnumerateArray())
            {
                if (TryParseSession(element, out var session)) list.Add(session);
            }
        }
        return list;
    }

    /// <summary>Parse a <c>session/search</c> value.</summary>
    public static WorkspaceParitySessionSearch ParseSessionSearch(JsonElement value)
    {
        var items = new List<WorkspaceParitySessionHit>();
        if (value.ValueKind == JsonValueKind.Object
            && value.TryGetProperty("items", out var array)
            && array.ValueKind == JsonValueKind.Array)
        {
            foreach (var element in array.EnumerateArray())
            {
                var id = ReadString(element, "sessionId");
                if (string.IsNullOrEmpty(id)) continue;
                items.Add(new WorkspaceParitySessionHit(id, ReadString(element, "snippet") ?? ""));
            }
        }
        var hasMore = value.ValueKind == JsonValueKind.Object
            && value.TryGetProperty("hasMore", out var more)
            && more.ValueKind == JsonValueKind.True;
        return new WorkspaceParitySessionSearch(items, hasMore);
    }

    /// <summary>Parse a <c>workspaceFiles/list</c> value.</summary>
    public static WorkspaceParityDirectoryListing ParseDirectoryListing(JsonElement value)
    {
        var entries = new List<WorkspaceParityEntry>();
        if (value.ValueKind == JsonValueKind.Object
            && value.TryGetProperty("entries", out var array)
            && array.ValueKind == JsonValueKind.Array)
        {
            foreach (var element in array.EnumerateArray())
            {
                var name = ReadString(element, "name");
                if (string.IsNullOrEmpty(name)) continue;
                var kind = ReadString(element, "type") ?? "other";
                long? size = element.TryGetProperty("size", out var sizeProp) && sizeProp.TryGetInt64(out var bytes)
                    ? bytes
                    : null;
                entries.Add(new WorkspaceParityEntry(name, kind, size));
            }
        }
        var path = ReadString(value, "path") ?? "";
        var truncated = value.ValueKind == JsonValueKind.Object
            && value.TryGetProperty("truncated", out var truncatedProp)
            && truncatedProp.ValueKind == JsonValueKind.True;
        return new WorkspaceParityDirectoryListing(path, entries, truncated);
    }

    /// <summary>Parse a <c>workspaceFiles/read</c> value.</summary>
    public static WorkspaceParityFileText ParseFileText(JsonElement value)
    {
        var absolutePath = ReadString(value, "absolutePath") ?? "";
        var version = ReadString(value, "version") ?? "";
        var bytes = value.ValueKind == JsonValueKind.Object && value.TryGetProperty("bytes", out var bytesProp)
            && bytesProp.TryGetInt64(out var parsedBytes) ? parsedBytes : 0L;
        var offset = value.ValueKind == JsonValueKind.Object && value.TryGetProperty("offset", out var offsetProp)
            && offsetProp.TryGetInt64(out var parsedOffset) ? (int)parsedOffset : 1;
        var text = ReadString(value, "text") ?? "";
        var lines = value.ValueKind == JsonValueKind.Object && value.TryGetProperty("lines", out var linesProp)
            && linesProp.TryGetInt64(out var parsedLines) ? (int)parsedLines : 0;
        var eof = value.ValueKind == JsonValueKind.Object
            && value.TryGetProperty("eof", out var eofProp)
            && eofProp.ValueKind == JsonValueKind.True;
        return new WorkspaceParityFileText(absolutePath, version, bytes, offset, text, lines, eof);
    }

    /// <summary>Parse a <c>workspaceFiles/search</c> value.</summary>
    public static WorkspaceParityFileSearch ParseFileSearch(JsonElement value)
    {
        var matches = new List<WorkspaceParityFileMatch>();
        if (value.ValueKind == JsonValueKind.Object
            && value.TryGetProperty("matches", out var array)
            && array.ValueKind == JsonValueKind.Array)
        {
            foreach (var element in array.EnumerateArray())
            {
                var path = ReadString(element, "path");
                if (string.IsNullOrEmpty(path)) continue;
                matches.Add(new WorkspaceParityFileMatch(path, ReadString(element, "type") ?? "other"));
            }
        }
        bool flag = false;
        if (value.ValueKind == JsonValueKind.Object)
        {
            flag = value.TryGetProperty("truncated", out var truncatedProp) && truncatedProp.ValueKind == JsonValueKind.True;
            var incomplete = value.TryGetProperty("incomplete", out var incompleteProp) && incompleteProp.ValueKind == JsonValueKind.True;
            return new WorkspaceParityFileSearch(matches, flag, incomplete);
        }
        return new WorkspaceParityFileSearch(matches, false, false);
    }

    /// <summary>Parse one <c>workspaceFiles/changes</c> stream frame.</summary>
    public static bool TryParseWatchFrame(JsonElement value, out WorkspaceParityWatchFrame frame)
    {
        frame = null!;
        if (value.ValueKind != JsonValueKind.Object) return false;
        var kind = ReadString(value, "kind");
        if (kind == "ready")
        {
            frame = new WorkspaceParityWatchFrame(true, null);
            return true;
        }
        if (kind != "change") return false;
        if (!value.TryGetProperty("change", out var change) || change.ValueKind != JsonValueKind.Object) return false;
        var absolutePath = ReadString(change, "absolutePath") ?? "";
        var absent = change.TryGetProperty("absent", out var absentProp) && absentProp.ValueKind == JsonValueKind.True;
        var version = ReadString(change, "version");
        frame = new WorkspaceParityWatchFrame(false, new WorkspaceParityFileChange(absolutePath, version, absent));
        return true;
    }

    /// <summary>Read one string property, returning null when absent or not a string.</summary>
    public static string? ReadString(JsonElement value, string name)
    {
        if (value.ValueKind != JsonValueKind.Object) return null;
        return value.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;
    }

    /// <summary>Read one string array property, skipping non-string elements.</summary>
    public static IReadOnlyList<string> ReadStringList(JsonElement value, string name)
    {
        var list = new List<string>();
        if (value.ValueKind != JsonValueKind.Object
            || !value.TryGetProperty(name, out var array)
            || array.ValueKind != JsonValueKind.Array)
        {
            return list;
        }
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String) continue;
            var text = item.GetString();
            if (!string.IsNullOrEmpty(text)) list.Add(text);
        }
        return list;
    }

    /// <summary>Read one boolean property, defaulting to false.</summary>
    public static bool ReadBool(JsonElement value, string name)
    {
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(name, out var property)) return false;
        return property.ValueKind == JsonValueKind.True;
    }
}
