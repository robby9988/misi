namespace Misi.Native.Core.Multimodal;

/// <summary>Lifecycle phase of a voice dictation or push-to-talk session.</summary>
public enum VoiceSessionPhase
{
    Idle,
    Listening,
    Transcribing,
    Completed,
    Error,
    Cancelled,
}

/// <summary>How the active voice session was initiated.</summary>
public enum VoiceTriggerMode
{
    None,
    Toggle,
    PushToTalk,
}

/// <summary>Side-effect requested by the state machine for the native audio/recognition layer.</summary>
public enum VoiceStateAction
{
    None,
    StartRecognition,
    StopAndFinalize,
    CancelRecognition,
}

/// <summary>Immutable view-model snapshot rendered by the non-focus-stealing floating voice capsule.</summary>
public sealed record VoiceCapsuleSnapshot(
    VoiceSessionPhase Phase,
    VoiceTriggerMode Mode,
    string StatusText,
    string PartialText,
    double AudioLevel,
    bool IsVisible,
    bool ShowStopButton,
    bool ShowCancelButton);

/// <summary>
/// Deterministic state machine governing Win32 push-to-talk (PTT), toggle voice shortcut,
/// anti-accidental-tap timing, debounce, Esc cancellation, and floating capsule visibility.
/// </summary>
public sealed class PttVoiceStateMachine
{
    public const long DefaultMinHoldDurationMs = 180;
    public const long DefaultDebounceMs = 120;

    private readonly long _minHoldDurationMs;
    private readonly long _debounceMs;
    private long _pttDownTimestampMs;
    private long _lastEndedTimestampMs = long.MinValue / 2;

    public PttVoiceStateMachine(
        long minHoldDurationMs = DefaultMinHoldDurationMs,
        long debounceMs = DefaultDebounceMs)
    {
        if (minHoldDurationMs < 0) throw new ArgumentOutOfRangeException(nameof(minHoldDurationMs));
        if (debounceMs < 0) throw new ArgumentOutOfRangeException(nameof(debounceMs));
        _minHoldDurationMs = minHoldDurationMs;
        _debounceMs = debounceMs;
    }

    public VoiceSessionPhase Phase { get; private set; } = VoiceSessionPhase.Idle;
    public VoiceTriggerMode Mode { get; private set; } = VoiceTriggerMode.None;
    public string PartialText { get; private set; } = string.Empty;
    public string StatusMessage { get; private set; } = string.Empty;
    public double AudioLevel { get; private set; }

    public bool IsSessionActive => Phase is VoiceSessionPhase.Listening or VoiceSessionPhase.Transcribing;

    public VoiceStateAction OnPttKeyDown(long nowMs)
    {
        if (IsSessionActive)
        {
            return VoiceStateAction.None;
        }

        if (nowMs - _lastEndedTimestampMs < _debounceMs)
        {
            return VoiceStateAction.None;
        }

        Phase = VoiceSessionPhase.Listening;
        Mode = VoiceTriggerMode.PushToTalk;
        PartialText = string.Empty;
        StatusMessage = "按住说话中… 松开结束，Esc 取消";
        AudioLevel = 0;
        _pttDownTimestampMs = nowMs;
        return VoiceStateAction.StartRecognition;
    }

    public VoiceStateAction OnPttKeyUp(long nowMs)
    {
        if (Phase != VoiceSessionPhase.Listening || Mode != VoiceTriggerMode.PushToTalk)
        {
            return VoiceStateAction.None;
        }

        var heldMs = nowMs - _pttDownTimestampMs;
        if (heldMs < _minHoldDurationMs)
        {
            Phase = VoiceSessionPhase.Cancelled;
            Mode = VoiceTriggerMode.None;
            StatusMessage = "按住时间过短，已取消";
            AudioLevel = 0;
            _lastEndedTimestampMs = nowMs;
            return VoiceStateAction.CancelRecognition;
        }

        Phase = VoiceSessionPhase.Transcribing;
        StatusMessage = "正在识别语音…";
        AudioLevel = 0;
        return VoiceStateAction.StopAndFinalize;
    }

    public VoiceStateAction OnPttComboOrAltGr(long nowMs, string reason = "combo")
    {
        if (!IsSessionActive || Mode != VoiceTriggerMode.PushToTalk)
        {
            return VoiceStateAction.None;
        }

        Phase = VoiceSessionPhase.Cancelled;
        Mode = VoiceTriggerMode.None;
        StatusMessage = string.Equals(reason, "altgr", StringComparison.OrdinalIgnoreCase)
            ? "检测到 AltGr 组合键，已取消语音输入"
            : "检测到组合键，已取消语音输入";
        AudioLevel = 0;
        _lastEndedTimestampMs = nowMs;
        return VoiceStateAction.CancelRecognition;
    }

    public VoiceStateAction OnToggleShortcut(long nowMs)
    {
        if (Phase == VoiceSessionPhase.Listening)
        {
            Phase = VoiceSessionPhase.Transcribing;
            StatusMessage = "正在识别语音…";
            AudioLevel = 0;
            return VoiceStateAction.StopAndFinalize;
        }

        if (Phase == VoiceSessionPhase.Transcribing)
        {
            return VoiceStateAction.None;
        }

        if (nowMs - _lastEndedTimestampMs < _debounceMs)
        {
            return VoiceStateAction.None;
        }

        Phase = VoiceSessionPhase.Listening;
        Mode = VoiceTriggerMode.Toggle;
        PartialText = string.Empty;
        StatusMessage = "正在聆听… 再按一次结束，Esc 取消";
        AudioLevel = 0;
        return VoiceStateAction.StartRecognition;
    }

    public VoiceStateAction OnEscape(long nowMs)
    {
        if (!IsSessionActive)
        {
            return VoiceStateAction.None;
        }

        Phase = VoiceSessionPhase.Cancelled;
        Mode = VoiceTriggerMode.None;
        StatusMessage = "已取消语音输入";
        AudioLevel = 0;
        _lastEndedTimestampMs = nowMs;
        return VoiceStateAction.CancelRecognition;
    }

    public void OnPartialTranscript(string? text, double audioLevel)
    {
        if (!IsSessionActive) return;
        PartialText = text?.Trim() ?? string.Empty;
        AudioLevel = Math.Clamp(audioLevel, 0.0, 1.0);
    }

    public void OnRecognitionCompleted(string? finalText, long nowMs)
    {
        var cleaned = finalText?.Trim() ?? string.Empty;
        Mode = VoiceTriggerMode.None;
        AudioLevel = 0;
        _lastEndedTimestampMs = nowMs;

        if (cleaned.Length == 0)
        {
            Phase = VoiceSessionPhase.Error;
            PartialText = string.Empty;
            StatusMessage = "未识别到语音内容";
            return;
        }

        Phase = VoiceSessionPhase.Completed;
        PartialText = cleaned;
        StatusMessage = "语音已写入输入框";
    }

    public void OnRecognitionError(string? message, long nowMs)
    {
        Phase = VoiceSessionPhase.Error;
        Mode = VoiceTriggerMode.None;
        AudioLevel = 0;
        StatusMessage = string.IsNullOrWhiteSpace(message)
            ? "无法使用语音输入，请检查 Windows 语音和麦克风权限"
            : message.Trim();
        _lastEndedTimestampMs = nowMs;
    }

    public void DismissFeedback()
    {
        if (IsSessionActive) return;
        Phase = VoiceSessionPhase.Idle;
        Mode = VoiceTriggerMode.None;
        PartialText = string.Empty;
        StatusMessage = string.Empty;
        AudioLevel = 0;
    }

    /// <summary>
    /// Evaluates whether the floating voice capsule should be visible right now.
    /// Visible whenever the session is non-idle and the main window is unfocused, minimized, or hidden.
    /// </summary>
    public static bool ShouldShowCapsule(
        VoiceSessionPhase phase,
        bool mainWindowFocused,
        bool mainWindowVisible,
        bool mainWindowMinimized)
    {
        if (phase == VoiceSessionPhase.Idle) return false;
        if (!mainWindowVisible || mainWindowMinimized) return true;
        return !mainWindowFocused;
    }

    public VoiceCapsuleSnapshot GetCapsuleSnapshot(
        bool mainWindowFocused,
        bool mainWindowVisible,
        bool mainWindowMinimized,
        bool forceShowWhileActive = false)
    {
        var visible = ShouldShowCapsule(Phase, mainWindowFocused, mainWindowVisible, mainWindowMinimized)
            || (forceShowWhileActive && Phase != VoiceSessionPhase.Idle);

        return new VoiceCapsuleSnapshot(
            Phase: Phase,
            Mode: Mode,
            StatusText: StatusMessage,
            PartialText: PartialText,
            AudioLevel: AudioLevel,
            IsVisible: visible,
            ShowStopButton: Phase == VoiceSessionPhase.Listening && Mode == VoiceTriggerMode.Toggle,
            ShowCancelButton: IsSessionActive);
    }
}
