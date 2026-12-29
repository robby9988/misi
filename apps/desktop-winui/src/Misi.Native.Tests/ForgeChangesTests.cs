using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Misi.Native.Core.ForgeChanges;
using Misi.Native.Core.Protocol;
using Xunit;

namespace Misi.Native.Tests;

public sealed class ForgeChangesTests
{
    private sealed class Recorder : HttpMessageHandler
    {
        public List<JsonElement> Calls { get; } = [];
        public object? Value { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls.Add(await request.Content!.ReadFromJsonAsync<JsonElement>(ct));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { result = new { ok = true, value = Value } }),
            };
        }

        public JsonElement Args(int index, string method)
        {
            var call = Calls[index];
            Assert.Equal("forgePanel/" + method, call.GetProperty("method").GetString());
            var args = call.GetProperty("payload").GetProperty("args");
            Assert.Equal("session", args.GetProperty("sessionId").GetString());
            Assert.Equal("binding", args.GetProperty("url").GetString());
            return args;
        }
    }

    [Fact]
    public async Task OperationsBindTheDisplayedRevisionAndKeepDisableMinimal()
    {
        var host = new Recorder();
        using var http = new HttpClient(host);
        using var rpc = new DshRpcClient(new Uri("http://localhost/"), "", http);
        var client = new ForgeChangeClient(rpc, "session", "binding", "head", default);
        await client.AutoMerge("squash");
        await client.AutoMerge(null);
        await client.UpdateBranch("rebase");
        await client.Merge("merge");
        await client.Rerun();
        await client.RequestReview("team", "core");
        await client.Candidates("alice");
        await client.MarkReady();
        await client.Checks();
        Assert.Equal("head", host.Args(0, "setAutoMerge").GetProperty("request").GetProperty("headSha").GetString());
        Assert.Equal("{\"enabled\":false}", host.Args(1, "setAutoMerge").GetProperty("request").GetRawText());
        Assert.Equal("rebase", host.Args(2, "updateBranch").GetProperty("method").GetString());
        Assert.Equal("head", host.Args(3, "merge").GetProperty("headSha").GetString());
        Assert.Equal("head", host.Args(4, "rerunChecks").GetProperty("request").GetProperty("headSha").GetString());
        Assert.Equal("team", host.Args(5, "requestReviews").GetProperty("reviewers")[0].GetProperty("kind").GetString());
        Assert.Equal("alice", host.Args(6, "reviewerCandidates").GetProperty("query").GetString());
        Assert.Equal(2, host.Args(7, "markReady").EnumerateObject().Count());
        Assert.Equal("head", host.Args(8, "changeRequestChecks").GetProperty("headSha").GetString());
    }

    [Fact]
    public async Task CommitRangeAndViewedMarksKeepExactFilePaths()
    {
        var host = new Recorder();
        using var http = new HttpClient(host);
        using var rpc = new DshRpcClient(new Uri("http://localhost/"), "", http);
        var client = new ForgeChangeClient(rpc, "session", "binding", "head", default);
        await client.Commits();
        await client.Diff();
        await client.Diff("a", "b");
        await client.Text("b", "src/原 文");
        await client.SetViewed("src/原 文", true);
        await client.Viewed();
        host.Args(0, "changeRequestCommits");
        Assert.Equal(JsonValueKind.Null, host.Args(1, "changeRequestDiff").GetProperty("commits").ValueKind);
        Assert.Equal("b", host.Args(2, "changeRequestDiff").GetProperty("commits").GetProperty("to").GetString());
        Assert.Equal("b", host.Args(3, "changeRequestText").GetProperty("commit").GetString());
        Assert.Equal("src/原 文", host.Args(4, "setFileViewed").GetProperty("request").GetProperty("path").GetString());
        Assert.True(host.Args(5, "changeRequestViewed").GetProperty("fresh").GetBoolean());
    }

    [Fact]
    public async Task NestedReviewRefusalsRemainFailuresEvenWhenRpcSucceeds()
    {
        var host = new Recorder { Value = new { ok = false, code = "unknown", message = "unconfirmed" } };
        using var http = new HttpClient(host);
        using var rpc = new DshRpcClient(new Uri("http://localhost/"), "", http);
        var client = new ForgeChangeClient(rpc, "session", "binding", "head", default);
        var error = await Assert.ThrowsAsync<RemoteError>(() => client.Submit("approve", ""));
        Assert.Equal("forgePanel/unknown", error.Code);
        await Assert.ThrowsAsync<RemoteError>(() => client.Reply("thread", "reply", true));
        host.Value = new { ok = true };
        await client.Comment(new ForgeLine("file", "L", 2, 4, "note"), true);
        await client.SubmitPending("draft", "comment", "");
        await client.Review();
        Assert.Equal("approve", host.Args(0, "submitReview").GetProperty("request").GetProperty("event").GetString());
        Assert.True(host.Args(1, "changeRequestReviewWrite").GetProperty("write").GetProperty("pending").GetBoolean());
        Assert.Equal(4, host.Args(2, "changeRequestReviewWrite").GetProperty("write").GetProperty("comment").GetProperty("endLine").GetInt32());
        Assert.Equal("draft", host.Args(3, "changeRequestReviewWrite").GetProperty("write").GetProperty("review").GetString());
        Assert.True(host.Args(4, "changeRequestReview").GetProperty("fresh").GetBoolean());
    }

    [Theory]
    [InlineData("same", false)]
    [InlineData("other", true)]
    public void RunningWorkflowBlocksOnlyItsOwnRerun(string pending, bool allowed)
    {
        var snapshot = JsonSerializer.SerializeToElement(new
        {
            state = "open", canRerunChecks = true,
            checks = new[] { new { state = "failure", rerun = "same" }, new { state = "pending", rerun = pending } },
        });
        Assert.Equal(allowed, ForgeChangeClient.Rerunnable(snapshot));
    }
}
