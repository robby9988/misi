using System.Collections.Concurrent;
using Misi.Native.Core.Kernel;
using Xunit;

namespace Misi.Native.Tests;

public sealed class NativeChatModeTests
{
    private static NativeChatFrame Frame(int index) =>
        new("text-delta", null, index.ToString(), (ulong)index, null, null, null, null, null, null);

    [Fact]
    public async Task BatchesPreserveOrderIncludingEnqueuesDuringDrain()
    {
        var pending = new ConcurrentQueue<Action>();
        var seen = new List<ulong>();
        NativeChatFrameCoalescer? queue = null;
        queue = new(action => { pending.Enqueue(action); return true; }, batch =>
        {
            seen.AddRange(batch.Select(f => f.Seq!.Value));
            if (seen.Count == 1000) queue!.Enqueue(Frame(1000));
        });
        await Task.Run(() =>
        {
            for (var i = 0; i < 1000; i++) queue.Enqueue(Frame(i));
        });
        Assert.Single(pending);
        Assert.True(pending.TryDequeue(out var first));
        first();
        Assert.Single(pending);
        for (var i = 1001; i < 2000; i++) queue.Enqueue(Frame(i));
        var complete = queue.Complete();
        Assert.False(complete.IsCompleted);
        Assert.True(pending.TryDequeue(out var second));
        second();
        await complete.WaitAsync(TimeSpan.FromSeconds(2));
        queue.Enqueue(Frame(2000));
        Assert.Empty(pending);
        Assert.Equal(Enumerable.Range(0, 2000).Select(i => (ulong)i), seen);
    }

    [Fact]
    public async Task ConcurrentProducersKeepPerProducerOrderAndOnePendingDrain()
    {
        var callbacks = new ConcurrentQueue<Action>();
        List<ulong> seen = [];
        var queue = new NativeChatFrameCoalescer(action => { callbacks.Enqueue(action); return true; },
            batch => seen.AddRange(batch.Select(f => f.Seq!.Value)));
        await Task.WhenAll(Enumerable.Range(0, 8).Select(id => Task.Run(() =>
        {
            for (int i = 0; i < 500; i++) queue.Enqueue(Frame(id * 500 + i));
        })));
        Assert.Single(callbacks)();
        await queue.Complete().WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(4000, seen.Count);
        for (int id = 0; id < 8; id++)
            Assert.Equal(Enumerable.Range(id * 500, 500).Select(i => (ulong)i), seen.Where(i => i / 500 == (ulong)id));
    }

    [Fact]
    public async Task RejectionAndResetReleaseWaitersAndDiscardStaleCallbacks()
    {
        var pending = new Stack<Action>();
        List<ulong?> seen = [];
        bool reject = true;
        var queue = new NativeChatFrameCoalescer(action =>
        {
            if (reject) return false;
            pending.Push(action);
            return true;
        }, batch => seen.AddRange(batch.Select(f => f.Seq)));
        queue.Enqueue(Frame(0));
        await queue.Complete().WaitAsync(TimeSpan.FromSeconds(2));
        reject = false;
        queue.Reset();
        queue.Enqueue(Frame(1));
        var old = queue.Complete();
        queue.Reset();
        await old.WaitAsync(TimeSpan.FromSeconds(2));
        queue.Enqueue(Frame(2));
        pending.Pop()();
        pending.Pop()();
        await queue.Complete().WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(2UL, Assert.Single(seen));
    }

    [Theory]
    [InlineData("abc._-09", "abc._-09")]
    [InlineData(".", "~002E")]
    [InlineData("..", "~002E~002E")]
    [InlineData("~中:/🌏", "~007E~4E2D~003A~002F~D83C~DF0F")]
    public void SegmentsUseUtf16Escapes(string raw, string encoded) =>
        Assert.Equal(encoded, NativeChatSessionConfig.EncodeSegment(raw));

    [Fact]
    public void ProjectKeysCollapseSeparatorsAndBoundEncodedLength()
    {
        Assert.Equal("--C-work-~4E2D~0020~007E--", NativeChatSessionConfig.ProjectKey(@"C:\work//中 ~"));
        Assert.Equal("--root--", NativeChatSessionConfig.ProjectKey("/"));
        Assert.Equal("--..--", NativeChatSessionConfig.ProjectKey(".."));
        Assert.Equal("--" + new string('a', 250) + "~--", NativeChatSessionConfig.ProjectKey(new string('a', 250) + "中文"));
        Assert.Equal(Path.Combine("sessions", "_no-cwd", "~002E"),
            NativeChatSessionConfig.SessionDirectory("sessions", null, "."));
        Assert.Throws<ArgumentException>(() => NativeChatSessionConfig.EncodeSegment(""));
    }

    [Theory]
    [InlineData("refs:\n  DEEPSEEK_API_KEY: plain # note", "plain")]
    [InlineData("version: 1\nrefs:\n  DEEPSEEK_API_KEY: 'a''b'", "a'b")]
    [InlineData("refs:\n  DEEPSEEK_API_KEY: \"quoted#value\"\nrecords:\n  other: value", "quoted#value")]
    [InlineData("records:\n  DEEPSEEK_API_KEY: ignored", null)]
    [InlineData("version: 2\nrefs:\n  DEEPSEEK_API_KEY: ignored", null)]
    [InlineData("refs:\n  DEEPSEEK_API_KEY: - invalid", null)]
    [InlineData("refs:\n  DEEPSEEK_API_KEY: 'broken", null)]
    [InlineData("refs:\n  DEEPSEEK_API_KEY: [invalid]", null)]
    [InlineData("refs:\n  DEEPSEEK_API_KEY: null", null)]
    [InlineData("refs:\n  DEEPSEEK_API_KEY: one\n  DEEPSEEK_API_KEY: two", null)]
    [InlineData("refs:\n  OTHER:\n    DEEPSEEK_API_KEY: ignored", null)]
    [InlineData(null, null)]
    public void CredentialResolutionIsReadOnly(string? document, string? expected)
    {
        var home = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(home.FullName, ".credentials.yaml");
            if (document != null) File.WriteAllText(path, document);
            Assert.Equal(expected, NativeChatSessionConfig.ReadApiKey(home.FullName));
            Assert.Equal("stdin", NativeChatSessionConfig.ResolveApiKey(home.FullName, "stdin", _ => "environment"));
            Assert.Equal(expected ?? "environment", NativeChatSessionConfig.ResolveApiKey(home.FullName, null, _ => "environment"));
            Assert.Equal(document, File.Exists(path) ? File.ReadAllText(path) : null);
        }
        finally { home.Delete(true); }
    }
}
