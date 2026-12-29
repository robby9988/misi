using System.Net.Http.Json;
using System.Text.Json;
using Misi.Native.Core.ForgeReview;
using Misi.Native.Core.Protocol;
using Xunit;

namespace Misi.Native.Tests;

public sealed class ForgeReviewTests
{
    [Fact]
    public void RepositoryPreservesNestedGroups()
    {
        Assert.Null(ReviewRepository.Parse("  "));
        Assert.Equal(new ReviewRepository("git.example", "group/sub", "repo"),
            ReviewRepository.Parse(" git.example/group/sub/repo/ "));
        Assert.Throws<ArgumentException>(() => ReviewRepository.Parse("git.example/repo"));
        Assert.Throws<ArgumentException>(() => ReviewRepository.Parse("git.example//repo"));
    }

    [Theory]
    [InlineData("stale", "forgePanel/stale-head")]
    [InlineData("unknown", "forgePanel/action-unknown")]
    [InlineData("failed", "forgePanel/action-failed")]
    [InlineData("unsupported", "forgePanel/action-failed")]
    public void RejectedWritesKeepTheirFailureCategory(string code, string expected)
    {
        var result = JsonSerializer.SerializeToElement(new { ok = false, code });
        Assert.Equal(expected, Assert.Throws<RemoteError>(() => ReviewClient.CheckResult(result)).Code);
    }

    [Fact]
    public void MissingAcknowledgmentAndDifferentHeadPreventSuccess()
    {
        var row = JsonSerializer.SerializeToElement(new { headSha = "new" });
        Assert.Equal("forgePanel/action-unknown", Assert.Throws<RemoteError>(() => ReviewClient.CheckResult(row)).Code);
        Assert.Equal("forgePanel/stale-head", Assert.Throws<RemoteError>(() => row.RequireHead("old")).Code);
        row.RequireHead("new");
        Assert.Empty(row.Part("missing").TextOf("login"));
        ReviewClient.CheckResult(JsonSerializer.SerializeToElement(new { ok = true }));
    }

    [Fact]
    public void PatchKeepsContextAndMissingNewlineMarker()
    {
        var file = JsonSerializer.SerializeToElement(new
        {
            hunks = new[] { new { oldStart = 3, oldLines = 2, newStart = 3, newLines = 2,
                lines = new[] { " context", "-before", "+after", "\\ No newline at end of file" } } }
        });
        Assert.Equal("@@ -3,2 +3,2 @@\n context\n-before\n+after\n\\ No newline at end of file", file.Patch());
    }

    private sealed class Capture : HttpMessageHandler
    {
        public JsonElement Args { get; private set; }
        public string Endpoint { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var envelope = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            Endpoint = envelope.TextOf("method");
            Assert.Equal("/api/" + Endpoint, request.RequestUri!.AbsolutePath);
            Args = envelope.GetProperty("payload").GetProperty("args");
            throw new HttpRequestException("Stopped before dispatch.");
        }
    }

    [Fact]
    public async Task RpcUsesHostArgumentNamesAndExplicitNulls()
    {
        var capture = new Capture();
        using var http = new HttpClient(capture);
        var host = new Uri("http://localhost/");
        using var rpc = new DshRpcClient(host, "", http);
        await using var mux = new RemoteMuxClient(host, "");
        var api = new ReviewClient(rpc, mux, CancellationToken.None);
        const string url = "https://git.example/group/project/pull/5";
        async Task Check(string method, Task call, object args)
        {
            await Assert.ThrowsAsync<HttpRequestException>(() => call);
            Assert.Equal("forgePanel/" + method, capture.Endpoint);
            Assert.Equal(JsonSerializer.Serialize(args), capture.Args.GetRawText());
        }
        const string headSha = "abcdef";
        await Check("reviewStage", api.Stage("task", null), new { sessionId = "task", url = (string?)null });
        await Check("reviewDiff", api.Diff(url, null), new { url, commits = (object?)null });
        await Check("reviewDiff", api.Diff(url, new("a", "b")), new { url, commits = new { from = "a", to = "b" } });
        await Check("reviewViewed", api.Viewed(url, headSha), new { url, headSha, fresh = true });
        await Check("reviewThreads", api.Threads(url, headSha), new { url, headSha, fresh = true });
        await Check("reviewSetViewed", api.SetViewed(url, headSha, "file", true), new { url, request = new { path = "file", viewed = true, headSha } });
        await Check("reviewMerge", api.Merge(url, "merge", headSha), new { url, method = "merge", headSha });
        await Check("reviewSetAutoMerge", api.AutoMerge(url, null, headSha), new { url, request = new { enabled = false } });
        await Check("reviewSetAutoMerge", api.AutoMerge(url, "squash", headSha), new { url, request = new { enabled = true, method = "squash", headSha } });
        await Check("reviewRequestReviews", api.Invite(url, "alex"), new { url, reviewers = new[] { new { kind = "user", login = "alex" } } });
        var write = new { kind = "resolve", thread = "t", resolved = true, headSha };
        await Check("reviewThreadWrite", api.Write(url, write), new { url, write });
        await Check("reviewSubmit", api.Submit(url, new { kind = "comment", headSha, comment = new LineComment("file", "R", 1, 1, "text") }),
            new { url, request = new { kind = "comment", headSha, comment = new { path = "file", side = "R", startLine = 1, endLine = 1, body = "text" } } });
    }
}
