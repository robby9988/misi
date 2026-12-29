using System.Globalization;
using System.Text.Json.Nodes;

namespace Misi.Native.Core.AutomationParity;

/// <summary>Supported scheduled timing rules.</summary>
public enum ScheduleRuleKind
{
    After,
    Every,
    At,
    Daily,
    Weekly,
    Cron,
    Rrule,
    Unknown,
}

/// <summary>User edits for one scheduled task; text fields keep raw operator input.</summary>
public sealed class ScheduleDraft
{
    public string Title { get; set; } = string.Empty;
    public string Prompt { get; set; } = string.Empty;
    public ScheduleRuleKind Kind { get; set; } = ScheduleRuleKind.After;
    public string AfterSeconds { get; set; } = "60";
    public string EverySeconds { get; set; } = "3600";
    public string AtUtc { get; set; } = string.Empty;
    public string LocalTime { get; set; } = "09:00";
    public string TimeZone { get; set; } = "UTC";
    public string Weekdays { get; set; } = "1,2,3,4,5";
    public string CronExpression { get; set; } = "0 9 * * *";
    public string Rrule { get; set; } = string.Empty;
    public string TargetKind { get; set; } = "new_once";
    public string TargetSessionId { get; set; } = string.Empty;
    public string CreateCwd { get; set; } = string.Empty;
    public string CreateAgentPreset { get; set; } = string.Empty;
}

/// <summary>Operator-facing validation failure raised while building Schedule wire arguments.</summary>
public sealed class ScheduleDraftException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>Validates schedule drafts and builds exact Schedule Remote payloads.</summary>
public static class ScheduleDraftBuilder
{
    public const int MaxTitleLength = 120;
    public const long MinEverySeconds = 60;

    public static ScheduleDraft FromTask(ScheduleTask task)
    {
        var kind = task.Kind switch
        {
            "after" => ScheduleRuleKind.After,
            "every" => ScheduleRuleKind.Every,
            "at" => ScheduleRuleKind.At,
            "daily" => ScheduleRuleKind.Daily,
            "weekly" => ScheduleRuleKind.Weekly,
            "cron" => ScheduleRuleKind.Cron,
            "rrule" => ScheduleRuleKind.Rrule,
            _ => ScheduleRuleKind.Unknown,
        };

        var targetKind = task.Target.Kind is "session" or "new_once" or "new" ? task.Target.Kind : "new_once";
        return new ScheduleDraft
        {
            Title = task.Title,
            Prompt = task.Prompt,
            Kind = kind,
            AfterSeconds = task.AfterSeconds?.ToString() ?? string.Empty,
            EverySeconds = task.EverySeconds?.ToString() ?? string.Empty,
            AtUtc = task.ScheduledAt,
            LocalTime = task.Time ?? string.Empty,
            TimeZone = task.TimeZone ?? "UTC",
            Weekdays = task.Weekdays.Length == 0 ? string.Empty : string.Join(",", task.Weekdays.Select(day => day.ToString()).ToArray()),
            CronExpression = task.Expression ?? string.Empty,
            Rrule = task.Rrule ?? string.Empty,
            TargetKind = targetKind,
            TargetSessionId = task.Target.SessionId ?? string.Empty,
            CreateCwd = task.Target.Cwd ?? string.Empty,
            CreateAgentPreset = task.Target.AgentPreset ?? string.Empty,
        };
    }

    public static object BuildCreateRequest(ScheduleDraft draft)
    {
        var title = RequireTitle(draft);
        var prompt = RequirePrompt(draft);
        var timing = BuildTiming(draft);
        var target = BuildTarget(draft);
        return new { title, prompt, timing, target };
    }

    public static object BuildPatch(ScheduleDraft draft)
    {
        var title = RequireTitle(draft);
        var prompt = RequirePrompt(draft);
        var timing = BuildTiming(draft);
        var target = BuildTarget(draft);
        return new { title, prompt, timing, target };
    }

    public static object BuildTiming(ScheduleDraft draft)
    {
        switch (draft.Kind)
        {
            case ScheduleRuleKind.After:
            {
                var seconds = RequireSeconds(draft.AfterSeconds, "after-invalid", "延后执行秒数必须为正整数");
                return new { kind = "after", after_seconds = seconds };
            }

            case ScheduleRuleKind.Every:
            {
                var seconds = RequireSeconds(draft.EverySeconds, "every-invalid", "固定间隔秒数必须为整数");
                if (seconds < MinEverySeconds)
                {
                    throw new ScheduleDraftException("every-invalid", "固定间隔不能低于一分钟");
                }

                return new { kind = "every", every_seconds = seconds };
            }

            case ScheduleRuleKind.At:
            {
                var at = RequireNonEmpty(draft.AtUtc, "at-invalid", "绝对时间不能为空");
                return new { kind = "at", at };
            }

            case ScheduleRuleKind.Daily:
            {
                var time = RequireTime(draft.LocalTime, "daily-time-invalid");
                var timeZone = RequireNonEmpty(draft.TimeZone, "time-zone-required", "时区不能为空");
                return new { kind = "daily", daily = new { time, time_zone = timeZone } };
            }

            case ScheduleRuleKind.Weekly:
            {
                var time = RequireTime(draft.LocalTime, "weekly-time-invalid");
                var timeZone = RequireNonEmpty(draft.TimeZone, "time-zone-required", "时区不能为空");
                var weekdays = ParseWeekdays(draft.Weekdays);
                return new { kind = "weekly", weekly = new { time, time_zone = timeZone, weekdays } };
            }

            case ScheduleRuleKind.Cron:
            {
                var expression = RequireNonEmpty(draft.CronExpression, "cron-required", "Cron 表达式不能为空");
                var timeZone = RequireNonEmpty(draft.TimeZone, "time-zone-required", "时区不能为空");
                return new { kind = "cron", cron = new { expression, time_zone = timeZone } };
            }

            case ScheduleRuleKind.Rrule:
            {
                var rrule = RequireNonEmpty(draft.Rrule, "rrule-required", "重复规则不能为空");
                return new { kind = "rrule", rrule };
            }

            default:
                throw new ScheduleDraftException("rule-unsupported", "当前任务使用了 WinUI 尚不支持编辑的计时规则，请刷新后重试");
        }
    }

    public static object BuildTarget(ScheduleDraft draft)
    {
        var kind = draft.TargetKind.Trim();
        if (kind == "session")
        {
            var sessionId = RequireNonEmpty(draft.TargetSessionId, "target-session-required", "请选择要投递的已有会话");
            return new { kind = "session", sessionId };
        }

        if (kind is not ("new_once" or "new"))
        {
            throw new ScheduleDraftException("target-invalid", "投递目标必须是已有会话或新建会话");
        }

        var cwd = draft.CreateCwd.Trim();
        var agentPreset = draft.CreateAgentPreset.Trim();
        if (cwd.Length == 0 && agentPreset.Length == 0)
        {
            return kind == "new"
                ? (object)new { kind = "new" }
                : new { kind = "new_once" };
        }

        if (cwd.Length > 0 && agentPreset.Length > 0)
        {
            return new { kind, create = new { cwd, agentPreset } };
        }

        return cwd.Length > 0
            ? new { kind, create = new { cwd } }
            : new { kind, create = new { agentPreset } };
    }

    public static int[] ParseWeekdays(string text)
    {
        var parts = text.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            throw new ScheduleDraftException("weekdays-invalid", "每周执行至少选择一天（1 至 7，周一为 1）");
        }

        var days = new List<int>();
        foreach (var rawPart in parts)
        {
            var part = rawPart.Trim();
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var day) || day < 1 || day > 7)
            {
                throw new ScheduleDraftException("weekdays-invalid", "每周执行日必须是 1 至 7 的整数（周一为 1）");
            }

            if (!days.Contains(day))
            {
                days.Add(day);
            }
        }

        days.Sort();
        return days.ToArray();
    }

    private static string RequireTitle(ScheduleDraft draft)
    {
        var title = draft.Title.Trim();
        if (title.Length == 0)
        {
            throw new ScheduleDraftException("title-required", "任务标题不能为空");
        }

        if (title.Length > MaxTitleLength)
        {
            throw new ScheduleDraftException("title-too-long", $"任务标题不能超过 {MaxTitleLength} 个字符");
        }

        return title;
    }

    private static string RequirePrompt(ScheduleDraft draft)
    {
        var prompt = draft.Prompt.Trim();
        if (promptIsEmpty(prompt))
        {
            throw new ScheduleDraftException("prompt-required", "任务内容不能为空");
        }

        return prompt;
    }

    private static bool promptIsEmpty(string prompt) => prompt.Length == 0;

    private static string RequireNonEmpty(string text, string code, string message)
    {
        var value = text.Trim();
        if (value.Length == 0)
        {
            throw new ScheduleDraftException(code, message);
        }

        return value;
    }

    private static long RequireSeconds(string text, string code, string message)
    {
        var value = text.Trim();
        if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) || seconds <= 0)
        {
            throw new ScheduleDraftException(code, message);
        }

        return seconds;
    }

    private static string RequireTime(string text, string code)
    {
        var value = RequireNonEmpty(text, code, "执行时刻不能为空，请使用 24 小时制 HH:mm");
        var parts = value.Split(':');
        if (parts.Length is < 2 or > 3
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var hour)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minute)
            || hour < 0 || hour > 23 || minute < 0 || minute > 59
            || parts[0].Length != 2 || parts[1].Length != 2)
        {
            throw new ScheduleDraftException(code, "执行时刻必须使用 24 小时制 HH:mm 或 HH:mm:ss，例如 09:00");
        }

        var second = 0;
        if (parts.Length == 3)
        {
            var secondParts = parts[2].Split('.');
            if (secondParts.Length > 2
                || secondParts[0].Length != 2
                || !int.TryParse(secondParts[0], NumberStyles.None, CultureInfo.InvariantCulture, out second)
                || second < 0 || second > 59
                || (secondParts.Length == 2 && (secondParts[1].Length is < 1 or > 3 || !secondParts[1].All(char.IsAsciiDigit))))
            {
                throw new ScheduleDraftException(code, "执行时刻的秒和小数位格式无效，请使用 HH:mm:ss");
            }
        }

        var fraction = parts.Length == 3 && parts[2].Contains('.') ? "." + parts[2].Split('.')[1] : string.Empty;
        return $"{hour:00}:{minute:00}:{second:00}{fraction}";
    }
}
