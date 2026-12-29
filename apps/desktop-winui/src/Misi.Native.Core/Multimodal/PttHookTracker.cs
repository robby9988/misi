namespace Misi.Native.Core.Multimodal;

/// <summary>Signal produced by <see cref="PttHookTracker"/> for the low-level keyboard hook.</summary>
public enum PttHookSignal
{
    None,
    Pressed,
    Released,
    Cancelled,
}

/// <summary>
/// Tracks the physical push-to-talk key across low-level keyboard hook events.
/// After Esc or a combo cancels PTT while the key is still physically held, Windows keeps
/// delivering auto-repeat key-down events; those are suppressed until the real key-up arrives,
/// so a cancelled hold can never restart recording by itself.
/// </summary>
public sealed class PttHookTracker
{
    private readonly object _gate = new();
    private bool _held;
    private bool _invalidatedByCombo;
    private bool _suppressedUntilKeyUp;

    public bool IsHeld { get { lock (_gate) return _held; } }
    public bool IsInvalidatedByCombo { get { lock (_gate) return _invalidatedByCombo; } }

    /// <summary>True after a cancellation while the PTT key is still down; cleared by the real key-up.</summary>
    public bool IsSuppressedUntilKeyUp { get { lock (_gate) return _suppressedUntilKeyUp; } }

    public PttHookSignal OnPttKeyDown(bool altGrActive)
    {
        lock (_gate)
        {
            if (_suppressedUntilKeyUp) return PttHookSignal.None;
            if (_held) return PttHookSignal.None; // auto-repeat

            if (altGrActive)
            {
                _held = true;
                _invalidatedByCombo = true;
                return PttHookSignal.Cancelled;
            }

            _held = true;
            _invalidatedByCombo = false;
            return PttHookSignal.Pressed;
        }
    }

    public PttHookSignal OnPttKeyUp()
    {
        lock (_gate)
        {
            if (_suppressedUntilKeyUp)
            {
                _suppressedUntilKeyUp = false;
                _held = false;
                _invalidatedByCombo = false;
                return PttHookSignal.None;
            }

            bool wasHeld = _held;
            bool wasInvalidated = _invalidatedByCombo;
            _held = false;
            _invalidatedByCombo = false;
            return wasHeld && !wasInvalidated ? PttHookSignal.Released : PttHookSignal.None;
        }
    }

    /// <summary>Another key went down while PTT is held (combo / AltGr); cancels the hold once.</summary>
    public PttHookSignal OnOtherKeyDown()
    {
        lock (_gate)
        {
            if (!_held || _invalidatedByCombo || _suppressedUntilKeyUp) return PttHookSignal.None;
            _invalidatedByCombo = true;
            return PttHookSignal.Cancelled;
        }
    }

    /// <summary>
    /// Esc cancelled the active voice session. If the PTT key is physically down, ignore its
    /// auto-repeat key-downs until the matching key-up.
    /// </summary>
    public void OnEscapeWhileActive()
    {
        lock (_gate)
        {
            if (_held || _invalidatedByCombo) _suppressedUntilKeyUp = true;
            _held = false;
            _invalidatedByCombo = false;
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _held = false;
            _invalidatedByCombo = false;
            _suppressedUntilKeyUp = false;
        }
    }
}
