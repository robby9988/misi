using Misi.Native.Core.Experience;
using System.Collections.Concurrent;

namespace Misi.Native.Core.OfficeNative;

/// <summary>The pixels belong to the receiver after the GPU copy completes.</summary>
public sealed record TextureFrame(string Rx, string ConnectionId, string RequestId, long FrameId,
    long Generation, long Revision, int Width, int Height, byte[] Bgra) : IDisposable
{
    private PooledFramePixels? _pooled;

    internal static TextureFrame FromPooled(string rx, string connectionId, string requestId, long frameId,
        long generation, long revision, int width, int height, PooledFramePixels pooled)
    {
        return new TextureFrame(rx, connectionId, requestId, frameId, generation, revision, width, height, Array.Empty<byte>())
        {
            _pooled = pooled,
        };
    }

    internal bool IsPooled => _pooled is not null;

    /// <summary>Zero-copy view of the frame's BGRA pixels backed by either a pooled lease or <see cref="Bgra"/>.</summary>
    public ReadOnlyMemory<byte> Pixels => _pooled is not null ? _pooled.Memory : Bgra.AsMemory();

    /// <summary>Returns any rented <see cref="System.Buffers.ArrayPool{T}.Shared"/> pixel buffer.</summary>
    public void Dispose()
    {
        var pooled = Interlocked.Exchange(ref _pooled, null);
        pooled?.Dispose();
    }
}

public static class TextureFrames
{
    private static readonly ConcurrentDictionary<string, Subscription> Channels = new();

    public static IDisposable Subscribe(string rx, Action<TextureFrame> receive) =>
        SubscribeCore(rx, receive, acceptsPooled: false);

    internal static IDisposable SubscribePooled(string rx, Action<TextureFrame> receive) =>
        SubscribeCore(rx, receive, acceptsPooled: true);

    private static IDisposable SubscribeCore(string rx, Action<TextureFrame> receive, bool acceptsPooled)
    {
        var subscription = new Subscription(rx, receive, acceptsPooled);
        if (!Channels.TryAdd(rx, subscription))
            throw new InvalidOperationException(AppStrings.Current[AppStringKeys.NativeDocumentReceiverAlreadyAttached]);
        return subscription;
    }

    internal static Action<TextureFrame>? Receiver(string rx) =>
        Channels.TryGetValue(rx, out var subscription) ? subscription.Deliver : null;

    internal static (Action<TextureFrame> Deliver, bool AcceptsPooled)? ReceiverInfo(string rx) =>
        Channels.TryGetValue(rx, out var subscription) ? (subscription.Deliver, subscription.AcceptsPooled) : null;

    private sealed class Subscription(string rx, Action<TextureFrame> receive, bool acceptsPooled) : IDisposable
    {
        private Action<TextureFrame>? callback = receive;
        public bool AcceptsPooled => acceptsPooled;
        public void Deliver(TextureFrame frame)
        {
            var cb = Volatile.Read(ref callback);
            if (cb is null)
            {
                frame.Dispose();
                return;
            }
            cb(frame);
        }
        public void Dispose()
        {
            if (Interlocked.Exchange(ref callback, null) != null)
                Channels.TryRemove(rx, out _);
        }
    }
}
