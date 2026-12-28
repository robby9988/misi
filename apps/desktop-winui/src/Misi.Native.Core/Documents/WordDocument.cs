using System.IO.Compression;

namespace Misi.Native.Core.Documents;

/// <summary>
/// Keeps every part of the source DOCX package in memory and writes text edits back into
/// <c>word/document.xml</c> only, so relationships, styles, media, tables, headers and footers
/// survive. The published file is re-opened and compared before it becomes visible.
/// </summary>
public sealed class WordDocument : IDisposable
{
    private const int MaxEntryBytes = 8 * 1024 * 1024;
    private const int MaxPackageBytes = 32 * 1024 * 1024;
    private const string DocumentPart = "word/document.xml";
    private readonly List<Part> _parts;
    private readonly int _documentIndex;
    private bool _disposed;

    private WordDocument(List<Part> parts)
    {
        _parts = parts;
        _documentIndex = parts.FindIndex(p => p.Name.Equals(DocumentPart, StringComparison.OrdinalIgnoreCase));
        if (_documentIndex < 0) throw new InvalidDataException("Word 正文缺失");
        Text = WordBody.Read(parts[_documentIndex].Bytes).Text;
        if (Text.Length > DocumentFiles.MaxCharacters)
            throw new InvalidDataException("请打开 20 万字符以内的文本文档");
    }

    /// <summary>Editor text for the package: paragraphs joined by a carriage return.</summary>
    public string Text { get; }

    public static WordDocument Open(string path)
    {
        var parts = new List<Part>();
        long unpacked = 0;
        using var stream = File.OpenRead(path);
        if (stream.Length > MaxPackageBytes) throw new InvalidDataException("请选择不超过 32 MB 的 Word 文件");
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        foreach (var entry in archive.Entries)
        {
            if (entry.Length > MaxEntryBytes) throw new InvalidDataException($"Word 部件超过 8 MB：{entry.FullName}");
            unpacked += entry.Length;
            if (unpacked > MaxPackageBytes) throw new InvalidDataException("Word 包解压后超过 32 MB");
            using var content = entry.Open();
            var bytes = new byte[(int)entry.Length];
            content.ReadExactly(bytes);
            if (content.ReadByte() != -1) throw new InvalidDataException("Word 部件长度异常");
            parts.Add(new Part(entry.FullName, bytes));
        }
        return new WordDocument(parts);
    }

    /// <summary>
    /// Publishes a new file carrying every original part with only the edited paragraph text.
    /// </summary>
    /// <param name="destination">Unused destination path; the file is published atomically.</param>
    /// <param name="text">Editor text to write back.</param>
    /// <exception cref="InvalidDataException">The edit drops protected content or fails re-reading.</exception>
    public void SaveCopy(string destination, string text)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        text = DocumentFiles.Validate(text);
        var full = Path.GetFullPath(destination);
        if (File.Exists(full)) throw new IOException("文件已存在");
        var body = WordBody.Read(_parts[_documentIndex].Bytes);
        body.Apply(text);
        var edited = body.Serialize();
        var temporary = Path.Combine(Path.GetDirectoryName(full)!, Path.GetRandomFileName());
        var created = false;
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
                {
                    for (var i = 0; i < _parts.Count; i++)
                    {
                        using var target = archive.CreateEntry(_parts[i].Name, CompressionLevel.Optimal).Open();
                        target.Write(i == _documentIndex ? edited : _parts[i].Bytes);
                    }
                }
                output.Flush(true);
            }
            using var written = Open(temporary);
            if (!written.Text.Equals(text, StringComparison.Ordinal))
                throw new InvalidDataException("Word 回读校验不一致，已放弃写入，请在 Word 中完成该修改");
            File.Move(temporary, full);
        }
        catch
        {
            if (created && File.Exists(temporary)) File.Delete(temporary);
            throw;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _parts.Clear();
    }

    private sealed class Part(string name, byte[] bytes)
    {
        public string Name { get; } = name;
        public byte[] Bytes { get; } = bytes;
    }
}
