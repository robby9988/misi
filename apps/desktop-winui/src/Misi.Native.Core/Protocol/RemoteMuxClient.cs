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
/// Logical stream handle over the shared /api/remote.mux WebSocket connection.
/// Supports downlink iteration, uplink sends (for bidirectional streams such as terminal/attach),
/// and cooperative cancellation.
/// </summary>
public sealed class MuxStreamHandle : IAsyncDisposable
{
    private readonly RemoteMuxClient _owner;
    private readonly Channel<MuxStreamItem> _channel;
    private int _closed;

    public string StreamId { get; }
    public string Endpoint { get; }
    public ChannelReader<MuxStreamItem> Reader => _channel.Reader;

    internal MuxStreamHandle(RemoteMuxClient owner, string streamId, string endpoint)
    {
        _owner = owner;
        StreamId = streamId;
        Endpoint = endpoint;
        _channel = endpoint == RemoteEndpoint.Session.Follow.Name
            ? Channel.CreateBounded<MuxStreamItem>(4096)
            : Channel.CreateUnbounded<MuxStreamItem>();
    }

    internal void PushItem(JsonElement value)
    {
        if (!_channel.Writer.TryWrite(new MuxStreamItem(value)))
        {
            // A slow transcript reopens from the Host snapshot without blocking unrelated streams.
            Complete(new InvalidDataException("Session follow backlog exceeded."));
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
        return _owner.SendFrameAsync(new { type = "item", streamId = StreamId, value }, ct);
    }

    public Task EndUplinkAsync(CancellationToken ct = default)
    {
        return _owner.SendFrameAsync(new { type = "end", streamId = StreamId }, ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;
        _owner.RemoveStream(StreamId);
        Complete();
        try
        {
            await _owner.SendFrameAsync(new { type = "cancel", streamId = StreamId }, CancellationToken.None).ConfigureAwait(false);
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
        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(10);
        await ws.ConnectAsync(_wsUri, ct).ConfigureAwait(false);

        _receiveTask = ReceiveLoopAsync(ws, _lifetimeCts.Token);

        var readyTcs = new TaskCompletionSource<RemoteEventReady>(TaskCreationOptions.RunContinuationsAsynchronously);
        var eventsStream = await OpenStreamAsync(RemoteEndpoint.Events, new { }, ct).ConfigureAwait(false);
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
            await SendFrameAsync(new
            {
                type = "open",
                streamId,
                endpoint,
                payload = new { args = args ?? new { } },
            }, ct).ConfigureAwait(false);
            return handle;
        }
        catch
        {
            _streams.TryRemove(streamId, out _);
            handle.Complete();
            throw;
        }
    }

    internal void RemoveStream(string streamId) => _streams.TryRemove(streamId, out _);

    internal async Task SendFrameAsync(object frame, CancellationToken ct)
    {
        var ws = _socket;
        if (ws is null || ws.State != WebSocketState.Open)
        {
            throw new RemoteError("gateway/carrier-lost", "Remote mux WebSocket is not connected.");
        }

        var bytes = JsonSerializer.SerializeToUtf8Bytes(frame, JsonOptions);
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
        var buffer = new byte[16 * 1024];
        using var messageStream = new MemoryStream();
        Exception? disconnectReason = null;

        try
        {
            while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                messageStream.SetLength(0);
                WebSocketReceiveResult result;
                do
                {
                    result = await ws.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        return;
                    }
                    messageStream.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);

                if (result.MessageType == WebSocketMessageType.Text)
                {
                    DispatchServerText(Encoding.UTF8.GetString(messageStream.GetBuffer(), 0, (int)messageStream.Length));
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
