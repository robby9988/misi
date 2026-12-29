namespace Misi.Native.Core.Documents;

/// <summary>Load fallback faces only as the document needs them.</summary>
internal sealed class PdfFonts
{
    private static readonly string[] Candidates =
    [
        "segoeui.ttf", "msyh.ttc", "seguisym.ttf", "seguiemj.ttf", "simsunb.ttf",
        "SimsunExtG.ttf", "simsun.ttc", "cambria.ttc", "NotoSansSC-Regular.ttf",
        "DejaVuSans.ttf", "arial.ttf"
    ];

    private readonly List<TrueTypeFont> _faces = [];
    private readonly Dictionary<int, TrueTypeFont?> _resolved = [];
    private int _next;

    /// <summary>Finds the first embeddable face that draws one code point.</summary>
    /// <param name="codepoint">Unicode code point, including values above U+FFFF.</param>
    public TrueTypeFont? Find(int codepoint)
    {
        if (_resolved.TryGetValue(codepoint, out var cached)) return cached;
        var face = _faces.FirstOrDefault(candidate => candidate.Glyph(codepoint) is not null);
        while (face is null && _next < Candidates.Length)
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), Candidates[_next++]);
            if (!File.Exists(path)) continue;
            var candidate = TrueTypeFont.TryOpen(path);
            if (candidate is null) continue;
            _faces.Add(candidate);
            if (candidate.Glyph(codepoint) is not null) face = candidate;
        }
        _resolved[codepoint] = face;
        return face;
    }
}
