using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Misi.Native.Core.Protocol;

namespace Misi.Native.Core.WorkspaceParity;

/// <summary>Extract selectable OOXML content without resolving external links or executing embedded content.</summary>
public static class OfficePreview
{
    /// <summary>Read paragraphs, slide text, or cell references and cached values from a bounded preview.</summary>
    public static string Read(byte[] bytes, string extension, CancellationToken token) =>
        Read(bytes.AsMemory(), extension, token);

    /// <summary>Read paragraphs, slide text, or cell references and cached values directly from a memory slice without copying.</summary>
    public static string Read(ReadOnlyMemory<byte> bytes, string extension, CancellationToken token)
    {
        using var backing = DshRpcClient.OpenReadOnlyMemoryStream(bytes);
        using var archive = new ZipArchive(backing, ZipArchiveMode.Read);
        var output = new StringBuilder();
        const int maxChars = 60000;
        long remaining = 16 * 1024 * 1024;
        XDocument ReadPart(ZipArchiveEntry part)
        {
            token.ThrowIfCancellationRequested();
            remaining -= part.Length;
            if (part.Length > 8 * 1024 * 1024 || remaining < 0) throw new InvalidDataException();
            using var stream = part.Open();
            using var xml = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = part.Length
            });
            return XDocument.Load(xml);
        }

        if (extension == ".docx")
        {
            var word = ReadPart(archive.GetEntry("word/document.xml") ?? throw new InvalidDataException());
            AppendParagraphs(word);
        }
        else
        {
            var sheets = extension == ".xlsx";
            var prefix = sheets ? "xl/worksheets/sheet" : "ppt/slides/slide";
            var shared = sheets && archive.GetEntry("xl/sharedStrings.xml") is { } strings
                ? ReadPart(strings).Descendants().Where(e => e.Name.LocalName == "si").Select(TextRuns).ToArray()
                : Array.Empty<string>();
            var parts = archive.Entries.Where(e => e.FullName.StartsWith(prefix, StringComparison.Ordinal)
                && e.FullName.EndsWith(".xml", StringComparison.Ordinal)
                && int.TryParse(e.FullName.AsSpan(prefix.Length, e.FullName.Length - prefix.Length - 4), out _))
                .OrderBy(e => int.Parse(e.FullName[prefix.Length..^4])).ToArray();
            if (parts.Length == 0) throw new InvalidDataException();
            foreach (var part in parts)
            {
                var number = part.FullName[prefix.Length..^4];
                output.AppendLine(sheets ? $"工作表 {number}" : $"幻灯片 {number}");
                var document = ReadPart(part);
                if (sheets)
                {
                    foreach (var row in document.Descendants().Where(e => e.Name.LocalName == "row"))
                    {
                        token.ThrowIfCancellationRequested();
                        foreach (var cell in row.Elements().Where(e => e.Name.LocalName == "c"))
                        {
                            var value = cell.Elements().FirstOrDefault(e => e.Name.LocalName == "v")?.Value ?? TextRuns(cell);
                            if ((string?)cell.Attribute("t") == "s" && int.TryParse(value, out var index)
                                && index >= 0 && index < shared.Length) value = shared[index];
                            output.Append((string?)cell.Attribute("r")).Append("  ").Append(value).Append('\t');
                            if (output.Length >= maxChars) break;
                        }
                        output.AppendLine();
                        if (output.Length >= maxChars) break;
                    }
                }
                else AppendParagraphs(document);
                if (output.Length >= maxChars) break;
                output.AppendLine();
            }
        }
        return output.Length >= maxChars ? output.ToString(0, maxChars) + "\n…仅显示部分内容" : output.ToString().TrimEnd();

        void AppendParagraphs(XDocument document)
        {
            foreach (var paragraph in document.Descendants().Where(e => e.Name.LocalName == "p"))
            {
                token.ThrowIfCancellationRequested();
                output.AppendLine(TextRuns(paragraph));
                if (output.Length >= maxChars) break;
            }
        }
    }

    private static string TextRuns(XElement element) =>
        string.Concat(element.Descendants().Where(e => e.Name.LocalName == "t").Select(e => e.Value));
}
