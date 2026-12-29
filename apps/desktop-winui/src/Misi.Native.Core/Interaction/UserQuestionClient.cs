using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Misi.Native.Core.Parity;
using Misi.Native.Core.Protocol;

namespace Misi.Native.Core.Interaction;

public sealed record QuestionOption(string Label, string? Description);
public sealed record QuestionIntent(string Kind);
public sealed record UserQuestion(string Id, string Question, string? Header, string? Detail,
    QuestionOption[]? Options, bool MultiSelect, QuestionIntent? Intent)
{
    public bool AllowsCustom => Intent?.Kind != "approval";

    public QuestionAnswer Answer(string[] selected, string? custom)
    {
        custom = string.IsNullOrWhiteSpace(custom) ? null : custom.Trim();
        if (selected.Length == 0 && custom is null)
            throw new ArgumentException($"请回答“{Question}”。");
        if (!MultiSelect && selected.Length + (custom is null ? 0 : 1) > 1)
            throw new ArgumentException("单选题只能选择一项或填写其他答案。");
        if ((!AllowsCustom && custom is not null) || selected.Distinct().Count() != selected.Length ||
            selected.Any(label => Options?.Any(option => option.Label == label) != true))
            throw new ArgumentException("请选择题目提供的选项。");
        return new(Id, selected, custom);
    }
}

public sealed record QuestionAnswer(string Id, string[] Selected,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Custom);
public sealed record QuestionAnswers(QuestionAnswer[] Answers);
public sealed record QuestionWait(string CallId, bool Timed);
public sealed record QuestionRequest(UserQuestion[] Questions, QuestionWait? Wait);
public sealed record PendingQuestion(string CallId, string State, UserQuestion[] Questions);
public sealed record QuestionProjection(long Sequence, PendingQuestion[] Active);

/// <summary>Foreground answers settle the delivery. Only continued calls accept late replies.</summary>
public sealed class UserQuestionClient(DshApiClient api)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static QuestionRequest ReadRequest(RemoteWaterfallRequest delivery)
    {
        if (delivery.EventName != "user-questions/request" ||
            delivery.Request.Deserialize<QuestionRequest>(Json) is not { Questions.Length: > 0 } request ||
            request.Questions.Any(q => q is null || q.Id is null || q.Question is null) ||
            request.Questions.DistinctBy(q => q.Id).Count() != request.Questions.Length)
            throw new InvalidDataException("提问内容无效。");
        return request;
    }

    public Task ReplyAsync(string clientId, string eventId, QuestionAnswers answer, CancellationToken ct) =>
        api.ReplyWaterfallAsync(clientId, eventId, new { kind = "result", value = answer }, ct);

    public Task<bool> AnswerAsync(string agentId, string callId, QuestionAnswers answer, CancellationToken ct) =>
        api.Rpc.CallAsync<bool>(RemoteEndpoint.UserQuestions.Answer, new { agentId, callId, answer }, ct);

    public static int ClampRemainingMs(long remainingMs) =>
        (int)Math.Clamp(remainingMs, 0L, int.MaxValue);

    /// <summary>Releasing the claim at the Host deadline lets the Host settle the timeout.</summary>
    public async Task AttachWaitAsync(string agentId, string callId, CancellationToken ct)
    {
        await using var stream = await api.Mux.OpenStreamAsync(RemoteEndpoint.UserQuestions.AttachWait, new { agentId, callId }, ct);
        await foreach (var item in stream.Reader.ReadAllAsync(ct))
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var remainingMs = ClampRemainingMs(item.Value.GetProperty("remainingMs").GetInt64());
            deadline.CancelAfter(TimeSpan.FromMilliseconds(remainingMs));
            try { await stream.Reader.Completion.WaitAsync(deadline.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            return;
        }
    }

    public static QuestionProjection? ReadProjection(JsonElement frame, string sessionId)
    {
        JsonElement baseline;
        switch (frame.GetProperty("type").GetString())
        {
            case "snapshot":
                baseline = frame.GetProperty("projections");
                break;
            case "baseline":
                if (!frame.GetProperty("value").GetProperty("projections").TryGetProperty(sessionId, out baseline))
                    return null;
                break;
            case "projection" when frame.GetProperty("sessionId").GetString() == sessionId:
                foreach (var change in frame.GetProperty("changes").EnumerateArray())
                    if (change.GetProperty("key").GetString() == "userQuestions")
                        return new(frame.GetProperty("seq").GetInt64(), ReadActive(change.GetProperty("val")));
                return null;
            default:
                return null;
        }
        return new(baseline.GetProperty("asOfSeq").GetInt64(),
            baseline.GetProperty("values").TryGetProperty("userQuestions", out var view) ? ReadActive(view) : []);
    }

    public static PendingQuestion[] ReadContinued(JsonElement values) =>
        values.TryGetProperty("userQuestions", out var state) && state.ValueKind == JsonValueKind.Object
            ? ReadActive(state).Where(item => item.State == "continued").ToArray()
            : [];

    private static PendingQuestion[] ReadActive(JsonElement view) =>
        view.GetProperty("active").Deserialize<PendingQuestion[]>(Json) ?? throw new InvalidDataException("提问状态无效。");

    public async IAsyncEnumerable<QuestionProjection> ObserveAsync(string sessionId, [EnumeratorCancellation] CancellationToken ct)
    {
        await using var stream = await api.Mux.OpenStreamAsync(RemoteEndpoint.Session.Control, new { }, ct);
        await foreach (var item in stream.Reader.ReadAllAsync(ct))
            if (ReadProjection(item.Value, sessionId) is { } projection) yield return projection;
    }
}
