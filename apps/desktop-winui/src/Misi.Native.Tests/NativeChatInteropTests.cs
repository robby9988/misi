using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Misi.Native.Core.Kernel;
using Misi.Native.Core.Rendering;
using Xunit;
using Xunit.Abstractions;

namespace Misi.Native.Tests;

public sealed class NativeChatInteropTests : IDisposable
{
    private readonly ITestOutputHelper output;
    private readonly DshKernelClient client;
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("misi-对话-");
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
    private readonly NativeChatRequest request;

    public NativeChatInteropTests(ITestOutputHelper output)
    {
        this.output = output;
        Assert.True(DshKernelClient.TryCreate(out var kernel));
        Assert.True(kernel.SupportsNativeChat);
        client = kernel;
        listener.Start();
        request = new(Path.Combine(root.FullName, "session"), "test", $"http://{listener.LocalEndpoint}",
            "mock", "test", "第一问", Cwd: root.FullName, Compression: "zstd");
    }

    public void Dispose()
    {
        deadline.Cancel();
        listener.Stop();
        deadline.Dispose();
        root.Delete(recursive: true);
    }

    private LocalSessionSnapshot ReadLog() => client.ReadLocalSessionTailIndexed(
        Path.Combine(request.SessionDir, "session.v4.jsonl.zstd"), Path.Combine(root.FullName, "cache"));

    [NativeKernelFact]
    public async Task TwoTurnsReplaySignedThinkingAndMatchIndexedV4Log()
    {
        List<NativeConversationMessage> messages = [];
        List<NativeChatFrame> commits = [];
        foreach (var input in new[] { request.Input, "第二问" })
        {
            var server = ServeAsync();
            await using var turn = client.StartNativeChatTurn(request with { Input = input });
            var frames = await DrainAsync(turn, messages).WaitAsync(deadline.Token);
            var body = await server;
            Assert.Equal(new[] { "event-committed", "event-committed", "event-committed", "stream-start",
                "reasoning-delta", "text-delta", "text-delta", "event-committed", "event-committed",
                "event-committed", "turn-end" }, frames.Select(f => f.Type));
            Assert.Equal("思考", frames[4].Text);
            Assert.Equal("中文🌏", frames[5].Text + frames[6].Text);
            Assert.Equal("completed", frames[^1].Reason?.Kind);
            commits.AddRange(frames.Where(f => f.Type == "event-committed"));
            Assert.Equal(input, messages[^2].RawText);
            Assert.Equal(MessageRole.Assistant, messages[^1].Role);
            Assert.Equal("思考", messages[^1].ThinkingText);
            Assert.Equal("中文🌏", messages[^1].RawText);
            Assert.False(messages[^1].IsStreaming);
            var history = body.GetProperty("messages");
            Assert.Equal(request.Input, history[0].GetProperty("content")[0].GetProperty("text").GetString());
            if (input == request.Input)
            {
                Assert.Equal(1, history.GetArrayLength());
                continue;
            }
            Assert.Equal(3, history.GetArrayLength());
            Assert.Equal("assistant", history[1].GetProperty("role").GetString());
            var content = history[1].GetProperty("content");
            Assert.Equal("思考", content[0].GetProperty("thinking").GetString());
            Assert.Equal("sig", content[0].GetProperty("signature").GetString());
            Assert.Equal("中文🌏", content[1].GetProperty("text").GetString());
            Assert.Equal(input, history[2].GetProperty("content")[0].GetProperty("text").GetString());
        }
        Assert.Equal(4, messages.Count);
        var log = ReadLog();
        Assert.Equal(4, log.Header.Version);
        Assert.False(log.TornTailTruncated);
        Assert.Equal(commits.Count, log.EventCount);
        Assert.Equal(commits.Count, log.Events.Length);
        for (int i = 0; i < commits.Count; i++)
        {
            var persisted = log.Events[i];
            Assert.Equal((ulong)i, commits[i].Seq);
            Assert.Equal(i, persisted.Fields!["seq"].GetInt32());
            var envelope = commits[i].Event!.Value;
            Assert.Equal(envelope.GetProperty("type").GetString(), persisted.Type);
            Assert.Equal(envelope.GetProperty("data").GetRawText(), persisted.Data.GetRawText());
            if (persisted.Type == "assistant/message")
                Assert.Equal(5, persisted.Data.GetProperty("usage").GetProperty("outputTokens").GetInt32());
        }
        output.WriteLine($"V4 Zstd: {log.EventCount} events, {messages.Count} messages, signed history replayed");
    }

    [NativeKernelFact]
    public async Task CancellationDrainsAbortedTurnDisconnectsAndAllowsResume()
    {
        var server = ServeAsync(stall: true);
        using var cts = new CancellationTokenSource();
        var elapsed = new Stopwatch();
        using (var turn = client.StartNativeChatTurn(request))
        {
            List<NativeChatFrame> frames = [];
            async Task Consume()
            {
                await foreach (var frame in turn.StreamAsync(cts.Token))
                {
                    frames.Add(frame);
                    if (frame.Type == "text-delta")
                    {
                        elapsed.Start();
                        cts.Cancel();
                    }
                }
            }
            await Consume().WaitAsync(deadline.Token);
            elapsed.Stop();
            Assert.True(cts.IsCancellationRequested);
            Assert.Equal("turn-end", frames[^1].Type);
            Assert.Equal("aborted", frames[^1].Reason?.Kind);
            Assert.Equal("turn/end", frames[^2].Event!.Value.GetProperty("type").GetString());
        }
        await server;
        output.WriteLine($"Cancel through drain: {elapsed.Elapsed.TotalMilliseconds:F2} ms, peer disconnected");
        Assert.True(elapsed.ElapsedMilliseconds < 1000);
        var resumed = ServeAsync();
        using (var turn = client.StartNativeChatTurn(request with { Input = "继续", Compression = null }))
        {
            var frames = await DrainAsync(turn, []).WaitAsync(deadline.Token);
            Assert.Equal("completed", frames[^1].Reason?.Kind);
        }
        await resumed;
        Assert.Equal(new[] { "aborted", "completed" }, ReadLog().Events.Where(e => e.Type == "turn/end")
            .Select(e => e.Data.GetProperty("reason").GetProperty("kind").GetString()));
    }

    [NativeKernelFact]
    public async Task HttpErrorsRetainClassificationAndRetryDelay()
    {
        foreach (var (status, code) in new[] { (429, "RATE_LIMIT"), (401, "AUTH") })
        {
            var server = ServeAsync(status);
            using var turn = client.StartNativeChatTurn(request);
            List<NativeConversationMessage> messages = [];
            var frames = await DrainAsync(turn, messages).WaitAsync(deadline.Token);
            await server;
            var error = Assert.Single(frames, f => f.Type == "error");
            Assert.Equal(code, error.Code);
            Assert.Equal(status, error.Status);
            if (status == 429) Assert.Equal(1500d, error.ProviderRetryAfterMs);
            Assert.Equal("turn-end", frames[^1].Type);
            Assert.Equal("error", frames[^1].Reason?.Kind);
            Assert.Equal(2, messages.Count);
            Assert.Equal(MessageRole.User, messages[0].Role);
            Assert.Equal(MessageRole.System, messages[^1].Role);
            Assert.Equal(error.Message, messages[^1].RawText);
            output.WriteLine($"HTTP {status}: {error.Code}, retry after {error.ProviderRetryAfterMs} ms");
        }
    }

    [NativeKernelFact]
    public async Task ConcurrentCancelPollAndRepeatedDisposePreserveQueries()
    {
        Assert.Throws<InvalidDataException>(() => client.StartNativeChatTurn(request with { MaxTokens = 0 }));
        for (int i = 0; i < 8; i++)
        {
            var server = ServeAsync(stall: true);
            using var turn = client.StartNativeChatTurn(request);
            Assert.Throws<InvalidDataException>(() => turn.PollBatch(0));
            while (true)
            {
                deadline.Token.ThrowIfCancellationRequested();
                var batch = turn.PollBatch(1);
                if (batch.Frames.Any(f => f.Type == "text-delta")) break;
                Assert.False(batch.Done);
            }
            var poll = Task.Run(() =>
            {
                try { turn.PollBatch(); }
                catch (ObjectDisposedException) { /* Dispose won before the poll acquired its reference. */ }
            });
            await Task.WhenAll(poll, Task.Run(turn.Cancel), Task.Run(turn.Dispose), Task.Run(turn.Dispose))
                .WaitAsync(deadline.Token);
            turn.Cancel();
            await server;
            Assert.Throws<ObjectDisposedException>(() => turn.PollBatch());
            Assert.True(client.CanEvictTerminalPrefix("\u001b[32m"u8));
            Assert.Equal(i + 1, ReadLog().Events.Count(e => e.Type == "turn/end"));
        }
    }

    private static async Task<List<NativeChatFrame>> DrainAsync(DshKernelChatTurn turn,
        List<NativeConversationMessage> messages)
    {
        List<NativeChatFrame> frames = [];
        await foreach (var frame in turn.StreamAsync())
        {
            frames.Add(frame);
            NativeChatTranscriptBridge.Apply(messages, frame);
            if (frame.Type == "text-delta")
            {
                Assert.True(messages[^1].IsStreaming);
                Assert.EndsWith(frame.Text, messages[^1].RawText);
            }
        }
        return frames;
    }

    [NativeKernelFact]
    public async Task TwoStepsRenderReadOnlyToolsAndMatchIndexedV4Log()
    {
        var workspace = root.CreateSubdirectory("ws");
        await File.WriteAllTextAsync(Path.Combine(workspace.FullName, "sample.txt"), "needle");
        await File.WriteAllTextAsync(Path.Combine(root.FullName, "outside.txt"), "private");
        var options = request with
        {
            Cwd = workspace.FullName, EnableReadOnlyTools = true, MaxSteps = 4,
            SystemPrompt = "You inspect local files."
        };
        Assert.Equal(nameof(NativeChatRequest), options.ToString());
        var first = ServeAsync(tools: true);
        await using var turn = client.StartNativeChatTurn(options);
        List<NativeConversationMessage> messages = [];
        var drain = DrainAsync(turn, messages);
        Assert.Equal(options.SystemPrompt, (await first).GetProperty("system").GetString());
        var second = await ServeAsync();
        Assert.Equal(options.SystemPrompt, second.GetProperty("system").GetString());
        var results = second.GetProperty("messages")[2].GetProperty("content");
        Assert.Equal(4, results.GetArrayLength());
        for (int i = 0; i < 4; i++)
        {
            Assert.Equal("tool_result", results[i].GetProperty("type").GetString());
            Assert.Equal($"call-{i}", results[i].GetProperty("tool_use_id").GetString());
        }
        Assert.True(results[3].GetProperty("is_error").GetBoolean());
        Assert.DoesNotContain("private", results.GetRawText());
        var frames = await drain.WaitAsync(deadline.Token);
        Assert.Equal("completed", frames[^1].Reason?.Kind);
        Assert.Equal(3, messages.Count);
        Assert.Equal(request.Input, messages[0].RawText);
        Assert.Equal("中文🌏", messages[^1].RawText);
        Assert.All(messages, message => Assert.False(message.IsStreaming));
        var calls = messages[1].ToolCalls;
        Assert.Equal(new[] { "list_dir", "grep", "read", "read" }, calls.Select(c => c.ToolName));
        Assert.All(calls, call =>
        {
            Assert.True(call.IsCompleted);
            Assert.NotEmpty(call.ArgumentsPreview);
            Assert.False(string.IsNullOrEmpty(call.OutputPreview));
        });
        Assert.Equal(new[] { false, false, false, true }, calls.Select(c => c.IsError));
        Assert.Contains("sample.txt", calls[0].OutputPreview);
        Assert.Contains("needle", calls[1].ArgumentsPreview);
        Assert.Contains("sample.txt", calls[2].ArgumentsPreview);
        Assert.Contains("../outside.txt", calls[3].ArgumentsPreview);
        Assert.Contains("needle", calls[1].OutputPreview);
        Assert.Contains("needle", calls[2].OutputPreview);
        var commits = frames.Where(f => f.Type == "event-committed").ToArray();
        var log = ReadLog();
        Assert.Equal(commits.Length, log.EventCount);
        Assert.Equal(commits.Length, log.Events.Length);
        Assert.Equal(4, log.Header.Version);
        var preview = WarmSessionPreview.BuildPreviewMessages(log);
        Assert.Equal(calls, preview[1].ToolCalls);
        Assert.Equal(messages[^1].RawText, preview[^1].RawText);
        Assert.False(log.TornTailTruncated);
        foreach (var type in new[] { "step/start", "step/end", "assistant/message", "tool/call", "tool/result" })
            Assert.Equal(type.StartsWith("tool/") ? 4 : 2, log.Events.Count(e => e.Type == type));
        for (int i = 0; i < commits.Length; i++)
        {
            var envelope = commits[i].Event!.Value;
            Assert.Equal(commits[i].Seq, log.Events[i].Fields!["seq"].GetUInt64());
            Assert.Equal(envelope.GetProperty("type").GetString(), log.Events[i].Type);
            Assert.Equal(envelope.GetProperty("data").GetRawText(), log.Events[i].Data.GetRawText());
        }
        output.WriteLine($"2 steps, 4 tool results (1 denied), {log.EventCount} V4 Zstd events, {messages.Count} messages");
    }

    private static IEnumerable<string> ToolEvents()
    {
        (string name, object args)[] calls =
        [
            ("list_dir", new { path = "." }),
            ("grep", new { pattern = "needle", path = "." }),
            ("read", new { file_path = "sample.txt" }),
            ("read", new { file_path = "../outside.txt" })
        ];
        for (int index = 0; index < calls.Length; index++)
        {
            var (name, args) = calls[index];
            var content_block = new { type = "tool_use", name, id = $"call-{index}", input = new { } };
            var delta = new { type = "input_json_delta", partial_json = JsonSerializer.Serialize(args) };
            yield return JsonSerializer.Serialize(new { type = "content_block_start", index, content_block });
            yield return JsonSerializer.Serialize(new { type = "content_block_delta", index, delta });
            yield return JsonSerializer.Serialize(new { type = "content_block_stop", index });
        }
        yield return """{"type":"message_delta","delta":{"stop_reason":"tool_use"},"usage":{"output_tokens":5}}""";
        yield return """{"type":"message_stop"}""";
    }

    private async Task<JsonElement> ServeAsync(int status = 200, bool stall = false, bool tools = false)
    {
        var ct = deadline.Token;
        using var socket = await listener.AcceptTcpClientAsync(ct);
        using var stream = socket.GetStream();
        // Latin-1 preserves the byte count of the UTF-8 body buffered by the header reader.
        using var reader = new StreamReader(stream, Encoding.Latin1, detectEncodingFromByteOrderMarks: false);
        Assert.StartsWith("POST /v1/messages ", await reader.ReadLineAsync(ct));
        int length = 0;
        while (await reader.ReadLineAsync(ct) is { Length: > 0 } line)
        {
            if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                length = int.Parse(line["Content-Length:".Length..]);
        }
        Assert.InRange(length, 1, 1024 * 1024);
        var body = new char[length];
        Assert.Equal(length, await reader.ReadBlockAsync(body.AsMemory(), ct));
        var json = JsonSerializer.Deserialize<JsonElement>(Encoding.Latin1.GetBytes(body));
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status} response\r\n" +
            "Content-Type: text/event-stream\r\nConnection: close\r\nRetry-After: 1.5\r\n\r\n"), ct);
        if (status != 200) return json;

        string[] events =
        [
            """{"type":"message_start","message":{"usage":{"input_tokens":4,"output_tokens":0}}}""",
            """{"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":""}}""",
            """{"type":"content_block_delta","index":0,"delta":{"type":"thinking_delta","thinking":"思考"}}""",
            """{"type":"content_block_delta","index":0,"delta":{"type":"signature_delta","signature":"sig"}}""",
            """{"type":"content_block_stop","index":0}""",
            """{"type":"content_block_start","index":1,"content_block":{"type":"text","text":""}}""",
            """{"type":"content_block_delta","index":1,"delta":{"type":"text_delta","text":"中"}}""",
            """{"type":"content_block_delta","index":1,"delta":{"type":"text_delta","text":"文🌏"}}""",
            """{"type":"content_block_stop","index":1}""",
            """{"type":"message_delta","delta":{"stop_reason":"end_turn"},"usage":{"output_tokens":5}}""",
            """{"type":"message_stop"}"""
        ];
        if (tools) events = [events[0], .. ToolEvents()];
        foreach (var item in events)
        {
            var bytes = Encoding.UTF8.GetBytes($"data: {item}\n\n");
            int split = Array.FindIndex(bytes, b => b >= 128) + 1;
            if (split > 0) await stream.WriteAsync(bytes.AsMemory(0, split), ct);
            await stream.WriteAsync(bytes.AsMemory(split), ct);
            if (stall && item.Contains("text_delta", StringComparison.Ordinal))
            {
                try { Assert.Equal(0, await stream.ReadAsync(new byte[1], ct)); }
                catch (IOException ex) when (ex.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionReset })
                {
                    // WinHTTP can reset the connection instead of sending FIN.
                }
                break;
            }
        }
        return json;
    }
}
