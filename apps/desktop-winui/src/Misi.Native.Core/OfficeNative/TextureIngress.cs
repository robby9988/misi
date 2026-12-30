using Misi.Native.Core.Experience;
using Misi.Native.Core.Protocol;
using System.Buffers.Binary;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace Misi.Native.Core.OfficeNative;

/// <summary>Single Host DSTX v3 receiver. The Host owns each source until settlement.</summary>
[SupportedOSPlatform("windows")]
internal sealed class TextureIngress : IAsyncDisposable
{
    private const uint Magic = 0x44535458;
    private const uint Version = 3;
    private readonly CancellationTokenSource stop = new();
    private readonly TextureReader reader = new();
    private readonly Action<string> diagnostic;
    private readonly NamedPipeServerStream pipe;
    private readonly Task pump;
    private readonly TaskCompletionSource<int> host = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TextureIngressOptions Options { get; }
    public string Endpoint { get; }
    public string DirectoryPath { get; }
    public string? AdapterLuid => reader.AdapterLuid;

    public TextureIngress(string directory, Action<string> diagnostic)
    {
        this.diagnostic = diagnostic;
        DirectoryPath = directory;
        var name = "dsh-shared-texture-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        Endpoint = @"\\.\pipe\" + name;
        try
        {
            Options = new TextureIngressOptions(Endpoint, Environment.ProcessId, directory, reader.AdapterLuid);
            pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Message,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 65536, 65536);
        }
        catch
        {
            reader.Dispose();
            throw;
        }
        pump = AcceptAsync(stop.Token);
    }

    public void Bind(int pid) => host.TrySetResult(pid);

    private async Task AcceptAsync(CancellationToken token)
    {
        var pid = await host.Task.WaitAsync(token).ConfigureAwait(false);
        using var process = OpenProcess(0x0040, false, pid); // PROCESS_DUP_HANDLE
        if (process.IsInvalid) throw new IOException(AppStrings.Current[AppStringKeys.NativeCannotReadSharedDocumentHandle]);
        while (!token.IsCancellationRequested)
        {
            await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
            try
            {
                if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var client) || client != pid)
                    continue;
                var buffer = new byte[40 + 4096];
                while (true)
                {
                    int count = 0;
                    do
                    {
                        if (count == buffer.Length) throw new InvalidDataException();
                        int size = await pipe.ReadAsync(buffer.AsMemory(count), token).ConfigureAwait(false);
                        if (size == 0) throw new EndOfStreamException();
                        count += size;
                    } while (!pipe.IsMessageComplete);
                    await PresentAsync(process, buffer.AsMemory(0, count), token).ConfigureAwait(false);
                }
            }
            catch (EndOfStreamException) { /* Host dropped its last channel. */ }
            catch (Exception error) when (error is IOException or InvalidDataException)
            {
                diagnostic(AppStrings.Current[AppStringKeys.NativeOfficeChannelDisconnected] + error.GetType().Name);
            }
            finally
            {
                pipe.Disconnect();
            }
        }
    }

    private async Task PresentAsync(SafeProcessHandle process, ReadOnlyMemory<byte> message, CancellationToken token)
    {
        if (message.Length < 40 || BinaryPrimitives.ReadUInt32LittleEndian(message.Span) != Magic ||
            BinaryPrimitives.ReadUInt32LittleEndian(message.Span[4..]) != Version)
            throw new InvalidDataException();
        long id = BinaryPrimitives.ReadInt64LittleEndian(message.Span[8..]);
        if (id is < 1 or > 9007199254740991) throw new InvalidDataException();
        try
        {
            CopyFrame(process, message);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            diagnostic(AppStrings.Current[AppStringKeys.NativeOfficeTextureReadFailed] + error.GetType().Name + " " + error.HResult);
            await ReplyAsync(id, 2, token).ConfigureAwait(false);
            return;
        }
        await ReplyAsync(id, 1, token).ConfigureAwait(false);
        await ReplyAsync(id, 3, token).ConfigureAwait(false);
    }

    private void CopyFrame(SafeProcessHandle process, ReadOnlyMemory<byte> message)
    {
        var header = message.Span;
        var source = (nint)BinaryPrimitives.ReadInt64LittleEndian(header[16..]);
        int width = BinaryPrimitives.ReadInt32LittleEndian(header[24..]);
        int height = BinaryPrimitives.ReadInt32LittleEndian(header[28..]);
        if (source == 0 || width is < 1 or > 8192 || height is < 1 or > 8192 ||
            BinaryPrimitives.ReadUInt32LittleEndian(header[32..]) > 1 ||
            BinaryPrimitives.ReadUInt32LittleEndian(header[36..]) != message.Length - 40)
            throw new InvalidDataException();
        using var doc = JsonDocument.Parse(message[40..]);
        var data = doc.RootElement;
        if (data.GetProperty("width").GetInt32() != width || data.GetProperty("height").GetInt32() != height)
            throw new InvalidDataException();

        var rx = data.GetProperty("rx").GetString()!;
        var receiver = TextureFrames.ReceiverInfo(rx);
        if (receiver is null) return; // The view closed while its producer was painting.
        var (receive, acceptsPooled) = receiver.Value;
        var connection = data.GetProperty("connectionId").GetInt64().ToString(System.Globalization.CultureInfo.InvariantCulture);
        var request = data.GetProperty("requestId").GetString()!;
        long frame = data.GetProperty("frameId").GetInt64();
        long generation = data.GetProperty("generation").GetInt64();
        long revision = data.GetProperty("revision").GetInt64();
        if (!DuplicateHandle(process, source, new IntPtr(-1), out var copy, 0, false, 2))
            throw new IOException(AppStrings.Current[AppStringKeys.NativeInvalidSharedHandle]);
        if (acceptsPooled)
        {
            PooledFramePixels pooled;
            using (copy)
            {
                // A buffered message can outlive its sender. Check after duplication, before import.
                if (NtQueryInformationFile(pipe.SafePipeHandle, out _, out var info, 40, 24) != 0 || info.State != 3)
                    throw new IOException(AppStrings.Current[AppStringKeys.NativeSharedChannelClosed]);
                pooled = reader.ReadPooled(copy.DangerousGetHandle(), width, height, header[32] == 1);
            }
            var textureFrame = TextureFrame.FromPooled(rx, connection, request, frame, generation, revision, width, height, pooled);
            try
            {
                receive(textureFrame);
            }
            catch
            {
                textureFrame.Dispose();
                throw;
            }
        }
        else
        {
            byte[] pixels;
            using (copy)
            {
                // A buffered message can outlive its sender. Check after duplication, before import.
                if (NtQueryInformationFile(pipe.SafePipeHandle, out _, out var info, 40, 24) != 0 || info.State != 3)
                    throw new IOException(AppStrings.Current[AppStringKeys.NativeSharedChannelClosed]);
                pixels = reader.Read(copy.DangerousGetHandle(), width, height, header[32] == 1);
            }
            receive(new TextureFrame(rx, connection, request, frame, generation, revision, width, height, pixels));
        }
    }

    private async Task ReplyAsync(long id, uint kind, CancellationToken token)
    {
        var reply = new byte[24];
        BinaryPrimitives.WriteUInt32LittleEndian(reply, Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(4), Version);
        BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(8), kind);
        if (kind == 2) reply[12] = 1; // Delivery failed, no reference kept.
        BinaryPrimitives.WriteInt64LittleEndian(reply.AsSpan(16), id);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        try { await pipe.WriteAsync(reply, deadline.Token).ConfigureAwait(false); }
        catch (OperationCanceledException error) when (!token.IsCancellationRequested)
        {
            throw new IOException(AppStrings.Current[AppStringKeys.NativeFrameAcknowledgementTimedOut], error);
        }
    }

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        try { await pump.ConfigureAwait(false); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { /* Normal shutdown. */ }
        catch (IOException error) { diagnostic(error.Message); }
        finally
        {
            pipe.Dispose();
            reader.Dispose();
            stop.Dispose();
        }
    }

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct PipeInfo { [FieldOffset(32)] public uint State; }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatus { public IntPtr Status; public UIntPtr Information; }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationFile(SafePipeHandle pipe, out IoStatus status,
        out PipeInfo information, int length, int informationClass);
    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int pid);
    [DllImport("kernel32.dll")]
    private static extern SafeProcessHandle OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll")]
    private static extern bool DuplicateHandle(SafeProcessHandle process, IntPtr source, IntPtr target,
        out SafeFileHandle copy, int access, bool inherit, int options);
}
