using Misi.Native.Core.Experience;
using Misi.Native.Core.Parity;
using System.Text.Json;
using Misi.Native.Core.Protocol;

namespace Misi.Native.Core.DynamicNative;

public sealed record DynamicPackage(string PackageId, string Name, string Purpose, bool HasHostHalf, bool HasClientHalf);
public sealed record DynamicRun(string PackageId, string PluginRunId);
public sealed record DynamicHalf(string Status, string[] WaitingFor);
public sealed record DynamicAttempt(string PackageId, string PluginRunId, string Status, string? ApprovalRequestId,
    bool? RequiresApproval, DynamicHalf Host, DynamicHalf Client, string? Mode = null)
{
    public bool CanReject => Status == "awaiting-approval" && RequiresApproval == true &&
        !string.IsNullOrEmpty(ApprovalRequestId);
    public bool CanApprove => Mode is "run" or "update" && (CanReject ||
        (RequiresApproval == false && Status is "starting-host" or "client-pending" && !string.IsNullOrEmpty(ApprovalRequestId)));
}

public sealed record DynamicPlugin(string AgentId, string PluginId, DynamicPackage[] Packages,
    string? CurrentPackageId, string? NextPackageId, DynamicRun? ActiveRun, DynamicAttempt? LatestRun)
{
    public string? Mode(DynamicPackage package)
    {
        if (!package.HasHostHalf || package.HasClientHalf || ActiveRun?.PackageId == package.PackageId ||
            LatestRun?.Status is "starting-host" or "client-pending" or "awaiting-approval") return null;
        return CurrentPackageId == null || CurrentPackageId == package.PackageId ? "run" : "update";
    }

    public string? ClientMode(DynamicPackage package)
    {
        if (!package.HasClientHalf || !Packages.Contains(package)) return null;
        if (LatestRun?.Status is "starting-host" or "client-pending" or "awaiting-approval")
            return LatestRun.CanApprove && LatestRun.PackageId == package.PackageId ? LatestRun.Mode : null;
        return CurrentPackageId == null || CurrentPackageId == package.PackageId ? "run" : "update";
    }

    internal bool Matches(DynamicPlugin? other) =>
        other != null && other.ActiveRun == ActiveRun && other.CurrentPackageId == CurrentPackageId &&
        other.NextPackageId == NextPackageId && other.LatestRun?.PluginRunId == LatestRun?.PluginRunId &&
        other.LatestRun?.PackageId == LatestRun?.PackageId && other.LatestRun?.Status == LatestRun?.Status &&
        other.LatestRun?.ApprovalRequestId == LatestRun?.ApprovalRequestId && other.LatestRun?.Mode == LatestRun?.Mode &&
        other.LatestRun?.RequiresApproval == LatestRun?.RequiresApproval && other.Packages.SequenceEqual(Packages);
}

public sealed record DynamicResult(DynamicPlugin[] Rows, string Message, bool Failed);

/// <summary>One management page owns its local activations. The Host owns package and request identities.</summary>
public sealed partial class DynamicRunner(DshRpcClient rpc) : IDisposable
{
    public async Task<DynamicPlugin[]> Inventory(CancellationToken ct)
    {
        var rows = await rpc.CallAsync<DynamicPlugin[]>(RemoteEndpoint.DynamicCordisRunner.Inventory, new { }, ct)
            ?? throw new InvalidDataException("Missing inventory.");
        foreach (var client in clients.Values.ToArray())
            if (client.Removed || !rows.Any(r => r.PluginId == client.PluginId && r.AgentId == client.AgentId &&
                r.ActiveRun == client.Run)) Retract(client.PluginId, client.Run);
        return rows;
    }

    public async Task<DynamicResult> Change(DynamicPlugin row, string action, DynamicPackage? package, CancellationToken ct)
    {
        var before = await Inventory(ct);
        DynamicPlugin? Find(DynamicPlugin[] rows) =>
            rows.SingleOrDefault(x => x.AgentId == row.AgentId && x.PluginId == row.PluginId);
        var current = Find(before);
        if (current == null || !row.Matches(current))
            return new(before, AppStrings.Current[AppStringKeys.NativeExtensionChangedVerifyAndRetry], true);

        var target = new { row.AgentId, row.PluginId };
        JsonElement reply;
        switch (action)
        {
            case "run" or "update" when package != null && current.Packages.Contains(package) && current.Mode(package) == action:
                reply = await rpc.CallRawAsync(RemoteEndpoint.DynamicCordisRunner.RunHostHalf, new
                {
                    row.AgentId, row.PluginId, package.PackageId, mode = action,
                    requestId = (string?)null, approveFutureVersions = false
                }, ct);
                break;
            case "stop" when current.ActiveRun != null:
                reply = await rpc.CallRawAsync(RemoteEndpoint.DynamicCordisRunner.StopFromPanel, target, ct);
                break;
            case "remove":
                reply = await rpc.CallRawAsync(RemoteEndpoint.DynamicCordisRunner.UndefineFromPanel, target, ct);
                break;
            case "reject" when current.LatestRun?.CanReject == true &&
                                    current.LatestRun.ApprovalRequestId == row.LatestRun?.ApprovalRequestId:
                reply = await rpc.CallRawAsync(RemoteEndpoint.DynamicCordisRunner.ResolveRequestRun, new
                {
                    requestId = current.LatestRun.ApprovalRequestId,
                    resolution = new { ok = false, reason = "rejected" }
                }, ct);
                break;
            default:
                return new(before, AppStrings.Current[AppStringKeys.NativeVersionOrRequestUnavailable], true);
        }

        var after = await Inventory(ct);
        var updated = Find(after);
        if (!reply.GetProperty(action == "reject" ? "accepted" : "ok").GetBoolean())
            return new(after, action == "reject" ? AppStrings.Current[AppStringKeys.NativeRequestExpiredText] : AppStrings.Current[AppStringKeys.NativeHostOperationIncompleteCheckTheRunStatus], true);
        var verified = action switch
        {
            "remove" => updated == null,
            "stop" => updated != null && updated.ActiveRun == null,
            "reject" => updated?.LatestRun?.Status == "rejected" &&
                updated.LatestRun.PluginRunId == current.LatestRun!.PluginRunId,
            _ => updated?.ActiveRun is { } run && run.PackageId == package!.PackageId &&
                run.PluginRunId == reply.GetProperty("pluginRunId").GetString() &&
                updated.CurrentPackageId == package.PackageId
        };
        return verified ? new(after, AppStrings.Current[AppStringKeys.NativeStatusVerified], false) : new(after, AppStrings.Current[AppStringKeys.NativeStateMismatchCheckTheCurrentVersion], true);
    }

    public async Task<string> Source(DynamicPlugin row, CancellationToken ct)
    {
        var run = row.ActiveRun ?? throw new InvalidOperationException();
        var source = await rpc.CallRawAsync(RemoteEndpoint.DynamicCordisRunner.GetClientCode,
            new { row.AgentId, row.PluginId, run.PluginRunId }, ct);
        if (source.GetProperty("pluginId").GetString() != row.PluginId ||
            source.GetProperty("packageId").GetString() != run.PackageId ||
            source.GetProperty("pluginRunId").GetString() != run.PluginRunId)
            throw new InvalidDataException("Activation mismatch.");
        return source.GetProperty("code").GetString() ?? throw new InvalidDataException("Missing source.");
    }
}
