using System.Text.Json;
using Misi.Native.Core.Rendering;

namespace Misi.Native.Core.Kernel;

/// <summary>Detached transcript cards for the interval before the Host owns the window.</summary>
public static class WarmSessionPreview
{
    public static bool CanShow(bool cancelled, bool hostConnected, bool listLoaded, string? activeSessionId,
        int messageCount) => !cancelled && !hostConnected && !listLoaded && activeSessionId == null && messageCount == 0;

    public static List<NativeConversationMessage> BuildPreviewMessages(LocalSessionSnapshot snapshot, int maxMessages = 40)
    {
        List<NativeConversationMessage> messages = [];
        if (maxMessages <= 0) return messages;
        foreach (var entry in snapshot.Events)
        {
            if (entry.Type is not ("user/message" or "assistant/message" or "assistant/delta" or "llm/delta"
                or "tool/call" or "tool/result" or "turn/end")) continue;
            if (entry.Data.ValueKind != JsonValueKind.Object && entry.Type != "turn/end") continue;
            var count = messages.Count;
            try
            {
                var envelope = JsonSerializer.SerializeToElement(new
                {
                    type = entry.Type,
                    data = entry.Data.ValueKind == JsonValueKind.Undefined ? (JsonElement?)null : entry.Data,
                });
                TranscriptParser.ApplySessionEvent(messages, envelope);
            }
            catch (Exception error) when (error is InvalidOperationException or KeyNotFoundException or JsonException)
            {
                // A malformed content part can fail after the parser starts a new card.
                if (messages.Count > count) messages.RemoveAt(count);
            }
        }
        messages.RemoveAll(m => m.ContentLength == 0 && m.ThinkingLength == 0 && m.ToolCalls.Count == 0);
        if (messages.Count > maxMessages) messages.RemoveRange(0, messages.Count - maxMessages);
        foreach (var message in messages)
        {
            message.Finish();
            message.RawText = TranscriptParser.CapToolPreview(message.RawText);
            message.ThinkingText = TranscriptParser.CapToolPreview(message.ThinkingText);
        }
        return messages;
    }
}
