using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Misi.Native.Core.FileNative;
using Misi.Native.Core.Host;
using Misi.Native.Core.Protocol;
using Xunit;

namespace Misi.Native.Tests;

public sealed class FileNativeTests
{
    private sealed class Transport(Func<HttpRequestMessage, Task<object>> inspect) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.True(request.Headers.Contains("Cookie"));
            var reply = await inspect(request);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(reply) };
        }
    }

    private static object Success(object value) => new { result = new { ok = true, value } };

    private static async Task<JsonElement> Args(HttpRequestMessage message)
    {
        var root = await message.Content!.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("/api/" + root.GetProperty("method").GetString(), message.RequestUri!.AbsolutePath);
        return root.GetProperty("payload").GetProperty("args");
    }

    [Theory]
    [InlineData(3, true, true)]
    [InlineData(524289, true, true)]
    [InlineData(3, false, false)]
    [InlineData(3, true, false)]
    public async Task PromptUsesOnlyVerifiedSessionReceipts(int length, bool validBytes, bool accepted)
    {
        var path = Path.GetTempFileName();
        var data = new byte[length];
        data[^1] = 255;
        var calls = 0;
        try
        {
            await File.WriteAllBytesAsync(path, data);
            using var http = new HttpClient(new Transport(async message =>
            {
                calls++;
                if (calls == 1)
                {
                    var value = new
                    {
                        receiptId = "receipt",
                        file = new { name = "stored", attachmentId = "durable", bytes = validBytes ? length : length + 1 },
                    };
                    if (length > 524288)
                    {
                        Assert.Equal("/api/session/uploadFileBinary", message.RequestUri!.AbsolutePath);
                        Assert.Contains("sessionId=agent", message.RequestUri.Query);
                        Assert.Equal(data, await message.Content!.ReadAsByteArrayAsync());
                        return new { ok = true, value };
                    }
                    Assert.Equal("/api/fileUploads/upload", message.RequestUri!.AbsolutePath);
                    var upload = await Args(message);
                    Assert.Equal("agent", upload.GetProperty("agentId").GetString());
                    var file = upload.GetProperty("request");
                    Assert.Equal(Path.GetFileName(path), file.GetProperty("name").GetString());
                    Assert.Equal(data, file.GetProperty("data").GetBytesFromBase64());
                    return Success(value);
                }
                Assert.Equal("/api/session/prompt", message.RequestUri!.AbsolutePath);
                var prompt = (await Args(message)).GetProperty("request");
                Assert.Equal("agent", prompt.GetProperty("sessionId").GetString());
                Assert.Equal("submission", prompt.GetProperty("requestId").GetString());
                var content = prompt.GetProperty("content");
                Assert.Equal("hello", content[0].GetProperty("text").GetString());
                Assert.Equal("file", content[1].GetProperty("type").GetString());
                Assert.Equal("receipt", content[1].GetProperty("receiptId").GetString());
                return Success(new { accepted });
            }));
            using var rpc = new DshRpcClient(new Uri("http://localhost/"), HostSecret.Generate(), http);
            Task Send() => rpc.SendFilePromptAsync("agent", "submission", "hello", [path], default);
            if (accepted) await Send();
            else await Assert.ThrowsAsync<InvalidDataException>(Send);
            Assert.Equal(validBytes ? 2 : 1, calls);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task FolderCreationReadsBackTheReturnedPath()
    {
        var calls = 0;
        using var http = new HttpClient(new Transport(async message =>
        {
            var args = await Args(message);
            if (++calls == 1)
            {
                Assert.Equal("/api/directoryPicker/createDirectory", message.RequestUri!.AbsolutePath);
                Assert.Equal("/home", args.GetProperty("path").GetString());
                Assert.Equal("docs", args.GetProperty("name").GetString());
                return Success("/home/docs");
            }
            Assert.Equal("/api/directoryPicker/list", message.RequestUri!.AbsolutePath);
            Assert.Equal("/home/docs", args.GetProperty("path").GetString());
            return Success(new { path = "/home/docs", home = "/home", crumbs = Array.Empty<object>(), entries = Array.Empty<object>() });
        }));
        using var rpc = new DshRpcClient(new Uri("http://localhost/"), HostSecret.Generate(), http);
        var client = new FileNativeClient(rpc);
        await Assert.ThrowsAsync<ArgumentException>(() => client.CreateAsync("/home", "../docs", default));
        Assert.Equal("/home/docs", (await client.CreateAsync("/home", "docs", default)).Path);
        Assert.Equal(2, calls);
    }
}
