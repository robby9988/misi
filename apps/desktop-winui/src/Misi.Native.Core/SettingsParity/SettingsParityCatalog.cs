using System.Text.Json;

namespace Misi.Native.Core.SettingsParity;

/// <summary>
/// Field-level edits applied to one namespace: a mutation is either a single
/// field patch or a whole-section replace, keyed by field name. The view model
/// derives the request from what the page shows, not from generic JSON editing.
/// </summary>
public sealed record SettingsFieldDraft(string Name, JsonElement Value);

/// <summary>
/// One editable row the settings page renders: a label, the current value,
/// its revision-guarded writer, and whether the host allows writes at all.
/// </summary>
public sealed record SettingsRowView(string Ns, string Field, string Title, string Description,
    string CurrentText, bool Writable, bool Overridden)
{
    /// <summary>The writer kind: integer field, enum field, free text, credential ref, or section replace.</summary>
    public string Kind { get; init; } = "text";
}

/// <summary>
/// Static facts about the namespaces this page manages, validated against the
/// shipped schema probes in .dsh-report/phase12/w3-probe/fields.txt. Names and
/// value shapes come from the host wire; the page never invents a namespace.
/// </summary>
public static class SettingsParityCatalog
{
    /// <summary>Fields the page offers for direct editing, grouped by page section.</summary>
    public static readonly (string Section, (string Ns, string Field, string Title, string Description, string Kind)[] Fields)[] Groups =
    [
        ("外观与语言", [
            ("ui-theme", "preference", "界面主题", "浅色、深色或跟随系统", "enum:light|dark|system"),
            ("ui-theme", "fontSize", "对话文字大小", "会话正文的字号（10–22）", "int:10|22"),
            ("ui-theme", "codeFontSize", "代码文字大小", "代码块的字号（10–16）", "int:10|16"),
            ("ui-theme", "terminalFontSize", "终端文字大小", "终端面板的字号（10–20）", "int:10|20"),
            ("locale", "preference", "界面语言", "界面显示语言标签", "text"),
        ]),
        ("任务与安全", [
            ("agent-loop", "maxParallelToolCalls", "并行工具调用上限", "每轮可同时执行的工具数量", "int:1"),
            ("subagent", "maxDepth", "最大委派深度", "设为 0 可禁止继续委派", "int:0"),
            ("subagent", "maxActiveSubagents", "最大并发子智能体", "可同时运行的子智能体数量", "int:1"),
            ("subagent-model-selection-settings", "enabled", "子智能体模型选择", "允许为子智能体选择模型", "bool"),
            ("permission", "defaultPreset", "新会话默认权限", "未来会话启动时的权限预设", "permission"),
        ]),
        ("模型供应商", [
            ("llm-deepseek", "baseURL", "DeepSeek API 端点", "留空使用官方默认端点", "text"),
            ("llm-deepseek", "thinking", "思考模式", "enabled 或 disabled", "enum:enabled|disabled"),
            ("llm-deepseek", "reasoningEffort", "推理力度", "off、low、high 或 max", "enum:off|low|high|max"),
            ("llm-deepseek", "apiKeyEnv", "密钥引用", "承载 API 密钥的环境变量名", "credential"),
            ("agent-default-model", "provider", "默认供应商", "新会话使用的供应商路由", "text"),
            ("agent-default-model", "model", "默认模型", "新会话使用的模型 ID", "text"),
            ("agent-default-model", "reasoningEffort", "默认推理力度", "新会话的推理力度", "text"),
        ]),
        ("联网与搜索", [
            ("web", "searchProvider", "搜索供应商", "搜索工具的供应商路由", "text"),
            ("web", "fetchProvider", "抓取供应商", "网页抓取工具的供应商路由", "text"),
            ("web-search-deepseek", "baseURL", "搜索端点", "DeepSeek 搜索 Messages 端点", "text"),
            ("web-search-deepseek", "maxUses", "搜索次数上限", "单轮搜索工具的最大调用次数", "int:1"),
            ("web-deepseek-api", "searchBilling", "搜索 API 计费", "auto、account 或 api-key", "enum:auto|account|api-key"),
            ("web-deepseek-api", "fetchBilling", "抓取 API 计费", "auto、account 或 api-key", "enum:auto|account|api-key"),
        ]),
    ];

    /// <summary>Credential references the page's key section manages.</summary>
    public const string DeepSeekKeyRef = "DEEPSEEK_API_KEY";

    /// <summary>Namespace carrying the DeepSeek credential reference field.</summary>
    public const string DeepSeekNs = "llm-deepseek";
}
