namespace Misi.Native.Core.Protocol;

/// <summary>
/// Event-driven gate that suspends session keep-alive work while the window is inactive
/// without periodic polling timers.
/// </summary>
public sealed class WindowActivationGate
{
    private readonly object _lock = new();
    private bool _isActive;
    private TaskCompletionSource _becameActive = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public WindowActivationGate(bool initiallyActive = false)
    {
        _isActive = initiallyActive;
        if (initiallyActive) _becameActive.TrySetResult();
    }

    public bool IsActive
    {
        get
        {
            lock (_lock) return _isActive;
        }
    }

    public void SetActive(bool active)
    {
        TaskCompletionSource? toSignal = null;
        lock (_lock)
        {
            if (_isActive == active) return;
            _isActive = active;
            if (active)
            {
                toSignal = _becameActive;
            }
            else if (_becameActive.Task.IsCompleted)
            {
                _becameActive = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }
        toSignal?.TrySetResult();
    }

    public Task WaitUntilActiveAsync(CancellationToken ct)
    {
        Task waitTask;
        lock (_lock)
        {
            if (_isActive) return Task.CompletedTask;
            waitTask = _becameActive.Task;
        }
        return waitTask.WaitAsync(ct);
    }
}
