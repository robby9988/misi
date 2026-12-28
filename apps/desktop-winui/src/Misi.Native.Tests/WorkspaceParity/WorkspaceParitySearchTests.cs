using Misi.Native.Core.WorkspaceParity;
using Xunit;

namespace Misi.Native.Tests;

public sealed class WorkspaceParitySearchTests
{
    [Fact]
    public void NormalizeQuery_TrimsAndDropsEmpty()
    {
        Assert.Null(WorkspaceParityTextSearch.NormalizeQuery(null));
        Assert.Null(WorkspaceParityTextSearch.NormalizeQuery("   "));
        Assert.Equal("登录", WorkspaceParityTextSearch.NormalizeQuery(" 登录 \0"));
    }

    [Fact]
    public void Normalize_FoldsCaseWidthAndDiacritics()
    {
        Assert.Equal("abc", WorkspaceParityTextSearch.Normalize("ABC"));
        // Full-width Latin folds to ASCII via compatibility decomposition.
        Assert.Equal("abc", WorkspaceParityTextSearch.Normalize("ＡＢＣ"));
        Assert.Equal("cafe", WorkspaceParityTextSearch.Normalize("café"));
        Assert.Equal("", WorkspaceParityTextSearch.Normalize(""));
    }

    [Fact]
    public void NameRank_OrdersPrefixSubstringAndSubsequence()
    {
        Assert.Equal(0, WorkspaceParityTextSearch.NameRank("登录页", "登录"));
        Assert.Equal(1, WorkspaceParityTextSearch.NameRank("用户登录", "登录"));
        // Fuzzy matches a word-start subsequence across ASCII letters only.
        Assert.Equal(2, WorkspaceParityTextSearch.NameRank("AbCd", "ad"));
        Assert.Equal(-1, WorkspaceParityTextSearch.NameRank("无关", "登录"));
        Assert.Equal(-1, WorkspaceParityTextSearch.NameRank("登录", ""));
    }

    [Fact]
    public void TextRank_MatchesSubstringOnly()
    {
        Assert.Equal(3, WorkspaceParityTextSearch.TextRank("C:/repo/src/a.ts", "a.ts"));
        Assert.Equal(-1, WorkspaceParityTextSearch.TextRank("C:/repo/src/a.ts", "ats"));
    }

    [Fact]
    public void MatchAcrossKeys_RequiresEveryTermAndUsesWorstRank()
    {
        Assert.Equal(1, WorkspaceParityTextSearch.MatchAcrossKeys(["修复登录"], [], "登录"));
        // Two terms must both match; the worst rank wins.
        Assert.Equal(1, WorkspaceParityTextSearch.MatchAcrossKeys(["修复登录", "构建"], ["x"], "登录 构建"));
        Assert.Equal(-1, WorkspaceParityTextSearch.MatchAcrossKeys(["修复"], [], "登录"));
        Assert.Equal(-1, WorkspaceParityTextSearch.MatchAcrossKeys(["修复"], [], "  "));
    }
}
