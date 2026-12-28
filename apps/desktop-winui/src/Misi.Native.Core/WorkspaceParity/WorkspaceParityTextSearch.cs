using System.Globalization;
using System.Text;

namespace Misi.Native.Core.WorkspaceParity;

/// <summary>
/// Case, width, and diacritic insensitive user-search matching. Titles and
/// labels match as substrings or as fuzzy subsequences starting at a word
/// start; paths and opaque ids match as contiguous substrings only.
/// </summary>
public static class WorkspaceParityTextSearch
{
    /// <summary>Sanitize a typed query: trim, drop NUL, and refuse an empty result.</summary>
    public static string? NormalizeQuery(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var cleaned = input.Replace("\0", "").Trim();
        return cleaned.Length == 0 ? null : cleaned;
    }

    /// <summary>Split a query into normalized whitespace-separated terms.</summary>
    public static IReadOnlyList<string> Terms(string query)
    {
        var terms = new List<string>();
        foreach (var part in query.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var normalized = Normalize(part);
            if (normalized.Length > 0) terms.Add(normalized);
        }
        return terms;
    }

    /// <summary>Normalize text for matching: compatibility width fold, case fold, diacritic strip.</summary>
    public static string Normalize(string text)
    {
        if (text.Length == 0) return "";
        var folded = text.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
        var builder = new StringBuilder(folded.Length);
        var decomposed = folded.Normalize(NormalizationForm.FormD);
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
            builder.Append(ch);
        }
        return builder.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>Rank a name match: 0 prefix, 1 substring, 2 fuzzy word-start subsequence, -1 no match.</summary>
    public static int NameRank(string text, string normalizedTerm)
    {
        if (normalizedTerm.Length == 0) return -1;
        var normalized = Normalize(text);
        if (normalized.Length == 0) return -1;
        if (normalized.StartsWith(normalizedTerm, StringComparison.Ordinal)) return 0;
        if (normalized.IndexOf(normalizedTerm, StringComparison.Ordinal) >= 0) return 1;
        return IsWordStartSubsequence(normalized, normalizedTerm) ? 2 : -1;
    }

    /// <summary>Rank a text (path or id) match: 3 substring, -1 no match.</summary>
    public static int TextRank(string text, string normalizedTerm)
    {
        if (normalizedTerm.Length == 0) return -1;
        var normalized = Normalize(text);
        if (normalized.Length == 0) return -1;
        return normalized.IndexOf(normalizedTerm, StringComparison.Ordinal) >= 0 ? 3 : -1;
    }

    /// <summary>Whether every term matches at least one name or text key; returns the worst term rank.</summary>
    public static int MatchAcrossKeys(IReadOnlyList<string> names, IReadOnlyList<string> texts, string query)
    {
        var terms = Terms(query);
        if (terms.Count == 0) return -1;
        var worst = 0;
        foreach (var term in terms)
        {
            var best = -1;
            foreach (var name in names)
            {
                var rank = NameRank(name, term);
                if (rank >= 0 && (best < 0 || rank < best)) best = rank;
            }
            foreach (var text in texts)
            {
                var rank = TextRank(text, term);
                if (rank >= 0 && (best < 0 || rank < best)) best = rank;
            }
            if (best < 0) return -1;
            if (best > worst) worst = best;
        }
        return worst;
    }

    /// <summary>Whether every term is a fuzzy word-start match or substring within a name.</summary>
    public static bool MatchesName(string text, string query)
    {
        var terms = Terms(query);
        if (terms.Count == 0) return false;
        foreach (var term in terms)
        {
            if (NameRank(text, term) < 0) return false;
        }
        return true;
    }

    private static bool IsWordStartSubsequence(string text, string term)
    {
        var first = term[0];
        for (var start = 0; start < text.Length; start++)
        {
            if (text[start] != first) continue;
            if (start > 0 && char.IsLetterOrDigit(text[start - 1])) continue;
            var position = start + 1;
            var matched = true;
            for (var i = 1; i < term.Length; i++)
            {
                var found = false;
                while (position < text.Length)
                {
                    if (text[position] == term[i])
                    {
                        found = true;
                        position++;
                        break;
                    }
                    position++;
                }
                if (!found)
                {
                    matched = false;
                    break;
                }
            }
            if (matched) return true;
        }
        return false;
    }
}
