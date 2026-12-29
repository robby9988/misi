using System.Globalization;
using System.Text.Json;
using Misi.Native.Core.Parity;

namespace Misi.Native.Core.Protocol;

public sealed record Appearance(string Preference, int FontSize, long Revision, bool Writable);
public sealed record CredentialState(string Reference, bool Configured, bool Writable);
public sealed record AccountState(string Status, LoginAttempt? Attempt);
public sealed record LoginAttempt(string Id, string Phase, Uri? AuthorizeUrl)
{
    public bool Pending => Phase is "initializing" or "waiting-browser" or "exchanging" or "committing";
    public override string ToString() => Phase;
}

/// <summary>Reads the mounted DeepSeek reference and writes only the settings revision shown in the editor.</summary>
public sealed class HostSettings(DshRpcClient rpc)
{
    private static object Client => new
    {
        version = typeof(HostSettings).Assembly.GetName().Version!.ToString(3),
        locale = CultureInfo.CurrentUICulture.Name,
        timezoneOffsetSeconds = (int)DateTimeOffset.Now.Offset.TotalSeconds,
    };

    public async Task<AccountState> AccountAsync(CancellationToken ct = default) =>
        await rpc.CallAsync<AccountState>(RemoteEndpoint.Account.GetState, new { }, ct).ConfigureAwait(false)
        ?? throw new InvalidDataException("Missing account state.");

    public async Task<AccountState> StartLoginAsync(CancellationToken ct) =>
        await rpc.CallAsync<AccountState>(RemoteEndpoint.Account.StartSignIn,
            new { client = Client, callbackOrigin = rpc.Origin, loginSource = "desktop" }, ct).ConfigureAwait(false)
        ?? throw new InvalidDataException("Missing sign-in attempt.");

    public Task CancelLoginAsync(string attemptId, CancellationToken ct) =>
        rpc.CallRawAsync(RemoteEndpoint.Account.CancelSignIn, new { attemptId }, ct);

    public Task SignOutAsync(CancellationToken ct) =>
        rpc.CallRawAsync(RemoteEndpoint.Account.SignOut, new { client = Client }, ct);

    public async Task<CredentialState> CredentialAsync(CancellationToken ct = default)
    {
        var settings = await rpc.CallRawAsync(RemoteEndpoint.Settings.Describe, new { }, ct).ConfigureAwait(false);
        var reference = Namespace(settings, "llm-deepseek").GetProperty("value").GetProperty("apiKeyEnv").GetString()
            ?? throw new InvalidDataException("Missing DeepSeek credential reference.");
        var result = await rpc.CallRawAsync(RemoteEndpoint.Credentials.Describe, new { refs = new[] { reference } }, ct).ConfigureAwait(false);
        var info = result.GetProperty(reference);
        return new(reference, info.GetProperty("configured").GetBoolean(), info.GetProperty("writable").GetBoolean());
    }

    public Task SetKeyAsync(CredentialState credential, string value, CancellationToken ct) =>
        rpc.CallRawAsync(RemoteEndpoint.Credentials.Set, new { @ref = credential.Reference, value }, ct);

    public Task RemoveKeyAsync(CredentialState credential, CancellationToken ct) =>
        rpc.CallRawAsync(RemoteEndpoint.Credentials.Unset, new { @ref = credential.Reference }, ct);

    public async Task<Appearance> AppearanceAsync(CancellationToken ct = default)
    {
        var settings = await rpc.CallRawAsync(RemoteEndpoint.Settings.Describe, new { }, ct).ConfigureAwait(false);
        return ReadAppearance(Namespace(settings, "ui-theme"), settings.GetProperty("writable").GetBoolean());
    }

    public async Task<Appearance> SaveAppearanceAsync(Appearance draft, CancellationToken ct = default)
    {
        var updated = await rpc.CallRawAsync(RemoteEndpoint.Settings.Update, new
        {
            ns = "ui-theme",
            patch = new { draft.Preference, draft.FontSize },
            expectedRevision = draft.Revision,
        }, ct).ConfigureAwait(false);
        return ReadAppearance(updated, draft.Writable);
    }

    public async Task<WorkPreferences> PreferencesAsync(CancellationToken ct)
    {
        var settings = await rpc.CallRawAsync(RemoteEndpoint.Settings.Describe, new { }, ct).ConfigureAwait(false);
        var appearance = ReadAppearance(Namespace(settings, "ui-theme"), settings.GetProperty("writable").GetBoolean());
        var tools = Namespace(settings, "agent-loop");
        var agents = Namespace(settings, "subagent");
        var limits = agents.GetProperty("value");
        return new(appearance, tools.GetProperty("value").GetProperty("maxParallelToolCalls").GetInt32(),
            tools.GetProperty("revision").GetInt64(), limits.GetProperty("maxDepth").GetInt32(),
            limits.GetProperty("maxActiveSubagents").GetInt32(), agents.GetProperty("revision").GetInt64());
    }

    public Task SaveLimitAsync(WorkPreferences current, string field, int value, CancellationToken ct)
    {
        if (!current.Appearance.Writable) throw new InvalidOperationException("Read-only settings.");
        var (ns, revision) = field switch
        {
            "maxParallelToolCalls" => ("agent-loop", current.ToolsRevision),
            "maxDepth" or "maxActiveSubagents" => ("subagent", current.AgentsRevision),
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };
        if (value < (field == "maxDepth" ? 0 : 1)) throw new ArgumentOutOfRangeException(nameof(value));
        return rpc.CallRawAsync(RemoteEndpoint.Settings.Update, new
        {
            ns, patch = new Dictionary<string, int> { [field] = value }, expectedRevision = revision,
        }, ct);
    }

    private static async Task<bool> CanManageAsync(RemoteMuxClient mux, CancellationToken ct)
    {
        await using var stream = await mux.OpenStreamAsync(RemoteEndpoint.RemoteAccess.Follow, new { }, ct).ConfigureAwait(false);
        var frame = (await stream.Reader.ReadAsync(ct).ConfigureAwait(false)).Value;
        if (frame.GetProperty("type").GetString() != "baseline") return false;
        return frame.GetProperty("owner").GetBoolean() || frame.GetProperty("grants").EnumerateArray().Any(grant =>
            grant.GetProperty("resource").GetProperty("kind").GetString() == "global"
            && grant.GetProperty("actions").EnumerateArray().Any(action => action.GetString() == RemoteEndpoint.PluginManager.SetBundleEnabled.Name));
    }

    public async Task<ExtensionCatalog> ExtensionsAsync(RemoteMuxClient mux, CancellationToken ct)
    {
        var inventory = await rpc.CallRawAsync(RemoteEndpoint.PluginInventory.List, new { }, ct).ConfigureAwait(false);
        if (!inventory.TryGetProperty("managementAvailable", out var available) || !available.GetBoolean())
            return new(false, []);
        var bundles = await rpc.CallAsync<ExtensionBundle[]>(RemoteEndpoint.PluginManager.ListBundles, new { }, ct).ConfigureAwait(false)
            ?? throw new InvalidDataException("Missing bundle list.");
        return new(await CanManageAsync(mux, ct).ConfigureAwait(false), bundles);
    }

    public async Task<string> SetExtensionAsync(RemoteMuxClient mux, ExtensionBundle bundle, bool enabled, CancellationToken ct)
    {
        if (!bundle.CanToggle || !await CanManageAsync(mux, ct).ConfigureAwait(false))
            throw new InvalidOperationException("Read-only extension.");
        var change = await rpc.CallRawAsync(RemoteEndpoint.PluginManager.SetBundleEnabled, new { bundle.Name, enabled }, ct).ConfigureAwait(false);
        return change.GetProperty("application").GetString() ?? throw new InvalidDataException("Missing change outcome.");
    }

    public Task<JsonElement> BundleDetailAsync(string? name, string language, CancellationToken ct) =>
        rpc.CallRawAsync(RemoteEndpoint.PluginManager.ReadBundleDetail, new { name, language }, ct);

    private static JsonElement Namespace(JsonElement settings, string name) =>
        settings.GetProperty("namespaces").EnumerateArray().Single(item => item.GetProperty("ns").GetString() == name);

    private static Appearance ReadAppearance(JsonElement item, bool writable)
    {
        var value = item.GetProperty("value");
        return new(value.GetProperty("preference").GetString()!, value.GetProperty("fontSize").GetInt32(),
            item.GetProperty("revision").GetInt64(), writable);
    }
}
