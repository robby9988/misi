using Misi.Native.Core.Experience;
using Misi.Native.Core.Parity;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Misi.Native.Core.Protocol;

namespace Misi.Native.Core.DynamicNative;

/// <summary>The Host stores a single Client manifest. Publish only on an explicit user decision.</summary>
public sealed class NativeInspection
{
    private static readonly ConditionalWeakTable<DshApiClient, NativeInspection> Clients = new();
    private readonly DshApiClient api;
    private readonly SemaphoreSlim writing = new(1);
    private volatile bool enabled;
    private volatile string status = AppStrings.Current[AppStringKeys.NativeLocalInspectionCapabilitiesUnpublished];
    public string Status => status;

    private NativeInspection(DshApiClient api) => this.api = api;
    public static NativeInspection For(DshApiClient api) => Clients.GetValue(api, client => new(client));

    private static readonly object[] Providers =
    [
        new
        {
            id = "WinUI", description = "Native desktop runtime capabilities.",
            methods = new[]
            {
                new
                {
                    name = "capabilities", description = "WinUI supports Host packages and a restricted JavaScript subset with native slots and approved host.call.",
                    inputSchema = new { type = "object", properties = new { }, additionalProperties = false },
                    outputSchema = new { type = "object", properties = new
                    {
                        hostOnlyPackages = new { type = "boolean" }, clientScripts = new { type = "boolean" }
                    }, required = new[] { "hostOnlyPackages", "clientScripts" }, additionalProperties = false }
                }
            }
        }
    ];

    public async Task Publish(bool publish, CancellationToken ct)
    {
        await writing.WaitAsync(ct);
        try
        {
            if (publish && api.Mux.ReadyInfo == null) throw new InvalidOperationException("Events unavailable.");
            status = AppStrings.Current[AppStringKeys.NativeWaitingForInventorySync];
            await api.Rpc.CallRawAsync(RemoteEndpoint.DynamicCordisRunner.SyncInspectManifest,
                new { providers = publish ? Providers : Array.Empty<object>() }, ct);
            api.Mux.BroadcastEventReceived -= Receive;
            enabled = publish;
            if (publish) api.Mux.BroadcastEventReceived += Receive;
            status = publish ? AppStrings.Current[AppStringKeys.NativeLocalManifestSentWaitingForAQuery] : AppStrings.Current[AppStringKeys.NativeEmptyManifestSent];
        }
        finally { writing.Release(); }
    }

    private void Receive(string name, JsonElement args)
    {
        if (enabled && name == "cordis/inspect-query" && args.ValueKind == JsonValueKind.Array && args.GetArrayLength() == 1)
            _ = Answer(args[0]);
    }

    private async Task Answer(JsonElement query)
    {
        try
        {
            if (query.GetProperty("provider").GetString() != "WinUI" ||
                query.GetProperty("method").GetString() != "capabilities") return;
            if (query.TryGetProperty("input", out var input) &&
                (input.ValueKind != JsonValueKind.Object || input.EnumerateObject().Any())) return;
            var agentId = query.GetProperty("agentId").GetString();
            var requestId = query.GetProperty("requestId").GetString();
            if (string.IsNullOrEmpty(agentId) || string.IsNullOrEmpty(requestId)) return;
            var result = await api.Rpc.CallRawAsync(RemoteEndpoint.DynamicCordisRunner.ResolveInspectQuery, new
            {
                agentId, requestId,
                resolution = new { ok = true, data = new { hostOnlyPackages = true, clientScripts = true } }
            });
            if (enabled) status = result.GetProperty("accepted").GetBoolean() ? AppStrings.Current[AppStringKeys.NativeLastLocalQueryReceived] : AppStrings.Current[AppStringKeys.NativeLastQueryExpiredOrUndelivered];
        }
        catch (Exception)
        {
            if (enabled) status = AppStrings.Current[AppStringKeys.NativeLocalInspectionReplyFailedCheckConnection];
        }
    }
}
