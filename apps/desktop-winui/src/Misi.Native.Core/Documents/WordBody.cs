using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Misi.Native.Core.Documents;

/// <summary>
/// Maps editor lines onto <c>word/document.xml</c>. Editing only removes or adds <c>w:t</c>,
/// <c>w:tab</c> and <c>w:br</c> nodes, so relationships, styles, media, tables, headers and footers
/// survive. A paragraph holding drawings, page breaks, fields, content controls or annotations is
/// locked: deleting or splitting it throws instead of dropping that content.
/// </summary>
internal sealed class WordBody
{
    private const int DiffLimit = 512;
    private const int MaxXmlChars = 8 * 1024 * 1024;
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XName Preserve = XNamespace.Xml + "space";
    private static readonly string[] InvisibleChildren =
    [
        "rPr", "pPr", "proofErr", "lastRenderedPageBreak", "noBreakHyphen", "softHyphen", "bookmarkStart",
        "bookmarkEnd", "commentRangeStart", "commentRangeEnd", "commentReference", "customXmlInsRangeStart",
        "customXmlInsRangeEnd", "moveFromRangeStart", "moveFromRangeEnd", "moveToRangeStart", "moveToRangeEnd",
        "sdtPr", "sdtEndPr", "sdtEnd", "fallbackText"
    ];
    private static readonly string[] OpaqueLocalNames =
    [
        "AlternateContent", "Fallback", "drawing", "pict", "object", "embeddedObject", "OLEObject",
        "chart", "control", "activeX"
    ];

    private readonly XDocument _xml;
    private readonly List<Paragraph> _paragraphs;

    private WordBody(XDocument xml, XElement body)
    {
        _xml = xml;
        _paragraphs = [];
        Collect(body);
        Text = string.Join("\r", _paragraphs.Select(paragraph => paragraph.Value));
    }

    /// <summary>Editor text: paragraphs joined by a carriage return, soft breaks adding further lines.</summary>
    public string Text { get; }

    public static WordBody Read(byte[] xml)
    {
        using var stream = new MemoryStream(xml, writable: false);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = MaxXmlChars
        });
        var document = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        var body = document.Root?.Element(W + "body") ?? throw new InvalidDataException("无法识别 Word 正文");
        return new WordBody(document, body);
    }

    /// <summary>
    /// Rewrites the tree so the extracted text becomes <paramref name="text"/>.
    /// </summary>
    /// <param name="text">Editor text using carriage returns as line separators.</param>
    public void Apply(string text)
    {
        var oldLines = new List<string>();
        var owners = new List<int>();
        for (var i = 0; i < _paragraphs.Count; i++)
            foreach (var line in _paragraphs[i].Value.Split('\r'))
            {
                oldLines.Add(line);
                owners.Add(i);
            }
        var newLines = text.Split('\r');
        var assigned = new List<string>[_paragraphs.Count];
        for (var i = 0; i < assigned.Length; i++) assigned[i] = [];
        var leading = new List<string>();
        var last = -1;
        foreach (var op in Diff(oldLines, newLines))
            switch (op.Kind)
            {
                case Op.Keep:
                case Op.Replace:
                    last = owners[op.Old];
                    assigned[last].Add(newLines[op.New]);
                    break;
                case Op.Insert when last < 0:
                    leading.Add(newLines[op.New]);
                    break;
                case Op.Insert:
                    assigned[last].Add(newLines[op.New]);
                    break;
            }
        for (var i = 0; i < _paragraphs.Count; i++)
        {
            var paragraph = _paragraphs[i];
            if (assigned[i].Count == 0)
            {
                Remove(paragraph);
                continue;
            }
            var keep = Math.Min(assigned[i].Count, paragraph.Breaks + 1);
            var target = string.Join("\r", assigned[i].Take(keep));
            if (target != paragraph.Value) Splice(paragraph, target);
            Extend(paragraph, assigned[i].Skip(keep).ToList(), i);
        }
        for (var i = leading.Count - 1; i >= 0; i--) AddLeading(leading[i]);
    }

    public byte[] Serialize()
    {
        using var buffer = new MemoryStream();
        using (var writer = XmlWriter.Create(buffer, new XmlWriterSettings
        {
            Encoding = DocumentFiles.Utf8, Indent = false, CloseOutput = false, OmitXmlDeclaration = false
        }))
            _xml.Save(writer);
        return buffer.ToArray();
    }

    private void Collect(XElement element)
    {
        foreach (var child in element.Elements())
        {
            if (child.Name == W + "p")
            {
                var paragraph = new Paragraph(child);
                Read(paragraph, child);
                _paragraphs.Add(paragraph);
            }
            else if (child.Name != W + "sectPr")
                Collect(child);
        }
    }

    private static void Read(Paragraph paragraph, XElement element)
    {
        foreach (var child in element.Elements())
        {
            if (child.Name == W + "p") continue;
            if (child.Name.Namespace == W && InvisibleChildren.Contains(child.Name.LocalName)) continue;
            if (OpaqueLocalNames.Contains(child.Name.LocalName))
            {
                paragraph.Locked = true;
                continue;
            }
            if (child.Name == W + "sdt" || child.Name == W + "customXml") paragraph.Locked = true;
            if (child.Name == W + "r") ReadRun(paragraph, child);
            else Read(paragraph, child);
        }
    }

    private static void ReadRun(Paragraph paragraph, XElement run)
    {
        foreach (var node in run.Elements())
        {
            if (node.Name.Namespace != W)
            {
                paragraph.Locked = true;
                continue;
            }
            switch (node.Name.LocalName)
            {
                case "t":
                    paragraph.Pieces.Add(new Piece(node, run, node.Value, false));
                    break;
                case "tab":
                    paragraph.Pieces.Add(new Piece(node, run, "\t", false));
                    break;
                case "cr":
                case "br" when (string?)node.Attribute(W + "type") is null or "textWrapping":
                    paragraph.Pieces.Add(new Piece(node, run, "\r", true));
                    break;
                case "br" or "lastRenderedPageBreak":
                    paragraph.Locked = true;
                    break;
                default:
                    if (!InvisibleChildren.Contains(node.Name.LocalName)) paragraph.Locked = true;
                    break;
            }
        }
    }

    private void AddLeading(string line)
    {
        if (_paragraphs.Count == 0)
        {
            var body = _xml.Root?.Element(W + "body") ?? throw new InvalidDataException("无法识别 Word 正文");
            var added = new XElement(W + "p", NewRun(line, null));
            body.AddFirst(added);
            _paragraphs.Add(new Paragraph(added));
            return;
        }
        var first = _paragraphs[0];
        var clone = NewParagraph(line, first.Element.Element(W + "pPr"), first.Properties);
        first.Element.AddBeforeSelf(clone);
        _paragraphs.Insert(0, new Paragraph(clone));
    }

    /// <summary>Replaces paragraph text, keeping the runs outside the changed region untouched.</summary>
    private static void Splice(Paragraph paragraph, string target)
    {
        var old = paragraph.Value;
        var shared = Math.Min(old.Length, target.Length);
        var prefix = 0;
        while (prefix < shared && old[prefix] == target[prefix]) prefix++;
        var suffix = 0;
        while (suffix < shared - prefix && old[old.Length - 1 - suffix] == target[target.Length - 1 - suffix]) suffix++;
        if (prefix > 0 && char.IsHighSurrogate(old[prefix - 1])) prefix--;
        if (suffix > 0 && char.IsLowSurrogate(old[old.Length - suffix])) suffix--;
        var regionStart = prefix;
        var regionEnd = old.Length - suffix;

        var offset = 0;
        Piece? before = null;
        var removed = new List<Piece>();
        var head = "";
        var tail = "";
        foreach (var piece in paragraph.Pieces)
        {
            var start = offset;
            var end = offset + piece.Value.Length;
            offset = end;
            if (end <= regionStart)
            {
                before = piece;
                continue;
            }
            if (start >= regionEnd) break;
            if (piece.Node.Name == W + "t")
            {
                if (start < regionStart) head = piece.Value[..(regionStart - start)];
                if (end > regionEnd) tail = piece.Value[(regionEnd - start)..];
            }
            removed.Add(piece);
        }
        var replacement = target[prefix..(target.Length - suffix)];
        if (removed.Count == 0)
        {
            Insert(paragraph, replacement, before);
            return;
        }
        // Replace in situ so run properties, hyperlink parents and drawing order survive.
        if (removed.Count == 1)
        {
            removed[0].Node.ReplaceWith(Nodes(head + replacement + tail));
            return;
        }
        removed[0].Node.ReplaceWith(Nodes(head + replacement));
        for (var i = 1; i < removed.Count - 1; i++) removed[i].Node.Remove();
        removed[^1].Node.ReplaceWith(Nodes(tail));
    }

    private static void Insert(Paragraph paragraph, string text, Piece? before)
    {
        var nodes = Nodes(text).ToList();
        if (before is not null)
        {
            AddInto(before.Run, nodes, before.Node);
            return;
        }
        var first = paragraph.Pieces.FirstOrDefault();
        if (first is not null)
        {
            AddInto(first.Run, nodes, first.Run.Element(W + "rPr"));
            return;
        }
        var run = new XElement(W + "r");
        foreach (var node in nodes) run.Add(node);
        var properties = paragraph.Element.Element(W + "pPr");
        if (properties is not null) properties.AddAfterSelf(run);
        else paragraph.Element.AddFirst(run);
    }

    private static void AddInto(XElement run, List<XElement> nodes, XElement? after)
    {
        var cursor = after;
        foreach (var node in nodes)
        {
            if (cursor is null) run.AddFirst(node);
            else cursor.AddAfterSelf(node);
            cursor = node;
        }
    }

    private static IEnumerable<XElement> Nodes(string text)
    {
        foreach (var piece in Pieces(text))
        {
            if (piece == "\t") yield return new XElement(W + "tab");
            else if (piece == "\r") yield return new XElement(W + "br");
            else
            {
                var value = new XElement(W + "t", piece);
                if (piece.Length != piece.Trim().Length) value.SetAttributeValue(Preserve, "preserve");
                yield return value;
            }
        }
    }

    private static void Extend(Paragraph paragraph, List<string> lines, int index)
    {
        if (lines.Count == 0) return;
        if (paragraph.Locked)
            throw new InvalidDataException($"第 {index + 1} 段含图片、分页符、域或批注，不能拆分成多段，请在 Word 中编辑");
        var anchor = paragraph.Element;
        foreach (var line in lines)
        {
            var added = NewParagraph(line, paragraph.Element.Element(W + "pPr"), paragraph.Properties);
            anchor.AddAfterSelf(added);
            anchor = added;
        }
    }

    private static void Remove(Paragraph paragraph)
    {
        var parent = paragraph.Element.Parent;
        if (parent is null) return;
        if (paragraph.Locked)
            throw new InvalidDataException("删除的段落含图片、分页符、域、内容控件或批注，请在 Word 中删除");
        var blocks = parent.Elements().Where(e =>
            e.Name == W + "p" || e.Name == W + "tbl" || e.Name == W + "sdt" || e.Name == W + "customXml").ToList();
        if (blocks.Count <= 1)
            throw new InvalidDataException("表格单元格或内容控件里的最后一段不能删除，请保留一行文字");
        paragraph.Element.Remove();
    }

    private static XElement NewRun(string text, XElement? properties)
    {
        var run = new XElement(W + "r");
        if (properties is not null) run.Add(new XElement(properties));
        foreach (var node in Nodes(text)) run.Add(node);
        return run;
    }

    private static XElement NewParagraph(string text, XElement? properties, XElement? runProperties)
    {
        var paragraph = new XElement(W + "p");
        if (properties is not null) paragraph.Add(new XElement(properties));
        paragraph.Add(NewRun(text, runProperties));
        return paragraph;
    }

    private static IEnumerable<string> Pieces(string text)
    {
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is not ('\t' or '\r')) continue;
            if (i > start) yield return text[start..i];
            yield return text[i].ToString();
            start = i + 1;
        }
        if (start < text.Length) yield return text[start..];
    }

    private static IEnumerable<Op> Diff(IReadOnlyList<string> oldLines, IReadOnlyList<string> newLines)
    {
        var start = 0;
        while (start < oldLines.Count && start < newLines.Count && oldLines[start] == newLines[start]) start++;
        var endOld = oldLines.Count;
        var endNew = newLines.Count;
        while (endOld > start && endNew > start && oldLines[endOld - 1] == newLines[endNew - 1])
        {
            endOld--;
            endNew--;
        }
        for (var i = 0; i < start; i++) yield return new Op(Op.Keep, i, i);
        var middleOld = endOld - start;
        var middleNew = endNew - start;
        if (middleOld > DiffLimit || middleNew > DiffLimit)
        {
            var pairs = Math.Min(middleOld, middleNew);
            for (var i = 0; i < pairs; i++) yield return new Op(Op.Replace, start + i, start + i);
            for (var i = pairs; i < middleNew; i++) yield return new Op(Op.Insert, -1, start + i);
        }
        else
        {
            var score = new int[middleOld + 1, middleNew + 1];
            for (var i = middleOld - 1; i >= 0; i--)
                for (var j = middleNew - 1; j >= 0; j--)
                    score[i, j] = oldLines[start + i] == newLines[start + j]
                        ? score[i + 1, j + 1] + 1
                        : Math.Max(score[i + 1, j], score[i, j + 1]);
            var x = 0;
            var y = 0;
            while (x < middleOld && y < middleNew)
            {
                if (oldLines[start + x] == newLines[start + y])
                {
                    yield return new Op(Op.Keep, start + x, start + y);
                    x++;
                    y++;
                }
                else if (score[x + 1, y] >= score[x, y + 1])
                {
                    yield return new Op(Op.Replace, start + x, start + y);
                    x++;
                    y++;
                }
                else
                {
                    yield return new Op(Op.Insert, -1, start + y);
                    y++;
                }
            }
            while (y < middleNew)
            {
                yield return new Op(Op.Insert, -1, start + y);
                y++;
            }
        }
        var offset = endNew - endOld;
        for (var i = endOld; i < oldLines.Count; i++) yield return new Op(Op.Keep, i, i + offset);
    }

    private readonly record struct Op(int Kind, int Old, int New)
    {
        public const int Keep = 0;
        public const int Replace = 1;
        public const int Insert = 2;
    }

    private sealed record Piece(XElement Node, XElement Run, string Value, bool SoftBreak);

    private sealed class Paragraph(XElement element)
    {
        public XElement Element { get; } = element;
        public List<Piece> Pieces { get; } = [];
        public bool Locked { get; set; }
        public int Breaks => Pieces.Count(p => p.SoftBreak);
        public string Value => string.Concat(Pieces.Select(p => p.Value));
        public XElement? Properties => Pieces.FirstOrDefault()?.Run.Element(W + "rPr");
    }
}
