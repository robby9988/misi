using System.Runtime.CompilerServices;
using Misi.Native.Core.Rendering;

namespace Misi.Native.Core.Kernel;

public sealed partial class DshKernelClient
{
    public bool SupportsNativeChat => DshKernelNative.SupportsNativeChat;

    /// <summary>The caller owns the turn and must dispose it even after the final batch.</summary>
    public DshKernelChatTurn StartNativeChatTurn(NativeChatRequest request) =>
        new(DshKernelNative.StartChat(request));
}

/// <summary>Use a single reader per turn. Cancellation may be requested from any thread.</summary>
public sealed class DshKernelChatTurn : IDisposable, IAsyncDisposable
{
    private readonly DshKernelChatHandle handle;
    private int cancellationRequested;

    internal DshKernelChatTurn(DshKernelChatHandle handle) => this.handle = handle;

    public NativeChatPollBatch PollBatch(uint maxFrames = 64, uint timeoutMs = 100) =>
        handle.Poll(maxFrames, timeoutMs);

    public void Cancel()
    {
        if (Interlocked.Exchange(ref cancellationRequested, 1) == 0) handle.Cancel();
    }

    /// <summary>Cancellation signals the worker and drains all remaining commits and the terminal frame.</summary>
    public async IAsyncEnumerable<NativeChatFrame> StreamAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        using var registration = ct.Register(Cancel);
        while (true)
        {
            var batch = await Task.Run(() => PollBatch()).ConfigureAwait(false);
            foreach (var frame in batch.Frames) yield return frame;
            if (batch.Done) yield break;
        }
    }

    public void Dispose()
    {
        try
        {
            Cancel();
        }
        finally
        {
            handle.Dispose();
        }
    }

    public ValueTask DisposeAsync() => new(Task.Run(Dispose));
}

/// <summary>Apply frames in delivery order on the thread that owns the transcript.</summary>
public static class NativeChatTranscriptBridge
{
    /// <summary>Freeze partial deltas even when polling failed before the terminal frame.</summary>
    public static void Finish(List<NativeConversationMessage> messages)
    {
        if (messages.LastOrDefault() is { Role: MessageRole.Assistant, IsStreaming: true } live)
            live.Finish();
    }

    public static void Apply(List<NativeConversationMessage> messages, NativeChatFrame frame)
    {
        switch (frame.Type)
        {
            case "event-committed" when frame.Event is { } envelope:
                TranscriptParser.ApplySessionEvent(messages, envelope);
                break;
            case "stream-start":
                Finish(messages);
                break;
            case "reasoning-delta":
            case "text-delta":
                if (messages.LastOrDefault() is not { Role: MessageRole.Assistant, IsStreaming: true })
                    messages.Add(new NativeConversationMessage { Role = MessageRole.Assistant, IsStreaming = true });
                messages[^1].Append(frame.Text, reasoning: frame.Type == "reasoning-delta");
                break;
            case "error":
            case "turn-end":
                Finish(messages);
                if (frame.Type == "error")
                    messages.Add(new NativeConversationMessage { Role = MessageRole.System, RawText = frame.Message ?? frame.Code ?? "" });
                break;
        }
    }
}
