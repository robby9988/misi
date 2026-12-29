using System.Text.Json.Nodes;
using Misi.Native.Core.Parity;
using Misi.Native.Core.Protocol;

namespace Misi.Native.Core.Market;

public sealed record MarketSource(string Id, string? Title, string? Error);
public sealed record MarketEntry(string Id, string Name, string? Version, string? Description, string? Author, string[] Tags);
public sealed record MarketResults(string SourceId, MarketEntry[] Entries, int Total, int? NextOffset, string[] Warnings);
public sealed record MarketFile(string Path, long Size, bool Binary, bool Truncated, string? Content);
public sealed record MarketDiff(string Path, string Status);
public sealed record MarketFinding(string Severity, string File, int Line, string Summary);
public sealed record MarketAudit(string Digest, string RiskLevel, bool RequiresConfirmation, bool Blocked,
    string[] CompanionScripts, string[] BlockedBinaries, MarketFinding[] Findings);
public sealed record MarketInspection(MarketEntry Entry, MarketFile[] Files, MarketDiff[]? Diff, MarketAudit Audit);
public sealed record MarketSnapshot(string Id, string Digest, long CreatedAt, string? Version);
public sealed record ManagedSkill(string Name, string Scope, bool Enabled, bool ModelInvocable, bool UserInvocable,
    MarketSnapshot[] Snapshots);
public sealed record LiveSkillAudit(string Name, string Scope, MarketAudit Report, bool Tampered);

/// <summary>One installation target, retained across inspection, confirmation and readback.</summary>
public sealed class SkillMarket(DshRpcClient rpc, string scope, string? workspacePath = null)
{
    private JsonObject Options()
    {
        var options = new JsonObject();
        if (scope == "workspace")
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(workspacePath);
            options["workspacePath"] = workspacePath;
        }
        return options;
    }

    private JsonObject Target(string? name = null)
    {
        var request = Options();
        request["scope"] = scope;
        if (name != null) request["name"] = name;
        return request;
    }

    private async Task<T> Read<T>(RemoteEndpoint method, object args, CancellationToken ct) where T : class =>
        await rpc.CallAsync<T>(method, args, ct) ?? throw new InvalidDataException(method.Name);

    public Task<MarketSource[]> Sources(CancellationToken ct) =>
        Read<MarketSource[]>(RemoteEndpoint.SkillMarket.ListSources, new { }, ct);

    public async Task<MarketResults> Search(string sourceId, string text, int offset, CancellationToken ct)
    {
        var query = Options();
        query["text"] = text;
        query["offset"] = offset;
        query["limit"] = 20;
        query["refresh"] = offset == 0;
        var page = await Read<MarketResults>(RemoteEndpoint.SkillMarket.Search, new { sourceId, query }, ct);
        if (page.SourceId != sourceId || page.NextOffset <= offset) throw new InvalidDataException();
        return page;
    }

    public async Task<MarketInspection> Inspect(string sourceId, string entryId, CancellationToken ct)
    {
        var request = Target();
        request["refresh"] = true;
        var review = await Read<MarketInspection>(RemoteEndpoint.SkillMarket.Inspect, new { sourceId, entryId, request }, ct);
        if (review.Entry.Id != entryId || string.IsNullOrWhiteSpace(review.Audit.Digest))
            throw new InvalidDataException();
        return review;
    }

    public async Task<ManagedSkill[]> Installed(CancellationToken ct)
    {
        var all = await Read<ManagedSkill[]>(RemoteEndpoint.SkillManager.List, new { request = Options() }, ct);
        return all.Where(item => item.Scope == scope).ToArray();
    }

    public async Task<LiveSkillAudit> Audit(string name, CancellationToken ct)
    {
        var audit = await Read<LiveSkillAudit>(RemoteEndpoint.SkillManager.AuditInstalled, new { request = Target(name) }, ct);
        if (audit.Name != name || audit.Scope != scope) throw new InvalidDataException();
        return audit;
    }

    public async Task<ManagedSkill[]> Install(string sourceId, MarketInspection review, bool modelInvocable,
        bool acknowledged, CancellationToken ct)
    {
        var audit = review.Audit;
        if (audit.Blocked || audit.RiskLevel == "blocked" || string.IsNullOrWhiteSpace(audit.Digest) ||
            (audit.RequiresConfirmation && !acknowledged)) throw new InvalidOperationException();
        var request = Target();
        request["modelInvocable"] = modelInvocable;
        if (audit.RequiresConfirmation) request["acknowledgedAuditDigest"] = audit.Digest;
        await rpc.CallRawAsync(RemoteEndpoint.SkillMarket.InstallSkill, new { sourceId, entryId = review.Entry.Id, request }, ct);
        return await Verify(review.Entry.Name, audit.Digest, modelInvocable, ct);
    }

    public async Task<ManagedSkill[]> Rollback(string name, MarketSnapshot snapshot, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(snapshot.Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(snapshot.Digest);
        var request = Target(name);
        request["snapshotId"] = snapshot.Id;
        await rpc.CallRawAsync(RemoteEndpoint.SkillManager.Rollback, new { request }, ct);
        return await Verify(name, snapshot.Digest, null, ct);
    }

    private async Task<ManagedSkill[]> Verify(string name, string digest, bool? modelInvocable, CancellationToken ct)
    {
        var installed = await Installed(ct);
        var item = installed.SingleOrDefault(skill => skill.Name == name);
        var live = await Audit(name, ct);
        if (item == null || (modelInvocable.HasValue && item.ModelInvocable != modelInvocable) ||
            live.Tampered || live.Report.Digest != digest) throw new InvalidDataException();
        return installed;
    }

    public async Task<ManagedSkill[]> SetPolicy(string name, bool enabled, bool modelInvocable, CancellationToken ct)
    {
        var request = Target(name);
        request["enabled"] = enabled;
        request["modelInvocable"] = modelInvocable;
        await rpc.CallRawAsync(RemoteEndpoint.SkillManager.SetPolicy, new { request }, ct);
        var installed = await Installed(ct);
        var current = installed.Single(item => item.Name == name);
        if (current.Enabled != enabled || current.ModelInvocable != modelInvocable) throw new InvalidDataException();
        return installed;
    }
}
