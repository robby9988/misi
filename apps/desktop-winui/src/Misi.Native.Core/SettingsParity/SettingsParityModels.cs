using System.Text.Json;

namespace Misi.Native.Core.SettingsParity;

/// <summary>One redacted settings namespace view as the wire returns it.</summary>
public sealed record NamespaceView(
    string Ns,
    bool AutoGenerate,
    JsonElement Schema,
    JsonElement Value,
    JsonElement Base,
    JsonElement User,
    bool HasUser,
    long Revision,
    SettingsSecretView[] Secrets)
{
    /// <summary>Read one top-level field of the resolved value when present.</summary>
    public JsonElement Field(string name) =>
        Value.ValueKind == JsonValueKind.Object && Value.TryGetProperty(name, out var found) ? found : default;

    /// <summary>Whether a top-level field of the resolved value holds a scalar or object.</summary>
    public bool HasField(string name) => Field(name).ValueKind != JsonValueKind.Undefined;

    /// <summary>Whether the user layer overrides a top-level field, marking it user-edited.</summary>
    public bool IsUserOverridden(string name) =>
        HasUser && User.ValueKind == JsonValueKind.Object && User.TryGetProperty(name, out _);
}

/// <summary>One schema-declared secret slot with its configured state.</summary>
public sealed record SettingsSecretView(string[] Path, bool Set);

/// <summary>Whole settings/describe answer: provider writability, document presence, and every namespace.</summary>
public sealed record SettingsDocumentView(bool Writable, bool HasDocument, NamespaceView[] Namespaces)
{
    public NamespaceView? Namespace(string name) =>
        Namespaces.FirstOrDefault(item => item.Ns == name);
}

/// <summary>credentials/describe answer for one reference.</summary>
public sealed record CredentialInfo(string Reference, bool Configured, bool Writable, string? Source, string? Masked);

/// <summary>One live provider route from llm/listProviders.</summary>
public sealed record LlmProviderInfo(string Id, string Name);

/// <summary>One declared configurable provider from llm/listConfigurableProviders.</summary>
public sealed record LlmConfigurableProviderInfo(
    string Provider,
    string DisplayName,
    string SettingsNs,
    string[] SettingsPath,
    bool? Declared,
    string? DefaultBaseURL,
    string[] BaseURLEnv,
    string[] NativeAuthEnv,
    bool SupportsOAuth,
    string? Error);

/// <summary>One selectable permission preset from permissionPresets/catalog.</summary>
public sealed record PermissionPresetOption(string Value, string Name, string? Description);

/// <summary>Process-level permission catalog with the effective new-session default.</summary>
public sealed record PermissionCatalogView(
    PermissionPresetOption[] Options,
    PermissionPresetOption[] DefaultOptions,
    string DefaultPreset);
