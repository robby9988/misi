using System.Text.Json;
using Misi.Native.Core.Parity;
using Misi.Native.Core.Protocol;

namespace Misi.Native.Core.AutomationParity;

/// <summary>Outcome of a history lookup: a retained page or a not-found/cursor-miss code.</summary>
public sealed record ScheduleHistoryOutcome(ScheduleHistoryPage? Page, string? Code)
{
    public bool HasPage => Page is not null;
    public bool IsTaskNotFound => Code == "schedule_not_found";
    public bool IsCursorNotFound => Code == "delivery_cursor_not_found";
}

/// <summary>WinUI client for the Schedule Remote endpoints and the agent-team session projections.</summary>
public sealed class AutomationParityClient(DshRpcClient rpc)
{
    private readonly DshRpcClient _rpc = rpc;

    public async Task<ScheduleTask[]> UpcomingAsync(CancellationToken ct)
    {
        var page = await _rpc.CallRawAsync(RemoteEndpoint.Schedule.List, new { request = new { active = true, limit = 5 } }, ct);
        return page.GetProperty("items").EnumerateArray().Select(AutomationJson.ParseTask).ToArray();
    }

    public async Task<ScheduleTask[]> CatalogAsync(CancellationToken ct = default)
    {
        var raw = await _rpc.CallRawAsync(RemoteEndpoint.Schedule.Catalog, new { }, ct).ConfigureAwait(false);
        if (raw.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("schedule/catalog returned a non-array value");
        }

        var tasks = new List<ScheduleTask>();
        foreach (var element in raw.EnumerateArray())
        {
            tasks.Add(AutomationJson.ParseTask(element));
        }

        return tasks.ToArray();
    }

    public async Task<ScheduleTask> CreateAsync(ScheduleDraft draft, CancellationToken ct = default)
    {
        var request = ScheduleDraftBuilder.BuildCreateRequest(draft);
        var raw = await _rpc.CallRawAsync(RemoteEndpoint.Schedule.Create, new { request }, ct).ConfigureAwait(false);
        return AutomationJson.ParseTask(raw);
    }

    public async Task<ScheduleEditOutcome> EditAsync(string id, ScheduleDraft draft, string? expectedUpdatedAt, CancellationToken ct = default)
    {
        RequireId(id);
        var patch = ScheduleDraftBuilder.BuildPatch(draft);
        object request = expectedUpdatedAt is null
            ? new { id, action = "update", patch }
            : new { id, action = "update", patch, expectedUpdatedAt };
        var raw = await _rpc.CallRawAsync(RemoteEndpoint.Schedule.Edit, new { request }, ct).ConfigureAwait(false);
        return AutomationJson.ParseEditOutcome(raw);
    }

    public async Task<ScheduleEditOutcome> SetActiveAsync(string id, bool active, string? expectedUpdatedAt, CancellationToken ct = default)
    {
        RequireId(id);
        object request = expectedUpdatedAt is null
            ? new { id, action = "update", patch = new { active } }
            : new { id, action = "update", patch = new { active }, expectedUpdatedAt };
        var raw = await _rpc.CallRawAsync(RemoteEndpoint.Schedule.Edit, new { request }, ct).ConfigureAwait(false);
        return AutomationJson.ParseEditOutcome(raw);
    }

    public async Task<ScheduleEditOutcome> DeleteAsync(string id, string? expectedUpdatedAt, CancellationToken ct = default)
    {
        RequireId(id);
        object request = expectedUpdatedAt is null
            ? new { id, action = "delete" }
            : new { id, action = "delete", expectedUpdatedAt };
        var raw = await _rpc.CallRawAsync(RemoteEndpoint.Schedule.Edit, new { request }, ct).ConfigureAwait(false);
        return AutomationJson.ParseEditOutcome(raw);
    }

    public async Task<ScheduleLookupOutcome> ViewAsync(string id, CancellationToken ct = default)
    {
        RequireId(id);
        var raw = await _rpc.CallRawAsync(RemoteEndpoint.Schedule.View, new { request = new { id } }, ct).ConfigureAwait(false);
        return AutomationJson.ParseLookupOutcome(raw);
    }

    public async Task<ScheduleLookupOutcome> RunAsync(string id, CancellationToken ct = default)
    {
        RequireId(id);
        var raw = await _rpc.CallRawAsync(RemoteEndpoint.Schedule.Run, new { request = new { id } }, ct).ConfigureAwait(false);
        return AutomationJson.ParseLookupOutcome(raw);
    }

    public async Task<ScheduleHistoryOutcome> HistoryAsync(string id, int limit, string? before = null, CancellationToken ct = default)
    {
        RequireId(id);
        if (limit < 1 || limit > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "schedule history limit must be between 1 and 100");
        }

        object request = before is null ? new { id, limit } : new { id, limit, before };
        var raw = await _rpc.CallRawAsync(RemoteEndpoint.Schedule.History, new { request }, ct).ConfigureAwait(false);
        if (raw.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("schedule/history payload is not an object");
        }

        var code = AutomationJson.NullableText(raw, "code");
        if (code is not null)
        {
            if (code is not ("schedule_not_found" or "delivery_cursor_not_found"))
            {
                throw new InvalidDataException($"unknown schedule history code '{code}'");
            }

            return new ScheduleHistoryOutcome(null, code);
        }

        return new ScheduleHistoryOutcome(AutomationJson.ParseHistoryPage(raw), null);
    }

    public async Task<ScheduleDeleteInactiveOutcome> DeleteInactiveAsync(CancellationToken ct = default)
    {
        var raw = await _rpc.CallRawAsync(RemoteEndpoint.Schedule.DeleteInactive, new { }, ct).ConfigureAwait(false);
        return AutomationJson.ParseDeleteInactive(raw);
    }

    public async Task<ScheduleDeliveryLimits> DeliveryLimitsAsync(CancellationToken ct = default)
    {
        var raw = await _rpc.CallRawAsync(RemoteEndpoint.Schedule.DeliveryLimits, new { }, ct).ConfigureAwait(false);
        return AutomationJson.ParseDeliveryLimits(raw);
    }

    public async Task<SessionProjectionSnapshot?> GetProjectionsAsync(string sessionId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            throw new ArgumentException("sessionId is required", nameof(sessionId));
        }

        var raw = await _rpc.CallRawAsync(RemoteEndpoint.Session.Projections, new { request = new { sessionId } }, ct).ConfigureAwait(false);
        return AutomationJson.ParseProjectionSnapshot(raw);
    }

    public async Task SetTeamEnabledAsync(string agentId, bool enabled, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(agentId))
        {
            throw new ArgumentException("agentId is required", nameof(agentId));
        }

        await _rpc.CallRawAsync(RemoteEndpoint.AgentTeams.SetEnabled, new { agentId, enabled }, ct).ConfigureAwait(false);
    }

    private static void RequireId(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException("schedule id is required", nameof(id));
        }
    }
}
