using Misi.Native.Core.Protocol;

namespace Misi.Native.Core.WorkspaceParity;

/// <summary>
/// Maps Host Remote error codes from the Workspace, Session, and WorkspaceFiles
/// namespaces to concise Chinese feedback; unknown failures keep the caller's
/// fallback text plus the stable code.
/// </summary>
public static class WorkspaceParityErrors
{
    /// <summary>Code used for a malformed or incomplete RPC response.</summary>
    public const string ProtocolCode = "gateway/protocol";

    /// <summary>Describe a failure for user-visible status text.</summary>
    public static string Describe(Exception error, string fallback)
    {
        if (error is OperationCanceledException) return "操作已取消";
        if (error is not RemoteError remote) return fallback;
        var code = remote.Code;
        if (code == "workspace-file/changed") return "文件已修改，请重新打开预览";
        if (EndsWith(code, "invalid-path")) return "目录不存在或无法用作工作区";
        if (EndsWith(code, "name-conflict")) return "已有同名工作区，请换一个名称";
        if (EndsWith(code, "session-active")) return "会话仍在运行，需先停止活动再归档";
        if (EndsWith(code, "move-invalid")) return "无法移动：顺序已变化，请刷新后重试";
        if (EndsWith(code, "unknown-session")) return "会话不存在或不属于该工作区";
        if (EndsWith(code, "migration-required")) return "会话需要迁移，暂不能执行此操作";
        if (EndsWith(code, "not-directory")) return "该路径不是目录";
        if (EndsWith(code, "outside-workspace")) return "路径超出工作区范围";
        if (EndsWith(code, "not-text")) return "文件不是可预览的 UTF-8 文本，请用系统应用打开";
        if (EndsWith(code, "not-regular-file")) return "该路径不是常规文件";
        if (EndsWith(code, "too-large")) return "文件或内容超过大小上限";
        if (EndsWith(code, "watch-unsupported")) return "当前环境不支持该目录或文件的变化监听";
        if (EndsWith(code, "search-failed")) return "工作区文件搜索失败，请稍后重试";
        if (EndsWith(code, "not-found"))
        {
            if (ContainsCode(code, "file") || ContainsCode(code, "directory")) return "文件或目录不存在";
            if (ContainsCode(code, "session")) return "会话不存在，可能已被删除";
            return "工作区不存在，可能已被删除";
        }
        if (EndsWith(code, "bad-request")) return "请求无效，请检查输入内容";
        if (EndsWith(code, "cancelled")) return "操作已取消";
        if (EndsWith(code, "carrier-lost") || EndsWith(code, "lookup-not-found")) return "本机服务连接已断开，请稍后重试";
        if (EndsWith(code, "permission-denied") || EndsWith(code, "unauthorized") || EndsWith(code, "forbidden"))
            return "没有权限执行此操作";
        if (EndsWith(code, "fork-unavailable")) return "请先完成一轮对话，再创建分支";
        if (EndsWith(code, "denied")) return "没有权限执行此操作";
        if (EndsWith(code, "http/401") || EndsWith(code, "http/403")) return "没有权限访问本机服务";
        return fallback + "（" + code + "）";
    }

    /// <summary>Whether a Remote failure reports the active-session archive refusal.</summary>
    public static bool IsSessionActive(Exception error) =>
        error is RemoteError remote && EndsWith(remote.Code, "session-active");

    /// <summary>Extract a short description of the running activity from a session-active error.</summary>
    public static string? ActiveActivitySummary(Exception error)
    {
        if (error is not RemoteError remote || string.IsNullOrWhiteSpace(remote.DetailsJson)) return null;
        var details = remote.DetailsJson!;
        var activityAt = details.IndexOf("activity", StringComparison.Ordinal);
        if (activityAt < 0) return null;
        var bracket = details.IndexOf('[', activityAt);
        if (bracket < 0) return null;
        var end = details.IndexOf(']', bracket);
        if (end < 0) return null;
        var snippet = details[(bracket + 1)..end];
        var kinds = new List<string>();
        foreach (var piece in snippet.Split(','))
        {
            var trimed = piece.Trim();
            if (trimed.Length == 0) continue;
            var kindAt = trimed.IndexOf("kind", StringComparison.Ordinal);
            if (kindAt < 0) continue;
            var colon = trimed.IndexOf(':', kindAt);
            if (colon < 0) continue;
            var quote = trimed.IndexOf('"', colon);
            if (quote < 0) continue;
            var close = trimed.IndexOf('"', quote + 1);
            if (close < 0) continue;
            var label = ActivityLabel(trimed[(quote + 1)..close]);
            if (label.Length > 0 && !kinds.Contains(label)) kinds.Add(label);
        }
        return kinds.Count == 0 ? null : string.Join("、", kinds);
    }

    private static string ActivityLabel(string kind) => kind switch
    {
        "turn" => "正在运行的对话轮次",
        "subagent" => "正在运行的子代理",
        "job" => "正在运行的后台任务",
        "schedule" => "使用中的计划任务",
        _ => kind,
    };

    private static bool EndsWith(string text, string suffix) =>
        text.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);

    private static bool ContainsCode(string text, string part) =>
        text.Contains(part, StringComparison.OrdinalIgnoreCase);
}
