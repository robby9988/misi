using Misi.Native.Core.Experience;
using Misi.Native.Core.Parity;
using System.Text.Json;
using System.Threading.Channels;
using Misi.Native.Core.Protocol;

namespace Misi.Native.Core.OfficeNative;

public sealed record OfficePart(int Index, string Name);
public sealed record OfficeInfo(string DocumentType, int Width, int Height, int Part, OfficePart[] Parts);

/// <summary>One Host document and its current frame channel. The owner cancels streams before release.</summary>
public sealed class OfficeView(DshRpcClient rpc, JsonElement opened, CancellationToken token)
{
    public string Id { get; } = opened.GetProperty("documentId").GetString()!;
    public string? Rx { get; private set; } = ChannelId(opened);
    public long Limit { get; } = opened.GetProperty("rendering").GetProperty("maxPagePreviewBytes").GetInt64();
    private long version;
    private FrameWindow? window;
    private int frameTimeout = FrameTimeout(opened);

    private static int FrameTimeout(JsonElement status) =>
        status.TryGetProperty("nativeView", out var view) && view.TryGetProperty("frameTimeoutMs", out var timeout)
            ? timeout.GetInt32() : 10000;

    private static string? ChannelId(JsonElement status) =>
        status.TryGetProperty("nativeView", out var view) ? view.GetProperty("rx").GetString() : null;

    private async Task<JsonElement> Status(Task<JsonElement> operation)
    {
        var status = await operation;
        if (status.GetProperty("documentId").GetString() != Id || status.TryGetProperty("failed", out _))
            throw new InvalidDataException(AppStrings.Current[AppStringKeys.NativeDocumentEngineExpiredReopenTheDocument]);
        token.ThrowIfCancellationRequested();
        var rx = ChannelId(status);
        if (Rx != rx)
        {
            Retire();
            Rx = rx;
            version = 0;
        }
        frameTimeout = FrameTimeout(status);
        return status;
    }

    public async Task<OfficeInfo> Info(int? part = null)
    {
        var result = await Status(part.HasValue
            ? rpc.CallRawAsync(RemoteEndpoint.OfficePreview.Part, new { documentId = Id, part }, token)
            : rpc.CallRawAsync(RemoteEndpoint.OfficePreview.Info, new { documentId = Id }, token));
        return result.GetProperty("info").Deserialize(MisiJsonContext.Default.OfficeInfo) ?? throw new InvalidDataException();
    }

    /// <summary>Set the input coordinates before drawing. A failed shared paint falls back to the same region.</summary>
    public async Task<(byte[] Pixels, bool Shared)> Preview(OfficeRegion area)
    {
        await Status(rpc.CallRawAsync(RemoteEndpoint.OfficePreview.Viewport, new
        {
            documentId = Id,
            viewport = new { area.X, area.Y, area.Width, area.Height, pixelSize = area.PixelWidth, twipSize = area.Width }
        }, token));
        if (Rx != null)
        {
            try { return (await Paint(area), true); }
            catch (Exception error) when (!token.IsCancellationRequested && IsFrameFailure(error))
            {
                return (await rpc.OfficePixelsAsync(Id, area, Limit, token), false);
            }
        }
        return (await rpc.OfficePixelsAsync(Id, area, Limit, token), false);
    }

    public async Task<string> Headers(OfficeRegion area)
    {
        var result = await rpc.CallRawAsync(RemoteEndpoint.OfficePreview.Values, new
        {
            documentId = Id, query = new { command = "ViewRowColumnHeaders", area = area.Area }
        }, token);
        using var headers = JsonDocument.Parse(result.GetProperty("value").GetString()!);
        string Range(string name)
        {
            var values = headers.RootElement.GetProperty(name).EnumerateArray()
                .Where(entry => entry.TryGetProperty("text", out _)).Select(entry => entry.GetProperty("text").ToString()).ToArray();
            return values.Length == 0 ? "—" : $"{values[0]} – {values[^1]}";
        }
        return AppStrings.Current.Format(AppStringKeys.NativeRowColumn, Range("rows"), Range("columns"));
    }

    public Task Command(string command, string? cell = null)
    {
        var arguments = new Dictionary<string, object>();
        if (cell != null) arguments["ToPoint"] = new { type = "string", value = cell };
        return Status(rpc.CallRawAsync(RemoteEndpoint.OfficePreview.Command, new { documentId = Id, request = new { command, arguments } }, token));
    }

    public async Task<string> Selection(bool html)
    {
        var reply = await Status(rpc.CallRawAsync(RemoteEndpoint.OfficePreview.Selection,
            new { documentId = Id, mime = html ? "text/html" : "text/plain;charset=utf-8" }, token));
        return reply.GetProperty("text").GetString()!;
    }

    public async Task Input(int x, int y, int? key = null)
    {
        for (var type = 0; type <= 1; type++)
        {
            object input = key.HasValue ? new { op = "key", type, key, character = 0 }
                : new { op = "mouse", type, x, y, count = 1, buttons = 1, modifiers = 0 };
            await Status(rpc.CallRawAsync(RemoteEndpoint.OfficePreview.Input, new { documentId = Id, input }, token));
        }
    }

    private static bool IsFrameFailure(Exception error) =>
        error is RemoteError or TimeoutException or IOException or InvalidDataException or InvalidOperationException or HttpRequestException;

    public async Task Reconnect(bool automatic = false)
    {
        try { await StopStream(); }
        catch (RemoteError) when (automatic && !token.IsCancellationRequested)
        {
            // A closed producer can reject disable. Replacing its channel also stops the Host slideshow.
        }
        var result = await rpc.CallRawAsync(RemoteEndpoint.OfficePreview.Reconnect,
            new { documentId = Id, trigger = automatic ? "automatic" : "user" }, token);
        if (result.GetProperty("outcome").GetString() != "reconnected")
            throw new InvalidOperationException(AppStrings.Current[AppStringKeys.NativeSharedFramesUnavailableReconnectLater]);
        await Status(Task.FromResult(result.GetProperty("status")));
    }

    // Host chooses the paint request id. Each paint gets its own viewport generation.
    // A slideshow reuses a generation and echoes the client-selected stream id on every frame.
    private sealed class FrameWindow(string rx, long generation, OfficeRegion area, string? streamId) : IDisposable
    {
        private readonly Channel<TextureFrame> frames = Channel.CreateBounded<TextureFrame>(
            new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest },
            dropped => dropped.Dispose());
        private IDisposable? subscription;
        private long lastId;
        private long revision;
        public volatile string? Connection;
        public bool Closed { get; private set; }
        public bool EnableSent { get; set; }
        public long Generation => generation;
        public string? StreamId => streamId;
        public ChannelReader<TextureFrame> Reader => frames.Reader;

        public void Subscribe() => subscription = TextureFrames.SubscribePooled(rx, Receive);

        private void Receive(TextureFrame frame)
        {
            if (frame.Rx != rx || frame.ConnectionId != Connection || frame.Generation != generation ||
                (streamId != null && frame.RequestId != streamId) || frame.Width != area.PixelWidth ||
                frame.Height != area.PixelHeight || frame.Pixels.Length != (long)area.PixelWidth * area.PixelHeight * 4)
            {
                frame.Dispose();
                return;
            }
            lock (frames)
            {
                if (Closed || frame.FrameId <= lastId || frame.Revision < revision)
                {
                    frame.Dispose();
                    return;
                }
                lastId = frame.FrameId;
                revision = frame.Revision;
                if (!frames.Writer.TryWrite(frame))
                {
                    frame.Dispose();
                }
            }
        }

        public void Dispose()
        {
            Closed = true;
            subscription?.Dispose();
            frames.Writer.TryComplete();
            while (frames.Reader.TryRead(out var leftover))
            {
                leftover.Dispose();
            }
        }
    }

    private void Retire()
    {
        window?.Dispose();
        window = null;
    }

    /// <summary>End a pending frame wait only for a failure on this connection and stream.</summary>
    public bool Interrupt(JsonElement failure)
    {
        if (failure.GetProperty("rx").GetString() != Rx) return false;
        if (failure.TryGetProperty("connectionId", out var connection) &&
            (window?.Connection != connection.ToString() ||
             (window.StreamId != null && failure.TryGetProperty("requestId", out var request) &&
              request.GetString() != window.StreamId))) return false;
        window?.Dispose();
        return true;
    }

    private async Task<FrameWindow> FrameViewport(OfficeRegion area, string? streamId)
    {
        if (window != null) throw new InvalidOperationException(AppStrings.Current[AppStringKeys.NativeStopStreamingFirst]);
        var rx = Rx ?? throw new InvalidOperationException(AppStrings.Current[AppStringKeys.NativeSharedChannelDisconnectedReconnect]);
        var viewport = new { version = ++version, width = area.PixelWidth, height = area.PixelHeight,
            deviceScaleFactor = 1, visible = true };
        var target = new FrameWindow(rx, version, area, streamId);
        window = target;
        try
        {
            target.Subscribe();
            var ack = await rpc.CallRawAsync(RemoteEndpoint.FrameForwarding.Viewport, new { rx, viewport }, token);
            token.ThrowIfCancellationRequested();
            if (target.Closed) throw new IOException(AppStrings.Current[AppStringKeys.NativeSharedChannelClosed]);
            if (!ack.GetProperty("applied").GetBoolean())
            {
                if (ack.TryGetProperty("currentVersion", out var current)) version = Math.Max(version, current.GetInt64());
                throw new InvalidOperationException(AppStrings.Current[AppStringKeys.NativeSharedViewportPendingRetry]);
            }
            target.Connection = ack.GetProperty("connectionId").GetInt64().ToString(System.Globalization.CultureInfo.InvariantCulture);
            return target;
        }
        catch
        {
            if (window == target) Retire();
            throw;
        }
    }

    private async Task<TextureFrame> FirstFrame(FrameWindow target)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(frameTimeout);
        try
        {
            var frame = await target.Reader.ReadAsync(deadline.Token);
            token.ThrowIfCancellationRequested();
            if (target.Closed) throw new IOException(AppStrings.Current[AppStringKeys.NativeSharedChannelClosed]);
            return frame;
        }
        catch (OperationCanceledException error) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException(AppStrings.Current[AppStringKeys.NativeSharedFrameTimedOut], error);
        }
    }

    public async Task<byte[]> Paint(OfficeRegion area)
    {
        var target = await FrameViewport(area, null);
        try
        {
            var request = new { area.X, area.Y, area.Width, area.Height, area.PixelWidth, area.PixelHeight,
                frame = new { generation = target.Generation } };
            var result = await Status(rpc.CallRawAsync(RemoteEndpoint.OfficePreview.Paint, new { documentId = Id, request }, token));
            if (result.GetProperty("width").GetInt32() != area.PixelWidth || result.GetProperty("height").GetInt32() != area.PixelHeight)
                throw new InvalidDataException(AppStrings.Current[AppStringKeys.NativeSharedFrameSizeMismatch]);
            using var frame = await FirstFrame(target);
            return frame.IsPooled ? frame.Pixels.ToArray() : frame.Bgra;
        }
        finally { if (window == target) Retire(); }
    }

    private Task<JsonElement> StreamControl(FrameWindow target, bool enabled, CancellationToken ct) =>
        rpc.CallRawAsync(RemoteEndpoint.OfficePreview.Presentation, new { documentId = Id,
            control = new { action = "stream", enabled, target.StreamId, target.Generation } }, ct);

    /// <summary>Enable delivery after subscribing. The first frame may arrive before the RPC returns.</summary>
    public async Task<TextureFrame> StartStream(OfficeRegion area)
    {
        var target = await FrameViewport(area, Guid.NewGuid().ToString("N"));
        try
        {
            target.EnableSent = true;
            await Status(StreamControl(target, true, token));
            return await FirstFrame(target);
        }
        catch
        {
            if (window == target) await StopStream();
            throw;
        }
    }

    /// <summary>Continue on the caller's UI context, retaining only the latest unread frame.</summary>
    public async IAsyncEnumerable<TextureFrame> StreamFrames()
    {
        var target = window;
        if (target?.StreamId == null) yield break;
        while (await target.Reader.WaitToReadAsync(token))
        {
            await Task.Yield();
            if (target.Closed || token.IsCancellationRequested) yield break;
            if (target.Reader.TryRead(out var frame)) yield return frame;
        }
    }

    public async Task StopStream()
    {
        var target = window;
        Retire();
        if (target?.EnableSent == true)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await StreamControl(target, false, timeout.Token);
        }
    }

    public async Task Presentation(string action, OfficeRegion area, int part, bool enabled)
    {
        object control = action switch
        {
            "start" => new { action, area.PixelWidth, area.PixelHeight, part },
            "resize" => new { action, area.PixelWidth, area.PixelHeight },
            "pause" => new { action, paused = enabled },
            _ => new { action }
        };
        await Status(rpc.CallRawAsync(RemoteEndpoint.OfficePreview.Presentation, new { documentId = Id, control }, token));
    }

    public async Task Release()
    {
        try { await StopStream(); }
        finally
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await rpc.CallRawAsync(RemoteEndpoint.OfficePreview.Release, new { documentId = Id }, timeout.Token);
        }
    }
}
