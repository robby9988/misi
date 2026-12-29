using Misi.Native.Core.Interaction;
using System.Text.Json;
using Misi.Native.Core.Parity;
using Misi.Native.Core.Protocol;

namespace Misi.Native.Core.SessionControls;

public sealed record AgentPreset(string Id, string Name, string? Description, bool IsDefault, string? Broken);

public sealed record SessionComposition(string? Preset, bool Blank, bool CanManage)
{
    public PendingQuestion[] Continued { get; init; } = [];
}

public sealed record QueueEntry(string Id, string Placement, string Text, int Attachments)
{
    public bool CanEdit => Placement == "queued" && Attachments == 0;

    internal static QueueEntry Parse(JsonElement item)
    {
        var text = new List<string>();
        var attachments = 0;
        foreach (var part in item.GetProperty("content").EnumerateArray())
        {
            if (part.ValueKind == JsonValueKind.Object && part.TryGetProperty("type", out var type)
                && type.GetString() == "text" && part.GetProperty("text").GetString() is string value)
                text.Add(value);
            else attachments++;
        }
        return new QueueEntry(item.GetProperty("id").GetString() ?? throw new InvalidDataException("Missing item id"),
            item.GetProperty("placement").GetString() ?? throw new InvalidDataException("Missing placement"),
            string.Concat(text), attachments);
    }
}

/// <summary>A null queue identifies an unattached session. Only queued rows belong to the editable dock.</summary>
public sealed record SessionStatus(bool Active, bool Running, long Cursor, QueueEntry[]? Queue, string[] PendingInput)
{
    public static SessionStatus Parse(JsonElement state)
    {
        var queue = state.GetProperty("queue");
        return new SessionStatus(state.GetProperty("active").GetBoolean(), state.GetProperty("running").GetBoolean(),
            state.GetProperty("cursor").GetInt64(),
            queue.ValueKind == JsonValueKind.Null ? null : queue.EnumerateArray().Select(QueueEntry.Parse).ToArray(),
            state.GetProperty("pendingInput").EnumerateArray().Select(item => item.GetString() ?? "other").ToArray());
    }
}

/// <summary>Session commands target the captured session and the original inbox occurrence.</summary>
public sealed class SessionControlClient(DshRpcClient rpc, string sessionId)
{
    private static string? Optional(JsonElement row, string key) =>
        row.TryGetProperty(key, out var value) ? value.GetString() : null;

    public async Task<AgentPreset[]> PresetsAsync(CancellationToken ct)
    {
        var roster = await rpc.CallRawAsync(RemoteEndpoint.AgentPresets.List, new { }, ct);
        return roster.GetProperty("presets").EnumerateArray().Select(row =>
        {
            var id = row.GetProperty("id").GetString() ?? throw new InvalidDataException("Missing preset id");
            var name = Optional(row, "name") ?? id switch
            {
                "standard" => "标准模式", "minimal" => "极简模式", "ptc" => "PTC 模式", "cordis" => "创造模式", _ => id,
            };
            return new AgentPreset(id, name, Optional(row, "description"),
                row.GetProperty("isDefault").GetBoolean(), Optional(row, "broken"));
        }).ToArray();
    }

    public async Task<string> DocumentAsync(string agentPreset, CancellationToken ct)
    {
        var result = await rpc.CallRawAsync(RemoteEndpoint.AgentPresets.Read, new { agentPreset }, ct);
        if (result.GetProperty("agentPreset").GetString() != agentPreset)
            throw new InvalidDataException("Unexpected preset document");
        return result.GetProperty("content").GetString() ?? throw new InvalidDataException("Missing preset document");
    }

    public async Task SelectAsync(AgentPreset preset, CancellationToken ct)
    {
        if (preset.Broken != null) throw new InvalidOperationException("Preset unavailable");
        var selected = await rpc.CallRawAsync(RemoteEndpoint.AgentPresets.Select, new { agentId = sessionId, agentPreset = preset.Id }, ct);
        if (selected.GetString() != preset.Id) throw new InvalidDataException("Unexpected preset selection");
    }

    public async Task<SessionComposition> CompositionAsync(CancellationToken ct)
    {
        var result = await rpc.CallRawAsync(RemoteEndpoint.Session.Projections, new { request = new { sessionId } }, ct);
        if (result.GetProperty("kind").GetString() == "migration-required") return new(null, false, false);
        var values = result.GetProperty("values");
        var blank = values.TryGetProperty("sessionListMetadata", out var metadata) && metadata.GetProperty("blank").GetBoolean();
        var canManage = !values.TryGetProperty("subagent", out var child) || child.ValueKind == JsonValueKind.Null
            || Optional(child, "mode") == "continuable";
        return new(Optional(values, "agentPreset"), blank, canManage)
        {
            Continued = UserQuestionClient.ReadContinued(values)
        };
    }

    public async Task<SessionStatus> StateAsync(CancellationToken ct) =>
        SessionStatus.Parse(await rpc.CallRawAsync(RemoteEndpoint.Session.State, new { request = new { sessionId } }, ct));

    public Task<MuxStreamHandle> ObserveStateAsync(RemoteMuxClient mux, CancellationToken ct) =>
        mux.OpenStreamAsync(RemoteEndpoint.Session.ObserveState, new { request = new { sessionId } }, ct);

    public async Task<string> WaitAsync(long afterSeq, CancellationToken ct)
    {
        var result = await rpc.CallRawAsync(RemoteEndpoint.Session.Wait,
            new { request = new { sessionId, afterSeq, timeoutMs = 5000, maxMessages = 1 } }, ct);
        return result.GetProperty("reason").GetString() ?? throw new InvalidDataException("Missing wait reason");
    }

    public Task EditAsync(QueueEntry item, string text, CancellationToken ct)
    {
        if (!item.CanEdit) throw new InvalidOperationException("Only queued text can be edited");
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        return UpdateAsync(item, new { kind = "edit", content = new[] { new { type = "text", text } } }, ct);
    }

    public Task RemoveAsync(QueueEntry item, CancellationToken ct) => UpdateAsync(item, new { kind = "remove" }, ct);

    public Task SteerAsync(QueueEntry item, CancellationToken ct) => UpdateAsync(item, new { kind = "steer" }, ct);

    private async Task UpdateAsync(QueueEntry item, object action, CancellationToken ct)
    {
        if (item.Placement != "queued") throw new InvalidOperationException("Item already delivered");
        var receipt = await rpc.CallRawAsync(RemoteEndpoint.Session.UpdateQueue, new { request = new { sessionId, itemId = item.Id, action } }, ct);
        if (!receipt.GetProperty("accepted").GetBoolean()) throw new InvalidDataException("Queue change not accepted");
    }
}
