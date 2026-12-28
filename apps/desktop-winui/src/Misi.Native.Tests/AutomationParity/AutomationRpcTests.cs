using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Misi.Native.Core.AutomationParity;
using Misi.Native.Core.Host;
using Misi.Native.Core.Protocol;
using Xunit;

namespace Misi.Native.Tests;

public sealed class AutomationRpcTests
{
    private static JsonElement Json(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static int GetFreePort()
    {
        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        return ((IPEndPoint)tcp.LocalEndpoint).Port;
    }

    private static object Ok(string rpcId, object value)
        => new { type = "server-response", rpcId, result = new { ok = true, value } };

    private static object OkVoid(string rpcId)
        => new { type = "server-response", rpcId, result = new { ok = true } };

    private static object Fail(string rpcId, string code, string message, object? details = null)
        => new
        {
            type = "server-response", rpcId,
            result = new { ok = false, error = new { code, message, details = details ?? new { } } },
        };

    private static object Entry(string id, string kind = "after", string status = "active")
        => new
        {
            id, kind, title = "任务", prompt = "内容", status,
            scheduledAt = "2026-12-31T09:00:00Z", updatedAt = "2026-12-30T00:00:00Z",
            target = new { kind = "new_once" },
        };

    private sealed record Captured(string Method, string ArgsJson);

    private static HttpListener StartListener(string prefix)
    {
        var listener = new HttpListener();
        listener.Prefixes.Add(prefix);
        listener.Start();
        return listener;
    }

    private static async Task<string> ReadBodyAsync(HttpListenerContext ctx)
    {
        using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
        return await reader.ReadToEndAsync();
    }

    [Fact]
    public async Task Client_SendsExactScheduleWirePayloadsAndReadsOutcomes()
    {
        var secret = HostSecret.Generate();
        var port = GetFreePort();
        var prefix = $"http://127.0.0.1:{port}/";
        using var listener = StartListener(prefix);
        using var serverCts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var captured = new List<Captured>();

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

                var body = await ReadBodyAsync(ctx);
                using var reqDoc = JsonDocument.Parse(body);
                var rpcId = reqDoc.RootElement.GetProperty("rpcId").GetString()!;
                var method = reqDoc.RootElement.GetProperty("method").GetString()!;
                var args = reqDoc.RootElement.GetProperty("payload").GetProperty("args");
                lock (captured) captured.Add(new Captured(method, args.GetRawText()));

                object resp;
                switch (method)
                {
                    case "schedule/catalog":
                        resp = Ok(rpcId, new[] { Entry("task-1") });
                        break;
                    case "schedule/create":
                        resp = Ok(rpcId, Entry("task-new"));
                        break;
                    case "schedule/edit":
                    {
                        var request = args.GetProperty("request");
                        var id = request.GetProperty("id").GetString()!;
                        var action = request.GetProperty("action").GetString();
                        if (id == "invalid-id")
                        {
                            resp = Fail(rpcId, "schedule/input-invalid", "invalid", new { code = "not_future" });
                            break;
                        }

                        if (id == "conflict-id")
                        {
                            resp = Ok(rpcId, new { id, code = "schedule_conflict" });
                            break;
                        }

                        if (action == "delete")
                        {
                            resp = Ok(rpcId, new { id, deleted = true });
                            break;
                        }

                        var active = request.TryGetProperty("patch", out var patch) && patch.TryGetProperty("active", out var activeElement)
                            && activeElement.GetBoolean();
                        resp = Ok(rpcId, Entry(id, "after", active ? "active" : "paused"));
                        break;
                    }

                    case "schedule/run":
                    {
                        var id = args.GetProperty("request").GetProperty("id").GetString()!;
                        resp = id switch
                        {
                            "pending-id" => Ok(rpcId, new { id, code = "schedule_execution_pending" }),
                            "missing-id" => Ok(rpcId, new { id, code = "schedule_not_found" }),
                            _ => Ok(rpcId, Entry(id)),
                        };
                        break;
                    }

                    case "schedule/view":
                    {
                        var id = args.GetProperty("request").GetProperty("id").GetString()!;
                        resp = id == "missing-id"
                            ? Ok(rpcId, new { id, code = "schedule_not_found" })
                            : Ok(rpcId, Entry(id));
                        break;
                    }

                    case "schedule/history":
                    {
                        var request = args.GetProperty("request");
                        var id = request.GetProperty("id").GetString()!;
                        if (id == "missing-id")
                        {
                            resp = Ok(rpcId, new { id, code = "schedule_not_found" });
                            break;
                        }

                        var before = request.TryGetProperty("before", out var beforeElement) ? beforeElement.GetString() : null;
                        if (before == "old-cursor")
                        {
                            resp = Ok(rpcId, new { id, code = "delivery_cursor_not_found" });
                            break;
                        }

                        if (before == "next-1")
                        {
                            resp = Ok(rpcId, new
                            {
                                id,
                                records = new[]
                                {
                                    new
                                    {
                                        scheduledAt = "2026-12-23T09:00:00Z", deliveredAt = "2026-12-23T09:00:01Z",
                                        messageId = "m1", targetSessionId = "s1",
                                    },
                                },
                                earlierRecordsUnavailable = false, earlierRecordsPruned = false,
                                retention = new { days = 7, records = 50 },
                            });
                            break;
                        }

                        resp = Ok(rpcId, new
                        {
                            id,
                            records = new[]
                            {
                                new
                                {
                                    scheduledAt = "2026-12-24T09:00:00Z", deliveredAt = "2026-12-24T09:00:01Z",
                                    messageId = "m2", targetSessionId = "s1", prompt = "内容",
                                },
                                new
                                {
                                    scheduledAt = "2026-12-24T10:00:00Z", deliveredAt = "2026-12-24T10:00:01Z",
                                    messageId = "m3", targetSessionId = "s1", prompt = "第二条",
                                },
                            },
                            earlierRecordsUnavailable = false, earlierRecordsPruned = false,
                            retention = new { days = 7, records = 50 }, nextBefore = "next-1",
                        });
                        break;
                    }

                    case "schedule/deleteInactive":
                        resp = Ok(rpcId, new { deleted = 2 });
                        break;
                    case "schedule/deliveryLimits":
                        resp = Ok(rpcId, new { newSessionIntervalSeconds = 300000 });
                        break;
                    default:
                        resp = Fail(rpcId, "gateway/not-found", "unknown");
                        break;
                }

                var bytes = JsonSerializer.SerializeToUtf8Bytes(resp);
                ctx.Response.ContentType = "application/json";
                await ctx.Response.OutputStream.WriteAsync(bytes);
                ctx.Response.Close();
            }
        });

        string LastArgs(string method)
        {
            lock (captured)
            {
                for (var i = captured.Count - 1; i >= 0; i--)
                {
                    if (captured[i].Method == method) return captured[i].ArgsJson;
                }
            }

            throw new InvalidOperationException($"no captured request for {method}");
        }

        var baseUri = new Uri(prefix);
        using var rpc = new DshRpcClient(baseUri, secret);
        var client = new AutomationParityClient(rpc);

        var tasks = await client.CatalogAsync();
        Assert.Single(tasks);
        Assert.Equal("task-1", tasks[0].Id);
        Assert.False(Json(LastArgs("schedule/catalog")).TryGetProperty("request", out _));

        var afterDraft = new ScheduleDraft { Title = " 标题 ", Prompt = " 内容 ", Kind = ScheduleRuleKind.After, AfterSeconds = "120" };
        var created = await client.CreateAsync(afterDraft);
        Assert.Equal("task-new", created.Id);
        var createArgs = Json(LastArgs("schedule/create"));
        Assert.False(createArgs.TryGetProperty("title", out _));
        var createRequest = createArgs.GetProperty("request");
        Assert.Equal("标题", createRequest.GetProperty("title").GetString());
        Assert.Equal("内容", createRequest.GetProperty("prompt").GetString());
        Assert.Equal("after", createRequest.GetProperty("timing").GetProperty("kind").GetString());
        Assert.Equal(120, createRequest.GetProperty("timing").GetProperty("after_seconds").GetInt32());
        Assert.Equal("new_once", createRequest.GetProperty("target").GetProperty("kind").GetString());

        var weeklyDraft = new ScheduleDraft
        {
            Title = "周报", Prompt = "整理", Kind = ScheduleRuleKind.Weekly, LocalTime = "09:30",
            TimeZone = "Asia/Shanghai", Weekdays = "5,1,3", TargetKind = "session", TargetSessionId = "sess-9",
        };
        var edited = await client.EditAsync("task-1", weeklyDraft, "2026-12-30T00:00:00Z");
        Assert.Equal(ScheduleEditOutcomeKind.Updated, edited.Kind);
        Assert.Equal("task-1", edited.Task!.Id);
        var editArgs = Json(LastArgs("schedule/edit"));
        var editRequest = editArgs.GetProperty("request");
        Assert.Equal("task-1", editRequest.GetProperty("id").GetString());
        Assert.Equal("update", editRequest.GetProperty("action").GetString());
        Assert.Equal("2026-12-30T00:00:00Z", editRequest.GetProperty("expectedUpdatedAt").GetString());
        var patch = editRequest.GetProperty("patch");
        Assert.Equal("周报", patch.GetProperty("title").GetString());
        Assert.Equal("weekly", patch.GetProperty("timing").GetProperty("kind").GetString());
        Assert.Equal("09:30:00", patch.GetProperty("timing").GetProperty("weekly").GetProperty("time").GetString());
        var days = patch.GetProperty("timing").GetProperty("weekly").GetProperty("weekdays");
        Assert.Equal(3, days.GetArrayLength());
        Assert.Equal(1, days[0].GetInt32());
        Assert.Equal(3, days[1].GetInt32());
        Assert.Equal(5, days[2].GetInt32());
        Assert.Equal("session", patch.GetProperty("target").GetProperty("kind").GetString());
        Assert.Equal("sess-9", patch.GetProperty("target").GetProperty("sessionId").GetString());
        Assert.False(patch.TryGetProperty("active", out _));

        var paused = await client.SetActiveAsync("task-1", false, "2026-12-30T00:00:00Z");
        Assert.Equal("paused", paused.Task!.Status);
        var pauseRequest = Json(LastArgs("schedule/edit")).GetProperty("request");
        Assert.False(pauseRequest.GetProperty("patch").GetProperty("active").GetBoolean());
        Assert.Equal("2026-12-30T00:00:00Z", pauseRequest.GetProperty("expectedUpdatedAt").GetString());

        var resumed = await client.SetActiveAsync("task-1", true, null);
        Assert.Equal("active", resumed.Task!.Status);
        var resumeRequest = Json(LastArgs("schedule/edit")).GetProperty("request");
        Assert.True(resumeRequest.GetProperty("patch").GetProperty("active").GetBoolean());
        Assert.False(resumeRequest.TryGetProperty("expectedUpdatedAt", out _));

        var deleted = await client.DeleteAsync("task-1", "2026-12-30T00:00:00Z");
        Assert.True(deleted.IsDeleted);
        var deleteArgs = Json(LastArgs("schedule/edit"));
        var deleteRequest = deleteArgs.GetProperty("request");
        Assert.Equal("delete", deleteRequest.GetProperty("action").GetString());
        Assert.Equal("2026-12-30T00:00:00Z", deleteRequest.GetProperty("expectedUpdatedAt").GetString());
        Assert.False(deleteRequest.TryGetProperty("patch", out _));

        var conflict = await client.EditAsync("conflict-id", afterDraft, null);
        Assert.True(conflict.IsConflict);
        Assert.False(Json(LastArgs("schedule/edit")).GetProperty("request").TryGetProperty("expectedUpdatedAt", out _));

        var invalid = await Assert.ThrowsAsync<RemoteError>(() => client.EditAsync("invalid-id", afterDraft, null));
        Assert.Equal("schedule/input-invalid", invalid.Code);
        Assert.Equal("执行时间必须晚于当前时间（not_future）", AutomationFormat.DescribeError(invalid));

        var ran = await client.RunAsync("task-1");
        Assert.Equal(ScheduleLookupKind.Available, ran.Kind);
        Assert.Equal("task-1", Json(LastArgs("schedule/run")).GetProperty("request").GetProperty("id").GetString());
        var pending = await client.RunAsync("pending-id");
        Assert.Equal(ScheduleLookupKind.ExecutionPending, pending.Kind);
        var runMissing = await client.RunAsync("missing-id");
        Assert.Equal(ScheduleLookupKind.NotFound, runMissing.Kind);

        var viewed = await client.ViewAsync("task-1");
        Assert.Equal(ScheduleLookupKind.Available, viewed.Kind);
        Assert.Equal("task-1", Json(LastArgs("schedule/view")).GetProperty("request").GetProperty("id").GetString());
        var viewMissing = await client.ViewAsync("missing-id");
        Assert.Equal(ScheduleLookupKind.NotFound, viewMissing.Kind);

        var firstPage = await client.HistoryAsync("task-1", 20);
        Assert.True(firstPage.HasPage);
        Assert.Equal(2, firstPage.Page!.Records.Length);
        Assert.Equal("m2", firstPage.Page.Records[0].MessageId);
        Assert.Equal("内容", firstPage.Page.Records[0].Prompt);
        Assert.Equal("next-1", firstPage.Page.NextBefore);
        Assert.Equal(7, firstPage.Page.RetentionDays);
        var historyRequest = Json(LastArgs("schedule/history")).GetProperty("request");
        Assert.Equal("task-1", historyRequest.GetProperty("id").GetString());
        Assert.Equal(20, historyRequest.GetProperty("limit").GetInt32());
        Assert.False(historyRequest.TryGetProperty("before", out _));

        var secondPage = await client.HistoryAsync("task-1", 20, "next-1");
        Assert.True(secondPage.HasPage);
        Assert.Single(secondPage.Page!.Records);
        Assert.Equal("m1", secondPage.Page.Records[0].MessageId);
        Assert.True(secondPage.Page.NextBefore is null);
        Assert.Equal("next-1", Json(LastArgs("schedule/history")).GetProperty("request").GetProperty("before").GetString());

        var cursorLost = await client.HistoryAsync("task-1", 20, "old-cursor");
        Assert.True(cursorLost.IsCursorNotFound);
        var historyMissing = await client.HistoryAsync("missing-id", 20);
        Assert.True(historyMissing.IsTaskNotFound);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.HistoryAsync("task-1", 0));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.HistoryAsync("task-1", 101));

        var cleared = await client.DeleteInactiveAsync();
        Assert.Equal(2, cleared.Deleted);
        Assert.False(Json(LastArgs("schedule/deleteInactive")).TryGetProperty("request", out _));

        var limits = await client.DeliveryLimitsAsync();
        Assert.Equal(300000L, limits.NewSessionIntervalSeconds);
        Assert.False(Json(LastArgs("schedule/deliveryLimits")).TryGetProperty("request", out _));

        await serverCts.CancelAsync();
        await serverTask;
    }

    [Fact]
    public async Task Client_ReadsProjectionsAndTogglesTeamMode()
    {
        var secret = HostSecret.Generate();
        var port = GetFreePort();
        var prefix = $"http://127.0.0.1:{port}/";
        using var listener = StartListener(prefix);
        using var serverCts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var captured = new List<Captured>();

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

                var body = await ReadBodyAsync(ctx);
                using var reqDoc = JsonDocument.Parse(body);
                var rpcId = reqDoc.RootElement.GetProperty("rpcId").GetString()!;
                var method = reqDoc.RootElement.GetProperty("method").GetString()!;
                var args = reqDoc.RootElement.GetProperty("payload").GetProperty("args");
                lock (captured) captured.Add(new Captured(method, args.GetRawText()));

                object resp;
                switch (method)
                {
                    case "session/projections":
                    {
                        var sessionId = args.GetProperty("request").GetProperty("sessionId").GetString()!;
                        if (sessionId == "sess-error")
                        {
                            resp = Fail(rpcId, "gateway/not-found", "missing session");
                            break;
                        }

                        if (sessionId == "sess-absent")
                        {
                            resp = OkVoid(rpcId);
                            break;
                        }

                        resp = Ok(rpcId, new
                        {
                            kind = "sequenced", asOfSeq = 7L,
                            values = new
                            {
                                agentTeam = new
                                {
                                    enabled = true,
                                    tasks = new[]
                                    {
                                        new
                                        {
                                            id = "team-1", revision = 2, subject = "整理", description = "说明",
                                            status = "in_progress", ownerId = "agent-1", ownerName = "一号",
                                            blockedBy = Array.Empty<string>(), writeScopes = new[] { "docs/**" },
                                            ready = true, writeScopeWarnings = Array.Empty<string>(),
                                        },
                                    },
                                },
                                subagentCatalog = new[]
                                {
                                    new { id = "sub-1", createdAt = 1700000000000L, mode = "continuable", label = "调研" },
                                },
                            },
                        });
                        break;
                    }

                    case "agentTeams/setEnabled":
                    {
                        var agentId = args.GetProperty("agentId").GetString()!;
                        resp = agentId == "sess-error"
                            ? Fail(rpcId, "agentTeams/lead-required", "not a team root")
                            : OkVoid(rpcId);
                        break;
                    }

                    default:
                        resp = Fail(rpcId, "gateway/not-found", "unknown");
                        break;
                }

                var bytes = JsonSerializer.SerializeToUtf8Bytes(resp);
                ctx.Response.ContentType = "application/json";
                await ctx.Response.OutputStream.WriteAsync(bytes);
                ctx.Response.Close();
            }
        });

        string LastArgs(string method)
        {
            lock (captured)
            {
                for (var i = captured.Count - 1; i >= 0; i--)
                {
                    if (captured[i].Method == method) return captured[i].ArgsJson;
                }
            }

            throw new InvalidOperationException($"no captured request for {method}");
        }

        using var rpc = new DshRpcClient(new Uri(prefix), secret);
        var client = new AutomationParityClient(rpc);

        var snapshot = await client.GetProjectionsAsync("sess-1");
        Assert.True(snapshot is not null);
        Assert.Equal(7L, snapshot!.AsOfSeq);
        Assert.Equal("sequenced", snapshot.Kind);
        Assert.True(snapshot.Team is not null);
        Assert.True(snapshot.Team!.Enabled);
        Assert.Equal("team-1", snapshot.Team.Tasks[0].Id);
        Assert.Equal("一号", snapshot.Team.Tasks[0].OwnerName);
        Assert.Equal("docs/**", snapshot.Team.Tasks[0].WriteScopes[0]);
        Assert.Equal("调研", snapshot.Subagents[0].Label);
        var projectionArgs = Json(LastArgs("session/projections"));
        Assert.False(projectionArgs.TryGetProperty("sessionId", out _));
        Assert.Equal("sess-1", projectionArgs.GetProperty("request").GetProperty("sessionId").GetString());

        var absent = await client.GetProjectionsAsync("sess-absent");
        Assert.True(absent is null);
        var projectionError = await Assert.ThrowsAsync<RemoteError>(() => client.GetProjectionsAsync("sess-error"));
        Assert.Equal("gateway/not-found", projectionError.Code);

        await client.SetTeamEnabledAsync("sess-1", true);
        var enableArgs = Json(LastArgs("agentTeams/setEnabled"));
        Assert.Equal("sess-1", enableArgs.GetProperty("agentId").GetString());
        Assert.True(enableArgs.GetProperty("enabled").GetBoolean());
        Assert.False(enableArgs.TryGetProperty("request", out _));

        await client.SetTeamEnabledAsync("sess-1", false);
        Assert.False(Json(LastArgs("agentTeams/setEnabled")).GetProperty("enabled").GetBoolean());

        var teamError = await Assert.ThrowsAsync<RemoteError>(() => client.SetTeamEnabledAsync("sess-error", true));
        Assert.Equal("agentTeams/lead-required", teamError.Code);
        await Assert.ThrowsAsync<ArgumentException>(() => client.SetTeamEnabledAsync(" ", true));
        await Assert.ThrowsAsync<ArgumentException>(() => client.GetProjectionsAsync(" "));

        await serverCts.CancelAsync();
        await serverTask;
    }

    [Fact]
    public async Task Client_PropagatesCancellationBeforeSending()
    {
        using var rpc = new DshRpcClient(new Uri("http://127.0.0.1:9/"), HostSecret.Generate());
        var client = new AutomationParityClient(rpc);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.CatalogAsync(cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.RunAsync("task-1", cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.HistoryAsync("task-1", 20, null, cts.Token));
    }
}
