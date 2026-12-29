namespace Misi.Native.Core.Multimodal;

/// <summary>Lifecycle phase tracked by <see cref="VoiceSessionCoordinator"/>.</summary>
public enum VoiceLifecyclePhase
{
    Idle,
    /// <summary>Recognizer created; constraints are being compiled.</summary>
    Initializing,
    /// <summary>Continuous recognition StartAsync is in flight.</summary>
    Starting,
    /// <summary>Microphone capture is running.</summary>
    Listening,
    /// <summary>Recording stopped; final results are accepted until StopAsync completes.</summary>
    Draining,
}

/// <summary>Identity of one voice session: its token, the conversation it was started in, and a cancellation token.</summary>
public readonly record struct VoiceSessionLease(
    int Token,
    int ConversationGeneration,
    string? SessionId,
    CancellationToken CancellationToken);

/// <summary>Outcome of a stop/cancel/dispose request.</summary>
public readonly record struct VoiceStopResult(
    int PreviousToken,
    int NewToken,
    bool WasActive,
    bool RecognizerMayBeCapturing,
    bool Cancelled);

/// <summary>
/// Token and lifecycle guard for speech recognition sessions.
/// Every stop, cancel, or dispose request advances the token and cancels the
/// session's <see cref="CancellationTokenSource"/>, even while the recognizer is still being
/// created or started, so a late initialization can never turn the microphone on afterwards.
/// A normal stop of a listening session still accepts final results until <see cref="CompleteStop"/>.
/// </summary>
public sealed class VoiceSessionCoordinator
{
    private readonly object _gate = new();
    private int _token;
    private CancellationTokenSource? _cts;
    private VoiceLifecyclePhase _phase = VoiceLifecyclePhase.Idle;
    private int _startedGeneration;
    private string? _startedSessionId;
    private int? _drainingToken;

    public int CurrentToken
    {
        get { lock (_gate) return _token; }
    }

    public VoiceLifecyclePhase Phase
    {
        get { lock (_gate) return _phase; }
    }

    public bool IsActive
    {
        get { lock (_gate) return _phase is not (VoiceLifecyclePhase.Idle or VoiceLifecyclePhase.Draining); }
    }

    public int StartedConversationGeneration
    {
        get { lock (_gate) return _startedGeneration; }
    }

    public string? StartedSessionId
    {
        get { lock (_gate) return _startedSessionId; }
    }

    /// <summary>Starts a new session, invalidating any previous one, and binds it to the current conversation.</summary>
    public VoiceSessionLease Begin(int conversationGeneration, string? sessionId)
    {
        lock (_gate)
        {
            InvalidateLocked();
            _token++;
            _cts = new CancellationTokenSource();
            _phase = VoiceLifecyclePhase.Initializing;
            _startedGeneration = conversationGeneration;
            _startedSessionId = sessionId;
            return new VoiceSessionLease(_token, conversationGeneration, sessionId, _cts.Token);
        }
    }

    /// <summary>True while <paramref name="token"/> is the live, uncancelled session.</summary>
    public bool IsCurrent(int token)
    {
        lock (_gate) return IsCurrentLocked(token);
    }

    /// <summary>True while final recognition results from <paramref name="token"/> may still be recorded.</summary>
    public bool CanAcceptFinalResult(int token)
    {
        lock (_gate)
            return IsCurrentLocked(token)
                || (_phase == VoiceLifecyclePhase.Draining && _drainingToken == token);
    }

    /// <summary>Guard placed after constraint compilation and before StartAsync.</summary>
    public bool TryBeginStart(int token)
    {
        lock (_gate)
        {
            if (!IsCurrentLocked(token) || _phase != VoiceLifecyclePhase.Initializing) return false;
            _phase = VoiceLifecyclePhase.Starting;
            return true;
        }
    }

    /// <summary>Guard placed right after StartAsync returns. False means the caller must stop and dispose the recognizer.</summary>
    public bool TryConfirmStarted(int token)
    {
        lock (_gate)
        {
            if (!IsCurrentLocked(token) || _phase != VoiceLifecyclePhase.Starting) return false;
            _phase = VoiceLifecyclePhase.Listening;
            return true;
        }
    }

    /// <summary>
    /// Ends recording: advances the token and cancels its cancellation source,
    /// regardless of whether a recognizer instance exists yet. Only a normal stop while listening
    /// enters <see cref="VoiceLifecyclePhase.Draining"/>; all other requests reject further results immediately.
    /// </summary>
    public VoiceStopResult RequestStop(bool cancelled)
    {
        lock (_gate)
        {
            int previous = _token;
            bool wasActive = _phase is not (VoiceLifecyclePhase.Idle or VoiceLifecyclePhase.Draining);
            bool mayCapture = _phase is VoiceLifecyclePhase.Starting or VoiceLifecyclePhase.Listening or VoiceLifecyclePhase.Draining;
            bool drain = !cancelled && _phase == VoiceLifecyclePhase.Listening;
            InvalidateLocked();
            _token++;
            if (drain)
            {
                _drainingToken = previous;
                _phase = VoiceLifecyclePhase.Draining;
            }
            else
            {
                _phase = VoiceLifecyclePhase.Idle;
            }
            return new VoiceStopResult(previous, _token, wasActive, mayCapture, cancelled);
        }
    }

    /// <summary>Finishes draining <paramref name="token"/>. A stale token never affects a newer session.</summary>
    public void CompleteStop(int token)
    {
        lock (_gate)
        {
            if (_phase != VoiceLifecyclePhase.Draining || _drainingToken != token) return;
            _drainingToken = null;
            _phase = VoiceLifecyclePhase.Idle;
        }
    }

    /// <summary>
    /// A finished transcript may only be written into the conversation that started the session.
    /// </summary>
    public static bool MatchesConversation(
        int startedGeneration,
        int currentGeneration,
        string? startedSessionId,
        string? currentSessionId)
    {
        return startedGeneration == currentGeneration
            && string.Equals(startedSessionId, currentSessionId, StringComparison.Ordinal);
    }

    private bool IsCurrentLocked(int token) =>
        token == _token && _phase is not (VoiceLifecyclePhase.Idle or VoiceLifecyclePhase.Draining)
        && _cts is { IsCancellationRequested: false };

    private void InvalidateLocked()
    {
        _drainingToken = null;
        var cts = _cts;
        _cts = null;
        if (cts is null) return;
        try { cts.Cancel(); } catch (ObjectDisposedException) { /* already released */ }
        // Not disposed: callbacks may still read the token; cancellation alone is the signal.
    }
}
