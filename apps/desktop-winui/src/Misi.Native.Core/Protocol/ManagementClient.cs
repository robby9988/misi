using System.Text.Json;
using Misi.Native.Core.Parity;

namespace Misi.Native.Core.Protocol;

/// <summary>Management operations scoped to the page's selected session, when present.</summary>
public sealed class ManagementClient(DshApiClient api, string? sessionId)
{
    public Task<JsonElement> OverviewAsync(CancellationToken ct) =>
        api.Rpc.CallRawAsync(RemoteEndpoint.Insights.GetOverview, new { }, ct);

    public Task<JsonElement> DaySessionsAsync(string day, CancellationToken ct) =>
        api.Rpc.CallRawAsync(RemoteEndpoint.Insights.GetDaySessions, new { request = new { day } }, ct);

    public Task<JsonElement> InspectContextAsync(CancellationToken ct) =>
        api.Rpc.CallRawAsync(RemoteEndpoint.Insights.InspectContext, new { sessionId }, ct);

    public Task<JsonElement> CommandsAsync(CancellationToken ct) =>
        api.Rpc.CallRawAsync(RemoteEndpoint.Commands.List, new { agentId = sessionId }, ct);

    public Task<JsonElement> ExecuteCommandAsync(string line, CancellationToken ct) =>
        api.Rpc.CallRawAsync(RemoteEndpoint.Commands.Execute,
            new { agentId = sessionId, line, submittedAttachments = Array.Empty<object>() }, ct);

    public Task<JsonElement> ProjectionsAsync(CancellationToken ct) =>
        api.Rpc.CallRawAsync(RemoteEndpoint.Session.Projections, new { request = new { sessionId } }, ct);

    public Task<MuxStreamHandle> WatchJobsAsync(CancellationToken ct) =>
        api.Mux.OpenStreamAsync(RemoteEndpoint.Job.List, new { request = new { sessionId } }, ct);

    public Task<JsonElement> KillJobAsync(string? jobId, CancellationToken ct) =>
        api.Rpc.CallRawAsync(RemoteEndpoint.Job.Kill, new { request = new { sessionId, jobId } }, ct);

    public Task<JsonElement> AttachmentAsync(JsonElement attachment, CancellationToken ct) =>
        api.Rpc.CallRawAsync(RemoteEndpoint.Session.Attachment, new { request = new { sessionId, attachment } }, ct);

    public Task<JsonElement> TerminalsAsync(CancellationToken ct) =>
        api.Rpc.CallRawAsync(RemoteEndpoint.Terminal.List, new { sessionId }, ct);

    public Task<JsonElement> RenameTerminalAsync(string? id, string title, CancellationToken ct) =>
        api.Rpc.CallRawAsync(RemoteEndpoint.Terminal.Rename, new { agentId = sessionId, id, title }, ct);

    public Task<JsonElement> ShellsAsync(CancellationToken ct) =>
        api.Rpc.CallRawAsync(RemoteEndpoint.Terminal.Shells, new { agentId = sessionId }, ct);

    public Task<JsonElement> SharesAsync(CancellationToken ct) =>
        api.Rpc.CallRawAsync(RemoteEndpoint.LiveshareShares.List, new { }, ct);

    public Task<JsonElement> RelayAsync(CancellationToken ct) =>
        api.Rpc.CallRawAsync(RemoteEndpoint.LiveshareShares.Relay, new { }, ct);

    public Task<JsonElement> SetRelayAsync(string? relayUrl, CancellationToken ct) =>
        api.Rpc.CallRawAsync(RemoteEndpoint.LiveshareShares.SetRelay, new { request = new { relayUrl } }, ct);

    public Task<JsonElement> TestRelayAsync(CancellationToken ct) =>
        api.Rpc.CallRawAsync(RemoteEndpoint.LiveshareShares.TestRelay, new { }, ct);

    public Task<JsonElement> CreateShareAsync(CancellationToken ct) =>
        api.Rpc.CallRawAsync(RemoteEndpoint.LiveshareShares.Create,
            new { request = new { sessionId, ttlMinutes = 60, allowsFork = false, sessionMode = "view" } }, ct);

    public Task<JsonElement> AddSessionAsync(string? shareId, CancellationToken ct) =>
        api.Rpc.CallRawAsync(RemoteEndpoint.LiveshareShares.AddSessions,
            new { request = new { shareId, sessionIds = new[] { sessionId } } }, ct);

    public Task<JsonElement> SetShareModeAsync(string? shareId, string sessionMode, CancellationToken ct) =>
        api.Rpc.CallRawAsync(RemoteEndpoint.LiveshareShares.UpdatePermissions, new { request = new { shareId, sessionMode } }, ct);

    public Task<JsonElement> SetShareForkAsync(string? shareId, bool allowsFork, CancellationToken ct) =>
        api.Rpc.CallRawAsync(RemoteEndpoint.LiveshareShares.UpdatePermissions, new { request = new { shareId, allowsFork } }, ct);

    public Task<JsonElement> ReconnectShareAsync(string? shareId, CancellationToken ct) =>
        api.Rpc.CallRawAsync(RemoteEndpoint.LiveshareShares.Reconnect, new { request = new { shareId } }, ct);

    public Task<JsonElement> StopShareAsync(string? shareId, CancellationToken ct) =>
        api.Rpc.CallRawAsync(RemoteEndpoint.LiveshareShares.Stop, new { request = new { shareId } }, ct);

    public Task<JsonElement> RegistriesAsync(CancellationToken ct) =>
        api.Rpc.CallRawAsync(RemoteEndpoint.PluginManager.Registries, new { }, ct);

    public Task<JsonElement> BundlesAsync(CancellationToken ct) =>
        api.Rpc.CallRawAsync(RemoteEndpoint.PluginManager.ListBundles, new { }, ct);

    public Task<JsonElement> VersionsAsync(string? name, CancellationToken ct) =>
        api.Rpc.CallRawAsync(RemoteEndpoint.PluginManager.ListVersions, new { name }, ct);

    public Task<JsonElement> UpdateBundleAsync(string? name, string version, CancellationToken ct) =>
        api.Rpc.CallRawAsync(RemoteEndpoint.PluginManager.UpdateBundle, new { name, version }, ct);

    public Task<JsonElement> RemoveBundleAsync(string? name, CancellationToken ct) =>
        api.Rpc.CallRawAsync(RemoteEndpoint.PluginManager.RemoveBundle, new { name }, ct);

    public Task<JsonElement> PluginsAsync(CancellationToken ct) =>
        api.Rpc.CallRawAsync(RemoteEndpoint.PluginManager.ListPlugins, new { }, ct);

    public Task<JsonElement> SetPluginEnabledAsync(string? id, bool enabled, CancellationToken ct) =>
        api.Rpc.CallRawAsync(RemoteEndpoint.PluginManager.SetPluginEnabled, new { id, enabled }, ct);

    public Task<MuxStreamHandle> WatchMcpAsync(CancellationToken ct) =>
        api.Mux.OpenStreamAsync(RemoteEndpoint.McpManager.Watch, new { }, ct);

    public Task<JsonElement> ProbeMcpAsync(string? name, CancellationToken ct) =>
        api.Rpc.CallRawAsync(RemoteEndpoint.McpManager.Probe, new { name }, ct);

    public Task<JsonElement> RestartMcpAsync(string? name, CancellationToken ct) =>
        api.Rpc.CallRawAsync(RemoteEndpoint.McpManager.Restart, new { name }, ct);

    public Task<JsonElement> InventoryAsync(CancellationToken ct) =>
        api.Rpc.CallRawAsync(RemoteEndpoint.DynamicCordisRunner.Inventory, new { }, ct);

    public Task<JsonElement> StopPluginAsync(string? agentId, string? pluginId, CancellationToken ct) =>
        api.Rpc.CallRawAsync(RemoteEndpoint.DynamicCordisRunner.StopFromPanel, new { agentId, pluginId }, ct);

    public Task<MuxStreamHandle> WatchConnectorsAsync(CancellationToken ct) =>
        api.Mux.OpenStreamAsync(RemoteEndpoint.Connectors.WatchServers, new { }, ct);

    public Task<JsonElement> SaveHttpServerAsync(string name, string url, string? revision, CancellationToken ct)
    {
        var draft = new
        {
            name, transport = "streamable-http", url,
            headers = Array.Empty<object>(), command = "", args = Array.Empty<string>(),
            env = Array.Empty<object>(), cwd = "", auth = "none", token = "", clientId = "", scope = "",
        };
        return api.Rpc.CallRawAsync(RemoteEndpoint.Connectors.SaveServer, new { draft, revision }, ct);
    }

    public Task<JsonElement> SetServerEnabledAsync(string? id, bool enabled, string? revision, CancellationToken ct) =>
        api.Rpc.CallRawAsync(RemoteEndpoint.Connectors.SetServerEnabled, new { id, enabled, revision }, ct);

    public Task<JsonElement> RemoveServerAsync(string? id, string? revision, CancellationToken ct) =>
        api.Rpc.CallRawAsync(RemoteEndpoint.Connectors.RemoveServer, new { id, revision }, ct);
}
