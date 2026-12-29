using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Misi.Native.Core.Devices;
using Misi.Native.Core.Protocol;
using Xunit;

namespace Misi.Native.Tests;

public sealed class Devices17Tests
{
    private sealed class Host(params object[] results) : HttpMessageHandler
    {
        public List<(string Method, string Args)> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var root = doc.RootElement;
            var method = root.GetProperty("method").GetString()!;
            Assert.Equal("/api/" + method, request.RequestUri!.AbsolutePath);
            var value = results[Calls.Count];
            Calls.Add((method, root.GetProperty("payload").GetProperty("args").GetRawText()));
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { result = new { ok = true, value } }) };
        }
    }

    private static object Status(string ticket) => new
    {
        url = "https://example.invalid/", availability = "available", loginUrlAllowed = true, ticket, pollIntervalMs = 1000
    };

    [Fact]
    public async Task RevokeTargetsOnlyTheSelectedBrowserAndRefreshesTheList()
    {
        var a = new BrowserLogin("a", "localhost", "Edge", 10, 200, true);
        var b = new BrowserLogin("b", "localhost", "Chrome", 20, 210, false);
        var host = new Host(new[] { b, a }, true, new[] { a });
        using var http = new HttpClient(host);
        using var rpc = new DshRpcClient(new("https://example.invalid/"), "test", http);
        var devices = new RemoteDevices(rpc);
        var logins = await devices.LoginsAsync(default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => devices.RevokeAsync(logins[1], default));
        Assert.True(await devices.RevokeAsync(logins[0], default));
        Assert.Equal(a, Assert.Single(await devices.LoginsAsync(default)));
        Assert.Equal(("remoteConnection/browserSessions", "{}"), host.Calls[0]);
        Assert.Equal(("remoteConnection/revokeBrowserSession", "{\"id\":\"b\"}"), host.Calls[1]);
        Assert.Equal(host.Calls[0], host.Calls[2]);
    }

    [Fact]
    public async Task CancelReadsBackRedemptionThatWonTheRace()
    {
        var host = new Host(Status("none"), new { id = "a", url = "https://example.invalid/#sample", lifetimeMs = 60000 },
            Status("pending"), "used", Status("used"));
        using var http = new HttpClient(host);
        using var rpc = new DshRpcClient(new("https://example.invalid/"), "test", http);
        var devices = new RemoteDevices(rpc);
        Assert.Equal("none", (await devices.StatusAsync(default)).Ticket);
        Assert.NotNull((await devices.CreateAsync(default)).Link);
        Assert.Equal("used", (await devices.CancelAsync(default)).Ticket);
        Assert.Equal(("remoteConnection/status", "{\"id\":null}"), host.Calls[0]);
        Assert.Equal(("remoteConnection/create", "{}"), host.Calls[1]);
        Assert.Equal(("remoteConnection/status", "{\"id\":\"a\"}"), host.Calls[2]);
        Assert.Equal(("remoteConnection/cancel", "{\"id\":\"a\"}"), host.Calls[3]);
        Assert.Equal(host.Calls[2], host.Calls[4]);
    }

    [Fact]
    public async Task LoopbackCanAllowLoginUrlIndependentlyOfInvitations()
    {
        var host = new Host(new { url = "http://localhost/", availability = "unreachable-host",
            loginUrlAllowed = true, ticket = "none" }, "http://localhost/#sample");
        using var http = new HttpClient(host);
        using var rpc = new DshRpcClient(new("https://example.invalid/"), "test", http);
        var devices = new RemoteDevices(rpc);
        Assert.True((await devices.StatusAsync(default)).LoginUrlAllowed);
        Assert.Equal("http://localhost/#sample", await devices.LoginUrlAsync(default));
        Assert.Equal(("remoteConnection/loginUrl", "{}"), host.Calls[1]);
    }

    private static readonly DevicePairing Selected = new("request", "ABCD2345", "https://example.invalid", null, 5000);

    [Theory]
    [InlineData(true, "allow", "denied")]
    [InlineData(false, "deny", "approved")]
    [InlineData(true, "allow", "unavailable")]
    public async Task PairingReturnsCommittedOutcomeBeforeRefreshing(bool allow, string wire, string committed)
    {
        var host = new Host(new DeviceRequests([Selected], 2000), committed);
        using var http = new HttpClient(host);
        using var rpc = new DshRpcClient(new("https://example.invalid/"), "test", http);
        var result = await new RemoteDevices(rpc).DecideAsync(Selected, allow, default);
        Assert.Equal(committed, result);
        Assert.Equal(2, host.Calls.Count);
        Assert.Equal(("remoteConnection/pairingRequests", "{}"), host.Calls[0]);
        Assert.Equal(("remoteConnection/decidePairing", "{\"id\":\"request\",\"decision\":\"" + wire + "\"}"), host.Calls[1]);
    }

    [Fact]
    public async Task ReusedApplicantIdRequiresFreshCodeComparison()
    {
        var host = new Host(new DeviceRequests([Selected with { Code = "2345ABCD" }], 2000));
        using var http = new HttpClient(host);
        using var rpc = new DshRpcClient(new("https://example.invalid/"), "test", http);
        var result = await new RemoteDevices(rpc).DecideAsync(Selected, true, default);
        Assert.Equal("unavailable", result);
        Assert.Single(host.Calls);
    }

    [Fact]
    public async Task PendingUsesHostCadenceAndOmitsExpiredRequests()
    {
        var host = new Host(new DeviceRequests([Selected, Selected with { ExpiresInMs = 0 }], 1537));
        using var http = new HttpClient(host);
        using var rpc = new DshRpcClient(new("https://example.invalid/"), "test", http);
        var pending = await new RemoteDevices(rpc).PendingAsync(default);
        Assert.Equal(1537, pending.PollIntervalMs);
        Assert.Equal(Selected, Assert.Single(pending.Requests));
    }

    [Theory]
    [InlineData("ABCD2345", 0)]
    [InlineData("ABCD2340", 1000)]
    [InlineData("ABCD", 1000)]
    public async Task InvalidHostRequestDoesNotReachApproval(string code, int interval)
    {
        var host = new Host(new DeviceRequests([Selected with { Code = code }], interval));
        using var http = new HttpClient(host);
        using var rpc = new DshRpcClient(new("https://example.invalid/"), "test", http);
        await Assert.ThrowsAsync<InvalidDataException>(() => new RemoteDevices(rpc).DecideAsync(Selected, true, default));
        Assert.Single(host.Calls);
    }
}
