using System.Collections.Concurrent;

namespace Misi.Native.Core.Kernel;

/// <summary>One scheduled consumer per turn. Producers never wait for the dispatcher.</summary>
public sealed class NativeChatFrameCoalescer(
    Func<Action, bool> schedule, Action<IReadOnlyList<NativeChatFrame>> onBatch)
{
    private sealed class Turn
    {
        public readonly ConcurrentQueue<NativeChatFrame> Frames = new();
        public readonly TaskCompletionSource Finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Scheduled;
        public bool Closed;
    }

    private readonly object gate = new();
    private Turn current = new();

    public void Enqueue(NativeChatFrame frame)
    {
        Turn turn;
        lock (gate)
        {
            turn = current;
            if (turn.Closed) return;
            turn.Frames.Enqueue(frame);
            if (Interlocked.Exchange(ref turn.Scheduled, 1) != 0) return;
        }
        Schedule(turn);
    }

    /// <summary>Seal the input. Completion follows the last applied batch or dispatcher rejection.</summary>
    public Task Complete()
    {
        lock (gate)
        {
            current.Closed = true;
            if (current.Scheduled == 0 && current.Frames.IsEmpty) current.Finished.TrySetResult();
            return current.Finished.Task;
        }
    }

    /// <summary>Discard pending batches and invalidate their callbacks before reusing the queue.</summary>
    public void Reset()
    {
        lock (gate)
        {
            Discard(current);
            current = new();
        }
    }

    private static void Discard(Turn turn)
    {
        turn.Closed = true;
        turn.Frames.Clear();
        Interlocked.Exchange(ref turn.Scheduled, 0);
        turn.Finished.TrySetResult();
    }

    private void Schedule(Turn turn)
    {
        if (!schedule(() => Drain(turn)))
        {
            lock (gate) Discard(turn);
        }
    }

    private void Drain(Turn turn)
    {
        List<NativeChatFrame> batch = [];
        while (turn.Frames.TryDequeue(out var frame)) batch.Add(frame);
        try
        {
            if (batch.Count > 0 && !turn.Finished.Task.IsCompleted) onBatch(batch);
        }
        catch (Exception error)
        {
            lock (gate)
            {
                turn.Finished.TrySetException(error);
                Discard(turn);
            }
            return;
        }

        lock (gate)
        {
            if (turn.Frames.IsEmpty)
            {
                Interlocked.Exchange(ref turn.Scheduled, 0);
                if (turn.Closed) turn.Finished.TrySetResult();
                return;
            }
        }
        Schedule(turn);
    }
}
