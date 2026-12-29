using System.Text.Json.Nodes;
using Misi.Native.Core.Parity;
using Misi.Native.Core.Protocol;

namespace Misi.Native.Core.Market;

public sealed record MarketSource(string Id, string? Title, string? Error, string Kind, string Url);
public sealed record MarketEntry(string Id, string Name, string? Version, string? Description, string? Author, string[] Tags);
public sealed record MarketResults(string SourceId, MarketEntry[] Entries, int Total, int? NextOffset, string[] Warnings);
public sealed record MarketFile(string Path, long Size, bool Binary, bool Truncated, string? Content);
public sealed record MarketDiff(string Path, string Status, bool Binary, string? Before, string? After);
public sealed record MarketFinding(string Severity, string File, int Line, string Summary, string RuleId, string Excerpt);
public sealed record MarketAudit(string Digest, string RiskLevel, bool RequiresConfirmation, bool Blocked,
    string[] CompanionScripts, string[] BlockedBinaries, MarketFinding[] Findings);
public sealed record MarketInspection(MarketEntry Entry, MarketFile[] Files, MarketDiff[]? Diff, MarketAudit Audit);
public sealed record MarketSnapshot(string Id, string Digest, long CreatedAt, string? Version);
public sealed record MarketLock(string Source, string ComputedHash, string? Version);
public sealed record ManagedSkill(string Name, string Scope, bool Enabled, bool ModelInvocable, bool UserInvocable,
    MarketSnapshot[] Snapshots, MarketLock? Lock = null, string[]? Files = null)
{
    // Rollback updates the lock hash but retains the most recent install's version.
    public MarketSnapshot? MatchingSnapshot => Snapshots.LastOrDefault(snapshot => snapshot.Digest == Lock?.ComputedHash);
}
public sealed record LiveSkillAudit(string Name, string Scope, MarketAudit Report, bool Tampered, string? LockedHash = null);
public sealed record ExternalSkill(string Name, string Source, string Provider, bool Enabled, bool ModelInvocable,
    bool UserInvocable, string Description, string? Path);
public sealed record SkillInventory(ManagedSkill[] Managed, ExternalSkill[] External);
public sealed record SkillBudget(int ActiveModelSkillCount, int TotalInstalledCount, int EstimatedTokens, int BudgetTokens);
public sealed record SkillRecommendation(string SkillName, string Kind, string? RelatedSkillName, string SuggestedAction,
    string TargetKind, string? Scope);
public sealed record SkillGovernance(SkillBudget Budget, SkillRecommendation[] Recommendations);
public sealed record LocalSkillReceipt(ManagedSkill Entry, MarketAudit Report);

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

    public async Task<MarketSource[]> SaveSources(MarketSource[] original, MarketSource[] edited, CancellationToken ct)
    {
        if (!original.SequenceEqual(await Sources(ct)))
            throw new InvalidOperationException("技能源已更改，请重新加载后再编辑。");
        var sources = edited.Select(item =>
        {
            var config = new JsonObject { ["id"] = item.Id, ["kind"] = item.Kind, ["url"] = item.Url };
            if (item.Title != null) config["title"] = item.Title;
            return config;
        }).ToArray();
        await rpc.CallRawAsync(RemoteEndpoint.SkillMarket.SetSources, new { sources }, ct);
        var saved = await Sources(ct);
        if (!saved.SequenceEqual(edited) || saved.Any(item => item.Error != null))
            throw new InvalidDataException("技能源保存后核对失败。");
        return saved;
    }

    public Task<SkillGovernance> Governance(CancellationToken ct) =>
        Read<SkillGovernance>(RemoteEndpoint.SkillManager.GetGovernance, new { request = Options() }, ct);

    public async Task<ExternalSkill[]> External(CancellationToken ct) =>
        (await Read<SkillInventory>(RemoteEndpoint.SkillManager.ListInventory, new { request = Options() }, ct)).External;

    public async Task<LiveSkillAudit> AuditExternal(string name, CancellationToken ct)
    {
        var request = Options();
        request["name"] = name;
        var audit = await Read<LiveSkillAudit>(RemoteEndpoint.SkillManager.AuditExternal, new { request }, ct);
        if (audit.Name != name || string.IsNullOrWhiteSpace(audit.Report.Digest)) throw new InvalidDataException();
        return audit;
    }

    public async Task SetExternalPolicy(string name, bool enabled, bool modelInvocable, CancellationToken ct)
    {
        var request = Options();
        request["name"] = name;
        request["enabled"] = enabled;
        request["modelInvocable"] = modelInvocable;
        await rpc.CallRawAsync(RemoteEndpoint.SkillManager.SetExternalPolicy, new { request }, ct);
        var current = (await External(ct)).Single(item => item.Name == name);
        if (current.Enabled != enabled || current.ModelInvocable != modelInvocable) throw new InvalidDataException();
    }

    public async Task<MarketFile> PreviewFile(string name, string path, CancellationToken ct)
    {
        var request = Target(name);
        request["path"] = path;
        var file = await Read<MarketFile>(RemoteEndpoint.SkillManager.PreviewFile, new { request }, ct);
        if (file.Path != path) throw new InvalidDataException();
        return file;
    }

    private JsonObject LocalDocument(string name, string document)
    {
        var request = Target(name);
        request["files"] = new JsonObject { ["SKILL.md"] = document };
        return request;
    }

    public Task<MarketDiff[]> PreviewDocument(string name, string document, CancellationToken ct) =>
        Read<MarketDiff[]>(RemoteEndpoint.SkillManager.PreviewDiff, new { request = LocalDocument(name, document) }, ct);

    public async Task<ManagedSkill[]> InstallDocument(string name, string document, CancellationToken ct,
        string? acknowledgedDigest = null)
    {
        var request = LocalDocument(name, document);
        request["modelInvocable"] = false;
        request["lock"] = new JsonObject { ["source"] = "SKILL.md", ["sourceType"] = "local" };
        if (acknowledgedDigest != null) request["acknowledgedAuditDigest"] = acknowledgedDigest;
        var receipt = await Read<LocalSkillReceipt>(RemoteEndpoint.SkillManager.InstallSkill, new { request }, ct);
        if (receipt.Entry.Name != name || receipt.Entry.Scope != scope || string.IsNullOrWhiteSpace(receipt.Report.Digest)
            || (acknowledgedDigest != null && acknowledgedDigest != receipt.Report.Digest)) throw new InvalidDataException();
        return await Verify(name, receipt.Report.Digest, false, ct);
    }

    public async Task<ManagedSkill[]> Uninstall(string name, CancellationToken ct)
    {
        await rpc.CallRawAsync(RemoteEndpoint.SkillManager.Uninstall, new { request = Target(name) }, ct);
        var remaining = await Installed(ct);
        if (remaining.Any(item => item.Name == name)) throw new InvalidDataException("卸载后仍能找到此技能。");
        return remaining;
    }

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
            live.Tampered || live.Report.Digest != digest ||
            (scope != "session" && (live.LockedHash != digest || item.Lock?.ComputedHash != digest)))
            throw new InvalidDataException("写入后核对失败，请刷新已安装技能并检查文件摘要和权限。");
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
