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

    public string RawText
    {
        get => _liveText?.ToString() ?? _text;
        set { _text = value; _liveText = null; }
    }

    public string ThinkingText
    {
        get => _liveThinking?.ToString() ?? _thinking;
        set { _thinking = value; _liveThinking = null; }
    }

    internal void Append(string? text, bool reasoning)
    {
        if (string.IsNullOrEmpty(text)) return;
        if (reasoning) (_liveThinking ??= new StringBuilder(_thinking)).Append(text);
        else (_liveText ??= new StringBuilder(_text)).Append(text);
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
    public bool IsStreaming { get; set; }
    public List<ToolCallBlock> ToolCalls { get; } = [];
    public IReadOnlyList<NativeContentBlock> Blocks => TranscriptParser.ParseBlocks(this);
}
