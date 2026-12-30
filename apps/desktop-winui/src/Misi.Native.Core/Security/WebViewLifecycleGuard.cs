namespace Misi.Native.Core.Security;

/// <summary>
/// Tracks ownership of an asynchronously initialized browser instance so that superseded,
/// cancelled, or failed initializations always close the orphaned instance — including
/// when <c>EnsureCoreWebView2Async</c> completes after an earlier release.
/// </summary>
public sealed class WebViewLifecycleGuard<T> where T : class
{
    private readonly Action<T> _close;
    private T? _active;

    public WebViewLifecycleGuard(Action<T> close)
    {
        _close = close ?? throw new ArgumentNullException(nameof(close));
    }

    public T? Active => _active;

    /// <summary>Claims ownership for a newly created instance, closing any prior active instance.</summary>
    public void Begin(T instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var previous = _active;
        _active = instance;
        if (previous is not null && !ReferenceEquals(previous, instance))
        {
            CloseSafely(previous);
        }
    }

    /// <summary>
    /// Verifies that <paramref name="instance"/> is still the active instance and <paramref name="cancelled"/> is false.
    /// If ownership was lost across an <c>await</c>, always invokes the close callback so a newly-created
    /// underlying browser process is closed and never leaked.
    /// </summary>
    public bool EnsureCurrentOrClose(T instance, bool cancelled = false)
    {
        if (!cancelled && ReferenceEquals(_active, instance))
        {
            return true;
        }
        if (ReferenceEquals(_active, instance))
        {
            _active = null;
        }
        CloseSafely(instance);
        return false;
    }

    /// <summary>Closes <paramref name="instance"/> after an initialization error and clears active state if still current.</summary>
    public void Fail(T instance)
    {
        if (ReferenceEquals(_active, instance))
        {
            _active = null;
        }
        CloseSafely(instance);
    }

    /// <summary>Releases and closes the currently active instance, if any.</summary>
    public T? ReleaseActive()
    {
        var previous = _active;
        _active = null;
        if (previous is not null) CloseSafely(previous);
        return previous;
    }

    private void CloseSafely(T instance)
    {
        try
        {
            _close(instance);
        }
        catch
        {
            // Teardown races must not propagate.
        }
    }
}
