using System.Text;
using System.Text.Json;
using Misi.Native.Core.Parity;
using Misi.Native.Core.Protocol;

namespace Misi.Native.Core.Terminal;

/// <summary>One UI-context attachment. The owning window retains the shell identity across detach.</summary>
public sealed class TerminalAttachment(RemoteMuxClient mux, DshRpcClient rpc, string sessionId, string terminalId, string? shellPath = null)
    : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly Queue<(object Command, int Bytes, int Input)> _pending = new();
    private MuxStreamHandle? _stream;
    private Task? _reader;
    private Task _send = Task.CompletedTask;
    private long _output = -1, _sequence, _ack;
    private int _inputLimit, _bufferLimit, _frameLimit = int.MaxValue, _queuedBytes, _inputBytes;
    private int _maxCols, _maxRows;
    private (int Cols, int Rows) _desired, _requested;
    private bool _disposed;
    public TerminalGrid? Screen { get; private set; }
    public bool Writable { get; private set; }
    public string Status { get; private set; } = "Connecting…";
    public bool Exited { get; private set; }
    public event Action? Changed;

    public Task RunAsync(int cols, int rows)
    {
        if (_reader != null || _disposed) throw new InvalidOperationException("Attachment already used.");
        _desired = (cols, rows);
        return _reader = ReadAsync();
    }

    private async Task ReadAsync()
    {
        try
        {
            var limits = await rpc.CallRawAsync(RemoteEndpoint.Terminal.Environment, new { agentId = sessionId }, _stop.Token);
            _maxCols = Math.Min(1000, limits.GetProperty("maxCols").GetInt32());
            _maxRows = Math.Min(500, limits.GetProperty("maxRows").GetInt32());
            _inputLimit = limits.GetProperty("maxInputBytes").GetInt32();
            _bufferLimit = limits.GetProperty("maxBufferedBytes").GetInt32();
            var size = Size();
            // Join creation before teardown so a late commit cannot outlive terminal/close.
            object request = shellPath == null
                ? new { id = terminalId, cols = size.Cols, rows = size.Rows }
                : new { id = terminalId, cols = size.Cols, rows = size.Rows, shellPath };
            await rpc.CallRawAsync(RemoteEndpoint.Terminal.Create, new
            {
                agentId = sessionId,
                request,
            });
            _stop.Token.ThrowIfCancellationRequested();
            await using var hold = await mux.OpenStreamAsync(RemoteEndpoint.Terminal.Retain, new { sessionId, id = terminalId });
            var retained = await hold.Reader.ReadAsync(_stop.Token);
            if (retained.Value.GetProperty("type").GetString() != "retained") throw new InvalidDataException();
            await using var stream = await mux.OpenStreamAsync(RemoteEndpoint.Terminal.Attach, new { agentId = sessionId, id = terminalId });
            _stream = stream;
            int count = 0;
            await foreach (var item in stream.Reader.ReadAllAsync(_stop.Token))
            {
                _stop.Token.ThrowIfCancellationRequested();
                Apply(item.Value);
                Changed?.Invoke();
                if (++count % 32 == 0) await Task.Yield();
            }
            if (!Exited) Status = "Disconnected";
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            // The owner detached or the send path already reported a failure.
        }
        catch (Exception error)
        {
            Status = error is RemoteError remote ? remote.Code : "PTY connection or protocol error";
        }
        finally
        {
            Writable = false;
            _stream = null;
            if (!_disposed) Changed?.Invoke();
        }
    }

    private (int Cols, int Rows) Size() =>
        (Math.Clamp(_desired.Cols, 2, _maxCols), Math.Clamp(_desired.Rows, 1, _maxRows));

    private void Apply(JsonElement frame)
    {
        string? type = frame.GetProperty("type").GetString();
        if ((Screen == null) != (type == "snapshot")) throw new InvalidDataException();
        switch (type)
        {
            case "snapshot":
            case "state":
                var info = frame.GetProperty("info");
                int cols = info.GetProperty("cols").GetInt32(), rows = info.GetProperty("rows").GetInt32();
                if (type == "snapshot")
                {
                    _output = frame.GetProperty("sequence").GetInt64();
                    if (frame.TryGetProperty("inputWindow", out var window))
                        _frameLimit = window.GetProperty("maxBytes").GetInt32();
                    Screen = new(cols, rows);
                    Screen.Feed(frame.GetProperty("screen").GetString()!);
                    _requested = (cols, rows);
                }
                else Screen!.Resize(cols, rows);
                Exited = info.GetProperty("state").GetString() != "running";
                Writable = !Exited && frame.GetProperty("writable").GetBoolean();
                Status = Exited ? info.GetProperty("state").GetString()! : Writable ? "" : "Read only";
                if (!Writable) DropUnsent();
                else RequestSize();
                break;
            case "output":
                if (frame.GetProperty("sequence").GetInt64() != ++_output) throw new InvalidDataException();
                Screen!.Feed(frame.GetProperty("data").GetString()!);
                break;
            case "ack":
                if (_pending.Count == 0 || frame.GetProperty("sequence").GetInt64() != ++_ack)
                    throw new InvalidDataException();
                var sent = _pending.Dequeue();
                _queuedBytes -= sent.Bytes;
                _inputBytes -= sent.Input;
                if (frame.TryGetProperty("refusal", out var refusal))
                {
                    Status = refusal.GetString()!;
                    Writable = false;
                    DropUnsent();
                }
                else if (_pending.Count > 0 && Writable) _send = SendAsync(_pending.Peek().Command);
                break;
            default: throw new InvalidDataException();
        }
    }

    private void DropUnsent()
    {
        if (_pending.Count == 0) return;
        var sent = _pending.Peek();
        _pending.Clear();
        _pending.Enqueue(sent);
        _sequence = _ack + 1;
        _queuedBytes = sent.Bytes;
        _inputBytes = sent.Input;
    }

    public void Resize(int cols, int rows)
    {
        _desired = (cols, rows);
        if (Writable) RequestSize();
    }

    private void RequestSize()
    {
        var size = Size();
        if (size != _requested && Enqueue(new { type = "resize", sequence = _sequence + 1, cols = size.Cols, rows = size.Rows }, 0))
            _requested = size;
    }

    public bool Write(string data)
    {
        if (!Writable || data.Length == 0) return false;
        return Enqueue(new { type = "write", sequence = _sequence + 1, data, typed = true }, Encoding.UTF8.GetByteCount(data));
    }

    private bool Enqueue(object command, int input)
    {
        if (_stream == null || _disposed || !Writable) return false;
        int bytes = JsonSerializer.SerializeToUtf8Bytes(new { type = "item", streamId = _stream.StreamId, value = command }).Length;
        if (input > _inputLimit - _inputBytes || bytes > _bufferLimit - _queuedBytes || bytes > _frameLimit)
        {
            Status = "PTY input limit reached";
            Changed?.Invoke();
            return false;
        }
        Status = "";
        _sequence++;
        _queuedBytes += bytes;
        _inputBytes += input;
        _pending.Enqueue((command, bytes, input));
        // One outstanding command respects even a single-frame carrier window.
        if (_pending.Count == 1) _send = SendAsync(command);
        return true;
    }

    private async Task SendAsync(object command)
    {
        try { await _stream!.SendUplinkAsync(command); }
        catch (Exception error)
        {
            Status = error is RemoteError remote ? remote.Code : "PTY send failed";
            Writable = false;
            _stop.Cancel();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        Writable = false;
        _stop.Cancel();
        if (_reader != null) await _reader;
        await _send;
        _stop.Dispose();
    }

    public static Task CloseAsync(DshRpcClient rpc, string sessionId, string terminalId) =>
        rpc.CallRawAsync(RemoteEndpoint.Terminal.Close, new { agentId = sessionId, id = terminalId });
}
