using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text.Json;
using Misi.Native.Core.OfficeNative;
using Misi.Native.Core.Protocol;
using Xunit;

namespace Misi.Native.Tests;

public partial class TextureReaderTests
{
    [GpuFact]
    public async Task PipeReturnsCreditAfterCopyAndRejectsBadFramesWithoutLosingTheNextFrame()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        await using var server = new TextureIngress(".", output.WriteLine);
        server.Bind(Environment.ProcessId);
        var endpoint = JsonSerializer.SerializeToElement(server.Options, MisiJsonContext.Default.TextureIngressOptions)
            .GetProperty("endpoint").GetString()!;
        using var client = new NamedPipeClientStream(".", Path.GetFileName(endpoint), PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(token);
        client.ReadMode = PipeTransmissionMode.Message;
        using var frame = new Frame(87, Bgra);
        var rx = Guid.NewGuid().ToString("N");
        var received = new List<TextureFrame>();
        using var subscription = TextureFrames.Subscribe(rx, received.Add);
        async Task Send(long id, int width)
        {
            var metadata = JsonSerializer.SerializeToUtf8Bytes(new
            {
                rx, connectionId = 7, requestId = "stream", frameId = id, generation = 2, revision = id, width, height = 2
            });
            var bytes = new byte[40 + metadata.Length];
            BinaryPrimitives.WriteInt32LittleEndian(bytes, 0x44535458);
            bytes[4] = 3;
            BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(8), id);
            BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(16), frame.Handle.ToInt64());
            bytes[24] = (byte)width;
            bytes[28] = 2;
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(36), metadata.Length);
            metadata.CopyTo(bytes, 40);
            await client.WriteAsync(bytes, token);
        }

        async Task Reply(long id, int kind)
        {
            var bytes = new byte[24];
            await client.ReadExactlyAsync(bytes, token);
            Assert.True(client.IsMessageComplete);
            Assert.Equal(0x44535458, BinaryPrimitives.ReadInt32LittleEndian(bytes));
            Assert.Equal(3, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4)));
            Assert.Equal(kind, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(8)));
            Assert.Equal(kind == 2 ? 1 : 0, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(12)));
            Assert.Equal(id, BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(16)));
        }

        await Send(1, 4);
        await Reply(1, 2);
        for (int i = 2; i <= 12; i++)
        {
            byte[] next = [.. Bgra];
            next[0] = (byte)i;
            frame.Write(next);
            await Send(i, 3);
            await Reply(i, 1);
            await Reply(i, 3);
            Assert.Equal(next, received.Last().Bgra);
        }
        subscription.Dispose();
        await Send(13, 3);
        await Reply(13, 1);
        await Reply(13, 3);
        Assert.Equal(11, received.Count);
        Assert.Equal(2, received[0].Bgra[0]);
    }
}
