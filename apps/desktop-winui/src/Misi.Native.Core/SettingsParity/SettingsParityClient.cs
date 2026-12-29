using System.Text.Json;
using Misi.Native.Core.Parity;
using Misi.Native.Core.Protocol;

namespace Misi.Native.Core.SettingsParity;

/// <summary>
/// WinUI client for the settings-domain wire surface: settings/describe and
/// its three write forms, the credentials namespace, the llm provider
/// directory, and the permission preset catalog. Parses the exact wire shapes
/// and classifies refusals so callers can show actionable feedback.
/// </summary>
public sealed class SettingsParityClient(DshRpcClient rpc)
{
    private readonly DshRpcClient _rpc = rpc;

    public async Task<SettingsDocumentView> DescribeAsync(CancellationToken ct = default)
    {
        var raw = await _rpc.CallRawAsync(RemoteEndpoint.Settings.Describe, new { }, ct).ConfigureAwait(false);
        return ParseDescribe(raw);
    }

    /// <summary>Merge a patch into one namespace's user section at the caller's revision.</summary>
    public Task<NamespaceView> UpdateAsync(string ns, IReadOnlyDictionary<string, JsonElement> patch,
        long expectedRevision, CancellationToken ct = default) =>
        WriteAsync(RemoteEndpoint.Settings.Update, new { ns, patch, expectedRevision }, ct);

    public Task<NamespaceView> SetFieldAsync(string ns, string field, string? value,
        long expectedRevision, CancellationToken ct)
    {
        object change = value == null ? new { op = "unset", path = new[] { field } }
            : new { op = "set", path = new[] { field }, value };
        return WriteAsync(RemoteEndpoint.Settings.Mutate, new { ns, ops = new[] { change }, expectedRevision }, ct);
    }

    public async Task OpenDocumentAsync(CancellationToken ct)
    {
        var reply = await _rpc.CallRawAsync(RemoteEndpoint.Settings.OpenSettingsDocument, new { }, ct);
        if (!reply.GetProperty("opened").GetBoolean()) throw new InvalidDataException("Settings editor did not open");
    }

    /// <summary>Replace one namespace's user section wholesale.</summary>
    public Task<NamespaceView> ReplaceAsync(string ns, IReadOnlyDictionary<string, JsonElement> section,
        long expectedRevision, CancellationToken ct = default) =>
        WriteAsync(RemoteEndpoint.Settings.Replace, new { ns, section, expectedRevision }, ct);

    /// <summary>Describe several credential references in one batch.</summary>
    public async Task<Dictionary<string, CredentialInfo>> CredentialsAsync(string[] refs, CancellationToken ct = default)
    {
        var raw = await _rpc.CallRawAsync(RemoteEndpoint.Credentials.Describe, new { refs }, ct).ConfigureAwait(false);
        var result = new Dictionary<string, CredentialInfo>(StringComparer.Ordinal);
        if (raw.ValueKind != JsonValueKind.Object) throw new InvalidDataException("credentials/describe returned a non-object value");
        foreach (var item in raw.EnumerateObject())
        {
            result[item.Name] = new(
                item.Name,
                item.Value.GetProperty("configured").GetBoolean(),
                item.Value.GetProperty("writable").GetBoolean(),
                item.Value.TryGetProperty("source", out var source) ? source.GetString() : null,
                item.Value.TryGetProperty("masked", out var masked) ? masked.GetString() : null);
        }
        return result;
    }

    /// <summary>Store one credential value; the value crosses the wire in this direction only.</summary>
    public Task SetCredentialAsync(string reference, string value, CancellationToken ct = default) =>
        _rpc.CallRawAsync(RemoteEndpoint.Credentials.Set, new { @ref = reference, value }, ct);

    /// <summary>Remove one stored credential value.</summary>
    public Task UnsetCredentialAsync(string reference, CancellationToken ct = default) =>
        _rpc.CallRawAsync(RemoteEndpoint.Credentials.Unset, new { @ref = reference }, ct);

    public async Task<LlmProviderInfo[]> ListProvidersAsync(CancellationToken ct = default)
    {
        var raw = await _rpc.CallRawAsync(RemoteEndpoint.Llm.ListProviders, new { }, ct).ConfigureAwait(false);
        if (raw.ValueKind != JsonValueKind.Array) throw new InvalidDataException("llm/listProviders returned a non-array value");
        return raw.EnumerateArray().Select(item => new LlmProviderInfo(
            item.GetProperty("id").GetString() ?? "",
            item.GetProperty("name").GetString() ?? "")).ToArray();
    }

    public async Task<LlmConfigurableProviderInfo[]> ListConfigurableProvidersAsync(CancellationToken ct = default)
    {
        var raw = await _rpc.CallRawAsync(RemoteEndpoint.Llm.ListConfigurableProviders, new { }, ct).ConfigureAwait(false);
        if (raw.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("llm/listConfigurableProviders returned a non-array value");
        }
        return raw.EnumerateArray().Select(ParseConfigurable).ToArray();
    }

    public async Task<PermissionCatalogView> PermissionCatalogAsync(CancellationToken ct = default)
    {
        var raw = await _rpc.CallRawAsync(RemoteEndpoint.PermissionPresets.Catalog, new { }, ct).ConfigureAwait(false);
        return new(
            ParsePresets(raw.GetProperty("options")),
            ParsePresets(raw.GetProperty("defaultOptions")),
            raw.GetProperty("defaultPreset").GetString() ?? "");
    }

    /// <summary>
    /// Switch one live Session's permission preset. Refused for persisted-only
    /// or unknown sessions; the error carries the host message.
    /// </summary>
    public Task PermissionSetAsync(string sessionId, string preset, CancellationToken ct = default) =>
        _rpc.CallRawAsync(RemoteEndpoint.PermissionPresets.Set, new { request = new { sessionId, preset } }, ct);

    public Task<JsonElement> DiscoverModelsAsync(LlmConfigurableProviderInfo provider, CancellationToken ct) =>
        _rpc.CallRawAsync(RemoteEndpoint.Llm.DiscoverModels, new { settingsNs = provider.SettingsNs, request = new { provider = provider.Provider } }, ct);

    public Task<JsonElement> PricingCatalogAsync(CancellationToken ct) =>
        _rpc.CallRawAsync(RemoteEndpoint.Insights.ListPricingCatalog, new { }, ct);

    private async Task<NamespaceView> WriteAsync(RemoteEndpoint endpoint, object payload, CancellationToken ct)
    {
        var raw = await _rpc.CallRawAsync(endpoint, payload, ct).ConfigureAwait(false);
        return ParseNamespace(raw);
    }

    internal static SettingsDocumentView ParseDescribe(JsonElement raw)
    {
        var writable = raw.GetProperty("writable").GetBoolean();
        var hasDocument = raw.TryGetProperty("hasDocument", out var document) && document.GetBoolean();
        var namespaces = raw.GetProperty("namespaces").EnumerateArray().Select(ParseNamespace).ToArray();
        return new(writable, hasDocument, namespaces);
    }

    internal static NamespaceView ParseNamespace(JsonElement item)
    {
        var user = item.TryGetProperty("user", out var found) ? found : default;
        return new(
            item.GetProperty("ns").GetString() ?? "",
            item.GetProperty("autoGenerate").GetBoolean(),
            item.GetProperty("schema").Clone(),
            item.GetProperty("value").Clone(),
            item.TryGetProperty("base", out var baseLayer) ? baseLayer.Clone() : default,
            user.ValueKind == JsonValueKind.Undefined ? default : user.Clone(),
            user.ValueKind != JsonValueKind.Undefined,
            item.GetProperty("revision").GetInt64(),
            item.TryGetProperty("secrets", out var secrets)
                ? secrets.EnumerateArray().Select(secret => new SettingsSecretView(
                    secret.GetProperty("path").EnumerateArray().Select(step => step.GetString() ?? "").ToArray(),
                    secret.GetProperty("set").GetBoolean())).ToArray()
                : []);
    }

    private static LlmConfigurableProviderInfo ParseConfigurable(JsonElement item)
    {
        string[] Path() => item.TryGetProperty("settingsPath", out var path)
            ? path.EnumerateArray().Select(step => step.GetString() ?? "").ToArray() : [];
        string[] BaseUrlEnv() => item.TryGetProperty("baseURLEnv", out var env)
            ? env.EnumerateArray().Select(step => step.GetString() ?? "").ToArray() : [];
        return new(
            item.GetProperty("provider").GetString() ?? "",
            item.GetProperty("displayName").GetString() ?? "",
            item.GetProperty("settingsNs").GetString() ?? "",
            Path(),
            item.TryGetProperty("declared", out var declared) && declared.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? declared.GetBoolean() : null,
            item.TryGetProperty("defaultBaseURL", out var url) ? url.GetString() : null,
            BaseUrlEnv(),
            item.TryGetProperty("nativeAuth", out var auth)
                ? auth.GetProperty("env").EnumerateArray().Select(entry => entry.GetString() ?? "").ToArray() : [],
            auth.ValueKind == JsonValueKind.Object && auth.GetProperty("oauth").GetBoolean(),
            item.TryGetProperty("error", out var error) ? error.GetString() : null);
    }

    private static PermissionPresetOption[] ParsePresets(JsonElement array) =>
        array.EnumerateArray().Select(item => new PermissionPresetOption(
            item.GetProperty("value").GetString() ?? "",
            item.GetProperty("name").GetString() ?? "",
            item.TryGetProperty("description", out var description) ? description.GetString() : null)).ToArray();
}
