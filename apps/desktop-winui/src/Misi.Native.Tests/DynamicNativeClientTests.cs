using System.Text.Json;
using Misi.Native.Core.DynamicNative;
using Misi.Native.Core.Protocol;
using Xunit;

namespace Misi.Native.Tests;

public sealed partial class DynamicNativeTests
{
    private static readonly DynamicPackage Script = Package with { HasClientHalf = true };
    private static readonly DynamicPlugin Inactive = Row with { Packages = [Script] };
    private static readonly DynamicHalf Running = new("running", []);
    private static readonly DynamicPlugin Active = Inactive with
    {
        ActiveRun = new("v2", "r"), CurrentPackageId = "v2",
        LatestRun = new("v2", "r", "running", null, null, Running, Running, "run")
    };

    private static readonly object Started = new { ok = true, pluginId = "p", packageId = "v2", pluginRunId = "r", startedHere = true };
    private static readonly object Settled = new { ok = true, status = "running", pluginId = "p", packageId = "v2", pluginRunId = "r" };
    private static readonly object Failed = new { ok = false, reason = "client-half-failed" };
    private static object Code(string code, string run = "r") => new { pluginId = "p", packageId = "v2", pluginRunId = run, code };

    private sealed class Surface : IDynamicSurface
    {
        public DynamicClient? Client;
        public readonly List<(string Slot, DynamicNode? Node)> Controls = [];
        public bool Removed;
        public bool ApproveCalls = true;
        public bool FailRender;
        public CancellationTokenSource? CancelOnCall;
        public int Requests;
        public Task<bool> Approve(DynamicClient client, string method, JsonElement args)
        {
            Requests++;
            CancelOnCall?.Cancel();
            return Task.FromResult(ApproveCalls);
        }

        public void BeginRender(DynamicClient client)
        {
            Client = client;
            Controls.Clear();
        }

        public void Show(DynamicClient client, string slot, DynamicNode? root)
        {
            if (FailRender) throw new InvalidOperationException("native failure");
            Controls.Add((slot, root));
        }

        public void Remove()
        {
            Removed = true;
            Controls.Clear();
        }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly Wire wire;
        private readonly HttpClient http;
        private readonly DshRpcClient rpc;
        public Fixture(params object[] responses)
        {
            wire = new Wire(responses);
            http = new HttpClient(wire);
            rpc = new DshRpcClient(new Uri("http://localhost/"), "", http);
            Runner = new DynamicRunner(rpc);
        }
        public Surface View { get; } = new();
        public DynamicRunner Runner { get; }
        public List<(string Method, JsonElement Args)> Calls => wire.Calls;
        public Task<DynamicResult> Start(DynamicPlugin? row = null) => Runner.Activate(row ?? Inactive, Script, View, default);
        public void Dispose()
        {
            Runner.Dispose();
            rpc.Dispose();
            http.Dispose();
        }
    }

    [Theory]
    [InlineData("""return { inject: ["slots"], apply(ctx) { ctx.slots.register({ name: "shell.overlay", id: "snapshot-probe" }, () => React.createElement("div", { "data-snapshot-probe": "loaded" })) } }""", "shell.overlay")]
    [InlineData("""
        return {
          inject: ['slots'],
          apply(ctx) {
            ctx.slots.inject('connectors.actions', () => ctx.slots.register(
              { name: 'connectors.actions', id: 'my-entry', order: 100, label: 'My entry' },
              () => React.createElement('div', null, 'hello'),
            ))
          },
        }
        """, "connectors.actions")]
    public async Task RepositoryExamplesReachTheNativeTree(string source, string slot)
    {
        using var f = new Fixture(new[] { Inactive }, Started, Code(source), Settled, new[] { Active });
        var result = await f.Start();
        Assert.False(result.Failed, result.Message);
        var entry = Assert.Single(f.View.Controls);
        Assert.Equal(slot, entry.Slot);
        Assert.Equal("div", entry.Node!.Tag);
        if (slot == "connectors.actions") Assert.Equal("hello", Assert.Single(entry.Node.Children).Text);
        Assert.Equal("dynamicCordisRunner/settleUserRun", f.Calls[3].Method);
        Assert.True(f.Calls[3].Args.GetProperty("resolution").GetProperty("ok").GetBoolean());
        Assert.False(f.Runner.Retract("p", new("v2", "stale")));
        Assert.True(f.Runner.Retract("p", Active.ActiveRun!));
        Assert.Empty(f.View.Controls);
    }

    [Theory]
    [InlineData("return { apply: (ctx) => host.call(\"ping\", { a: 1 }) }", "ping")]
    [InlineData("return { apply: (ctx) => host.call(\"listServices\") }", "listServices")]
    public async Task HostCallRequiresApprovalAndUsesRunIdentity(string code, string method)
    {
        using var f = new Fixture(new[] { Inactive }, Started, Code(code), new { ok = true, value = "reply" }, Settled, new[] { Active });
        var result = await f.Start();
        Assert.False(result.Failed, result.Message);
        Assert.Equal(1, f.View.Requests);
        var (endpoint, args) = f.Calls[3];
        Assert.Equal("dynamicCordisRunner/invoke", endpoint);
        Assert.Equal("p", args.GetProperty("pluginId").GetString());
        Assert.Equal("r", args.GetProperty("pluginRunId").GetString());
        Assert.Equal(method, args.GetProperty("method").GetString());
        Assert.False(args.TryGetProperty("agentId", out _));
        if (method == "ping") Assert.Equal(1, args.GetProperty("args").GetProperty("a").GetInt32());
        else Assert.Equal(JsonValueKind.Null, args.GetProperty("args").ValueKind);
    }

    [Fact]
    public async Task ButtonExecutesItsHandlerAndRetiresStaleButtons()
    {
        const string code = """
            return { inject:['slots'], apply(ctx) {
              ctx.slots.register({ name: 'root' }, () => {
                const [count, setCount] = React.useState(0)
                return React.createElement('button', { onClick: async () => {
                  const result = await host.call('next', { count })
                  setCount(result.count)
                } }, 'Count ' + count)
              })
            } }
            """;
        using var f = new Fixture(new[] { Inactive }, Started, Code(code), Settled, new[] { Active },
            new { ok = true, value = new { count = 7 } });
        Assert.False((await f.Start()).Failed);
        var button = Assert.Single(f.View.Controls).Node!;
        Assert.Equal("Count 0", Assert.Single(button.Children).Text);
        Assert.NotNull(button.Action);
        var client = f.View.Client!;
        Assert.Null(await client.Display(button.Action));
        Assert.Equal(0, f.Calls[5].Args.GetProperty("args").GetProperty("count").GetInt32());
        var updated = Assert.Single(f.View.Controls).Node!;
        Assert.Equal("Count 7", Assert.Single(updated.Children).Text);
        Assert.Null(await client.Display(button.Action));
        f.Runner.Dispose();
        Assert.Null(await client.Display(updated.Action));
        Assert.Equal(6, f.Calls.Count);
    }

    [Theory]
    [InlineData("return () => fetch('https://invalid')")]
    [InlineData("return () => host.call('ping', host)")]
    [InlineData("return () => ({}).constructor.constructor('return this')()")]
    [InlineData("return { apply() { while(true){} } }")]
    [InlineData("return { apply() { const f = () => f(); f() } }")]
    [InlineData("return { apply(ctx) { ctx.slots.register({name:'root'}, () => null) } }")]
    [InlineData("return { apply(ctx) { throw new Error('private text') } }")]
    public async Task StartupFailureSettlesOnlyTheNewActivation(string code)
    {
        using var f = new Fixture(new[] { Inactive }, Started, Code(code), Failed, new[] { Inactive });
        Assert.True((await f.Start()).Failed);
        Assert.True(f.View.Removed);
        Assert.Equal(0, f.View.Requests);
        var (endpoint, args) = f.Calls[3];
        Assert.Equal("dynamicCordisRunner/settleUserRun", endpoint);
        var failure = args.GetProperty("resolution");
        Assert.True(failure.GetProperty("startedHere").GetBoolean());
        Assert.Equal("client-half-failed", failure.GetProperty("reason").GetString());
        Assert.Equal("r", failure.GetProperty("pluginRunId").GetString());
        Assert.DoesNotContain("private", args.GetRawText());
        Assert.Equal(5, f.Calls.Count);
    }

    [Fact]
    public async Task AttachingNeverRetractsAnExistingRunOnSourceMismatch()
    {
        var attached = new { ok = true, pluginId = "p", packageId = "v2", pluginRunId = "r", startedHere = false };
        using var f = new Fixture(new[] { Active }, attached, Code("return () => host.call('ping')", "other"), Failed, new[] { Active });
        Assert.True((await f.Start(Active)).Failed);
        Assert.False(f.Calls[3].Args.GetProperty("resolution").GetProperty("startedHere").GetBoolean());
        Assert.Equal(0, f.View.Requests);
    }

    [Fact]
    public async Task DeclinedMethodNeverReachesInvoke()
    {
        using var f = new Fixture(new[] { Inactive }, Started, Code("return () => host.call('ping')"), Failed, new[] { Inactive });
        f.View.ApproveCalls = false;
        Assert.True((await f.Start()).Failed);
        Assert.Equal(1, f.View.Requests);
        Assert.DoesNotContain(f.Calls, c => c.Method.EndsWith("/invoke"));
    }

    [Fact]
    public async Task NavigationCancelsPendingInvocationAndStillSettlesTheRun()
    {
        using var cancel = new CancellationTokenSource();
        using var f = new Fixture(new[] { Inactive }, Started, Code("return () => host.call('ping')"), Failed);
        f.View.CancelOnCall = cancel;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            f.Runner.Activate(Inactive, Script, f.View, cancel.Token));
        Assert.True(f.View.Removed);
        Assert.Equal(4, f.Calls.Count);
        Assert.Equal("dynamicCordisRunner/settleUserRun", f.Calls[3].Method);
        Assert.False(f.Calls[3].Args.GetProperty("resolution").GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task HandlerFailureSettlesTheClientWithoutLeakingTheHostMessage()
    {
        using var f = new Fixture(new[] { Inactive }, Started, Code("return () => host.call('ping')"),
            new { ok = false, code = "handler-error", message = "private" }, Failed, new[] { Inactive });
        var result = await f.Start();
        Assert.True(result.Failed);
        Assert.True(f.View.Removed);
        Assert.DoesNotContain("private", result.Message);
        Assert.DoesNotContain("private", f.Calls[4].Args.GetRawText());
        Assert.Equal("dynamicCordisRunner/settleUserRun", f.Calls[4].Method);
    }

    [Fact]
    public async Task RejectedSettlementNeverInstallsControls()
    {
        using var f = new Fixture(new[] { Inactive }, Started, Code("return () => {}"), Failed, new[] { Active });
        Assert.True((await f.Start()).Failed);
        Assert.Null(f.View.Client);
        Assert.True(f.View.Removed);
    }

    [Fact]
    public async Task ExpansionIsBoundedBeforeCallingHost()
    {
        var steps = string.Concat(Enumerable.Range(1, 16).Select(i => $"const a{i} = [a{i-1}, a{i-1}];"));
        var code = "return () => { const a0 = 'data';" + steps + "host.call('ping', a16) }";
        using var f = new Fixture(new[] { Inactive }, Started, Code(code), Failed, new[] { Inactive });
        Assert.True((await f.Start()).Failed);
        Assert.Equal(0, f.View.Requests);
        Assert.DoesNotContain(f.Calls, c => c.Method.EndsWith("/invoke"));
    }

    [Fact]
    public async Task OnlyExactPendingRequestCanBeApproved()
    {
        var pending = Inactive with { LatestRun = new("v2", "r", "awaiting-approval", "q", true, Running, Running, "run") };
        var changed = pending with { LatestRun = pending.LatestRun! with { ApprovalRequestId = "q2" } };
        using var f = new Fixture(new[] { changed }, new[] { pending }, Started, Code("return () => {}"), new { accepted = true }, new[] { Active });
        Assert.True((await f.Start(pending)).Failed);
        Assert.Single(f.Calls);
        Assert.False((await f.Start(pending)).Failed);
        Assert.Equal("q", f.Calls[2].Args.GetProperty("requestId").GetString());
        Assert.False(f.Calls[2].Args.GetProperty("approveFutureVersions").GetBoolean());
        Assert.Equal("dynamicCordisRunner/resolveRequestRun", f.Calls[4].Method);
        Assert.Equal("q", f.Calls[4].Args.GetProperty("requestId").GetString());
    }

    [Fact]
    public async Task ForbiddenButtonActionReportsGuardOnceAndRemovesControls()
    {
        const string code = """
            return { inject: ['slots'], apply(ctx) {
              ctx.slots.register({name:'root'}, () => React.createElement('button', {onClick: () => globalThis.fetch('private')}, 'go'))
            } }
            """;
        using var f = new Fixture(new[] { Inactive }, Started, Code(code), Settled, new[] { Active }, null!);
        Assert.False((await f.Start()).Failed);
        var button = Assert.Single(f.View.Controls).Node!;
        var client = f.View.Client!;
        Assert.NotNull(await client.Display(button.Action));
        Assert.Null(await client.Display(button.Action));
        Assert.True(f.View.Removed);
        Assert.Empty(f.View.Controls);
        var (method, args) = f.Calls[5];
        Assert.Equal("dynamicCordisRunner/reportClientGuardFailure", method);
        Assert.Equal("a", args.GetProperty("agentId").GetString());
        Assert.Equal("r", args.GetProperty("pluginRunId").GetString());
        Assert.DoesNotContain("private", args.GetRawText());
        Assert.Equal(6, f.Calls.Count);
    }

    [Theory]
    [InlineData("() => { throw new Error('private') }", false)]
    [InlineData("() => React.createElement('span', null, 'hello')", true)]
    public async Task RenderFailureRetiresTheEntryBeforeReporting(string component, bool failNative)
    {
        var source = "return {inject:['slots'],apply(ctx){ctx.slots.register({name:'root'}," + component + ")}}";
        using var f = new Fixture(new[] { Inactive }, Started, Code(source), Settled, new[] { Active }, null!, new[] { Active });
        f.View.FailRender = failNative;
        Assert.True((await f.Start()).Failed);
        Assert.True(f.View.Removed);
        var (method, args) = f.Calls[5];
        Assert.Equal("dynamicCordisRunner/reportRenderFailure", method);
        Assert.Equal("root", args.GetProperty("failure").GetProperty("slot").GetString());
        Assert.True(args.GetProperty("failure").GetProperty("abdicated").GetBoolean());
        Assert.DoesNotContain("private", args.GetRawText());
        Assert.False(f.Runner.Loaded(Active));
    }
}
