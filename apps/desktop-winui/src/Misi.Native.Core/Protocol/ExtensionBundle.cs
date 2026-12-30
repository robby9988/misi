using System.Text.Json;

namespace Misi.Native.Core.Protocol;

/// <summary>Catalog metadata stays intact for localization, search and native artwork.</summary>
public sealed record ExtensionBundle(string Name, bool Official, string Availability, bool Enabled,
    bool Installed, bool Optional, string? Version, string? Description, JsonElement Meta,
    string? ReadOnlyReason, bool? ListedByDefault, JsonElement Error, JsonElement Rows,
    ExtensionInstallTarget? InstallTarget = null)
{
    public bool Visible => Enabled || Installed || (Official && ListedByDefault != false);
    public bool CanToggle => ReadOnlyReason is null && Availability is "profile" or "installation"
        && (Optional || Installed) && (Enabled || Error.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null);
    public bool CanInstall => ReadOnlyReason is null && Availability == "missing" && InstallTarget is not null;
    public string Title => Localized("title") ?? Name;
    public string Summary => Official && Name == "@deepseek-ai/dsh-connectors"
        ? "在“插件与 MCP”的“连接器配置”中添加、启停和移除本机 HTTP MCP 服务。"
        : Localized("description") ?? Description ?? Name;
    public string? Icon => Localized("icon");

    private string? Localized(string key)
    {
        if (Meta.ValueKind != JsonValueKind.Object || !Meta.TryGetProperty(key, out var field)) return null;
        if (field.ValueKind == JsonValueKind.String) return field.GetString();
        if (field.ValueKind == JsonValueKind.Object)
            foreach (var language in new[] { "zh-cn", "zh-hans", "zh", "en" })
                if (field.TryGetProperty(language, out var value)) return value.GetString();
        return null;
    }

    public bool Matches(string query) =>
        new[] { Name, Title, Summary, Description, Version }.Any(value =>
            value?.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase) == true);
}

public sealed record ExtensionCatalog(bool CanManage, ExtensionBundle[] Bundles);
public sealed record WorkPreferences(Appearance Appearance, int ParallelTools, long ToolsRevision,
    int MaxDepth, int MaxAgents, long AgentsRevision);
