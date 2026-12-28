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
    public async Task PairingShowsCommittedOutcomeAndRefreshes(bool allow, string wire, string committed)
    {
        var host = new Host(new { requests = new[] { Selected } }, committed, new { requests = Array.Empty<object>() });
        using var http = new HttpClient(host);
        using var rpc = new DshRpcClient(new("https://example.invalid/"), "test", http);
        var result = await new RemoteDevices(rpc).DecideAsync(Selected, allow, default);
        Assert.Equal(committed, result.Outcome);
        Assert.Empty(result.Requests);
        Assert.Equal(("remoteConnection/pairingRequests", "{}"), host.Calls[0]);
        Assert.Equal(("remoteConnection/decidePairing", "{\"id\":\"request\",\"decision\":\"" + wire + "\"}"), host.Calls[1]);
        Assert.Equal(host.Calls[0], host.Calls[2]);
    }

    [Fact]
    public async Task ReusedApplicantIdRequiresFreshCodeComparison()
    {
        var host = new Host(new { requests = new[] { Selected with { Code = "2345ABCD" } } });
        using var http = new HttpClient(host);
        using var rpc = new DshRpcClient(new("https://example.invalid/"), "test", http);
        var result = await new RemoteDevices(rpc).DecideAsync(Selected, true, default);
        Assert.Equal("unavailable", result.Outcome);
        Assert.Single(host.Calls);
    }
}
