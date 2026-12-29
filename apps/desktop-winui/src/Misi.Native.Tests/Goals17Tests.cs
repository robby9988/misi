using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Misi.Native.Core.Goals;
using Misi.Native.Core.Protocol;
using Xunit;

namespace Misi.Native.Tests;

public sealed class Goals17Tests
{
    private static readonly CancellationToken Token = CancellationToken.None;

    private sealed class Host : HttpMessageHandler
    {
        public List<JsonElement> Calls { get; } = [];
        public object? Reply { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var call = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            Calls.Add(call);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { result = new { ok = true, value = Reply } }),
            };
        }
    }

    private static JsonElement Args(JsonElement call) => call.GetProperty("payload").GetProperty("args");

    [Theory]
    [InlineData("active", "armed", 1, false)]
    [InlineData("active", "disarmed", 1, true)]
    [InlineData("paused", "disarmed", 1, true)]
    [InlineData("blocked", "disarmed", 1, true)]
    [InlineData("blocked", "disarmed", 3, false)]
    [InlineData("complete", "disarmed", 1, false)]
    public void ResumeUsesLiveActivationAndBudget(string phase, string activation, int roundsStarted, bool expected)
    {
        var state = GoalState.Read(JsonSerializer.SerializeToElement(new
        {
            id = "g", revision = 5, objective = "目标", phase, activation, roundsStarted, maxGoalRounds = 3,
            blockedReason = new { code = "budget", message = "轮次用尽" },
        }));
        Assert.Equal(expected, state!.CanResume);
        Assert.Equal(phase == "blocked" ? "轮次用尽" : null, state.BlockReason);
    }

    [Fact]
    public async Task GoalMutationsReadAgainAndUseDisplayedRevision()
    {
        var host = new Host { Reply = new { id = "g", revision = 5, objective = "目标", phase = "active",
            activation = "armed", roundsStarted = 0, maxGoalRounds = 8 } };
        using var http = new HttpClient(host);
        using var rpc = new DshRpcClient(new Uri("http://localhost/"), "", http);
        var client = new GoalClient(rpc, "s");
        var current = await client.SaveAsync(null, "目标", null, Token);
        Assert.False(Args(host.Calls[0]).GetProperty("request").TryGetProperty("maxGoalRounds", out _));
        await client.SaveAsync(current, "修改", 12, Token);
        Assert.Equal(12, Args(host.Calls[2]).GetProperty("request").GetProperty("maxGoalRounds").GetInt32());
        foreach (var action in new[] { "pause", "resume", "complete", "clear" })
        {
            if (action == "clear") host.Reply = null;
            var result = await client.TransitionAsync(current!, action, Token);
            if (action == "clear") Assert.Null(result);
        }
        var methods = new[] { "create", "edit", "pause", "resume", "complete", "clear" };
        Assert.Equal(12, host.Calls.Count);
        for (int i = 0; i < methods.Length; i++)
        {
            var write = host.Calls[i * 2];
            Assert.Equal("goals/" + methods[i], write.GetProperty("method").GetString());
            Assert.Equal("s", Args(write).GetProperty("agentId").GetString());
            Assert.Equal("goals/get", host.Calls[i * 2 + 1].GetProperty("method").GetString());
            if (i == 0) continue;
            var reference = Args(write).GetProperty("ref");
            Assert.Equal("g", reference.GetProperty("id").GetString());
            Assert.Equal(5, reference.GetProperty("revision").GetInt32());
        }
    }

    [Fact]
    public async Task ChildReadbackRequiresSequencedProgress()
    {
        var host = new Host { Reply = new { kind = "sequenced", values = new
        {
            subagentTiming = new { active = new { since = 100, through = 101 } },
            modelSelection = new { next = new { provider = "p", model = "m" } },
        } } };
        using var http = new HttpClient(host);
        using var rpc = new DshRpcClient(new Uri("http://localhost/"), "", http);
        var client = new GoalClient(rpc, "parent");
        var progress = await client.ReadChildAsync("child", Token);
        Assert.True(progress.OpenTurn);
        Assert.Equal("m", progress.NextModel);
        Assert.Equal("child", Args(host.Calls[0]).GetProperty("request").GetProperty("sessionId").GetString());
        host.Reply = new { kind = "migration-required" };
        await Assert.ThrowsAsync<InvalidDataException>(() => client.ReadChildAsync("child", Token));
    }

    [Fact]
    public async Task ChildProgressDistinguishesPendingMessagesAndRecordedModelFromNextSelection()
    {
        var host = new Host { Reply = new { kind = "sequenced", values = new
        {
            subagentTiming = new { lastTurnCompleted = false },
            inbox = new Dictionary<string, object>
            {
                ["next-turn"] = new[] { new { id = "q" } },
                ["next-step"] = new[] { new { id = "a" }, new { id = "b" } },
            },
            modelSelection = new { lastUsed = new { model = "previous" },
                next = new { provider = "p", model = "next", reasoningEffort = "high" } },
        } } };
        using var http = new HttpClient(host);
        using var rpc = new DshRpcClient(new Uri("http://localhost/"), "", http);
        var client = new GoalClient(rpc, "parent");
        Assert.Equal(new ChildProgress(false, false, 1, 2, "previous", "next", "p", "high"),
            await client.ReadChildAsync("child", Token));
        host.Reply = new { kind = "sequenced", values = new { subagentTiming = new { active = "bad" } } };
        await Assert.ThrowsAsync<InvalidDataException>(() => client.ReadChildAsync("child", Token));
    }

    [Fact]
    public async Task ChildInterventionsUseChildAddressAndSeparateSubmissionIds()
    {
        var host = new Host { Reply = new { messageId = "m" } };
        using var http = new HttpClient(host);
        using var rpc = new DshRpcClient(new Uri("http://localhost/"), "", http);
        var client = new GoalClient(rpc, "parent");
        foreach (var delivery in new[] { "queue", "steer" })
        {
            await client.PromptAsync("child", "继续", delivery, Token);
            var request = Args(host.Calls.Last()).GetProperty("request");
            Assert.Equal("child", request.GetProperty("childSessionId").GetString());
            Assert.Equal(delivery, request.GetProperty("delivery").GetString());
            Assert.Equal("继续", request.GetProperty("content")[0].GetProperty("text").GetString());
        }
        Assert.NotEqual(Args(host.Calls[0]).GetProperty("request").GetProperty("requestId").GetString(),
            Args(host.Calls[1]).GetProperty("request").GetProperty("requestId").GetString());
        host.Reply = new { accepted = true };
        await client.InterruptAsync("child", Token);
        Assert.Equal("child", Args(host.Calls[2]).GetProperty("childSessionId").GetString());
        host.Reply = new { selected = new { provider = "provider", model = "model" } };
        await client.SelectModelAsync("child", "provider", "model", null, Token);
        Assert.False(Args(host.Calls[3]).GetProperty("request").TryGetProperty("reasoningEffort", out _));
    }
}
