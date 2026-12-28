using System.Text.Json;

namespace Misi.Native.Core.Protocol;

/// <summary>The package spec and exact version the Host catalog offers for installing an on-demand bundle.</summary>
public sealed record ExtensionInstallTarget(string Spec, string? Version);

/// <summary>What one installation spec names, as read by the Host before any profile change.</summary>
public sealed record ExtensionInspectResult(string? Status, string? Kind, string? Name, string? Version,
    string? Description, bool? Bundle, string? Registry, string? Host, string? Problem, string? Reason,
    string[]? Registries)
{
    public bool Accepted => Status == "accepted";
}

/// <summary>The Host's structured reason for a refused management change.</summary>
public sealed record ExtensionManagementError(string? Code, string? Diagnostic, string[]? Platforms);

/// <summary>How the package manager's package tool run ended and the failure kind read from it.</summary>
public sealed record ExtensionPackageResult(long? ExitCode, string? Output, bool? Truncated, string? LogPath,
    string? Kind, bool? TimedOut, string? Unmet);

/// <summary>Persisted change and the observed application outcome of one installation.</summary>
public sealed record ExtensionChangeResult(bool? Changed, string? Application, string? RestartReason,
    string? Stage, string? Target, bool? Enabled, ExtensionManagementError? Error,
    ExtensionPackageResult? PackageResult, string? Bundle, string? Version, string[]? PendingBuilds,
    string[]? ApprovedBuilds, string[]? Registries, string? FailedAt);

/// <summary>One install progress announcement and the registry attempt in flight.</summary>
public sealed record ExtensionInstallProgress(string RequestId, string Phase, string? Registry, long? Index, long? Total);

/// <summary>A cancellation answer: stopped, too late, or nothing running under the id.</summary>
public sealed record ExtensionInstallCancellation(string? Status);

/// <summary>Drives the Host plugin manager's real inspection and installation flow over the Connection RPC.</summary>
public sealed class ExtensionInstaller(DshRpcClient rpc)
{
    public const string InstallAction = "pluginManager/installBundle";
    private const string InspectAction = "pluginManager/inspect";
    private const string CancelAction = "pluginManager/cancelInstall";
    private const string WaitAction = "pluginManager/waitForInstall";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Whether the current peer carries the install action in the real remote-access basline.</summary>
    public static async Task<bool> CanInstallAsync(RemoteMuxClient mux, CancellationToken ct)
    {
        await using var stream = await mux.OpenStreamAsync("remoteAccess/follow", new { }, ct).ConfigureAwait(false);
        var frame = (await stream.Reader.ReadAsync(ct).ConfigureAwait(false)).Value;
        if (frame.GetProperty("type").GetString() != "baseline") return false;
        return frame.GetProperty("owner").GetBoolean() || frame.GetProperty("grants").EnumerateArray().Any(grant =>
            grant.GetProperty("resource").GetProperty("kind").GetString() == "global"
            && grant.GetProperty("actions").EnumerateArray().Any(action => action.GetString() == InstallAction));
    }

    /// <summary>Ask the Host what one spec names without changing the profile.</summary>
    public async Task<ExtensionInspectResult> InspectAsync(string spec, CancellationToken ct)
    {
        var raw = await rpc.CallRawAsync(InspectAction, new { spec }, ct).ConfigureAwait(false);
        return raw.Deserialize<ExtensionInspectResult>(JsonOptions)
            ?? throw new InvalidDataException("Missing inspection result.");
    }

    /// <summary>Install one spec through the Host package manager, activating the bundle unless disabled.</summary>
    public async Task<ExtensionChangeResult> InstallAsync(string spec, string requestId, CancellationToken ct,
        bool enabled = true, bool saveExact = false, string[]? approvedBuilds = null)
    {
        object options = approvedBuilds is null
            ? new { enabled, saveExact, requestId }
            : new { enabled, saveExact, requestId, approvedBuilds };
        var raw = await rpc.CallRawAsync(InstallAction, new { spec, options }, ct).ConfigureAwait(false);
        return raw.Deserialize<ExtensionChangeResult>(JsonOptions)
            ?? throw new InvalidDataException("Missing install result.");
    }

    /// <summary>Recover the settlement of an installation whose unary reply was lost, without starting another.</summary>
    public async Task<ExtensionChangeResult?> WaitForInstallAsync(string requestId, CancellationToken ct)
    {
        var raw = await rpc.CallRawAsync(WaitAction, new { requestId }, ct).ConfigureAwait(false);
        if (raw.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return null;
        return raw.Deserialize<ExtensionChangeResult>(JsonOptions);
    }

    /// <summary>Stop the installation under the id; the answer names whether it stopped or was too late.</summary>
    public async Task<string> CancelInstallAsync(string requestId, CancellationToken ct)
    {
        var raw = await rpc.CallRawAsync(CancelAction, new { requestId }, ct).ConfigureAwait(false);
        if (raw.ValueKind != JsonValueKind.Object || !raw.TryGetProperty("status", out var status)) return "not-running";
        return status.GetString() ?? "not-running";
    }

    /// <summary>Reads one forwarded install-state event argument into its progress, or null for any other event.</summary>
    public static ExtensionInstallProgress? ReadProgress(string eventName, JsonElement args)
    {
        if (eventName != "plugin-manager/install-state") return null;
        if (args.ValueKind != JsonValueKind.Array || args.GetArrayLength() < 1) return null;
        var payload = args[0];
        if (payload.ValueKind != JsonValueKind.Object) return null;
        if (!payload.TryGetProperty("requestId", out var requestId) || !payload.TryGetProperty("phase", out var phase)) return null;
        string? registry = null;
        long? index = null;
        long? total = null;
        if (payload.TryGetProperty("attempt", out var attempt) && attempt.ValueKind == JsonValueKind.Object)
        {
            if (attempt.TryGetProperty("registry", out var reg)) registry = reg.GetString();
            if (attempt.TryGetProperty("index", out var i) && i.TryGetInt64(out var iv)) index = iv;
            if (attempt.TryGetProperty("total", out var t) && t.TryGetInt64(out var tv)) total = tv;
        }
        return new(requestId.GetString() ?? "", phase.GetString() ?? "", registry, index, total);
    }

    /// <summary>Reads one forwarded install-log chunk's text, or null for any other event.</summary>
    public static string? ReadLogText(string eventName, JsonElement args)
    {
        if (eventName != "plugin-manager/install-log") return null;
        if (args.ValueKind != JsonValueKind.Array || args.GetArrayLength() < 1) return null;
        var chunck = args[0];
        if (chunck.ValueKind != JsonValueKind.Object || !chunck.TryGetProperty("text", out var text)) return null;
        return text.GetString()?.Trim();
    }
}

/// <summary>Chinese user-facing sentences derived from the Host's real inspect and change outcomes.</summary>
public static class ExtensionInstallText
{
    /// <summary>One sentence for a refused inspection and its brief reason.</summary>
    public static string Refusal(ExtensionInspectResult inspection)
    {
        var sentence = inspection.Problem switch
        {
            "invalid-spec" => "安装来源格式不受支持",
            "already-installed" => "这个扩展已经安装",
            "not-found" => "软件源中没有找到这个包",
            "not-a-package" => "该来源不是可安装的包",
            "not-a-bundle" => "这个包不是 Misi 扩展",
            "network" => "无法连接软件源",
            _ => "无法检查这个安装来源",
        };
        return WithDetail(sentence, Tail(inspection.Reason));
    }

    /// <summary>One sentence for a failed or cancelled installation, naming the real failure kind.</summary>
    public static string Failure(ExtensionChangeResult change)
    {
        if (change.Application == "cancelled") return "已停止安装，配置已还原";
        string? sentence = change.Error?.Code switch
        {
            "invalid-spec" => "安装来源格式不受支持",
            "already-installed" => "这个扩展已经安装",
            "ambiguous-install" => "安装来源同时命中多个包，已还原配置",
            "not-bundle" => "这个包不是 Misi 扩展",
            "not-removable" => "这个扩展不能移除",
            "stop-profile" => "配置正在停止，无法安装",
            "bundle-in-use" => "这个扩展正在使用，无法更改",
            "stale-approval" => "安装脚本许可已过期，请重试",
            "incompatible-version" => "这个扩展与当前版本不兼容",
            "unsupported-platform" => "这个扩展不支持当前平台",
            "unexpected-package" => "实际安装的包与预期不一致，已还原配置",
            "unknown-plugin" => "找不到对应的扩展",
            "management-required" or "unaddressable" => "这个扩展只能由安装器管理",
            _ => null,
        };
        sentence ??= change.PackageResult?.Kind switch
        {
            "pnpm-missing" => "本机找不到 pnpm 工具",
            "timeout" => "安装超时",
            "not-found" => "软件源中没有找到这个包",
            "no-matching-version" => "软件源中没有匹配的版本",
            "network" => "无法连接软件源",
            "disk-full" => "磁盘空间不足",
            "permission" => "没有写入配置的权限",
            "build-blocked" => "安装脚本被阻止，需要明确允许",
            "integrity" => "安装包校验失败",
            "unknown" => "安装进程失败",
            _ => null,
        };
        var detail = Tail(change.Error?.Diagnostic) ?? Tail(change.PackageResult?.Output);
        return WithDetail(sentence ?? "安装失败", detail);
    }

    /// <summary>One sentence for a successful change: applied now, after a restart, or overridden by another layer.</summary>
    public static string Applied(ExtensionChangeResult change, string spec) => change.Application switch
    {
        "applied" => $"已安装扩展 {change.Bundle ?? spec}",
        "restart-required" => $"已安装扩展 {change.Bundle ?? spec}，重启应用后生效",
        "overridden" => $"已安装扩展 {change.Bundle ?? spec}，但更改被其他配置覆盖",
        _ => Failure(change),
    };

    /// <summary>Whether a failed installation left package scripts that only an explicit permission can allow.</summary>
    public static bool NeedsBuildApproval(ExtensionChangeResult change) =>
        change.Application == "failed" && change.PendingBuilds is { Length: > 0 };

    /// <summary>The names of the package scripts waiting for explicit permission, in one line.</summary>
    public static string Pending(ExtensionChangeResult change) =>
        string.Join("、", change.PendingBuilds ?? []);

    private static string WithDetail(string sentence, string? detail) => detail is null ? sentence : $"{sentence}：{detail}";

    private static string? Tail(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var lines = text!.Replace("\r\n", "\n").Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0).ToArray();
        if (lines.Length == 0) return null;
        var line = lines[lines.Length - 1];
        return line.Length <= 160 ? line : line.Substring(0, 160) + "…";
    }
}
