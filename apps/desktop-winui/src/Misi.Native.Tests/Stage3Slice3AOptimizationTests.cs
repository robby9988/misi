using System.Collections.ObjectModel;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Misi.Native.Core.Experience;
using Misi.Native.Core.Host;
using Misi.Native.Core.Multimodal;
using Misi.Native.Core.OfficeNative;
using Misi.Native.Core.Protocol;
using Misi.Native.Core.Rendering;
using Misi.Native.Core.Security;
using Misi.Native.Core.SystemIntegration;
using Xunit;

namespace Misi.Native.Tests;

public sealed class Stage3Slice3AOptimizationTests
{
    [Fact]
    public void MuxReceiveBuffer_ShrinksAfterOversizedFrameAndReusesSmallCapacity()
    {
        var buffer = new MuxReceiveBuffer();
        Assert.Equal(MuxReceiveBuffer.InitialCapacity, buffer.Capacity);

        // Simulate a 1 MiB frame (far above the 256 KiB shrink threshold).
        const int oversized = 1024 * 1024;
        var span = buffer.GetMemory(oversized);
        span.Span[..oversized].Fill((byte)'x');
        buffer.Advance(oversized);
        Assert.Equal(oversized, buffer.WrittenCount);
        Assert.True(buffer.Capacity >= oversized);

        // Resetting after an oversized frame releases the LOH backing array.
        buffer.ResetOrShrink();
        Assert.Equal(0, buffer.WrittenCount);
        Assert.Equal(MuxReceiveBuffer.InitialCapacity, buffer.Capacity);

        // Normal frames reuse the existing small buffer without reallocating.
        var small = buffer.GetMemory(1024);
        small.Span[..128].Fill((byte)'a');
        buffer.Advance(128);
        var capBefore = buffer.Capacity;
        buffer.ResetOrShrink();
        Assert.Equal(0, buffer.WrittenCount);
        Assert.Equal(capBefore, buffer.Capacity);
    }

    [Fact]
    public async Task RemoteMuxClient_DispatchesUtf8DirectlyAndBoundsAllStreamsWithBackpressure()
    {
        await using var mux = new RemoteMuxClient(new Uri("http://127.0.0.1:9/"), HostSecret.Generate());

        // Non-session/follow stream uses a bounded Wait channel (capacity configurable for testing).
        var handle = mux.RegisterStreamForTesting("stream-1", "workspace/follow", capacity: 2);
        Assert.Equal(2, handle.Capacity);

        var frame1 = Encoding.UTF8.GetBytes("""{"type":"item","streamId":"stream-1","value":{"seq":1,"text":"你好"}}""");
        var frame2 = Encoding.UTF8.GetBytes("""{"type":"item","streamId":"stream-1","value":{"seq":2,"text":"世界"}}""");
        var frame3 = Encoding.UTF8.GetBytes("""{"type":"item","streamId":"stream-1","value":{"seq":3,"text":"背压"}}""");

        await mux.DispatchServerUtf8Async(frame1, CancellationToken.None);
        await mux.DispatchServerUtf8Async(frame2, CancellationToken.None);

        // Third frame applies backpressure (does not drop or throw) until a consumer reads.
        var blockedPush = mux.DispatchServerUtf8Async(frame3, CancellationToken.None).AsTask();
        await Task.Delay(30);
        Assert.False(blockedPush.IsCompleted);

        var item1 = await handle.Reader.ReadAsync();
        Assert.Equal("你好", item1.Value.GetProperty("text").GetString());

        await blockedPush.WaitAsync(TimeSpan.FromSeconds(2));
        var item2 = await handle.Reader.ReadAsync();
        var item3 = await handle.Reader.ReadAsync();
        Assert.Equal("世界", item2.Value.GetProperty("text").GetString());
        Assert.Equal("背压", item3.Value.GetProperty("text").GetString());

        // Default capacity for non-follow streams is 4096 (bounded, never unbounded).
        var defaultStream = mux.RegisterStreamForTesting("stream-default", "terminal/attach");
        Assert.Equal(MuxStreamHandle.DefaultStreamCapacity, defaultStream.Capacity);

        // session/follow still fails fast on overflow so a slow transcript reopens cleanly from snapshot.
        var followStream = mux.RegisterStreamForTesting("stream-follow", "session/follow", capacity: 1);
        await mux.DispatchServerUtf8Async(
            Encoding.UTF8.GetBytes("""{"type":"item","streamId":"stream-follow","value":{"seq":1}}"""),
            CancellationToken.None);
        await mux.DispatchServerUtf8Async(
            Encoding.UTF8.GetBytes("""{"type":"item","streamId":"stream-follow","value":{"seq":2}}"""),
            CancellationToken.None);
        _ = await followStream.Reader.ReadAsync();
        await Assert.ThrowsAsync<InvalidDataException>(() => followStream.Reader.Completion);
    }

    [Fact]
    public void MisiJsonContext_RoundTripsRpcMuxHostAndPreferencesDtos()
    {
        var authJson = JsonSerializer.Serialize(
            new HostDesktopAuthCommand("desktop-auth", "secret-token"),
            MisiJsonContext.Default.HostDesktopAuthCommand);
        var auth = JsonSerializer.Deserialize(authJson, MisiJsonContext.Default.HostDesktopAuthCommand);
        Assert.Equal("desktop-auth", auth!.Type);
        Assert.Equal("secret-token", auth.Secret);

        var cancelBytes = JsonSerializer.SerializeToUtf8Bytes(
            new MuxCancelFrame("cancel", "s-42"),
            MisiJsonContext.Default.MuxCancelFrame);
        var cancel = JsonSerializer.Deserialize(cancelBytes, MisiJsonContext.Default.MuxCancelFrame);
        Assert.Equal("cancel", cancel!.Type);
        Assert.Equal("s-42", cancel.StreamId);

        var endBytes = JsonSerializer.SerializeToUtf8Bytes(
            new MuxEndFrame("end", "s-99"),
            MisiJsonContext.Default.MuxEndFrame);
        var end = JsonSerializer.Deserialize(endBytes, MisiJsonContext.Default.MuxEndFrame);
        Assert.Equal("end", end!.Type);
        Assert.Equal("s-99", end.StreamId);

        var uiPrefs = new UiPreferences { Language = "en-US", OnboardingCompleted = true, OnboardingVersion = 2 };
        var uiJson = JsonSerializer.Serialize(uiPrefs, MisiIndentedJsonContext.Default.UiPreferences);
        var uiRoundTrip = JsonSerializer.Deserialize(uiJson, MisiIndentedJsonContext.Default.UiPreferences);
        Assert.Equal(uiPrefs, uiRoundTrip);

        var mmPrefs = new MultimodalPreferences
        {
            VoiceToggleAccelerator = "Ctrl+Alt+V",
            SnapAccelerator = "Alt+Shift+A",
            Win32PttEnabled = true,
            Win32PttKey = "right_ctrl",
        };
        var mmJson = JsonSerializer.Serialize(mmPrefs, MisiIndentedJsonContext.Default.MultimodalPreferences);
        var mmRoundTrip = JsonSerializer.Deserialize(mmJson, MisiIndentedJsonContext.Default.MultimodalPreferences);
        Assert.Equal(mmPrefs, mmRoundTrip);

        var trayPrefs = new TrayPreferences(CloseToTray: false, BackgroundNoticeShown: true);
        var trayJson = JsonSerializer.Serialize(trayPrefs, MisiIndentedJsonContext.Default.TrayPreferences);
        var trayRoundTrip = JsonSerializer.Deserialize(trayJson, MisiIndentedJsonContext.Default.TrayPreferences);
        Assert.Equal(trayPrefs, trayRoundTrip);

        // RPC UTF-8 serializer emits exact wire contract without UTF-16 intermediate string.
        var rpcBytes = DshRpcClient.SerializeRpcRequestUtf8("rpc-1", "session/list", new { limit = 10 });
        using var rpcDoc = JsonDocument.Parse(rpcBytes);
        Assert.Equal("client-request", rpcDoc.RootElement.GetProperty("type").GetString());
        Assert.Equal("rpc-1", rpcDoc.RootElement.GetProperty("rpcId").GetString());
        Assert.Equal("session/list", rpcDoc.RootElement.GetProperty("method").GetString());
        Assert.Equal(10, rpcDoc.RootElement.GetProperty("payload").GetProperty("args").GetProperty("limit").GetInt32());
    }

    [Fact]
    public async Task BoundedResponseBuffer_StreamsZeroCopyAndEnforcesByteLimit()
    {
        var payload = new byte[128 * 1024];
        for (var i = 0; i < payload.Length; i++) payload[i] = (byte)(i % 251);

        // Chunked stream without Content-Length succeeds within limit and returns exact slice.
        using (var content = new StreamContent(new MemoryStream(payload)))
        {
            var mem = await DshRpcClient.ReadBoundedResponseBufferAsync(content, payload.Length, CancellationToken.None);
            Assert.Equal(payload.Length, mem.Length);
            Assert.True(mem.Span.SequenceEqual(payload));

            using var readStream = DshRpcClient.OpenReadOnlyMemoryStream(mem);
            var copy = new byte[payload.Length];
            await readStream.ReadExactlyAsync(copy);
            Assert.Equal(payload, copy);
        }

        // Stream exceeding limit without Content-Length throws InvalidDataException before allocating unbounded memory.
        using (var oversizedStream = new StreamContent(new MemoryStream(payload)))
        {
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                DshRpcClient.ReadBoundedResponseBufferAsync(oversizedStream, payload.Length - 1, CancellationToken.None));
        }

        // Content with declared Content-Length exceeding limit fails immediately.
        using (var oversizedDeclared = new ByteArrayContent(payload))
        {
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                DshRpcClient.ReadBoundedResponseBufferAsync(oversizedDeclared, payload.Length - 1, CancellationToken.None));
        }
    }

    [Fact]
    public async Task OfficePdfAndWorkspaceMemory_StreamWithoutExtraCopies()
    {
        var pdfBytes = Encoding.ASCII.GetBytes("%PDF-1.7\n" + new string('0', 4096));
        using var http = new HttpClient(new BinaryStreamingHandler(pdfBytes));
        using var rpc = new DshRpcClient(new Uri("http://localhost/"), "fixture", http);

        var pdf = await rpc.OfficePdfAsync("s1", "report.docx", CancellationToken.None);
        Assert.Equal(pdfBytes.Length, pdf.Bytes.Length);
        Assert.True(pdf.Bytes.Span.SequenceEqual(pdfBytes));
        using (var stream = pdf.OpenReadStream())
        {
            var read = new byte[pdfBytes.Length];
            await stream.ReadExactlyAsync(read);
            Assert.Equal(pdfBytes, read);
        }

        var wsMem = await rpc.ReadWorkspaceMemoryAsync("s1", "image.png", CancellationToken.None);
        Assert.Equal(pdfBytes.Length, wsMem.Length);
        Assert.True(wsMem.Span.SequenceEqual(pdfBytes));
    }

    [Fact]
    public void NativeConversationMessage_CachesParsedBlocksAcrossToolCallUpdatesAndCapsToolPreviews()
    {
        var msg = new NativeConversationMessage
        {
            Role = MessageRole.Assistant,
            RawText = "# Title\n\nParagraph text.\n\n```csharp\nConsole.WriteLine(1);\n```",
            ThinkingText = "Reasoning",
            IsStreaming = false,
        };

        var blocks1 = msg.Blocks;
        Assert.Equal(1, msg.MarkdownParseCountForTesting);
        var blocks2 = msg.Blocks;
        Assert.Same(blocks1, blocks2);
        Assert.Equal(1, msg.MarkdownParseCountForTesting);

        // Mutating ToolCalls updates the returned block list WITHOUT re-parsing unchanged Markdown/Thinking.
        msg.ToolCalls.Add(new ToolCallBlock("c1", "shell", "{\"cmd\":\"ls\"}", null, false, false));
        var blocks3 = msg.Blocks;
        Assert.Equal(1, msg.MarkdownParseCountForTesting);
        Assert.Equal(blocks1.Count + 1, blocks3.Count);
        Assert.Same(blocks3, msg.Blocks);

        // Updating a tool result in place still avoids re-parsing unchanged Markdown.
        msg.ToolCalls[0] = msg.ToolCalls[0] with { OutputPreview = "done", IsCompleted = true };
        var blocks4 = msg.Blocks;
        Assert.Equal(1, msg.MarkdownParseCountForTesting);
        Assert.Equal("done", Assert.IsType<ToolCallBlock>(blocks4[^1]).OutputPreview);

        // Changing RawText invalidates and triggers exactly one new Markdown parse.
        msg.RawText = "Updated body";
        var blocks5 = msg.Blocks;
        Assert.Equal(2, msg.MarkdownParseCountForTesting);
        Assert.Contains(blocks5, b => b is ParagraphBlock { Text: "Updated body" });

        // Oversized tool arguments and outputs are capped at ingest.
        var messages = new List<NativeConversationMessage>();
        var hugeArgs = new string('a', TranscriptParser.MaxRetainedToolPreviewChars + 5000);
        var hugeOutput = new string('b', TranscriptParser.MaxRetainedToolPreviewChars + 5000);
        using (var callDoc = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            type = "tool/call",
            data = new { id = "big-1", name = "shell", arguments = hugeArgs },
        })))
        {
            TranscriptParser.ApplySessionEvent(messages, callDoc.RootElement);
        }
        using (var resultDoc = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            type = "tool/result",
            data = new { callId = "big-1", text = hugeOutput },
        })))
        {
            TranscriptParser.ApplySessionEvent(messages, resultDoc.RootElement);
        }

        var capped = Assert.Single(Assert.Single(messages).ToolCalls);
        Assert.True(capped.ArgumentsPreview.Length < hugeArgs.Length);
        Assert.EndsWith("（已截断）", capped.ArgumentsPreview);
        Assert.True(capped.OutputPreview!.Length < hugeOutput.Length);
        Assert.EndsWith("（已截断）", capped.OutputPreview);
    }

    [Fact]
    public void A2UiData_PatchInPlaceAndPathOverlapAvoidUnnecessaryClonesAndStructuralScans()
    {
        var original = JsonNode.Parse("""{"user":{"name":"Alice","age":30},"rows":[{"v":1}],"flag":true}""")!.AsObject();
        var owned = original.DeepClone().AsObject();

        // Leaf update mutates owned model in place without affecting original.
        A2UiData.PatchInPlace(owned, [new JsonObject { ["path"] = "/user/name", ["value"] = "Bob" }]);
        Assert.Equal("Bob", (string?)owned["user"]!["name"]);
        Assert.Equal("Alice", (string?)original["user"]!["name"]);

        // Invalid path leaves owned model untouched and throws InvalidDataException.
        Assert.Throws<InvalidDataException>(() =>
            A2UiData.PatchInPlace(owned, [new JsonObject { ["path"] = "/rows/9/v", ["value"] = 2 }]));
        Assert.Equal("Bob", (string?)owned["user"]!["name"]);

        // Path overlap accurately distinguishes siblings vs ancestor/descendant.
        Assert.True(A2UiData.PathsOverlap("/rows", "/rows/0/v"));
        Assert.True(A2UiData.PathsOverlap("/rows/0/v", "/rows"));
        Assert.True(A2UiData.PathsOverlap("/flag", "/flag"));
        Assert.False(A2UiData.PathsOverlap("/flag", "/flagExtra"));
        Assert.False(A2UiData.PathsOverlap("/user/name", "/rows"));

        // CollectReferencedPaths extracts every referenced path from visibility expressions.
        var expr = JsonNode.Parse("""{"call":"and","args":[{"path":"/flag"},{"call":"gt","args":[{"path":"./age"},18]}]}""")!;
        var paths = A2UiExpressions.CollectReferencedPaths(expr, "/user");
        Assert.NotNull(paths);
        Assert.Contains("/flag", paths!);
        Assert.Contains("/user/age", paths!);
        Assert.DoesNotContain("/user/name", paths!);
    }

    [Fact]
    public void SessionListDiff_ReconcilesInPlaceWithoutClearingUnchangedItems()
    {
        var s1 = new SessionSummaryItem("s1", "First", "C:\\a", 100, false, false);
        var s2 = new SessionSummaryItem("s2", "Second", "C:\\b", 90, false, false);
        var s3 = new SessionSummaryItem("s3", "Third", "C:\\c", 80, false, false);

        var list = new ObservableCollection<SessionSummaryItem>([s1, s2]);
        var changeCount = 0;
        list.CollectionChanged += (_, _) => changeCount++;

        // Identical refresh triggers zero collection notifications.
        Assert.False(SessionListDiff.Reconcile(list, [s1, s2]));
        Assert.Equal(0, changeCount);

        // Reordering and updating one item preserves existing items without a Reset.
        var s2Updated = s2 with { UpdatedAt = 200, Running = true };
        var events = new List<System.Collections.Specialized.NotifyCollectionChangedAction>();
        list.CollectionChanged += (_, e) => events.Add(e.Action);
        Assert.True(SessionListDiff.Reconcile(list, [s2Updated, s1, s3]));
        Assert.Equal([s2Updated, s1, s3], list.ToArray());
        Assert.DoesNotContain(System.Collections.Specialized.NotifyCollectionChangedAction.Reset, events);
    }

    [Fact]
    public void TextureReader_FastRgbaSwapAndPaddedRowCopyAndPooledBufferLifecycle()
    {
        // 3x2 image with padded rowPitch = 16 (rowBytes = 12, 4 bytes padding per row).
        byte[] paddedRgba =
        [
            // Row 0: (R=3,G=2,B=1,A=4), (R=7,G=6,B=5,A=8), (R=11,G=10,B=9,A=12), padding 0xEE*4
            3, 2, 1, 4,   7, 6, 5, 8,   11, 10, 9, 12,   0xEE, 0xEE, 0xEE, 0xEE,
            // Row 1: (R=15,G=14,B=13,A=16), (R=19,G=18,B=17,A=20), (R=23,G=22,B=21,A=255), padding 0xDD*4
            15, 14, 13, 16,  19, 18, 17, 20,  23, 22, 21, 255,  0xDD, 0xDD, 0xDD, 0xDD,
        ];
        byte[] expectedBgra =
        [
            1, 2, 3, 4,   5, 6, 7, 8,   9, 10, 11, 12,
            13, 14, 15, 16,  17, 18, 19, 20,  21, 22, 23, 255,
        ];

        using var pooled = PooledFramePixels.Rent(expectedBgra.Length);
        TextureReader.CopyRowsFromSpan(paddedRgba, rowPitch: 16, width: 3, height: 2, rgba: true, pooled.WritableSpan);
        Assert.Equal(expectedBgra, pooled.Memory.ToArray());

        // Tightly packed BGRA path copies without swapping.
        var bgraOut = new byte[expectedBgra.Length];
        TextureReader.CopyRowsFromSpan(expectedBgra, rowPitch: 12, width: 3, height: 2, rgba: false, bgraOut);
        Assert.Equal(expectedBgra, bgraOut);

        // Tightly packed RGBA path swaps in a single fast pass.
        byte[] tightRgba =
        [
            3, 2, 1, 4,   7, 6, 5, 8,   11, 10, 9, 12,
            15, 14, 13, 16,  19, 18, 17, 20,  23, 22, 21, 255,
        ];
        var swapped = new byte[expectedBgra.Length];
        TextureReader.CopyRowsFromSpan(tightRgba, rowPitch: 12, width: 3, height: 2, rgba: true, swapped);
        Assert.Equal(expectedBgra, swapped);

        // Pooled TextureFrame disposes its underlying ArrayPool lease cleanly.
        var leased = PooledFramePixels.Rent(16);
        var frame = TextureFrame.FromPooled("rx", "1", "req", 1, 1, 1, 2, 2, leased);
        Assert.Equal(16, frame.Pixels.Length);
        frame.Dispose();
        Assert.Equal(0, frame.Pixels.Length);
    }

    [Fact]
    public void WebViewLifecycleGuard_ClosesOrphanedInstanceOnRaceCancelOrFailure()
    {
        var closed = new List<string>();
        var guard = new WebViewLifecycleGuard<string>(closed.Add);

        var first = "webview-1";
        var second = "webview-2";
        guard.Begin(first);

        // User closes or starts a second browser while first is awaiting EnsureCoreWebView2Async.
        guard.Begin(second);
        Assert.Contains(first, closed);

        // When first resumes from await, EnsureCurrentOrClose returns false and closes first again so any late CoreWebView2 is torn down.
        Assert.False(guard.EnsureCurrentOrClose(first));
        Assert.Equal(2, closed.Count(x => x == first));

        // Cancellation closes the current instance and clears active ownership.
        Assert.False(guard.EnsureCurrentOrClose(second, cancelled: true));
        Assert.Null(guard.Active);
        Assert.Contains(second, closed);

        // Exception during initialization closes the instance via Fail().
        var third = "webview-3";
        guard.Begin(third);
        guard.Fail(third);
        Assert.Null(guard.Active);
        Assert.Contains(third, closed);
    }

    private sealed class BinaryStreamingHandler(byte[] payload) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await using var bodyStream = await request.Content!.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(bodyStream, cancellationToken: ct);
            var root = doc.RootElement;
            var rpcId = root.GetProperty("rpcId").GetString()!;
            var method = root.GetProperty("method").GetString()!;

            if (method == "workspaceFiles/stat")
            {
                return JsonReply(rpcId, new { version = "v1", absolutePath = "C:/work/file" });
            }
            if (method == "officeKit/generation")
            {
                return JsonReply(rpcId, "gen-1");
            }

            var value = new
            {
                version = "v1",
                generation = "gen-1",
                absolutePath = "C:/work/file",
                offset = 0,
                eof = true,
                bytes = payload.Length,
                data = (object?)null,
                missingFonts = Array.Empty<string>(),
            };
            var metadata = new
            {
                type = "server-response",
                rpcId,
                result = new { ok = true, value },
                attachments = new[] { new { codec = "bytes", part = "bytes-0", path = new[] { "data" } } },
            };
            var content = new MultipartFormDataContent("StreamBoundary")
            {
                { new ByteArrayContent(payload), "bytes-0", "blob" },
                { new StringContent(JsonSerializer.Serialize(metadata)), "metadata" },
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }

        private static HttpResponseMessage JsonReply(string rpcId, object value)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new
            {
                type = "server-response",
                rpcId,
                result = new { ok = true, value },
            });
            var content = new ByteArrayContent(bytes);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }
    }
}
