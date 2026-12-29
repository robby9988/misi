using Misi.Native.Core.Interaction;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Misi.Native.Core.Host;
using Misi.Native.Core.Parity;
using Misi.Native.Core.Protocol;
using Misi.Native.Core.SessionControls;
using Xunit;

namespace Misi.Native.Tests;

[CollectionDefinition("Session Host", DisableParallelization = true)]
public sealed class SessionHostCollection { }

[Collection("Session Host")]
public sealed class SessionControlsTests
{
    [Fact]
    public void OnlyContinuedQuestionsAcceptALateReply()
    {
        var values = JsonSerializer.SerializeToElement(new
        {
            userQuestions = new
            {
                active = new object[]
                {
                    new { state = "open", callId = "live" },
                    new { state = "continued", callId = "late",
                        questions = new[] { new { id = "q", question = "选一种", options = new[] { new { label = "图表" } } } } },
                },
            },
        });
        var item = Assert.Single(UserQuestionClient.ReadContinued(values));
        Assert.Equal("late", item.CallId);
        Assert.Equal("图表", Assert.Single(Assert.Single(item.Questions).Options!).Label);
    }

    private sealed class ReplyReceiver : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("/api/$events/result", request.RequestUri!.AbsolutePath);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var args = body.RootElement.GetProperty("payload").GetProperty("args");
            Assert.Equal(3, args.EnumerateObject().Count());
            Assert.Equal("client", args.GetProperty("clientId").GetString());
            Assert.Equal("event", args.GetProperty("eventId").GetString());
            var value = args.GetProperty("outcome").GetProperty("value");
            if (value.ValueKind == JsonValueKind.String) Assert.Equal("allowed-once", value.GetString());
            else
            {
                var answer = value.GetProperty("answers")[0];
                Assert.False(answer.TryGetProperty("custom", out _));
                Assert.Equal("图表", answer.GetProperty("selected")[0].GetString());
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"result\":{\"ok\":true}}") };
        }
    }

    [Fact]
    public async Task ApprovalAndQuestionUseGatewayEventArguments()
    {
        var origin = new Uri("http://localhost/");
        var secret = HostSecret.Generate();
        using var http = new HttpClient(new ReplyReceiver());
        using var rpc = new DshRpcClient(origin, secret, http);
        await using var mux = new RemoteMuxClient(origin, secret);
        var api = new DshApiClient(rpc, mux);
        await api.ReplyWaterfallAsync("client", "event", new { kind = "result", value = "allowed-once" });
        var answers = new[] { new QuestionAnswer("q", ["图表"], null) };
        await api.ReplyWaterfallAsync("client", "event", new { kind = "result", value = new { answers } });
    }

    [Fact]
    public void UnattachedHistoryHasNoReadableQueue()
    {
        var state = SessionStatus.Parse(JsonSerializer.SerializeToElement(new
        {
            cursor = 12, active = false, running = false, pendingInput = Array.Empty<string>(), queue = (object?)null,
        }));
        Assert.False(state.Active);
        Assert.Null(state.Queue);
    }

    [Fact]
    public void QueueDistinguishesTextAttachmentsAndDelivery()
    {
        var state = SessionStatus.Parse(JsonSerializer.SerializeToElement(new
        {
            cursor = 9, active = true, running = true, pendingInput = new[] { "approval" },
            queue = new[]
            {
                new { id = "a", placement = "queued", content = new object[] { new { type = "text", text = "甲" }, new { type = "text", text = "乙" } } },
                new { id = "b", placement = "queued", content = new object[] { new { type = "text", text = "题" }, new { type = "image" } } },
                new { id = "c", placement = "steering", content = new object[] { new { type = "text", text = "指令" } } },
                new { id = "d", placement = "context", content = Array.Empty<object>() },
            },
        }));
        Assert.Equal("approval", Assert.Single(state.PendingInput));
        Assert.Equal("甲乙", state.Queue![0].Text);
        Assert.True(state.Queue[0].CanEdit);
        Assert.Equal(1, state.Queue[1].Attachments);
        Assert.All(state.Queue.Skip(1), item => Assert.False(item.CanEdit));
        using var rpc = new DshRpcClient(new Uri("http://localhost/"), "");
        var client = new SessionControlClient(rpc, "s");
        Assert.Throws<ArgumentException>(() => { _ = client.EditAsync(state.Queue[0], "  ", default); });
        Assert.Throws<InvalidOperationException>(() => { _ = client.EditAsync(state.Queue[1], "改", default); });
    }

    private sealed class SessionHostFactAttribute : FactAttribute
    {
        public SessionHostFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("MISI_TEST_SESSION_CONTROLS") != "1")
                Skip = "Requires the built desktop Host.";
        }
    }

    [SessionHostFact]
    public async Task IsolatedSessionChangesPresetAndManagesPendingMessages()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var ct = timeout.Token;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var dir = Directory.CreateTempSubdirectory("misi-session-");
        try
        {
            await using var host = new HostProcessManager();
            var connection = await StartLocalAsync(host, dir.FullName, (IPEndPoint)listener.LocalEndpoint, ct);
            using var rpc = new DshRpcClient(connection.BaseUri, connection.Secret);
            await using var mux = new RemoteMuxClient(connection.BaseUri, connection.Secret);
            await mux.ConnectAsync(ct);
            var api = new DshApiClient(rpc, mux);
            var id = await api.CreateSessionAsync(cwd: dir.FullName, ct: ct);
            var client = new SessionControlClient(rpc, id);
            var state = await client.StateAsync(ct);
            Assert.True(state.Active);
            Assert.Empty(state.Queue!);
            Assert.Equal("idle", await client.WaitAsync(state.Cursor, ct));
            var initial = await client.CompositionAsync(ct);
            Assert.True(initial.Blank && initial.CanManage);
            var presets = await client.PresetsAsync(ct);
            var other = presets.First(p => p.Broken == null && p.Id != initial.Preset);
            Assert.NotEmpty(await client.DocumentAsync(other.Id, ct));
            await client.SelectAsync(other, ct);
            Assert.Equal(other.Id, (await client.CompositionAsync(ct)).Preset);
            var original = presets.Single(p => p.Id == initial.Preset);
            await client.SelectAsync(original, ct);
            await api.SelectModelAsync(id, "deepseek-official", "deepseek-v4-pro", null, ct);
            await using var stream = await mux.OpenStreamAsync(RemoteEndpoint.Session.ObserveState, new { request = new { sessionId = id } }, ct);
            Assert.False(SessionStatus.Parse((await stream.Reader.ReadAsync(ct)).Value).Running);
            await api.SendPromptAsync(id, "hold", ct: ct);
            // Keep the provider connection pending while the real Host processes inbox operations.
            using var pending = await listener.AcceptTcpClientAsync(ct);
            Assert.True((await client.StateAsync(ct)).Running);
            SessionStatus observed;
            do
            {
                observed = SessionStatus.Parse((await stream.Reader.ReadAsync(ct)).Value);
            } while (!observed.Running);
            Assert.True(observed.Active);
            Assert.False((await client.CompositionAsync(ct)).Blank);
            var locked = await Assert.ThrowsAsync<RemoteError>(() => client.SelectAsync(other, ct));
            Assert.Equal("agent-preset/locked", locked.Code);
            await api.SendPromptAsync(id, "original", ct: ct);
            var item = Assert.Single((await client.StateAsync(ct)).Queue!, row => row.Placement == "queued");
            await client.EditAsync(item, "  updated  ", ct);
            Assert.Contains((await client.StateAsync(ct)).Queue!, row => row.Id == item.Id && row.Text == "  updated  ");
            await client.RemoveAsync(item, ct);
            Assert.DoesNotContain((await client.StateAsync(ct)).Queue!, row => row.Id == item.Id);
            var stale = await Assert.ThrowsAsync<RemoteError>(() => client.RemoveAsync(item, ct));
            Assert.Equal("session/queue-item-not-found", stale.Code);
            await api.SendPromptAsync(id, "priority", ct: ct);
            var priority = Assert.Single((await client.StateAsync(ct)).Queue!, row => row.Placement == "queued");
            await client.SteerAsync(priority, ct);
            Assert.Contains((await client.StateAsync(ct)).Queue!, row => row.Id == priority.Id && row.Placement == "steering");
            await api.CancelSessionAsync(id, ct);
            Assert.Equal("idle", await client.WaitAsync(state.Cursor, ct));
        }
        finally { dir.Delete(true); }
    }

    private static async Task<HostConnectionInfo> StartLocalAsync(HostProcessManager host, string root, IPEndPoint endpoint, CancellationToken ct)
    {
        var key = Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY");
        var url = Environment.GetEnvironmentVariable("DEEPSEEK_BASE_URL");
        try
        {
            // The shipped adaptive preset is exclusive. Expose the installed alternatives only in this profile.
            var profile = Directory.CreateDirectory(Path.Combine(root, "profile"));
            await File.WriteAllTextAsync(Path.Combine(profile.FullName, "cordis.patch.yml"), $"""
                - id: preset-adaptive
                  disabled: true
                - id: agent-preset-registry
                  config:
                    default: minimal
                - id: llm-deepseek
                  config:
                    baseURL: http://{endpoint}

                """, ct);
            Environment.SetEnvironmentVariable("DEEPSEEK_API_KEY", "loopback-fixture");
            Environment.SetEnvironmentVariable("DEEPSEEK_BASE_URL", $"http://{endpoint}");
            return await host.StartAsync(new HostLaunchOptions
            {
                ProfileDir = profile.FullName,
                HomeDir = Path.Combine(root, "home"),
                CompileCacheDir = Path.Combine(root, "cache"),
            }, ct);
        }
        finally
        {
            Environment.SetEnvironmentVariable("DEEPSEEK_API_KEY", key);
            Environment.SetEnvironmentVariable("DEEPSEEK_BASE_URL", url);
        }
    }
}
