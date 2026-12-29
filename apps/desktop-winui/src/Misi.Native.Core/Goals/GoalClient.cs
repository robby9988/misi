using System.Text.Json;
using Misi.Native.Core.Parity;
using Misi.Native.Core.Protocol;

namespace Misi.Native.Core.Goals;

/// <summary>Live goal state. Round usage measures the budget consumed, not objective completion.</summary>
public sealed record GoalState(string Id, long Revision, string Objective, string Phase, string Activation,
    long RoundsStarted, long MaxGoalRounds, string? BlockReason)
{
    public const long MaxSafeInteger = 9_007_199_254_740_991;
    public bool CanResume => RoundsStarted < MaxGoalRounds &&
        (Phase is "paused" or "blocked" || Phase == "active" && Activation == "disarmed");

    public static GoalState? Read(JsonElement value)
    {
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return null;
        var phase = Required(value, "phase");
        var activation = Required(value, "activation");
        var revision = value.GetProperty("revision").GetInt64();
        var rounds = value.GetProperty("roundsStarted").GetInt64();
        var cap = value.GetProperty("maxGoalRounds").GetInt64();
        if (phase is not ("active" or "paused" or "blocked" or "complete") ||
            activation is not ("armed" or "disarmed") || revision is < 1 or > MaxSafeInteger ||
            rounds is < 0 or > MaxSafeInteger || cap is < 1 or > MaxSafeInteger)
            throw new InvalidDataException("Invalid goal state.");
        return new(Required(value, "id"), revision, Required(value, "objective"), phase, activation, rounds, cap,
            phase == "blocked" ? Required(value.GetProperty("blockedReason"), "message") : null);
    }

    private static string Required(JsonElement value, string key) =>
        value.GetProperty(key).GetString() is { Length: > 0 } text ? text : throw new InvalidDataException(key);
}

/// <summary>One child session cut. An open turn can outlive an interrupt acknowledgement.</summary>
public sealed record ChildProgress(bool OpenTurn, bool? LastTurnCompleted, int? Queued, int? Steering,
    string? LastModel, string? NextModel, string? NextProvider, string? NextEffort);

/// <summary>Mutations use the displayed revision. A fresh read includes process-local activation.</summary>
public sealed class GoalClient(DshRpcClient rpc, string agentId)
{
    public async Task<GoalState?> GetAsync(CancellationToken ct) =>
        GoalState.Read(await rpc.CallRawAsync(RemoteEndpoint.Goals.Get, new { agentId }, ct).ConfigureAwait(false));

    public Task<GoalState?> SaveAsync(GoalState? current, string objective, long? cap, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(objective);
        if (cap is < 1 or > GoalState.MaxSafeInteger) throw new ArgumentOutOfRangeException(nameof(cap));
        object request = cap.HasValue ? new { objective, maxGoalRounds = cap.Value } : new { objective };
        return current == null
            ? WriteAsync(RemoteEndpoint.Goals.Create, new { agentId, request }, ct)
            : WriteAsync(RemoteEndpoint.Goals.Edit, new { agentId, @ref = new { current.Id, current.Revision }, request }, ct);
    }

    public Task<GoalState?> TransitionAsync(GoalState current, string action, CancellationToken ct)
    {
        var args = new { agentId, @ref = new { current.Id, current.Revision } };
        return action switch
        {
            "pause" => WriteAsync(RemoteEndpoint.Goals.Pause, args, ct),
            "resume" => WriteAsync(RemoteEndpoint.Goals.Resume, args, ct),
            "complete" => WriteAsync(RemoteEndpoint.Goals.Complete, args, ct),
            "clear" => WriteAsync(RemoteEndpoint.Goals.Clear, args, ct),
            _ => throw new ArgumentOutOfRangeException(nameof(action)),
        };
    }

    private async Task<GoalState?> WriteAsync(RemoteEndpoint method, object args, CancellationToken ct)
    {
        await rpc.CallRawAsync(method, args, ct).ConfigureAwait(false);
        return await GetAsync(ct).ConfigureAwait(false);
    }

    public async Task<ChildProgress> ReadChildAsync(string childSessionId, CancellationToken ct)
    {
        var snapshot = await rpc.CallRawAsync(RemoteEndpoint.Session.Projections,
            new { request = new { sessionId = childSessionId } }, ct).ConfigureAwait(false);
        if (snapshot.ValueKind != JsonValueKind.Object || snapshot.GetProperty("kind").GetString() != "sequenced")
            throw new InvalidDataException("Missing child projection.");
        var values = snapshot.GetProperty("values");
        var timing = values.GetProperty("subagentTiming");
        var open = timing.TryGetProperty("active", out var active);
        if (open && active.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Invalid active child turn.");
        bool? completed = timing.TryGetProperty("lastTurnCompleted", out var closed) ? closed.GetBoolean() : null;
        var hasInbox = values.TryGetProperty("inbox", out var inbox);
        values.TryGetProperty("modelSelection", out var selection);
        string? ModelField(string route, string field) =>
            selection.ValueKind == JsonValueKind.Object && selection.TryGetProperty(route, out var choice)
            && choice.ValueKind == JsonValueKind.Object && choice.TryGetProperty(field, out var value)
                ? value.GetString() : null;
        return new(open, completed,
            hasInbox ? inbox.GetProperty("next-turn").GetArrayLength() : null,
            hasInbox ? inbox.GetProperty("next-step").GetArrayLength() : null,
            ModelField("lastUsed", "model"), ModelField("next", "model"),
            ModelField("next", "provider"), ModelField("next", "reasoningEffort"));
    }

    public async Task PromptAsync(string childSessionId, string text, string delivery, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        if (delivery is not ("queue" or "steer")) throw new ArgumentOutOfRangeException(nameof(delivery));
        var request = new { childSessionId, requestId = Guid.NewGuid().ToString("N"), delivery,
            content = new[] { new { type = "text", text } } };
        var result = await rpc.CallRawAsync(RemoteEndpoint.Subagents.Prompt, new { request }, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(result.GetProperty("messageId").GetString()))
            throw new InvalidDataException("Missing message receipt.");
    }

    public async Task InterruptAsync(string childSessionId, CancellationToken ct)
    {
        var receipt = await rpc.CallRawAsync(RemoteEndpoint.Subagents.InterruptByUser, new { childSessionId }, ct).ConfigureAwait(false);
        if (!receipt.GetProperty("accepted").GetBoolean()) throw new InvalidDataException("Interrupt not accepted.");
    }

    public async Task SelectModelAsync(string childSessionId, string provider, string model, string? reasoningEffort, CancellationToken ct)
    {
        object request = reasoningEffort == null ? new { childSessionId, provider, model }
            : new { childSessionId, provider, model, reasoningEffort };
        var receipt = await rpc.CallRawAsync(RemoteEndpoint.Subagents.SelectModelByUser, new { request }, ct).ConfigureAwait(false);
        var selected = receipt.GetProperty("selected");
        var effort = selected.TryGetProperty("reasoningEffort", out var level) ? level.GetString() : null;
        if (selected.GetProperty("provider").GetString() != provider || selected.GetProperty("model").GetString() != model
            || effort != reasoningEffort)
            throw new InvalidDataException("Unexpected model selection.");
    }
}
