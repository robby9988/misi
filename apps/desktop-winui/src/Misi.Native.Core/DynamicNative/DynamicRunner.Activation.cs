using Misi.Native.Core.Experience;
using Misi.Native.Core.Parity;
using System.Text.Json;

namespace Misi.Native.Core.DynamicNative;

public sealed partial class DynamicRunner
{
    private readonly Dictionary<string, DynamicClient> clients = [];
    private bool disposed;
    private bool activating;

    public bool Loaded(DynamicPlugin row) => clients.TryGetValue(row.PluginId, out var client) &&
        !client.Removed && client.AgentId == row.AgentId && client.Run == row.ActiveRun;

    public bool Retract(string pluginId, DynamicRun run)
    {
        if (!clients.TryGetValue(pluginId, out var client) || client.Run != run) return false;
        clients.Remove(pluginId);
        client.Dispose();
        return true;
    }

    public void Dispose()
    {
        disposed = true;
        foreach (var client in clients.Values) client.Dispose();
        clients.Clear();
    }

    /// <summary>Called only after confirmation of this exact package and request. No approval applies to future versions.</summary>
    public async Task<DynamicResult> Activate(DynamicPlugin row, DynamicPackage package, IDynamicSurface view, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (activating) throw new InvalidOperationException("Activation in progress.");
        activating = true;
        try
        {
            var before = await Inventory(ct);
            var current = before.SingleOrDefault(x => x.AgentId == row.AgentId && x.PluginId == row.PluginId);
            if (!row.Matches(current) || row.ClientMode(package) is not { } mode || disposed ||
                (Loaded(row) && row.ActiveRun?.PackageId == package.PackageId))
                return new(before, AppStrings.Current[AppStringKeys.NativeExtensionChangedOrAlreadyRunningLocallyVerify], true);
            ct.ThrowIfCancellationRequested();
            var requestId = row.LatestRun?.CanApprove == true ? row.LatestRun.ApprovalRequestId : null;
            // Retain the Host reply across navigation so we can settle a newly created run on cancellation.
            using var startup = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            var started = await rpc.CallRawAsync(RemoteEndpoint.DynamicCordisRunner.RunHostHalf, new
            {
                row.AgentId, row.PluginId, package.PackageId, mode, requestId, approveFutureVersions = false
            }, startup.Token);
            if (!started.GetProperty("ok").GetBoolean())
            {
                if (requestId != null)
                    await Resolve(row, requestId, new { ok = false, reason = "host-half-failed", message = AppStrings.Current[AppStringKeys.NativeHostStartupFailed] });
                return new(await Inventory(ct), AppStrings.Current[AppStringKeys.NativeHostStartupFailedCheckRunStatus], true);
            }

            var runId = started.GetProperty("pluginRunId").GetString();
            var startedHere = started.GetProperty("startedHere").GetBoolean();
            if (string.IsNullOrWhiteSpace(runId) || started.GetProperty("pluginId").GetString() != row.PluginId ||
                started.GetProperty("packageId").GetString() != package.PackageId ||
                (requestId != null && runId != row.LatestRun!.PluginRunId) ||
                (!startedHere && requestId == null && row.ActiveRun != new DynamicRun(package.PackageId, runId)))
                return new(await Inventory(ct), AppStrings.Current[AppStringKeys.NativeRunIdChangedRefreshStatus], true);

            var run = new DynamicRun(package.PackageId, runId);
            if (clients.Remove(row.PluginId, out var previous)) previous.Dispose();
            var client = new DynamicClient(rpc, row, run, view, ct);
            if (!disposed) clients.Add(row.PluginId, client);
            try
            {
                try
                {
                    ObjectDisposedException.ThrowIf(disposed, this);
                    ct.ThrowIfCancellationRequested();
                    var code = await Source(row with { ActiveRun = run }, client.Token);
                    await client.Load(code);
                }
                catch (Exception error)
                {
                    client.Dispose();
                    var message = error is ClientGuard or InvocationFailure ? error.Message : AppStrings.Current[AppStringKeys.NativeCannotLoadClientSource];
                    var failure = await Resolve(row, requestId, new
                    {
                        ok = false, reason = "client-half-failed", pluginRunId = runId, startedHere, message
                    });
                    if (requestId != null && !failure.GetProperty("accepted").GetBoolean())
                        message += AppStrings.Current[AppStringKeys.NativeRequestExpired];
                    return new(await Inventory(ct), message, true);
                }

                var result = await Resolve(row, requestId, new { ok = true, pluginRunId = runId });
                var accepted = requestId != null ? result.GetProperty("accepted").GetBoolean() :
                    result.GetProperty("ok").GetBoolean() && result.GetProperty("pluginId").GetString() == row.PluginId &&
                    result.GetProperty("packageId").GetString() == package.PackageId &&
                    result.GetProperty("pluginRunId").GetString() == runId;
                var rows = await Inventory(ct);
                var updated = rows.SingleOrDefault(r => r.AgentId == row.AgentId && r.PluginId == row.PluginId);
                if (!accepted || client.Removed || updated?.ActiveRun != run || updated.CurrentPackageId != package.PackageId ||
                    updated.LatestRun?.PluginRunId != runId || updated.LatestRun.Client.Status != "running")
                {
                    client.Dispose();
                    return new(rows, AppStrings.Current[AppStringKeys.NativeActivationMismatchRefreshToCheck], true);
                }
                var fault = await client.Display();
                return fault == null && !client.Removed ? new(rows, AppStrings.Current[AppStringKeys.NativeVersionLoadedLocally], false)
                    : new(await Inventory(ct), fault ?? AppStrings.Current[AppStringKeys.NativeRunWithdrawn], true);
            }
            catch
            {
                client.Dispose();
                throw;
            }
            finally
            {
                if (client.Removed) clients.Remove(row.PluginId);
            }
        }
        finally { activating = false; }
    }

    private async Task<JsonElement> Resolve(DynamicPlugin row, string? requestId, object resolution)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        if (requestId != null)
            return await rpc.CallRawAsync(RemoteEndpoint.DynamicCordisRunner.ResolveRequestRun, new { requestId, resolution }, timeout.Token);
        return await rpc.CallRawAsync(RemoteEndpoint.DynamicCordisRunner.SettleUserRun, new { row.AgentId, row.PluginId, resolution }, timeout.Token);
    }
}
