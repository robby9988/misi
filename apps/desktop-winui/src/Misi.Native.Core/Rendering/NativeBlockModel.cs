using System.Text;

namespace Misi.Native.Core.Rendering;

public enum MessageRole
{
    User,
    Assistant,
    System,
}

public enum DiffLineKind
{
    Context,
    Added,
    Removed,
    HunkHeader,
    FileHeader,
}

public sealed record DiffLine(DiffLineKind Kind, string Text);

public abstract record NativeContentBlock;

public sealed record ParagraphBlock(string Text) : NativeContentBlock;

public sealed record HeadingBlock(int Level, string Text) : NativeContentBlock;

public sealed record CodeBlock(string Language, string Code) : NativeContentBlock;

public sealed record DiffBlock(string Header, IReadOnlyList<DiffLine> Lines) : NativeContentBlock;

public sealed record ThinkingBlock(string Text, bool IsStreaming = false) : NativeContentBlock;

public sealed record ToolCallBlock(
    string CallId,
    string ToolName,
    string ArgumentsPreview,
    string? OutputPreview,
    bool IsCompleted,
    bool IsError, bool SurfaceCreated = false) : NativeContentBlock;

public sealed class NativeConversationMessage
{
    public A2UiSurface? Surface { get; internal set; }
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public MessageRole Role { get; init; }
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;
    private StringBuilder? _liveText;
    private StringBuilder? _liveThinking;
    private string _text = "";
    private string _thinking = "";
    private bool _isStreaming;
    private int _contentVersion;

    private (int ContentLength, int ThinkingLength, bool Streaming, int Version) _cachedTextKey = (-1, -1, false, -1);
    private IReadOnlyList<NativeContentBlock>? _cachedTextBlocks;

    private (int ContentLength, int ThinkingLength, int ToolCallsCount, bool Streaming, int Version) _cachedBlocksKey = (-1, -1, -1, false, -1);
    private ToolCallBlock[]? _cachedToolSnapshot;
    private IReadOnlyList<NativeContentBlock>? _cachedBlocks;

    internal int MarkdownParseCountForTesting { get; private set; }

    public int ContentLength => _liveText?.Length ?? _text.Length;
    public int ThinkingLength => _liveThinking?.Length ?? _thinking.Length;

    public string RawText
    {
        get => _liveText?.ToString() ?? _text;
        set
        {
            if (_liveText is null && string.Equals(_text, value, StringComparison.Ordinal)) return;
            _text = value;
            _liveText = null;
            _contentVersion++;
        }
    }

    public string ThinkingText
    {
        get => _liveThinking?.ToString() ?? _thinking;
        set
        {
            if (_liveThinking is null && string.Equals(_thinking, value, StringComparison.Ordinal)) return;
            _thinking = value;
            _liveThinking = null;
            _contentVersion++;
        }
    }

    internal void Append(string? text, bool reasoning)
    {
        if (string.IsNullOrEmpty(text)) return;
        if (reasoning) (_liveThinking ??= new StringBuilder(_thinking)).Append(text);
        else (_liveText ??= new StringBuilder(_text)).Append(text);
        _contentVersion++;
    }

    internal void Finish()
    {
        if (_liveText is not null) RawText = _liveText.ToString();
        if (_liveThinking is not null) ThinkingText = _liveThinking.ToString();
        IsStreaming = false;
    }

    /// <summary>Reads only the unpublished UTF-16 suffix of an append-only live attempt.</summary>
    public string ReadDelta(int offset, bool reasoning)
    {
        var buffer = reasoning ? _liveThinking : _liveText;
        return buffer is null ? (reasoning ? _thinking : _text)[offset..] :
            buffer.ToString(offset, buffer.Length - offset);
    }

    public bool IsStreaming
    {
        get => _isStreaming;
        set
        {
            if (_isStreaming == value) return;
            _isStreaming = value;
            _contentVersion++;
        }
    }

    public List<ToolCallBlock> ToolCalls { get; } = [];

    public IReadOnlyList<NativeContentBlock> Blocks
    {
        get
        {
            var contentLen = ContentLength;
            var thinkingLen = ThinkingLength;
            var toolCount = ToolCalls.Count;
            var streaming = _isStreaming;
            var version = _contentVersion;

            var blocksKey = (contentLen, thinkingLen, toolCount, streaming, version);
            if (_cachedBlocks is not null
                && _cachedBlocksKey == blocksKey
                && ToolCallsUnchanged())
            {
                return _cachedBlocks;
            }

            var textKey = (contentLen, thinkingLen, streaming, version);
            if (_cachedTextBlocks is null || _cachedTextKey != textKey)
            {
                _cachedTextBlocks = TranscriptParser.ParseTextAndThinkingBlocks(this);
                _cachedTextKey = textKey;
                MarkdownParseCountForTesting++;
            }

            IReadOnlyList<NativeContentBlock> result;
            if (toolCount == 0)
            {
                result = _cachedTextBlocks;
                _cachedToolSnapshot = Array.Empty<ToolCallBlock>();
            }
            else
            {
                var combined = new List<NativeContentBlock>(_cachedTextBlocks.Count + toolCount);
                combined.AddRange(_cachedTextBlocks);
                var snapshot = new ToolCallBlock[toolCount];
                for (var i = 0; i < toolCount; i++)
                {
                    var call = ToolCalls[i];
                    snapshot[i] = call;
                    combined.Add(call);
                }
                _cachedToolSnapshot = snapshot;
                result = combined;
            }

            _cachedBlocks = result;
            _cachedBlocksKey = blocksKey;
            return result;
        }
    }

    private bool ToolCallsUnchanged()
    {
        var snapshot = _cachedToolSnapshot;
        if (snapshot is null || snapshot.Length != ToolCalls.Count) return false;
        for (var i = 0; i < snapshot.Length; i++)
        {
            if (!Equals(snapshot[i], ToolCalls[i])) return false;
        }
        return true;
    }
}
