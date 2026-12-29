using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Misi.Native.Core.AutomationParity;
using Misi.Native.Core.Protocol;
using Xunit;

namespace Misi.Native.Tests;

public sealed class AutomationModelTests
{
    private static JsonElement Json(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static JsonElement JsonOf(object value)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        using var doc = JsonDocument.Parse(bytes.AsMemory(0, bytes.Length));
        return doc.RootElement.Clone();
    }

    private static ScheduleTask ParseTask(string json) => AutomationJson.ParseTask(Json(json));

    private static ScheduleDraftException DraftError(Action action)
    {
        var error = Assert.Throws<ScheduleDraftException>(action);
        Assert.True(error.Message.Length > 0);
        return error;
    }

    [Fact]
    public void Parsers_DecodeTaskHistoryAndOutcomes()
    {
        var task = ParseTask("""
        {
          "id": "task-1", "kind": "weekly", "title": "周报", "prompt": "整理周报", "status": "paused",
          "scheduledAt": "2026-12-31T09:00:00Z", "createdAt": "2026-12-01T00:00:00Z", "updatedAt": "2026-12-30T00:00:00Z",
          "time": "09:30:00", "timeZone": "Asia/Shanghai", "weekdays": [1, 3, 5],
          "target": { "kind": "new_once", "sessionId": "sess-target", "create": { "cwd": "C:\\repo", "agentPreset": "office" } },
          "executionActive": true, "deliveryFloorEndsAt": "2026-12-31T08:59:00Z",
          "lastDelivery": {
            "scheduledAt": "2026-12-24T09:30:00Z", "deliveredAt": "2026-12-24T09:30:02Z",
            "messageId": "msg-1", "targetSessionId": "sess-target"
          }
        }
        """);
        Assert.Equal("task-1", task.Id);
        Assert.Equal("weekly", task.Kind);
        Assert.Equal("周报", task.Title);
        Assert.Equal("整理周报", task.Prompt);
        Assert.Equal("paused", task.Status);
        Assert.Equal("2026-12-30T00:00:00Z", task.UpdatedAt);
        Assert.Equal("Asia/Shanghai", task.TimeZone);
        Assert.Equal(3, task.Weekdays.Length);
        Assert.Equal(1, task.Weekdays[0]);
        Assert.Equal(5, task.Weekdays[2]);
        Assert.Equal("new_once", task.Target.Kind);
        Assert.Equal("sess-target", task.Target.SessionId);
        Assert.Equal("C:\\repo", task.Target.Cwd);
        Assert.Equal("office", task.Target.AgentPreset);
        Assert.True(task.ExecutionActive);
        Assert.Equal("2026-12-31T08:59:00Z", task.DeliveryFloorEndsAt);
        Assert.True(task.LastDelivery is not null);
        Assert.Equal("msg-1", task.LastDelivery!.MessageId);
        Assert.Equal("2026-12-24T09:30:02Z", task.LastDelivery.DeliveredAt);

        var page = AutomationJson.ParseHistoryPage(Json("""
        {
          "id": "task-1",
          "records": [
            { "scheduledAt": "2026-12-24T09:30:00Z", "deliveredAt": "2026-12-24T09:30:02Z", "messageId": "m2", "targetSessionId": "s2", "prompt": "内容二" },
            { "scheduledAt": "2026-12-23T09:30:00Z", "messageId": "m1", "targetSessionId": "s1" }
          ],
          "earlierRecordsUnavailable": false, "earlierRecordsPruned": true,
          "retention": { "days": 7, "records": 50 }, "nextBefore": "cursor-1"
        }
        """));
        Assert.Equal("task-1", page.Id);
        Assert.Equal(2, page.Records.Length);
        Assert.Equal("内容二", page.Records[0].Prompt);
        Assert.Equal("m2", page.Records[0].MessageId);
        Assert.True(page.Records[1].DeliveredAt is null);
        Assert.False(page.EarlierRecordsUnavailable);
        Assert.True(page.EarlierRecordsPruned);
        Assert.Equal(7, page.RetentionDays);
        Assert.Equal(50, page.RetentionRecords);
        Assert.Equal("cursor-1", page.NextBefore);

        var deleted = AutomationJson.ParseEditOutcome(Json("""{"id":"task-1","deleted":true}"""));
        Assert.Equal(ScheduleEditOutcomeKind.Deleted, deleted.Kind);
        Assert.True(deleted.IsDeleted);
        Assert.True(deleted.Task is null);

        var conflict = AutomationJson.ParseEditOutcome(Json("""{"id":"task-1","code":"schedule_conflict"}"""));
        Assert.Equal(ScheduleEditOutcomeKind.Conflict, conflict.Kind);
        Assert.True(conflict.IsConflict);

        var missing = AutomationJson.ParseEditOutcome(Json("""{"id":"task-1","code":"schedule_not_found"}"""));
        Assert.True(missing.IsNotFound);

        var updated = AutomationJson.ParseEditOutcome(Json("""
        { "id": "task-1", "kind": "after", "title": "稍后", "prompt": "提醒", "status": "active",
          "scheduledAt": "2026-12-31T09:00:00Z", "afterSeconds": 120,
          "target": { "kind": "session", "sessionId": "s1" }, "updatedAt": "2026-12-30T01:00:00Z" }
        """));
        Assert.Equal(ScheduleEditOutcomeKind.Updated, updated.Kind);
        Assert.True(updated.HasTask);
        Assert.Equal("稍后", updated.Task!.Title);
        Assert.Equal(120L, updated.Task.AfterSeconds);

        var pending = AutomationJson.ParseLookupOutcome(Json("""{"id":"task-1","code":"schedule_execution_pending"}"""));
        Assert.Equal(ScheduleLookupKind.ExecutionPending, pending.Kind);
        var lookupMissing = AutomationJson.ParseLookupOutcome(Json("""{"id":"task-1","code":"schedule_not_found"}"""));
        Assert.Equal(ScheduleLookupKind.NotFound, lookupMissing.Kind);
        var available = AutomationJson.ParseLookupOutcome(Json("""
        { "id": "task-1", "kind": "every", "title": "巡检", "prompt": "检查", "status": "active",
          "scheduledAt": "2026-12-31T09:00:00Z", "everySeconds": 3600, "target": { "kind": "new", "create": { "cwd": "C:\\repo" } } }
        """));
        Assert.Equal(ScheduleLookupKind.Available, available.Kind);
        Assert.Equal(3600L, available.Task!.EverySeconds);

        Assert.Equal(2, AutomationJson.ParseDeleteInactive(Json("""{"deleted":2}""")).Deleted);
        Assert.Equal(300000L, AutomationJson.ParseDeliveryLimits(Json("""{"newSessionIntervalSeconds":300000}""")).NewSessionIntervalSeconds);

        Assert.Throws<InvalidDataException>(() => AutomationJson.ParseTask(Json("""{"kind":"after"}""")));
        Assert.Throws<InvalidDataException>(() => AutomationJson.ParseEditOutcome(Json("""{"id":"t","code":"other"}""")));
        Assert.Throws<InvalidDataException>(() => AutomationJson.ParseEditOutcome(Json("""{"id":"t"}""")));
        Assert.Throws<InvalidDataException>(() => AutomationJson.ParseLookupOutcome(Json("""{"id":"t","code":"other"}""")));
        Assert.Throws<InvalidDataException>(() => AutomationJson.ParseDeliveryLimits(Json("""{}""")));
        Assert.Throws<InvalidDataException>(() => AutomationJson.ParseDeleteInactive(Json("""{}""")));
    }

    [Fact]
    public void Parsers_DecodeTeamProjectionAndCatalog()
    {
        var snapshot = AutomationJson.ParseProjectionSnapshot(Json("""
        {
          "kind": "sequenced", "asOfSeq": 42,
          "values": {
            "agentTeam": {
              "enabled": true, "failure": "成员心跳超时",
              "tasks": [
                { "id": "task-a", "revision": 2, "subject": "整理", "description": "整理资料", "status": "in_progress",
                  "ownerId": "agent-1", "ownerName": "一号", "blockedBy": ["task-b"], "writeScopes": ["docs/**"],
                  "ready": true, "writeScopeWarnings": ["范围重叠"] },
                { "id": "task-b", "revision": 1, "subject": "复核", "description": "", "status": "pending",
                  "blockedBy": [], "writeScopes": [], "ready": false, "writeScopeWarnings": [] }
              ]
            },
            "subagentCatalog": [
              { "id": "sub-1", "createdAt": 1700000000000, "mode": "continuable", "label": "调研", "name": "研究员" },
              { "id": "sub-2", "createdAt": 1700000000001, "mode": "unknown" }
            ]
          }
        }
        """));
        Assert.True(snapshot is not null);
        Assert.Equal(42L, snapshot!.AsOfSeq);
        Assert.Equal("sequenced", snapshot.Kind);
        Assert.True(snapshot.Team is not null);
        var team = snapshot.Team!;
        Assert.True(team.Enabled);
        Assert.Equal("成员心跳超时", team.Failure);
        Assert.Equal(2, team.Tasks.Length);
        Assert.Equal("task-a", team.Tasks[0].Id);
        Assert.Equal(2, team.Tasks[0].Revision);
        Assert.Equal("agent-1", team.Tasks[0].OwnerId);
        Assert.Equal("一号", team.Tasks[0].OwnerName);
        Assert.Single(team.Tasks[0].BlockedBy);
        Assert.Equal("task-b", team.Tasks[0].BlockedBy[0]);
        Assert.Equal("范围重叠", team.Tasks[0].WriteScopeWarnings[0]);
        Assert.True(team.Tasks[0].Ready);
        Assert.False(team.Tasks[1].Ready);
        Assert.Equal(2, snapshot.Subagents.Length);
        Assert.Equal(1700000000000L, snapshot.Subagents[0].CreatedAt);
        Assert.Equal("continuable", snapshot.Subagents[0].Mode);
        Assert.Equal("调研", snapshot.Subagents[0].Label);
        Assert.Equal("研究员", snapshot.Subagents[0].Name);
        Assert.True(snapshot.Subagents[1].Label is null);

        Assert.True(AutomationJson.ParseProjectionSnapshot(Json("""null""")) is null);
        Assert.True(AutomationJson.ParseProjectionSnapshot(Json("""{}""")) is not null);
        var empty = AutomationJson.ParseProjectionSnapshot(Json("""{"kind":"migration-required","values":{}}"""))!;
        Assert.Equal("migration-required", empty.Kind);
        Assert.True(empty.Team is null);
        Assert.Empty(empty.Subagents);
    }

    [Fact]
    public void Draft_BuildsExactTimingPayloadsForEveryKind()
    {
        var request = JsonOf(ScheduleDraftBuilder.BuildCreateRequest(new ScheduleDraft
        {
            Title = "  标题  ", Prompt = "  内容  ", Kind = ScheduleRuleKind.After, AfterSeconds = " 120 ",
        }));
        Assert.Equal("标题", request.GetProperty("title").GetString());
        Assert.Equal("内容", request.GetProperty("prompt").GetString());
        var after = request.GetProperty("timing");
        Assert.Equal("after", after.GetProperty("kind").GetString());
        Assert.Equal(120, after.GetProperty("after_seconds").GetInt32());
        Assert.False(after.TryGetProperty("target", out _));
        Assert.Equal("new_once", request.GetProperty("target").GetProperty("kind").GetString());
        Assert.False(request.GetProperty("target").TryGetProperty("create", out _));

        var every = JsonOf(ScheduleDraftBuilder.BuildTiming(new ScheduleDraft { Kind = ScheduleRuleKind.Every, EverySeconds = "3600" }));
        Assert.Equal("every", every.GetProperty("kind").GetString());
        Assert.Equal(3600, every.GetProperty("every_seconds").GetInt32());

        var at = JsonOf(ScheduleDraftBuilder.BuildTiming(new ScheduleDraft { Kind = ScheduleRuleKind.At, AtUtc = " 2026-12-31T09:00:00Z " }));
        Assert.Equal("at", at.GetProperty("kind").GetString());
        Assert.Equal("2026-12-31T09:00:00Z", at.GetProperty("at").GetString());

        var daily = JsonOf(ScheduleDraftBuilder.BuildTiming(new ScheduleDraft
        {
            Kind = ScheduleRuleKind.Daily, LocalTime = "09:00", TimeZone = " Asia/Shanghai ",
        }));
        Assert.Equal("daily", daily.GetProperty("kind").GetString());
        Assert.Equal("09:00:00", daily.GetProperty("daily").GetProperty("time").GetString());
        Assert.Equal("Asia/Shanghai", daily.GetProperty("daily").GetProperty("time_zone").GetString());

        var weekly = JsonOf(ScheduleDraftBuilder.BuildTiming(new ScheduleDraft
        {
            Kind = ScheduleRuleKind.Weekly, LocalTime = "07:15:05.5", TimeZone = "UTC", Weekdays = "5, 1,3,3,7",
        }));
        Assert.Equal("weekly", weekly.GetProperty("kind").GetString());
        Assert.Equal("07:15:05.5", weekly.GetProperty("weekly").GetProperty("time").GetString());
        Assert.Equal("UTC", weekly.GetProperty("weekly").GetProperty("time_zone").GetString());
        var days = weekly.GetProperty("weekly").GetProperty("weekdays");
        Assert.Equal(4, days.GetArrayLength());
        Assert.Equal(1, days[0].GetInt32());
        Assert.Equal(3, days[1].GetInt32());
        Assert.Equal(5, days[2].GetInt32());
        Assert.Equal(7, days[3].GetInt32());

        var cron = JsonOf(ScheduleDraftBuilder.BuildTiming(new ScheduleDraft
        {
            Kind = ScheduleRuleKind.Cron, CronExpression = " 0 9 * * * ", TimeZone = "UTC",
        }));
        Assert.Equal("cron", cron.GetProperty("kind").GetString());
        Assert.Equal("0 9 * * *", cron.GetProperty("cron").GetProperty("expression").GetString());
        Assert.Equal("UTC", cron.GetProperty("cron").GetProperty("time_zone").GetString());

        var rrule = JsonOf(ScheduleDraftBuilder.BuildTiming(new ScheduleDraft
        {
            Kind = ScheduleRuleKind.Rrule, Rrule = " FRIQ=DAILY ",
        }));
        Assert.Equal("rrule", rrule.GetProperty("kind").GetString());
        Assert.Equal("FRIQ=DAILY", rrule.GetProperty("rrule").GetString());
    }

    [Fact]
    public void Draft_BuildsExactTargetPayloadVariants()
    {
        var newOnce = JsonOf(ScheduleDraftBuilder.BuildTarget(new ScheduleDraft { TargetKind = "new_once" }));
        Assert.Equal("new_once", newOnce.GetProperty("kind").GetString());
        Assert.False(newOnce.TryGetProperty("create", out _));
        Assert.False(newOnce.TryGetProperty("sessionId", out _));

        var withCwd = JsonOf(ScheduleDraftBuilder.BuildTarget(new ScheduleDraft
        {
            TargetKind = "new", CreateCwd = " C:\\work ",
        }));
        Assert.Equal("new", withCwd.GetProperty("kind").GetString());
        Assert.Equal("C:\\work", withCwd.GetProperty("create").GetProperty("cwd").GetString());
        Assert.False(withCwd.GetProperty("create").TryGetProperty("agentPreset", out _));

        var withBoth = JsonOf(ScheduleDraftBuilder.BuildTarget(new ScheduleDraft
        {
            TargetKind = "new_once", CreateCwd = "C:\\work", CreateAgentPreset = " office ",
        }));
        Assert.Equal("new_once", withBoth.GetProperty("kind").GetString());
        Assert.Equal("C:\\work", withBoth.GetProperty("create").GetProperty("cwd").GetString());
        Assert.Equal("office", withBoth.GetProperty("create").GetProperty("agentPreset").GetString());

        var withPreset = JsonOf(ScheduleDraftBuilder.BuildTarget(new ScheduleDraft
        {
            TargetKind = "new", CreateAgentPreset = "office",
        }));
        Assert.Equal("office", withPreset.GetProperty("create").GetProperty("agentPreset").GetString());
        Assert.False(withPreset.GetProperty("create").TryGetProperty("cwd", out _));

        var session = JsonOf(ScheduleDraftBuilder.BuildTarget(new ScheduleDraft
        {
            TargetKind = "session", TargetSessionId = " sess-1 ",
        }));
        Assert.Equal("session", session.GetProperty("kind").GetString());
        Assert.Equal("sess-1", session.GetProperty("sessionId").GetString());
        Assert.False(session.TryGetProperty("create", out _));

        Assert.Equal("target-session-required", DraftError(() => ScheduleDraftBuilder.BuildTarget(new ScheduleDraft { TargetKind = "session" })).Code);
        Assert.Equal("target-invalid", DraftError(() => ScheduleDraftBuilder.BuildTarget(new ScheduleDraft { TargetKind = "other" })).Code);
    }

    [Fact]
    public void Draft_RejectsInvalidTitlePromptAndRuleInputs()
    {
        ScheduleDraft Valid() => new() { Title = "标题", Prompt = "内容", Kind = ScheduleRuleKind.After, AfterSeconds = "60" };

        Assert.Equal("title-required", DraftError(() => ScheduleDraftBuilder.BuildCreateRequest(new ScheduleDraft { Title = "   ", Prompt = "内容" })).Code);
        Assert.Equal("title-too-long", DraftError(() => ScheduleDraftBuilder.BuildCreateRequest(new ScheduleDraft { Title = new string('字', 121), Prompt = "内容" })).Code);
        Assert.Equal("prompt-required", DraftError(() => ScheduleDraftBuilder.BuildCreateRequest(new ScheduleDraft { Title = "标题", Prompt = "   " })).Code);
        var maxTitle = Valid();
        maxTitle.Title = new string('字', 120);
        Assert.Equal("字", JsonOf(ScheduleDraftBuilder.BuildCreateRequest(maxTitle)).GetProperty("title").GetString()![..1]);

        var afterZero = Valid();
        afterZero.AfterSeconds = "0";
        Assert.Equal("after-invalid", DraftError(() => ScheduleDraftBuilder.BuildTiming(afterZero)).Code);
        var afterText = Valid();
        afterText.AfterSeconds = "abc";
        Assert.Equal("after-invalid", DraftError(() => ScheduleDraftBuilder.BuildTiming(afterText)).Code);

        var every = Valid();
        every.Kind = ScheduleRuleKind.Every;
        every.EverySeconds = "59";
        Assert.Equal("every-invalid", DraftError(() => ScheduleDraftBuilder.BuildTiming(every)).Code);
        every.EverySeconds = "60";
        Assert.Equal(60, JsonOf(ScheduleDraftBuilder.BuildTiming(every)).GetProperty("every_seconds").GetInt32());

        var at = Valid();
        at.Kind = ScheduleRuleKind.At;
        at.AtUtc = "";
        Assert.Equal("at-invalid", DraftError(() => ScheduleDraftBuilder.BuildTiming(at)).Code);

        static ScheduleDraft Daily(string time, string zone) => new()
        {
            Title = "标题", Prompt = "内容", Kind = ScheduleRuleKind.Daily, LocalTime = time, TimeZone = zone,
        };

        Assert.Equal("daily-time-invalid", DraftError(() => ScheduleDraftBuilder.BuildTiming(Daily("24:00", "UTC"))).Code);
        Assert.Equal("daily-time-invalid", DraftError(() => ScheduleDraftBuilder.BuildTiming(Daily("9:00", "UTC"))).Code);
        Assert.Equal("daily-time-invalid", DraftError(() => ScheduleDraftBuilder.BuildTiming(Daily("09:00:60", "UTC"))).Code);
        Assert.Equal("time-zone-required", DraftError(() => ScheduleDraftBuilder.BuildTiming(Daily("09:00", "  "))).Code);

        var weekly = Daily("09:00", "UTC");
        weekly.Kind = ScheduleRuleKind.Weekly;
        weekly.Weekdays = "1,8";
        Assert.Equal("weekdays-invalid", DraftError(() => ScheduleDraftBuilder.BuildTiming(weekly)).Code);
        weekly.Weekdays = "";
        Assert.Equal("weekdays-invalid", DraftError(() => ScheduleDraftBuilder.BuildTiming(weekly)).Code);
        weekly.Weekdays = "1,a";
        Assert.Equal("weekdays-invalid", DraftError(() => ScheduleDraftBuilder.BuildTiming(weekly)).Code);

        var cron = Daily("09:00", "UTC");
        cron.Kind = ScheduleRuleKind.Cron;
        cron.CronExpression = "  ";
        Assert.Equal("cron-required", DraftError(() => ScheduleDraftBuilder.BuildTiming(cron)).Code);
        cron.CronExpression = "0 9 * * *";
        cron.TimeZone = "";
        Assert.Equal("time-zone-required", DraftError(() => ScheduleDraftBuilder.BuildTiming(cron)).Code);

        var rrule = Daily("09:00", "UTC");
        rrule.Kind = ScheduleRuleKind.Rrule;
        rrule.Rrule = " ";
        Assert.Equal("rrule-required", DraftError(() => ScheduleDraftBuilder.BuildTiming(rrule)).Code);
        rrule.Rrule = "FRIQ=DAILY";
        rrule.Kind = ScheduleRuleKind.Unknown;
        Assert.Equal("rule-unsupported", DraftError(() => ScheduleDraftBuilder.BuildTiming(rrule)).Code);
    }

    [Fact]
    public void Draft_FromTaskPreservesRuleAndTarget()
    {
        var weekly = ParseTask("""
        { "id": "t-weekly", "kind": "weekly", "title": "周报", "prompt": "整理", "status": "active",
          "scheduledAt": "2026-12-31T09:00:00Z", "time": "09:30:00", "timeZone": "Asia/Shanghai", "weekdays": [1, 3, 5],
          "target": { "kind": "new_once", "sessionId": "s1", "create": { "cwd": "C:\\repo", "agentPreset": "office" } } }
        """);
        var weeklyDraft = ScheduleDraftBuilder.FromTask(weekly);
        Assert.Equal(ScheduleRuleKind.Weekly, weeklyDraft.Kind);
        Assert.Equal("09:30:00", weeklyDraft.LocalTime);
        Assert.Equal("Asia/Shanghai", weeklyDraft.TimeZone);
        Assert.Equal("1,3,5", weeklyDraft.Weekdays);
        Assert.Equal("new_once", weeklyDraft.TargetKind);
        Assert.Equal("C:\\repo", weeklyDraft.CreateCwd);
        Assert.Equal("office", weeklyDraft.CreateAgentPreset);
        var weeklyPatch = JsonOf(ScheduleDraftBuilder.BuildPatch(weeklyDraft));
        Assert.Equal("weekly", weeklyPatch.GetProperty("timing").GetProperty("kind").GetString());
        Assert.Equal("09:30:00", weeklyPatch.GetProperty("timing").GetProperty("weekly").GetProperty("time").GetString());
        Assert.Equal("office", weeklyPatch.GetProperty("target").GetProperty("create").GetProperty("agentPreset").GetString());

        var at = ParseTask("""
        { "id": "t-at", "kind": "at", "title": "开会", "prompt": "提醒", "status": "active",
          "scheduledAt": "2026-12-31T09:00:00Z", "target": { "kind": "session", "sessionId": "sess-9" } }
        """);
        var atDraft = ScheduleDraftBuilder.FromTask(at);
        Assert.Equal(ScheduleRuleKind.At, atDraft.Kind);
        Assert.Equal("2026-12-31T09:00:00Z", atDraft.AtUtc);
        Assert.Equal("session", atDraft.TargetKind);
        Assert.Equal("sess-9", atDraft.TargetSessionId);
        var atPatch = JsonOf(ScheduleDraftBuilder.BuildPatch(atDraft));
        Assert.Equal("at", atPatch.GetProperty("timing").GetProperty("kind").GetString());
        Assert.Equal("2026-12-31T09:00:00Z", atPatch.GetProperty("timing").GetProperty("at").GetString());
        Assert.Equal("sess-9", atPatch.GetProperty("target").GetProperty("sessionId").GetString());

        var after = ParseTask("""
        { "id": "t-after", "kind": "after", "title": "稍后", "prompt": "提醒", "status": "active",
          "scheduledAt": "2026-12-31T09:00:00Z", "afterSeconds": 90, "target": { "kind": "new_once" } }
        """);
        var afterDraft = ScheduleDraftBuilder.FromTask(after);
        Assert.Equal(ScheduleRuleKind.After, afterDraft.Kind);
        Assert.Equal("90", afterDraft.AfterSeconds);
        Assert.Equal("new_once", afterDraft.TargetKind);
        Assert.Equal(90, JsonOf(ScheduleDraftBuilder.BuildPatch(afterDraft)).GetProperty("timing").GetProperty("after_seconds").GetInt32());

        var every = ParseTask("""
        { "id": "t-every", "kind": "every", "title": "巡检", "prompt": "检查", "status": "paused",
          "scheduledAt": "2026-12-31T09:00:00Z", "everySeconds": 3600, "target": { "kind": "new" } }
        """);
        var everyDraft = ScheduleDraftBuilder.FromTask(every);
        Assert.Equal(ScheduleRuleKind.Every, everyDraft.Kind);
        Assert.Equal("3600", everyDraft.EverySeconds);

        var daily = ParseTask("""
        { "id": "t-daily", "kind": "daily", "title": "每日", "prompt": "汇报", "status": "active",
          "scheduledAt": "2026-12-31T09:00:00Z", "time": "08:00:00", "timeZone": "UTC",
          "target": { "kind": "new_once" } }
        """);
        var dailyDraft = ScheduleDraftBuilder.FromTask(daily);
        Assert.Equal(ScheduleRuleKind.Daily, dailyDraft.Kind);
        Assert.Equal("08:00:00", dailyDraft.LocalTime);

        var cron = ParseTask("""
        { "id": "t-cron", "kind": "cron", "title": "Cron", "prompt": "跑", "status": "active",
          "scheduledAt": "2026-12-31T09:00:00Z", "expression": "0 9 * * *", "timeZone": "UTC",
          "target": { "kind": "new_once" } }
        """);
        var cronDraft = ScheduleDraftBuilder.FromTask(cron);
        Assert.Equal(ScheduleRuleKind.Cron, cronDraft.Kind);
        Assert.Equal("0 9 * * *", cronDraft.CronExpression);

        var rrule = ParseTask("""
        { "id": "t-rrule", "kind": "rrule", "title": "规则", "prompt": "跑", "status": "active",
          "scheduledAt": "2026-12-31T09:00:00Z", "rrule": "FRIQ=DAILY", "target": { "kind": "new_once" } }
        """);
        Assert.Equal("FRIQ=DAILY", ScheduleDraftBuilder.FromTask(rrule).Rrule);

        var unknown = ParseTask("""
        { "id": "t-unknown", "kind": "future", "title": "未来", "prompt": "跑", "status": "active",
          "scheduledAt": "2026-12-31T09:00:00Z", "target": { "kind": "new_once" } }
        """);
        Assert.Equal(ScheduleRuleKind.Unknown, ScheduleDraftBuilder.FromTask(unknown).Kind);
    }

    [Fact]
    public void Format_LabelsErrorsAndSummaries()
    {
        Assert.Equal("运行中", AutomationFormat.StatusLabel("active"));
        Assert.Equal("已暂停", AutomationFormat.StatusLabel("paused"));
        Assert.Equal("已结束", AutomationFormat.StatusLabel("ended"));
        Assert.Equal("延后一次", AutomationFormat.RuleLabel("after"));
        Assert.Equal("Cron 表达式", AutomationFormat.RuleLabel("cron"));
        Assert.Equal("待处理", AutomationFormat.TeamTaskStatusLabel("pending"));
        Assert.Equal("进行中", AutomationFormat.TeamTaskStatusLabel("in_progress"));
        Assert.Equal("可续聊", AutomationFormat.SubagentModeLabel("continuable"));
        Assert.Equal("1 分 30 秒", AutomationFormat.DurationLabel(90));
        Assert.Equal("2 分钟", AutomationFormat.DurationLabel(120));
        Assert.Equal("1 小时", AutomationFormat.DurationLabel(3600));
        Assert.Equal("1 天", AutomationFormat.DurationLabel(86400));
        Assert.Equal("周一、周三、周五", AutomationFormat.WeekdayLabel([5, 1, 3, 1]));
        Assert.Equal("未指定", AutomationFormat.WeekdayLabel([]));
        Assert.Equal("2026-12-31 09:00:00 UTC", AutomationFormat.FormatUtc("2026-12-31T09:00:00.000Z"));
        Assert.Equal("—", AutomationFormat.FormatUtc(null));
        Assert.Equal("task-123…", AutomationFormat.ShortId("task-123456789"));
        Assert.Equal("short", AutomationFormat.ShortId("short"));

        var sessionTarget = new ScheduleTarget("session", "sess-123456789", null, null);
        Assert.Equal("已有会话 sess-123…", AutomationFormat.TargetLabel(sessionTarget));
        var newTarget = new ScheduleTarget("new_once", null, "C:\\repo", "office");
        Assert.Equal("首次新建会话，之后复用（目录 C:\\repo，预设 office）", AutomationFormat.TargetLabel(newTarget));

        var weeklyTask = new ScheduleTask(
            "t-1", "weekly", "周报", "整理", "active", "2026-12-31T09:00:00Z", "2026-12-30T00:00:00Z", null,
            "09:30:00", "Asia/Shanghai", null, null, [1, 3, 5], null, null,
            new ScheduleTarget("new_once", null, null, null), false, null, null);
        Assert.Equal("每周 周一、周三、周五 09:30:00（Asia/Shanghai）", AutomationFormat.RuleSummary(weeklyTask));
        var afterTask = weeklyTask with { Kind = "after", AfterSeconds = 90 };
        Assert.Equal("延后 1 分 30 秒，执行一次", AutomationFormat.RuleSummary(afterTask));

        var invalid = new RemoteError("schedule/input-invalid", "invalid", """{"code":"not_future"}""");
        Assert.Equal("执行时间必须晚于当前时间（not_future）", AutomationFormat.DescribeError(invalid));
        var archived = new RemoteError("schedule/target-archived", "archived", """{"sessionId":"sess-123456789"}""");
        Assert.Equal("目标会话已归档，请更换目标（sess-123…）", AutomationFormat.DescribeError(archived));
        var unknown = new RemoteError("gateway/not-found", "missing", null);
        Assert.Equal("gateway/not-found：missing", AutomationFormat.DescribeError(unknown));
        Assert.Equal("not_future", AutomationFormat.DetailText("""{"code":"not_future"}""", "code"));
        Assert.True(AutomationFormat.DetailText("not-json", "code") is null);
    }
}
