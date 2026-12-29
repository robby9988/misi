using System.Text.Json;
using Misi.Native.Core.Parity;

namespace Misi.Native.Core.Protocol;

public sealed record WorkspaceItem(string WorkspaceId, string Title, string Path, IReadOnlyList<string> SessionIds);

public sealed record SessionSummaryItem(
    string SessionId,
    string Title,
    string? Cwd,
    long UpdatedAt,
    bool Running,
    bool Blank);

public sealed record ModelEffortOption(string Id, string Name);

public sealed record ModelOption(
    string ProviderId,
    string ProviderName,
    string ModelId,
    string ModelName,
    IReadOnlyList<ModelEffortOption> Efforts,
    string? DefaultEffort)
{
    public string DisplayLabel => $"{ModelName} ({ProviderName})";
}

public sealed record ModelCatalogSnapshot(
    string DefaultProvider,
    string DefaultModel,
    string? DefaultEffort,
    IReadOnlyList<ModelOption> Models);

/// <summary>
/// High-level typed client over DshRpcClient + RemoteMuxClient for workspace, session,
/// model catalog, terminal, and $events/result interactions.
/// </summary>
public sealed partial class DshApiClient
{
    private readonly DshRpcClient _rpc;
    private readonly RemoteMuxClient _mux;

    public DshRpcClient Rpc => _rpc;
    public RemoteMuxClient Mux => _mux;

    public DshApiClient(DshRpcClient rpc, RemoteMuxClient mux)
    {
        _rpc = rpc;
        _mux = mux;
    }

    public async Task<WorkspaceItem?> InitializeDefaultWorkspaceAsync(CancellationToken ct = default)
    {
        var raw = await _rpc.CallRawAsync(RemoteEndpoint.Workspace.InitializeDefault, new { }, ct).ConfigureAwait(false);
        if (raw.ValueKind != JsonValueKind.Object || !raw.TryGetProperty("workspace", out var ws))
        {
            return null;
        }
        return ParseWorkspace(ws);
    }

    public Task<MuxStreamHandle> FollowWorkspacesAsync(CancellationToken ct = default)
    {
        return _mux.OpenStreamAsync(RemoteEndpoint.Workspace.Follow, new { }, ct);
    }

    public async Task<IReadOnlyList<SessionSummaryItem>> ListSessionsAsync(CancellationToken ct = default)
    {
        var raw = await _rpc.CallRawAsync(RemoteEndpoint.Session.List, new { _request = new { } }, ct).ConfigureAwait(false);
        var list = new List<SessionSummaryItem>();
        if (raw.ValueKind == JsonValueKind.Object && raw.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray())
            {
                var id = item.TryGetProperty("sessionId", out var idp) ? idp.GetString() ?? "" : "";
                var updatedAt = item.TryGetProperty("updatedAt", out var up) && up.TryGetInt64(out var u) ? u : 0L;
                var running = item.TryGetProperty("running", out var rp) && rp.ValueKind == JsonValueKind.True;
                var blank = item.TryGetProperty("blank", out var bp) && bp.ValueKind == JsonValueKind.True;
                var cwd = item.TryGetProperty("cwd", out var cp) ? cp.GetString() : null;
                var title = ExtractSessionTitle(item) ?? (blank ? "New session" : id[..Math.Min(12, id.Length)]);
                list.Add(new SessionSummaryItem(id, title, cwd, updatedAt, running, blank));
            }
        }
        return list;
    }

    public async Task<string> CreateSessionAsync(string? workspaceId = null, string? cwd = null, CancellationToken ct = default)
    {
        object request = !string.IsNullOrWhiteSpace(workspaceId)
            ? new { workspaceId }
            : !string.IsNullOrWhiteSpace(cwd)
                ? new { cwd }
                : new { };
        var raw = await _rpc.CallRawAsync(RemoteEndpoint.Session.Create, new { request }, ct).ConfigureAwait(false);
        return raw.GetProperty("sessionId").GetString()
            ?? throw new RemoteError("gateway/protocol", "session/create returned no sessionId.");
    }

    public async Task<ModelCatalogSnapshot> GetModelCatalogAsync(CancellationToken ct = default)
    {
        var raw = await _rpc.CallRawAsync(RemoteEndpoint.Session.ModelCatalog, new { }, ct).ConfigureAwait(false);
        var defProvider = "";
        var defModel = "";
        string? defEffort = null;
        if (raw.TryGetProperty("default", out var def) && def.ValueKind == JsonValueKind.Object)
        {
            defProvider = def.TryGetProperty("provider", out var p) ? p.GetString() ?? "" : "";
            defModel = def.TryGetProperty("model", out var m) ? m.GetString() ?? "" : "";
            defEffort = def.TryGetProperty("reasoningEffort", out var e) ? e.GetString() : null;
        }

        var models = new List<ModelOption>();
        if (raw.TryGetProperty("groups", out var groups) && groups.ValueKind == JsonValueKind.Array)
        {
            foreach (var group in groups.EnumerateArray())
            {
                var providerId = group.TryGetProperty("id", out var gid) ? gid.GetString() ?? "" : "";
                var providerName = group.TryGetProperty("name", out var gname) ? gname.GetString() ?? providerId : providerId;
                if (!group.TryGetProperty("models", out var gmodels) || gmodels.ValueKind != JsonValueKind.Array) continue;

                foreach (var model in gmodels.EnumerateArray())
                {
                    var modelId = model.TryGetProperty("id", out var mid) ? mid.GetString() ?? "" : "";
                    var modelName = model.TryGetProperty("name", out var mname) ? mname.GetString() ?? modelId : modelId;
                    var efforts = new List<ModelEffortOption>();
                    string? modelDefEffort = null;
                    if (model.TryGetProperty("reasoning", out var r) && r.ValueKind == JsonValueKind.Object)
                    {
                        modelDefEffort = r.TryGetProperty("defaultEffort", out var de) ? de.GetString() : null;
                        if (r.TryGetProperty("efforts", out var effs) && effs.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var eff in effs.EnumerateArray())
                            {
                                var eid = eff.TryGetProperty("id", out var eidp) ? eidp.GetString() ?? "" : "";
                                var ename = eff.TryGetProperty("name", out var enp) ? enp.GetString() ?? eid : eid;
                                if (!string.IsNullOrEmpty(eid)) efforts.Add(new ModelEffortOption(eid, ename));
                            }
                        }
                    }
                    models.Add(new ModelOption(providerId, providerName, modelId, modelName, efforts, modelDefEffort));
                }
            }
        }

        return new ModelCatalogSnapshot(defProvider, defModel, defEffort, models);
    }

    public Task SelectModelAsync(string sessionId, string provider, string model, string? reasoningEffort, CancellationToken ct = default)
    {
        object request = string.IsNullOrWhiteSpace(reasoningEffort)
            ? new { sessionId, provider, model }
            : new { sessionId, provider, model, reasoningEffort };
        return _rpc.CallRawAsync(RemoteEndpoint.Session.SelectModel, new { request }, ct);
    }

    public Task SendPromptAsync(string sessionId, string text, string mode = "queue", CancellationToken ct = default)
    {
        var request = new
        {
            requestId = Guid.NewGuid().ToString("N"),
            sessionId,
            mode,
            content = new[] { new { type = "text", text } },
        };
        return _rpc.CallRawAsync(RemoteEndpoint.Session.Prompt, new { request }, ct);
    }

    public Task CancelSessionAsync(string sessionId, CancellationToken ct = default)
    {
        return _rpc.CallRawAsync(RemoteEndpoint.Session.Cancel, new { request = new { sessionId } }, ct);
    }

    public Task<JsonElement> GetSessionEventsPageAsync(string sessionId, int limit = 200, CancellationToken ct = default)
    {
        return _rpc.CallRawAsync(RemoteEndpoint.Session.Events, new { request = new
        {
            address = new { kind = "session", sessionId }, maxMessages = limit,
        } }, ct);
    }

    public Task<MuxStreamHandle> FollowSessionAsync(string sessionId, CancellationToken ct = default)
    {
        return _mux.OpenStreamAsync(RemoteEndpoint.Session.Follow, new { request = new
        {
            address = new { kind = "session", sessionId },
            assistantStream = true,
            activate = true,
            maxMessages = 200,
        } }, ct);
    }

    public Task<JsonElement> CreateTerminalAsync(string sessionId, string terminalId, int cols = 120, int rows = 28, CancellationToken ct = default)
    {
        return _rpc.CallRawAsync(RemoteEndpoint.Terminal.Create, new
        {
            agent = sessionId,
            request = new { id = terminalId, cols, rows },
        }, ct);
    }

    public Task<MuxStreamHandle> AttachTerminalAsync(string sessionId, string terminalId, CancellationToken ct = default)
    {
        return _mux.OpenStreamAsync(RemoteEndpoint.Terminal.Attach, new { agent = sessionId, id = terminalId }, ct);
    }

    public Task<MuxStreamHandle> WatchAccountAsync(CancellationToken ct) =>
        _mux.OpenStreamAsync(RemoteEndpoint.Account.Watch, new { }, ct);

    public Task ReplyWaterfallAsync(string clientId, string eventId, object outcome, CancellationToken ct = default)
    {
        return _rpc.CallRawAsync(RemoteEndpoint.EventResult, new { clientId, eventId, outcome }, ct);
    }

    public static WorkspaceItem ParseWorkspace(JsonElement ws)
    {
        var id = ws.TryGetProperty("workspaceId", out var idp) ? idp.GetString() ?? "" : "";
        var title = ws.TryGetProperty("title", out var tp) ? tp.GetString() ?? "Workspace" : "Workspace";
        var path = ws.TryGetProperty("path", out var pp) ? pp.GetString() ?? "" : "";
        var sessions = new List<string>();
        if (ws.TryGetProperty("sessionIds", out var sids) && sids.ValueKind == JsonValueKind.Array)
        {
            foreach (var s in sids.EnumerateArray())
            {
                var v = s.GetString();
                if (!string.IsNullOrEmpty(v)) sessions.Add(v);
            }
        }
        return new WorkspaceItem(id, title, path, sessions);
    }

    private static string? ExtractSessionTitle(JsonElement item)
    {
        if (item.TryGetProperty("projections", out var proj)
            && proj.ValueKind == JsonValueKind.Object
            && proj.TryGetProperty("values", out var vals)
            && vals.ValueKind == JsonValueKind.Object
            && (vals.TryGetProperty("title", out var st) || vals.TryGetProperty("sessionTitle", out st)))
        {
            if (st.ValueKind == JsonValueKind.String) return st.GetString();
            if (st.ValueKind == JsonValueKind.Object && st.TryGetProperty("title", out var t)) return t.GetString();
        }
        return null;
    }
}
