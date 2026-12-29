using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using Misi.Native.Core.SystemIntegration;

namespace Misi.Native.App.SystemIntegration;

/// <summary>
/// Per-user single-instance coordinator using a session-local Mutex and a CurrentUserOnly
/// named pipe for forwarding activation and <c>misi://</c> deep links to the primary instance.
/// </summary>
public sealed class SingleInstanceService : IDisposable
{
    private readonly string _pipeName;
    private readonly Mutex? _mutex;
    private readonly CancellationTokenSource _cts = new();
    private Task? _serverTask;
    private int _disposed;

    public bool IsPrimaryInstance { get; }
    public event Action<SingleInstanceMessage>? MessageReceived;

    private SingleInstanceService(string pipeName, Mutex? mutex, bool isPrimary)
    {
        _pipeName = pipeName;
        _mutex = mutex;
        IsPrimaryInstance = isPrimary;
    }

    public static SingleInstanceService TryAcquire(string? profileDir, string? initialDeepLink)
    {
        var mutexName = SingleInstanceProtocol.GetMutexName(profileDir);
        var pipeName = SingleInstanceProtocol.GetPipeName(profileDir);

        Mutex? mutex = null;
        bool createdNew;
        try
        {
            mutex = new Mutex(initiallyOwned: true, name: mutexName, out createdNew);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"SingleInstance mutex acquisition failed: {ex.GetType().Name}");
            mutex?.Dispose();
            // Fail open as primary if OS mutex creation is unavailable in a restricted sandbox.
            return new SingleInstanceService(pipeName, null, isPrimary: true);
        }

        if (createdNew)
        {
            var service = new SingleInstanceService(pipeName, mutex, isPrimary: true);
            service.StartServer();
            return service;
        }

        mutex.Dispose();
        TryForwardToPrimary(pipeName, initialDeepLink);
        return new SingleInstanceService(pipeName, null, isPrimary: false);
    }

    private static void TryForwardToPrimary(string pipeName, string? initialDeepLink)
    {
        SingleInstanceMessage message;
        if (DeepLinkRouter.TryParse(initialDeepLink, out var route, out _) && route is not null)
        {
            message = new SingleInstanceMessage(SingleInstanceCommandKind.OpenDeepLink, route.NormalizedUri, DateTimeOffset.UtcNow);
        }
        else
        {
            message = new SingleInstanceMessage(SingleInstanceCommandKind.Activate, null, DateTimeOffset.UtcNow);
        }

        try
        {
            var payload = SingleInstanceProtocol.Serialize(message) + "\n";
            var bytes = Encoding.UTF8.GetBytes(payload);
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(1500);
            client.Write(bytes, 0, bytes.Length);
            client.Flush();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"SingleInstance forward failed: {ex.GetType().Name}");
        }
    }

    private void StartServer()
    {
        _serverTask = Task.Run(() => RunServerLoopAsync(_cts.Token));
    }

    private async Task RunServerLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.In,
                    maxNumberOfServerInstances: 1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                var raw = await ReadBoundedLineAsync(server, SingleInstanceProtocol.MaxPayloadBytes, ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(raw)
                    && SingleInstanceProtocol.TryDeserialize(raw, out var message, out _)
                    && message is not null)
                {
                    try
                    {
                        MessageReceived?.Invoke(message);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"SingleInstance MessageReceived handler failed: {ex.GetType().Name}");
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"SingleInstance pipe server error: {ex.GetType().Name}");
                try { await Task.Delay(200, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
            finally
            {
                if (server is not null)
                {
                    try { server.Dispose(); } catch { }
                }
            }
        }
    }

    private static async Task<string?> ReadBoundedLineAsync(Stream stream, int maxBytes, CancellationToken ct)
    {
        var buffer = new byte[Math.Min(maxBytes + 1, 4097)];
        var total = 0;
        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        readCts.CancelAfter(TimeSpan.FromSeconds(2));

        while (total < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), readCts.Token).ConfigureAwait(false);
            if (n == 0) break;
            var newlineIndex = Array.IndexOf(buffer, (byte)'\n', total, n);
            if (newlineIndex >= 0)
            {
                total = newlineIndex;
                break;
            }
            total += n;
            if (total > maxBytes)
            {
                return null;
            }
        }

        if (total == 0) return null;
        if (buffer[total - 1] == (byte)'\r') total--;
        return Encoding.UTF8.GetString(buffer, 0, total);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { _cts.Cancel(); } catch { }
        try { _serverTask?.Wait(TimeSpan.FromMilliseconds(500)); } catch { }
        _cts.Dispose();
        if (_mutex is not null)
        {
            try { _mutex.ReleaseMutex(); } catch { }
            _mutex.Dispose();
        }
    }
}
