using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Misi.Native.Core.Interaction;
using Misi.Native.Core.Protocol;
using Xunit;

namespace Misi.Native.Tests;

public sealed class UserQuestionTests
{
    private static readonly JsonElement Request = JsonSerializer.SerializeToElement(new
    {
        questions = new object[]
        {
            new { id = "q1", question = "Pick one", options = new[] { new { label = "A" }, new { label = "B" } } },
            new { id = "q2", question = "Pick several", multiSelect = true, options = new[] { new { label = "X" }, new { label = "Y" } } },
        },
        wait = new { callId = "call", timed = true },
    });

    private static readonly RemoteWaterfallRequest Delivery = new("user-questions/request", "event", "session", Request);

    [Fact]
    public void ForegroundQuestionsUseOfferedLabelsAndTypedAnswers()
    {
        Assert.True(Delivery.IsQuestion);
        var approval = Delivery with { EventName = "approval/request" };
        Assert.False(approval.IsQuestion);
        Assert.Throws<InvalidDataException>(() => UserQuestionClient.ReadRequest(approval));
        var request = UserQuestionClient.ReadRequest(Delivery);
        Assert.Equal(new QuestionWait("call", true), request.Wait);
        var single = request.Questions[0];
        var multiple = request.Questions[1];
        Assert.Throws<ArgumentException>(() => single.Answer(["A", "B"], null));
        Assert.Throws<ArgumentException>(() => single.Answer(["A"], "other"));
        Assert.Throws<ArgumentException>(() => single.Answer([], " "));
        Assert.Throws<ArgumentException>(() => multiple.Answer(["X", "X"], null));
        Assert.Throws<ArgumentException>(() => multiple.Answer(["A"], null));
        Assert.Throws<ArgumentException>(() => (single with { Intent = new("approval") }).Answer([], "yes"));
        Assert.Equal(2, multiple.Answer(["X", "Y"], "other").Selected.Length);
    }

    [Fact]
    public void ReopenAndReconnectReadContinuedCallsAndSettlementFromTheOwningSession()
    {
        var view = new { active = new[] { new { callId = "call", state = "continued", questions = Request.GetProperty("questions") } } };
        var baseline = new { asOfSeq = 42, values = new { userQuestions = view } };
        var snapshot = JsonSerializer.SerializeToElement(new { type = "snapshot", projections = baseline });
        var reconnect = JsonSerializer.SerializeToElement(new { type = "baseline", value = new { projections = new { session = baseline } } });
        foreach (var frame in new[] { snapshot, reconnect })
        {
            var projection = UserQuestionClient.ReadProjection(frame, "session")!;
            Assert.Equal(42, projection.Sequence);
            var pending = Assert.Single(projection.Active);
            Assert.Equal("continued", pending.State);
            Assert.Equal("call", pending.CallId);
            Assert.True(pending.Questions[1].MultiSelect);
        }
        var settlement = JsonSerializer.SerializeToElement(new
        {
            type = "projection", seq = 43, sessionId = "session",
            changes = new[] { new { key = "userQuestions", val = new { active = Array.Empty<object>() } } },
        });
        Assert.Null(UserQuestionClient.ReadProjection(settlement, "other"));
        Assert.Empty(UserQuestionClient.ReadProjection(settlement, "session")!.Active);
    }

    private sealed class Host : HttpMessageHandler
    {
        public JsonElement Call { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Call = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { result = new { ok = true, value = false } }),
            };
        }
    }

    [Fact]
    public async Task BothReplyPathsOmitBlankCustomAndPreserveCustomOnlyAnswers()
    {
        var host = new Host();
        using var http = new HttpClient(host);
        var uri = new Uri("http://localhost/");
        using var rpc = new DshRpcClient(uri, "fixture", http);
        await using var mux = new RemoteMuxClient(uri, "fixture");
        var client = new UserQuestionClient(new DshApiClient(rpc, mux));
        var questions = UserQuestionClient.ReadRequest(Delivery).Questions;
        var answers = new QuestionAnswers([questions[0].Answer(["A"], ""), questions[1].Answer([], "custom")]);
        await client.ReplyAsync("client", "event", answers, CancellationToken.None);
        Assert.Equal("$events/result", host.Call.GetProperty("method").GetString());
        var delivery = host.Call.GetProperty("payload").GetProperty("args");
        Assert.Equal("client", delivery.GetProperty("clientId").GetString());
        Assert.Equal("event", delivery.GetProperty("eventId").GetString());
        const string expected = """{"answers":[{"id":"q1","selected":["A"]},{"id":"q2","selected":[],"custom":"custom"}]}""";
        Assert.Equal(expected, delivery.GetProperty("outcome").GetProperty("value").GetRawText());
        Assert.False(await client.AnswerAsync("session", "call", answers, CancellationToken.None));
        Assert.Equal("userQuestions/answer", host.Call.GetProperty("method").GetString());
        var args = host.Call.GetProperty("payload").GetProperty("args");
        Assert.Equal("session", args.GetProperty("agentId").GetString());
        Assert.Equal("call", args.GetProperty("callId").GetString());
        Assert.Equal(expected, args.GetProperty("answer").GetRawText());
    }

    [Theory]
    [InlineData(long.MinValue, 0)]
    [InlineData(-5000L, 0)]
    [InlineData(-1L, 0)]
    [InlineData(0L, 0)]
    [InlineData(1500L, 1500)]
    [InlineData(int.MaxValue, int.MaxValue)]
    [InlineData((long)int.MaxValue + 1L, int.MaxValue)]
    [InlineData(long.MaxValue, int.MaxValue)]
    public void ClampRemainingMsBoundsNegativeAndOverflowValues(long raw, int expected)
    {
        Assert.Equal(expected, UserQuestionClient.ClampRemainingMs(raw));
    }
}
