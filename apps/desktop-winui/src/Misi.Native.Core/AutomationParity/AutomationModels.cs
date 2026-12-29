using System.Text.Json;

namespace Misi.Native.Core.AutomationParity;

/// <summary>One Host-wide scheduled task returned by the Schedule remote interface.</summary>
public sealed record ScheduleTask(
    string Id,
    string Kind,
    string Title,
    string Prompt,
    string Status,
    string ScheduledAt,
    string? UpdatedAt,
    string? CreatedAt,
    string? Time,
    string? TimeZone,
    string? Expression,
    string? Rrule,
    int[] Weekdays,
    long? AfterSeconds,
    long? EverySeconds,
    ScheduleTarget Target,
    bool ExecutionActive,
    string? DeliveryFloorEndsAt,
    ScheduleDelivery? LastDelivery);

/// <summary>Delivery target recorded on a scheduled task.</summary>
public sealed record ScheduleTarget(string Kind, string? SessionId, string? Cwd, string? AgentPreset);

/// <summary>One scheduled delivery record from the task history.</summary>
public sealed record ScheduleDelivery(
    string ScheduledAt,
    string? DeliveredAt,
    string MessageId,
    string? TargetSessionId,
    string? Prompt);

/// <summary>Retained history page returned by <c>schedule/history</c>.</summary>
public sealed record ScheduleHistoryPage(
    string Id,
    ScheduleDelivery[] Records,
    bool EarlierRecordsUnavailable,
    bool EarlierRecordsPruned,
    int RetentionDays,
    int RetentionRecords,
    string? NextBefore);

/// <summary>Outcome of a schedule edit, pause, resume or delete.</summary>
public enum ScheduleEditOutcomeKind
{
    Updated,
    Deleted,
    NotFound,
    Conflict,
}

/// <summary>Result of <c>schedule/edit</c>, including delete and optimistic conflicts.</summary>
public sealed record ScheduleEditOutcome(ScheduleEditOutcomeKind Kind, string Id, ScheduleTask? Task)
{
    public bool IsDeleted => Kind == ScheduleEditOutcomeKind.Deleted;
    public bool IsNotFound => Kind == ScheduleEditOutcomeKind.NotFound;
    public bool IsConflict => Kind == ScheduleEditOutcomeKind.Conflict;
    public bool HasTask => Task is not null;
}

/// <summary>Outcome kind for <c>schedule/run</c> and <c>schedule/view</c> lookups.</summary>
public enum ScheduleLookupKind
{
    Available,
    NotFound,
    ExecutionPending,
}

/// <summary>Result of <c>schedule/run</c> or <c>schedule/view</c>.</summary>
public sealed record ScheduleLookupOutcome(ScheduleLookupKind Kind, string Id, ScheduleTask? Task)
{
    public bool HasTask => Task is not null;
}

/// <summary>Status of the <c>schedule/deliveryLimits</c> configuration.</summary>
public sealed record ScheduleDeliveryLimits(long NewSessionIntervalSeconds);

/// <summary>Outcome of <c>schedule/deleteInactive</c>.</summary>
public sealed record ScheduleDeleteInactiveOutcome(int Deleted);

/// <summary>One team task from the <c>agentTeam</c> session projection.</summary>
public sealed record TeamTaskItem(
    string Id,
    int Revision,
    string Subject,
    string Description,
    string Status,
    string? OwnerId,
    string? OwnerName,
    string[] BlockedBy,
    string[] WriteScopes,
    bool Ready,
    string[] WriteScopeWarnings);

/// <summary>Team state projected from a Session.</summary>
public sealed record TeamSnapshot(bool Enabled, TeamTaskItem[] Tasks, string? Failure);

/// <summary>One entry from the <c>subagentCatalog</c> session projection.</summary>
public sealed record SubagentItem(string Id, long CreatedAt, string Mode, string? Label, string? Name);

/// <summary>Read-only session projection snapshot used by the agent and team views.</summary>
public sealed record SessionProjectionSnapshot(
    long AsOfSeq,
    string Kind,
    TeamSnapshot? Team,
    SubagentItem[] Subagents);

/// <summary>Wire-shape helper for the Schedule and session projection remote results.</summary>
public static class AutomationJson
{
    public static bool IsObject(JsonElement element) => element.ValueKind == JsonValueKind.Object;

    public static string Text(JsonElement element, string name)
    {
        if (element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
        {
            return value.GetString() ?? string.Empty;
        }

        return string.Empty;
    }

    public static string? NullableText(JsonElement element, string name)
    {
        if (element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
        {
            return value.GetString() ?? string.Empty;
        }

        return null;
    }

    public static bool Bool(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    public static int Int(JsonElement element, string name)
    {
        if (element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number)
        {
            return value.GetInt32();
        }

        return 0;
    }

    public static long? NullableInt64(JsonElement element, string name)
    {
        if (element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number)
        {
            return value.TryGetInt64(out var number) ? number : null;
        }

        return null;
    }

    public static string[] StringArray(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<string>();
        }

        var items = new List<string>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                items.Add(item.GetString() ?? string.Empty);
            }
        }

        return items.ToArray();
    }

    public static int[] IntArray(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<int>();
        }

        var items = new List<int>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out var number))
            {
                items.Add(number);
            }
        }

        return items.ToArray();
    }

    public static ScheduleTask ParseTask(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("schedule task payload is not an object");
        }

        var target = element.TryGetProperty("target", out var targetElement) && targetElement.ValueKind == JsonValueKind.Object
            ? ParseTarget(targetElement)
            : new ScheduleTarget("unknown", null, null, null);
        var last = element.TryGetProperty("lastDelivery", out var lastElement) && lastElement.ValueKind == JsonValueKind.Object
            ? ParseDelivery(lastElement)
            : null;

        return new ScheduleTask(
            Id: RequiredText(element, "id"),
            Kind: Text(element, "kind"),
            Title: Text(element, "title"),
            Prompt: Text(element, "prompt"),
            Status: Text(element, "status"),
            ScheduledAt: Text(element, "scheduledAt"),
            UpdatedAt: NullableText(element, "updatedAt"),
            CreatedAt: NullableText(element, "createdAt"),
            Time: NullableText(element, "time"),
            TimeZone: NullableText(element, "timeZone"),
            Expression: NullableText(element, "expression"),
            Rrule: NullableText(element, "rrule"),
            Weekdays: IntArray(element, "weekdays"),
            AfterSeconds: NullableInt64(element, "afterSeconds"),
            EverySeconds: NullableInt64(element, "everySeconds"),
            Target: target,
            ExecutionActive: Bool(element, "executionActive"),
            DeliveryFloorEndsAt: NullableText(element, "deliveryFloorEndsAt"),
            LastDelivery: last);
    }

    public static ScheduleTarget ParseTarget(JsonElement element)
    {
        string? cwd = null;
        string? agentPreset = null;
        if (element.TryGetProperty("create", out var create) && create.ValueKind == JsonValueKind.Object)
        {
            cwd = NullableText(create, "cwd");
            agentPreset = NullableText(create, "agentPreset");
        }

        return new ScheduleTarget(Text(element, "kind"), NullableText(element, "sessionId"), cwd, agentPreset);
    }

    public static ScheduleDelivery ParseDelivery(JsonElement element)
        => new(
            Text(element, "scheduledAt"),
            NullableText(element, "deliveredAt"),
            RequiredText(element, "messageId"),
            NullableText(element, "targetSessionId"),
            NullableText(element, "prompt"));

    public static ScheduleHistoryPage ParseHistoryPage(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("schedule history payload is not an object");
        }

        var records = new List<ScheduleDelivery>();
        if (element.TryGetProperty("records", out var recordsElement) && recordsElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var record in recordsElement.EnumerateArray())
            {
                if (record.ValueKind == JsonValueKind.Object)
                {
                    records.Add(ParseDelivery(record));
                }
            }
        }

        var retentionDays = 0;
        var retentionRecords = 0;
        if (element.TryGetProperty("retention", out var retention) && retention.ValueKind == JsonValueKind.Object)
        {
            retentionDays = Int(retention, "days");
            retentionRecords = Int(retention, "records");
        }

        return new ScheduleHistoryPage(
            RequiredText(element, "id"),
            records.ToArray(),
            Bool(element, "earlierRecordsUnavailable"),
            Bool(element, "earlierRecordsPruned"),
            retentionDays,
            retentionRecords,
            NullableText(element, "nextBefore"));
    }

    public static ScheduleEditOutcome ParseEditOutcome(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("schedule edit payload is not an object");
        }

        var id = Text(element, "id");
        if (Bool(element, "deleted"))
        {
            return new ScheduleEditOutcome(ScheduleEditOutcomeKind.Deleted, id, null);
        }

        var code = NullableText(element, "code");
        if (code == "schedule_not_found")
        {
            return new ScheduleEditOutcome(ScheduleEditOutcomeKind.NotFound, id, null);
        }

        if (code == "schedule_conflict")
        {
            return new ScheduleEditOutcome(ScheduleEditOutcomeKind.Conflict, id, null);
        }

        if (code is not null)
        {
            throw new InvalidDataException($"unknown schedule edit code '{code}'");
        }

        if (!element.TryGetProperty("kind", out _))
        {
            throw new InvalidDataException("schedule edit result is neither an entry nor a code");
        }

        return new ScheduleEditOutcome(ScheduleEditOutcomeKind.Updated, id, ParseTask(element));
    }

    public static ScheduleLookupOutcome ParseLookupOutcome(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("schedule lookup payload is not an object");
        }

        var id = Text(element, "id");
        var code = NullableText(element, "code");
        if (code == "schedule_not_found")
        {
            return new ScheduleLookupOutcome(ScheduleLookupKind.NotFound, id, null);
        }

        if (code == "schedule_execution_pending")
        {
            return new ScheduleLookupOutcome(ScheduleLookupKind.ExecutionPending, id, null);
        }

        if (code is not null)
        {
            throw new InvalidDataException($"unknown schedule lookup code '{code}'");
        }

        return new ScheduleLookupOutcome(ScheduleLookupKind.Available, id, ParseTask(element));
    }

    public static ScheduleDeliveryLimits ParseDeliveryLimits(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty("newSessionIntervalSeconds", out var value)
            || value.ValueKind != JsonValueKind.Number
            || !value.TryGetInt64(out var seconds))
        {
            throw new InvalidDataException("schedule delivery limits payload is missing newSessionIntervalSeconds");
        }

        return new ScheduleDeliveryLimits(seconds);
    }

    public static ScheduleDeleteInactiveOutcome ParseDeleteInactive(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty("deleted", out var value)
            || value.ValueKind != JsonValueKind.Number
            || !value.TryGetInt64(out var deleted))
        {
            throw new InvalidDataException("schedule deleteInactive payload is missing deleted");
        }

        return new ScheduleDeleteInactiveOutcome((int)deleted);
    }

    public static TeamSnapshot? ParseTeam(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var tasks = new List<TeamTaskItem>();
        if (element.TryGetProperty("tasks", out var tasksElement) && tasksElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var task in tasksElement.EnumerateArray())
            {
                if (task.ValueKind == JsonValueKind.Object)
                {
                    tasks.Add(new TeamTaskItem(
                        Text(task, "id"),
                        Int(task, "revision"),
                        Text(task, "subject"),
                        Text(task, "description"),
                        Text(task, "status"),
                        NullableText(task, "ownerId"),
                        NullableText(task, "ownerName"),
                        StringArray(task, "blockedBy"),
                        StringArray(task, "writeScopes"),
                        Bool(task, "ready"),
                        StringArray(task, "writeScopeWarnings")));
                }
            }
        }

        return new TeamSnapshot(Bool(element, "enabled"), tasks.ToArray(), NullableText(element, "failure"));
    }

    public static SubagentItem[] ParseSubagents(JsonElement element)
    {
        if (!element.TryGetProperty("subagentCatalog", out var catalog) || catalog.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<SubagentItem>();
        }

        var items = new List<SubagentItem>();
        foreach (var entry in catalog.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            items.Add(new SubagentItem(
                Text(entry, "id"),
                NullableInt64(entry, "createdAt") ?? 0,
                Text(entry, "mode"),
                NullableText(entry, "label"),
                NullableText(entry, "name")));
        }

        return items.ToArray();
    }

    public static SessionProjectionSnapshot? ParseProjectionSnapshot(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var asOfSeq = NullableInt64(value, "asOfSeq") ?? 0;
        var kind = Text(value, "kind");
        TeamSnapshot? team = null;
        SubagentItem[] subagents = Array.Empty<SubagentItem>();
        if (value.TryGetProperty("values", out var values) && values.ValueKind == JsonValueKind.Object)
        {
            if (values.TryGetProperty("agentTeam", out var teamElement) && teamElement.ValueKind == JsonValueKind.Object)
            {
                team = ParseTeam(teamElement);
            }

            subagents = ParseSubagents(values);
        }

        return new SessionProjectionSnapshot(asOfSeq, kind, team, subagents);
    }

    private static string RequiredText(JsonElement element, string name)
    {
        var value = Text(element, name);
        if (value.Length == 0)
        {
            throw new InvalidDataException($"schedule payload is missing '{name}'");
        }

        return value;
    }
}
