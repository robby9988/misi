using System.Runtime.CompilerServices;
using System.Text.Json;
using Misi.Native.Core.Rendering;
using Xunit;

namespace Misi.Native.Tests;

public sealed class SessionTranscriptTests
{
    private static JsonElement Opening() => JsonSerializer.SerializeToElement(new
    {
        type = "snapshot", cursor = 1,
        records = new[] { new { type = "event", @event = new { type = "user/message", seq = 1, data = new { text = "Hello" } } } },
        assistantStream = new
        {
            revision = 3,
            activeAttempt = new
            {
                attemptId = "a", nextIndex = 2,
                stream = new[]
                {
                    new { type = "reasoning-chunks", texts = new[] { "reason" } },
                    new { type = "text-chunks", texts = new[] { "open" } },
                },
            },
        },
    });

    private static JsonElement Chunk(int index) => JsonSerializer.SerializeToElement(new
    {
        type = "assistant-stream",
        frame = new
        {
            type = "chunk", revision = index + 2, attemptId = "a", index,
            chunk = new { type = "text-delta", text = "😀abcdef" },
        },
    });

    [Fact]
    public void ReconnectReplacesDraftAndDurableMessageWins()
    {
        var messages = new List<NativeConversationMessage>();
        var transcript = new SessionTranscript(messages);
        transcript.Apply(Opening());
        transcript.Apply(Chunk(2));
        transcript.Apply(Opening());
        transcript.Apply(Chunk(2));
        transcript.Apply(Chunk(2));
        Assert.Equal(2, messages.Count);
        Assert.Equal("open😀abcdef", messages[1].RawText);
        Assert.Equal("reason", messages[1].ThinkingText);
        Assert.Throws<InvalidDataException>(() => transcript.Apply(Chunk(4)));
        transcript.Apply(Opening());
        var committed = JsonSerializer.SerializeToElement(new
        {
            type = "event", @event = new
            {
                type = "assistant/message", seq = 2,
                data = new { message = new { content = new[] { new { type = "text", text = "final" } } } },
            },
        });
        transcript.Apply(committed);
        transcript.Apply(committed);
        transcript.Apply(JsonSerializer.SerializeToElement(new
        {
            type = "assistant-stream",
            frame = new { type = "end", attemptId = "a", revision = 4, index = 2, outcome = new { kind = "committed" } },
        }));
        Assert.Equal(2, messages.Count);
        Assert.Equal("final", messages[1].RawText);
        Assert.False(messages[1].IsStreaming);
        Assert.True(transcript.Running);
    }

    [Fact]
    public void CancelledLongAttemptReleasesItsTextAndKeepsThePrompt()
    {
        var messages = new List<NativeConversationMessage>();
        var transcript = new SessionTranscript(messages);
        var released = ReplayAndCancel(transcript, messages);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(released.IsAlive);
        Assert.False(transcript.Running);
        Assert.Equal("Hello", Assert.Single(messages).RawText);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference ReplayAndCancel(SessionTranscript transcript, List<NativeConversationMessage> messages)
    {
        transcript.Apply(Opening());
        for (var index = 2; index < 50002; index++) transcript.Apply(Chunk(index));
        Assert.Equal(400004, messages[1].RawText.Length);
        var draft = new WeakReference(messages[1]);
        transcript.Apply(JsonSerializer.SerializeToElement(new
        {
            type = "assistant-stream",
            frame = new { type = "end", attemptId = "a", revision = 50004, index = 50002, outcome = new { kind = "abandoned" } },
        }));
        transcript.Apply(JsonSerializer.SerializeToElement(new
        {
            type = "event", @event = new { type = "turn/end", seq = 2, data = new { } },
        }));
        return draft;
    }
}
