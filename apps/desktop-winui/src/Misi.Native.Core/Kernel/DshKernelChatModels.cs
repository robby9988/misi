using System.Text.Json;

namespace Misi.Native.Core.Kernel;

/// <summary>Reuse the session directory and ID together. Omitted compression follows the existing log.</summary>
public sealed record NativeChatRequest(
    string SessionDir, string SessionId, string BaseUrl, string ApiKey, string Model, string Input,
    string? Cwd = null, string? Compression = null, uint? MaxTokens = null,
    IReadOnlyDictionary<string, string>? Headers = null,
    bool? EnableReadOnlyTools = null, uint? MaxSteps = null, string? SystemPrompt = null)
{
    public override string ToString() => nameof(NativeChatRequest);
}

/// <summary>An empty batch can indicate a timeout. Only Done marks the end of the queue.</summary>
public sealed record NativeChatPollBatch(NativeChatFrame[] Frames, bool Done);

public sealed record NativeChatEndReason(string Kind, JsonElement? Reason, JsonElement? Error);

/// <summary>Event retains the complete V4 envelope for the transcript parser.</summary>
public sealed record NativeChatFrame(
    string Type, uint? Index, string? Text, ulong? Seq, JsonElement? Event,
    string? Code, string? Message, int? Status, double? ProviderRetryAfterMs, NativeChatEndReason? Reason);
