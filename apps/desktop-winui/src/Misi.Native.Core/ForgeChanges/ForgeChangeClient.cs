using Misi.Native.Core.Parity;
using System.Text.Json;
using Misi.Native.Core.Protocol;

namespace Misi.Native.Core.ForgeChanges;

public sealed record ForgeLine(string Path, string Side, int StartLine, int EndLine, string Body);

/// <summary>Actions address the original session binding even when a snapshot uses a canonical URL.</summary>
public sealed class ForgeChangeClient(DshRpcClient rpc, string sessionId, string url, string headSha, CancellationToken token)
{
    public Task<JsonElement> Checks() =>
        rpc.CallRawAsync(RemoteEndpoint.ForgePanel.ChangeRequestChecks, new { sessionId, url, headSha }, token);

    public Task<JsonElement> Candidates(string query) =>
        rpc.CallRawAsync(RemoteEndpoint.ForgePanel.ReviewerCandidates, new { sessionId, url, query }, token);

    public Task RequestReview(string kind, string login) =>
        rpc.CallRawAsync(RemoteEndpoint.ForgePanel.RequestReviews, new { sessionId, url, reviewers = new[] { new { kind, login } } }, token);

    public Task MarkReady() => rpc.CallRawAsync(RemoteEndpoint.ForgePanel.MarkReady, new { sessionId, url }, token);

    public Task Merge(string method) =>
        rpc.CallRawAsync(RemoteEndpoint.ForgePanel.Merge, new { sessionId, url, method, headSha }, token);

    public Task UpdateBranch(string method) =>
        rpc.CallRawAsync(RemoteEndpoint.ForgePanel.UpdateBranch, new { sessionId, url, method, headSha }, token);

    public Task AutoMerge(string? method)
    {
        object request = method == null ? new { enabled = false } : new { enabled = true, method, headSha };
        return rpc.CallRawAsync(RemoteEndpoint.ForgePanel.SetAutoMerge, new { sessionId, url, request }, token);
    }

    public Task Rerun() =>
        rpc.CallRawAsync(RemoteEndpoint.ForgePanel.RerunChecks, new { sessionId, url, request = new { headSha } }, token);

    public Task<JsonElement> Commits() =>
        rpc.CallRawAsync(RemoteEndpoint.ForgePanel.ChangeRequestCommits, new { sessionId, url }, token);

    public Task<JsonElement> Diff(string? from = null, string? to = null)
    {
        if ((from == null) != (to == null)) throw new ArgumentException("Missing commit range endpoint.");
        var commits = from == null ? null : new { from, to };
        return rpc.CallRawAsync(RemoteEndpoint.ForgePanel.ChangeRequestDiff, new { sessionId, url, commits }, token);
    }

    public Task<JsonElement> Text(string commit, string path) =>
        rpc.CallRawAsync(RemoteEndpoint.ForgePanel.ChangeRequestText, new { sessionId, url, commit, path }, token);

    public Task<JsonElement> Viewed() =>
        rpc.CallRawAsync(RemoteEndpoint.ForgePanel.ChangeRequestViewed, new { sessionId, url, headSha, fresh = true }, token);

    public Task SetViewed(string path, bool viewed) =>
        rpc.CallRawAsync(RemoteEndpoint.ForgePanel.SetFileViewed, new { sessionId, url, request = new { headSha, path, viewed } }, token);

    public Task<JsonElement> Review() =>
        rpc.CallRawAsync(RemoteEndpoint.ForgePanel.ChangeRequestReview, new { sessionId, url, headSha, fresh = true }, token);

    public Task Submit(string verdict, string body) =>
        SubmitRequest(new { headSha, kind = "review", @event = verdict, body, comments = Array.Empty<ForgeLine>() });

    public Task Comment(ForgeLine comment, bool pending) => pending
        ? Write(new { headSha, kind = "add-pending", comment })
        : SubmitRequest(new { headSha, kind = "comment", comment });

    public Task Reply(string thread, string body, bool pending) =>
        Write(new { headSha, kind = "reply", thread, body, pending });

    public Task Resolve(string thread, bool resolved) => Write(new { headSha, kind = "resolve", thread, resolved });

    public Task Edit(string comment, string body) => Write(new { headSha, kind = "edit-comment", comment, body });

    public Task Delete(string comment) => Write(new { headSha, kind = "delete-comment", comment });

    public Task SubmitPending(string review, string verdict, string body) =>
        Write(new { headSha, kind = "submit-pending", review, @event = verdict, body });

    public Task Discard(string review) => Write(new { headSha, kind = "discard-pending", review });

    private async Task Write(object write) =>
        CheckResult(await rpc.CallRawAsync(RemoteEndpoint.ForgePanel.ChangeRequestReviewWrite, new { sessionId, url, write }, token));

    private async Task SubmitRequest(object request) =>
        CheckResult(await rpc.CallRawAsync(RemoteEndpoint.ForgePanel.SubmitReview, new { sessionId, url, request }, token));

    private static void CheckResult(JsonElement result)
    {
        if (!result.GetProperty("ok").GetBoolean())
            throw new RemoteError("forgePanel/" + result.GetProperty("code").GetString(), "Review was not confirmed.");
    }

    public static bool Rerunnable(JsonElement snapshot)
    {
        if (snapshot.GetProperty("state").GetString() != "open" || !snapshot.GetProperty("canRerunChecks").GetBoolean())
            return false;
        var checks = snapshot.GetProperty("checks").EnumerateArray();
        var running = checks.Where(c => c.GetProperty("state").GetString() == "pending")
            .Select(c => c.GetProperty("rerun").GetString()).ToHashSet();
        return checks.Any(c => c.GetProperty("state").GetString() == "failure" &&
            c.GetProperty("rerun").GetString() is string id && !running.Contains(id));
    }
}
