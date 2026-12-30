using System.Text.Json;
using Misi.Native.Core.Parity;
using Misi.Native.Core.Protocol;

namespace Misi.Native.Core.WorkspaceParity;

/// <summary>Request values of one workspace-wide file search.</summary>
public sealed record WorkspaceParityFileSearchRequest(
    string Query,
    IReadOnlyList<string> ExcludedPaths,
    bool IncludeHidden,
    bool RespectGitignore);

/// <summary>
/// Typed client for the Workspace, Session management, and WorkspaceFiles
/// endpoints used by the Workspace parity page. Every call sends the exact
/// named-argument shape the Host Gateway expects and parses the result value.
/// </summary>
public sealed class WorkspaceParityClient
{
    private readonly DshRpcClient _rpc;
    private readonly RemoteMuxClient _mux;

    /// <summary>Create the client over the shared HTTP RPC and mux connections.</summary>
    public WorkspaceParityClient(DshRpcClient rpc, RemoteMuxClient mux)
    {
        _rpc = rpc;
        _mux = mux;
    }

    /// <summary>The shared RPC carrier.</summary>
    public DshRpcClient Rpc => _rpc;

    /// <summary>The shared mux carrier.</summary>
    public RemoteMuxClient Mux => _mux;

    /// <summary>Open the Workspace state stream; each generation starts with a baseline frame.</summary>
    public Task<MuxStreamHandle> OpenWorkspaceFollowAsync(CancellationToken ct = default) =>
        _mux.OpenStreamAsync(RemoteEndpoint.Workspace.Follow, new { }, ct);

    /// <summary>Adopt an existing directory as a Workspace, or resolve its existing registration.</summary>
    public async Task<WorkspaceParityCreateResult> CreateWorkspaceAsync(string path, CancellationToken ct = default)
    {
        var raw = await _rpc.CallRawAsync(RemoteEndpoint.Workspace.Create, new { request = new { path } }, ct);
        if (raw.ValueKind != JsonValueKind.Object || !raw.TryGetProperty("workspace", out var value)
            || !WorkspaceParityJson.TryParseWorkspace(value, out var workspace))
        {
            throw Protocol("workspace/create", "a workspace");
        }
        return new WorkspaceParityCreateResult(workspace, WorkspaceParityJson.ReadBool(raw, "created"));
    }

    /// <summary>Rename one Workspace to a unique non-blank title.</summary>
    public async Task<WorkspaceParityWorkspace> RenameWorkspaceAsync(
        string workspaceId, string title, CancellationToken ct = default)
    {
        var raw = await _rpc.CallRawAsync(RemoteEndpoint.Workspace.Rename, new { request = new { workspaceId, title } }, ct);
        return ReadWorkspace(raw, "workspace/rename");
    }

    /// <summary>Remove one Workspace registration while retaining files and Sessions.</summary>
    public async Task DeleteWorkspaceAsync(string workspaceId, CancellationToken ct = default)
    {
        var raw = await _rpc.CallRawAsync(RemoteEndpoint.Workspace.Delete, new { request = new { workspaceId } }, ct);
        if (raw.ValueKind != JsonValueKind.Object || !WorkspaceParityJson.ReadBool(raw, "deleted"))
        {
            throw Protocol("workspace/delete", "deleted confirmation");
        }
    }

    /// <summary>Move one Workspace before an anchor, or to the end when the anchor is empty.</summary>
    public async Task<IReadOnlyList<string>> InsertWorkspaceBeforeAsync(
        string workspaceId, string? beforeWorkspaceId, CancellationToken ct = default)
    {
        var request = new Dictionary<string, object?> { ["workspaceId"] = workspaceId };
        if (!string.IsNullOrEmpty(beforeWorkspaceId)) request["beforeWorkspaceId"] = beforeWorkspaceId;
        var raw = await _rpc.CallRawAsync(RemoteEndpoint.Workspace.InsertBefore, new { request }, ct);
        if (raw.ValueKind != JsonValueKind.Object || !raw.TryGetProperty("workspaceIds", out var array)
            || array.ValueKind != JsonValueKind.Array)
        {
            throw Protocol("workspace/insertBefore", "workspace order");
        }
        return WorkspaceParityJson.ReadStringList(raw, "workspaceIds");
    }

    /// <summary>Move one Session within a Workspace before an anchor, or to the end when empty.</summary>
    public async Task<WorkspaceParityWorkspace> InsertSessionBeforeAsync(
        string workspaceId, string sessionId, string? beforeSessionId, CancellationToken ct = default)
    {
        var request = new Dictionary<string, object?>
        {
            ["workspaceId"] = workspaceId,
            ["sessionId"] = sessionId,
        };
        if (!string.IsNullOrEmpty(beforeSessionId)) request["beforeSessionId"] = beforeSessionId;
        var raw = await _rpc.CallRawAsync(RemoteEndpoint.Workspace.InsertSessionBefore, new { request }, ct);
        return ReadWorkspace(raw, "workspace/insertSessionBefore");
    }

    /// <summary>Archive one Session, optionally requesting its running activity to stop.</summary>
    public async Task<IReadOnlyList<string>> ArchiveSessionAsync(
        string sessionId, bool stopActivity = false, CancellationToken ct = default)
    {
        object request = stopActivity
            ? new { sessionId, stopActivity = true }
            : new { sessionId };
        var raw = await _rpc.CallRawAsync(RemoteEndpoint.Workspace.ArchiveSession, new { request }, ct);
        return ReadStringArray(raw, "archivedSessionIds", "workspace/archiveSession");
    }

    /// <summary>Restore one archived Session to Workspace grouping surfaces.</summary>
    public async Task<IReadOnlyList<string>> UnarchiveSessionAsync(string sessionId, CancellationToken ct = default)
    {
        var raw = await _rpc.CallRawAsync(RemoteEndpoint.Workspace.UnarchiveSession, new { request = new { sessionId } }, ct);
        return ReadStringArray(raw, "archivedSessionIds", "workspace/unarchiveSession");
    }

    /// <summary>Pin one Session ahead of unpinned Sessions.</summary>
    public async Task<IReadOnlyList<string>> PinSessionAsync(string sessionId, CancellationToken ct = default)
    {
        var raw = await _rpc.CallRawAsync(RemoteEndpoint.Workspace.PinSession, new { request = new { sessionId } }, ct);
        return ReadStringArray(raw, "pinnedSessionIds", "workspace/pinSession");
    }

    /// <summary>Remove one Session from the pin set.</summary>
    public async Task<IReadOnlyList<string>> UnpinSessionAsync(string sessionId, CancellationToken ct = default)
    {
        var raw = await _rpc.CallRawAsync(RemoteEndpoint.Workspace.UnpinSession, new { request = new { sessionId } }, ct);
        return ReadStringArray(raw, "pinnedSessionIds", "workspace/unpinSession");
    }

    /// <summary>Read visible Session list rows without activating an Agent.</summary>
    public async Task<IReadOnlyList<WorkspaceParitySession>> ListSessionsAsync(CancellationToken ct = default)
    {
        var raw = await _rpc.CallRawAsync(RemoteEndpoint.Session.List, new { _request = new { } }, ct);
        if (raw.ValueKind != JsonValueKind.Object || !raw.TryGetProperty("items", out var items)
            || items.ValueKind != JsonValueKind.Array)
        {
            throw Protocol("session/list", "session items");
        }
        return WorkspaceParityJson.ParseSessionList(raw);
    }

    /// <summary>Search visible Session message content on the Host.</summary>
    public async Task<WorkspaceParitySessionSearch> SearchSessionsAsync(string query, CancellationToken ct = default)
    {
        var raw = await _rpc.CallRawAsync(RemoteEndpoint.Session.Search, new { request = new { query } }, ct);
        if (raw.ValueKind != JsonValueKind.Object)
        {
            throw Protocol("session/search", "a search result");
        }
        return WorkspaceParityJson.ParseSessionSearch(raw);
    }

    /// <summary>Create one Session in the named Workspace.</summary>
    public async Task<string> CreateSessionAsync(string workspaceId, CancellationToken ct = default)
    {
        var raw = await _rpc.CallRawAsync(RemoteEndpoint.Session.Create, new { request = new { workspaceId } }, ct);
        var sessionId = WorkspaceParityJson.ReadString(raw, "sessionId");
        if (string.IsNullOrEmpty(sessionId)) throw Protocol("session/create", "a sessionId");
        return sessionId;
    }

    /// <summary>Rename one Session and return the normalized durable title.</summary>
    public async Task<string> RenameSessionAsync(string sessionId, string title, CancellationToken ct = default)
    {
        var raw = await _rpc.CallRawAsync(RemoteEndpoint.Session.Rename, new { request = new { sessionId, title } }, ct);
        var normalized = WorkspaceParityJson.ReadString(raw, "title");
        if (string.IsNullOrEmpty(normalized)) throw Protocol("session/rename", "a title");
        return normalized;
    }

    /// <summary>Fork one Session at its latest completed-turn prefix.</summary>
    public async Task<string> ForkSessionAsync(string sessionId, CancellationToken ct = default)
    {
        var raw = await _rpc.CallRawAsync(RemoteEndpoint.Session.Fork, new { request = new { sessionId } }, ct);
        var forkedId = WorkspaceParityJson.ReadString(raw, "sessionId");
        if (string.IsNullOrEmpty(forkedId)) throw Protocol("session/fork", "a forked sessionId");
        return forkedId;
    }

    /// <summary>Open a verified Host path with its default application or reveal it in the file manager.</summary>
    public async Task OpenWorkspacePathAsync(
        string path, bool reveal = false, string? application = null, CancellationToken ct = default)
    {
        var request = new Dictionary<string, object?> { ["path"] = path };
        if (reveal) request["action"] = "reveal";
        else if (!string.IsNullOrWhiteSpace(application)) request["application"] = application;
        var raw = await _rpc.CallRawAsync(RemoteEndpoint.Session.OpenWorkspacePath, new { request }, ct);
        if (raw.ValueKind != JsonValueKind.Object || !WorkspaceParityJson.ReadBool(raw, "opened"))
        {
            throw Protocol("session/openWorkspacePath", "an opened confirmation");
        }
    }

    /// <summary>List direct children of one directory inside a Session workspace.</summary>
    public async Task<WorkspaceParityDirectoryListing> ListFilesAsync(
        string sessionId, string path, CancellationToken ct = default)
    {
        var raw = await _rpc.CallRawAsync(RemoteEndpoint.WorkspaceFiles.List, new { workspaceFileScopeId = sessionId, path }, ct);
        if (raw.ValueKind != JsonValueKind.Object)
        {
            throw Protocol("workspaceFiles/list", "a directory listing");
        }
        return WorkspaceParityJson.ParseDirectoryListing(raw);
    }

    /// <summary>Read one line page of a workspace text file.</summary>
    public async Task<WorkspaceParityFileText> ReadFileAsync(
        string sessionId, string path, int? offset = null, int? limit = null, CancellationToken ct = default)
    {
        var range = new Dictionary<string, object?>();
        if (offset is not null) range["offset"] = offset.Value;
        if (limit is not null) range["limit"] = limit.Value;
        var raw = await _rpc.CallRawAsync(
            RemoteEndpoint.WorkspaceFiles.Read, new { workspaceFileScopeId = sessionId, path, range }, ct);
        if (raw.ValueKind != JsonValueKind.Object)
        {
            throw Protocol("workspaceFiles/read", "a file page");
        }
        return WorkspaceParityJson.ParseFileText(raw);
    }

    /// <summary>Search the Session workspace for files and paths matching one literal query.</summary>
    public async Task<WorkspaceParityFileSearch> SearchFilesAsync(
        string sessionId, WorkspaceParityFileSearchRequest request, CancellationToken ct = default)
    {
        var raw = await _rpc.CallRawAsync(RemoteEndpoint.WorkspaceFiles.Search, new
        {
            workspaceFileScopeId = sessionId,
            request = new
            {
                query = request.Query,
                excludedPaths = request.ExcludedPaths,
                includeHidden = request.IncludeHidden,
                respectGitignore = request.RespectGitignore,
            },
        }, ct);
        if (raw.ValueKind != JsonValueKind.Object)
        {
            throw Protocol("workspaceFiles/search", "a search result");
        }
        return WorkspaceParityJson.ParseFileSearch(raw);
    }

    /// <summary>Open the workspace file change stream for one Session and target path.</summary>
    public Task<MuxStreamHandle> OpenFileChangesAsync(
        string sessionId, string path, CancellationToken ct = default) =>
        _mux.OpenStreamAsync(RemoteEndpoint.WorkspaceFiles.Changes, new { workspaceFileScopeId = sessionId, path }, ct);

    public Task<JsonElement> StatFileAsync(string workspaceFileScopeId, string path, CancellationToken ct) =>
        _rpc.CallRawAsync(RemoteEndpoint.WorkspaceFiles.Stat, new { workspaceFileScopeId, path }, ct);

    public Task<byte[]> ReadBytesAsync(string workspaceFileScopeId, string path, CancellationToken ct) =>
        _rpc.ReadWorkspaceBytesAsync(workspaceFileScopeId, path, ct);

    public Task<ReadOnlyMemory<byte>> ReadMemoryAsync(string workspaceFileScopeId, string path, CancellationToken ct) =>
        _rpc.ReadWorkspaceMemoryAsync(workspaceFileScopeId, path, ct);

    private static WorkspaceParityWorkspace ReadWorkspace(JsonElement raw, string endpoint)
    {
        if (raw.ValueKind != JsonValueKind.Object || !raw.TryGetProperty("workspace", out var value)
            || !WorkspaceParityJson.TryParseWorkspace(value, out var workspace))
        {
            throw Protocol(endpoint, "a workspace");
        }
        return workspace;
    }

    private static IReadOnlyList<string> ReadStringArray(JsonElement raw, string name, string endpoint)
    {
        if (raw.ValueKind != JsonValueKind.Object || !raw.TryGetProperty(name, out var array)
            || array.ValueKind != JsonValueKind.Array)
        {
            throw Protocol(endpoint, name);
        }
        return WorkspaceParityJson.ReadStringList(raw, name);
    }

    private static RemoteError Protocol(string endpoint, string detail) =>
        new(WorkspaceParityErrors.ProtocolCode, $"RPC {endpoint} returned no {detail}.");
}
