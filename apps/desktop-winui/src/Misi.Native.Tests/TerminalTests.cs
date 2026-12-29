using Misi.Native.Core.Parity;
using Misi.Native.Core.Host;
using Misi.Native.Core.Protocol;
using Misi.Native.Core.Terminal;
using Xunit;

namespace Misi.Native.Tests;

public sealed class TerminalTests
{
    private static string Line(TerminalGrid screen, int y) =>
        string.Concat(Enumerable.Range(0, screen.Columns).Select(x => screen[y, x].Text ?? " ")).TrimEnd();

    [Fact]
    public void StreamedControlsAndStylesSurviveEverySplit()
    {
        const string data = "stale\r\u001b[2K\u001b]0;title\u001b\\\u001b[1;4;38;2;1;2;3;48;5;196m界😀e\u0301\u001b[0m!";
        for (int i = 0; i <= data.Length; i++)
        {
            var screen = new TerminalGrid(10, 2);
            screen.Feed(data[..i]);
            screen.Feed(data[i..]);
            Assert.Equal("界 😀 e\u0301!", Line(screen, 0));
            Assert.True(screen[0, 1].Continuation);
            Assert.Equal(new TerminalStyle(0x010203, 0xff0000, true, true), screen[0, 4].Style);
            Assert.Equal(default, screen[0, 5].Style);
        }
    }

    [Fact]
    public void ScrollingAlternateScreenAndResizeKeepThePrimaryCursor()
    {
        var screen = new TerminalGrid(4, 2);
        screen.Feed("1234abcd");
        Assert.Equal(0, screen.HistoryCount);
        screen.Feed("!\u001b[?1049h\u001b[?25l\u001b[?1hnew");
        Assert.Equal("new", Line(screen, 0));
        Assert.False(screen.CursorVisible);
        Assert.True(screen.ApplicationCursor);
        screen.Resize(5, 3);
        screen.Feed("\u001b[?1049l\u001b[?25h?");
        Assert.Equal("abcd", Line(screen, 0));
        Assert.Equal("!?", Line(screen, 1));
        Assert.Equal(1, screen.HistoryCount);
        Assert.True(screen.CursorVisible);
        screen.Resize(2, 1);
        Assert.Equal("!?", Line(screen, 0));
        screen.Feed("\u001b[2J\u001b[3J");
        Assert.Empty(Line(screen, 0));
        Assert.DoesNotContain(screen.Viewport(0), line => line.Any(c => c.Text != null));
        Assert.Equal(0, screen.HistoryCount);
    }

    [Fact]
    public void CursorMovementEraseAndDisabledWrapOverwriteCells()
    {
        var screen = new TerminalGrid(5, 3);
        screen.Feed("12345\u001b[?7lxy\u001b[2;2Habc\u001b[2D\u001b[K\u001b[A\u001b[1K");
        Assert.Equal("   4y", Line(screen, 0));
        Assert.Equal(" a", Line(screen, 1));
        screen.Feed("\u001b[H\u001b[31;47;7m界\u001b[2GZ");
        Assert.Null(screen[0, 0].Text);
        Assert.Equal("Z", screen[0, 1].Text);
        Assert.True(screen[0, 1].Style.Inverse);
        Assert.Equal(0xcd3131, screen[0, 1].Style.Foreground);
        screen.Feed("\u001bc");
        Assert.Equal((0, 0), (screen.X, screen.Y));
        Assert.Empty(Line(screen, 0));
    }

    [Fact]
    public void MarginsEditingAndUnknownStringsStayInsideScreen()
    {
        var screen = new TerminalGrid(6, 4);
        screen.Feed("top\r\nabc\r\nxyz\r\nend\u001b[2;3r\u001b[3;1H\n\u001b[2;2H\u001b[@!\u001b[P");
        Assert.Equal("top", Line(screen, 0));
        Assert.Equal("x!z", Line(screen, 1));
        Assert.Equal("end", Line(screen, 3));
        screen.Feed("\u001b7\u001b[99999;99999H\u001b8\u001bPignored\u001b\\\u001b[" + new string('9', 500) + "mA");
        Assert.Equal("x!A", Line(screen, 1));
    }

    private sealed class HostFactAttribute : FactAttribute
    {
        public HostFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("MISI_TEST_NATIVE_PTY") != "1")
                Skip = "Requires built desktop Host and a Windows PTY provider.";
        }
    }

    [HostFact]
    public async Task DesktopHostRoundTripResizeReattachAndClose()
    {
        var dir = Directory.CreateTempSubdirectory("misi-terminal-");
        try
        {
            await using var host = new HostProcessManager();
            var connection = await host.StartAsync(new HostLaunchOptions
            {
                ProfileDir = Path.Combine(dir.FullName, "profile"),
                HomeDir = Path.Combine(dir.FullName, "home"),
                CompileCacheDir = Path.Combine(dir.FullName, "cache"),
            });
            using var rpc = new DshRpcClient(connection.BaseUri, connection.Secret);
            await using var mux = new RemoteMuxClient(connection.BaseUri, connection.Secret);
            await mux.ConnectAsync();
            var api = new DshApiClient(rpc, mux);
            var session = await api.CreateSessionAsync(cwd: dir.FullName);
            var id = $"native-{Guid.NewGuid():N}";
            var shells = await rpc.CallRawAsync(RemoteEndpoint.Terminal.Shells, new { agentId = session });
            var path = shells.EnumerateArray().First().GetProperty("path").GetString();
            await using (var terminal = new TerminalAttachment(mux, rpc, session, id, path))
            {
                var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                bool wrote = false;
                terminal.Changed += () =>
                {
                    if (!terminal.Writable || terminal.Screen == null) return;
                    if (!wrote)
                    {
                        wrote = true;
                        terminal.Resize(91, 13);
                        if (!terminal.Write("echo DSH-PTY-OK\r")) done.TrySetException(new InvalidOperationException());
                        return;
                    }
                    if (terminal.Screen is { Columns: 91, Rows: 13 } grid &&
                        Enumerable.Range(0, grid.Rows).Any(y => Line(grid, y).Trim() == "DSH-PTY-OK"))
                        done.TrySetResult();
                };
                var read = terminal.RunAsync(80, 12);
                await Task.WhenAny(read, done.Task, Task.Delay(TimeSpan.FromSeconds(20)));
                Assert.True(done.Task.IsCompletedSuccessfully,
                    $"{terminal.Status} writable={terminal.Writable} queued={wrote} size={terminal.Screen?.Columns}x{terminal.Screen?.Rows}");
            }
            await rpc.CallRawAsync(RemoteEndpoint.Terminal.Rename, new { agentId = session, id, title = "本机测试" });
            var list = await rpc.CallRawAsync(RemoteEndpoint.Terminal.List, new { sessionId = session });
            var row = Assert.Single(list.EnumerateArray());
            Assert.Equal("本机测试", row.GetProperty("title").GetString());
            Assert.Equal(path, row.GetProperty("shell").GetProperty("path").GetString());
            await using (var again = new TerminalAttachment(mux, rpc, session, id))
            {
                var restored = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                again.Changed += () =>
                {
                    if (again.Screen is { } grid && Enumerable.Range(0, grid.Rows).Any(y => Line(grid, y).Trim() == "DSH-PTY-OK"))
                        restored.TrySetResult();
                };
                var read = again.RunAsync(91, 13);
                await Task.WhenAny(read, restored.Task).WaitAsync(TimeSpan.FromSeconds(10));
                Assert.True(restored.Task.IsCompletedSuccessfully, again.Status);
            }
            await TerminalAttachment.CloseAsync(rpc, session, id);
            var retained = await rpc.CallRawAsync(RemoteEndpoint.Terminal.List, new { sessionId = session });
            Assert.Empty(retained.EnumerateArray());
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
