using System.Buffers;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Misi.Native.Core.Parity;
using Misi.Native.Core.Host;

namespace Misi.Native.Core.Protocol;

public sealed record MuxStreamItem(JsonElement Value);

/// <summary>
/// Reusable UTF-8 WebSocket frame buffer that releases oversized LOH backing arrays
/// after large frames so steady-state memory stays bounded.
/// </summary>
internal sealed class MuxReceiveBuffer
{
    internal const int InitialCapacity = 16 * 1024;
    internal const int ShrinkThresholdBytes = 256 * 1024;

    private ArrayBufferWriter<byte> _writer = new(InitialCapacity);

    public int Capacity => _writer.Capacity;
    public int WrittenCount => _writer.WrittenCount;
    public ReadOnlyMemory<byte> WrittenMemory => _writer.WrittenMemory;

    public Memory<byte> GetMemory(int sizeHint = InitialCapacity) => _writer.GetMemory(sizeHint);
    public void Advance(int count) => _writer.Advance(count);

    /// <summary>Resets for the next frame, shrinking back to <see cref="InitialCapacity"/> if capacity exceeded <see cref="ShrinkThresholdBytes"/>.</summary>
    public void ResetOrShrink()
    {
        if (_writer.Capacity > ShrinkThresholdBytes)
        {
            _writer = new ArrayBufferWriter<byte>(InitialCapacity);
        }
        else
        {
            _writer.ResetWrittenCount();
        }
    }
}

/// <summary>
/// Logical stream handle over the shared /api/remote.mux WebSocket connection.
/// Supports downlink iteration, uplink sends (for bidirectional streams such as terminal/attach),
/// and cooperative cancellation.
/// </summary>
public sealed class MuxStreamHandle : IAsyncDisposable
{
    internal const int DefaultStreamCapacity = 4096;

    private readonly RemoteMuxClient _owner;
    private readonly Channel<MuxStreamItem> _channel;
    private readonly bool _failFastOnFull;
    private int _closed;

    public string StreamId { get; }
    public string Endpoint { get; }
    public ChannelReader<MuxStreamItem> Reader => _channel.Reader;
    internal int Capacity { get; }

    internal MuxStreamHandle(RemoteMuxClient owner, string streamId, string endpoint, int capacity = DefaultStreamCapacity)
    {
        _owner = owner;
        StreamId = streamId;
        Endpoint = endpoint;
        Capacity = capacity;
        _failFastOnFull = endpoint == RemoteEndpoint.Session.Follow.Name;
        _channel = Channel.CreateBounded<MuxStreamItem>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleWriter = true,
            SingleReader = false,
        });
    }

    internal void PushItem(JsonElement value)
    {
        if (!_channel.Writer.TryWrite(new MuxStreamItem(value)))
        {
            if (_failFastOnFull)
            {
                // A slow transcript reopens from the Host snapshot without blocking unrelated streams.
                Complete(new InvalidDataException("Session follow backlog exceeded."));
            }
            else
            {
                Complete(new InvalidDataException($"Stream {Endpoint} backlog exceeded."));
            }
        }
    }

    internal ValueTask PushItemAsync(JsonElement value, CancellationToken ct)
    {
        var item = new MuxStreamItem(value);
        if (_channel.Writer.TryWrite(item))
        {
            return ValueTask.CompletedTask;
        }
        if (_failFastOnFull)
        {
            // A slow transcript reopens from the Host snapshot without blocking unrelated streams.
            Complete(new InvalidDataException("Session follow backlog exceeded."));
            return ValueTask.CompletedTask;
        }
        return WriteWithBackpressureAsync(item, ct);
    }

    private async ValueTask WriteWithBackpressureAsync(MuxStreamItem item, CancellationToken ct)
    {
        try
        {
            await _channel.Writer.WriteAsync(item, ct).ConfigureAwait(false);
        }
        catch (ChannelClosedException)
        {
            // Stream closed concurrently while applying backpressure.
        }
    }

    internal void Complete(Exception? error = null)
    {
        if (error is not null)
        {
            _channel.Writer.TryComplete(error);
        }
        else
        {
            _channel.Writer.TryComplete();
        }
    }

    public Task SendUplinkAsync(object? value, CancellationToken ct = default)
    {
        return _owner.SendUtf8FrameAsync(RemoteMuxClient.SerializeItemFrameUtf8(StreamId, value), ct);
    }

    public Task EndUplinkAsync(CancellationToken ct = default)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new MuxEndFrame("end", StreamId), MisiJsonContext.Default.MuxEndFrame);
        return _owner.SendUtf8FrameAsync(bytes, ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;
        _owner.RemoveStream(StreamId);
        Complete();
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new MuxCancelFrame("cancel", StreamId), MisiJsonContext.Default.MuxCancelFrame);
            await _owner.SendUtf8FrameAsync(bytes, CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // Socket may already be closed during teardown.
        }
    }
}

public sealed record RemoteEventReady(string ClientId, string HostHome);

public sealed record RemoteWaterfallRequest(string EventName, string EventId, string AgentId, JsonElement Request)
{
    public bool IsQuestion => EventName == "user-questions/request";
}

/// <summary>
/// Multiplexed WebSocket client for /api/remote.mux.
/// Establishes the $events generation stream and multiplexes logical streams on one socket.
/// </summary>
public sealed class RemoteMuxClient : IAsyncDisposable
{
    internal static readonly TimeSpan LoopbackKeepAliveInterval = TimeSpan.FromSeconds(60);

    private readonly Uri _wsUri;
    private readonly string _cookieHeader;
    private readonly ConcurrentDictionary<string, MuxStreamHandle> _streams = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly CancellationTokenSource _lifetimeCts = new();
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private ClientWebSocket? _socket;
    private Task? _receiveTask;
    private Task? _eventsTask;
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private int _disposed;

    public bool IsConnected => _socket?.State == WebSocketState.Open;
    public RemoteEventReady? ReadyInfo { get; private set; }

    public event Action<RemoteEventReady>? ReadyReceived;
    public event Action<string, JsonElement>? BroadcastEventReceived;
    public event Action<RemoteWaterfallRequest>? WaterfallRequested;
    public event Action<string>? WaterfallCancelled;
    public event Action<Exception?>? Disconnected;

    public RemoteMuxClient(Uri baseHttpUri, string desktopSecret)
    {
        HostAttachSecurity.ValidateUri(baseHttpUri);
        var builder = new UriBuilder(baseHttpUri)
        {
            Scheme = baseHttpUri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ? "wss" : "ws",
            Path = "/api/remote.mux",
            Query = string.Empty,
        };
        _wsUri = builder.Uri;
        _cookieHeader = $"{HostSecret.CookieName}={desktopSecret}";
    }

    public async Task<RemoteEventReady> ConnectAsync(CancellationToken ct = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetimeCts.Token);
        await _connectLock.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            if (IsConnected && ReadyInfo is not null) return ReadyInfo;
            if (_receiveTask is not null) await _receiveTask.ConfigureAwait(false);
            if (_eventsTask is not null) await _eventsTask.ConfigureAwait(false);
            _socket?.Dispose();
            ReadyInfo = null;
            return await OpenSocketAsync(linked.Token).ConfigureAwait(false);
        }
        catch
        {
            _socket?.Abort();
            throw;
        }
        finally { _connectLock.Release(); }
    }

    private async Task<RemoteEventReady> OpenSocketAsync(CancellationToken ct)
    {
        var ws = new ClientWebSocket();
        _socket = ws;
        ws.Options.Proxy = null;
        ws.Options.SetRequestHeader("Cookie", _cookieHeader);
        ws.Options.KeepAliveInterval = LoopbackKeepAliveInterval;
        await ws.ConnectAsync(_wsUri, ct).ConfigureAwait(false);

        _receiveTask = ReceiveLoopAsync(ws, _lifetimeCts.Token);

        var readyTcs = new TaskCompletionSource<RemoteEventReady>(TaskCreationOptions.RunContinuationsAsynchronously);
        var eventsStream = await OpenStreamAsync(RemoteEndpoint.Events, null, ct).ConfigureAwait(false);
        _eventsTask = PumpEventsAsync(eventsStream, readyTcs, _lifetimeCts.Token);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));
        return await readyTcs.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
    }

    public async Task<MuxStreamHandle> OpenStreamAsync(RemoteEndpoint target, object? args, CancellationToken ct = default)
    {
        var endpoint = target.RequireMode(ParityMethodMode.Stream);
        var streamId = Guid.NewGuid().ToString("N");
        var handle = new MuxStreamHandle(this, streamId, endpoint);
        if (!_streams.TryAdd(streamId, handle))
        {
            throw new InvalidOperationException($"Duplicate stream id {streamId}");
        }

        try
        {
            await SendUtf8FrameAsync(SerializeOpenFrameUtf8(streamId, endpoint, args), ct).ConfigureAwait(false);
            return handle;
        }
        catch
        {
            _streams.TryRemove(streamId, out _);
            handle.Complete();
            throw;
        }
    }

    internal MuxStreamHandle RegisterStreamForTesting(string streamId, string endpoint, int capacity = MuxStreamHandle.DefaultStreamCapacity)
    {
        var handle = new MuxStreamHandle(this, streamId, endpoint, capacity);
        _streams[streamId] = handle;
        return handle;
    }

    internal void RemoveStream(string streamId) => _streams.TryRemove(streamId, out _);

    internal static byte[] SerializeOpenFrameUtf8(string streamId, string endpoint, object? args)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("type"u8, "open"u8);
            writer.WriteString("streamId"u8, streamId);
            writer.WriteString("endpoint"u8, endpoint);
            writer.WritePropertyName("payload"u8);
            writer.WriteStartObject();
            writer.WritePropertyName("args"u8);
            if (args is null)
            {
                writer.WriteStartObject();
                writer.WriteEndObject();
            }
            else if (args is JsonElement element)
            {
                element.WriteTo(writer);
            }
            else
            {
                JsonSerializer.Serialize(writer, args, args.GetType(), JsonOptions);
            }
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }

    internal static byte[] SerializeItemFrameUtf8(string streamId, object? value)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("type"u8, "item"u8);
            writer.WriteString("streamId"u8, streamId);
            writer.WritePropertyName("value"u8);
            if (value is null)
            {
                writer.WriteNullValue();
            }
            else if (value is JsonElement element)
            {
                element.WriteTo(writer);
            }
            else
            {
                JsonSerializer.Serialize(writer, value, value.GetType(), JsonOptions);
            }
            writer.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }

    internal Task SendFrameAsync(object frame, CancellationToken ct) =>
        SendUtf8FrameAsync(JsonSerializer.SerializeToUtf8Bytes(frame, JsonOptions), ct);

    internal async Task SendUtf8FrameAsync(byte[] bytes, CancellationToken ct)
    {
        var ws = _socket;
        if (ws is null || ws.State != WebSocketState.Open)
        {
            throw new RemoteError("gateway/carrier-lost", "Remote mux WebSocket is not connected.");
        }

        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (ws.State != WebSocketState.Open)
            {
                throw new RemoteError("gateway/carrier-lost", "Remote mux WebSocket closed before send.");
            }
            await ws.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct).ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private async Task PumpEventsAsync(MuxStreamHandle stream, TaskCompletionSource<RemoteEventReady> readyTcs, CancellationToken ct)
    {
        try
        {
            await foreach (var item in stream.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                var frame = item.Value;
                if (frame.ValueKind != JsonValueKind.Object || !frame.TryGetProperty("type", out var typeProp))
                {
                    continue;
                }

                switch (typeProp.GetString())
                {
                    case "ready":
                    {
                        var clientId = frame.TryGetProperty("clientId", out var cid) ? cid.GetString() ?? "" : "";
                        var home = frame.TryGetProperty("host", out var h) && h.TryGetProperty("home", out var hp)
                            ? hp.GetString() ?? ""
                            : "";
                        var ready = new RemoteEventReady(clientId, home);
                        ReadyInfo = ready;
                        readyTcs.TrySetResult(ready);
                        ReadyReceived?.Invoke(ready);
                        break;
                    }
                    case "emit":
                    {
                        var evtName = frame.TryGetProperty("event", out var en) ? en.GetString() ?? "" : "";
                        var args = frame.TryGetProperty("args", out var a) ? a.Clone() : default;
                        BroadcastEventReceived?.Invoke(evtName, args);
                        break;
                    }
                    case "waterfall":
                    {
                        var evtName = frame.TryGetProperty("event", out var en) ? en.GetString() ?? "" : "";
                        var evtId = frame.TryGetProperty("eventId", out var eid) ? eid.GetString() ?? "" : "";
                        var agentId = frame.TryGetProperty("agentId", out var aid) ? aid.GetString() ?? "" : "";
                        var req = frame.TryGetProperty("request", out var r) ? r.Clone() : default;
                        WaterfallRequested?.Invoke(new RemoteWaterfallRequest(evtName, evtId, agentId, req));
                        break;
                    }
                    case "cancel":
                    {
                        var evtId = frame.TryGetProperty("eventId", out var eid) ? eid.GetString() ?? "" : "";
                        WaterfallCancelled?.Invoke(evtId);
                        break;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            readyTcs.TrySetException(ex);
        }
        finally
        {
            readyTcs.TrySetException(new RemoteError("gateway/carrier-lost", "Remote events stopped."));
            if (!ct.IsCancellationRequested) _socket?.Abort();
        }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var receiveBuffer = new MuxReceiveBuffer();
        Exception? disconnectReason = null;

        try
        {
            while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                receiveBuffer.ResetOrShrink();
                ValueWebSocketReceiveResult result;
                do
                {
                    var memory = receiveBuffer.GetMemory(MuxReceiveBuffer.InitialCapacity);
                    result = await ws.ReceiveAsync(memory, ct).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        return;
                    }
                    receiveBuffer.Advance(result.Count);
                } while (!result.EndOfMessage);

                if (result.MessageType == WebSocketMessageType.Text)
                {
                    await DispatchServerUtf8Async(receiveBuffer.WrittenMemory, ct).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown
        }
        catch (Exception ex)
        {
            disconnectReason = ex;
        }
        finally
        {
            ws.Abort();
            ReadyInfo = null;
            var err = disconnectReason ?? new RemoteError("gateway/carrier-lost", "Remote mux connection closed.");
            foreach (var kv in _streams)
            {
                if (_streams.TryRemove(kv.Key, out var stream))
                {
                    stream.Complete(err);
                }
            }
            Disconnected?.Invoke(disconnectReason);
        }
    }

    public void DispatchServerText(string text)
    {
        using var doc = JsonDocument.Parse(text);
        DispatchServerRoot(doc.RootElement);
    }

    /// <summary>Parses and dispatches one UTF-8 mux frame without allocating a UTF-16 intermediate string.</summary>
    public void DispatchServerUtf8(ReadOnlyMemory<byte> utf8Json)
    {
        using var doc = JsonDocument.Parse(utf8Json);
        DispatchServerRoot(doc.RootElement);
    }

    internal async ValueTask DispatchServerUtf8Async(ReadOnlyMemory<byte> utf8Json, CancellationToken ct)
    {
        MuxStreamHandle? itemStream = null;
        JsonElement itemValue = default;

        using (var doc = JsonDocument.Parse(utf8Json))
        {
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var typeProp) || !root.TryGetProperty("streamId", out var idProp))
            {
                return;
            }

            var streamId = idProp.GetString();
            if (string.IsNullOrEmpty(streamId) || !_streams.TryGetValue(streamId, out var stream))
            {
                return;
            }

            switch (typeProp.GetString())
            {
                case "item":
                    itemStream = stream;
                    itemValue = root.TryGetProperty("value", out var v) ? v.Clone() : default;
                    break;
                case "end":
                    _streams.TryRemove(streamId, out _);
                    stream.Complete();
                    return;
                case "error":
                    _streams.TryRemove(streamId, out _);
                    var error = root.TryGetProperty("error", out var errProp)
                        ? RemoteError.FromJson(errProp)
                        : new RemoteError("gateway/internal", "Remote stream error.");
                    stream.Complete(error);
                    return;
            }
        }

        if (itemStream is not null)
        {
            await itemStream.PushItemAsync(itemValue, ct).ConfigureAwait(false);
        }
    }

    private void DispatchServerRoot(JsonElement root)
    {
        if (!root.TryGetProperty("type", out var typeProp) || !root.TryGetProperty("streamId", out var idProp))
        {
            return;
        }

        var streamId = idProp.GetString();
        if (string.IsNullOrEmpty(streamId) || !_streams.TryGetValue(streamId, out var stream))
        {
            return;
        }

        switch (typeProp.GetString())
        {
            case "item":
                var value = root.TryGetProperty("value", out var v) ? v.Clone() : default;
                stream.PushItem(value);
                break;
            case "end":
                _streams.TryRemove(streamId, out _);
                stream.Complete();
                break;
            case "error":
                _streams.TryRemove(streamId, out _);
                var error = root.TryGetProperty("error", out var errProp)
                    ? RemoteError.FromJson(errProp)
                    : new RemoteError("gateway/internal", "Remote stream error.");
                stream.Complete(error);
                break;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await _lifetimeCts.CancelAsync().ConfigureAwait(false);

        if (_socket is not null)
        {
            try
            {
                if (_socket.State == WebSocketState.Open)
                {
                    using var closeCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Client shutdown", closeCts.Token).ConfigureAwait(false);
                }
            }
            catch
            {
                // Ignore teardown races
            }
            _socket.Dispose();
            _socket = null;
        }

        if (_receiveTask is not null)
        {
            try { await _receiveTask.ConfigureAwait(false); } catch { }
        }

        if (_eventsTask is not null) await _eventsTask.ConfigureAwait(false);
        _sendLock.Dispose();
        _lifetimeCts.Dispose();
    }
}
