using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Misi.Native.Core.Documents;

/// <summary>
/// Plain A4 pages that carry a subset of the TrueType faces they draw with, so the file renders
/// without the reader owning any font. Characters are addressed by code point, which covers
/// Chinese, symbols and values above U+FFFF.
/// </summary>
internal static class DocumentPdf
{
    private const double PageWidth = 595;
    private const double PageHeight = 842;
    private const double Margin = 54;
    private const double FontSize = 11.5;
    private const double Leading = 17;
    private const double FirstBaseline = PageHeight - 62;
    private const double LastBaseline = 64;
    private const int Replacement = 0xFFFD;
    private const int ObjectsPerFont = 5;

    /// <summary>Writes one PDF document.</summary>
    /// <param name="output">Target stream.</param>
    /// <param name="text">Editor text.</param>
    /// <returns>A caveat about substituted characters, or null when everything was drawn.</returns>
    public static string? Write(Stream output, string text)
    {
        var fonts = new PdfFonts();
        var faces = new List<Face>();
        var missing = new List<string>();
        var rows = Place(Rows(text), fonts, faces, missing);
        new Writer(output, faces, Paginate(Wrap(rows))).Run();
        return missing.Count == 0
            ? null
            : $"本机没有可嵌入这些字符的授权字体，已用占位符代替：{string.Join(" ", missing.Take(8))}";
    }

    /// <summary>Code points per source line, tabs expanded, soft breaks kept as separate lines.</summary>
    private static List<List<int>> Rows(string text)
    {
        var rows = new List<List<int>>();
        foreach (var source in text.Replace("\t", "    ", StringComparison.Ordinal)
                     .ReplaceLineEndings("\r").Split('\r'))
            rows.Add(source.EnumerateRunes().Select(rune => rune.Value).ToList());
        return rows;
    }

    /// <summary>Binds every code point to one face per source line, substituting undrawable characters.</summary>
    private static List<List<Unit>> Place(
        List<List<int>> rows, PdfFonts fonts, List<Face> faces, List<string> missing)
    {
        var reported = new HashSet<int>();
        var result = new List<List<Unit>>(rows.Count);
        foreach (var row in rows)
        {
            var units = new List<Unit>(row.Count);
            foreach (var codepoint in row)
            {
                // Outline fonts use their default presentation for text and emoji variants.
                if (codepoint is 0xFE0E or 0xFE0F) continue;
                var drawn = fonts.Find(codepoint);
                var fallback = drawn is null;
                drawn ??= fonts.Find(Replacement);
                if (drawn is null) throw new InvalidDataException("没有可用于 PDF 的字体，请安装系统字体后重试");
                if (fallback && reported.Add(codepoint)) missing.Add(Glyph(codepoint));
                var face = faces.FirstOrDefault(entry => ReferenceEquals(entry.Source, drawn));
                if (face is null)
                {
                    face = new Face(drawn);
                    faces.Add(face);
                }
                face.Need(fallback ? Replacement : codepoint);
                units.Add(new Unit(face, fallback ? Replacement : codepoint, codepoint));
            }
            result.Add(units);
        }
        foreach (var face in faces) face.Build();
        return result;
    }

    private static List<Line> Wrap(List<List<Unit>> rows)
    {
        var content = PageWidth - 2 * Margin;
        var lines = new List<Line>();
        foreach (var units in rows)
        {
            var start = 0;
            do
            {
                var cut = Fit(units, start, content);
                var chunks = new List<Chunk>();
                for (var i = start; i < cut; i++)
                {
                    if (chunks.Count > 0 && ReferenceEquals(chunks[^1].Face, units[i].Face))
                        chunks[^1].Add(units[i].Drawn);
                    else chunks.Add(new Chunk(units[i].Face, units[i].Drawn));
                }
                lines.Add(new Line(chunks));
                start = cut;
            }
            while (start < units.Count);
        }
        return lines;
    }

    private static int Fit(List<Unit> units, int start, double content)
    {
        var width = 0d;
        var breakable = start;
        for (var i = start; i < units.Count; i++)
        {
            if (i > start && width + units[i].Advance > content) return breakable > start ? breakable : i;
            width += units[i].Advance;
            if (Breakable(units[i].Codepoint)) breakable = i + 1;
        }
        return units.Count;
    }

    private static bool Breakable(int codepoint) =>
        codepoint is ' ' or '-' or '/' or '‐' ||
        codepoint >= 0x2E80 && codepoint is not (
            >= 0xFF01 and <= 0xFF20 or >= 0xFF3B and <= 0xFF40 or >= 0xFF5B and <= 0xFF65);

    private static List<List<Line>> Paginate(List<Line> lines)
    {
        var perPage = Math.Max(1, (int)Math.Floor((FirstBaseline - LastBaseline) / Leading) + 1);
        var pages = new List<List<Line>>();
        for (var i = 0; i < lines.Count; i += perPage)
        {
            var page = lines.GetRange(i, Math.Min(perPage, lines.Count - i));
            for (var row = 0; row < page.Count; row++) page[row].Y = FirstBaseline - row * Leading;
            pages.Add(page);
        }
        if (pages.Count == 0) pages.Add([]);
        return pages;
    }

    private static string Glyph(int codepoint) => char.ConvertFromUtf32(codepoint);

    private readonly struct Unit(Face face, int drawn, int codepoint)
    {
        public Face Face { get; } = face;
        public int Drawn { get; } = drawn;
        public int Codepoint { get; } = codepoint;
        public double Advance => Face.Width(Drawn) * FontSize / 1000;
    }

    private sealed class Face(TrueTypeFont source)
    {
        private readonly SortedSet<int> _codepoints = [];
        private Dictionary<int, int> _cid = [];
        private Dictionary<int, int> _widths = [];

        public TrueTypeFont Source { get; } = source;
        public string BaseName { get; private set; } = string.Empty;
        public byte[] Program { get; private set; } = [];
        public IReadOnlyDictionary<int, int> CidByCodepoint => _cid;
        public IReadOnlyDictionary<int, int> Widths => _widths;

        public void Need(int codepoint) => _codepoints.Add(codepoint);

        public void Build()
        {
            var tag = SubsetTag(Source.PostScriptName);
            Source.BuildSubset(_codepoints, tag, out var program, out _cid, out _widths);
            Program = program;
            BaseName = tag + Source.PostScriptName;
        }

        public double Width(int codepoint) =>
            _cid.TryGetValue(codepoint, out var cid) && _widths.TryGetValue(cid, out var width) ? width : 500;
    }

    private sealed class Chunk(Face face, int codepoint)
    {
        public Face Face { get; } = face;
        public List<int> Codepoints { get; } = [codepoint];

        public void Add(int codepoint) => Codepoints.Add(codepoint);
    }

    private sealed class Line(List<Chunk> chunks)
    {
        public List<Chunk> Chunks { get; } = chunks;
        public double Y { get; set; }
    }

    private sealed class Writer(Stream output, List<Face> faces, List<List<Line>> pages)
    {
        private readonly List<long> _offsets = [];

        public void Run()
        {
            var fontBase = 3;
            var pageBase = fontBase + faces.Count * ObjectsPerFont;
            var contentBase = pageBase + pages.Count;
            WriteAscii("%PDF-1.7\n");
            Object("<< /Type /Catalog /Pages 2 0 R >>");
            var kids = string.Join(" ", Enumerable.Range(0, pages.Count).Select(index => $"{pageBase + index} 0 R"));
            Object($"<< /Type /Pages /Count {pages.Count} /Kids [{kids}] >>");
            for (var i = 0; i < faces.Count; i++) Font(fontBase + i * ObjectsPerFont, faces[i]);
            for (var i = 0; i < pages.Count; i++)
            {
                var resources = string.Join(" ", faces.Select((face, index) =>
                    $"/F{index + 1} {fontBase + index * ObjectsPerFont} 0 R"));
                Object($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {PageWidth:0} {PageHeight:0}] " +
                    $"/Resources << /Font << {resources} >> >> /Contents {contentBase + i} 0 R >>");
            }
            foreach (var page in pages) Binary(Encoding.ASCII.GetBytes(Body(page)));
            var xref = output.Position;
            WriteAscii($"xref\n0 {_offsets.Count + 1}\n0000000000 65535 f \n");
            foreach (var offset in _offsets)
                WriteAscii(offset.ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n");
            WriteAscii($"trailer\n<< /Size {_offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        }

        private string Body(List<Line> page)
        {
            var body = new StringBuilder("BT\n");
            foreach (var line in page)
            {
                body.Append(CultureInfo.InvariantCulture, $"1 0 0 1 {Margin:0.##} {line.Y:0.##} Tm ");
                foreach (var chunk in line.Chunks)
                {
                    var hex = new StringBuilder();
                    foreach (var codepoint in chunk.Codepoints)
                        if (chunk.Face.CidByCodepoint.TryGetValue(codepoint, out var cid))
                            hex.Append(cid.ToString("X4", CultureInfo.InvariantCulture));
                    if (hex.Length == 0) continue;
                    body.Append(CultureInfo.InvariantCulture,
                        $"/F{faces.IndexOf(chunk.Face) + 1} {FontSize:0.##} Tf ");
                    body.Append('<').Append(hex).Append("> Tj\n");
                }
            }
            return body.Append("ET\n").ToString();
        }

        private void Font(int number, Face face)
        {
            var source = face.Source;
            var box = source.BoundingBox;
            var widths = string.Join(" ", face.Widths.OrderBy(pair => pair.Key)
                .Select(pair => $"{pair.Key} [{pair.Value}]"));
            Object($"<< /Type /Font /Subtype /Type0 /BaseFont /{face.BaseName} /Encoding /Identity-H " +
                $"/DescendantFonts [{number + 1} 0 R] /ToUnicode {number + 4} 0 R >>");
            Object($"<< /Type /Font /Subtype /CIDFontType2 /BaseFont /{face.BaseName} " +
                "/CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> " +
                $"/FontDescriptor {number + 2} 0 R /DW 1000 /W [{widths}] /CIDToGIDMap /Identity >>");
            Object($"<< /Type /FontDescriptor /FontName /{face.BaseName} /Flags 4 " +
                $"/FontBBox [{box[0]} {box[1]} {box[2]} {box[3]}] /ItalicAngle 0 /Ascent {source.Ascent} " +
                $"/Descent {source.Descent} /CapHeight {source.CapHeight} /StemV 88 /FontFile2 {number + 3} 0 R >>");
            Binary(face.Program, $"/Length1 {face.Program.Length}");
            Binary(Encoding.ASCII.GetBytes(ToUnicode(face)));
        }

        private static string ToUnicode(Face face)
        {
            var entries = new StringBuilder();
            foreach (var group in face.CidByCodepoint.OrderBy(entry => entry.Value).Chunk(100))
            {
                entries.Append(CultureInfo.InvariantCulture, $"{group.Length} beginbfchar\n");
                foreach (var pair in group)
                    entries.Append(CultureInfo.InvariantCulture, $"<{pair.Value:X4}> <{Utf16(pair.Key)}>\n");
                entries.Append("endbfchar\n");
            }
            return "/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n" +
                   "/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n" +
                   "/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n" +
                   "1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n" +
                   entries.ToString() +
                   "endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n";
        }

        private static string Utf16(int codepoint) =>
            Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(Glyph(codepoint)));

        private void Object(string body)
        {
            _offsets.Add(output.Position);
            WriteAscii($"{_offsets.Count} 0 obj\n{body}\nendobj\n");
        }

        private void Binary(byte[] data, string extra = "")
        {
            using var compressed = new MemoryStream();
            using (var stream = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
                stream.Write(data);
            _offsets.Add(output.Position);
            WriteAscii($"{_offsets.Count} 0 obj\n<< /Length {compressed.Length}" +
                (extra.Length == 0 ? string.Empty : " " + extra) + " /Filter /FlateDecode >>\nstream\n");
            compressed.WriteTo(output);
            WriteAscii("\nendstream\nendobj\n");
        }

        private void WriteAscii(string value) => output.Write(Encoding.ASCII.GetBytes(value));
    }

    private static string SubsetTag(string name)
    {
        var hash = 17;
        foreach (var character in name) hash = hash * 31 + character;
        var letters = new char[6];
        for (var i = 0; i < 6; i++)
        {
            letters[i] = (char)('A' + (hash & int.MaxValue) % 26);
            hash = hash / 7 + i * 31 + 1;
        }
        return new string(letters) + "+";
    }
}
