using System.Text.Json;

namespace Misi.Native.Core.Rendering;

/// <summary>One follow subscription. A reconnect snapshot replaces all provisional output.</summary>
public sealed class SessionTranscript(List<NativeConversationMessage> messages)
{
    private long _cursor = -1;
    private long _revision;
    private string? _attempt;
    private int _nextIndex;
    private NativeConversationMessage? _draft;
    private readonly A2UiProjection _surfaces = new(messages);

    public bool Running { get; private set; }
    public long? TitleSequence { get; private set; }

    /// <summary>Monotonically incremented whenever a reconnect snapshot replaces the message list.</summary>
    public int SnapshotVersion { get; private set; }

    /// <summary>Monotonically incremented on any non-delta structural change (events, start/end, snapshots).</summary>
    public int StructuralVersion { get; private set; }

    public void Apply(JsonElement item)
    {
        switch (item.GetProperty("type").GetString())
        {
            case "snapshot":
                SnapshotVersion++;
                StructuralVersion++;
                messages.Clear();
                _cursor = -1;
                _draft = null;
                _attempt = null;
                Running = false;
                TitleSequence = null;
                _surfaces.Begin(item);
                foreach (var record in item.GetProperty("records").EnumerateArray())
                    ApplyEvent(record.GetProperty("event"));
                _surfaces.Finish();
                _cursor = item.GetProperty("cursor").GetInt64();
                var baseline = item.GetProperty("assistantStream");
                _revision = baseline.GetProperty("revision").GetInt64();
                if (baseline.TryGetProperty("activeAttempt", out var active))
                {
                    Begin(active);
                    _nextIndex = active.GetProperty("nextIndex").GetInt32();
                    foreach (var run in active.GetProperty("stream").EnumerateArray())
                    {
                        var kind = run.GetProperty("type").GetString();
                        if (kind is "text-chunks" or "reasoning-chunks")
                            foreach (var text in run.GetProperty("texts").EnumerateArray())
                                _draft!.Append(text.GetString(), kind == "reasoning-chunks");
                    }
                }
                break;
            case "event":
                ApplyEvent(item.GetProperty("event"));
                break;
            case "assistant-stream":
                ApplyStream(item.GetProperty("frame"));
                break;
        }
    }

    private void ApplyEvent(JsonElement ev)
    {
        var seq = ev.GetProperty("seq").GetInt64();
        if (seq <= _cursor) return;
        _cursor = seq;
        StructuralVersion++;
        switch (ev.GetProperty("type").GetString())
        {
            case "session/title":
                TitleSequence = seq;
                break;
            case "a2ui/create":
                if (ev.GetProperty("data").TryGetProperty("callId", out var call))
                {
                    var id = call.GetString();
                    foreach (var message in messages.AsEnumerable().Reverse())
                    {
                        var index = message.ToolCalls.FindLastIndex(t => t.CallId == id && !t.IsCompleted);
                        if (index < 0) continue;
                        message.ToolCalls[index] = message.ToolCalls[index] with { SurfaceCreated = true };
                        break;
                    }
                }
                break;
            case "turn/start":
                Running = true;
                break;
            case "turn/end":
                Running = false;
                break;
            case "assistant/message":
            case "assistant/attempt":
                DiscardDraft();
                break;
        }
        if (!_surfaces.Apply(ev)) TranscriptParser.ApplySessionEvent(messages, ev);
    }

    private void Begin(JsonElement frame)
    {
        DiscardDraft();
        Running = true;
        _attempt = frame.GetProperty("attemptId").GetString();
        _nextIndex = 0;
        _draft = new NativeConversationMessage { Role = MessageRole.Assistant, IsStreaming = true };
        messages.Add(_draft);
    }

    private void DiscardDraft()
    {
        if (_draft is not null) messages.Remove(_draft);
        _draft = null;
    }

    private void ApplyStream(JsonElement frame)
    {
        var revision = frame.GetProperty("revision").GetInt64();
        if (revision <= _revision) return;
        _revision = revision;
        var type = frame.GetProperty("type").GetString();
        if (type == "start")
        {
            StructuralVersion++;
            Begin(frame);
            return;
        }
        if (_attempt != frame.GetProperty("attemptId").GetString()
            || _nextIndex != frame.GetProperty("index").GetInt32())
            throw new InvalidDataException("Assistant stream interrupted. Reopen the session snapshot.");

        if (type == "end")
        {
            StructuralVersion++;
            DiscardDraft();
            _attempt = null;
            return;
        }
        _nextIndex++;
        var chunk = frame.GetProperty("chunk");
        var kind = chunk.GetProperty("type").GetString();
        if (kind is "text-delta" or "reasoning-delta")
            _draft?.Append(chunk.GetProperty("text").GetString(), kind == "reasoning-delta");
    }
}
