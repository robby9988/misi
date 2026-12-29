using Misi.Native.Core.Protocol;
using Xunit;

namespace Misi.Native.Tests;

public sealed class NativeAlignmentTests
{
    private sealed class ArchiveTransport(string response) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/api/deepseek-chat-import/archive?workspaceId=a%26b", request.RequestUri!.PathAndQuery);
            Assert.Equal("application/octet-stream", request.Content!.Headers.ContentType!.MediaType);
            Assert.Equal(new byte[] { 80, 75 }, await request.Content.ReadAsByteArrayAsync(ct));
            return new HttpResponseMessage { Content = new StringContent(response) };
        }
    }

    private sealed class ImportProgress : IProgress<(int Done, int Total)>
    {
        public (int Done, int Total) Latest { get; private set; }
        public void Report((int Done, int Total) value) => Latest = value;
    }

    [Fact]
    public async Task ImportReadsProgressBeforeAcceptingAnOutcomeForTheSelectedWorkspace()
    {
        const string response = """
            {"type":"progress","done":1,"total":2}
            {"type":"outcome","outcome":{"ok":true,"value":{"workspaceId":"a&b"}}}
            """;
        using var http = new HttpClient(new ArchiveTransport(response));
        using var rpc = new DshRpcClient(new Uri("http://127.0.0.1"), "fixture", http);
        using var archive = new MemoryStream([80, 75]) { Position = 1 };
        var progress = new ImportProgress();
        var outcome = await rpc.ImportArchiveAsync("a&b", archive, 2, progress, default);
        Assert.True(outcome.GetProperty("ok").GetBoolean());
        Assert.Equal((1, 2), progress.Latest);
    }

    [Theory]
    [InlineData("", typeof(EndOfStreamException))]
    [InlineData("{\"type\":\"outcome\",\"outcome\":{\"ok\":true,\"value\":{\"workspaceId\":\"other\"}}}", typeof(InvalidDataException))]
    [InlineData("{\"type\":\"unexpected\",\"outcome\":{\"ok\":false}}", typeof(InvalidDataException))]
    public async Task ImportRejectsIncompleteOrMisdirectedReplies(string response, Type failure)
    {
        using var http = new HttpClient(new ArchiveTransport(response));
        using var rpc = new DshRpcClient(new Uri("http://127.0.0.1"), "fixture", http);
        using var archive = new MemoryStream([80, 75]);
        await Assert.ThrowsAsync(failure, () => rpc.ImportArchiveAsync("a&b", archive, 2, new ImportProgress(), default));
    }
}
