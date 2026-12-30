using System.Text.Json;
using System.Text.Json.Serialization;
using Misi.Native.Core.Protocol;

namespace Misi.Native.Core.Kernel;

public enum KernelCompression : uint { Auto, Zstd, None }

public sealed record KernelHeader(
    string Type, int Version, string Id, long CreatedAt, string? Cwd, string? ParentSession,
    bool IsSeeded, JsonElement? Origin, long DelegationDepth, string? AgentPreset);

public sealed record LocalSession(KernelHeader Header, string SessionFile, long UpdatedAt)
{
    public SessionSummaryItem ToSessionSummaryItem() =>
        new(Header.Id, Header.Id, Header.Cwd, UpdatedAt, Running: false, Blank: false);
}

public sealed record LocalSessionList(
    uint AbiVersion, long ElapsedMicros, LocalSession[] Items, int Skipped);

public sealed record KernelEvent(string Type, JsonElement Data)
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Fields { get; init; }
}

public sealed record LocalSessionSnapshot(
    uint AbiVersion, long ElapsedMicros, KernelHeader Header, KernelEvent[] Events,
    bool TornTailTruncated, long EventCount, long? LastEventAt, string? Title, string? Preview)
{
    public bool IndexHit { get; init; }
}
