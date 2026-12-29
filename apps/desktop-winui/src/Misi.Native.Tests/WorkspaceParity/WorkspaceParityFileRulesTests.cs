using Misi.Native.Core.WorkspaceParity;
using Xunit;

namespace Misi.Native.Tests;

public sealed class WorkspaceParityFileRulesTests
{
    [Fact]
    public void SortEntries_HidesSortsDirectoriesFirst()
    {
        var entries = new[]
        {
            new WorkspaceParityEntry("z.log", "file", 3),
            new WorkspaceParityEntry(".hidden", "file", null),
            new WorkspaceParityEntry("beta", "other", null),
            new WorkspaceParityEntry("alpha", "directory", null),
        };
        var shown = WorkspaceParityFileRules.SortEntries(entries, showHidden: false);
        Assert.Equal(["alpha", "z.log", "beta"], shown.Select(e => e.Name));
        var all = WorkspaceParityFileRules.SortEntries(entries, showHidden: true);
        Assert.Equal(["alpha", ".hidden", "z.log", "beta"], all.Select(e => e.Name));
    }

    [Fact]
    public void JoinAndParentPath_HandleRootAndDepth()
    {
        Assert.Equal("src", WorkspaceParityFileRules.JoinPath("", "src"));
        Assert.Equal("src/app/a.ts", WorkspaceParityFileRules.JoinPath("src/app", "a.ts"));
        Assert.Equal("", WorkspaceParityFileRules.ParentPath("src"));
        Assert.Equal("src", WorkspaceParityFileRules.ParentPath("src/app"));
        Assert.Equal("src", WorkspaceParityFileRules.ParentPath("src/app/"));
    }

    [Fact]
    public void Segments_SplitsForBreadcrumbs()
    {
        Assert.Empty(WorkspaceParityFileRules.Segments(""));
        Assert.Equal(["src"], WorkspaceParityFileRules.Segments("src/./"));
        Assert.Equal(["src", "app", "a.ts"], WorkspaceParityFileRules.Segments("src\\app\\a.ts"));
    }

    [Fact]
    public void LeafName_TakesLastSegment()
    {
        Assert.Equal("a.ts", WorkspaceParityFileRules.LeafName("src/app/a.ts"));
        Assert.Equal("a.ts", WorkspaceParityFileRules.LeafName("C:\\repo\\a.ts"));
        Assert.Equal("", WorkspaceParityFileRules.LeafName(""));
    }

    [Fact]
    public void TryParseExcludedPaths_NormalizesAndReportsErrors()
    {
        Assert.True(WorkspaceParityFileRules.TryParseExcludedPaths("node_modules\nbuild/\r\nsrc/tmp", out var paths, out _));
        Assert.Equal(["node_modules", "build", "src/tmp"], paths);

        Assert.True(WorkspaceParityFileRules.TryParseExcludedPaths("node_modules\nnode_modules", out var deduped, out _));
        Assert.Single(deduped);

        Assert.False(WorkspaceParityFileRules.TryParseExcludedPaths("src/**", out _, out var wildcard));
        Assert.Contains("通配符", wildcard);

        Assert.False(WorkspaceParityFileRules.TryParseExcludedPaths("/abs", out _, out var absolute));
        Assert.Contains("相对于工作区", absolute);

        Assert.False(WorkspaceParityFileRules.TryParseExcludedPaths("a/../b", out _, out var dotDot));
        Assert.Contains("..", dotDot);
    }

    [Fact]
    public void SizeLabel_FormatsBytes()
    {
        Assert.Equal("", WorkspaceParityFileRules.SizeLabel(null));
        Assert.Equal("512 B", WorkspaceParityFileRules.SizeLabel(512));
        Assert.Equal("1.5 KB", WorkspaceParityFileRules.SizeLabel(1536));
        Assert.Equal("2 MB", WorkspaceParityFileRules.SizeLabel(2 * 1024 * 1024));
    }
}
