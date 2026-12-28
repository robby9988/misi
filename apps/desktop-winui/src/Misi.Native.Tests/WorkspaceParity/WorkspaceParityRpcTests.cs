using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Misi.Native.Core.Host;
using Misi.Native.Core.Protocol;
using Misi.Native.Core.WorkspaceParity;
using Xunit;

namespace Misi.Native.Tests;

public sealed class WorkspaceParityRpcTests
{
    private static JsonElement Json(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static int GetFreePort()
    {
        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        return ((IPEndPoint)tcp.LocalEndpoint).Port;
    }

    private static object Ok(string rpcId, object value)
        => new { type = "server-response", rpcId, result = new { ok = true, value } };

    private static object Fail(string rpcId, string code, string message)
        => new { type = "server-response", rpcId, result = new { ok = false, error = new { code, message, details = new { } } } };

    private sealed record Captured(string Method, string ArgsJson);

    private static object WorkspaceJson(string id, params string[] sessionIds) => new
    {
        workspaceId = id, title = $"ws-{id}", path = $"C:/ws-{id}",
        sessionIds = sessionIds, createdAt = "2026-01-01T00:00:00Z", updatedAt = "2026-01-02T00:00:00Z",
    };

    [Fact]
    public async Task Client_SendsExactWorkspaceAndSessionWirePayloads()
    {
        var secret = HostSecret.Generate();
        var port = GetFreePort();
        var prefix = $"http://127.0.0.1:{port}/";
        using var listener = StartListener(prefix);
        using var serverCts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var captured = new List<Captured>();

        var serverTask = Task.Run(async () =>
        {
            while (!serverCts.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try { ctx = await listener.GetContextAsync().WaitAsync(serverCts.Token); }
                catch { break; }

                var cookie = ctx.Request.Headers["Cookie"] ?? "";
                if (!cookie.Contains($"{HostSecret.CookieName}={secret}", StringComparison.Ordinal))
                {
                    ctx.Response.StatusCode = 401;
                    ctx.Response.Close();
                    continue;
                }

                var body = await ReadBodyAsync(ctx);
                using var reqDoc = JsonDocument.Parse(body);
                var rpcId = reqDoc.RootElement.GetProperty("rpcId").GetString()!;
                var method = reqDoc.RootElement.GetProperty("method").GetString()!;
                var args = reqDoc.RootElement.GetProperty("payload").GetProperty("args");
                lock (captured) captured.Add(new Captured(method, args.GetRawText()));

                object resp = method switch
                {
                    "workspace/create" => args.GetProperty("request").GetProperty("path").GetString() == "C:/bad"
                        ? Fail(rpcId, "workspace/invalid-path", "bad path")
                        : Ok(rpcId, new { workspace = WorkspaceJson("w1", "s1"), created = true }),
                    "workspace/rename" => Ok(rpcId, new { workspace = WorkspaceJson("w1") }),
                    "workspace/delete" => Ok(rpcId, new { deleted = true }),
                    "workspace/insertBefore" => Ok(rpcId, new { workspaceIds = new[] { "w2", "w1" } }),
                    "workspace/insertSessionBefore" => Ok(rpcId, new { workspace = WorkspaceJson("w1", "s2", "s1") }),
                    "workspace/archiveSession" => args.GetProperty("request").GetProperty("sessionId").GetString() == "active-id"
                        ? Fail(rpcId, "workspace/session-active", "still running")
                        : Ok(rpcId, new { archivedSessionIds = new[] { "s1" } }),
                    "workspace/unarchiveSession" => Ok(rpcId, new { archivedSessionIds = Array.Empty<string>() }),
                    "workspace/pinSession" => Ok(rpcId, new { pinnedSessionIds = new[] { "s1" } }),
                    "workspace/unpinSession" => Ok(rpcId, new { pinnedSessionIds = Array.Empty<string>() }),
                    "session/list" => Ok(rpcId, new
                    {
                        items = new object[]
                        {
                            new
                            {
                                sessionId = "s1", cwd = "C:/repo", updatedAt = 1735689600000L,
                                running = false, blank = false, agentAvailable = true, origin = "user",
                                projections = new { kind = "sequenced", asOfSeq = 3, values = new { title = "修复登录" } },
                            },
                        },
                    }),
                    "session/search" => Ok(rpcId, new { items = new[] { new { sessionId = "s1", snippet = "…登录…" } }, hasMore = true }),
                    "session/create" => Ok(rpcId, new { sessionId = "s-new" }),
                    "session/rename" => Ok(rpcId, new { title = "新标题" }),
                    "session/fork" => Ok(rpcId, new { sessionId = "s-fork" }),
                    "session/openWorkspacePath" => Ok(rpcId, new { opened = true }),
                    "workspaceFiles/list" => Ok(rpcId, new
                    {
                        path = "src", truncated = false,
                        entries = new object[] { new { name = "a.ts", type = "file", size = 10 }, new { name = "lib", type = "directory" } },
                    }),
                    "workspaceFiles/read" => Ok(rpcId, new
                    {
                        absolutePath = "C:/repo/src/a.ts", version = "v1", bytes = 32,
                        offset = 1, text = "hello", lines = 1, eof = true,
                    }),
                    "workspaceFiles/search" => Ok(rpcId, new { matches = new[] { new { path = "src/a.ts", type = "file" } }, truncated = false, incomplete = false }),
                    _ => Fail(rpcId, "gateway/not-found", "unknown"),
                };

                var bytes = JsonSerializer.SerializeToUtf8Bytes(resp);
                ctx.Response.ContentType = "application/json";
                await ctx.Response.OutputStream.WriteAsync(bytes);
                ctx.Response.Close();
            }
        });

        string LastArgs(string method)
        {
            lock (captured)
            {
                for (var i = captured.Count - 1; i >= 0; i--)
                {
                    if (captured[i].Method == method) return captured[i].ArgsJson;
                }
            }

            throw new InvalidOperationException($"no captured request for {method}");
        }

        using var rpc = new DshRpcClient(new Uri(prefix), secret);
        var client = new WorkspaceParityClient(rpc, new RemoteMuxClient(new Uri(prefix), secret));

        var created = await client.CreateWorkspaceAsync("C:/repo");
        Assert.True(created.Created);
        Assert.Equal("w1", created.Workspace.WorkspaceId);
        var createArgs = Json(LastArgs("workspace/create"));
        Assert.Equal("C:/repo", createArgs.GetProperty("request").GetProperty("path").GetString());

        var bad = await Assert.ThrowsAsync<RemoteError>(() => client.CreateWorkspaceAsync("C:/bad"));
        Assert.Equal("workspace/invalid-path", bad.Code);
        Assert.Equal("目录不存在或无法用作工作区", WorkspaceParityErrors.Describe(bad, "失败"));

        await client.RenameWorkspaceAsync("w1", "新名");
        var renameArgs = Json(LastArgs("workspace/rename"));
        Assert.Equal("w1", renameArgs.GetProperty("request").GetProperty("workspaceId").GetString());
        Assert.Equal("新名", renameArgs.GetProperty("request").GetProperty("title").GetString());

        await client.DeleteWorkspaceAsync("w1");
        Assert.Equal("w1", Json(LastArgs("workspace/delete")).GetProperty("request").GetProperty("workspaceId").GetString());

        var order = await client.InsertWorkspaceBeforeAsync("w1", null);
        Assert.Equal(["w2", "w1"], order);
        var insertArgs = Json(LastArgs("workspace/insertBefore"));
        Assert.Equal("w1", insertArgs.GetProperty("request").GetProperty("workspaceId").GetString());
        Assert.False(insertArgs.GetProperty("request").TryGetProperty("beforeWorkspaceId", out _));
        await client.InsertWorkspaceBeforeAsync("w1", "w2");
        Assert.Equal("w2", Json(LastArgs("workspace/insertBefore"))
            .GetProperty("request").GetProperty("beforeWorkspaceId").GetString());

        var inserted = await client.InsertSessionBeforeAsync("w1", "s1", null);
        Assert.Equal(["s2", "s1"], inserted.SessionIds);
        var sessionInsertArgs = Json(LastArgs("workspace/insertSessionBefore")).GetProperty("request");
        Assert.Equal("w1", sessionInsertArgs.GetProperty("workspaceId").GetString());
        Assert.Equal("s1", sessionInsertArgs.GetProperty("sessionId").GetString());
        Assert.False(sessionInsertArgs.TryGetProperty("beforeSessionId", out _));

        var archived = await client.ArchiveSessionAsync("s1", stopActivity: false);
        Assert.Equal(["s1"], archived);
        var archiveArgs = Json(LastArgs("workspace/archiveSession")).GetProperty("request");
        Assert.Equal("s1", archiveArgs.GetProperty("sessionId").GetString());
        Assert.False(archiveArgs.TryGetProperty("stopActivity", out _));

        var activeError = await Assert.ThrowsAsync<RemoteError>(() => client.ArchiveSessionAsync("active-id", stopActivity: true));
        Assert.Equal("workspace/session-active", activeError.Code);
        Assert.True(WorkspaceParityErrors.IsSessionActive(activeError));
        Assert.True(Json(LastArgs("workspace/archiveSession")).GetProperty("request")
            .TryGetProperty("stopActivity", out var stop) && stop.GetBoolean());

        Assert.Empty(await client.UnarchiveSessionAsync("s1"));
        Assert.Equal("s1", Json(LastArgs("workspace/unarchiveSession")).GetProperty("request").GetProperty("sessionId").GetString());
        Assert.Equal(["s1"], await client.PinSessionAsync("s1"));
        Assert.Empty(await client.UnpinSessionAsync("s1"));

        var sessions = await client.ListSessionsAsync();
        Assert.Single(sessions);
        Assert.Equal("s1", sessions[0].SessionId);
        Assert.Equal("修复登录", sessions[0].Title);
        var listArgs = Json(LastArgs("session/list"));
        Assert.True(listArgs.TryGetProperty("_request", out _));

        var search = await client.SearchSessionsAsync("登录");
        Assert.True(search.HasMore);
        Assert.Equal("…登录…", search.Items[0].Snippet);
        Assert.Equal("登录", Json(LastArgs("session/search")).GetProperty("request").GetProperty("query").GetString());

        Assert.Equal("s-new", await client.CreateSessionAsync("w1"));
        Assert.Equal("w1", Json(LastArgs("session/create")).GetProperty("request").GetProperty("workspaceId").GetString());

        Assert.Equal("新标题", await client.RenameSessionAsync("s1", "新标题"));
        var renameSessionArgs = Json(LastArgs("session/rename")).GetProperty("request");
        Assert.Equal("s1", renameSessionArgs.GetProperty("sessionId").GetString());
        Assert.Equal("新标题", renameSessionArgs.GetProperty("title").GetString());

        Assert.Equal("s-fork", await client.ForkSessionAsync("s1"));
        Assert.Equal("s1", Json(LastArgs("session/fork")).GetProperty("request").GetProperty("sessionId").GetString());

        await client.OpenWorkspacePathAsync("C:/repo/a.txt", reveal: true);
        var openArgs = Json(LastArgs("session/openWorkspacePath")).GetProperty("request");
        Assert.Equal("C:/repo/a.txt", openArgs.GetProperty("path").GetString());
        Assert.Equal("reveal", openArgs.GetProperty("action").GetString());

        var listing = await client.ListFilesAsync("s1", "src");
        Assert.Equal(2, listing.Entries.Count);
        var listFilesArgs = Json(LastArgs("workspaceFiles/list"));
        Assert.Equal("s1", listFilesArgs.GetProperty("workspaceFileScopeId").GetString());
        Assert.Equal("src", listFilesArgs.GetProperty("path").GetString());

        var text = await client.ReadFileAsync("s1", "src/a.ts");
        Assert.Equal("hello", text.Text);
        Assert.True(text.Eof);
        var readArgs = Json(LastArgs("workspaceFiles/read"));
        Assert.Equal("s1", readArgs.GetProperty("workspaceFileScopeId").GetString());
        Assert.Equal("src/a.ts", readArgs.GetProperty("path").GetString());
        Assert.True(readArgs.TryGetProperty("range", out var range) && range.ValueKind == JsonValueKind.Object);

        var fileSearch = await client.SearchFilesAsync("s1", new WorkspaceParityFileSearchRequest(
            Query: "a.ts", ExcludedPaths: ["node_modules", "dist"], IncludeHidden: false, RespectGitignore: true));
        Assert.Single(fileSearch.Matches);
        var searchArgs = Json(LastArgs("workspaceFiles/search"));
        Assert.Equal("s1", searchArgs.GetProperty("workspaceFileScopeId").GetString());
        var searchRequest = searchArgs.GetProperty("request");
        Assert.Equal("a.ts", searchRequest.GetProperty("query").GetString());
        Assert.Equal(["node_modules", "dist"], searchRequest.GetProperty("excludedPaths").EnumerateArray().Select(e => e.GetString()));
        Assert.False(searchRequest.GetProperty("includeHidden").GetBoolean());
        Assert.True(searchRequest.GetProperty("respectGitignore").GetBoolean());

        await serverCts.CancelAsync();
        await serverTask;
    }

    [Fact]
    public async Task Client_PropagatesCancellationBeforeSending()
    {
        using var rpc = new DshRpcClient(new Uri("http://127.0.0.1:9/"), HostSecret.Generate());
        var client = new WorkspaceParityClient(rpc, new RemoteMuxClient(new Uri("http://127.0.0.1:9/"), HostSecret.Generate()));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.ListSessionsAsync(cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.CreateWorkspaceAsync("C:/x", cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.SearchSessionsAsync("q", cts.Token));
    }

    private static HttpListener StartListener(string prefix)
    {
        var listener = new HttpListener();
        listener.Prefixes.Add(prefix);
        listener.Start();
        return listener;
    }

    private static async Task<string> ReadBodyAsync(HttpListenerContext ctx)
    {
        using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
        return await reader.ReadToEndAsync();
    }
}
