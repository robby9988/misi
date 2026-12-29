using Misi.Native.Core.Experience;
using Misi.Native.Core.Parity;
using System.Text.Json;
using Misi.Native.Core.Protocol;

namespace Misi.Native.Core.ForgeReview;

public sealed record ReviewRepository(string Host, string Owner, string Name)
{
    public static ReviewRepository? Parse(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var parts = input.Trim().TrimEnd('/').Split('/');
        if (parts.Length < 3 || parts.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException(AppStrings.Current[AppStringKeys.NativeEnterHostOwnerRepositorySuchAsGithub]);
        return new(parts[0], string.Join("/", parts[1..^1]), parts[^1]);
    }
}

public sealed record LineComment(string Path, string Side, int StartLine, int EndLine, string Body);
public sealed record CommitRange(string From, string To);
public sealed record ReviewInbox(JsonElement Lists, int? Count);

public static class ReviewFields
{
    public static JsonElement Part(this JsonElement row, string name) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(name, out var value) ? value : default;

    public static string TextOf(this JsonElement row, string name) => row.Part(name).ToString();
    public static bool Flag(this JsonElement row, string name) => row.Part(name).ValueKind == JsonValueKind.True;
    public static JsonElement.ArrayEnumerator Rows(this JsonElement row, string name) => row.GetProperty(name).EnumerateArray();

    public static void RequireHead(this JsonElement row, string expected)
    {
        if (string.IsNullOrWhiteSpace(expected) || row.TextOf("headSha") != expected)
            throw new RemoteError("forgePanel/stale-head", "Review head changed.");
    }

    public static string Patch(this JsonElement file) => string.Join("\n", file.Rows("hunks").Select(hunk =>
        $"@@ -{hunk.GetProperty("oldStart")},{hunk.GetProperty("oldLines")} +{hunk.GetProperty("newStart")},{hunk.GetProperty("newLines")} @@\n" +
        string.Join("\n", hunk.Rows("lines").Select(line => line.GetString()))));
}

public sealed class ReviewClient(DshRpcClient rpc, RemoteMuxClient mux, CancellationToken token)
{
    private static async Task<JsonElement> Next(MuxStreamHandle stream, CancellationToken ct)
    {
        if (await stream.Reader.WaitToReadAsync(ct) && stream.Reader.TryRead(out var frame))
            return frame.Value.Clone();
        throw new InvalidDataException("Review stream ended.");
    }

    public async Task<ReviewInbox> Inbox(ReviewRepository? repository, bool refresh)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        await using var count = await mux.OpenStreamAsync(RemoteEndpoint.ForgePanel.ReviewCount, new { }, ct);
        await using var lists = await mux.OpenStreamAsync(RemoteEndpoint.ForgePanel.ReviewLists, new { repository }, ct);
        var frame = await Next(lists, ct);
        if (refresh)
        {
            await rpc.CallRawAsync(RemoteEndpoint.ForgePanel.ReviewRefresh, new { }, ct);
            frame = await Next(lists, ct);
        }
        while (frame.GetProperty("reading").GetBoolean()) frame = await Next(lists, ct);
        var total = await Next(count, ct);
        while (count.Reader.TryRead(out var next)) total = next.Value;
        var value = total.GetProperty("reviewRequested");
        return new(frame, value.ValueKind == JsonValueKind.Null ? null : value.GetInt32());
    }

    public Task<MuxStreamHandle> WatchDetail(string url, CancellationToken ct) =>
        mux.OpenStreamAsync(RemoteEndpoint.ForgePanel.ReviewChangeRequest, new { url }, ct);

    public async Task<JsonElement> Detail(MuxStreamHandle stream, string url, bool refresh)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        var frame = await Next(stream, ct);
        var previous = frame.Part("update").TextOf("fetchedAt");
        if (refresh) await rpc.CallRawAsync(RemoteEndpoint.ForgePanel.ReviewPoll, new { url }, ct);
        while (frame.Part("update").ValueKind != JsonValueKind.Object ||
               (refresh && frame.Part("update").TextOf("fetchedAt") == previous))
            frame = await Next(stream, ct);
        if (frame.TextOf("url") != url) throw new InvalidDataException("Unexpected review target.");
        return frame;
    }

    public Task<JsonElement> Description(string url) => rpc.CallRawAsync(RemoteEndpoint.ForgePanel.ReviewDescription, new { url }, token);
    public Task<JsonElement> Activity(string url) => rpc.CallRawAsync(RemoteEndpoint.ForgePanel.ReviewActivity, new { url }, token);
    public Task<JsonElement> Checks(string url, string headSha) =>
        rpc.CallRawAsync(RemoteEndpoint.ForgePanel.ReviewChecks, new { url, headSha }, token);
    public Task<JsonElement> Candidates(string url, string query) =>
        rpc.CallRawAsync(RemoteEndpoint.ForgePanel.ReviewReviewerCandidates, new { url, query }, token);
    public Task<JsonElement> Diff(string url, CommitRange? commits) =>
        rpc.CallRawAsync(RemoteEndpoint.ForgePanel.ReviewDiff, new { url, commits }, token);
    public Task<JsonElement> Commits(string url) => rpc.CallRawAsync(RemoteEndpoint.ForgePanel.ReviewCommits, new { url }, token);
    public Task<string?> FileText(string url, string commit, string path) =>
        rpc.CallAsync<string>(RemoteEndpoint.ForgePanel.ReviewText, new { url, commit, path }, token);
    public Task<JsonElement> Viewed(string url, string headSha) =>
        rpc.CallRawAsync(RemoteEndpoint.ForgePanel.ReviewViewed, new { url, headSha, fresh = true }, token);
    public Task<JsonElement> Threads(string url, string headSha) =>
        rpc.CallRawAsync(RemoteEndpoint.ForgePanel.ReviewThreads, new { url, headSha, fresh = true }, token);

    public Task Comment(string url, string body) => rpc.CallRawAsync(RemoteEndpoint.ForgePanel.ReviewComment, new { url, body }, token);
    public Task Stage(string sessionId, string? url) => rpc.CallRawAsync(RemoteEndpoint.ForgePanel.ReviewStage, new { sessionId, url }, token);
    public Task Ready(string url) => rpc.CallRawAsync(RemoteEndpoint.ForgePanel.ReviewMarkReady, new { url }, token);
    public Task Merge(string url, string method, string headSha) =>
        rpc.CallRawAsync(RemoteEndpoint.ForgePanel.ReviewMerge, new { url, method, headSha }, token);
    public Task UpdateBranch(string url, string method, string headSha) =>
        rpc.CallRawAsync(RemoteEndpoint.ForgePanel.ReviewUpdateBranch, new { url, method, headSha }, token);
    public Task AutoMerge(string url, string? method, string headSha)
    {
        object request = method == null ? new { enabled = false } : new { enabled = true, method, headSha };
        return rpc.CallRawAsync(RemoteEndpoint.ForgePanel.ReviewSetAutoMerge, new { url, request }, token);
    }

    public Task Rerun(string url, string headSha) =>
        rpc.CallRawAsync(RemoteEndpoint.ForgePanel.ReviewRerunChecks, new { url, request = new { headSha } }, token);
    public Task Invite(string url, string login) =>
        rpc.CallRawAsync(RemoteEndpoint.ForgePanel.ReviewRequestReviews, new { url, reviewers = new[] { new { kind = "user", login } } }, token);
    public Task SetViewed(string url, string headSha, string path, bool viewed) =>
        rpc.CallRawAsync(RemoteEndpoint.ForgePanel.ReviewSetViewed, new { url, request = new { path, viewed, headSha } }, token);

    public async Task Write(string url, object write) =>
        CheckResult(await rpc.CallRawAsync(RemoteEndpoint.ForgePanel.ReviewThreadWrite, new { url, write }, token));

    public async Task Submit(string url, object request) =>
        CheckResult(await rpc.CallRawAsync(RemoteEndpoint.ForgePanel.ReviewSubmit, new { url, request }, token));

    public static void CheckResult(JsonElement result)
    {
        if (result.Flag("ok")) return;
        var code = result.TextOf("code") switch
        {
            "stale" => "forgePanel/stale-head",
            "failed" or "unsupported" => "forgePanel/action-failed",
            _ => "forgePanel/action-unknown"
        };
        throw new RemoteError(code, "Review operation was not confirmed.");
    }
}
