namespace Misi.Native.Core.WorkspaceParity;

/// <summary>One Workspace or ungrouped group in the Workspace browser.</summary>
public sealed record WorkspaceParityGroup(
    string Key,
    string? WorkspaceId,
    string Title,
    string? Path,
    bool IsUngrouped,
    IReadOnlyList<WorkspaceParitySession> Sessions,
    int ArchivedCount);

/// <summary>One session search result: a local title/id match or a Host content hit.</summary>
public sealed record WorkspaceParitySearchHit(
    string Kind,
    string SessionId,
    string Title,
    string? WorkspaceTitle,
    string? Snippet,
    int Rank,
    bool Archived,
    bool Pinned,
    bool Running,
    bool Selectable);

/// <summary>
/// Derives the Workspace browser groups and search hits from the Workspace
/// snapshot and Session list, mirroring the web client's visibility, order,
/// pin, archive, and search rules.
/// </summary>
public static class WorkspaceParityTree
{
    /// <summary>Group key of Sessions outside every Workspace.</summary>
    public const string UngroupedKey = "";

    /// <summary>Automatic title of the first-use Workspace on the Host.</summary>
    public const string DefaultWorkspaceTitle = "default-workspace";

    /// <summary>Localized display label of the automatic first-use Workspace.</summary>
    public const string DefaultWorkspaceLabel = "默认工作区";

    /// <summary>Display title of one Workspace, localizing the first-use default.</summary>
    public static string DisplayWorkspaceTitle(WorkspaceParityWorkspace workspace)
    {
        if (workspace.Title == DefaultWorkspaceTitle) return DefaultWorkspaceLabel;
        if (!string.IsNullOrWhiteSpace(workspace.Title)) return workspace.Title;
        var baseName = BaseName(workspace.Path);
        return baseName.Length > 0 ? baseName : "工作区";
    }

    /// <summary>Display title of one Session row.</summary>
    public static string SessionDisplayTitle(WorkspaceParitySession session, string? currentSessionId)
    {
        if (!string.IsNullOrWhiteSpace(session.Title)) return session.Title;
        if (session.Blank && session.SessionId == currentSessionId) return "新会话";
        var baseName = BaseName(session.Cwd);
        if (baseName.Length > 0) return baseName;
        return session.SessionId.Length <= 12 ? session.SessionId : session.SessionId[..12];
    }

    /// <summary>Last directory segment of a path accepting both separators.</summary>
    public static string BaseName(string? path)
    {
        if (string.IsNullOrEmpty(path)) return "";
        var trimmed = path.TrimEnd('/', '\\');
        if (trimmed.Length == 0) return path;
        var slash = trimmed.LastIndexOfAny(['/', '\\']);
        return slash >= 0 ? trimmed[(slash + 1)..] : trimmed;
    }

    /// <summary>Whether a Session is top-level in the browser (not a subagent or side conversation).</summary>
    public static bool IsTopLevel(WorkspaceParitySession session) =>
        session.Origin != "subagent" && session.Origin != "side" && string.IsNullOrEmpty(session.ParentSessionId);

    /// <summary>Apply the shared browser visibility rule to one Session.</summary>
    public static bool IsVisible(
        WorkspaceParitySession session,
        string? currentSessionId,
        IReadOnlySet<string> archived,
        WorkspaceArchivedFilter filter)
    {
        if (!IsTopLevel(session)) return false;
        if (session.Blank && session.SessionId != currentSessionId) return false;
        var isArchived = archived.Contains(session.SessionId);
        return filter switch
        {
            WorkspaceArchivedFilter.Default => !isArchived,
            WorkspaceArchivedFilter.Show => true,
            WorkspaceArchivedFilter.Only => isArchived,
            _ => false,
        };
    }

    /// <summary>Build ordered Workspace groups plus the trailing ungrouped group.</summary>
    public static IReadOnlyList<WorkspaceParityGroup> BuildTree(
        WorkspaceParitySnapshot snapshot,
        IReadOnlyList<WorkspaceParitySession> sessions,
        WorkspaceArchivedFilter filter,
        string? currentSessionId)
    {
        var byId = new Dictionary<string, WorkspaceParitySession>(StringComparer.Ordinal);
        foreach (var session in sessions) byId[session.SessionId] = session;
        var archived = new HashSet<string>(snapshot.ArchivedSessionIds, StringComparer.Ordinal);
        var pinned = new HashSet<string>(snapshot.PinnedSessionIds, StringComparer.Ordinal);
        var accounted = new HashSet<string>(StringComparer.Ordinal);
        var groups = new List<WorkspaceParityGroup>();

        foreach (var workspace in snapshot.Items)
        {
            foreach (var sessionId in workspace.SessionIds) accounted.Add(sessionId);
            var archivedCount = 0;
            var members = new List<WorkspaceParitySession>();
            foreach (var sessionId in workspace.SessionIds)
            {
                if (!byId.TryGetValue(sessionId, out var session)) continue;
                if (!IsTopLevel(session)) continue;
                if (session.Blank && session.SessionId != currentSessionId) continue;
                if (archived.Contains(session.SessionId)) archivedCount++;
                if (!IsVisible(session, currentSessionId, archived, filter)) continue;
                members.Add(session);
            }
            if (filter == WorkspaceArchivedFilter.Only && members.Count == 0) continue;
            groups.Add(new WorkspaceParityGroup(
                workspace.WorkspaceId,
                workspace.WorkspaceId,
                DisplayWorkspaceTitle(workspace),
                workspace.Path,
                false,
                SectionMembers(members, pinned, archived, currentSessionId),
                archivedCount));
        }

        var ungrouped = new List<WorkspaceParitySession>();
        foreach (var session in sessions)
        {
            if (accounted.Contains(session.SessionId)) continue;
            if (!IsVisible(session, currentSessionId, archived, filter)) continue;
            ungrouped.Add(session);
        }
        if (ungrouped.Count > 0)
        {
            groups.Add(new WorkspaceParityGroup(
                UngroupedKey,
                null,
                "未分组任务",
                null,
                true,
                OrderUngrouped(ungrouped, snapshot, archived, currentSessionId),
                ungrouped.Count(session => archived.Contains(session.SessionId))));
        }
        return groups;
    }

    /// <summary>Search visible Sessions by local title, Workspace label and id, then append content hits.</summary>
    public static IReadOnlyList<WorkspaceParitySearchHit> SearchSessions(
        WorkspaceParitySnapshot snapshot,
        IReadOnlyList<WorkspaceParitySession> sessions,
        string query,
        WorkspaceArchivedFilter filter,
        string? currentSessionId,
        WorkspaceParitySessionSearch? content = null,
        int limit = 20)
    {
        var normalizedQuery = WorkspaceParityTextSearch.NormalizeQuery(query);
        if (normalizedQuery is null) return [];
        var archived = new HashSet<string>(snapshot.ArchivedSessionIds, StringComparer.Ordinal);
        var pinned = new HashSet<string>(snapshot.PinnedSessionIds, StringComparer.Ordinal);
        var workspaceOf = new Dictionary<string, WorkspaceParityWorkspace>(StringComparer.Ordinal);
        foreach (var workspace in snapshot.Items)
        {
            foreach (var sessionId in workspace.SessionIds)
            {
                if (!workspaceOf.ContainsKey(sessionId)) workspaceOf[sessionId] = workspace;
            }
        }
        var local = new List<(WorkspaceParitySearchHit Hit, long UpdatedAt)>();
        foreach (var session in sessions)
        {
            if (session.Blank && session.SessionId != currentSessionId) continue;
            if (!IsTopLevel(session)) continue;
            if (!IsVisible(session, currentSessionId, archived, filter)) continue;
            workspaceOf.TryGetValue(session.SessionId, out var workspace);
            var workspaceLabel = workspace is not null
                ? DisplayWorkspaceTitle(workspace)
                : BaseName(session.Cwd);
            var title = SessionDisplayTitle(session, currentSessionId);
            var names = string.IsNullOrEmpty(workspaceLabel) ? new[] { title } : new[] { title, workspaceLabel };
            var texts = string.IsNullOrEmpty(session.Cwd)
                ? new[] { session.SessionId }
                : new[] { session.SessionId, session.Cwd! };
            var rank = WorkspaceParityTextSearch.MatchAcrossKeys(names, texts, normalizedQuery);
            if (rank < 0) continue;
            var isArchived = archived.Contains(session.SessionId);
            local.Add((new WorkspaceParitySearchHit(
                "session",
                session.SessionId,
                title,
                workspace is not null ? workspaceLabel : "未分组任务",
                null,
                rank,
                isArchived,
                pinned.Contains(session.SessionId),
                session.Running,
                !isArchived), session.UpdatedAt));
        }
        var hits = local
            .OrderBy(entry => entry.Hit.Rank)
            .ThenByDescending(entry => entry.UpdatedAt)
            .ThenBy(entry => entry.Hit.SessionId, StringComparer.Ordinal)
            .Select(entry => entry.Hit)
            .ToList();

        if (content is not null)
        {
            var byId = sessions.ToDictionary(session => session.SessionId, StringComparer.Ordinal);
            foreach (var item in content.Items)
            {
                if (item.SessionId.Length == 0) continue;
                byId.TryGetValue(item.SessionId, out var session);
                if (session is not null && session.Blank && session.SessionId != currentSessionId) continue;
                if (session is not null && !IsTopLevel(session)) continue;
                if (session is not null && !IsVisible(session, currentSessionId, archived, filter)) continue;
                workspaceOf.TryGetValue(item.SessionId, out var workspace);
                var title = session is not null
                    ? SessionDisplayTitle(session, currentSessionId)
                    : item.SessionId[..Math.Min(12, item.SessionId.Length)];
                var isArchived = archived.Contains(item.SessionId);
                hits.Add(new WorkspaceParitySearchHit(
                    "content",
                    item.SessionId,
                    title,
                    workspace is not null
                        ? DisplayWorkspaceTitle(workspace)
                        : session?.Cwd is { Length: > 0 } cwd && BaseName(cwd).Length > 0 ? BaseName(cwd) : "未分组任务",
                    item.Snippet,
                    10,
                    isArchived,
                    pinned.Contains(item.SessionId),
                    session?.Running ?? false,
                    !isArchived));
            }
        }
        return hits.Count <= limit ? hits : hits.GetRange(0, limit);
    }

    private static IReadOnlyList<WorkspaceParitySession> SectionMembers(
        List<WorkspaceParitySession> members,
        HashSet<string> pinned,
        HashSet<string> archived,
        string? currentSessionId)
    {
        var placeholders = new List<WorkspaceParitySession>();
        var pins = new List<WorkspaceParitySession>();
        var ordinary = new List<WorkspaceParitySession>();
        var archives = new List<WorkspaceParitySession>();
        foreach (var session in members)
        {
            if (session.Blank && session.SessionId == currentSessionId)
            {
                placeholders.Add(session);
                continue;
            }
            if (archived.Contains(session.SessionId))
            {
                archives.Add(session);
                continue;
            }
            if (pinned.Contains(session.SessionId))
            {
                pins.Add(session);
                continue;
            }
            ordinary.Add(session);
        }
        var ordered = new List<WorkspaceParitySession>(members.Count);
        ordered.AddRange(placeholders);
        ordered.AddRange(pins);
        ordered.AddRange(ordinary);
        ordered.AddRange(archives);
        return ordered;
    }

    private static IReadOnlyList<WorkspaceParitySession> OrderUngrouped(
        List<WorkspaceParitySession> sessions,
        WorkspaceParitySnapshot snapshot,
        HashSet<string> archived,
        string? currentSessionId)
    {
        var byId = sessions.ToDictionary(session => session.SessionId, StringComparer.Ordinal);
        var ordered = new List<WorkspaceParitySession>(sessions.Count);
        var included = new HashSet<string>(StringComparer.Ordinal);
        if (currentSessionId is not null && byId.TryGetValue(currentSessionId, out var blank) && blank.Blank)
        {
            ordered.Add(blank);
            included.Add(blank.SessionId);
        }
        foreach (var sessionId in snapshot.PinnedSessionIds)
        {
            if (!byId.TryGetValue(sessionId, out var session)) continue;
            if (included.Contains(sessionId) || archived.Contains(sessionId)) continue;
            ordered.Add(session);
            included.Add(sessionId);
        }
        var remaining = sessions
            .Where(session => !included.Contains(session.SessionId) && !archived.Contains(session.SessionId))
            .OrderByDescending(session => session.UpdatedAt)
            .ThenBy(session => session.SessionId, StringComparer.Ordinal)
            .ToList();
        ordered.AddRange(remaining);
        var archivedRows = sessions
            .Where(session => !included.Contains(session.SessionId) && archived.Contains(session.SessionId))
            .OrderByDescending(session => session.UpdatedAt)
            .ThenBy(session => session.SessionId, StringComparer.Ordinal)
            .ToList();
        ordered.AddRange(archivedRows);
        return ordered;
    }
}
