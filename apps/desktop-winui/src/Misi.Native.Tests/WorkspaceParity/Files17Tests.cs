using System.IO.Compression;
using System.Net;
using System.Text.Json;
using Misi.Native.Core.Protocol;
using Misi.Native.Core.WorkspaceParity;
using Xunit;

namespace Misi.Native.Tests;

public sealed class Files17Tests
{
    [Theory]
    [InlineData("ok")]
    [InlineData("changed")]
    [InlineData("wrong-part")]
    [InlineData("denied")]
    public async Task PreviewUsesScopedBytesAndRechecksVersion(string scenario)
    {
        using var http = new HttpClient(new FilesHandler(scenario));
        using var rpc = new DshRpcClient(new Uri("http://localhost/"), "fixture", http);
        Task<byte[]> Read() => rpc.ReadWorkspaceBytesAsync("task", "图/1.png", default);
        if (scenario == "ok") Assert.Equal(new byte[] { 0, 255, 13, 10 }, await Read());
        else
        {
            var error = await Assert.ThrowsAsync<RemoteError>(Read);
            Assert.Equal(scenario == "wrong-part" ? "gateway/protocol" : "workspace-file/" + scenario, error.Code);
        }
    }

    private sealed class FilesHandler(string scenario) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var root = doc.RootElement;
            var rpcId = root.GetProperty("rpcId").GetString();
            var args = root.GetProperty("payload").GetProperty("args");
            Assert.Equal("task", args.GetProperty("workspaceFileScopeId").GetString());
            Assert.Equal("图/1.png", args.GetProperty("path").GetString());
            Assert.True(request.Headers.Contains("Cookie"));
            var absolutePath = "C:/work/图/1.png";
            if (root.GetProperty("method").GetString() == "workspaceFiles/stat")
            {
                var stat = new { absolutePath, version = scenario == "changed" ? "v2" : "v1" };
                return new(HttpStatusCode.OK) { Content = System.Net.Http.Json.JsonContent.Create(new { rpcId, result = new { ok = true, value = stat } }) };
            }
            Assert.Equal("/api/workspaceFiles/readBytes", request.RequestUri!.AbsolutePath);
            Assert.Equal("{}", args.GetProperty("options").GetRawText());
            if (scenario == "denied")
            {
                var error = new { code = "workspace-file/denied", message = "denied" };
                return new(HttpStatusCode.OK) { Content = System.Net.Http.Json.JsonContent.Create(new { rpcId, result = new { ok = false, error } }) };
            }
            var value = new { absolutePath, version = "v1", bytes = 4, offset = 0, eof = true, data = (string?)null };
            var attachments = new[] { new { codec = "bytes", part = "bytes-0", path = new[] { scenario == "wrong-part" ? "other" : "data" } } };
            var metadata = new { type = "server-response", rpcId, result = new { ok = true, value }, attachments };
            var content = new MultipartFormDataContent
            {
                { new ByteArrayContent([0, 255, 13, 10]), "bytes-0", "blob" },
                { new StringContent(JsonSerializer.Serialize(metadata)), "metadata" }
            };
            return new(HttpStatusCode.OK) { Content = content };
        }
    }

    [Theory]
    [InlineData(".docx", "word/document.xml", "<doc><p><t>段落</t></p></doc>", "段落")]
    [InlineData(".pptx", "ppt/slides/slide1.xml", "<s><p><t>标题</t></p></s>", "标题")]
    [InlineData(".xlsx", "xl/worksheets/sheet1.xml", "<s><row><c r='A1' t='s'><v>0</v></c></row></s>", "A1  共享")]
    public void ExtractsOfficeContent(string extension, string path, string xml, string expected)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        {
            using (var writer = new StreamWriter(zip.CreateEntry(path).Open())) writer.Write(xml);
            using var shared = new StreamWriter(zip.CreateEntry("xl/sharedStrings.xml").Open());
            shared.Write("<sst><si><t>共享</t></si></sst>");
        }
        Assert.Contains(expected, OfficePreview.Read(buffer.ToArray(), extension, default));
    }
}
