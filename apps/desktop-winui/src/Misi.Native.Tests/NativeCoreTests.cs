using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Misi.Native.Core.Parity;
using Misi.Native.Core.Host;
using Misi.Native.Core.Interaction;
using Misi.Native.Core.Protocol;
using Misi.Native.Core.Rendering;
using Xunit;

namespace Misi.Native.Tests;

public sealed class NativeCoreTests
{
    [Fact]
    public void GeneratedTargetsCoverEveryCatalogMethodOnce()
    {
        var targets = typeof(RemoteEndpoint).GetNestedTypes()
            .SelectMany(service => service.GetFields())
            .Select(field => Assert.IsType<RemoteEndpoint>(field.GetValue(null)))
            .ToDictionary(target => target.Name);

        Assert.NotEmpty(targets);
        Assert.Equal(RemoteCatalog.Methods.Count, targets.Count);
        foreach (var (name, method) in RemoteCatalog.Methods)
            Assert.Equal(method.Mode, targets[name].Mode);
        Assert.Throws<KeyNotFoundException>(() => RemoteCatalog.Require("unknown/method"));
    }

    [Fact]
    public async Task WrongModeFailsBeforeHttpOrWebSocketTraffic()
    {
        var origin = new Uri("http://localhost/");
        using var rpc = new DshRpcClient(origin, HostSecret.Generate());
        await using var mux = new RemoteMuxClient(origin, HostSecret.Generate());
        var httpError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            rpc.CallAsync<JsonElement>(RemoteEndpoint.Session.Follow, new { }));
        Assert.Contains("session/follow", httpError.Message);
        var streamError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            mux.OpenStreamAsync(RemoteEndpoint.Session.List, new { }));
        Assert.Contains("session/list", streamError.Message);
    }

    [Fact]
    public void HostSecret_GeneratesValid43CharBase64Url()
    {
        for (var i = 0; i < 32; i++)
        {
            var secret = HostSecret.Generate();
            Assert.Equal(43, secret.Length);
            Assert.True(HostSecret.IsValid(secret));
        }

        Assert.False(HostSecret.IsValid(null));
        Assert.False(HostSecret.IsValid("short"));
        Assert.False(HostSecret.IsValid(new string('A', 42) + "="));
        Assert.False(HostSecret.IsValid(new string('!', 43)));
    }

    [Fact]
    public void TranscriptParser_SplitsMarkdownCodeAndUnifiedDiff()
    {
        const string md = """
        # Summary

        Updated `resolver.ts` to skip redundant scans.

        ```csharp
        Console.WriteLine("hello");
        ```

        ```diff
        --- a/foo.ts
        +++ b/foo.ts
        @@ -1,2 +1,2 @@
        -oldLine()
        +newLine()
         kept()
        ```
        """;

        var blocks = TranscriptParser.ParseMarkdown(md);
        Assert.Equal(4, blocks.Count);
        var heading = Assert.IsType<HeadingBlock>(blocks[0]);
        Assert.Equal(1, heading.Level);
        Assert.Equal("Summary", heading.Text);

        Assert.IsType<ParagraphBlock>(blocks[1]);
        var code = Assert.IsType<CodeBlock>(blocks[2]);
        Assert.Equal("csharp", code.Language);
        Assert.Contains("Console.WriteLine", code.Code);

        var diff = Assert.IsType<DiffBlock>(blocks[3]);
        Assert.Contains(diff.Lines, l => l.Kind == DiffLineKind.Removed && l.Text == "-oldLine()");
        Assert.Contains(diff.Lines, l => l.Kind == DiffLineKind.Added && l.Text == "+newLine()");
        Assert.Contains(diff.Lines, l => l.Kind == DiffLineKind.HunkHeader);
    }

    [Fact]
    public void TranscriptParser_FoldsStreamingEventsAndToolCalls()
    {
        var messages = new List<NativeConversationMessage>();
        var envelopes = new[]
        {
            """{"type":"user/message","data":{"content":[{"type":"text","text":"Check status"}]}}""",
            """{"type":"assistant/delta","data":{"thinking":"Need to run git status","text":"Checking..."}}""",
            """{"type":"tool/call","data":{"id":"c1","name":"shell","arguments":{"cmd":"git status"}}}""",
            """{"type":"tool/result","data":{"callId":"c1","content":[{"type":"text","text":"clean"}]}}""",
            """{"type":"turn/end","data":{}}""",
        };

        foreach (var json in envelopes)
        {
            using var doc = JsonDocument.Parse(json);
            TranscriptParser.ApplySessionEvent(messages, doc.RootElement);
        }

        Assert.Equal(2, messages.Count);
        Assert.Equal(MessageRole.User, messages[0].Role);
        Assert.Equal("Check status", messages[0].RawText);

        var assistant = messages[1];
        Assert.Equal(MessageRole.Assistant, assistant.Role);
        Assert.False(assistant.IsStreaming);
        Assert.Equal("Need to run git status", assistant.ThinkingText);
        Assert.Equal("Checking...", assistant.RawText);
        var tool = Assert.Single(assistant.ToolCalls);
        Assert.True(tool.IsCompleted);
        Assert.False(tool.IsError);
        Assert.Equal("clean", tool.OutputPreview);
    }

    [Fact]
    public async Task RpcAndMuxClients_RoundTripAgainstLoopbackMockHost()
    {
        var secret = HostSecret.Generate();
        var port = GetFreePort();
        var prefix = $"http://127.0.0.1:{port}/";
        using var listener = new HttpListener();
        listener.Prefixes.Add(prefix);
        listener.Start();

        using var serverCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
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

                if (ctx.Request.IsWebSocketRequest && ctx.Request.Url?.AbsolutePath == "/api/remote.mux")
                {
                    var wsCtx = await ctx.AcceptWebSocketAsync(null);
                    _ = HandleMockMuxAsync(wsCtx.WebSocket, serverCts.Token);
                    continue;
                }

                using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                var reqBody = await reader.ReadToEndAsync();
                using var reqDoc = JsonDocument.Parse(reqBody);
                var rpcId = reqDoc.RootElement.GetProperty("rpcId").GetString()!;
                var method = reqDoc.RootElement.GetProperty("method").GetString()!;

                object resp = method switch
                {
                    "commands/execute" or "liveshareShares/updatePermissions" or "connectors/saveServer" => new
                    {
                        type = "server-response",
                        rpcId,
                        result = new { ok = true, value = reqDoc.RootElement.GetProperty("payload").GetProperty("args") },
                    },
                    "session/list" => new
                    {
                        type = "server-response",
                        rpcId,
                        result = new
                        {
                            ok = true,
                            value = new
                            {
                                items = new[]
                                {
                                    new { sessionId = "sess-1", updatedAt = 1700000000L, running = false, blank = false, cwd = "C:\\repo" },
                                },
                            },
                        },
                    },
                    _ => new
                    {
                        type = "server-response",
                        rpcId,
                        result = new { ok = false, error = new { code = "gateway/not-found", message = "unknown", details = new { } } },
                    },
                };

                var bytes = JsonSerializer.SerializeToUtf8Bytes(resp);
                ctx.Response.ContentType = "application/json";
                await ctx.Response.OutputStream.WriteAsync(bytes);
                ctx.Response.Close();
            }
        });

        var baseUri = new Uri(prefix);
        using var rpc = new DshRpcClient(baseUri, secret);
        await using var mux = new RemoteMuxClient(baseUri, secret);
        var api = new DshApiClient(rpc, mux);

        var ready = await mux.ConnectAsync();
        Assert.Equal("client-mock-1", ready.ClientId);
        Assert.Equal("C:\\Users\\mock", ready.HostHome);

        var sessions = await api.ListSessionsAsync();
        var session = Assert.Single(sessions);
        Assert.Equal("sess-1", session.SessionId);

        await using var follow = await api.FollowWorkspacesAsync();
        var frame = await follow.Reader.ReadAsync();
        Assert.Equal("baseline", frame.Value.GetProperty("type").GetString());

        var management = new ManagementClient(api, session.SessionId);
        var command = await management.ExecuteCommandAsync("/help", serverCts.Token);
        Assert.Equal("sess-1", command.GetProperty("agentId").GetString());
        Assert.Equal("/help", command.GetProperty("line").GetString());
        Assert.Empty(command.GetProperty("submittedAttachments").EnumerateArray());

        var mode = await management.SetShareModeAsync("share", "view", serverCts.Token);
        var permissions = mode.GetProperty("request");
        Assert.Equal("share", permissions.GetProperty("shareId").GetString());
        Assert.Equal("view", permissions.GetProperty("sessionMode").GetString());
        Assert.False(permissions.TryGetProperty("allowsFork", out _));
        var fork = await management.SetShareForkAsync("share", false, serverCts.Token);
        Assert.False(fork.GetProperty("request").GetProperty("allowsFork").GetBoolean());
        Assert.False(fork.GetProperty("request").TryGetProperty("sessionMode", out _));

        var server = await management.SaveHttpServerAsync("local", "http://localhost/", "rev", serverCts.Token);
        Assert.Equal("rev", server.GetProperty("revision").GetString());
        Assert.Equal("streamable-http", server.GetProperty("draft").GetProperty("transport").GetString());

        var err = await Assert.ThrowsAsync<RemoteError>(() => rpc.CallRawAsync(RemoteEndpoint.Session.Create, new { }));
        Assert.Equal("gateway/not-found", err.Code);

        await serverCts.CancelAsync();
        listener.Stop();
        await serverTask;
    }

    [Fact]
    public async Task ReconnectUsesFreshEventsAndSessionSnapshotAfterPeerClose()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        var origin = new Uri($"http://127.0.0.1:{GetFreePort()}/");
        using var listener = new HttpListener();
        listener.Prefixes.Add(origin.AbsoluteUri);
        listener.Start();
        await using var mux = new RemoteMuxClient(origin, HostSecret.Generate());
        using var rpc = new DshRpcClient(origin, HostSecret.Generate());
        var api = new DshApiClient(rpc, mux);
        var questions = new UserQuestionClient(api);
        var deliveries = System.Threading.Channels.Channel.CreateUnbounded<RemoteWaterfallRequest>();
        mux.WaterfallRequested += delivery => deliveries.Writer.TryWrite(delivery);
        var cancelled = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        mux.WaterfallCancelled += id => cancelled.TrySetResult(id);
        for (var generation = 0; generation < 2; generation++)
        {
            var connecting = mux.ConnectAsync(ct);
            var request = await listener.GetContextAsync().WaitAsync(ct);
            using var peer = (await request.AcceptWebSocketAsync(null)).WebSocket;
            var events = await ReadOpenAsync(peer, "$events", ct);
            var ready = new { type = "ready", clientId = generation.ToString(), host = new { home = "" } };
            await peer.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new { type = "item", streamId = events, value = ready }),
                WebSocketMessageType.Text, true, ct);
            Assert.Equal(generation.ToString(), (await connecting).ClientId);

            await using var follow = await api.FollowSessionAsync("one", ct);
            var streamId = await ReadOpenAsync(peer, "session/follow", ct);
            var snapshot = new { type = "snapshot", cursor = generation };
            await peer.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new { type = "item", streamId, value = snapshot }),
                WebSocketMessageType.Text, true, ct);
            Assert.Equal(generation, (await follow.Reader.ReadAsync(ct)).Value.GetProperty("cursor").GetInt32());
            var waterfall = new
            {
                type = "waterfall", @event = "user-questions/request", eventId = "delivery", agentId = "one",
                request = new { questions = new[] { new { id = "q1", question = "Where?" } }, wait = new { callId = "call", timed = true } },
            };
            await peer.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new { type = "item", streamId = events, value = waterfall }),
                WebSocketMessageType.Text, true, ct);
            var delivery = await deliveries.Reader.ReadAsync(ct);
            Assert.True(delivery.IsQuestion);
            var wait = UserQuestionClient.ReadRequest(delivery).Wait!;
            var claim = questions.AttachWaitAsync(delivery.AgentId, wait.CallId, ct);
            var claimId = await ReadOpenAsync(peer, "userQuestions/attachWait", ct);
            await peer.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new
            {
                type = "item", streamId = claimId, value = new { remainingMs = 60000 },
            }), WebSocketMessageType.Text, true, ct);
            if (generation == 1)
            {
                await peer.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new
                {
                    type = "item", streamId = events, value = new { type = "cancel", eventId = "delivery" },
                }), WebSocketMessageType.Text, true, ct);
                Assert.Equal("delivery", await cancelled.Task.WaitAsync(ct));
                await peer.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new { type = "end", streamId = claimId }),
                    WebSocketMessageType.Text, true, ct);
                await claim;
            }
            await peer.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "test", ct);
            await Assert.ThrowsAsync<RemoteError>(() => follow.Reader.Completion.WaitAsync(ct));
            if (generation == 0) await Assert.ThrowsAsync<RemoteError>(() => claim);
            Assert.False(mux.IsConnected);
        }
    }

    private static async Task<string> ReadOpenAsync(WebSocket peer, string endpoint, CancellationToken ct)
    {
        var bytes = new byte[4096];
        var received = await peer.ReceiveAsync(bytes, ct);
        using var doc = JsonDocument.Parse(bytes.AsMemory(0, received.Count));
        var open = doc.RootElement;
        Assert.Equal(endpoint, open.GetProperty("endpoint").GetString());
        if (endpoint == "userQuestions/attachWait")
        {
            var args = open.GetProperty("payload").GetProperty("args");
            Assert.Equal("one", args.GetProperty("agentId").GetString());
            Assert.Equal("call", args.GetProperty("callId").GetString());
        }
        if (endpoint == "session/follow")
        {
            var request = open.GetProperty("payload").GetProperty("args").GetProperty("request");
            Assert.True(request.GetProperty("assistantStream").GetBoolean());
            Assert.Equal("one", request.GetProperty("address").GetProperty("sessionId").GetString());
        }
        return open.GetProperty("streamId").GetString()!;
    }

    private static async Task HandleMockMuxAsync(WebSocket ws, CancellationToken ct)
    {
        var buf = new byte[4096];
        while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            var res = await ws.ReceiveAsync(buf, ct);
            if (res.MessageType == WebSocketMessageType.Close) break;
            var msg = Encoding.UTF8.GetString(buf, 0, res.Count);
            using var doc = JsonDocument.Parse(msg);
            if (doc.RootElement.GetProperty("type").GetString() != "open") continue;
            var streamId = doc.RootElement.GetProperty("streamId").GetString()!;
            var endpoint = doc.RootElement.GetProperty("endpoint").GetString()!;

            object reply = endpoint == "$events"
                ? new { type = "item", streamId, value = new { type = "ready", clientId = "client-mock-1", host = new { home = "C:\\Users\\mock" } } }
                : new { type = "item", streamId, value = new { type = "baseline", value = new { items = Array.Empty<object>(), archivedSessionIds = Array.Empty<string>(), pinnedSessionIds = Array.Empty<string>() } } };

            var outBytes = JsonSerializer.SerializeToUtf8Bytes(reply);
            await ws.SendAsync(outBytes, WebSocketMessageType.Text, true, ct);
        }
    }

    private static int GetFreePort()
    {
        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        return ((IPEndPoint)tcp.LocalEndpoint).Port;
    }
}
