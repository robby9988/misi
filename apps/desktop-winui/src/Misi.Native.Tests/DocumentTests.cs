using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Misi.Native.Core.Documents;
using Misi.Native.Core.Host;
using Misi.Native.Core.Protocol;
using Xunit;

namespace Misi.Native.Tests;

public sealed class DocumentTests : IDisposable
{
    private const string Word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private readonly string _directory = Directory.CreateTempSubdirectory("MisiDocument-").FullName;

    public void Dispose() => Directory.Delete(_directory, true);

    [Theory]
    [InlineData(".docx")]
    [InlineData(".md")]
    [InlineData(".txt")]
    public void CopyPreservesBodyAndRefusesOverwrite(string extension)
    {
        var path = Path.Combine(_directory, "季报" + extension);
        const string body = " 季报 & <计划> \r\r费用\t预算 😀\r";
        DocumentFiles.SaveCopy(path, body);
        Assert.Throws<IOException>(() => DocumentFiles.SaveCopy(path, "替换"));
        Assert.Equal(body, DocumentFiles.Read(path));
        Assert.Single(Directory.GetFiles(_directory));
    }

    [Fact]
    public void AcceptOnlyChangesTheSelectedOccurrence()
    {
        var revision = new DocumentRevision("重复\r重复", 3, 2, "建议");
        Assert.Equal("重复", revision.Original);
        Assert.Equal("重复\r建议", revision.Accept(revision.Draft));
        Assert.Throws<InvalidDataException>(() => revision.Accept("重复\r修改"));
        Assert.Equal("重复\r重复", revision.Draft);
    }

    [Fact]
    public void WordCopyKeepsStylesMediaTablesAndHeaders()
    {
        var source = Path.Combine(_directory, "复杂.docx");
        File.WriteAllBytes(source, ComplexPackage());
        using var document = WordDocument.Open(source);
        Assert.Contains("费用", document.Text);
        var edited = document.Text.Replace("预算 12500 元", "预算 13800 元，含物流");
        var destination = Path.Combine(_directory, "复杂-改.docx");
        document.SaveCopy(destination, edited);

        var before = ReadParts(source);
        var after = ReadParts(destination);
        Assert.Contains("页眉文字", Encoding.UTF8.GetString(after["word/header1.xml"]));
        Assert.Equal(Pixel(), after["word/media/pixel.png"]);
        Assert.Equal(before.Keys.OrderBy(name => name, StringComparer.Ordinal),
            after.Keys.OrderBy(name => name, StringComparer.Ordinal));
        foreach (var name in before.Keys.Where(name => name != "word/document.xml"))
            Assert.Equal(Convert.ToBase64String(before[name]), Convert.ToBase64String(after[name]));

        var body = Encoding.UTF8.GetString(after["word/document.xml"]);
        Assert.Contains("预算 13800 元，含物流", body);
        Assert.Contains("<w:drawing", body, StringComparison.Ordinal);
        Assert.Contains("r:embed=\"rId5\"", body, StringComparison.Ordinal);
        Assert.Contains("<w:tbl>", body, StringComparison.Ordinal);
        Assert.Contains("<w:b", body, StringComparison.Ordinal);
        Assert.Contains("季度总结", body, StringComparison.Ordinal);
        Assert.Equal(edited, DocumentFiles.Read(destination));
    }

    [Fact]
    public void WordCopyKeepsUneditedParagraphRunsAndSplitsNewOnes()
    {
        var source = Path.Combine(_directory, "运行.docx");
        File.WriteAllBytes(source, ComplexPackage());
        using var document = WordDocument.Open(source);
        var destination = Path.Combine(_directory, "运行-改.docx");
        document.SaveCopy(destination, document.Text + "\r新增段落");

        var body = Encoding.UTF8.GetString(ReadParts(destination)["word/document.xml"]);
        Assert.Contains("季度总结", body, StringComparison.Ordinal);
        Assert.Contains("新增段落", body, StringComparison.Ordinal);
        Assert.Contains("<w:b", body, StringComparison.Ordinal);
        Assert.Equal(document.Text + "\r新增段落", DocumentFiles.Read(destination));
    }

    [Fact]
    public void DeletingImageParagraphRefusesInsteadOfDroppingArt()
    {
        var source = Path.Combine(_directory, "图片.docx");
        File.WriteAllBytes(source, ComplexPackage());
        using var document = WordDocument.Open(source);
        var lines = document.Text.Split('\r').ToList();
        var picture = lines.FindIndex(line => line.Length == 0);
        Assert.True(picture > 0);
        lines.RemoveAt(picture);
        var destination = Path.Combine(_directory, "图片-删.docx");
        var error = Assert.Throws<InvalidDataException>(() => document.SaveCopy(destination, string.Join("\r", lines)));
        Assert.Contains("图片", error.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(destination));
    }

    [Fact]
    public void FailedExportLeavesNoPartialFile()
    {
        Assert.Throws<InvalidDataException>(() => DocumentFiles.SaveCopy(Path.Combine(_directory, "a.bin"), "文字"));
        Assert.Throws<InvalidDataException>(() => DocumentFiles.Validate("abc\0"));
        Assert.Throws<InvalidDataException>(() => DocumentFiles.Validate(new string('文', 200001)));
        Assert.Empty(Directory.GetFiles(_directory));
    }

    [Fact]
    public void PdfEmbedsSubsetForChineseSymbolsAndNonBmp()
    {
        var path = Path.Combine(_directory, "a.pdf");
        const string special = "季度计划 12500 元\r通过 ✓ 评级 ★ 环比 → ① 全月 25℃\r围内字符 㐀 与 🈷 标签\r";
        var text = special + string.Join("\r", Enumerable.Range(1, 45).Select(i => $"第 {i} 行 费用对比 {i}"));
        var notice = DocumentFiles.SaveCopy(path, text);
        Assert.True(File.Exists(path));
        Assert.True(new FileInfo(path).Length < 3_000_000, "subset font must stay small");
        var pdf = File.ReadAllBytes(path);
        var latin = Encoding.ASCII.GetString(pdf);
        Assert.Contains("/Type0", latin, StringComparison.Ordinal);
        Assert.Contains("/Identity-H", latin, StringComparison.Ordinal);
        Assert.Contains("/CIDFontType2", latin, StringComparison.Ordinal);
        Assert.Contains("/FontFile2", latin, StringComparison.Ordinal);
        Assert.Contains("/ToUnicode", latin, StringComparison.Ordinal);
        Assert.DoesNotContain("STSong-Light", latin, StringComparison.Ordinal);
        Assert.Contains("/Count 2", latin, StringComparison.Ordinal);
        var lines = latin.Split('\n');
        var xref = Array.IndexOf(lines, "xref");
        Assert.True(xref > 0);
        var objects = int.Parse(lines[xref + 1].Split(' ')[1]) - 1;
        for (var id = 1; id <= objects; id++)
            Assert.StartsWith($"{id} 0 obj", latin[int.Parse(lines[xref + 2 + id][..10])..]);
        Assert.True(notice is null || !notice.Contains("围", StringComparison.Ordinal));
    }

    [Fact]
    public void PdfReportsCharactersNoEmbeddableFontCovers()
    {
        var path = Path.Combine(_directory, "emoji.pdf");
        var unsupported = char.ConvertFromUtf32(0x10FFFF);
        var notice = DocumentFiles.SaveCopy(path, $"表情 😀 {unsupported} 结束");
        Assert.True(File.Exists(path));
        Assert.Contains(unsupported, notice, StringComparison.Ordinal);
    }

    [Fact]
    public void OnlyPresentedDocumentsAreCandidates()
    {
        using var page = JsonDocument.Parse("""
            {"records":[{"event":{"type":"assistant/message","data":{"text":"C:/other.docx"}}},
                        {"event":{"type":"deliverables/presented","data":{"files":[{"path":"a.md"},{"path":"b.DOCX"},{"path":"c.exe"}]}}}]}
            """);
        Assert.Equal(new[] { "b.DOCX", "a.md" }, DocumentFiles.Presented(page.RootElement));
    }

    [Fact]
    public void WritesSamplesForExternalRenderVerification()
    {
        var target = Environment.GetEnvironmentVariable("MISI_DOCUMENT_SAMPLE_DIR");
        if (target is null) return;
        Directory.CreateDirectory(target);
        var pdfPath = Path.Combine(target, "特殊字符.pdf");
        if (File.Exists(pdfPath)) File.Delete(pdfPath);
        DocumentFiles.SaveCopy(
            pdfPath,
            "季度报告 2026\r预算 12500 元，环比 → 增长 12%，评级 ★★（通过 ✓）\r" +
            "中文标点：「一季度」——费用、物流、人员。全角｜半角 25℃ ①②③ Ⅷ ♛ ⇧\r" +
            "扩展字符 㐀 㙆 与 🈷 🈁 标签；非 BMP 组合 😀😀😀 连续表情。\r" +
            "费用明细\r项目\t金额\t状态\r物流\t3200\t待验证\r人员\t9300\t通过");
        var source = Path.Combine(target, "复杂.docx");
        if (!File.Exists(source)) File.WriteAllBytes(source, ComplexPackage());
        var real = Environment.GetEnvironmentVariable("MISI_DOCUMENT_REAL_DOCX");
        var useReal = !string.IsNullOrWhiteSpace(real) && File.Exists(real);
        using var document = WordDocument.Open(useReal ? real! : source);
        var edited = document.Text
            .Replace("预算 12500 元", "预算 13800 元，含物流", StringComparison.Ordinal)
            + "\r新增的收尾段落";
        var destination = useReal ? Path.Combine(target, "真实季报-改.docx") : Path.Combine(target, "复杂-改.docx");
        if (File.Exists(destination)) File.Delete(destination);
        document.SaveCopy(destination, edited);
        File.WriteAllText(Path.Combine(target, Path.GetFileNameWithoutExtension(destination) + ".txt"),
            DocumentFiles.Read(destination));
    }

    [Fact]
    public async Task DesktopHostReadsDocumentInIsolatedSession()
    {
        if (Environment.GetEnvironmentVariable("MISI_DOCUMENT_HOST_TEST") != "1") return;
        var root = HostProcessManager.FindRepoRoot();
        var run = Path.Combine(root, ".dsh-report", "phase11", "documents", Guid.NewGuid().ToString("N"));
        var workspace = Directory.CreateDirectory(Path.Combine(run, "workspace")).FullName;
        var path = Path.Combine(workspace, "季报.md");
        DocumentFiles.SaveCopy(path, "# 季报\r费用对比");
        await using var host = new HostProcessManager();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        var connection = await host.StartAsync(new HostLaunchOptions
        {
            RepoRoot = root, HomeDir = Path.Combine(run, "home"), ProfileDir = Path.Combine(run, "profile")
        }, token);
        using var rpc = new DshRpcClient(connection.BaseUri, connection.Secret);
        await using var mux = new RemoteMuxClient(connection.BaseUri, connection.Secret);
        var api = new DshApiClient(rpc, mux);
        var id = await api.CreateSessionAsync(cwd: workspace, ct: token);
        Assert.Empty(DocumentFiles.Presented(await api.GetSessionEventsPageAsync(id, ct: token)));
        Assert.Equal("# 季报\r费用对比", await DocumentFiles.ReadSessionTextAsync(api, id, path, token));
        DocumentFiles.SaveCopy(Path.Combine(run, "季报.pdf"), "季度工作与费用汇总\r预算 12500 元\r二季度计划");
    }

    private byte[] ComplexPackage()
    {
        var directory = Directory.CreateDirectory(Path.Combine(_directory, Guid.NewGuid().ToString("N"))).FullName;
        var path = Path.Combine(directory, "sample.docx");
        using (var stream = File.Create(path))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            void Add(string name, string content)
            {
                using var entry = archive.CreateEntry(name).Open();
                using var writer = new StreamWriter(entry, new UTF8Encoding(false));
                writer.Write(content);
            }
            Add("[Content_Types].xml",
                """
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
                  <Default Extension="xml" ContentType="application/xml"/>
                  <Default Extension="png" ContentType="image/png"/>
                  <Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/>
                  <Override PartName="/word/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml"/>
                  <Override PartName="/word/header1.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.header+xml"/>
                </Types>
                """);
            Add("_rels/.rels",
                """
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/>
                </Relationships>
                """);
            Add("word/_rels/document.xml.rels",
                """
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="rId4" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>
                  <Relationship Id="rId5" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/image" Target="media/pixel.png"/>
                  <Relationship Id="rId6" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/header" Target="header1.xml"/>
                </Relationships>
                """);
            Add("word/styles.xml",
                """
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <w:styles xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
                  <w:style w:type="paragraph" w:styleId="Title"><w:name w:val="Title"/></w:style>
                </w:styles>
                """);
            Add("word/header1.xml",
                """
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <w:hdr xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
                  <w:p><w:r><w:t>页眉文字</w:t></w:r></w:p>
                </w:hdr>
                """);
            using (var image = archive.CreateEntry("word/media/pixel.png").Open()) image.Write(Pixel());
            Add("word/document.xml",
                $"""
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <w:document xmlns:w="{Word}" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships" xmlns:wp="http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing" xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" xmlns:pic="http://schemas.openxmlformats.org/drawingml/2006/picture">
                  <w:body>
                    <w:p><w:pPr><w:pStyle w:val="Title"/></w:pPr><w:r><w:rPr><w:b/></w:rPr><w:t>季度总结</w:t></w:r></w:p>
                    <w:p><w:r><w:t>预算 12500 元</w:t></w:r><w:r><w:rPr><w:i/></w:rPr><w:t>（含税）</w:t></w:r></w:p>
                    <w:p><w:r><w:t>费用</w:t></w:r><w:r><w:drawing><wp:inline><wp:extent cx="9525" cy="9525"/><a:graphic><a:graphicData><pic:pic><pic:blipFill><a:blip r:embed="rId5"/></pic:blipFill></pic:pic></a:graphicData></a:graphic></wp:inline></w:drawing></w:r></w:p>
                    <w:p><w:r><w:drawing><wp:inline><wp:extent cx="9525" cy="9525"/><a:graphic><a:graphicData><pic:pic><pic:blipFill><a:blip r:embed="rId5"/></pic:blipFill></pic:pic></a:graphicData></a:graphic></wp:inline></w:drawing></w:r></w:p>
                    <w:tbl><w:tr><w:tc><w:p><w:r><w:t>项目</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>状态</w:t></w:r></w:p></w:tc></w:tr></w:tbl>
                    <w:p><w:r><w:t>页脚之外</w:t></w:r><w:r><w:br/><w:t>软换行第二行</w:t></w:r></w:p>
                    <w:sectPr><w:headerReference w:type="default" r:id="rId6"/></w:sectPr>
                  </w:body>
                </w:document>

                """);
        }
        return File.ReadAllBytes(path);
    }

    private static Dictionary<string, byte[]> ReadParts(string path)
    {
        var parts = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        using var stream = File.OpenRead(path);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        foreach (var entry in archive.Entries)
        {
            using var content = entry.Open();
            using var buffer = new MemoryStream();
            content.CopyTo(buffer);
            parts[entry.FullName] = buffer.ToArray();
        }
        return parts;
    }

    private static byte[] Pixel() => Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFAAH/q842iQAAAABJRU5ErkJggg==");
}
