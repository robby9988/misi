using System.Net;
using System.Text.Json;
using Misi.Native.Core.DynamicNative;
using Misi.Native.Core.Protocol;
using Xunit;

namespace Misi.Native.Tests;

public sealed partial class DynamicNativeTests
{
    private static DynamicPackage Package => new("v2", "test", "test", true, false);
    private static DynamicPlugin Row => new("a", "p", [Package], null, null, null, null);

    [Theory]
    [InlineData(null, "run")]
    [InlineData("v1", "update")]
    [InlineData("v2", "run")]
    public async Task HostActivationChecksExactRun(string? current, string mode)
    {
        var before = Row with { CurrentPackageId = current };
        var after = Row with { CurrentPackageId = "v2", ActiveRun = new("v2", "other") };
        var wire = new Wire(new[] { before }, new { ok = true, pluginRunId = "r" }, new[] { after });
        using var http = new HttpClient(wire);
        using var rpc = new DshRpcClient(new Uri("http://localhost/"), "", http);
        var result = await new DynamicRunner(rpc).Change(before, mode, Package, default);
        Assert.True(result.Failed);
        Assert.Equal(3, wire.Calls.Count);
        var (method, args) = wire.Calls[1];
        Assert.Equal("dynamicCordisRunner/runHostHalf", method);
        Assert.Equal(mode, args.GetProperty("mode").GetString());
        Assert.Equal("a", args.GetProperty("agentId").GetString());
        Assert.Equal(JsonValueKind.Null, args.GetProperty("requestId").ValueKind);
        Assert.False(args.GetProperty("approveFutureVersions").GetBoolean());
    }

    [Fact]
    public async Task UnapprovedClientScriptsAndStaleStopsNeverDispatch()
    {
        var script = Package with { HasClientHalf = true };
        var row = Row with { Packages = [script] };
        var wire = new Wire(new[] { row }, new[] { Row });
        using var http = new HttpClient(wire);
        using var rpc = new DshRpcClient(new Uri("http://localhost/"), "", http);
        var runner = new DynamicRunner(rpc);
        Assert.True((await runner.Change(row, "run", script, default)).Failed);
        Assert.True((await runner.Change(Row with { ActiveRun = new("v2", "r") }, "stop", null, default)).Failed);
        Assert.All(wire.Calls, call => Assert.Equal("dynamicCordisRunner/inventory", call.Method));
    }

    [Fact]
    public async Task RejectOnlyThePendingApproval()
    {
        var half = new DynamicHalf("pending", []);
        var attempt = new DynamicAttempt("v2", "r", "awaiting-approval", "req", true, half, half);
        var row = Row with { LatestRun = attempt };
        var after = Row with { LatestRun = attempt with { Status = "rejected", ApprovalRequestId = null } };
        var wire = new Wire(new[] { row }, new { accepted = true }, new[] { after });
        using var http = new HttpClient(wire);
        using var rpc = new DshRpcClient(new Uri("http://localhost/"), "", http);
        Assert.False((await new DynamicRunner(rpc).Change(row, "reject", null, default)).Failed);
        var (method, args) = wire.Calls[1];
        Assert.Equal("dynamicCordisRunner/resolveRequestRun", method);
        Assert.Equal("req", args.GetProperty("requestId").GetString());
        Assert.Equal("rejected", args.GetProperty("resolution").GetProperty("reason").GetString());
    }

    [Fact]
    public async Task InventoryReflectsTheLatestHostState()
    {
        var wire = new Wire(new[] { Row }, Array.Empty<DynamicPlugin>());
        using var http = new HttpClient(wire);
        using var rpc = new DshRpcClient(new Uri("http://localhost/"), "", http);
        var runner = new DynamicRunner(rpc);
        Assert.Equal(Row.PluginId, Assert.Single(await runner.Inventory(default)).PluginId);
        Assert.Empty(await runner.Inventory(default));
        Assert.All(wire.Calls, call => Assert.Equal("dynamicCordisRunner/inventory", call.Method));
    }

    private sealed class Wire(params object[] responses) : HttpMessageHandler
    {
        public List<(string Method, JsonElement Args)> Calls { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var root = doc.RootElement;
            var value = responses[Calls.Count];
            Calls.Add((root.GetProperty("method").GetString()!, root.GetProperty("payload").GetProperty("args").Clone()));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { result = new { ok = true, value } },
                    new JsonSerializerOptions(JsonSerializerDefaults.Web)))
            };
        }
    }
}
