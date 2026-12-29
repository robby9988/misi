namespace Misi.Native.Core.SystemIntegration;

public enum HostRecoveryState
{
    Healthy,
    Disconnected,
    Reconnecting,
    Fatal,
}

public sealed record HostRecoverySnapshot(
    HostRecoveryState State,
    int ConsecutiveFailures,
    int MaxAutoRetries,
    TimeSpan? NextRetryDelay,
    string StatusMessage,
    string? LastErrorSummary,
    string? LastCrashReportPath)
{
    public bool CanAutoRetry => State == HostRecoveryState.Disconnected && ConsecutiveFailures < MaxAutoRetries;
    public bool NeedsUserAttention => State is HostRecoveryState.Disconnected or HostRecoveryState.Reconnecting or HostRecoveryState.Fatal;
}

/// <summary>
/// Thread-safe state machine governing Desktop Host disconnect/crash recovery with bounded
/// exponential backoff, a stable-uptime reset window to prevent crash-loop infinite restarts,
/// manual restart override, and Chinese user-facing status messages.
/// </summary>
public sealed class FatalRecoveryStateMachine
{
    public static readonly TimeSpan DefaultStableResetWindow = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan[] BackoffSchedule =
    [
        TimeSpan.FromSeconds(1),
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(4),
        TimeSpan.FromSeconds(8),
        TimeSpan.FromSeconds(10),
    ];

    private readonly object _gate = new();
    private readonly int _maxAutoRetries;
    private readonly TimeSpan _stableResetWindow;
    private readonly Func<DateTimeOffset> _clock;

    private HostRecoveryState _state = HostRecoveryState.Healthy;
    private int _consecutiveFailures;
    private DateTimeOffset? _connectedSinceUtc;
    private string? _lastErrorSummary;
    private string? _lastCrashReportPath;

    public FatalRecoveryStateMachine(
        int maxAutoRetries = 3,
        TimeSpan? stableResetWindow = null,
        Func<DateTimeOffset>? clock = null)
    {
        if (maxAutoRetries < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxAutoRetries), "Max auto retries cannot be negative.");
        }
        var window = stableResetWindow ?? DefaultStableResetWindow;
        if (window < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(stableResetWindow), "Stable reset window cannot be negative.");
        }

        _maxAutoRetries = maxAutoRetries;
        _stableResetWindow = window;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _connectedSinceUtc = _clock();
    }

    public HostRecoverySnapshot Snapshot
    {
        get
        {
            lock (_gate)
            {
                MaybeResetFailuresAfterStableUptimeLocked();
                return BuildSnapshotLocked();
            }
        }
    }

    public HostRecoverySnapshot OnConnected()
    {
        lock (_gate)
        {
            _state = HostRecoveryState.Healthy;
            _connectedSinceUtc = _clock();
            _lastErrorSummary = null;
            if (_stableResetWindow == TimeSpan.Zero)
            {
                _consecutiveFailures = 0;
            }
            return BuildSnapshotLocked();
        }
    }

    public HostRecoverySnapshot OnDisconnected(string? reason, string? crashReportPath = null)
    {
        lock (_gate)
        {
            _lastErrorSummary = SanitizeSummary(reason);
            if (!string.IsNullOrWhiteSpace(crashReportPath))
            {
                _lastCrashReportPath = crashReportPath;
            }

            if (_state == HostRecoveryState.Fatal)
            {
                return BuildSnapshotLocked();
            }

            if (_state == HostRecoveryState.Healthy)
            {
                MaybeResetFailuresAfterStableUptimeLocked();
                _connectedSinceUtc = null;
            }

            // Do not swallow disconnects arriving during Reconnecting: advance straight to
            // Disconnected or Fatal based on the retry budget already consumed.
            _state = _consecutiveFailures >= _maxAutoRetries
                ? HostRecoveryState.Fatal
                : HostRecoveryState.Disconnected;
            return BuildSnapshotLocked();
        }
    }

    public bool TryBeginReconnect(bool manual, out HostRecoverySnapshot snapshot)
    {
        lock (_gate)
        {
            if (_state == HostRecoveryState.Reconnecting)
            {
                snapshot = BuildSnapshotLocked();
                return false;
            }

            if (manual)
            {
                _consecutiveFailures = 0;
                _connectedSinceUtc = null;
                _state = HostRecoveryState.Reconnecting;
                snapshot = BuildSnapshotLocked();
                return true;
            }

            if (_state != HostRecoveryState.Disconnected || _consecutiveFailures >= _maxAutoRetries)
            {
                if (_state == HostRecoveryState.Disconnected)
                {
                    _state = HostRecoveryState.Fatal;
                }
                snapshot = BuildSnapshotLocked();
                return false;
            }

            _consecutiveFailures++;
            _connectedSinceUtc = null;
            _state = HostRecoveryState.Reconnecting;
            snapshot = BuildSnapshotLocked();
            return true;
        }
    }

    public HostRecoverySnapshot OnReconnectFailed(string? reason, string? crashReportPath = null)
    {
        lock (_gate)
        {
            _lastErrorSummary = SanitizeSummary(reason);
            if (!string.IsNullOrWhiteSpace(crashReportPath))
            {
                _lastCrashReportPath = crashReportPath;
            }

            _connectedSinceUtc = null;
            _state = _consecutiveFailures >= _maxAutoRetries
                ? HostRecoveryState.Fatal
                : HostRecoveryState.Disconnected;
            return BuildSnapshotLocked();
        }
    }

    public HostRecoverySnapshot OnFatal(string? reason, string? crashReportPath = null)
    {
        lock (_gate)
        {
            _lastErrorSummary = SanitizeSummary(reason);
            if (!string.IsNullOrWhiteSpace(crashReportPath))
            {
                _lastCrashReportPath = crashReportPath;
            }
            _connectedSinceUtc = null;
            _state = HostRecoveryState.Fatal;
            return BuildSnapshotLocked();
        }
    }

    private void MaybeResetFailuresAfterStableUptimeLocked()
    {
        if (_state == HostRecoveryState.Healthy
            && _consecutiveFailures > 0
            && _connectedSinceUtc is { } connectedAt
            && (_clock() - connectedAt) >= _stableResetWindow)
        {
            _consecutiveFailures = 0;
        }
    }

    private HostRecoverySnapshot BuildSnapshotLocked()
    {
        TimeSpan? nextDelay = null;
        if (_state == HostRecoveryState.Disconnected && _consecutiveFailures < _maxAutoRetries)
        {
            var idx = Math.Clamp(_consecutiveFailures, 0, BackoffSchedule.Length - 1);
            nextDelay = BackoffSchedule[idx];
        }

        var message = _state switch
        {
            HostRecoveryState.Healthy => "本机服务已连接",
            HostRecoveryState.Disconnected when nextDelay is not null =>
                $"本机服务已断开，将在 {(int)nextDelay.Value.TotalSeconds} 秒后自动重连（第 {_consecutiveFailures + 1}/{_maxAutoRetries} 次）",
            HostRecoveryState.Disconnected => "本机服务已断开，请手动重新连接或重启服务",
            HostRecoveryState.Reconnecting when _consecutiveFailures > 0 =>
                $"正在重新连接本机服务（第 {_consecutiveFailures}/{_maxAutoRetries} 次）…",
            HostRecoveryState.Reconnecting => "正在重启并重新连接本机服务…",
            HostRecoveryState.Fatal => "本机服务异常中断且自动恢复未成功，请点击“重启 Host”或查看崩溃日志",
            _ => "本机服务状态未知",
        };

        return new HostRecoverySnapshot(
            _state,
            _consecutiveFailures,
            _maxAutoRetries,
            nextDelay,
            message,
            _lastErrorSummary,
            _lastCrashReportPath);
    }

    private static string? SanitizeSummary(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) return null;
        var clean = CrashReportSanitizer.Sanitize(reason.Trim());
        return clean.Length > 300 ? clean[..300] + "..." : clean;
    }
}
