using System.Net.Http.Json;
using System.Text.Json;
using Misi.Native.Core.FeedbackNative;
using Misi.Native.Core.Host;
using Misi.Native.Core.Protocol;
using Xunit;

namespace Misi.Native.Tests;

public sealed class FeedbackNativeTests
{
    [Fact]
    public void HistoryPreservesDistinctAssistantIdsAndResultSequences()
    {
        using var page = JsonDocument.Parse("""
            {"cursor":50,"hasMore":true,"records":[
              {"event":{"seq":43,"type":"assistant/message","surfaceOp":"append","data":{"message":{"id":"first","content":[{"type":"text","text":"重复"}]}}}},
              {"event":{"seq":44,"type":"assistant/message","surfaceOp":{"op":"replace"},"data":{"message":{"id":"replace","content":[{"type":"text","text":"重复"}]}}}},
              {"event":{"seq":45,"type":"assistant/message","surfaceOp":"append","data":{"message":{"id":"empty","content":[]}}}},
              {"event":{"seq":46,"type":"assistant/message","surfaceOp":"append","data":{"message":{"id":"second","content":[{"type":"text","text":"重复"}]}}}},
              {"event":{"seq":47,"type":"tool/call","data":{"callId":"call","name":"search"}}},
              {"event":{"seq":48,"type":"tool/result","data":{"message":{"toolCallId":"call"}}}},
              {"event":{"seq":49,"type":"tool/ptc-dispatch","data":{"name":"read","subCallId":"nested"}}},
              {"event":{"seq":50,"type":"feedback/record","data":{"category":"other"}}}
            ]}
            """);
        var history = FeedbackHistory.Parse(page.RootElement);
        Assert.Equal(43L, history.BeforeSeq);
        Assert.Equal(new[] { "first", "second" }, history.Messages.Select(x => x.MessageId));
        Assert.All(history.Messages, x => Assert.True(x.Matches(history.Messages[0].Message)));
        Assert.Equal(new ToolResultTarget(48, "search"), history.Tools[0]);
        Assert.Equal(new ToolResultTarget(49, "read"), history.Tools[1]);
        Assert.Equal(new SessionRemark(50, null, "other"), Assert.Single(history.Remarks));
    }

    [Fact]
    public void ToolResultDistinguishesEvictionFromNullAndShowsMultilineText()
    {
        Assert.Null(ToolResultTarget.ReadValue(JsonSerializer.SerializeToElement(new { available = false })));
        Assert.Equal("null", ToolResultTarget.ReadValue(JsonSerializer.SerializeToElement(
            new { available = true, value = (string?)null })));
        Assert.Equal("一\n二", ToolResultTarget.ReadValue(JsonSerializer.SerializeToElement(
            new { available = true, value = "一\n二" })));
    }

    [Fact]
    public void ReadingUsesBaselineAndFiltersChangesBySession()
    {
        var baseline = JsonSerializer.SerializeToElement(new { type = "baseline", items = Array.Empty<object>() });
        Assert.False(ReadingState.Parse(baseline, "s")!.Unread);
        var changed = JsonSerializer.SerializeToElement(new { type = "changed",
            state = new { sessionId = "s", readTurn = 2, completedTurn = 2, manualUnread = true, failed = true } });
        Assert.Null(ReadingState.Parse(changed, "other"));
        var state = ReadingState.Parse(changed, "s")!;
        Assert.True(state.Unread);
        Assert.True(state.Failed);
        Assert.True((state with { ManualUnread = false, CompletedTurn = 3 }).Unread);
    }

    [Fact]
    public async Task PutAndDeleteCheckTheObservedVersionAndReadBack()
    {
        var item = new { messageId = "m", version = "v", rating = "positive" };
        using var handler = new Wire(Success(item), Success(new { items = new[] { item } }),
            Success(new { absent = true }), Success(new { items = Array.Empty<object>() }));
        using var http = new HttpClient(handler);
        using var rpc = new DshRpcClient(new Uri("http://localhost/"), HostSecret.Generate(), http);
        var client = new FeedbackClient(rpc, "s");
        await client.PutAsync("m", null, "positive", "  ", null, default);
        await client.DeleteAsync(new("m", "positive", "v", null, null), default);
        Assert.Equal(new[] { "messageFeedback/put", "messageFeedback/list", "messageFeedback/delete",
            "messageFeedback/list" }, handler.Calls.Select(x => x.Method));
        var put = handler.Calls[0].Args.GetProperty("request");
        Assert.Equal(JsonValueKind.Null, put.GetProperty("ifVersion").ValueKind);
        Assert.False(put.TryGetProperty("note", out _));
        Assert.False(put.TryGetProperty("category", out _));
        var delete = handler.Calls[2].Args.GetProperty("request");
        Assert.Equal("v", delete.GetProperty("ifVersion").GetString());
        Assert.Equal("m", delete.GetProperty("messageId").GetString());
    }

    [Fact]
    public async Task ConflictDoesNotRetryOrOverwriteAnotherVersion()
    {
        using var handler = new Wire(new { ok = false, error = new { code = "version-conflict" } });
        using var http = new HttpClient(handler);
        using var rpc = new DshRpcClient(new Uri("http://localhost/"), HostSecret.Generate(), http);
        var client = new FeedbackClient(rpc, "s");
        await Assert.ThrowsAsync<FeedbackFailure>(() => client.PutAsync("m", "old", "negative", "说明", "other", default));
        var put = Assert.Single(handler.Calls).Args.GetProperty("request");
        Assert.Equal("old", put.GetProperty("ifVersion").GetString());
        Assert.Equal("说明", put.GetProperty("note").GetString());
    }

    [Fact]
    public async Task OldMatchingSessionRemarkDoesNotConfirmNewSubmission()
    {
        var page = new { cursor = 5, hasMore = false, records = new[] { new { @event = new
            { seq = 5, type = "feedback/record", data = new { text = "评价" } } } } };
        using var handler = new Wire(page, Success(new { recorded = true }), page);
        using var http = new HttpClient(handler);
        using var rpc = new DshRpcClient(new Uri("http://localhost/"), HostSecret.Generate(), http);
        var client = new FeedbackClient(rpc, "s");
        await Assert.ThrowsAsync<FeedbackFailure>(() => client.RecordAsync(" 评价 ", null, default));
        Assert.Equal("sessionFeedback/record", handler.Calls[1].Method);
        Assert.Equal("评价", handler.Calls[1].Args.GetProperty("request").GetProperty("text").GetString());
    }

    [Fact]
    public async Task OnlyReadCarriesObservedTurn()
    {
        using var handler = new Wire(new { }, new { });
        using var http = new HttpClient(handler);
        using var rpc = new DshRpcClient(new Uri("http://localhost/"), HostSecret.Generate(), http);
        var client = new FeedbackClient(rpc, "s");
        await client.MarkAsync(true, 7, default);
        await client.MarkAsync(false, 7, default);
        Assert.All(handler.Calls, call => Assert.Equal("sessionStatus/mark", call.Method));
        Assert.False(handler.Calls[0].Args.GetProperty("action").TryGetProperty("throughTurn", out _));
        Assert.Equal(7, handler.Calls[1].Args.GetProperty("action").GetProperty("throughTurn").GetInt32());
    }

    private static object Success(object value) => new { ok = true, value };

    private sealed class Wire(params object[] replies) : HttpMessageHandler
    {
        public List<(string Method, JsonElement Args)> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            var value = replies[Calls.Count];
            Calls.Add((body.GetProperty("method").GetString()!, body.GetProperty("payload").GetProperty("args")));
            return new HttpResponseMessage { Content = JsonContent.Create(new { result = Success(value) }) };
        }
    }
}
