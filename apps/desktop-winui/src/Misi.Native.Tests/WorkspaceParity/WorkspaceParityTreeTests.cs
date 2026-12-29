using Misi.Native.Core.WorkspaceParity;
using Xunit;

namespace Misi.Native.Tests;

public sealed class WorkspaceParityTreeTests
{
    private static WorkspaceParityWorkspace Workspace(string id, params string[] sessionIds) =>
        new(id, $"ws-{id}", $"C:/ws-{id}", sessionIds, "", "");

    private static WorkspaceParitySession Session(
        string id,
        string title = "",
        long updatedAt = 1,
        bool blank = false,
        string? origin = null,
        string? parent = null,
        string? cwd = null) =>
        new(id, title, cwd, updatedAt, false, blank, parent, origin, true, null);

    private static WorkspaceParitySnapshot Snapshot(
        WorkspaceParityWorkspace[] items, string[]? archived = null, string[]? pinned = null)
    {
        var snapshot = new WorkspaceParitySnapshot();
        var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
        {
            type = "baseline",
            value = new { items, archivedSessionIds = archived ?? [], pinnedSessionIds = pinned ?? [] },
        }, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        using var doc = System.Text.Json.JsonDocument.Parse(bytes);
        Assert.True(snapshot.ApplyFrame(doc.RootElement.Clone()));
        return snapshot;
    }

    [Fact]
    public void DisplayWorkspaceTitle_LocalizesDefaultAndFallsBackToBasename()
    {
        Assert.Equal(WorkspaceParityTree.DefaultWorkspaceLabel,
            WorkspaceParityTree.DisplayWorkspaceTitle(new("w", "default-workspace", "C:/x", [], "", "")));
        Assert.Equal("命名", WorkspaceParityTree.DisplayWorkspaceTitle(new("w", "命名", "C:/x", [], "", "")));
        Assert.Equal("x", WorkspaceParityTree.DisplayWorkspaceTitle(new("w", "", "C:/x", [], "", "")));
    }

    [Fact]
    public void SessionDisplayTitle_UsesTitleThenBasenameThenIdPrefix()
    {
        Assert.Equal("新会话", WorkspaceParityTree.SessionDisplayTitle(
            Session("cur", blank: true), "cur"));
        Assert.Equal("工作区测试", WorkspaceParityTree.SessionDisplayTitle(
            Session("cur", title: "工作区测试", blank: true), "cur"));
        Assert.Equal("标题", WorkspaceParityTree.SessionDisplayTitle(Session("s1", title: "标题"), null));
        Assert.Equal("repo", WorkspaceParityTree.SessionDisplayTitle(
            Session("s1", cwd: "C:/code/repo"), null));
        Assert.Equal("abcdefgh1234", WorkspaceParityTree.SessionDisplayTitle(Session("abcdefgh12345678"), null));
    }

    [Fact]
    public void IsTopLevel_FiltersSubagentAndSideConversations()
    {
        Assert.True(WorkspaceParityTree.IsTopLevel(Session("s1")));
        Assert.False(WorkspaceParityTree.IsTopLevel(Session("s1", origin: "subagent")));
        Assert.False(WorkspaceParityTree.IsTopLevel(Session("s1", origin: "side")));
        Assert.False(WorkspaceParityTree.IsTopLevel(Session("s1", parent: "p1")));
    }

    [Fact]
    public void IsVisible_AppliesArchivedFilterAndBlankRule()
    {
        IReadOnlySet<string> archived = new HashSet<string>(["a1"]);
        var visible = Session("a1");
        Assert.False(WorkspaceParityTree.IsVisible(visible, null, archived, WorkspaceArchivedFilter.Default));
        Assert.True(WorkspaceParityTree.IsVisible(visible, null, archived, WorkspaceArchivedFilter.Show));
        Assert.True(WorkspaceParityTree.IsVisible(visible, null, archived, WorkspaceArchivedFilter.Only));

        var blankOther = Session("blank-1", blank: true);
        IReadOnlySet<string> empty = new HashSet<string>();
        Assert.False(WorkspaceParityTree.IsVisible(blankOther, "other", empty, WorkspaceArchivedFilter.Default));
        Assert.True(WorkspaceParityTree.IsVisible(blankOther, "blank-1", empty, WorkspaceArchivedFilter.Default));
    }

    [Fact]
    public void BuildTree_GroupsByWorkspaceAndAppendsUngrouped()
    {
        var snapshot = Snapshot(
            [Workspace("w1", "s1", "s2"), Workspace("w2")],
            archived: ["s2"],
            pinned: ["s1"]);
        var sessions = new[]
        {
            Session("s1", title: "置顶"),
            Session("s2", title: "已归档"),
            Session("s3", title: "未分组"),
            Session("s4", origin: "subagent"),
            Session("s5", blank: true),
        };
        var groups = WorkspaceParityTree.BuildTree(snapshot, sessions, WorkspaceArchivedFilter.Show, null);
        Assert.Equal(3, groups.Count);
        Assert.Equal("w1", groups[0].WorkspaceId);
        Assert.Equal(1, groups[0].ArchivedCount);
        // Show mixes archived rows into their kept slots, pinned first.
        Assert.Equal(["s1", "s2"], groups[0].Sessions.Select(s => s.SessionId).ToArray());
        Assert.Equal("w2", groups[1].WorkspaceId);
        Assert.Equal("未分组任务", groups[2].Title);
        Assert.True(groups[2].IsUngrouped);
        Assert.Equal("s3", groups[2].Sessions.Single().SessionId);

        // Default filter hides the archived row; Only filter shows only archived groups.
        var defaults = WorkspaceParityTree.BuildTree(snapshot, sessions, WorkspaceArchivedFilter.Default, null);
        Assert.Equal("s1", Assert.Single(defaults[0].Sessions).SessionId);
        var only = WorkspaceParityTree.BuildTree(snapshot, sessions, WorkspaceArchivedFilter.Only, null);
        Assert.Single(only);
        Assert.Equal("w1", only[0].WorkspaceId);
        Assert.Equal("s2", Assert.Single(only[0].Sessions).SessionId);
    }

    [Fact]
    public void SearchSessions_RanksTitleMatchesAndAppendsContentHits()
    {
        var snapshot = Snapshot([Workspace("w1", "s1")]);
        var sessions = new[]
        {
            Session("s1", title: "修复登录", updatedAt: 10, cwd: "C:/repo"),
            Session("s2", title: "无关", updatedAt: 5),
        };
        var content = new WorkspaceParitySessionSearch([new WorkspaceParitySessionHit("s2", "…登录…")], false);
        var hits = WorkspaceParityTree.SearchSessions(snapshot, sessions, "登录",
            WorkspaceArchivedFilter.Default, null, content);
        Assert.Equal(2, hits.Count);
        Assert.Equal("s1", hits[0].SessionId);
        Assert.True(hits[0].Rank <= 1);
        // The content hit keeps the Host snippet and is not locally selectable.
        Assert.Equal("s2", hits[1].SessionId);
        Assert.Equal("…登录…", hits[1].Snippet);

        var none = WorkspaceParityTree.SearchSessions(snapshot, sessions, "  ",
            WorkspaceArchivedFilter.Default, null);
        Assert.Empty(none);
    }
}
