using System.Text.Json;
using Misi.Native.Core.Protocol;
using Misi.Native.Core.WorkspaceParity;
using Xunit;

namespace Misi.Native.Tests;

public sealed class WorkspaceParityErrorsTests
{
    private static RemoteError Error(string code, string detailsJson) =>
        new(code, code, detailsJson);

    [Fact]
    public void Describe_MapsKnownCodesToChineseText()
    {
        Assert.Equal("请先完成一轮对话，再创建分支", WorkspaceParityErrors.Describe(Error("session/fork-unavailable", "{}"), "fallback"));
        Assert.Equal("目录不存在或无法用作工作区", WorkspaceParityErrors.Describe(Error("workspace/invalid-path", "{}"), "fallback"));
        Assert.Equal("已有同名工作区，请换一个名称", WorkspaceParityErrors.Describe(Error("workspace/name-conflict", "{}"), "fallback"));
        Assert.Equal("会话仍在运行，需先停止活动再归档", WorkspaceParityErrors.Describe(Error("workspace/session-active", "{}"), "fallback"));
        Assert.Equal("文件不是可预览的 UTF-8 文本，请用系统应用打开", WorkspaceParityErrors.Describe(Error("workspace-file/not-text", "{}"), "fallback"));
        Assert.Equal("路径超出工作区范围", WorkspaceParityErrors.Describe(Error("workspace-file/outside-workspace", "{}"), "fallback"));
        Assert.Equal("文件或目录不存在", WorkspaceParityErrors.Describe(Error("workspace-file/not-found", "{}"), "fallback"));
        // unknown-session precedes not-found in the map: workspace ids in the code keep the session text.
        Assert.Equal("会话不存在或不属于该工作区", WorkspaceParityErrors.Describe(Error("workspace/unknown-session", "{}"), "fallback"));
        Assert.Equal("没有权限执行此操作", WorkspaceParityErrors.Describe(Error("remote-access/denied", "{}"), "fallback"));
    }

    [Fact]
    public void Describe_KeepsFallbackAndCodeForUnknownErrors()
    {
        var text = WorkspaceParityErrors.Describe(Error("gateway/internal", "{}"), "操作失败");
        Assert.Equal("操作失败（gateway/internal）", text);
        // Cancellation loses the code but gains a plain notice.
        Assert.Equal("操作已取消", WorkspaceParityErrors.Describe(new OperationCanceledException(), "fallback"));
        // Non-Remote exceptions keep the caller's fallback verbatim.
        Assert.Equal("操作失败", WorkspaceParityErrors.Describe(new InvalidOperationException("x"), "操作失败"));
    }

    [Fact]
    public void IsSessionActive_OnlyMatchesSessionActiveCode()
    {
        Assert.True(WorkspaceParityErrors.IsSessionActive(Error("workspace/session-active", "{}")));
        Assert.False(WorkspaceParityErrors.IsSessionActive(Error("workspace/name-conflict", "{}")));
        Assert.False(WorkspaceParityErrors.IsSessionActive(new OperationCanceledException()));
    }

    [Fact]
    public void ActiveActivitySummary_ListsDistinctKinds()
    {
        var details = JsonSerializer.Serialize(new
        {
            activity = new object[] { new { kind = "turn" }, new { kind = "subagent" }, new { kind = "turn" } },
        });
        Assert.Equal("正在运行的对话轮次、正在运行的子代理",
            WorkspaceParityErrors.ActiveActivitySummary(Error("workspace/session-active", details)));

        Assert.Null(WorkspaceParityErrors.ActiveActivitySummary(Error("workspace/session-active", "{}")));
        Assert.Null(WorkspaceParityErrors.ActiveActivitySummary(Error("workspace/session-active",
            JsonSerializer.Serialize(new { activity = new object[] { new { kind = "turn" } } }).Replace("[", ""))));
    }
}
