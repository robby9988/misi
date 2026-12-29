using System.Text.Json;

namespace Misi.Native.Core.WorkspaceParity;

/// <summary>
/// Mutable client view of the Workspace registry: ordered Workspaces, the
/// archive set, and the pin set. Follow frames and command results update the
/// same state, so a reconnect baseline always replaces stale rows.
/// </summary>
public sealed class WorkspaceParitySnapshot
{
    /// <summary>Workspaces in registry display order.</summary>
    public List<WorkspaceParityWorkspace> Items { get; } = [];

    /// <summary>Registry-global archived Session ids in Host order.</summary>
    public List<string> ArchivedSessionIds { get; } = [];

    /// <summary>Registry-global pinned Session ids, most recently pinned first.</summary>
    public List<string> PinnedSessionIds { get; } = [];

    /// <summary>Whether at least one baseline or replace frame arrived.</summary>
    public bool HasBaseline { get; private set; }

    /// <summary>Apply one <c>workspace/follow</c> frame; ignores malformed frames.</summary>
    public bool ApplyFrame(JsonElement frame)
    {
        if (frame.ValueKind != JsonValueKind.Object) return false;
        var type = WorkspaceParityJson.ReadString(frame, "type");
        switch (type)
        {
            case "baseline":
            case "replace":
                if (!frame.TryGetProperty("value", out var value)) return false;
                if (!WorkspaceParityJson.TryParseBaseline(value, out var items, out var archived, out var pinned))
                    return false;
                Items.Clear();
                Items.AddRange(items);
                ArchivedSessionIds.Clear();
                ArchivedSessionIds.AddRange(archived);
                PinnedSessionIds.Clear();
                PinnedSessionIds.AddRange(pinned);
                HasBaseline = true;
                return true;

            case "upsert":
                if (!frame.TryGetProperty("workspace", out var workspaceValue)) return false;
                if (!WorkspaceParityJson.TryParseWorkspace(workspaceValue, out var workspace)) return false;
                UpsertWorkspace(workspace);
                return true;

            case "remove":
            {
                var id = WorkspaceParityJson.ReadString(frame, "workspaceId");
                if (string.IsNullOrEmpty(id)) return false;
                RemoveWorkspace(id);
                return true;
            }

            case "order":
            {
                if (!frame.TryGetProperty("workspaceIds", out _)) return false;
                ApplyOrder(WorkspaceParityJson.ReadStringList(frame, "workspaceIds"));
                return true;
            }

            case "archived":
            {
                if (!frame.TryGetProperty("archivedSessionIds", out _)) return false;
                SetArchived(WorkspaceParityJson.ReadStringList(frame, "archivedSessionIds"));
                return true;
            }

            case "pinned":
            {
                if (!frame.TryGetProperty("pinnedSessionIds", out _)) return false;
                SetPinned(WorkspaceParityJson.ReadStringList(frame, "pinnedSessionIds"));
                return true;
            }

            default:
                return false;
        }
    }

    /// <summary>Insert or replace one Workspace, preserving its existing slot.</summary>
    public void UpsertWorkspace(WorkspaceParityWorkspace workspace)
    {
        var index = Items.FindIndex(item => item.WorkspaceId == workspace.WorkspaceId);
        if (index >= 0) Items[index] = workspace;
        else Items.Add(workspace);
    }

    /// <summary>Remove one Workspace registration view.</summary>
    public bool RemoveWorkspace(string workspaceId)
    {
        var index = Items.FindIndex(item => item.WorkspaceId == workspaceId);
        if (index < 0) return false;
        Items.RemoveAt(index);
        return true;
    }

    /// <summary>Replace the display order; Workspaces absent from the order trail in current order.</summary>
    public void ApplyOrder(IReadOnlyList<string> workspaceIds)
    {
        var ordered = new List<WorkspaceParityWorkspace>(Items.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in workspaceIds)
        {
            if (!seen.Add(id)) continue;
            var existing = Items.Find(item => item.WorkspaceId == id);
            if (existing is not null) ordered.Add(existing);
        }
        foreach (var item in Items)
        {
            if (!seen.Add(item.WorkspaceId)) continue;
            ordered.Add(item);
        }
        Items.Clear();
        Items.AddRange(ordered);
    }

    /// <summary>Replace the archived Session set.</summary>
    public void SetArchived(IReadOnlyList<string> sessionIds)
    {
        ArchivedSessionIds.Clear();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in sessionIds)
        {
            if (string.IsNullOrEmpty(id)) continue;
            if (seen.Add(id)) ArchivedSessionIds.Add(id);
        }
    }

    /// <summary>Replace the pinned Session set, preserving Host order.</summary>
    public void SetPinned(IReadOnlyList<string> sessionIds)
    {
        PinnedSessionIds.Clear();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in sessionIds)
        {
            if (string.IsNullOrEmpty(id)) continue;
            if (seen.Add(id)) PinnedSessionIds.Add(id);
        }
    }

    /// <summary>Find one Workspace by identity.</summary>
    public WorkspaceParityWorkspace? FindWorkspace(string workspaceId) =>
        Items.Find(item => item.WorkspaceId == workspaceId);

    /// <summary>Whether the Session is in the archived set.</summary>
    public bool IsArchived(string sessionId) => ArchivedSessionIds.Contains(sessionId);

    /// <summary>Whether the Session is in the pinned set.</summary>
    public bool IsPinned(string sessionId) => PinnedSessionIds.Contains(sessionId);

    /// <summary>Compute the insert-before anchor that moves one Workspace up or down.</summary>
    /// <returns>The anchor id, empty for the end of the list, or null when the move is unavailable.</returns>
    public string? WorkspaceAnchorForMove(string workspaceId, int delta)
    {
        var index = Items.FindIndex(item => item.WorkspaceId == workspaceId);
        if (index < 0) return null;
        var target = index + delta;
        if (target < 0 || target >= Items.Count) return null;
        if (delta < 0) return Items[index - 1].WorkspaceId;
        return index + 2 < Items.Count ? Items[index + 2].WorkspaceId : "";
    }

    /// <summary>Compute the insert-before anchor that moves one Session within a Workspace.</summary>
    /// <returns>The anchor Session id, empty for the end of the list, or null when the move is unavailable.</returns>
    public string? SessionAnchorForMove(string workspaceId, string sessionId, int delta)
    {
        var workspace = FindWorkspace(workspaceId);
        if (workspace is null) return null;
        var index = workspace.SessionIds.ToList().IndexOf(sessionId);
        if (index < 0) return null;
        var target = index + delta;
        if (target < 0 || target >= workspace.SessionIds.Count) return null;
        if (delta < 0) return workspace.SessionIds[index - 1];
        return index + 2 < workspace.SessionIds.Count ? workspace.SessionIds[index + 2] : "";
    }
}
