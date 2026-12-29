namespace Misi.Native.Core.Documents;

/// <summary>Anchors a proposed edit to one exact selection of the draft that was reviewed.</summary>
public sealed record DocumentRevision(string Draft, int Start, int Length, string Suggestion)
{
    public string Original => Draft.Substring(Start, Length);

    public string Accept(string current)
    {
        if (current != Draft) throw new InvalidDataException("正文已更改，请重新选择修订段落");
        return DocumentFiles.Validate(string.Concat(Draft.AsSpan(0, Start), Suggestion, Draft.AsSpan(Start + Length)));
    }
}
