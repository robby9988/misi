using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text.Json;
using Misi.Native.Core.AccountControls;
using Misi.Native.Core.Host;
using Misi.Native.Core.Protocol;
using Xunit;

namespace Misi.Native.Tests;

public sealed class AccountControlsTests
{
    private sealed class Host : HttpMessageHandler
    {
        public object? Reply { get; set; }
        public string Method { get; private set; } = "";
        public JsonElement Args { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var call = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            Method = call.GetProperty("method").GetString()!;
            Assert.Equal("/api/" + Method, request.RequestUri!.AbsolutePath);
            Args = call.GetProperty("payload").GetProperty("args");
            if (Method != "account/hasRunningAccountTasks")
            {
                var client = Args.GetProperty("client");
                Assert.True(Version.TryParse(client.GetProperty("version").GetString(), out _));
                Assert.Equal(System.Globalization.CultureInfo.CurrentUICulture.Name, client.GetProperty("locale").GetString());
                Assert.Equal((int)DateTimeOffset.Now.Offset.TotalSeconds, client.GetProperty("timezoneOffsetSeconds").GetInt32());
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { result = new { ok = true, value = Reply } }),
            };
        }
    }

    [Fact]
    public async Task ProfileAndWalletsRetainIndependentOutcomesAndPrecision()
    {
        var host = new Host();
        using var http = new HttpClient(host);
        using var rpc = new DshRpcClient(new Uri("http://localhost/"), "", http);
        var client = new AccountClient(rpc);
        host.Reply = new { status = "ready", value = new { id = "u", name = "用户", contact = "***" } };
        Assert.Equal("***", (await client.ProfileAsync(default))!.Value!.Contact);
        Assert.Equal("account/getProfile", host.Method);
        host.Reply = new { status = "failed" };
        Assert.Equal("failed", (await client.BalanceAsync(default))!.Status);
        host.Reply = new { status = "ready", value = new[] { new { currency = "CNY", balance = "1.230000" } },
            bonusWallets = new[] { new { currency = "USD", balance = "0.00001" } } };
        var balance = await client.BalanceAsync(default);
        Assert.Equal("account/getBalance", host.Method);
        Assert.Equal(new Wallet("CNY", "1.230000"), Assert.Single(balance!.Value!));
        Assert.Equal(new Wallet("USD", "0.00001"), Assert.Single(balance.BonusWallets!));
        host.Reply = true;
        Assert.True(await client.RunningAsync(default));
        Assert.Equal("account/hasRunningAccountTasks", host.Method);
        Assert.Empty(host.Args.EnumerateObject());
        host.Reply = null;
        Assert.Null(await client.ProfileAsync(default));
        Assert.Null(await client.BalanceAsync(default));
        Assert.Null(await client.NotificationsAsync(default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.RunningAsync(default));
    }

    [Fact]
    public async Task NotificationContentDeadlineAndEventArgumentsFollowHost()
    {
        var host = new Host();
        using var http = new HttpClient(host);
        using var rpc = new DshRpcClient(new Uri("http://localhost/"), "", http);
        var client = new AccountClient(rpc);
        const string id = "message/1";
        var deadline = DateTimeOffset.Parse("2026-12-29T08:00:00+08:00");
        var item = new { id, createdAt = deadline.AddDays(-1), displayUntil = deadline, title = "通知", body = "正文",
            actions = new[] { new { label = "账户", style = "primary", target = new { type = "app_route", name = "account" } } } };
        host.Reply = new { nextPollAfterSeconds = 0.5, notifications = new[] { item } };
        var notification = Assert.Single((await client.NotificationsAsync(default))!.Notifications);
        Assert.Equal("account/getNotifications", host.Method);
        Assert.True(notification.Expired(deadline));
        Assert.False(notification.Expired(deadline.AddTicks(-1)));
        host.Reply = item;
        Assert.Equal("account", Assert.Single((await client.ContentAsync(id, default))!.Actions).Target.Name);
        Assert.Equal("account/getNotificationContent", host.Method);
        Assert.Equal(id, host.Args.GetProperty("id").GetString());
        await Assert.ThrowsAsync<InvalidDataException>(() => client.ContentAsync("other", default));
        host.Reply = true;
        foreach (var (interaction, name) in new[] { (NotificationEvent.Displayed, "displayed"),
            (NotificationEvent.Clicked, "cta_clicked"), (NotificationEvent.Dismissed, "dismissed") })
        {
            Assert.True(await client.ReportAsync(id, interaction, default));
            Assert.Equal("account/reportNotificationEvent", host.Method);
            Assert.Equal(name, host.Args.GetProperty("event").GetString());
            Assert.Equal(id, host.Args.GetProperty("id").GetString());
        }
        host.Reply = false;
        Assert.False(await client.ReportAsync(id, NotificationEvent.Dismissed, default));
    }

    [Fact]
    public async Task ExpiryStreamOpensWithoutSnapshotAndCancelsOnDispose()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        var origin = new Uri($"http://127.0.0.1:{((IPEndPoint)tcp.LocalEndpoint).Port}/");
        tcp.Stop();
        using var listener = new HttpListener();
        listener.Prefixes.Add(origin.AbsoluteUri);
        listener.Start();
        await using var mux = new RemoteMuxClient(origin, HostSecret.Generate());
        var connecting = mux.ConnectAsync(ct);
        var request = await listener.GetContextAsync().WaitAsync(ct);
        using var peer = (await request.AcceptWebSocketAsync(null)).WebSocket;
        async Task<JsonElement> Receive()
        {
            var buffer = new byte[4096];
            var result = await peer.ReceiveAsync(buffer, ct);
            return JsonSerializer.Deserialize<JsonElement>(buffer.AsSpan(0, result.Count));
        }
        async Task Send(string streamId, object value) =>
            await peer.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new { type = "item", streamId, value }),
                WebSocketMessageType.Text, true, ct);
        var events = await Receive();
        await Send(events.GetProperty("streamId").GetString()!, new { type = "ready", clientId = "test", host = new { home = "" } });
        await connecting;
        await using (var expiry = await AccountClient.WatchExpiryAsync(mux, ct))
        {
            var open = await Receive();
            Assert.Equal("account/watchExpiry", open.GetProperty("endpoint").GetString());
            Assert.Empty(open.GetProperty("payload").GetProperty("args").EnumerateObject());
            await Send(expiry.StreamId, "session-expired");
            Assert.Equal("session-expired", (await expiry.Reader.ReadAsync(ct)).Value.GetString());
        }
        Assert.Equal("cancel", (await Receive()).GetProperty("type").GetString());
        await peer.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "test", ct);
    }
}
