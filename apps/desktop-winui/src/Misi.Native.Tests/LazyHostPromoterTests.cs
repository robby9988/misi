using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Misi.Native.Core.Host;
using Misi.Native.Core.Kernel;
using Xunit;

namespace Misi.Native.Tests;

[Collection("Host process globals")]
public sealed class LazyHostPromoterTests
{
    [Fact]
    public async Task SixteenCallersShareOneStartup()
    {
        int calls = 0;
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var promoter = new LazyHostPromoter(_ =>
        {
            Interlocked.Increment(ref calls);
            return ready.Task;
        });
        var callers = Enumerable.Range(0, 16).Select(_ => promoter.PromoteAsync(default)).ToArray();
        Assert.True(promoter.IsPromoting);
        Assert.False(promoter.ActiveTask.IsCompleted);
        ready.SetResult(true);
        Assert.All(await Task.WhenAll(callers), result => Assert.Equal(PromotionStatus.Promoted, result.Status));
        Assert.Equal(1, calls);
        Assert.False(promoter.IsPromoting);
        Assert.True(promoter.IsPromoted);
    }

    [Fact]
    public async Task SynchronousFailureAndFalseAllowRetry()
    {
        int calls = 0;
        var failure = new IOException();
        var promoter = new LazyHostPromoter(_ => ++calls switch
        {
            1 => throw failure,
            2 => Task.FromResult(false),
            _ => Task.FromResult(true),
        });
        Assert.Equal(new PromotionResult(PromotionStatus.Failed, failure), await promoter.PromoteAsync(default));
        Assert.False(promoter.IsPromoting);
        Assert.Equal(new PromotionResult(PromotionStatus.Failed), await promoter.PromoteAsync(default));
        Assert.False(promoter.IsPromoted);
        Assert.Equal(PromotionStatus.Promoted, (await promoter.PromoteAsync(default)).Status);
        Assert.True(promoter.IsPromoted);
        Assert.Equal(PromotionStatus.AlreadyPromoted, (await promoter.PromoteAsync(default)).Status);
        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task CallerCancellationLeavesOtherWaiterAndLifetimeIntact()
    {
        using var lifetime = new CancellationTokenSource();
        using var caller = new CancellationTokenSource();
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var promoter = new LazyHostPromoter(token =>
        {
            Assert.Equal(lifetime.Token, token);
            return ready.Task.WaitAsync(token);
        });
        var first = promoter.PromoteAsync(lifetime.Token, caller.Token);
        var second = promoter.PromoteAsync(lifetime.Token);
        caller.Cancel();
        Assert.Equal(PromotionStatus.Cancelled, (await first).Status);
        Assert.True(promoter.IsPromoting);
        Assert.False(second.IsCompleted);
        ready.SetResult(true);
        Assert.Equal(PromotionStatus.Promoted, (await second).Status);
    }

    [Fact]
    public async Task ShutdownCanJoinStartupAfterTheLastCallerLeaves()
    {
        using var lifetime = new CancellationTokenSource();
        using var caller = new CancellationTokenSource();
        var promoter = new LazyHostPromoter(async token =>
        {
            if (token.CanBeCanceled) await Task.Delay(Timeout.Infinite, token);
            return true;
        });
        var first = promoter.PromoteAsync(lifetime.Token, caller.Token);
        var active = promoter.ActiveTask;
        caller.Cancel();
        Assert.Equal(PromotionStatus.Cancelled, (await first).Status);
        lifetime.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => active);
        Assert.False(promoter.IsPromoting);
        Assert.Equal(PromotionStatus.Promoted, (await promoter.PromoteAsync(default)).Status);
    }

    [Fact]
    public async Task NativeWriterBlocksStartupUntilIdle()
    {
        bool busy = true;
        int calls = 0;
        var promoter = new LazyHostPromoter(_ => Task.FromResult(++calls == 1), () => busy);
        Assert.Equal(PromotionStatus.BlockedByActiveNativeTurn, (await promoter.PromoteAsync(default)).Status);
        Assert.Equal(0, calls);
        busy = false;
        Assert.Equal(PromotionStatus.Promoted, (await promoter.PromoteAsync(default)).Status);
    }

    [Fact]
    public async Task NativeV4WriterReleasesLeaseBeforeDirectHostHandshakeAndShutdown()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("misi-promotion-");
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            var token = deadline.Token;
            var script = Path.Combine(root.FullName, "host.mjs");
            var marker = Path.Combine(root.FullName, "shutdown");
            var pidFile = Path.Combine(root.FullName, "host.pid");
            var options = new HostLaunchOptions
            {
                RepoRoot = root.FullName,
                HomeDir = Path.Combine(root.FullName, "home"),
                ProfileDir = Path.Combine(root.FullName, "profile"),
                CompileCacheDir = Path.Combine(root.FullName, "cache"),
                RuntimeDir = root.FullName,
                HostEntryPath = script,
                ReadyTimeout = TimeSpan.FromSeconds(10),
            };
            Assert.True(DshKernelClient.TryCreate(out var kernel));
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var directory = NativeChatSessionConfig.SessionDirectory(DshKernelClient.SessionsRoot(options), root.FullName, "test");
            var request = new NativeChatRequest(directory, "test", $"http://{listener.LocalEndpoint}",
                "mock", "test", "hello", Cwd: root.FullName, Compression: "zstd");
            var lockPath = Path.Combine(directory, "session.lock").ToLowerInvariant();
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(lockPath))).ToLowerInvariant();
            using var lease = new Semaphore(1, 1, @"Local\dsh-session-lock-" + hash);
            await using (var turn = kernel.StartNativeChatTurn(request))
            {
                var drain = DrainTurnAsync(turn, token);
                using var client = await listener.AcceptTcpClientAsync(token);
                Assert.False(lease.WaitOne(0));
                await ServeMessageAsync(client.GetStream(), token);
                Assert.Equal("completed", (await drain.WaitAsync(token))?.Reason?.Kind);
            }
            Assert.True(lease.WaitOne(0));
            lease.Release();
            var log = kernel.ReadLocalSessionTailIndexed(Path.Combine(directory, "session.v4.jsonl.zstd"),
                DshKernelClient.IndexCacheDir(options));
            Assert.Equal(4, log.Header.Version);
            Assert.Contains(log.Events, item => item.Type == "assistant/message");

            await File.WriteAllTextAsync(script, $$"""
                import { createInterface } from 'node:readline'
                import { writeFileSync } from 'node:fs'
                if (!process.argv.includes('--stdio-ipc')) process.exit(2)
                const send = message => console.log(JSON.stringify(message))
                createInterface({ input: process.stdin }).on('line', line => {
                  const msg = JSON.parse(line)
                  if (msg.type === 'desktop-auth' && msg.secret) {
                    writeFileSync({{JsonSerializer.Serialize(pidFile)}}, String(process.pid))
                    send({ type: 'ready', url: 'http://127.0.0.1:45678/' })
                  } else if (msg.type === 'shutdown') {
                    writeFileSync({{JsonSerializer.Serialize(marker)}}, 'ok')
                    send({ type: 'shutdown-complete' })
                    process.exit(0)
                  }
                })
                send({ type: 'starting', runId: 'promotion' })
                """, token);
            int starts = 0;
            Process process;
            await using (var host = new HostProcessManager())
            {
                var promoter = new LazyHostPromoter(async ct =>
                {
                    Interlocked.Increment(ref starts);
                    var connection = await host.StartAsync(options, ct);
                    return !connection.IsExternal && connection.BaseUri.AbsoluteUri == "http://127.0.0.1:45678/";
                });
                var results = await Task.WhenAll(promoter.PromoteAsync(token), promoter.PromoteAsync(token));
                Assert.All(results, result => Assert.Equal(new PromotionResult(PromotionStatus.Promoted), result));
                Assert.Equal(1, starts);
                process = Process.GetProcessById(int.Parse(await File.ReadAllTextAsync(pidFile, token)));
            }
            using (process)
            {
                await process.WaitForExitAsync(token);
                Assert.True(process.HasExited);
            }
            Assert.Equal("ok", await File.ReadAllTextAsync(marker, token));
        }
        finally { root.Delete(recursive: true); }
    }

    private static async Task<NativeChatFrame?> DrainTurnAsync(DshKernelChatTurn turn, CancellationToken token)
    {
        NativeChatFrame? last = null;
        await foreach (var frame in turn.StreamAsync(token)) last = frame;
        return last;
    }

    private static async Task ServeMessageAsync(NetworkStream stream, CancellationToken token)
    {
        using var reader = new StreamReader(stream, Encoding.Latin1, false, leaveOpen: true);
        Assert.StartsWith("POST /v1/messages ", await reader.ReadLineAsync(token));
        int length = 0;
        while (await reader.ReadLineAsync(token) is { Length: > 0 } line)
            if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                length = int.Parse(line["Content-Length:".Length..]);
        Assert.InRange(length, 1, 1024 * 1024);
        Assert.Equal(length, await reader.ReadBlockAsync(new char[length].AsMemory(), token));
        const string events = """
            data: {"type":"message_start","message":{"usage":{"input_tokens":1,"output_tokens":0}}}

            data: {"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}

            data: {"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"ok"}}

            data: {"type":"content_block_stop","index":0}

            data: {"type":"message_delta","delta":{"stop_reason":"end_turn"},"usage":{"output_tokens":1}}

            data: {"type":"message_stop"}
            """;
        await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\n" +
            "Connection: close\r\n\r\n" + events + "\n\n"), token);
        stream.Close();
    }
}
