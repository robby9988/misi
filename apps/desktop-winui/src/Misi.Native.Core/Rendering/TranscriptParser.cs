using System.Text;
using System.Text.Json;

namespace Misi.Native.Core.Rendering;

/// <summary>
/// Pure-.NET Markdown, fenced code, Unified Diff, and DSH Session event parser producing
/// native block models for zero-WebView WinUI 3 rendering.
/// </summary>
public static class TranscriptParser
{
    /// <summary>Upper bound on retained tool arguments/output previews stored in live C# transcript state.</summary>
    public const int MaxRetainedToolPreviewChars = 8192;
    private const string TruncationMarker = "\n…（已截断）";

    /// <summary>Caps oversized tool previews at ingest so multi-megabyte tool payloads are not retained in memory.</summary>
    public static string CapToolPreview(string text, int maxChars = MaxRetainedToolPreviewChars)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= maxChars) return text;
        var cut = maxChars;
        if (cut > 0 && char.IsHighSurrogate(text[cut - 1])) cut--;
        return string.Concat(text.AsSpan(0, cut), TruncationMarker);
    }

    internal static IReadOnlyList<NativeContentBlock> ParseTextAndThinkingBlocks(NativeConversationMessage message)
    {
        var blocks = new List<NativeContentBlock>();
        var thinking = message.ThinkingText;
        if (!string.IsNullOrWhiteSpace(thinking))
        {
            blocks.Add(new ThinkingBlock(thinking, message.IsStreaming));
        }

        var text = message.RawText;
        if (!string.IsNullOrEmpty(text))
        {
            blocks.AddRange(ParseMarkdown(text));
        }

        return blocks;
    }

    public static IReadOnlyList<NativeContentBlock> ParseBlocks(NativeConversationMessage message)
    {
        var textBlocks = ParseTextAndThinkingBlocks(message);
        if (message.ToolCalls.Count == 0) return textBlocks;
        var blocks = new List<NativeContentBlock>(textBlocks.Count + message.ToolCalls.Count);
        blocks.AddRange(textBlocks);
        foreach (var tool in message.ToolCalls)
        {
            blocks.Add(tool);
        }
        return blocks;
    }

    public static IReadOnlyList<NativeContentBlock> ParseMarkdown(string markdown)
    {
        var blocks = new List<NativeContentBlock>();
        if (string.IsNullOrEmpty(markdown)) return blocks;

        var lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var paragraph = new StringBuilder();
        var i = 0;

        void FlushParagraph()
        {
            if (paragraph.Length == 0) return;
            var text = paragraph.ToString().TrimEnd('\n');
            paragraph.Clear();
            if (!string.IsNullOrWhiteSpace(text))
            {
                blocks.Add(new ParagraphBlock(text));
            }
        }

        while (i < lines.Length)
        {
            var line = lines[i];
            if (line.StartsWith("```", StringComparison.Ordinal))
            {
                FlushParagraph();
                var lang = line[3..].Trim();
                var code = new StringBuilder();
                i++;
                while (i < lines.Length && !lines[i].StartsWith("```", StringComparison.Ordinal))
                {
                    if (code.Length > 0) code.Append('\n');
                    code.Append(lines[i]);
                    i++;
                }
                if (i < lines.Length) i++; // consume closing fence

                var content = code.ToString();
                if (IsDiffBlock(lang, content))
                {
                    blocks.Add(ParseUnifiedDiff(string.IsNullOrEmpty(lang) ? "diff" : lang, content));
                }
                else
                {
                    blocks.Add(new CodeBlock(lang, content));
                }
                continue;
            }

            if (line.StartsWith('#'))
            {
                var level = 0;
                while (level < line.Length && level < 6 && line[level] == '#') level++;
                if (level > 0 && level < line.Length && line[level] == ' ')
                {
                    FlushParagraph();
                    blocks.Add(new HeadingBlock(level, line[(level + 1)..].Trim()));
                    i++;
                    continue;
                }
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                FlushParagraph();
                i++;
                continue;
            }

            if (paragraph.Length > 0) paragraph.Append('\n');
            paragraph.Append(line);
            i++;
        }

        FlushParagraph();
        return blocks;
    }

    public static bool IsDiffBlock(string language, string content)
    {
        if (language.Equals("diff", StringComparison.OrdinalIgnoreCase)
            || language.Equals("patch", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return content.Contains("\n@@ ", StringComparison.Ordinal)
            || content.StartsWith("diff --git ", StringComparison.Ordinal)
            || (content.StartsWith("--- ", StringComparison.Ordinal) && content.Contains("\n+++ ", StringComparison.Ordinal));
    }

    public static DiffBlock ParseUnifiedDiff(string header, string content)
    {
        var result = new List<DiffLine>();
        var lines = content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        foreach (var line in lines)
        {
            var kind = line switch
            {
                _ when line.StartsWith("@@", StringComparison.Ordinal) => DiffLineKind.HunkHeader,
                _ when line.StartsWith("diff --git ", StringComparison.Ordinal)
                    || line.StartsWith("--- ", StringComparison.Ordinal)
                    || line.StartsWith("+++ ", StringComparison.Ordinal) => DiffLineKind.FileHeader,
                _ when line.StartsWith('+') => DiffLineKind.Added,
                _ when line.StartsWith('-') => DiffLineKind.Removed,
                _ => DiffLineKind.Context,
            };
            result.Add(new DiffLine(kind, line));
        }
        return new DiffBlock(header, result);
    }

    /// <summary>
    /// Folds a single durable or streaming DSH Session event envelope into the live conversation list.
    /// </summary>
    public static void ApplySessionEvent(IList<NativeConversationMessage> messages, JsonElement envelope)
    {
        if (envelope.ValueKind != JsonValueKind.Object) return;
        var type = envelope.TryGetProperty("type", out var tp) ? tp.GetString() : null;
        if (string.IsNullOrEmpty(type)) return;
        envelope.TryGetProperty("data", out var data);

        switch (type)
        {
            case "user/message":
            {
                if (data.TryGetProperty("source", out var source)
                    && ExtractDeltaField(source, "kind") is string kind && kind != "user") break;
                var text = ExtractContentText(data);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    messages.Add(new NativeConversationMessage
                    {
                        Role = MessageRole.User,
                        RawText = text,
                    });
                }
                break;
            }
            case "assistant/delta":
            case "llm/delta":
            {
                var target = EnsureAssistantMessage(messages);
                target.IsStreaming = true;
                var deltaText = ExtractDeltaField(data, "text") ?? ExtractDeltaField(data, "delta");
                var thinking = ExtractDeltaField(data, "thinking") ?? ExtractDeltaField(data, "reasoning");
                target.Append(thinking, reasoning: true);
                target.Append(deltaText, reasoning: false);
                break;
            }
            case "assistant/message":
            {
                var target = EnsureAssistantMessage(messages);
                var message = data.TryGetProperty("message", out var nested) ? nested : data;
                target.RawText = ExtractContentText(message) ?? "";
                target.ThinkingText = ExtractThinkingText(message) ?? "";
                if (message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
                {
                    foreach (var part in content.EnumerateArray())
                    {
                        if (ExtractDeltaField(part, "type") != "tool-call") continue;
                        var id = part.GetProperty("id").GetString()!;
                        if (target.ToolCalls.Any(call => call.CallId == id)) continue;
                        var argsPreview = CapToolPreview(ExtractDeltaField(part, "arguments") ?? "");
                        target.ToolCalls.Add(new ToolCallBlock(id, part.GetProperty("name").GetString()!,
                            argsPreview, null, false, false));
                    }
                }
                target.IsStreaming = false;
                break;
            }
            case "tool/call":
            {
                var callId = ExtractDeltaField(data, "callId") ?? ExtractDeltaField(data, "id");
                if (string.IsNullOrEmpty(callId)) break;
                // The assistant message usually declares the same call before execution starts.
                if (messages.Reverse().Any(m => m.ToolCalls.Any(t => t.CallId == callId && !t.IsCompleted))) break;
                var target = EnsureAssistantMessage(messages);
                var name = data.TryGetProperty("name", out var np) ? np.GetString() ?? "tool" : "tool";
                var args = CapToolPreview(data.TryGetProperty("arguments", out var ap)
                    ? (ap.ValueKind == JsonValueKind.String ? ap.GetString() ?? "" : ap.GetRawText())
                    : "");
                target.ToolCalls.Add(new ToolCallBlock(callId, name, args, null, IsCompleted: false, IsError: false));
                break;
            }
            case "tool/result":
            {
                if (data.TryGetProperty("message", out var result)) data = result;
                var callId = data.TryGetProperty("callId", out var cid) || data.TryGetProperty("toolCallId", out cid)
                    ? cid.GetString()
                    : (data.TryGetProperty("id", out var idp) ? idp.GetString() : null);
                var hasError = data.TryGetProperty("error", out var err) && err.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);
                var isError = hasError || data.TryGetProperty("isError", out var failed) && failed.ValueKind == JsonValueKind.True;
                var output = CapToolPreview(hasError
                    ? err.GetRawText()
                    : (ExtractContentText(data) ?? (data.ValueKind == JsonValueKind.Object ? data.GetRawText() : "")));

                var target = messages.LastOrDefault(m => m.ToolCalls.Any(t => t.CallId == callId && !t.IsCompleted))
                    ?? EnsureAssistantMessage(messages);
                var idx = target.ToolCalls.FindLastIndex(t => !string.IsNullOrEmpty(callId) && t.CallId == callId);
                if (idx >= 0)
                {
                    var prev = target.ToolCalls[idx];
                    target.ToolCalls[idx] = prev with { OutputPreview = output, IsCompleted = true, IsError = isError };
                }
                else
                {
                    var name = data.TryGetProperty("toolName", out var toolName) ? toolName.GetString() : null;
                    target.ToolCalls.Add(new ToolCallBlock(callId ?? "result", name ?? "工具", "", output, IsCompleted: true, IsError: isError));
                }
                break;
            }
            case "turn/end":
            {
                if (messages.Count > 0 && messages[^1].Role == MessageRole.Assistant)
                {
                    messages[^1].Finish();
                }
                break;
            }
        }
    }

    private static NativeConversationMessage EnsureAssistantMessage(IList<NativeConversationMessage> messages)
    {
        if (messages.Count > 0 && messages[^1].Role == MessageRole.Assistant && messages[^1].IsStreaming)
        {
            return messages[^1];
        }
        var msg = new NativeConversationMessage { Role = MessageRole.Assistant, IsStreaming = true };
        messages.Add(msg);
        return msg;
    }

    private static string? ExtractDeltaField(JsonElement data, string property)
    {
        if (data.ValueKind != JsonValueKind.Object) return null;
        return data.TryGetProperty(property, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;
    }

    private static string? ExtractThinkingText(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object) return null;
        if (data.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
        {
            var sb = new StringBuilder();
            foreach (var part in content.EnumerateArray())
            {
                var type = part.TryGetProperty("type", out var tp) ? tp.GetString() : null;
                if (type is "thinking" or "reasoning")
                {
                    var text = part.TryGetProperty("thinking", out var t1) ? t1.GetString()
                        : (part.TryGetProperty("text", out var t2) ? t2.GetString() : null);
                    if (!string.IsNullOrEmpty(text))
                    {
                        if (sb.Length > 0) sb.Append('\n');
                        sb.Append(text);
                    }
                }
            }
            if (sb.Length > 0) return sb.ToString();
        }
        return null;
    }

    private static string? ExtractContentText(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object) return null;
        if (data.TryGetProperty("text", out var direct) && direct.ValueKind == JsonValueKind.String)
        {
            return direct.GetString();
        }
        if (data.TryGetProperty("content", out var content))
        {
            if (content.ValueKind == JsonValueKind.String) return content.GetString();
            if (content.ValueKind == JsonValueKind.Array)
            {
                var sb = new StringBuilder();
                foreach (var part in content.EnumerateArray())
                {
                    var type = part.TryGetProperty("type", out var tp) ? tp.GetString() : null;
                    if (type == "text" && part.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                    {
                        if (sb.Length > 0) sb.Append('\n');
                        sb.Append(t.GetString());
                    }
                }
                return sb.Length > 0 ? sb.ToString() : null;
            }
        }
        if (data.TryGetProperty("message", out var nested) && nested.ValueKind == JsonValueKind.Object)
        {
            return ExtractContentText(nested);
        }
        return null;
    }
}
