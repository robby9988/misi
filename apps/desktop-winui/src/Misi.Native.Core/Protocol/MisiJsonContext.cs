using System.Text.Json;
using System.Text.Json.Serialization;
using Misi.Native.Core.Experience;
using Misi.Native.Core.Multimodal;
using Misi.Native.Core.OfficeNative;
using Misi.Native.Core.SystemIntegration;

namespace Misi.Native.Core.Protocol;

/// <summary>Typed RPC request envelope for source-generated UTF-8 JSON serialization.</summary>
public sealed record RpcRequestEnvelope(string Type, string RpcId, string Method, RpcRequestPayload Payload);

/// <summary>Typed RPC request payload wrapper carrying the <c>args</c> object.</summary>
public sealed record RpcRequestPayload(JsonElement Args);

/// <summary>Typed RPC server response envelope for source-generated deserialization.</summary>
public sealed record RpcResponseEnvelope(string? Type, string? RpcId, RpcResponseResult Result);

/// <summary>Typed RPC result section containing <c>ok</c>, <c>value</c>, and <c>error</c>.</summary>
public sealed record RpcResponseResult(bool Ok, JsonElement Value, JsonElement Error);

/// <summary>Typed Mux stream open control frame.</summary>
public sealed record MuxOpenFrame(string Type, string StreamId, string Endpoint, RpcRequestPayload Payload);

/// <summary>Typed Mux stream uplink item frame.</summary>
public sealed record MuxItemFrame(string Type, string StreamId, JsonElement Value);

/// <summary>Typed Mux stream end control frame.</summary>
public sealed record MuxEndFrame(string Type, string StreamId);

/// <summary>Typed Mux stream cancel control frame.</summary>
public sealed record MuxCancelFrame(string Type, string StreamId);

/// <summary>Desktop Host <c>--stdio-ipc</c> authentication handshake command.</summary>
public sealed record HostDesktopAuthCommand(string Type, string Secret);

/// <summary>Desktop Host <c>--stdio-ipc</c> graceful shutdown command.</summary>
public sealed record HostShutdownCommand(string Type);

/// <summary>Shared-texture named-pipe endpoint metadata reported to the Desktop Host.</summary>
public sealed record HostSharedTextureIngressInfo(string Endpoint);

/// <summary>Shared-texture native hop addon path reported to the Desktop Host.</summary>
public sealed record HostSharedTextureHopInfo(string Addon);

/// <summary>Supported shared-texture capabilities reply payload.</summary>
public sealed record HostSharedTextureCapabilitiesSupported(
    bool Supported,
    int Pid,
    HostSharedTextureIngressInfo Ingress,
    HostSharedTextureHopInfo Hop);

/// <summary>Unsupported shared-texture capabilities reply payload.</summary>
public sealed record HostSharedTextureCapabilitiesUnsupported(
    bool Supported,
    int Pid,
    string Reason);

/// <summary>NDJSON reply carrying supported shared-texture capabilities.</summary>
public sealed record HostSharedTextureSupportedReply(
    string Type,
    long RequestId,
    HostSharedTextureCapabilitiesSupported Value);

/// <summary>NDJSON reply carrying unsupported shared-texture capabilities.</summary>
public sealed record HostSharedTextureUnsupportedReply(
    string Type,
    long RequestId,
    HostSharedTextureCapabilitiesUnsupported Value);

/// <summary>NDJSON reply carrying the DXGI hardware adapter LUID.</summary>
public sealed record HostSharedTextureAdapterReply(
    string Type,
    long RequestId,
    string? Value);

/// <summary>Shared-texture transport options passed to the legacy host bridge.</summary>
public sealed record TextureIngressOptions(string Endpoint, int Pid, string Directory, string Adapter);

/// <summary>Legacy host-bridge <c>start</c> NDJSON command.</summary>
public sealed record HostLegacyStartCommand(
    TextureIngressOptions? Textures,
    string Type,
    string Secret,
    string RepoRoot,
    string? HostEntry,
    string? RuntimeDir,
    string? PrimaryRuntime,
    string? ProfileDir,
    string? HomeDir,
    string? CompileCacheDir);

/// <summary>Initial runtime profile <c>package.json</c> manifest.</summary>
public sealed record HostProfileManifest(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("private")] bool Private,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("dsh")] HostProfileDsh Dsh);

/// <summary>Nested <c>dsh</c> section of the profile manifest.</summary>
public sealed record HostProfileDsh(HostProfileSection Profile);

/// <summary>Nested <c>dsh.profile</c> section containing bundle names.</summary>
public sealed record HostProfileSection(string[] Bundles);

/// <summary>
/// Source-generated <see cref="JsonSerializerContext"/> covering hot RPC envelopes,
/// Mux control frames, Desktop Host NDJSON commands, and core DTOs without runtime reflection.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(RpcRequestEnvelope))]
[JsonSerializable(typeof(RpcRequestPayload))]
[JsonSerializable(typeof(RpcResponseEnvelope))]
[JsonSerializable(typeof(RpcResponseResult))]
[JsonSerializable(typeof(MuxOpenFrame))]
[JsonSerializable(typeof(MuxItemFrame))]
[JsonSerializable(typeof(MuxEndFrame))]
[JsonSerializable(typeof(MuxCancelFrame))]
[JsonSerializable(typeof(HostDesktopAuthCommand))]
[JsonSerializable(typeof(HostShutdownCommand))]
[JsonSerializable(typeof(HostSharedTextureSupportedReply))]
[JsonSerializable(typeof(HostSharedTextureUnsupportedReply))]
[JsonSerializable(typeof(HostSharedTextureAdapterReply))]
[JsonSerializable(typeof(TextureIngressOptions))]
[JsonSerializable(typeof(HostLegacyStartCommand))]
[JsonSerializable(typeof(HostProfileManifest))]
[JsonSerializable(typeof(UiPreferences))]
[JsonSerializable(typeof(MultimodalPreferences))]
[JsonSerializable(typeof(TrayPreferences))]
[JsonSerializable(typeof(OfficeInfo))]
[JsonSerializable(typeof(OfficePart))]
[JsonSerializable(typeof(WorkspaceItem))]
[JsonSerializable(typeof(SessionSummaryItem))]
[JsonSerializable(typeof(ModelEffortOption))]
[JsonSerializable(typeof(ModelOption))]
[JsonSerializable(typeof(ModelCatalogSnapshot))]
[JsonSerializable(typeof(RemoteEventReady))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(List<string>))]
public sealed partial class MisiJsonContext : JsonSerializerContext
{
}

/// <summary>
/// Pretty-printed source-generated <see cref="JsonSerializerContext"/> for persisted
/// startup preference files and runtime manifests.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    WriteIndented = true)]
[JsonSerializable(typeof(UiPreferences))]
[JsonSerializable(typeof(MultimodalPreferences))]
[JsonSerializable(typeof(TrayPreferences))]
[JsonSerializable(typeof(HostProfileManifest))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(List<string>))]
public sealed partial class MisiIndentedJsonContext : JsonSerializerContext
{
}
