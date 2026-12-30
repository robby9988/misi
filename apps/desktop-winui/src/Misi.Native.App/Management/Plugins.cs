using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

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
        await _management.InventoryAsync(Token);
        Notice(outcome);
        await LoadAsync();
    }

    private async Task Bundles()
    {
        var registryInfo = Label("检查当前扩展包使用的软件源地址", 13, MutedText);
        var checkRegistry = Command("查看软件源", async () =>
        {
            var sources = await _management.RegistriesAsync(Token);
            registryInfo.Text = Uri.TryCreate(Field(sources, "resolved"), UriKind.Absolute, out var url)
                ? $"当前软件源：{url.Host}" : "未指定软件源";
        });
        Body.Children.Add(Feature("\uE774", "扩展软件源", "", ActionBar(checkRegistry)));
        Body.Children.Add(SurfaceCard(registryInfo));

        var bundles = await _management.BundlesAsync(Token);
        var list = new StackPanel { Spacing = 8 };
        foreach (var bundle in bundles.EnumerateArray())
        {
            if (!bundle.TryGetProperty("removable", out var removable) || !removable.GetBoolean()) continue;
            var name = bundle.GetProperty("name").GetString();
            var version = Field(bundle, "version");
            var pickVersion = Command("选择版本", async () =>
            {
                var listing = await _management.VersionsAsync(name, Token);
                if (Field(listing, "status") != "listed") { Notice("无法列出可安装版本，请检查软件源"); return; }
                var versions = listing.GetProperty("versions").EnumerateArray()
                    .Where(v => v.GetProperty("bundle").GetBoolean() && !v.TryGetProperty("deprecated", out _))
                    .Select(v => Field(v, "version")).Where(v => v != Field(listing, "installed")).ToArray();
                if (versions.Length == 0) { Notice("没有其他可用版本"); return; }
                var select = new ComboBox { Header = name, ItemsSource = versions, HorizontalAlignment = HorizontalAlignment.Stretch };
                var dialog = new ContentDialog
                {
                    XamlRoot = XamlRoot, RequestedTheme = ActualTheme,
                    Title = "更换扩展版本", Content = select, PrimaryButtonText = "安装所选版本", CloseButtonText = "取消",
                    IsPrimaryButtonEnabled = false,
                };
                select.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = select.SelectedIndex >= 0;
                if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                    await ChangePlugin(_management.UpdateBundleAsync(name, (string)select.SelectedItem, Token));
            });
            var uninstall = ConfirmButton("卸载", $"从当前配置卸载 {name}？",
                () => ChangePlugin(_management.RemoveBundleAsync(name, Token)), destructive: true);
            list.Children.Add(Feature("\uE8F1", name ?? "扩展包", $"当前版本 · {version}", ActionBar(pickVersion, uninstall)));
        }
        if (list.Children.Count == 0)
        {
            Body.Children.Add(EmptyCard(
                "\uE8F1",
                "当前仅使用内置扩展",
                "从办公扩展中心安装的独立扩展软件包可在此切换版本或卸载。",
                "打开办公扩展",
                () => _owner.OpenExtensionsFromManagement()));
        }
        else
        {
            Body.Children.Add(SectionTray($"独立已装扩展 · {list.Children.Count} 项", null, list));
        }
    }

    private async Task Plugins()
    {
        var plugins = await _management.PluginsAsync(Token);
        var query = new TextBox { PlaceholderText = "搜索插件名称或包名" };
        var state = new ComboBox
        {
            ItemsSource = new[] { "全部状态", "已启用", "已停用", "可管理" }, SelectedIndex = 0, Width = 132,
        };
        AutomationProperties.SetName(state, "插件状态");
        AutomationProperties.SetName(query, "搜索插件");
        var filterRow = new Grid { ColumnSpacing = 8 };
        filterRow.ColumnDefinitions.Add(new());
        filterRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        filterRow.Children.Add(query);
        Add(filterRow, state, 1);
        Body.Children.Add(SurfaceCard(filterRow));

        var results = new StackPanel { Spacing = 8 };
        Body.Children.Add(results);
        const int batch = 20;
        var limit = batch;
        void Render()
        {
            results.Children.Clear();
            var list = new StackPanel { Spacing = 8 };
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
                var title = name.Split('/').Last().Replace("dsh-", "");
                var prompt = active
                    ? $"停用“{title}”后，依赖此插件的功能可能无法使用。"
                    : $"要在当前工作区启用“{title}”吗？";
                FrameworkElement action = plugin.TryGetProperty("patchId", out _)
                    ? ConfirmButton(active ? "停用" : "启用", $"{prompt}\n{name}（{id}）", () =>
                        ChangePlugin(_management.SetPluginEnabledAsync(id, !active, Token)), primary: !active)
                    : Label("只读", 12, MutedText);
                list.Children.Add(Feature("\uE74C", title, (active ? "已启用" : "已停用") + "  ·  " + name, action, active));
            }
            if (count == 0)
            {
                results.Children.Add(EmptyCard(
                    "\uE721",
                    "没有匹配的插件",
                    "尝试清空关键词或切回“全部状态”。",
                    "重置筛选",
                    () =>
                    {
                        query.Text = "";
                        state.SelectedIndex = 0;
                        limit = batch;
                        Render();
                    }));
                return;
            }
            results.Children.Add(SectionTray($"匹配插件 · 共 {count} 项", null, list));
            if (count > limit)
            {
                var more = new Button { Content = $"加载更多 · 还有 {count - limit} 项", CornerRadius = new CornerRadius(10) };
                more.Click += (_, _) => { limit += batch; Render(); };
                results.Children.Add(more);
            }
        }
        query.TextChanged += (_, _) => { limit = batch; Render(); };
        state.SelectionChanged += (_, _) => { limit = batch; Render(); };
        Render();
    }

    private async Task Servers()
    {
        var servers = await FirstFrame(_management.WatchMcpAsync(Token));
        if (servers.GetArrayLength() == 0)
        {
            var configure = Command("打开连接器配置", () =>
            {
                _center.Open("插件与 MCP", "连接器配置");
                return Task.CompletedTask;
            }, primary: true);
            Body.Children.Add(Feature("\uE968", "尚未连接 MCP 服务", "添加服务后，可在这里检测工具或重启服务。", configure));
            return;
        }
        var list = new StackPanel { Spacing = 8 };
        var probeOutput = new StackPanel { Spacing = 8 };
        foreach (var server in servers.EnumerateArray())
        {
            var name = server.GetProperty("name").GetString() ?? "MCP 服务";
            var serverState = Field(server.GetProperty("status"), "state") switch
            {
                "idle" => "待连接",
                "connecting" => "正在连接",
                "connected" => "已连接",
                "reconnecting" => "正在重新连接",
                "waiting-credentials" => "等待凭据",
                "waiting-authorization" => "等待授权",
                "closed" => "连接已关闭",
                "disabled" => "已停用",
                "failed" => "连接失败",
                _ => "状态未知",
            };
            FrameworkElement? action = null;
            if (server.GetProperty("configured").GetBoolean())
            {
                var probe = ConfirmButton("检测工具", $"连接 {name} 并列出工具？", async () =>
                {
                    probeOutput.Children.Clear();
                    var result = await _management.ProbeMcpAsync(name, Token);
                    if (!result.GetProperty("ok").GetBoolean()) { Notice("检测失败，请检查服务配置和授权"); return; }
                    var tools = string.Join("、", result.GetProperty("toolNames").EnumerateArray().Select(n => n.GetString()));
                    probeOutput.Children.Add(Feature("\uE73E", $"{name} · 工具列表", tools.Length > 0 ? tools : "未返回工具"));
                    if (result.GetProperty("truncated").GetBoolean()) Notice("仅显示部分工具");
                }, primary: true);
                var restart = ConfirmButton("重启", $"重启 {name}？", async () =>
                {
                    await _management.RestartMcpAsync(name, Token);
                    await LoadAsync();
                });
                action = ActionBar(probe, restart);
            }
            list.Children.Add(Feature("\uE968", name, $"连接状态 · {serverState}", action));
        }
        Body.Children.Add(SectionTray($"MCP 服务 · {servers.GetArrayLength()} 项", null, list));
        Body.Children.Add(probeOutput);
    }

    private async Task DynamicPlugins()
    {
        var rows = await _management.InventoryAsync(Token);
        if (rows.GetArrayLength() == 0)
        {
            Body.Children.Add(EmptyCard(
                "\uE945",
                "暂无动态扩展",
                "任务在运行中注册动态扩展后，可在这里查看每个包的用途、状态并随时停止。",
                "刷新状态",
                () => _ = RefreshAsync()));
            return;
        }
        var list = new StackPanel { Spacing = 8 };
        foreach (var row in rows.EnumerateArray())
        {
            var agentId = row.GetProperty("agentId").GetString();
            var pluginId = row.GetProperty("pluginId").GetString() ?? "动态扩展";
            var packages = row.GetProperty("packages").EnumerateArray()
                .Select(p => $"{Field(p, "name")} · {Field(p, "purpose")}");
            var detail = $"会话 {agentId}\n" + string.Join("\n", packages);
            FrameworkElement? action = row.TryGetProperty("activeRun", out _)
                ? ConfirmButton("停止扩展", $"停止 {pluginId}？", async () =>
                {
                    await _management.StopPluginAsync(agentId, pluginId, Token);
                    await LoadAsync();
                }, destructive: true)
                : null;
            list.Children.Add(Feature("\uE945", pluginId, detail, action));
        }
        Body.Children.Add(SectionTray($"动态扩展清单 · {rows.GetArrayLength()} 项", null, list));
    }
}
