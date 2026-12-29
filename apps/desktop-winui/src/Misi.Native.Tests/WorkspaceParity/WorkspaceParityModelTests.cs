using System.Text.Json;
using Misi.Native.Core.WorkspaceParity;
using Xunit;

namespace Misi.Native.Tests;

public sealed class WorkspaceParityModelTests
{
    private static JsonElement Json(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    [Fact]
    public void TryParseWorkspace_DecodesViewAndRejectsMissingIdentity()
    {
        Assert.True(WorkspaceParityJson.TryParseWorkspace(Json("""
        {
          "workspaceId": "w1", "title": "仓库", "path": "C:/repo",
          "sessionIds": ["s1", "s2"], "createdAt": "2026-01-01T00:00:00Z", "updatedAt": "2026-01-02T00:00:00Z"
        }
        """), out var workspace));
        Assert.Equal("w1", workspace.WorkspaceId);
        Assert.Equal("仓库", workspace.Title);
        Assert.Equal(["s1", "s2"], workspace.SessionIds);

        Assert.False(WorkspaceParityJson.TryParseWorkspace(Json("{}"), out _));
        Assert.False(WorkspaceParityJson.TryParseWorkspace(Json("""{"title": "x"}"""), out _));
        Assert.False(WorkspaceParityJson.TryParseWorkspace(Json("[1]"), out _));
    }

    [Fact]
    public void TryParseBaseline_ReadsItemsArchivedAndPinned()
    {
        Assert.True(WorkspaceParityJson.TryParseBaseline(Json("""
        {
          "items": [{"workspaceId": "w1", "title": "t", "path": "p", "sessionIds": []}],
          "archivedSessionIds": ["a1"],
          "pinnedSessionIds": ["p1", "p2"]
        }
        """), out var items, out var archived, out var pinned));
        Assert.Single(items);
        Assert.Equal(["a1"], archived);
        Assert.Equal(["p1", "p2"], pinned);
        // A non-object items field tolerantly parses as an empty item set.
        Assert.True(WorkspaceParityJson.TryParseBaseline(Json("""{"items": "x"}"""), out var none, out _, out _));
        Assert.Empty(none);
    }

    [Fact]
    public void TryParseSession_DecodesSummaryFields()
    {
        Assert.True(WorkspaceParityJson.TryParseSession(Json("""
        {
          "sessionId": "s1", "cwd": "C:/repo", "updatedAt": 1735689600000,
          "running": true, "blank": false, "parentSessionId": null, "origin": "user",
          "agentAvailable": false, "formatStatus": "ok",
          "projections": {"kind": "sequenced", "asOfSeq": 3, "values": {"title": "修复登录"}}
        }
        """), out var session));
        Assert.Equal("s1", session.SessionId);
        Assert.Equal("修复登录", session.Title);
        Assert.True(session.Running);
        Assert.False(session.Blank);
        Assert.False(session.AgentAvailable);
        Assert.Equal("user", session.Origin);

        // Malformed rows are skipped by the list parser, not thrown.
        var list = WorkspaceParityJson.ParseSessionList(Json("""
        {"items": [{"sessionId": "s2"}, {"cwd": "no id"}, 7]}
        """));
        Assert.Single(list);
        Assert.Equal("s2", list[0].SessionId);
    }

    [Fact]
    public void ParseDirectoryListing_DecodesEntriesAndTruncation()
    {
        var listing = WorkspaceParityJson.ParseDirectoryListing(Json("""
        {
          "path": "src/app", "truncated": true,
          "entries": [
            {"name": "a.ts", "type": "file", "size": 100},
            {"name": "lib", "type": "directory"},
            {"name": "link", "type": "other"}
          ]
        }
        """));
        Assert.Equal("src/app", listing.Path);
        Assert.True(listing.Truncated);
        Assert.Equal(3, listing.Entries.Count);
        Assert.Equal(100, listing.Entries[0].Size);
        Assert.Null(listing.Entries[1].Size);
    }

    [Fact]
    public void ParseFileText_DecodesWindowAndDefaults()
    {
        var text = WorkspaceParityJson.ParseFileText(Json("""
        {
          "absolutePath": "C:/repo/src/a.ts", "version": "v9", "bytes": 2048,
          "offset": 11, "text": "console.log(1)", "lines": 1, "eof": false
        }
        """));
        Assert.Equal(11, text.Offset);
        Assert.Equal("v9", text.Version);
        Assert.False(text.Eof);

        var empty = WorkspaceParityJson.ParseFileText(Json("{}"));
        Assert.Equal(1, empty.Offset);
        Assert.Equal(0, empty.Lines);
        Assert.True(empty.Eof is false);
    }

    [Fact]
    public void ParseFileSearch_DecodesMatchesFlags()
    {
        var search = WorkspaceParityJson.ParseFileSearch(Json("""
        {"matches": [{"path": "src/a.ts", "type": "file"}], "truncated": true, "incomplete": true}
        """));
        Assert.Single(search.Matches);
        Assert.Equal("src/a.ts", search.Matches[0].Path);
        Assert.True(search.Truncated);
        Assert.True(search.Incomplete);

        var none = WorkspaceParityJson.ParseFileSearch(Json("[]"));
        Assert.Empty(none.Matches);
    }

    [Fact]
    public void TryParseWatchFrame_ReadsReadyAndChange()
    {
        Assert.True(WorkspaceParityJson.TryParseWatchFrame(Json("""{"kind": "ready"}"""), out var ready));
        Assert.True(ready.Ready);
        Assert.Null(ready.Change);

        Assert.True(WorkspaceParityJson.TryParseWatchFrame(Json("""
        {"kind": "change", "change": {"absolutePath": "C:/repo/src/a.ts", "version": "v2"}}
        """), out var change));
        Assert.False(change.Ready);
        Assert.Equal("C:/repo/src/a.ts", change.Change!.AbsolutePath);
        Assert.False(change.Change.Absent);

        Assert.True(WorkspaceParityJson.TryParseWatchFrame(Json("""
        {"kind": "change", "change": {"absolutePath": "C:/gone", "absent": true}}
        """), out var absent));
        Assert.True(absent.Change!.Absent);

        Assert.False(WorkspaceParityJson.TryParseWatchFrame(Json("""{"kind": "other"}"""), out _));
        Assert.False(WorkspaceParityJson.TryParseWatchFrame(Json("3"), out _));
    }

    [Fact]
    public void Snapshot_AppliesFollowFrames()
    {
        var snapshot = new WorkspaceParitySnapshot();
        Assert.False(snapshot.HasBaseline);

        Assert.True(snapshot.ApplyFrame(Json("""
        {"type": "baseline", "value": {"items": [], "archivedSessionIds": [], "pinnedSessionIds": []}}
        """)));
        Assert.True(snapshot.HasBaseline);

        Assert.True(snapshot.ApplyFrame(Json("""
        {"type": "upsert", "workspace": {"workspaceId": "w1", "title": "a", "path": "p", "sessionIds": ["s1"], "createdAt": "", "updatedAt": ""}}
        """)));
        Assert.True(snapshot.ApplyFrame(Json("""
        {"type": "upsert", "workspace": {"workspaceId": "w2", "title": "b", "path": "q", "sessionIds": [], "createdAt": "", "updatedAt": ""}}
        """)));
        Assert.Equal(2, snapshot.Items.Count);

        Assert.True(snapshot.ApplyFrame(Json("""{"type": "order", "workspaceIds": ["w2", "w1"]}""")));
        Assert.Equal("w2", snapshot.Items[0].WorkspaceId);

        Assert.True(snapshot.ApplyFrame(Json("""{"type": "archived", "archivedSessionIds": ["s1"]}""")));
        Assert.Equal(["s1"], snapshot.ArchivedSessionIds);

        Assert.True(snapshot.ApplyFrame(Json("""{"type": "pinned", "pinnedSessionIds": ["s1"]}""")));
        Assert.Equal(["s1"], snapshot.PinnedSessionIds);

        Assert.True(snapshot.ApplyFrame(Json("""{"type": "remove", "workspaceId": "w1"}""")));
        Assert.Single(snapshot.Items);

        // A later baseline replaces all earlier rows and sets.
        Assert.True(snapshot.ApplyFrame(Json("""
        {"type": "baseline", "value": {"items": [{"workspaceId": "w3", "title": "c", "path": "r", "sessionIds": [], "createdAt": "", "updatedAt": ""}], "archivedSessionIds": [], "pinnedSessionIds": []}}
        """)));
        Assert.Single(snapshot.Items);
        Assert.Empty(snapshot.ArchivedSessionIds);
        Assert.Empty(snapshot.PinnedSessionIds);

        // Malformed frames are ignored, not thrown.
        Assert.False(snapshot.ApplyFrame(Json("""{"type": "upsert"}""")));
        Assert.False(snapshot.ApplyFrame(Json("[]")));
        Assert.Single(snapshot.Items);
    }
}
