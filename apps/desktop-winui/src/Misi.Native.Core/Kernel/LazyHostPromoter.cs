namespace Misi.Native.Core.Kernel;

public enum PromotionStatus
{
    AlreadyPromoted,
    Promoted,
    BlockedByActiveNativeTurn,
    Failed,
    Cancelled,
}

public readonly record struct PromotionResult(PromotionStatus Status, Exception? Error = null);

/// <summary>Shares one window-owned startup attempt across independently cancellable callers.</summary>
public sealed class LazyHostPromoter(Func<CancellationToken, Task<bool>> startHost, Func<bool>? isBusy = null)
{
    private readonly object gate = new();
    private bool promoted;
    private Task<bool>? inFlight;

    public bool IsPromoted { get { lock (gate) return promoted; } }
    public bool IsPromoting { get { lock (gate) return inFlight != null; } }
    public Task ActiveTask { get { lock (gate) return inFlight ?? Task.CompletedTask; } }

    public async Task<PromotionResult> PromoteAsync(CancellationToken lifetimeToken, CancellationToken callerToken = default)
    {
        TaskCompletionSource<bool>? owner = null;
        Task<bool> task;
        lock (gate)
        {
            if (promoted) return new(PromotionStatus.AlreadyPromoted);
            if (inFlight == null)
            {
                if (isBusy?.Invoke() == true) return new(PromotionStatus.BlockedByActiveNativeTurn);
                if (lifetimeToken.IsCancellationRequested) return new(PromotionStatus.Cancelled);
                // Publish before invoking a factory that may complete or re-enter synchronously.
                owner = new(TaskCreationOptions.RunContinuationsAsynchronously);
                inFlight = owner.Task;
            }
            task = inFlight;
        }

        if (owner != null) _ = StartAsync(owner, lifetimeToken);
        try
        {
            return new(await task.WaitAsync(callerToken).ConfigureAwait(false)
                ? PromotionStatus.Promoted : PromotionStatus.Failed);
        }
        catch (OperationCanceledException) { return new(PromotionStatus.Cancelled); }
        catch (Exception error) { return new(PromotionStatus.Failed, error); }
    }

    private async Task StartAsync(TaskCompletionSource<bool> completion, CancellationToken lifetimeToken)
    {
        bool success = false;
        Exception? failure = null;
        try { success = await startHost(lifetimeToken).ConfigureAwait(false); }
        catch (Exception error) { failure = error; }

        lock (gate)
        {
            promoted = success;
            inFlight = null;
            if (failure is OperationCanceledException cancelled)
                completion.SetCanceled(cancelled.CancellationToken);
            else if (failure != null)
            {
                completion.SetException(failure);
                // Every caller may have stopped waiting before startup failed.
                _ = completion.Task.Exception;
            }
            else completion.SetResult(success);
        }
    }
}
