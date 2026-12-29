using Misi.Native.Core.Experience;
using Misi.Native.Core.Parity;
using System.Text.Json;
using Misi.Native.Core.Protocol;
using Misi.Native.Core.Rendering;

namespace Misi.Native.Core.FeedbackNative;

public sealed record MessageRating(string MessageId, string Rating, string Version, string? Note, string? Category);

public sealed record FeedbackTarget(long Seq, string MessageId, NativeConversationMessage Message)
{
    public string Preview => string.IsNullOrWhiteSpace(Message.RawText)
        ? string.Join("、", Message.ToolCalls.Select(call => call.ToolName).DefaultIfEmpty(AppStrings.Current[AppStringKeys.NativeReasoningMessage]))
        : Message.RawText;

    public bool Matches(NativeConversationMessage card) =>
        Message.RawText == card.RawText && Message.ThinkingText == card.ThinkingText &&
        Message.ToolCalls.Select(call => call.CallId).SequenceEqual(card.ToolCalls.Select(call => call.CallId));
}

public sealed record ToolResultTarget(long Seq, string Name)
{
    public static string? ReadValue(JsonElement frame)
    {
        if (!frame.GetProperty("available").GetBoolean()) return null;
        var value = frame.GetProperty("value");
        return value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
            ? text : value.GetRawText();
    }
}
public sealed record SessionRemark(long Seq, string? Text, string? Category);

public sealed class FeedbackHistory
{
    public List<FeedbackTarget> Messages { get; } = [];
    public List<ToolResultTarget> Tools { get; } = [];
    public List<SessionRemark> Remarks { get; } = [];
    public long? BeforeSeq { get; private set; }
    public long Cursor { get; private set; }

    public static FeedbackHistory Parse(JsonElement page)
    {
        var history = new FeedbackHistory { Cursor = page.GetProperty("cursor").GetInt64() };
        var names = new Dictionary<string, string>();
        var records = page.GetProperty("records");
        if (page.GetProperty("hasMore").GetBoolean())
            history.BeforeSeq = records[0].GetProperty("event").GetProperty("seq").GetInt64();
        foreach (var record in records.EnumerateArray())
        {
            var ev = record.GetProperty("event");
            var seq = ev.GetProperty("seq").GetInt64();
            var data = ev.GetProperty("data");
            switch (ev.GetProperty("type").GetString())
            {
                case "assistant/message" when ev.TryGetProperty("surfaceOp", out var op) &&
                    op.ValueKind == JsonValueKind.String && op.ValueEquals("append"):
                    var message = data.GetProperty("message");
                    if (message.GetProperty("content").GetArrayLength() == 0) break;
                    var parsed = new List<NativeConversationMessage>();
                    TranscriptParser.ApplySessionEvent(parsed, ev);
                    history.Messages.Add(new(seq, message.GetProperty("id").GetString()!, parsed.Single()));
                    foreach (var tool in parsed.Single().ToolCalls) names[tool.CallId] = tool.ToolName;
                    break;
                case "tool/call":
                    names[data.GetProperty("callId").GetString()!] = data.GetProperty("name").GetString()!;
                    break;
                case "tool/result":
                    var result = data.GetProperty("message");
                    var callId = result.GetProperty("toolCallId").GetString()!;
                    history.Tools.Add(new(seq, names.GetValueOrDefault(callId) ?? callId));
                    break;
                case "tool/ptc-dispatch":
                    history.Tools.Add(new(seq, data.GetProperty("name").GetString()!));
                    break;
                case "feedback/record":
                    history.Remarks.Add(new(seq, Optional(data, "text"), Optional(data, "category")));
                    break;
            }
        }
        return history;
    }

    private static string? Optional(JsonElement item, string name) =>
        item.TryGetProperty(name, out var field) ? field.GetString() : null;
}

public sealed record ReadingState(long CompletedTurn, long ReadTurn, bool ManualUnread, bool Failed)
{
    public bool Unread => ManualUnread || ReadTurn < CompletedTurn;

    public static ReadingState? Parse(JsonElement frame, string sessionId)
    {
        var type = frame.GetProperty("type").GetString();
        var item = type switch
        {
            "baseline" => frame.GetProperty("items").EnumerateArray()
                .SingleOrDefault(row => row.GetProperty("sessionId").ValueEquals(sessionId)),
            "changed" => frame.GetProperty("state"),
            _ => throw new InvalidDataException(),
        };
        if (item.ValueKind == JsonValueKind.Undefined) return new(0, 0, false, false);
        if (!item.GetProperty("sessionId").ValueEquals(sessionId)) return null;
        return new(item.GetProperty("completedTurn").GetInt64(), item.GetProperty("readTurn").GetInt64(),
            item.GetProperty("manualUnread").GetBoolean(), item.GetProperty("failed").GetBoolean());
    }
}

public sealed class FeedbackFailure(string message) : Exception(message);

public sealed class FeedbackClient(DshRpcClient rpc, string sessionId)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public async Task<FeedbackHistory> HistoryAsync(CancellationToken ct, long? before = null)
    {
        var request = new Dictionary<string, object>
        {
            ["address"] = new { kind = "session", sessionId }, ["maxMessages"] = 200,
        };
        if (before.HasValue) request["beforeSeq"] = before.Value;
        return FeedbackHistory.Parse(await rpc.CallRawAsync(RemoteEndpoint.Session.Events, new { request }, ct));
    }

    public async Task<Dictionary<string, MessageRating>> ListAsync(CancellationToken ct)
    {
        var reply = await rpc.CallRawAsync(RemoteEndpoint.MessageFeedback.List, new { request = new { sessionId } }, ct);
        return Value(reply).GetProperty("items").EnumerateArray().Select(ParseRating).ToDictionary(x => x.MessageId);
    }

    public async Task PutAsync(string messageId, string? version, string rating, string note, string? category, CancellationToken ct)
    {
        var request = Remark("note", note, category);
        request["messageId"] = messageId;
        request["ifVersion"] = version;
        request["rating"] = rating;
        var saved = ParseRating(Value(await rpc.CallRawAsync(RemoteEndpoint.MessageFeedback.Put, new { request }, ct)));
        if (saved.MessageId != messageId || saved.Rating != rating || saved.Category != category ||
            saved.Note != (string.IsNullOrWhiteSpace(note) ? null : note) ||
            (await ListAsync(ct)).GetValueOrDefault(messageId) != saved)
            throw new FeedbackFailure(AppStrings.Current[AppStringKeys.NativeFeedbackMismatchRefreshToVerify]);
    }

    public async Task DeleteAsync(MessageRating item, CancellationToken ct)
    {
        var request = new { sessionId, item.MessageId, ifVersion = item.Version };
        var reply = Value(await rpc.CallRawAsync(RemoteEndpoint.MessageFeedback.Delete, new { request }, ct));
        if (!reply.GetProperty("absent").GetBoolean() || (await ListAsync(ct)).ContainsKey(item.MessageId))
            throw new FeedbackFailure(AppStrings.Current[AppStringKeys.NativeWithdrawalUnconfirmedRefreshToCheck]);
    }

    public async Task RecordAsync(string text, string? category, CancellationToken ct)
    {
        var request = Remark("text", text.Trim(), category);
        var before = await HistoryAsync(ct);
        var reply = Value(await rpc.CallRawAsync(RemoteEndpoint.SessionFeedback.Record, new { request }, ct));
        if (!reply.GetProperty("recorded").GetBoolean()) throw new FeedbackFailure(AppStrings.Current[AppStringKeys.NativeTaskFeedbackUnconfirmedRefreshToCheck]);
        var after = await HistoryAsync(ct);
        if (!after.Remarks.Any(x => x.Seq > before.Cursor &&
            x.Text == (string.IsNullOrWhiteSpace(text) ? null : text.Trim()) && x.Category == category))
            throw new FeedbackFailure(AppStrings.Current[AppStringKeys.NativeFeedbackReceivedRefreshToVerifyBeforeResubmitting]);
    }

    public Task MarkAsync(bool unread, long throughTurn, CancellationToken ct)
    {
        object action = unread ? new { type = "unread" } : new { type = "read", throughTurn };
        return rpc.CallRawAsync(RemoteEndpoint.SessionStatus.Mark, new { sessionId, action }, ct);
    }

    private Dictionary<string, object?> Remark(string key, string text, string? category)
    {
        var request = new Dictionary<string, object?> { ["sessionId"] = sessionId };
        if (!string.IsNullOrWhiteSpace(text)) request[key] = text;
        if (category != null) request["category"] = category;
        return request;
    }

    private static MessageRating ParseRating(JsonElement value)
    {
        var item = value.Deserialize<MessageRating>(Options);
        if (item == null || string.IsNullOrEmpty(item.MessageId) || string.IsNullOrEmpty(item.Version) ||
            item.Rating is not ("positive" or "negative")) throw new InvalidDataException();
        return item;
    }

    private static JsonElement Value(JsonElement reply)
    {
        if (reply.GetProperty("ok").GetBoolean()) return reply.GetProperty("value");
        var error = reply.GetProperty("error");
        throw new FeedbackFailure(error.GetProperty("code").GetString() switch
        {
            "version-conflict" => AppStrings.Current[AppStringKeys.NativeFeedbackChangedElsewhereReopenItToCheck],
            "session-not-found" => AppStrings.Current[AppStringKeys.NativeTaskUnavailableReopenIt],
            "target-not-found" => AppStrings.Current[AppStringKeys.NativeAssistantMessageMissingRefreshHistory],
            "note-too-large" => AppStrings.Current.Format(AppStringKeys.NativeShortenTheDescriptionToBytes, error.GetProperty("maxBytes").GetInt64()),
            "note-blank" => AppStrings.Current[AppStringKeys.NativeEnterADescriptionOrRemoveWhitespace],
            _ => AppStrings.Current[AppStringKeys.NativeFeedbackRejectedRefreshToCheck],
        });
    }
}
