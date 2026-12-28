using System.Text.Json;
using Microsoft.UI.Xaml;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private async Task ChangePlugin(Task<JsonElement> operation)
    {
        var reply = await operation;
        var change = reply.TryGetProperty("result", out var result) ? result : reply;
        var outcome = Field(change, "application") switch
        {
            "applied" => "更改已生效",
            "restart-required" => "重启后生效",
            "overridden" => "其他配置覆盖了更改",
            "cancelled" => "操作已取消",
            _ => "更改未完成，请检查当前版本和启用状态",
        };
        if (reply.TryGetProperty("restore", out var rollback))
            outcome += Field(rollback, "application") == "applied" ? "，已恢复原版本" : "，请检查原版本恢复结果";
        Notice(outcome);
        await LoadAsync();
    }

    private async Task Bundles()
    {
        ActionButton("查看软件源", async () =>
        {
            var sources = await Api.Rpc.CallRawAsync("pluginManager/registries", new { }, Token);
            Line(Uri.TryCreate(Field(sources, "resolved"), UriKind.Absolute, out var url) ? url.Host : "未指定软件源");
        });
        var bundles = await Api.Rpc.CallRawAsync("pluginManager/listBundles", new { }, Token);
        var count = 0;
        foreach (var bundle in bundles.EnumerateArray())
        {
            if (!bundle.TryGetProperty("removable", out var removable) || !removable.GetBoolean()) continue;
            count++;
            var name = bundle.GetProperty("name").GetString();
            Line($"{name} · {Field(bundle, "version")}");
            ActionButton("选择版本", async () =>
            {
                var listing = await Api.Rpc.CallRawAsync("pluginManager/listVersions", new { name }, Token);
                if (Field(listing, "status") != "listed") { Notice("无法列出可安装版本，请检查软件源"); return; }
                var versions = listing.GetProperty("versions").EnumerateArray()
                    .Where(v => v.GetProperty("bundle").GetBoolean() && !v.TryGetProperty("deprecated", out _))
                    .Select(v => Field(v, "version")).Where(v => v != Field(listing, "installed")).ToArray();
                if (versions.Length == 0) { Notice("没有其他可用版本"); return; }
                var select = new Microsoft.UI.Xaml.Controls.ComboBox { Header = name, ItemsSource = versions };
                var dialog = new Microsoft.UI.Xaml.Controls.ContentDialog { XamlRoot = XamlRoot, RequestedTheme = ActualTheme,
                    Title = "更换扩展版本", Content = select, PrimaryButtonText = "安装所选版本", CloseButtonText = "取消",
                    IsPrimaryButtonEnabled = false };
                select.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = select.SelectedIndex >= 0;
                if (await dialog.ShowAsync() == Microsoft.UI.Xaml.Controls.ContentDialogResult.Primary)
                    await ChangePlugin(Api.Rpc.CallRawAsync("pluginManager/updateBundle", new { name, version = (string)select.SelectedItem }, Token));
            });
            Confirm("卸载", $"从当前配置卸载 {name}？", () => ChangePlugin(Api.Rpc.CallRawAsync("pluginManager/removeBundle", new { name }, Token)));
        }
        if (count == 0) Body.Children.Add(Feature("\uE74C", "当前使用内置扩展", "从扩展页安装的独立软件包可在这里切换版本和卸载。"));
    }

    private async Task Plugins()
    {
        var plugins = await Api.Rpc.CallRawAsync("pluginManager/listPlugins", new { }, Token);
        var query = new Microsoft.UI.Xaml.Controls.TextBox { PlaceholderText = "搜索插件" };
        var state = new Microsoft.UI.Xaml.Controls.ComboBox
        {
            ItemsSource = new[] { "全部状态", "已启用", "已停用", "可管理" }, SelectedIndex = 0
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(state, "插件状态");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(query, "搜索插件");
        Body.Children.Add(query);
        Body.Children.Add(state);
        const int batch = 20;
        var limit = batch;
        void Render()
        {
            while (Body.Children.Count > 3) Body.Children.RemoveAt(3);
            var count = 0;
            foreach (var plugin in plugins.EnumerateArray())
            {
                var name = Field(plugin, "moduleName");
                if (!name.Contains(query.Text.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                var active = plugin.GetProperty("enabled").GetBoolean();
                if (state.SelectedIndex == 1 && !active || state.SelectedIndex == 2 && active ||
                    state.SelectedIndex == 3 && !plugin.TryGetProperty("patchId", out _)) continue;
                if (++count > limit) continue;
                var id = plugin.GetProperty("entryId").GetString();
                var enabled = !plugin.GetProperty("enabled").GetBoolean();
                var title = name.Split('/').Last().Replace("dsh-", "");
                FrameworkElement action = plugin.TryGetProperty("patchId", out _)
                    ? ConfirmButton(enabled ? "启用" : "停用", $"更改 {name}（{id}）的状态？", () =>
                        ChangePlugin(Api.Rpc.CallRawAsync("pluginManager/setPluginEnabled", new { id, enabled }, Token)))
                    : Label("只读", 12, Secondary);
                Body.Children.Add(Feature("\uE74C", title, (enabled ? "已停用" : "已启用") + "  ·  " + name, action));
            }
            if (count == 0) Line("没有匹配的插件");
            if (count > limit)
            {
                var more = new Microsoft.UI.Xaml.Controls.Button { Content = $"加载更多 · 还有 {count - limit} 项" };
                more.Click += (_, _) => { limit += batch; Render(); };
                Body.Children.Add(more);
            }
        }
        query.TextChanged += (_, _) => { limit = batch; Render(); };
        state.SelectionChanged += (_, _) => { limit = batch; Render(); };
        Render();
    }

    private async Task Servers()
    {
        var servers = await FirstFrame(Api.Mux.OpenStreamAsync("mcpManager/watch", new { }, Token));
        if (servers.GetArrayLength() == 0) Body.Children.Add(Feature("\uE968", "尚未连接 MCP 服务", "在连接器配置中添加服务后，可在此检测工具。"));
        foreach (var server in servers.EnumerateArray())
        {
            var name = server.GetProperty("name").GetString();
            Line($"{name} · {Field(server.GetProperty("status"), "state")}");
            if (!server.GetProperty("configured").GetBoolean()) continue;
            Confirm("检测工具", $"连接 {name} 并列出工具？", async () =>
            {
                var probe = await Api.Rpc.CallRawAsync("mcpManager/probe", new { name }, Token);
                if (!probe.GetProperty("ok").GetBoolean()) { Notice("检测失败，请检查服务配置和授权"); return; }
                Line($"{name} · " + string.Join("、", probe.GetProperty("toolNames").EnumerateArray().Select(n => n.GetString())));
                if (probe.GetProperty("truncated").GetBoolean()) Notice("仅显示部分工具");
            });
            Confirm("重启", $"重启 {name}？", async () =>
            {
                await Api.Rpc.CallRawAsync("mcpManager/restart", new { name }, Token);
                await LoadAsync();
            });
        }
    }

    private async Task DynamicPlugins()
    {
        var rows = await Api.Rpc.CallRawAsync("dynamicCordisRunner/inventory", new { }, Token);
        if (rows.GetArrayLength() == 0) Body.Children.Add(Feature("\uE945", "暂无动态扩展", "任务注册扩展后可查看用途和运行状态。"));
        foreach (var row in rows.EnumerateArray())
        {
            var agentId = row.GetProperty("agentId").GetString();
            var pluginId = row.GetProperty("pluginId").GetString();
            Line($"{pluginId} · {agentId}");
            foreach (var package in row.GetProperty("packages").EnumerateArray())
                Line($"{Field(package, "name")} · {Field(package, "purpose")}");
            if (row.TryGetProperty("activeRun", out _))
                Confirm("停止扩展", $"停止 {pluginId}？", async () =>
                {
                    await Api.Rpc.CallRawAsync("dynamicCordisRunner/stopFromPanel", new { agentId, pluginId }, Token);
                    await LoadAsync();
                });
        }
    }
}
