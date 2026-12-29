using System.Text.Json;
using Misi.Native.Core.Parity;
using Misi.Native.Core.Protocol;
using Misi.Native.Core.Security;

namespace Misi.Native.Core.PluginControls;

/// <summary>Host-owned index, version and account identities used by the management page.</summary>
public sealed class PluginControlClient(DshRpcClient rpc)
{
    public const int PageSize = 20;

    public Task<JsonElement> IndexesAsync(CancellationToken ct) =>
        rpc.CallRawAsync(RemoteEndpoint.PluginMarket.ListIndexes, new { }, ct);

    public async Task<bool> SaveIndexesAsync(string[] original, string[] urls, CancellationToken ct)
    {
        var current = await IndexesAsync(ct);
        if (!current.EnumerateArray().Select(index => Required(index, "url")).SequenceEqual(original))
            return false;
        await rpc.CallRawAsync(RemoteEndpoint.PluginMarket.SetIndexes, new { urls }, ct);
        return true;
    }

    public Task<JsonElement> SearchAsync(string url, string text, int offset, long? fetchedAt, CancellationToken ct)
    {
        var sort = new { kind = text.Length == 0 ? "index" : "relevance" };
        object query = fetchedAt is long snapshot
            ? new { text, sort, offset, limit = PageSize, fetchedAt = snapshot }
            : new { text, sort, offset, limit = PageSize, refresh = true };
        return rpc.CallRawAsync(RemoteEndpoint.PluginMarket.Search, new { url, query }, ct);
    }

    public Task<JsonElement> DetailAsync(string url, string name, string version, CancellationToken ct) =>
        rpc.CallRawAsync(RemoteEndpoint.PluginMarket.ReadEntryDetail, new { url, name, version, language = "zh-CN" }, ct);

    public Task<JsonElement> ExemptionsAsync(CancellationToken ct) =>
        rpc.CallRawAsync(RemoteEndpoint.PluginManager.ListVersionExemptions, new { }, ct);

    public Task<JsonElement> SetExemptionAsync(string packageVersion, string runtimeVersion, bool enabled, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(runtimeVersion);
        object args = enabled ? new { packageVersion, runtimeVersion, enabled, acceptRisk = true }
                              : new { packageVersion, runtimeVersion, enabled };
        return rpc.CallRawAsync(RemoteEndpoint.PluginManager.SetVersionExemption, args, ct);
    }

    public Task<JsonElement> AccountActionAsync(JsonElement account, JsonElement command, CancellationToken ct)
    {
        var key = Required(account, "key");
        return Required(command, "kind") switch
        {
            "start" => rpc.CallRawAsync(RemoteEndpoint.ConnectorAccounts.Start, new { key, operation = Required(command, "operation") }, ct),
            "cancel" => rpc.CallRawAsync(RemoteEndpoint.ConnectorAccounts.Cancel, new { key, id = Required(account.GetProperty("operation"), "id") }, ct),
            _ => throw new InvalidDataException("Unknown account operation.")
        };
    }

    public static Task<MuxStreamHandle> WatchAccountsAsync(RemoteMuxClient mux, CancellationToken ct) =>
        mux.OpenStreamAsync(RemoteEndpoint.ConnectorAccounts.Watch, new { }, ct);

    public Task<JsonElement> UpdateBundleAsync(string name, string version, string spec, CancellationToken ct) =>
        rpc.CallRawAsync(RemoteEndpoint.PluginManager.UpdateBundle, new { name, version, options = new { spec } }, ct);

    public static Uri? AuthorizationUri(JsonElement account)
    {
        if (!account.TryGetProperty("operation", out var op) || !op.TryGetProperty("authorizationUrl", out var url))
            return null;
        var validated = DesktopBoundarySecurity.ValidateExternalOpenUri(
            url.GetString(),
            requireHttps: true,
            allowLoopbackHttp: true);
        return validated.IsValid ? validated.Value : null;
    }

    public static string Required(JsonElement item, string key) =>
        item.GetProperty(key).GetString() is { Length: > 0 } value ? value : throw new InvalidDataException(key);

    public static string Copy(JsonElement item, string key)
    {
        if (!item.TryGetProperty(key, out var value)) return "";
        if (value.ValueKind == JsonValueKind.String) return value.GetString()!;
        if (value.ValueKind == JsonValueKind.Object)
            foreach (var locale in new[] { "zh-CN", "zh-cn", "zh-Hans", "zh-hans", "zh", "en" })
                if (value.TryGetProperty(locale, out var text)) return text.GetString() ?? "";
        return "";
    }

    /// <summary>Keep the market's exact manifest identity and optional registry alongside its install spec.</summary>
    public async Task<string> InstallAsync(string name, JsonElement listing, CancellationToken ct)
    {
        var version = Required(listing, "version");
        var install = listing.GetProperty("install");
        var spec = Required(install, "spec");
        var installer = new ExtensionInstaller(rpc);
        var registry = install.TryGetProperty("registry", out var source) ? source.GetString() : null;
        var inspection = registry is null ? await installer.InspectAsync(spec, ct)
            : await rpc.CallAsync<ExtensionInspectResult>(RemoteEndpoint.PluginManager.Inspect, new { spec, options = new { registry } }, ct)
                ?? throw new InvalidDataException("Missing inspection.");
        if (!inspection.Accepted) return ExtensionInstallText.Refusal(inspection);
        ct.ThrowIfCancellationRequested();
        var requestId = Guid.NewGuid().ToString("N");
        var expected = new { name, version };
        object options = registry is null
            ? new { requestId, enabled = true, saveExact = true, expected }
            : new { requestId, enabled = true, saveExact = true, expected, registry };
        ExtensionChangeResult? change;
        try
        {
            change = await rpc.CallAsync<ExtensionChangeResult>(RemoteEndpoint.PluginManager.InstallBundle, new { spec, options }, ct);
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is HttpRequestException or OperationCanceledException)
        {
            change = await installer.WaitForInstallAsync(requestId, ct);
        }
        if (change is null) return "无法确认安装结果，请刷新扩展列表";
        if (ExtensionInstallText.NeedsBuildApproval(change)) return "请在扩展页检查并批准脚本：" + ExtensionInstallText.Pending(change);
        return ExtensionInstallText.Applied(change, name);
    }
}
