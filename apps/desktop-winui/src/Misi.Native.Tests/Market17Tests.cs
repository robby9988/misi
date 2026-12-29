using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Misi.Native.Core.Host;
using Misi.Native.Core.Market;
using Misi.Native.Core.Protocol;
using Xunit;

namespace Misi.Native.Tests;

public sealed class Market17Tests
{
    private static readonly MarketEntry Entry = new("repo/a", "a", "1", null, null, []);
    private static readonly MarketAudit Report = new("reviewed", "warn", true, false, [], [], []);
    private static readonly ManagedSkill Skill = new("a", "workspace", true, false, true, [],
        new MarketLock("local", "reviewed", "1"));
    private static readonly MarketInspection Review = new(Entry, [], null, Report);

    private sealed class Host(params object[] responses) : HttpMessageHandler
    {
        public List<(string Method, JsonElement Args)> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var body = document.RootElement;
            var method = body.GetProperty("method").GetString()!;
            Calls.Add((method, body.GetProperty("payload").GetProperty("args").Clone()));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    type = "server-response", rpcId = body.GetProperty("rpcId").GetString(),
                    result = new { ok = true, value = responses[Calls.Count - 1] },
                }),
            };
        }
    }

    [Fact]
    public async Task SearchReviewInstallAndReadBackInSameWorkspace()
    {
        var host = new Host(new MarketResults("local", [Entry], 1, null, []), Review, new { },
            new[] { Skill }, new LiveSkillAudit("a", "workspace", Report, false, "reviewed"));
        using var http = new HttpClient(host);
        using var rpc = new DshRpcClient(new Uri("http://localhost/"), HostSecret.Generate(), http);
        var market = new SkillMarket(rpc, "workspace", @"C:\work");
        var page = await market.Search("local", "test", 0, default);
        var review = await market.Inspect(page.SourceId, page.Entries.Single().Id, default);
        var result = await market.Install("local", review, false, true, default);
        Assert.Equal("a", Assert.Single(result).Name);
        Assert.Equal(new[] { "skillMarket/search", "skillMarket/inspect", "skillMarket/installSkill",
            "skillManager/list", "skillManager/auditInstalled" }, host.Calls.Select(call => call.Method));
        foreach (var (method, args) in host.Calls)
            Assert.Equal(@"C:\work", args.GetProperty(method == "skillMarket/search" ? "query" : "request")
                .GetProperty("workspacePath").GetString());
        var install = host.Calls[2].Args;
        Assert.Equal("repo/a", install.GetProperty("entryId").GetString());
        var request = install.GetProperty("request");
        Assert.Equal("reviewed", request.GetProperty("acknowledgedAuditDigest").GetString());
        Assert.False(request.GetProperty("modelInvocable").GetBoolean());
    }

    [Fact]
    public async Task RejectsBlockedOrUnacknowledgedInstallBeforeDispatch()
    {
        var host = new Host();
        using var http = new HttpClient(host);
        using var rpc = new DshRpcClient(new Uri("http://localhost/"), HostSecret.Generate(), http);
        var market = new SkillMarket(rpc, "user");
        await Assert.ThrowsAsync<InvalidOperationException>(() => market.Install("local", Review, false, false, default));
        var blocked = Review with { Audit = Report with { Blocked = true } };
        await Assert.ThrowsAsync<InvalidOperationException>(() => market.Install("local", blocked, false, true, default));
        Assert.Empty(host.Calls);
    }

    [Theory]
    [InlineData("changed", false, "reviewed")]
    [InlineData("reviewed", true, "reviewed")]
    [InlineData("reviewed", false, null)]
    [InlineData("reviewed", false, "changed")]
    public async Task RollbackChecksSelectedSnapshotAgainstLiveFiles(string digest, bool tampered, string? lockedHash)
    {
        var host = new Host(new { }, new[] { Skill },
            new LiveSkillAudit("a", "workspace", Report with { Digest = digest }, tampered, lockedHash));
        using var http = new HttpClient(host);
        using var rpc = new DshRpcClient(new Uri("http://localhost/"), HostSecret.Generate(), http);
        var market = new SkillMarket(rpc, "workspace", @"C:\work");
        var snapshot = new MarketSnapshot("older", "reviewed", 0, null);
        await Assert.ThrowsAsync<InvalidDataException>(() => market.Rollback("a", snapshot, default));
        Assert.Equal("skillManager/rollback", host.Calls[0].Method);
        Assert.Equal("older", host.Calls[0].Args.GetProperty("request").GetProperty("snapshotId").GetString());
    }

    [Fact]
    public async Task StaleSourceEditorDoesNotReplaceNewerSettings()
    {
        var changed = new MarketSource("new", null, null, "dsh-index", "https://example.org/index.json");
        var host = new Host((object)new[] { changed });
        using var http = new HttpClient(host);
        using var rpc = new DshRpcClient(new Uri("http://localhost/"), HostSecret.Generate(), http);
        var market = new SkillMarket(rpc, "user");
        await Assert.ThrowsAsync<InvalidOperationException>(() => market.SaveSources([], [], default));
        Assert.Equal("skillMarket/listSources", Assert.Single(host.Calls).Method);
    }

    [Fact]
    public async Task UninstallRequiresAbsenceOnlyInSelectedScope()
    {
        var user = Skill with { Scope = "user" };
        var host = new Host(new { }, new[] { user, Skill }, new { }, new[] { user });
        using var http = new HttpClient(host);
        using var rpc = new DshRpcClient(new Uri("http://localhost/"), HostSecret.Generate(), http);
        var market = new SkillMarket(rpc, "workspace", @"C:\work");
        await Assert.ThrowsAsync<InvalidDataException>(() => market.Uninstall("a", default));
        Assert.Empty(await market.Uninstall("a", default));
        var request = host.Calls[0].Args.GetProperty("request");
        Assert.Equal("workspace", request.GetProperty("scope").GetString());
        Assert.Equal(@"C:\work", request.GetProperty("workspacePath").GetString());
        Assert.Equal("a", request.GetProperty("name").GetString());
    }

    [Fact]
    public async Task PolicyRequiresMatchingReadbackAndOmitsUnusedWorkspace()
    {
        var host = new Host(new { }, new[] { Skill with { Scope = "user" } });
        using var http = new HttpClient(host);
        using var rpc = new DshRpcClient(new Uri("http://localhost/"), HostSecret.Generate(), http);
        var market = new SkillMarket(rpc, "user");
        await Assert.ThrowsAsync<InvalidDataException>(() => market.SetPolicy("a", true, true, default));
        var request = host.Calls[0].Args.GetProperty("request");
        Assert.False(request.TryGetProperty("workspacePath", out _));
        Assert.True(request.GetProperty("modelInvocable").GetBoolean());
    }
}
