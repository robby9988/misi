using Misi.Native.Core.Experience;
using Misi.Native.Core.Parity;
using System.Text.Json;
using Misi.Native.Core.Protocol;

namespace Misi.Native.Core.ForgeLocal;

public sealed record LocalBranch(string Ref, string Name, string? Worktree);
public sealed record LocalCommit(string Sha, string Title, string? Author);
public sealed record LocalHistory(LocalCommit[] Commits, bool Truncated);
public sealed record LocalUndo(string Tree, string[] Paths);

/// <summary>All Git operations run in the Host session. Stream reads release their follower after the requested snapshot.</summary>
public sealed class ForgeLocalClient(DshApiClient api, string sessionId, CancellationToken token)
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    public async Task<JsonElement> PanelAsync()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        await using var stream = await api.Mux.OpenStreamAsync(RemoteEndpoint.ForgePanel.Follow, new { sessionId }, timeout.Token);
        var state = (await stream.Reader.ReadAsync(timeout.Token)).Value;
        // A reopened follower may start with a retained snapshot.
        await api.Rpc.CallRawAsync(RemoteEndpoint.ForgePanel.Refresh, new { sessionId }, timeout.Token);
        while (stream.Reader.TryRead(out var next)) state = next.Value;
        while (state.GetProperty("checkout").GetProperty("state").GetString() == "pending")
            state = (await stream.Reader.ReadAsync(timeout.Token)).Value;
        return state;
    }

    public Task<JsonElement> ReadinessAsync(string forge, string host) =>
        api.Rpc.CallRawAsync(RemoteEndpoint.ForgePanel.HostReadiness, new { forge, host }, token);

    public Task<JsonElement> CleanupAsync(long? revision) =>
        api.Rpc.CallRawAsync(RemoteEndpoint.ForgePanel.WorktreeCleanup, new { sessionId, revision }, token);

    public Task RequestAsync(string? from, string? name) =>
        api.Rpc.CallRawAsync(RemoteEndpoint.ForgePanel.RequestWorktree, new { sessionId, from, name }, token);

    public Task CancelAsync() => api.Rpc.CallRawAsync(RemoteEndpoint.ForgePanel.CancelWorktree, new { sessionId }, token);
    public Task StopAsync() => api.Rpc.CallRawAsync(RemoteEndpoint.ForgePanel.StopCreation, new { sessionId }, token);
    public Task RetryAsync(bool fetch) => api.Rpc.CallRawAsync(RemoteEndpoint.ForgePanel.RetryWorktree, new { sessionId, fetch }, token);
    public Task RestoreAsync() => api.Rpc.CallRawAsync(RemoteEndpoint.ForgePanel.RestoreWorktree, new { sessionId }, token);
    public Task LeaveAsync() => api.Rpc.CallRawAsync(RemoteEndpoint.ForgePanel.ContinueInProject, new { sessionId }, token);

    public async Task<LocalBranch[]> WorktreeBasesAsync(string query)
    {
        var bases = await api.Rpc.CallRawAsync(RemoteEndpoint.ForgePanel.WorktreeBases, new { sessionId, query }, token);
        var current = bases.GetProperty("current");
        var refs = bases.GetProperty("defaults").EnumerateArray()
            .Concat(bases.GetProperty("local").EnumerateArray())
            .Concat(bases.GetProperty("remotes").EnumerateArray().SelectMany(remote => remote.GetProperty("branches").EnumerateArray()));
        if (current.ValueKind == JsonValueKind.Object) refs = refs.Prepend(current);
        return refs.Select(item => item.Deserialize<LocalBranch>(Web)!).DistinctBy(branch => branch.Ref).ToArray();
    }

    public async Task<LocalBranch[]> DiffBasesAsync(string? head, string query)
    {
        var bases = await api.Rpc.CallRawAsync(RemoteEndpoint.ForgePanel.DiffBases, new { sessionId, head, query }, token);
        return bases.GetProperty("local").EnumerateArray().Concat(bases.GetProperty("remote").EnumerateArray())
            .Select(item => item.Deserialize<LocalBranch>(Web)!).ToArray();
    }

    public async Task<LocalHistory> HistoryAsync(string? head, string? @base) =>
        await api.Rpc.CallAsync<LocalHistory>(RemoteEndpoint.ForgePanel.LocalCommits, new { sessionId, head, @base }, token)
            ?? throw new InvalidDataException();

    public async Task<LocalDiff> DiffAsync(LocalScope selection) =>
        await api.Rpc.CallAsync<LocalDiff>(RemoteEndpoint.ForgePanel.LocalDiff, new { sessionId, scope = selection.Request() }, token)
            ?? throw new InvalidDataException();

    public async Task<string> TextAsync(LocalScope selection, string path) =>
        await api.Rpc.CallAsync<string>(RemoteEndpoint.ForgePanel.LocalText, new { sessionId, scope = selection.Request(), path }, token)
            ?? throw new InvalidDataException();

    public async Task<LocalUndo?> WriteAsync(LocalScope scope, string kind, LocalFile[] files)
    {
        var write = scope.Write(kind, files);
        var result = await api.Rpc.CallRawAsync(RemoteEndpoint.ForgePanel.LocalWrite, new { sessionId, write }, token);
        return result.GetProperty("undo").GetString() is string tree ? new(tree, LocalScope.Paths(files)) : null;
    }

    public Task UndoAsync(LocalUndo undo) => api.Rpc.CallRawAsync(RemoteEndpoint.ForgePanel.LocalWrite,
        new { sessionId, write = new { kind = "reindex", undo.Tree, undo.Paths } }, token);

    public async Task<string[]> LensesAsync()
    {
        await using var stream = await api.Mux.OpenStreamAsync(RemoteEndpoint.ForgePanel.Extensions, new { }, token);
        var frame = await stream.Reader.ReadAsync(token);
        return frame.Value.GetProperty("lenses").EnumerateArray().Select(lens => lens.GetProperty("id").GetString()!).ToArray();
    }

    public async Task<Dictionary<string, LensKeep>> FilterAsync(LocalScope selection, LocalDiff diff, string lens, Action<int, int> progress)
    {
        var request = new { source = new { kind = "local", scope = selection.Request() }, version = diff.LensVersion(), lens };
        await using var stream = await api.Mux.OpenStreamAsync(RemoteEndpoint.ForgePanel.ChangesLens, new { sessionId, request }, token);
        await foreach (var frame in stream.Reader.ReadAllAsync(token))
        {
            var item = frame.Value;
            switch (item.GetProperty("kind").GetString())
            {
                case "progress":
                    progress(item.GetProperty("done").GetInt32(), item.GetProperty("total").GetInt32());
                    break;
                case "result":
                    return item.GetProperty("files").Deserialize<Dictionary<string, LensKeep>>(Web) ?? throw new InvalidDataException();
                default: throw new InvalidDataException();
            }
        }
        throw new InvalidDataException(AppStrings.Current[AppStringKeys.NativeFilterResultsInterrupted]);
    }
}
