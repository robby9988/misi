using System.Globalization;
using System.Text.Json;
using Misi.Native.Core.Protocol;

namespace Misi.Native.Core.AutomationParity;

/// <summary>Chinese labels and summaries shared by the automation page and its tests.</summary>
public static class AutomationFormat
{
    public static string RuleLabel(string kind) => kind switch
    {
        "after" => "延后一次",
        "every" => "固定间隔",
        "at" => "绝对时间",
        "daily" => "每日",
        "weekly" => "每周",
        "cron" => "Cron 表达式",
        "rrule" => "重复规则",
        _ => kind.Length == 0 ? "未知规则" : kind,
    };

    public static string StatusLabel(string status) => status switch
    {
        "active" => "运行中",
        "paused" => "已暂停",
        "ended" => "已结束",
        _ => status.Length == 0 ? "未知状态" : status,
    };

    public static string TeamTaskStatusLabel(string status) => status switch
    {
        "pending" => "待处理",
        "in_progress" => "进行中",
        "completed" => "已完成",
        "deleted" => "已删除",
        _ => status.Length == 0 ? "未知状态" : status,
    };

    public static string SubagentModeLabel(string mode) => mode switch
    {
        "one-shot" => "一次性",
        "external" => "外部",
        "continuable" => "可续聊",
        "unknown" => "未知",
        _ => mode.Length == 0 ? "未知" : mode,
    };

    public static string RuleSummary(ScheduleTask task) => task.Kind switch
    {
        "after" => $"延后 {DurationLabel(task.AfterSeconds ?? 0)}，执行一次",
        "every" => $"每 {DurationLabel(task.EverySeconds ?? 0)}执行",
        "at" => "在指定时刻执行一次",
        "daily" => $"每日 {task.Time ?? "—"}（{task.TimeZone ?? "—"}）",
        "weekly" => $"每周 {WeekdayLabel(task.Weekdays)} {task.Time ?? "—"}（{task.TimeZone ?? "—"}）",
        "cron" => $"Cron {task.Expression ?? "—"}（{task.TimeZone ?? "—"}）",
        "rrule" => "按重复规则执行",
        _ => RuleLabel(task.Kind),
    };

    public static string DurationLabel(long seconds)
    {
        if (seconds <= 0)
        {
            return "0 秒";
        }

        if (seconds % 86400 == 0)
        {
            return $"{seconds / 86400} 天";
        }

        if (seconds % 3600 == 0)
        {
            return $"{seconds / 3600} 小时";
        }

        if (seconds % 60 == 0)
        {
            return $"{seconds / 60} 分钟";
        }

        return seconds >= 60
            ? $"{seconds / 60} 分 {seconds % 60} 秒"
            : $"{seconds} 秒";
    }

    public static string WeekdayLabel(int[] weekdays)
    {
        if (weekdays.Length == 0)
        {
            return "未指定";
        }

        var names = weekdays.Distinct().OrderBy(day => day).Select(day => day switch
        {
            1 => "周一",
            2 => "周二",
            3 => "周三",
            4 => "周四",
            5 => "周五",
            6 => "周六",
            7 => "周日",
            _ => $"第{day}日",
        });
        return string.Join("、", names.ToArray());
    }

    public static string TargetLabel(ScheduleTarget target)
    {
        var label = target.Kind switch
        {
            "session" => target.SessionId is null ? "已有会话" : $"已有会话 {ShortId(target.SessionId)}",
            "new_once" => "首次新建会话，之后复用",
            "new" => "每次新建会话",
            _ => target.Kind.Length == 0 ? "未知目标" : target.Kind,
        };

        var extras = new List<string>();
        if (target.Cwd is not null && target.Cwd.Length > 0)
        {
            extras.Add($"目录 {target.Cwd}");
        }

        if (target.AgentPreset is not null && target.AgentPreset.Length > 0)
        {
            extras.Add($"预设 {target.AgentPreset}");
        }

        return extras.Count == 0 ? label : $"{label}（{string.Join("，", extras)}）";
    }

    public static string FormatUtc(string? iso)
    {
        if (string.IsNullOrWhiteSpace(iso))
        {
            return "—";
        }

        var text = iso.Trim();
        var isUtc = text.EndsWith('Z') || text.EndsWith('z');
        if (isUtc)
        {
            text = text[..^1];
        }

        var dot = text.IndexOf('.');
        if (dot > 0)
        {
            text = text[..dot];
        }

        text = text.Replace('T', ' ');
        return isUtc ? text + " UTC" : text;
    }

    public static string FormatUnixMs(long epochMs)
        => DateTimeOffset.FromUnixTimeMilliseconds(epochMs).ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    public static string ShortId(string? id)
        => string.IsNullOrEmpty(id) ? "—" : id.Length <= 8 ? id : id[..8] + "…";

    public static string DescribeError(RemoteError error)
    {
        if (error.Code == "schedule/input-invalid")
        {
            var code = DetailText(error.DetailsJson, "code");
            var label = code switch
            {
                "invalid_rule" => "时间规则无效",
                "invalid_time_zone" => "时区无效，请使用 UTC 或 Area/Location 格式",
                "not_future" => "执行时间必须晚于当前时间",
                "frequency_too_high" => "执行频率过高",
                "time_out_of_range" => "执行时间超出允许范围",
                "invalid_prompt" => "标题或任务内容不符合要求",
                "invalid_selector" => "目标选择器无效",
                "subagent_session" => "不能投递到子智能体会话",
                "internal_error" => "后端内部错误",
                _ => "参数未通过校验",
            };
            return code is null ? $"{label}（{error.Code}）" : $"{label}（{code}）";
        }

        if (error.Code == "schedule/target-archived")
        {
            var sessionId = DetailText(error.DetailsJson, "sessionId");
            return sessionId is null
                ? "目标会话已归档，请更换目标"
                : $"目标会话已归档，请更换目标（{ShortId(sessionId)}）";
        }

        return $"{error.Code}：{error.Message}";
    }

    public static string? DetailText(string? json, string name)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty(name, out var value)
                && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
