using System.Text.Json;
using Misi.Native.Core.ForgeLocal;
using Xunit;

namespace Misi.Native.Tests;

public sealed class ForgeLocalTests
{
    private static JsonElement Wire(object request) =>
        JsonSerializer.SerializeToElement(request, new JsonSerializerOptions(JsonSerializerDefaults.Web));

    private static LocalFile File(string path, string digest, string? previous = null) =>
        new(path, previous, digest, "modified", false, false, false, false, 1, 1, []);

    [Fact]
    public void ScopeOmitsAbsentHeadAndIncludesExplicitBranchDefaults()
    {
        Assert.Equal("""{"kind":"unstaged"}""", Wire(new LocalScope("unstaged").Request()).GetRawText());
        var branch = Wire(new LocalScope("branch").Request());
        Assert.Equal(JsonValueKind.Null, branch.GetProperty("base").ValueKind);
        Assert.Equal(JsonValueKind.Null, branch.GetProperty("commits").ValueKind);
        var selected = Wire(new LocalScope("branch", "refs/heads/topic", "refs/heads/main", new("a", "b")).Request());
        Assert.Equal("refs/heads/topic", selected.GetProperty("head").GetString());
        Assert.Equal("a", selected.GetProperty("commits").GetProperty("from").GetString());
        Assert.Equal("b", selected.GetProperty("commits").GetProperty("to").GetString());
    }

    [Fact]
    public void StageAndRestoreUseShownDigestWhileUnstageAndUndoNameBothSides()
    {
        LocalFile[] files = [File("new", "digest", "old"), File("next", "second")];
        foreach (var kind in new[] { "stage", "restore" })
        {
            var write = Wire(new LocalScope("unstaged").Write(kind, files));
            Assert.Equal("""{"path":"new","digest":"digest"}""", write.GetProperty("files")[0].GetRawText());
        }
        var paths = Wire(new LocalScope("staged").Write("unstage", files)).GetProperty("paths");
        Assert.Equal("""["old","new","next"]""", paths.GetRawText());
        Assert.Equal(LocalScope.Paths(files), paths.Deserialize<string[]>());
    }

    [Theory]
    [InlineData("unstaged", "refs/heads/topic", "stage")]
    [InlineData("branch", null, "stage")]
    [InlineData("uncommitted", null, "restore")]
    [InlineData("staged", null, "restore")]
    [InlineData("unstaged", null, "unstage")]
    public void RejectsWritesOutsideSessionIndexAndWorkingTree(string kind, string? head, string action) =>
        Assert.Throws<InvalidOperationException>(() => new LocalScope(kind, head).Write(action, [File("a", "b")]));

    [Fact]
    public void LensVersionMatchesHostUtf16AndOrderedFileVectors()
    {
        var diff = new LocalDiff(null, null, 0, [File("目录/🌊", "ab"), File("x", "cd")]);
        Assert.Equal("052e81b4c3dec8", diff.LensVersion());
        Assert.Equal("0bdcb81aee8d83", (diff with { Files = [] }).LensVersion());
        Assert.NotEqual(diff.LensVersion(), (diff with { Files = diff.Files.Reverse().ToArray() }).LensVersion());
    }

    [Fact]
    public void LensRangesIncludeEndpointsAndIgnoreEmptySides()
    {
        var hunk = new LocalHunk(5, 0, 6, 3, []);
        Assert.True(hunk.Matches(null));
        Assert.True(hunk.Matches(new([], [new(8, 10)])));
        Assert.False(hunk.Matches(new([new(5, 5)], [new(9, 10)])));
        Assert.True((hunk with { OldLines = 1 }).Matches(new([new(3, 5)], [])));
    }
}
