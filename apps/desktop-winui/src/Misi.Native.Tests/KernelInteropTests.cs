using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Misi.Native.Core.Host;
using Misi.Native.Core.Kernel;
using Misi.Native.Core.Rendering;
using Xunit;
using Xunit.Abstractions;

namespace Misi.Native.Tests;

public sealed class KernelInteropTests(ITestOutputHelper output) : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("misi-内核-");

    public void Dispose() => root.Delete(recursive: true);

    private string Write(string id, string name, byte[] bytes)
    {
        var dir = root.CreateSubdirectory(Path.Combine("sessions", "project", id));
        var path = Path.Combine(dir.FullName, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static string Header(string id, int version) =>
        JsonSerializer.Serialize(new { type = "session", version, id, createdAt = 12, cwd = @"C:\project",
            isSeeded = false, delegationDepth = 0, agentPreset = "default" }) + "\n";

    // A single-segment Zstandard frame containing one final raw block.
    private static byte[] Frame(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        Assert.InRange(bytes.Length, 1, 255);
        var block = (bytes.Length << 3) | 1;
        return [0x28, 0xb5, 0x2f, 0xfd, 0x20, (byte)bytes.Length, (byte)block, (byte)(block >> 8), 0, ..bytes];
    }

    [Fact]
    public void MissingLibraryIsOptional()
    {
        Assert.False(DshKernelClient.TryCreate(out var client, Path.Combine(root.FullName, "missing.dll")));
        Assert.Null(client);
    }

    [NativeKernelFact]
    public void ReadsHistoryWithoutChangingFilesAndReleasesNativeBuffers()
    {
        Assert.True(DshKernelClient.TryCreate(out var client));
        var sessions = DshKernelClient.SessionsRoot(new HostLaunchOptions { HomeDir = root.FullName });
        var old = Write("old", "session.jsonl", Encoding.UTF8.GetBytes(
            "{\"type\":\"session\",\"version\":0,\"id\":\"old\",\"createdAt\":1,\"delegationDepth\":0}\n" +
            "{\"type\":\"turn/start\",\"seq\":0,\"time\":2,\"data\":{\"turn\":1}}\n"));
        var path = Write("new", "session.v4.jsonl.zstd", [
            ..Frame(Header("new", 4)),
            ..Frame("{\"type\":\"user/message\",\"data\":{\"content\":[{\"type\":\"text\",\"text\":\"你好\"}]}}\n" +
                    "{\"type\":\"tool/call\",\"data\":{}}\n{\"type\":\"tool/result\",\"data\":{}}\n"),
            ..Frame("{\"type\":\"assistant/message\",\"data\":{\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"reply\"}]}}}\n" +
                    "{\"type\":\"session/title\",\"timestamp\":100,\"data\":{\"title\":\"标题\"}}\n"),
            ..Frame("{\"type\":\"partial\"}\n")[..^2]]);
        var before = File.ReadAllBytes(path);
        var legacy = client.ReadLocalSessionSnapshot(old);
        Assert.Equal(0, legacy.Header.Version);
        Assert.Equal(2, legacy.LastEventAt);
        Assert.Equal(2, client.ListLocalSessions(sessions).Items.Length);
        var item = Assert.Single(client.ListLocalSessions(sessions, KernelCompression.Zstd).Items);
        Assert.Equal("new", item.ToSessionSummaryItem().SessionId);
        Assert.Equal(old, Assert.Single(client.ListLocalSessions(sessions, KernelCompression.None).Items).SessionFile);
        for (var i = 0; i < 256; i++)
        {
            var snapshot = client.ReadLocalSessionSnapshot(path, 3);
            Assert.Equal(2u, snapshot.AbiVersion);
            Assert.True(snapshot.TornTailTruncated);
            Assert.Equal(5, snapshot.EventCount);
            Assert.Equal(100, snapshot.LastEventAt);
            Assert.Equal("标题", snapshot.Title);
            Assert.Equal("reply", snapshot.Preview);
            Assert.Equal(["user/message", "tool/call", "tool/result"], snapshot.Events.Select(e => e.Type));
            Assert.True(client.CanEvictTerminalPrefix("\u001b[32m"u8));
            Assert.False(client.CanEvictTerminalPrefix("\u001b]title"u8));
            Assert.True(client.CanEvictTerminalPrefix([]));
            Assert.Throws<InvalidDataException>(() => client.ReadLocalSessionSnapshot(Path.Combine(root.FullName, "session.jsonl")));
        }
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [NativeKernelFact]
    public void TailAndTypeQueriesReuseAndRepairTheIndexOutsideSessions()
    {
        Assert.True(DshKernelClient.TryCreate(out var client));
        var options = new HostLaunchOptions { HomeDir = root.FullName };
        var cache = DshKernelClient.IndexCacheDir(options);
        Assert.Equal(Path.Combine(root.FullName, "cache", "session-index"), cache);
        var bytes = new List<byte>(Frame(Header("long", 4)));
        for (var turn = 1; turn <= 500; turn++)
        {
            bytes.AddRange(Frame(JsonSerializer.Serialize(new { type = "user/message", data = new { content = $"q{turn}" } }) + "\n"));
            bytes.AddRange(Frame(JsonSerializer.Serialize(new { type = "assistant/message", data = new { content = $"a{turn}" } }) + "\n"));
        }
        var path = Write("long", "session.v4.jsonl.zstd", bytes.ToArray());
        var first = client.ReadLocalSessionTailIndexed(path, cache, 40);
        Assert.False(first.IndexHit);
        Assert.Equal(1000, first.EventCount);
        Assert.Equal(40, first.Events.Length);
        Assert.Equal("q481", first.Events[0].Data.GetProperty("content").GetString());
        var hit = client.ReadLocalSessionTailIndexed(path, cache, 40);
        Assert.True(hit.IndexHit);
        Assert.Equal("a500", WarmSessionPreview.BuildPreviewMessages(hit)[^1].RawText);
        Assert.Empty(client.ReadLocalSessionTailIndexed(path, cache, 0).Events);
        var side = Assert.Single(Directory.GetFiles(cache, "*.dshi"));
        File.WriteAllText(side, "broken");
        var repaired = client.ReadLocalSessionTailIndexed(path, cache);
        Assert.False(repaired.IndexHit);
        Assert.Equal(120, repaired.Events.Length);
        var filtered = client.ReadLocalSessionEventsByType(path, ["assistant/message"], cache, 2);
        Assert.True(filtered.IndexHit);
        Assert.Equal(1000, filtered.EventCount);
        Assert.Equal(["a1", "a2"], filtered.Events.Select(e => e.Data.GetProperty("content").GetString()));
        Assert.All(filtered.Events, e => Assert.Equal("assistant/message", e.Type));
        Assert.Equal([path], Directory.GetFiles(DshKernelClient.SessionsRoot(options), "*", SearchOption.AllDirectories));
        Assert.Equal(bytes.ToArray(), File.ReadAllBytes(path));
    }

    [NativeKernelFact]
    public void PreviewReplaysBoundedCardsFromTornZstdHistory()
    {
        Assert.True(DshKernelClient.TryCreate(out var client));
        var path = Write("preview", "session.v4.jsonl.zstd", [
            ..Frame(Header("preview", 4)),
            ..Frame("""{"type":"user/message","data":{"content":[{"type":"text","text":"你好"}]}}""" + "\n"),
            ..Frame("""{"type":"assistant/message","data":{"message":{"content":"reply"}}}""" + "\n"),
            ..Frame("""{"type":"tool/call","data":{"callId":"c","name":"read","arguments":"path"}}""" + "\n"),
            ..Frame("""{"type":"tool/result","data":{"message":{"toolCallId":"c","content":"done"}}}""" + "\n"),
            ..Frame("""{"type":"unknown","data":{}}""" + "\n"),
            ..Frame("""{"type":"user/message","data":{"text":"torn"}}""" + "\n")[..^3]]);
        var snapshot = client.ReadLocalSessionSnapshot(path, maxEvents: 120);
        Assert.True(snapshot.TornTailTruncated);
        var messages = WarmSessionPreview.BuildPreviewMessages(snapshot);
        Assert.Equal([MessageRole.User, MessageRole.Assistant, MessageRole.Assistant], messages.Select(m => m.Role));
        Assert.Equal(["你好", "reply", ""], messages.Select(m => m.RawText));
        var tool = Assert.Single(messages[2].ToolCalls);
        Assert.Equal("read", tool.ToolName);
        Assert.Equal("path", tool.ArgumentsPreview);
        Assert.Equal("done", tool.OutputPreview);
        Assert.True(tool.IsCompleted);
        Assert.All(messages, m => { Assert.False(m.IsStreaming); Assert.Null(m.Surface); });
        var tail = WarmSessionPreview.BuildPreviewMessages(snapshot, 2);
        Assert.Equal("reply", tail[0].RawText);
        Assert.Equal(tool, Assert.Single(tail[1].ToolCalls));
        Assert.Equal(2, tail.Count);
        Assert.Empty(WarmSessionPreview.BuildPreviewMessages(snapshot, 0));
    }

    [Fact]
    public void PreviewSkipsMalformedEventsAndCapsLongText()
    {
        var text = new string('x', 10000);
        var snapshot = new LocalSessionSnapshot(1, 0, CacheHeader, [
            new("user/message", default),
            new("assistant/message", JsonSerializer.SerializeToElement(new { content = new[] { 3 } })),
            new("assistant/delta", JsonSerializer.SerializeToElement(new { text })),
            new("turn/end", default),
        ], false, 4, null, null, null);
        var message = Assert.Single(WarmSessionPreview.BuildPreviewMessages(snapshot));
        Assert.Equal(TranscriptParser.CapToolPreview(text), message.RawText);
        Assert.False(message.IsStreaming);
    }

    [Theory]
    [InlineData(false, false, false, null, 0, true)]
    [InlineData(true, false, false, null, 0, false)]
    [InlineData(false, true, false, null, 0, false)]
    [InlineData(false, false, true, null, 0, false)]
    [InlineData(false, false, false, "active", 0, false)]
    [InlineData(false, false, false, null, 1, false)]
    public void PreviewRequiresIdleWindow(bool cancelled, bool host, bool list, string? active, int count, bool expected)
    {
        Assert.Equal(expected, WarmSessionPreview.CanShow(cancelled, host, list, active, count));
    }

    private static readonly KernelHeader CacheHeader = new("session", 4, "A-z_09", 12, "project", null, false, null, 0, null);

    private string WriteCache(string json, string id = "A-z_09")
    {
        var dir = root.CreateSubdirectory(Path.Combine("storages", "session_projcache", "sessions"));
        var path = Path.Combine(dir.FullName, id + ".json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, json);
        return path;
    }

    private static string Cache(int version = 7, int format = 4) => JsonSerializer.Serialize(new
    {
        version,
        record = new
        {
            identity = new { createdAt = 12, cwd = "project", formatVersion = format },
            rows = new { title = new { ver = 1, val = "标题" } },
        },
    });

    [Theory]
    [InlineData(2, 4, 4, false)]
    [InlineData(3, 4, 4, true)]
    [InlineData(4, 4, 4, true)]
    [InlineData(5, 4, 4, true)]
    [InlineData(6, 4, 4, true)]
    [InlineData(7, 4, 4, true)]
    [InlineData(8, 4, 4, false)]
    [InlineData(7, 3, 4, true)]
    [InlineData(7, 0, 4, true)]
    [InlineData(7, -1, 4, false)]
    [InlineData(7, 5, 4, false)]
    [InlineData(7, 4, 5, false)]
    [InlineData(7, 5, 5, true)]
    public void ReadsOnlyCompatibleTitleHints(int version, int format, int generation, bool hit)
    {
        var reader = new SessionProjectionCacheReader(root.FullName);
        var json = Cache(version, format);
        var path = WriteCache(json);
        Assert.Equal(hit ? "标题" : null, reader.ReadTitle(CacheHeader with { Version = generation }));
        Assert.Equal(json, File.ReadAllText(path));
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("sub/path")]
    [InlineData("a..b")]
    [InlineData("~session")]
    public void RejectsUnsafeKeysEvenWhenFileExists(string id)
    {
        WriteCache(Cache(), id);
        Assert.Null(new SessionProjectionCacheReader(root.FullName).ReadTitle(CacheHeader with { Id = id }));
    }

    [Fact]
    public void MissingCorruptOrMismatchedCacheIsReadOnlyMiss()
    {
        var reader = new SessionProjectionCacheReader(root.FullName);
        Assert.Null(reader.ReadTitle(CacheHeader));
        Assert.Empty(root.GetFileSystemInfos());
        var json = Cache();
        WriteCache(json);
        Assert.Null(reader.ReadTitle(CacheHeader with { CreatedAt = 13 }));
        Assert.Null(reader.ReadTitle(CacheHeader with { Cwd = "Project" }));
        Assert.Null(reader.ReadTitle(CacheHeader with { IsSeeded = true }));
        foreach (var invalid in new[]
        {
            "{", "null", "{}", json.Replace("formatVersion", "missing"),
            json.Replace("\"formatVersion\":4", "\"formatVersion\":3.5"),
            json.Replace("\"ver\":1", "\"ver\":2"),
            json.Replace("\"val\"", "\"missing\""),
            json.Replace("\"val\":", "\"val\":false,\"other\":"),
            json.Replace("\"val\":", "\"val\":\"\",\"other\":"),
            json.Replace("\"val\":", "\"val\":\"   \",\"other\":"),
        })
        {
            var path = WriteCache(invalid);
            Assert.Null(reader.ReadTitle(CacheHeader));
            Assert.Equal(invalid, File.ReadAllText(path));
        }
    }

    [NativeKernelFact]
    public void FirstScanOf200ZstdSessions()
    {
        for (var i = 0; i < 200; i++)
            Write($"s{i}", "session.v4.jsonl.zstd", Frame(Header($"s{i}", 4)));
        var sessions = Path.Combine(root.FullName, "sessions");
        var timer = Stopwatch.StartNew();
        Assert.True(DshKernelClient.TryCreate(out var client));
        var result = client.ListLocalSessions(sessions);
        timer.Stop();
        Assert.Equal(200, result.Items.Length);
        Assert.Equal(0, result.Skipped);
        output.WriteLine($"200 Zstd sessions: total {timer.Elapsed.TotalMilliseconds:F3} ms, kernel {result.ElapsedMicros} us");
    }
}
