using System.Text.Json;
using Misi.Native.Core.Interaction;

namespace Misi.Native.Core.Protocol;

/// <summary>
/// Owns a single shared <c>session/control</c> mux stream per connection and fans out
/// session title updates and per-session user-question projections without opening duplicate streams.
/// </summary>
public sealed class SessionControlHub : IAsyncDisposable
{
    private readonly DshApiClient _api;
    private readonly Action _onTitlesChanged;
    private readonly Action<Exception>? _onStreamFaulted;
    private readonly object _gate = new();
    private readonly Dictionary<string, QuestionProjection> _latestQuestions = new(StringComparer.Ordinal);

    private string? _observedSessionId;
    private Action<string, QuestionProjection>? _questionCallback;
    private CancellationTokenSource? _streamCts;
    private Task _pumpTask = Task.CompletedTask;
    private int _disposed;

    public SessionControlHub(
        DshApiClient api,
        Action onTitlesChanged,
        Action<Exception>? onStreamFaulted = null)
    {
        _api = api ?? throw new ArgumentNullException(nameof(api));
        _onTitlesChanged = onTitlesChanged ?? throw new ArgumentNullException(nameof(onTitlesChanged));
        _onStreamFaulted = onStreamFaulted;
    }

    /// <summary>
    /// Ensures the single shared <c>session/control</c> stream is running.
    /// Repeated calls while active do not open additional streams.
    /// </summary>
    public void EnsureStarted(CancellationToken lifetimeToken)
    {
        lock (_gate)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            if (_streamCts is not null && !_pumpTask.IsCompleted) return;
            _streamCts?.Dispose();
            _streamCts = CancellationTokenSource.CreateLinkedTokenSource(lifetimeToken);
            var token = _streamCts.Token;
            _pumpTask = Task.Run(() => PumpAsync(token), CancellationToken.None);
        }
    }

    /// <summary>
    /// Registers the active session's question projection listener against the shared stream,
    /// immediately replaying any cached projection for <paramref name="sessionId"/>.
    /// </summary>
    public IDisposable SubscribeQuestions(string sessionId, Action<string, QuestionProjection> callback)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(callback);

        QuestionProjection? cached;
        lock (_gate)
        {
            _observedSessionId = sessionId;
            _questionCallback = callback;
            _latestQuestions.TryGetValue(sessionId, out cached);
        }

        if (cached is not null)
        {
            callback(sessionId, cached);
        }

        return new Subscription(this, sessionId, callback);
    }

    internal static bool HasTitleChange(JsonElement frame)
    {
        if (frame.ValueKind != JsonValueKind.Object
            || !frame.TryGetProperty("type", out var typeProp)
            || !string.Equals(typeProp.GetString(), "projection", StringComparison.Ordinal)
            || !frame.TryGetProperty("changes", out var changes)
            || changes.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (var change in changes.EnumerateArray())
        {
            if (change.ValueKind == JsonValueKind.Object
                && change.TryGetProperty("key", out var keyProp)
                && keyProp.GetString() is "title" or "sessionTitle")
            {
                return true;
            }
        }
        return false;
    }

    private async Task PumpAsync(CancellationToken ct)
    {
        try
        {
            await using var stream = await _api.SessionControlAsync(new { }, ct).ConfigureAwait(false);
            await foreach (var item in stream.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                DispatchFrame(item.Value);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Normal teardown or reconnect cancellation.
        }
        catch (Exception error)
        {
            if (!ct.IsCancellationRequested)
            {
                _onStreamFaulted?.Invoke(error);
            }
        }
    }

    private void DispatchFrame(JsonElement frame)
    {
        if (frame.ValueKind != JsonValueKind.Object || !frame.TryGetProperty("type", out var typeProp))
        {
            return;
        }

        var type = typeProp.GetString();
        if (string.Equals(type, "baseline", StringComparison.Ordinal))
        {
            if (!frame.TryGetProperty("value", out var value)
                || value.ValueKind != JsonValueKind.Object
                || !value.TryGetProperty("projections", out var projections)
                || projections.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            Action<string, QuestionProjection>? callback = null;
            string? matchedSession = null;
            QuestionProjection? matchedProjection = null;

            lock (_gate)
            {
                foreach (var entry in projections.EnumerateObject())
                {
                    var parsed = TryReadProjection(frame, entry.Name);
                    if (parsed is null) continue;
                    if (!_latestQuestions.TryGetValue(entry.Name, out var existing) || parsed.Sequence > existing.Sequence)
                    {
                        _latestQuestions[entry.Name] = parsed;
                    }
                    if (string.Equals(_observedSessionId, entry.Name, StringComparison.Ordinal))
                    {
                        callback = _questionCallback;
                        matchedSession = entry.Name;
                        matchedProjection = _latestQuestions[entry.Name];
                    }
                }
            }

            if (callback is not null && matchedSession is not null && matchedProjection is not null)
            {
                callback(matchedSession, matchedProjection);
            }
            return;
        }

        if (!string.Equals(type, "projection", StringComparison.Ordinal))
        {
            return;
        }

        if (HasTitleChange(frame))
        {
            _onTitlesChanged();
        }

        if (!frame.TryGetProperty("sessionId", out var sessionIdProp) || sessionIdProp.GetString() is not { Length: > 0 } sessionId)
        {
            return;
        }

        var projection = TryReadProjection(frame, sessionId);
        if (projection is null) return;

        Action<string, QuestionProjection>? activeCallback = null;
        lock (_gate)
        {
            if (!_latestQuestions.TryGetValue(sessionId, out var existing) || projection.Sequence > existing.Sequence)
            {
                _latestQuestions[sessionId] = projection;
            }
            if (string.Equals(_observedSessionId, sessionId, StringComparison.Ordinal))
            {
                activeCallback = _questionCallback;
            }
        }

        activeCallback?.Invoke(sessionId, projection);
    }

    private static QuestionProjection? TryReadProjection(JsonElement frame, string sessionId)
    {
        try
        {
            return UserQuestionClient.ReadProjection(frame, sessionId);
        }
        catch (Exception error) when (error is JsonException or InvalidDataException or KeyNotFoundException)
        {
            return null;
        }
    }

    private void Unsubscribe(string sessionId, Action<string, QuestionProjection> callback)
    {
        lock (_gate)
        {
            if (string.Equals(_observedSessionId, sessionId, StringComparison.Ordinal)
                && ReferenceEquals(_questionCallback, callback))
            {
                _observedSessionId = null;
                _questionCallback = null;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        CancellationTokenSource? cts;
        Task pump;
        lock (_gate)
        {
            _observedSessionId = null;
            _questionCallback = null;
            cts = _streamCts;
            _streamCts = null;
            pump = _pumpTask;
        }

        if (cts is not null)
        {
            try { await cts.CancelAsync().ConfigureAwait(false); }
            catch (ObjectDisposedException) { /* Already disposed. */ }
        }
        try { await pump.ConfigureAwait(false); }
        catch (OperationCanceledException) { /* Normal teardown. */ }
        finally { cts?.Dispose(); }
    }

    private sealed class Subscription(
        SessionControlHub hub,
        string sessionId,
        Action<string, QuestionProjection> callback) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                hub.Unsubscribe(sessionId, callback);
            }
        }
    }
}
