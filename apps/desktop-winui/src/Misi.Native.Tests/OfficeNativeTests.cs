using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Misi.Native.Core.OfficeNative;
using Misi.Native.Core.Protocol;
using Xunit;

namespace Misi.Native.Tests;

public class OfficeNativeTests
{
    private sealed class Transport(Func<string, JsonElement, string, HttpContent> respond) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.True(request.Headers.Contains("Cookie"));
            using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var root = doc.RootElement;
            var method = root.GetProperty("method").GetString()!;
            Assert.Equal("/api/" + method, request.RequestUri!.AbsolutePath);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = respond(method, root.GetProperty("payload").GetProperty("args"), root.GetProperty("rpcId").GetString()!)
            };
        }
    }

    private static HttpContent Reply(string id, object value) =>
        JsonContent.Create(new { type = "server-response", rpcId = id, result = new { ok = true, value } });

    private static HttpContent Attachment(string rpcId, string field, byte[] data, object value)
    {
        var metadata = new { type = "server-response", rpcId, result = new { ok = true, value },
            attachments = new[] { new { path = new[] { field }, codec = "bytes", part = "bytes-0" } } };
        return new MultipartFormDataContent("OfficeBoundary")
        {
            { new ByteArrayContent(data), "bytes-0", "blob" },
            { new StringContent(JsonSerializer.Serialize(metadata)), "metadata" }
        };
    }

    [Theory]
    [InlineData("rgba", 4, true)]
    [InlineData("data", 4, false)]
    [InlineData("rgba", 3, false)]
    public async Task PageChecksAttachmentAndPremultiplies(string field, int length, bool valid)
    {
        using var http = new HttpClient(new Transport((method, args, id) =>
        {
            Assert.Equal("officePreview/pagePreview", method);
            Assert.Equal(1, args.GetProperty("request").GetProperty("pixelWidth").GetInt32());
            return Attachment(id, field, new byte[] { 255, 60, 0, 128 }[..length],
                new { documentId = "doc", width = 1, height = 1, rgba = (object?)null });
        }));
        using var rpc = new DshRpcClient(new Uri("http://localhost/"), "test", http);
        Task<byte[]> Read() => rpc.OfficePixelsAsync("doc", new(0, 0, 20, 20, 1, 1), 4, default);
        if (valid) Assert.Equal(new byte[] { 0, 30, 128, 128 }, await Read());
        else await Assert.ThrowsAsync<RemoteError>(Read);
    }

    [Theory]
    [InlineData("v", "g", true)]
    [InlineData("changed", "g", false)]
    [InlineData("v", "changed", false)]
    public async Task ConversionChecksSourceAndProvider(string version, string generation, bool valid)
    {
        var data = "%PDF-1.7"u8.ToArray();
        using var http = new HttpClient(new Transport((method, args, id) =>
        {
            if (method == "officeKit/generation") return Reply(id, generation);
            Assert.Equal("session", args.GetProperty("workspaceFileScopeId").GetString());
            if (method == "workspaceFiles/stat") return Reply(id, new { version, absolutePath = "/a.doc" });
            Assert.Equal("officeKit/render", method);
            Assert.Equal("foreground", args.GetProperty("priority").GetString());
            return Attachment(id, "data", data, new { version = "v", generation = "g", absolutePath = "/a.doc",
                offset = 0, eof = true, bytes = data.Length, data = (object?)null, missingFonts = new[] { "Font" } });
        }));
        using var rpc = new DshRpcClient(new Uri("http://localhost/"), "test", http);
        Task<OfficePdf> Read() => rpc.OfficePdfAsync("session", "a.doc", default);
        if (valid) Assert.Equal(data, (await Read()).Data);
        else await Assert.ThrowsAsync<RemoteError>(Read);
    }

    [Fact]
    public async Task CellNavigationPreservesUnoArgumentCaseAndSlideRequestCarriesPart()
    {
        var status = new { documentId = "doc", rendering = new { maxPagePreviewBytes = 4096 } };
        using var http = new HttpClient(new Transport((method, args, id) =>
        {
            var request = args.GetProperty("request");
            if (method == "officePreview/command")
            {
                Assert.Equal("A1:B2", request.GetProperty("arguments").GetProperty("ToPoint").GetProperty("value").GetString());
                return Reply(id, status);
            }
            Assert.Equal(3, request.GetProperty("part").GetInt32());
            return Attachment(id, "rgba", [0, 0, 0, 0], new { status.documentId, width = 1, height = 1, rgba = (object?)null });
        }));
        using var rpc = new DshRpcClient(new Uri("http://localhost/"), "test", http);
        var view = new OfficeView(rpc, JsonSerializer.SerializeToElement(status), default);
        await view.Command("GoToCell", "A1:B2");
        await rpc.OfficePixelsAsync(view.Id, new(0, 0, 10, 10, 1, 1), view.Limit, default, 3);
    }

    [Fact]
    public async Task PaintRequiresAcknowledgementAndAdvancesPastStaleVersion()
    {
        var status = new { documentId = "doc", nativeView = new { rx = "channel" }, rendering = new { maxPagePreviewBytes = 4096 } };
        var calls = new List<string>();
        using var http = new HttpClient(new Transport((method, args, id) =>
        {
            calls.Add(method);
            if (method == "frameForwarding/viewport")
            {
                Assert.Equal("channel", args.GetProperty("rx").GetString());
                var version = args.GetProperty("viewport").GetProperty("version").GetInt32();
                return version == 1 ? Reply(id, new { applied = false, reason = "stale-viewport", currentVersion = 41 })
                    : Reply(id, new { applied = true, connectionId = 5 });
            }
            Assert.Equal(42, args.GetProperty("request").GetProperty("frame").GetProperty("generation").GetInt32());
            Receiver("channel")!(new("channel", "5", "paint", 1, 42, 0, 10, 10, new byte[400]));
            return Reply(id, new { status.documentId, status.nativeView, width = 10, height = 10 });
        }));
        using var rpc = new DshRpcClient(new Uri("http://localhost/"), "test", http);
        var view = new OfficeView(rpc, JsonSerializer.SerializeToElement(status), default);
        var area = new OfficeRegion(0, 0, 100, 100, 10, 10);
        await Assert.ThrowsAsync<InvalidOperationException>(() => view.Paint(area));
        await view.Paint(area);
        Assert.Equal(new[] { "frameForwarding/viewport", "frameForwarding/viewport", "officePreview/paint" }, calls);
    }

    // Exercise the same callback the pipe obtains after reading metadata, including its disposal guard.
    private static Action<TextureFrame>? Receiver(string rx) => TextureFrames.Receiver(rx);

    private static readonly OfficeRegion Region = new(1, 2, 10, 10, 1, 1);
    private static object Document(string rx, int timeout = 1000) => new
    {
        documentId = "doc", nativeView = new { rx, frameTimeoutMs = timeout },
        rendering = new { maxPagePreviewBytes = 4096 }
    };

    [Fact]
    public async Task PreviewSetsInputViewportThenAcceptsOnlyMatchingEarlyTexture()
    {
        var status = Document("preview");
        var calls = new List<string>();
        using var http = new HttpClient(new Transport((method, args, id) =>
        {
            calls.Add(method);
            if (method == "officePreview/viewport")
            {
                Assert.Equal(2, args.GetProperty("viewport").GetProperty("y").GetInt32());
                return Reply(id, status);
            }
            var receive = Assert.IsType<Action<TextureFrame>>(Receiver("preview"));
            if (method == "frameForwarding/viewport")
            {
                Assert.Equal(1, args.GetProperty("viewport").GetProperty("version").GetInt32());
                return Reply(id, new { applied = true, connectionId = 7 });
            }
            Assert.Equal("officePreview/paint", method);
            var frame = new TextureFrame("preview", "7", "server-id", 1, 1, 0, 1, 1, [1, 2, 3, 255]);
            receive(frame);
            var wrong = frame with { FrameId = 2, Bgra = [0, 0, 0, 0] };
            receive(wrong with { Rx = "old" });
            receive(wrong with { ConnectionId = "6" });
            receive(wrong with { Generation = 0 });
            receive(wrong with { Generation = 2 });
            receive(wrong with { Width = 2 });
            receive(wrong with { Height = 2 });
            receive(wrong with { Bgra = [1, 2, 3] });
            return Reply(id, new { documentId = "doc", nativeView = new { rx = "preview" }, width = 1, height = 1 });
        }));
        using var rpc = new DshRpcClient(new Uri("http://localhost/"), "test", http);
        var view = new OfficeView(rpc, JsonSerializer.SerializeToElement(status), default);
        var preview = await view.Preview(Region);
        Assert.True(preview.Shared);
        Assert.Equal(new byte[] { 1, 2, 3, 255 }, preview.Pixels);
        Assert.Null(Receiver("preview"));
        Assert.Equal(new[] { "officePreview/viewport", "frameForwarding/viewport", "officePreview/paint" }, calls);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("timeout")]
    [InlineData("rejected")]
    [InlineData("closed")]
    public async Task PreviewFallsBackToStaticRegion(string reason)
    {
        object status = reason == "missing"
            ? new { documentId = "doc", rendering = new { maxPagePreviewBytes = 4096 } }
            : Document("fallback", 20);
        OfficeView? view = null;
        using var http = new HttpClient(new Transport((method, args, id) =>
        {
            if (method == "officePreview/viewport") return Reply(id, status);
            if (method == "frameForwarding/viewport")
            {
                Assert.NotEqual("missing", reason);
                return Reply(id, new { applied = reason != "rejected", connectionId = 1 });
            }
            if (method == "officePreview/paint")
            {
                Assert.NotEqual("rejected", reason);
                if (reason == "closed") Assert.True(view!.Interrupt(JsonSerializer.SerializeToElement(new { rx = "fallback" })));
                return Reply(id, new { documentId = "doc", nativeView = new { rx = "fallback", frameTimeoutMs = 20 },
                    width = 1, height = 1 });
            }
            Assert.Equal("officePreview/pagePreview", method);
            Assert.Null(Receiver("fallback"));
            Assert.Equal(1, args.GetProperty("request").GetProperty("x").GetInt32());
            return Attachment(id, "rgba", [10, 20, 30, 255], new { documentId = "doc", width = 1, height = 1, rgba = (object?)null });
        }));
        using var rpc = new DshRpcClient(new Uri("http://localhost/"), "test", http);
        view = new OfficeView(rpc, JsonSerializer.SerializeToElement(status), default);
        var preview = await view.Preview(Region);
        Assert.False(preview.Shared);
        Assert.Equal(new byte[] { 30, 20, 10, 255 }, preview.Pixels);
    }

    [Fact]
    public async Task StreamCoalescesFramesAndDisablesOriginalGenerationBeforeReconnectAndRelease()
    {
        var rx = "original";
        var sequence = new List<string>();
        string? streamId = null;
        using var lifetime = new CancellationTokenSource();
        using var http = new HttpClient(new Transport((method, args, id) =>
        {
            if (method == "frameForwarding/viewport")
            {
                Assert.NotNull(Receiver(rx));
                Assert.Equal(rx, args.GetProperty("rx").GetString());
                Assert.Equal(1, args.GetProperty("viewport").GetProperty("version").GetInt32());
                return Reply(id, new { applied = true, connectionId = 11 });
            }
            if (method == "officePreview/reconnect")
            {
                Assert.Equal("automatic", args.GetProperty("trigger").GetString());
                sequence.Add("reconnect");
                rx = "replacement";
                return Reply(id, new { outcome = "reconnected", status = Document(rx) });
            }
            if (method == "officePreview/release")
            {
                sequence.Add("release");
                return Reply(id, new { });
            }
            Assert.Equal("officePreview/presentation", method);
            var control = args.GetProperty("control");
            Assert.Equal("stream", control.GetProperty("action").GetString());
            Assert.Equal(1, control.GetProperty("generation").GetInt32());
            var stream = control.GetProperty("streamId").GetString()!;
            if (control.GetProperty("enabled").GetBoolean())
            {
                sequence.Add("enable");
                Assert.NotEqual(streamId, stream);
                streamId = stream;
                Receiver(rx)!(new(rx, "11", stream, 1, 1, 1, 1, 1, [1, 0, 0, 255]));
            }
            else
            {
                sequence.Add("disable");
                Assert.Equal(streamId, stream);
                Assert.Null(Receiver(rx));
            }
            return Reply(id, Document(rx));
        }));
        using var rpc = new DshRpcClient(new Uri("http://localhost/"), "test", http);
        var view = new OfficeView(rpc, JsonSerializer.SerializeToElement(Document(rx)), lifetime.Token);
        var first = await view.StartStream(Region);
        var receive = Receiver(rx)!;
        await Task.Run(() =>
        {
            receive(first with { FrameId = 2, Revision = 2 });
            receive(first with { FrameId = 3, Revision = 2 });
            receive(first with { FrameId = 4, Revision = 1 });
            receive(first with { FrameId = 5, RequestId = "old-show", Revision = 2 });
            receive(first with { FrameId = 2, Revision = 2 });
        });
        await using var frames = view.StreamFrames().GetAsyncEnumerator();
        Assert.True(await frames.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(3, frames.Current.FrameId);
        Assert.False(view.Interrupt(JsonSerializer.SerializeToElement(new { rx, connectionId = 11, requestId = "old-show" })));
        var pending = frames.MoveNextAsync().AsTask();
        await view.Reconnect(true);
        Assert.False(await pending.WaitAsync(TimeSpan.FromSeconds(2)));
        receive(first with { FrameId = 6 });
        Assert.Equal("replacement", (await view.StartStream(Region)).Rx);
        lifetime.Cancel();
        await view.Release();
        Assert.Null(Receiver(rx));
        Assert.Equal(new[] { "enable", "disable", "reconnect", "enable", "disable", "release" }, sequence);
    }

    [Fact]
    public async Task MissingFirstFrameDisablesStreamBeforeStaticPlayback()
    {
        var status = Document("silent", 20);
        var enabled = new List<bool>();
        using var http = new HttpClient(new Transport((method, args, id) =>
        {
            if (method == "frameForwarding/viewport") return Reply(id, new { applied = true, connectionId = 5 });
            enabled.Add(args.GetProperty("control").GetProperty("enabled").GetBoolean());
            return Reply(id, status);
        }));
        using var rpc = new DshRpcClient(new Uri("http://localhost/"), "test", http);
        var view = new OfficeView(rpc, JsonSerializer.SerializeToElement(status), default);
        await Assert.ThrowsAsync<TimeoutException>(() => view.StartStream(Region));
        Assert.Null(Receiver("silent"));
        Assert.Equal(new[] { true, false }, enabled);
    }

    [Fact]
    public async Task ClosingDuringPlaybackReleasesDocumentEvenWhenDisableFails()
    {
        using var lifetime = new CancellationTokenSource();
        var status = Document("closing");
        var released = false;
        using var http = new HttpClient(new Transport((method, args, id) =>
        {
            if (method == "frameForwarding/viewport") return Reply(id, new { applied = true, connectionId = 9 });
            if (method == "officePreview/release")
            {
                Assert.Null(Receiver("closing"));
                released = true;
                return Reply(id, new { });
            }
            var control = args.GetProperty("control");
            if (!control.GetProperty("enabled").GetBoolean()) throw new HttpRequestException("Producer gone");
            var stream = control.GetProperty("streamId").GetString()!;
            Receiver("closing")!(new("closing", "9", stream, 1, 1, 0, 1, 1, [0, 0, 0, 255]));
            return Reply(id, status);
        }));
        using var rpc = new DshRpcClient(new Uri("http://localhost/"), "test", http);
        var view = new OfficeView(rpc, JsonSerializer.SerializeToElement(status), lifetime.Token);
        await view.StartStream(Region);
        await using var frames = view.StreamFrames().GetAsyncEnumerator();
        var pending = frames.MoveNextAsync().AsTask();
        Assert.NotNull(Receiver("closing"));
        lifetime.Cancel();
        await Assert.ThrowsAsync<HttpRequestException>(view.Release);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.True(released);
    }
}
