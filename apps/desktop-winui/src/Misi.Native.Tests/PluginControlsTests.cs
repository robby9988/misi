using System.Net;
using System.Text.Json;
using Misi.Native.Core.PluginControls;
using Misi.Native.Core.Protocol;
using Xunit;

namespace Misi.Native.Tests;

public sealed class PluginControlsTests
{
    private sealed class Transport(params string[] replies) : HttpMessageHandler
    {
        public List<(string Method, JsonElement Args)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var message = JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(ct));
            var value = replies[Requests.Count];
            Requests.Add((message.GetProperty("method").GetString()!, message.GetProperty("payload").GetProperty("args")));
            if (value == "lost") throw new HttpRequestException();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"result":{"ok":true,"value":""" + value + "}}")
            };
        }
    }

    private static DshRpcClient Rpc(HttpClient http) => new(new Uri("http://localhost/"), "", http);

    [Fact]
    public async Task IndexReplacementChecksForConcurrentChangesAndSearchRetainsTheSnapshot()
    {
        var transport = new Transport("""[{"url":"a"}]""", "null", """[{"url":"b"}]""", "{}", "{}", "{}");
        using var http = new HttpClient(transport);
        using var rpc = Rpc(http);
        var client = new PluginControlClient(rpc);
        Assert.True(await client.SaveIndexesAsync(["a"], ["b", "a"], default));
        Assert.False(await client.SaveIndexesAsync(["a"], [], default));
        await client.SearchAsync("b", "test", 0, null, default);
        await client.SearchAsync("b", "test", 20, 1234567890123, default);
        await client.DetailAsync("b", "@scope/plugin", "2.0.1", default);
        var requests = transport.Requests;
        Assert.Equal("pluginMarket/listIndexes", requests[0].Method);
        Assert.Equal("pluginMarket/setIndexes", requests[1].Method);
        Assert.Equal("""["b","a"]""", requests[1].Args.GetProperty("urls").GetRawText());
        Assert.Equal("pluginMarket/search", requests[3].Method);
        Assert.False(requests[3].Args.GetProperty("query").TryGetProperty("fetchedAt", out _));
        Assert.Equal(1234567890123, requests[4].Args.GetProperty("query").GetProperty("fetchedAt").GetInt64());
        Assert.Equal("pluginMarket/readEntryDetail", requests[5].Method);
        Assert.Equal("2.0.1", requests[5].Args.GetProperty("version").GetString());
    }

    [Fact]
    public async Task RiskAcceptanceOnlyAccompaniesAnExactGrant()
    {
        var transport = new Transport("{}", "{}", "{}");
        using var http = new HttpClient(transport);
        using var rpc = Rpc(http);
        var client = new PluginControlClient(rpc);
        await client.ExemptionsAsync(default);
        await client.SetExemptionAsync("@scope/plugin@1.2.3", "3.0.0", true, default);
        await client.SetExemptionAsync("@scope/plugin@1.2.3", "2.0.0", false, default);
        Assert.Equal("pluginManager/listVersionExemptions", transport.Requests[0].Method);
        Assert.Equal("pluginManager/setVersionExemption", transport.Requests[1].Method);
        Assert.True(transport.Requests[1].Args.GetProperty("acceptRisk").GetBoolean());
        Assert.False(transport.Requests[2].Args.TryGetProperty("acceptRisk", out _));
        Assert.Equal("2.0.0", transport.Requests[2].Args.GetProperty("runtimeVersion").GetString());
    }

    [Fact]
    public async Task AccountCommandsForwardTheRegisteredOperationAndCurrentIdOnly()
    {
        var transport = new Transport("\"new\"", "null");
        using var http = new HttpClient(transport);
        using var rpc = Rpc(http);
        var client = new PluginControlClient(rpc);
        var account = JsonSerializer.SerializeToElement(new { key = "mcp:x", operation = new { id = "new", authorizationUrl = "https://example.org/auth" } });
        await client.AccountActionAsync(account, JsonSerializer.SerializeToElement(new { kind = "start", operation = "retry" }), default);
        await client.AccountActionAsync(account, JsonSerializer.SerializeToElement(new { kind = "cancel" }), default);
        Assert.Equal("connectorAccounts/start", transport.Requests[0].Method);
        Assert.Equal("retry", transport.Requests[0].Args.GetProperty("operation").GetString());
        Assert.Equal("connectorAccounts/cancel", transport.Requests[1].Method);
        Assert.Equal("""{"key":"mcp:x","id":"new"}""", transport.Requests[1].Args.GetRawText());
        Assert.Equal("example.org", PluginControlClient.AuthorizationUri(account)?.Host);
        foreach (var authorizationUrl in new[] { "file:///C:/x", "http://example.org", "https://user@example.org" })
            Assert.Null(PluginControlClient.AuthorizationUri(JsonSerializer.SerializeToElement(new { operation = new { authorizationUrl } })));
    }

    [Fact]
    public async Task RefusedInspectionStopsBeforeInstall()
    {
        var transport = new Transport("""{"status":"refused","problem":"not-a-bundle"}""");
        using var http = new HttpClient(transport);
        using var rpc = Rpc(http);
        var client = new PluginControlClient(rpc);
        var listing = JsonSerializer.SerializeToElement(new { version = "1.0.0", install = new { spec = "demo@1.0.0" } });
        Assert.Contains("不是 Misi 扩展", await client.InstallAsync("demo", listing, default));
        Assert.Equal("pluginManager/inspect", Assert.Single(transport.Requests).Method);
    }

    [Fact]
    public async Task LostInstallReplyRecoversByIdWithoutReinstalling()
    {
        var transport = new Transport("""{"status":"accepted"}""", "lost", """{"application":"restart-required"}""");
        using var http = new HttpClient(transport);
        using var rpc = Rpc(http);
        var client = new PluginControlClient(rpc);
        var listing = JsonSerializer.SerializeToElement(new { version = "1.2.3", install = new { spec = "demo@1.2.3", registry = "https://example.org/" } });
        Assert.Contains("重启", await client.InstallAsync("demo", listing, default));
        Assert.Equal("pluginManager/inspect", transport.Requests[0].Method);
        Assert.Equal("pluginManager/installBundle", transport.Requests[1].Method);
        var options = transport.Requests[1].Args.GetProperty("options");
        Assert.Equal("https://example.org/", options.GetProperty("registry").GetString());
        Assert.Equal("""{"name":"demo","version":"1.2.3"}""", options.GetProperty("expected").GetRawText());
        Assert.Equal("pluginManager/waitForInstall", transport.Requests[2].Method);
        Assert.Equal(options.GetProperty("requestId").GetString(), transport.Requests[2].Args.GetProperty("requestId").GetString());
    }
}
