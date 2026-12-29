using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Misi.Native.Core.Parity;
using Misi.Native.Core.Protocol;

namespace Misi.Native.Core.Documents;

/// <summary>Imports body text only. All writes publish a new file after encoding completes.</summary>
public static class DocumentFiles
{
    private const int MaxBytes = 8 * 1024 * 1024;
    public const int MaxCharacters = 200_000;
    private static readonly XNamespace Word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    internal static readonly UTF8Encoding Utf8 = new(false, true);

    public static string Validate(string text)
    {
        if (text.Length > MaxCharacters || text.Contains('\0'))
            throw new InvalidDataException("请打开 20 万字符以内的文本文档");
        return text.ReplaceLineEndings("\r");
    }

    /// <summary>Reads editor text. A DOCX contributes its body paragraphs; other files are UTF-8 text.</summary>
    /// <param name="path">File to read.</param>
    public static string Read(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > MaxBytes) throw new InvalidDataException("请选择不超过 8 MB 的文件");
        if (Path.GetExtension(path).Equals(".docx", StringComparison.OrdinalIgnoreCase))
        {
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            var entry = archive.GetEntry("word/document.xml");
            if (entry is null || entry.Length > MaxBytes)
                throw new InvalidDataException("Word 正文缺失或超过 8 MB");
            using var body = entry.Open();
            using var buffer = new MemoryStream();
            body.CopyTo(buffer);
            return Validate(WordBody.Read(buffer.ToArray()).Text);
        }

        using var input = new StreamReader(stream, Utf8, detectEncodingFromByteOrderMarks: true);
        return Validate(input.ReadToEnd());
    }

    public static IReadOnlyList<string> Presented(JsonElement page)
    {
        var files = new List<string>();
        foreach (var record in page.GetProperty("records").EnumerateArray())
        {
            if (!record.TryGetProperty("event", out var item) ||
                item.GetProperty("type").GetString() != "deliverables/presented") continue;
            foreach (var file in item.GetProperty("data").GetProperty("files").EnumerateArray())
            {
                var path = file.GetProperty("path").GetString();
                if (Path.GetExtension(path)?.ToLowerInvariant() is ".md" or ".txt" or ".docx")
                    files.Add(path!);
            }
        }
        return files.AsEnumerable().Reverse().Distinct().ToArray();
    }

    public static async Task<string> ReadSessionTextAsync(DshApiClient api, string sessionId, string path, CancellationToken token)
    {
        var page = await api.Rpc.CallRawAsync(RemoteEndpoint.WorkspaceFiles.Read, new
        {
            workspaceFileScopeId = sessionId, path, range = new { }
        }, token);
        if (!page.GetProperty("eof").GetBoolean())
            throw new InvalidDataException("会话文件超过单页限制，请从本机打开完整文件");
        return Validate(page.GetProperty("text").GetString() ?? throw new InvalidDataException("未读取到正文"));
    }

    /// <summary>
    /// Publishes a new copy and returns a caveat the interface should show, or null.
    /// </summary>
    /// <param name="path">Destination that must not exist yet.</param>
    /// <param name="text">Editor text.</param>
    /// <param name="source">Package of the opened DOCX, or null to build a fresh one.</param>
    /// <returns>A notice about lost formatting or undrawable characters, otherwise null.</returns>
    public static string? SaveCopy(string path, string text, WordDocument? source = null)
    {
        text = Validate(text);
        if (source is not null && Path.GetExtension(path).Equals(".docx", StringComparison.OrdinalIgnoreCase))
        {
            source.SaveCopy(path, text);
            return null;
        }
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var temporary = Path.Combine(directory, Path.GetRandomFileName());
        if (File.Exists(path)) throw new IOException("文件已存在");
        var created = false;
        string? notice;
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                switch (Path.GetExtension(path).ToLowerInvariant())
                {
                    case ".txt":
                    case ".md":
                        output.Write(Utf8.GetBytes(text.ReplaceLineEndings("\r\n")));
                        notice = null;
                        break;
                    case ".docx":
                        WriteWord(output, text);
                        notice = "未关联原始 Word 文件，已按纯文本新建文档";
                        break;
                    case ".pdf":
                        notice = DocumentPdf.Write(output, text);
                        break;
                    default:
                        throw new InvalidDataException("请选择 TXT、Markdown、Word 或 PDF");
                }
                output.Flush(true);
            }
            File.Move(temporary, path);
            return notice;
        }
        catch
        {
            if (created) File.Delete(temporary);
            throw;
        }
    }

    private static void WriteWord(Stream output, string text)
    {
        using var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        void WritePart(string name, string xml)
        {
            using var part = archive.CreateEntry(name).Open();
            part.Write(Utf8.GetBytes(xml));
        }
        WritePart("[Content_Types].xml", """
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
              <Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/>
            </Types>
            """);
        WritePart("_rels/.rels", """
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/>
            </Relationships>
            """);
        using var document = archive.CreateEntry("word/document.xml").Open();
        using var writer = XmlWriter.Create(document, new XmlWriterSettings { Encoding = Utf8 });
        writer.WriteStartElement("w", "document", Word.NamespaceName);
        writer.WriteStartElement("w", "body", Word.NamespaceName);
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            writer.WriteStartElement("w", "p", Word.NamespaceName);
            writer.WriteStartElement("w", "r", Word.NamespaceName);
            writer.WriteStartElement("w", "t", Word.NamespaceName);
            writer.WriteAttributeString("xml", "space", XNamespace.Xml.NamespaceName, "preserve");
            writer.WriteString(line);
            writer.WriteEndElement();
            writer.WriteEndElement();
            writer.WriteEndElement();
        }
    }
}
