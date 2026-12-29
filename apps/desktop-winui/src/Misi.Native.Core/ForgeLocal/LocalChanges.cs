namespace Misi.Native.Core.ForgeLocal;

public sealed record CommitRange(string From, string To);

/// <summary>Only branch reads carry base and commits. An absent head targets the session checkout.</summary>
public sealed record LocalScope(string Kind, string? Head = null, string? Base = null, CommitRange? Commits = null)
{
    public object Request()
    {
        var scope = new Dictionary<string, object?> { ["kind"] = Kind };
        if (Head != null) scope.Add("head", Head);
        if (Kind == "branch")
        {
            scope.Add("base", Base);
            scope.Add("commits", Commits);
        }
        return scope;
    }

    public object Write(string kind, LocalFile[] files)
    {
        if (Head != null || files.Length == 0) throw new InvalidOperationException();
        return (Kind, kind) switch
        {
            ("unstaged", "stage" or "restore") => new { kind, files = files.Select(file => new { file.Path, file.Digest }) },
            ("staged", "unstage") => new { kind, paths = Paths(files) },
            _ => throw new InvalidOperationException()
        };
    }

    public static string[] Paths(LocalFile[] files) => files.SelectMany(file =>
        file.PreviousPath is string old ? new[] { old, file.Path } : new[] { file.Path }).ToArray();
}

public sealed record LocalFile(string Path, string? PreviousPath, string Digest, string Status,
    bool Binary, bool Oversized, bool Untracked, bool Submodule, int Additions, int Deletions, LocalHunk[] Hunks);

public sealed record LocalHunk(int OldStart, int OldLines, int NewStart, int NewLines, string[] Lines)
{
    public bool Matches(LensRanges? ranges) => ranges == null ||
        ranges.Old.Any(range => range.Meets(OldStart, OldLines)) ||
        ranges.New.Any(range => range.Meets(NewStart, NewLines));
}

public sealed record LensRange(int Start, int End)
{
    public bool Meets(int first, int count) => count > 0 && Start < (long)first + count && End >= first;
}

public sealed record LensRanges(LensRange[] Old, LensRange[] New);
public sealed record LensKeep(LensRanges? Ranges);
public sealed record LocalDiff(string? Base, string? Worktree, int Omitted, LocalFile[] Files)
{
    /// <summary>Matches client-ui-forge/lens-version.ts over UTF-16 code units in Host file order.</summary>
    public string LensVersion()
    {
        unchecked
        {
            uint first = 0xdeadbeef, second = 0x41c6ce57;
            foreach (var file in Files)
            {
                foreach (var code in file.Path + "\0" + file.Digest + "\u0001")
                {
                    first = (first ^ code) * 2654435761u;
                    second = (second ^ code) * 1597334677u;
                }
            }
            first = Mix(first, second);
            second = Mix(second, first);
            return (((ulong)(second & 2097151) << 32) | first).ToString("x14");
        }
    }

    private static uint Mix(uint left, uint right) =>
        unchecked((left ^ (left >> 16)) * 2246822507u ^ (right ^ (right >> 13)) * 3266489909u);
}
