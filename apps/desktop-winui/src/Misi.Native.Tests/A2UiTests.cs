using System.Text.Json;
using System.Text.Json.Nodes;
using Misi.Native.Core.Parity;
using Misi.Native.Core.Host;
using Misi.Native.Core.Protocol;
using Misi.Native.Core.Rendering;
using Xunit;

namespace Misi.Native.Tests;

public sealed class A2UiTests
{
    private static JsonObject Parse(string json) => JsonNode.Parse(json)!.AsObject();
    private static JsonArray ParseArray(string json) => JsonNode.Parse(json)!.AsArray();

    [Fact]
    public void ExpressionsAndNestedPropertiesShareTheDepthBudget()
    {
        var expressions = new A2UiExpressions(new JsonObject());
        JsonNode call = "ok";
        for (var i = 0; i < 12; i++)
            call = new JsonObject { ["call"] = "upper", ["args"] = new JsonArray(call) };
        Assert.Equal("OK", expressions.Evaluate(call)?.GetValue<string>());
        Assert.Equal("OK", expressions.ResolveProp(call)?.GetValue<string>());
        var record = new JsonObject { ["nested"] = call };
        Assert.Null(expressions.ResolveProp(record)!["nested"]);
        Assert.Null(expressions.Evaluate(new JsonObject { ["call"] = "upper", ["args"] = new JsonArray(call.DeepClone()) }));

        JsonNode nested = "ok";
        for (var i = 0; i < 512; i++) nested = new JsonArray(nested);
        var resolved = expressions.ResolveProp(nested);
        for (var i = 0; i <= 12; i++) resolved = Assert.IsType<JsonArray>(resolved)[0];
        Assert.Null(resolved);
    }

    private static readonly object Creation = new
    {
        surfaceId = "form", catalogId = "dsh.a2ui.v1", root = "a", placement = "inline", title = "表单",
        components = new[] { new { id = "a", type = "TextField", props = new { bind = "/name" } } },
        dataModel = new { name = "初始" }, waitForAction = true, callId = "wait",
    };

    private static JsonElement Event(int seq, string type, object data) =>
        JsonSerializer.SerializeToElement(new { type = "event", @event = new { type, seq, data, time = 123 } });

    [Fact]
    public void PartialChangesKeepTheWaitAndCloseInPlace()
    {
        var messages = new List<NativeConversationMessage>();
        var transcript = new SessionTranscript(messages);
        transcript.Apply(Event(1, "a2ui/create", Creation));
        var message = Assert.Single(messages);
        transcript.Apply(Event(2, "a2ui/update", new
        {
            surfaceId = "form", title = "修改", callId = "update",
            components = new[] { new { id = "b", type = "Text" } },
            dataPatches = new[] { new { path = "/name", value = "新值" } },
        }));
        Assert.Equal(2, message.Surface!.Components.Count);
        Assert.Equal("新值", (string?)message.Surface.Data["name"]);
        Assert.Equal("wait", message.Surface.CallId);
        transcript.Apply(Event(3, "tool/result", new { message = new { toolCallId = "update" } }));
        Assert.Equal("awaiting_action", message.Surface.Status);
        transcript.Apply(Event(4, "tool/result", new { message = new { toolCallId = "wait" } }));
        Assert.Equal("active", message.Surface.Status);
        transcript.Apply(Event(5, "a2ui/delete", new { surfaceId = "form" }));
        Assert.Equal("closed", message.Surface.Status);
        Assert.Equal(3, message.Surface.Revision);
    }

    [Fact]
    public void ToolResultSettlesItsOriginalCallAcrossTheInteractiveCard()
    {
        var messages = new List<NativeConversationMessage>();
        var transcript = new SessionTranscript(messages);
        transcript.Apply(Event(1, "assistant/message", new
        {
            message = new { content = new[] { new { type = "tool-call", name = "render_ui", id = "wait", arguments = "{}" } } },
        }));
        transcript.Apply(Event(2, "tool/call", new { callId = "wait", name = "render_ui" }));
        transcript.Apply(Event(3, "a2ui/create", Creation));
        Assert.True(Assert.Single(messages[0].ToolCalls).SurfaceCreated);
        transcript.Apply(Event(4, "tool/result", new
        {
            message = new { toolCallId = "wait", isError = true, content = new[] { new { type = "text", text = "取消" } } },
        }));
        Assert.Equal(2, messages.Count);
        var tool = Assert.Single(messages[0].ToolCalls);
        Assert.True(tool.IsCompleted && tool.IsError);
        Assert.Equal("取消", tool.OutputPreview);
        Assert.Equal("active", messages[1].Surface!.Status);
    }

    [Fact]
    public void OnlyHumanMessagesAppearAsUserBubbles()
    {
        var messages = new List<NativeConversationMessage>();
        var transcript = new SessionTranscript(messages);
        var seq = 0;
        foreach (var kind in new[] { "runtime-context", "skill-catalog", "time-context", "user" })
            transcript.Apply(Event(++seq, "user/message", new { source = new { kind }, text = "<system-reminder>" }));
        Assert.Equal("<system-reminder>", Assert.Single(messages).RawText);
    }

    [Fact]
    public void DynamicChoiceLabelsAndChecksReadTheCurrentListItem()
    {
        var data = Parse("""{"items":[{"title":"北京","count":2}]}""");
        var expressions = new A2UiExpressions(data, "/items/0");
        var options = JsonNode.Parse("""[{"label":{"path":"./title"},"value":"bj"}]""");
        Assert.Equal("北京", (string?)expressions.ResolveProp(options)![0]!["label"]);
        var valid = Parse("""{"call":"range","args":[{"path":"./count"},1,3]}""");
        Assert.True(A2UiExpressions.Truth(expressions.Evaluate(valid)));
        var summary = Parse("""{"call":"formatString","args":["{0} × {}",{"path":"./title"}]}""");
        Assert.Equal("北京 × 北京", (string?)expressions.Evaluate(summary));
    }

    [Fact]
    public void SnapshotUsesProjectionEvenWhenCreationHasPagedOut()
    {
        var messages = new List<NativeConversationMessage>();
        var transcript = new SessionTranscript(messages);
        var surface = JsonSerializer.SerializeToNode(Creation)!.AsObject();
        surface["status"] = "active";
        surface["revision"] = 7;
        var snapshot = JsonSerializer.SerializeToElement(new
        {
            type = "snapshot", records = new[] { Event(6, "a2ui/update", new { surfaceId = "form", title = "旧值" }) },
            cursor = 7, assistantStream = new { revision = 0 },
            projections = new { values = new { a2uiSurfaces = new { surfaces = new[] { surface } } } },
        });
        transcript.Apply(snapshot);
        transcript.Apply(snapshot);
        transcript.Apply(Event(7, "a2ui/delete", new { surfaceId = "form" }));
        var restored = Assert.Single(messages).Surface!;
        Assert.Equal("表单", restored.Title);
        Assert.Equal(7, restored.Revision);
        Assert.Equal("active", restored.Status);
        transcript.Apply(Event(8, "a2ui/update", new
        {
            surfaceId = "form", replaceComponents = true, components = new[] { new { id = "x", type = "Badge" } },
            root = "x", replaceDataModel = new { count = 5 },
        }));
        Assert.False(messages[0].Surface!.Data.ContainsKey("name"));
        Assert.Equal("x", Assert.Single(messages[0].Surface!.Components).Key);
        transcript.Apply(Event(9, "user/message", new
        {
            source = new { kind = "a2ui-action", surfaceId = "form", actionName = "accept", sourceComponentId = "x" },
            content = new[] { new { type = "text", text = """{"kind":"a2ui_user_action","context":{"count":5}}""" } },
        }));
        Assert.Equal("accept", (string?)Assert.Single(messages).Surface!.LastAction!["actionName"]);
    }

    [Fact]
    public void ScopedActionsUseEditedValuesAndOmitUnresolvedPaths()
    {
        var data = Parse("""{"rows":[{"a/b":false}],"count":1,"empty":null}""");
        var action = Parse("""{"kind":"setData","patches":[{"path":"./a~1b","value":{"call":"not","args":[{"path":"./a~1b"}]}}]}""");
        var changes = new A2UiExpressions(data, "/rows/0").LocalChanges(action).ToArray();
        var model = A2UiData.Patch(data, changes);
        var expressions = new A2UiExpressions(model, "/rows/0");
        var request = expressions.DispatchInput("form", "save",
            Parse("""{"kind":"event","name":"ok","context":{"v":{"path":"./a~1b"}},"includePaths":["/empty","/missing","./a~1b"]}"""),
            new JsonArray(changes));
        Assert.True((bool)request["context"]!["v"]!);
        Assert.True(request["context"]!.AsObject().ContainsKey("/empty"));
        Assert.False(request["context"]!.AsObject().ContainsKey("/missing"));
        Assert.Equal("/rows/0/a~1b", (string?)request["dataPatches"]![0]!["path"]);
        Assert.False((bool)data["rows"]![0]!["a/b"]!);
        Assert.Throws<InvalidDataException>(() => A2UiData.Patch(model, [Parse("""{"path":"/rows/4","value":0}""")]));
        Assert.Null(A2UiData.Resolve("/__proto__/unsafe"));
        Assert.Empty(A2UiData.Patch(model, [Parse("""{"path":"/rows/0","remove":true}""")])["rows"]!.AsArray());
    }

    [Fact]
    public void PlacementsDrivesTheLocalDockAndServerChangesMoveIt()
    {
        Assert.Equal(A2UiDockLocation.Sidebar, A2UiDocking.Initial("sidebar"));
        Assert.Equal(A2UiDockLocation.Float, A2UiDocking.Initial("float"));
        Assert.Equal(A2UiDockLocation.Inline, A2UiDocking.Initial("unknown"));
        Assert.Equal("float", A2UiDocking.Text(A2UiDockLocation.Float));
        var local = A2UiDocking.Parse("sidebar");
        Assert.Equal(local, A2UiDocking.Merge(local, "sidebar", "sidebar"));
        Assert.Equal(A2UiDockLocation.Float, A2UiDocking.Merge(local, "sidebar", "float"));
    }

    [Fact]
    public void UpdateChangesSurfacePlacementFromTheProtocol()
    {
        var messages = new List<NativeConversationMessage>();
        var transcript = new SessionTranscript(messages);
        transcript.Apply(Event(1, "a2ui/create", Creation));
        var message = Assert.Single(messages);
        transcript.Apply(Event(2, "a2ui/update", new { surfaceId = "form", placement = "sidebar" }));
        Assert.Equal("sidebar", message.Surface!.Placement);
        transcript.Apply(Event(3, "a2ui/update", new { surfaceId = "form", placement = "float" }));
        Assert.Equal("float", message.Surface!.Placement);
    }

    [Fact]
    public void ChartModelNormalizesSeriesScaleAndLegend()
    {
        var series = ParseArray("""[{"key":"a","label":"计划"},{"key":"b"}]""");
        var data = ParseArray("""[{"label":"一","a":3,"b":2},{"label":"二","a":5,"b":4}]""");
        var bar = A2UiChartModel.Read("趋势", null, series, data, null);
        Assert.Equal(A2UiChartKinds.Bar, bar.Kind);
        Assert.Equal(2, bar.Series.Length);
        Assert.Equal("b", bar.Series[1].Label);
        Assert.Equal(5, bar.Scale);
        Assert.Equal(0, bar.Floor);
        Assert.Equal(8, bar.Legend[0].Value);
        Assert.Equal(6, bar.Legend[1].Value);
        var limited = A2UiChartModel.Read("趋势", "stackedBar", series, data, 20);
        Assert.Equal(A2UiChartKinds.StackedBar, limited.Kind);
        Assert.Equal(20, limited.Scale);
        var loose = ParseArray("""[{"label":"甲","value":6},{"label":"乙","value":2}]""");
        var donut = A2UiChartModel.Read("占比", "donut", null, loose, null);
        Assert.Equal(A2UiChartKinds.Donut, donut.Kind);
        Assert.Equal("value", Assert.Single(donut.Series).Key);
        Assert.Equal(2, donut.Legend.Length);
        Assert.Equal("甲", donut.Legend[0].Label);
        Assert.Equal(6, donut.Legend[0].Value);
        Assert.Empty(A2UiChartModel.Read("空", "line", series, ParseArray("""[]"""), null).Points);
        Assert.Equal(A2UiChartKinds.Line, A2UiChartModel.Read("线", "line", series, data, null).Kind);
    }

    [Fact]
    public void ChartModelKeepsTheSignOfMixedProfitAndLoss()
    {
        var series = ParseArray("""[{"key":"a","label":"收入"},{"key":"b","label":"成本"}]""");
        var data = ParseArray("""[{"label":"一","a":4,"b":-2},{"label":"二","a":-3,"b":5}]""");
        var bar = A2UiChartModel.Read("盈亏", "bar", series, data, null);
        Assert.Equal(5, bar.Scale);
        Assert.Equal(-3, bar.Floor);
        Assert.Equal(1, bar.Legend[0].Value);
        Assert.Equal(3, bar.Legend[1].Value);
        var stacked = A2UiChartModel.Read("盈亏", "stackedBar", series, data, null);
        Assert.Equal(4, stacked.Scale);
        Assert.Equal(-3, stacked.Floor);
        var line = A2UiChartModel.Read("盈亏", "line", series, data, null);
        Assert.Equal(5, line.Scale);
        Assert.Equal(-3, line.Floor);
        var loss = ParseArray("""[{"label":"甲","value":-4},{"label":"乙","value":6}]""");
        var donut = A2UiChartModel.Read("占比", "donut", null, loss, null);
        Assert.Equal(0, donut.Floor);
        Assert.Equal(-4, donut.Legend[0].Value);
        Assert.Equal(6, donut.Legend[1].Value);
    }

    [Fact]
    public async Task DesktopHostAdvertisesCatalogAndRefusesUnknownSurface()
    {
        var directory = Environment.GetEnvironmentVariable("MISI_A2UI_HOST_TEST_DIR");
        if (string.IsNullOrEmpty(directory)) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(55));
        var token = timeout.Token;
        await using var host = new HostProcessManager();
        var connection = await host.StartAsync(new HostLaunchOptions
        {
            ProfileDir = Path.Combine(directory, "profile"), HomeDir = Path.Combine(directory, "home"),
            CompileCacheDir = Path.Combine(directory, "cache"),
        }, token);
        using var rpc = new DshRpcClient(connection.BaseUri, connection.Secret);
        var catalogs = await rpc.CallRawAsync(RemoteEndpoint.A2ui.ListCatalogs, new { }, token);
        Assert.Contains(catalogs.EnumerateArray(), item => item.GetProperty("id").GetString() == "dsh.a2ui.v1");
        await using var mux = new RemoteMuxClient(connection.BaseUri, connection.Secret);
        await mux.ConnectAsync(token);
        var api = new DshApiClient(rpc, mux);
        var workspace = await api.InitializeDefaultWorkspaceAsync(token);
        var session = await api.CreateSessionAsync(workspace?.WorkspaceId, ct: token);
        await using var follow = await api.FollowSessionAsync(session, token);
        var snapshot = (await follow.Reader.ReadAsync(token)).Value;
        new SessionTranscript([]).Apply(snapshot);
        Assert.True(snapshot.GetProperty("projections").GetProperty("values").TryGetProperty("a2uiSurfaces", out _));
        var input = new A2UiExpressions(new JsonObject()).DispatchInput("missing", "button",
            Parse("""{"kind":"event","name":"submit"}"""), new JsonArray());
        Assert.Equal(A2UiDelivery.NotFound, await A2UiActions.SendAsync(rpc, session, input, token));
    }
}
