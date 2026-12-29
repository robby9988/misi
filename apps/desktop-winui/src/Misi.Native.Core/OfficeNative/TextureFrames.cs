using Misi.Native.Core.Experience;
using System.Collections.Concurrent;

namespace Misi.Native.Core.OfficeNative;

/// <summary>The pixels belong to the receiver after the GPU copy completes.</summary>
public sealed record TextureFrame(string Rx, string ConnectionId, string RequestId, long FrameId,
    long Generation, long Revision, int Width, int Height, byte[] Bgra);

public static class TextureFrames
{
    private static readonly ConcurrentDictionary<string, Subscription> Channels = new();

    public static IDisposable Subscribe(string rx, Action<TextureFrame> receive)
    {
        var subscription = new Subscription(rx, receive);
        if (!Channels.TryAdd(rx, subscription))
            throw new InvalidOperationException(AppStrings.Current[AppStringKeys.NativeDocumentReceiverAlreadyAttached]);
        return subscription;
    }

    internal static Action<TextureFrame>? Receiver(string rx) =>
        Channels.TryGetValue(rx, out var subscription) ? subscription.Deliver : null;

    private sealed class Subscription(string rx, Action<TextureFrame> receive) : IDisposable
    {
        private Action<TextureFrame>? callback = receive;
        public void Deliver(TextureFrame frame) => Volatile.Read(ref callback)?.Invoke(frame);
        public void Dispose()
        {
            if (Interlocked.Exchange(ref callback, null) != null)
                Channels.TryRemove(rx, out _);
        }
    }
}
