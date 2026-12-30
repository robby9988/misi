using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.PluginControls;
using Misi.Native.Core.Protocol;
using Misi.Native.Core.Security;
using static Misi.Native.Core.PluginControls.PluginControlClient;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private async Task PluginControls()
    {
        var client = new PluginControlClient(Api.Rpc);
        Body.Children.Add(Label("插件市场", 16, heading: true));
        await PluginSection(() => PluginIndexes(client));
        Body.Children.Add(Label("版本兼容性豁免", 16, heading: true));
        await PluginSection(() => PluginExemptions(client));
        var accounts = new StackPanel { Spacing = 12 };
        Body.Children.Add(Label("连接器账号", 16, heading: true));
        accounts.Loaded += (_, _) => _ = WatchPluginAccounts(client, accounts);
        Body.Children.Add(accounts);
    }

    private async Task PluginSection(Func<Task> load)
    {
        try { await load(); }
        catch (RemoteError error)
        {
            Line(error.Code is "http/404" or "gateway/invocation-unavailable"
                ? "当前服务未开放此功能" : "无法读取此项，请刷新重试");
        }
    }

    private async Task PluginExemptions(PluginControlClient client)
    {
        var state = await client.ExemptionsAsync(Token);
        foreach (var warning in state.GetProperty("warnings").EnumerateArray()) Line(warning.GetString()!);
        var exemptions = state.GetProperty("exemptions");
        var list = new StackPanel { Spacing = 8 };
        foreach (var pair in exemptions.EnumerateObject())
        foreach (var runtime in pair.Value.EnumerateArray())
        {
            var version = runtime.GetString()!;
            var revoke = ConfirmButton("撤销豁免", $"撤销 {pair.Name} 在 Misi {version} 上的豁免？插件可能停用。",
                () => ChangePlugin(client.SetExemptionAsync(pair.Name, version, false, Token)), destructive: true);
            list.Children.Add(Feature("\uEA18", pair.Name, $"Misi {version}", revoke));
        }
        if (list.Children.Count == 0)
            Body.Children.Add(EmptyCard("\uEA18", "当前没有版本豁免", "所有已启用插件均符合当前宿主版本要求，无需跳过兼容检查。"));
        else Body.Children.Add(SectionTray($"已生效豁免 · {list.Children.Count} 项", null, list));
        var package = new TextBox { Header = "插件包名和精确版本", PlaceholderText = "@scope/name@1.2.3" };
        var host = new TextBox { Header = "当前 Misi 版本" };
        Body.Children.Add(SectionTray("添加版本豁免", "仅在明确了解兼容性风险时手动添加", SurfaceCard(new StackPanel
        {
            Spacing = 10,
            Children = { package, host, ActionBar(Command("添加豁免", () => GrantPluginExemption(client, package.Text.Trim(), host.Text.Trim()))) },
        })));
    }

    private async Task GrantPluginExemption(PluginControlClient client, string package, string runtime)
    {
        if (package.Length == 0 || runtime.Length == 0) { Notice("请填写插件包名、版本和当前 Misi 版本"); return; }
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = "允许不兼容的插件运行？",
            Content = $"{package} · Misi {runtime}\n跳过版本检查可能导致应用崩溃或数据丢失。",
            PrimaryButtonText = "接受风险并添加豁免", CloseButtonText = "取消"
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && !Token.IsCancellationRequested)
            await ChangePlugin(client.SetExemptionAsync(package, runtime, true, Token));
    }

    private async Task PluginIndexes(PluginControlClient client)
    {
        var indexes = (await client.IndexesAsync(Token)).EnumerateArray().ToArray();
        var urls = indexes.Select(index => Required(index, "url")).ToArray();
        var edit = new TextBox { Header = "市场索引地址（每行一个）", Text = string.Join("\r", urls), AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, MaxHeight = 160 };
        var saveIndexes = ConfirmButton("保存索引", "用上方地址替换当前索引列表？清空后将移除全部索引。", async () =>
        {
            var rawLines = edit.Text.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var normalized = new List<string>(rawLines.Length);
            foreach (var line in rawLines)
            {
                var validated = DesktopBoundarySecurity.ValidateRemoteServiceUri(line, allowLoopbackHttp: true);
                if (!validated.IsValid || validated.Value is not { } uri)
                {
                    Notice("索引地址仅支持 HTTPS 或本机回环 HTTP，且不能包含内嵌凭据或非法字符", true);
                    return;
                }
                normalized.Add(uri.AbsoluteUri);
            }
            var updated = normalized.ToArray();
            if (!await client.SaveIndexesAsync(urls, updated, Token))
            {
                Notice("索引列表已在其他位置更改，请刷新后重新编辑", true);
                return;
            }
            await LoadAsync();
        }, primary: true);
        Body.Children.Add(SectionTray("市场索引源", "配置用于检索远程插件包的索引清单", SurfaceCard(new StackPanel
        {
            Spacing = 10,
            Children = { edit, ActionBar(saveIndexes) },
        })));
        if (urls.Length == 0) return;
        var source = new ComboBox { Header = "搜索来源", ItemsSource = urls, SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch };
        var search = new TextBox { Header = "插件名称或关键字", PlaceholderText = "输入关键字搜索索引" };
        var results = new StackPanel { Spacing = 10 };
        source.SelectionChanged += (_, _) => results.Children.Clear();
        search.TextChanged += (_, _) => results.Children.Clear();
        var searchPanel = new StackPanel { Spacing = 10 };
        searchPanel.Children.Add(source);
        foreach (var index in indexes.Where(index => index.TryGetProperty("error", out _)))
            searchPanel.Children.Add(Label($"{Required(index, "url")} · 索引不可用，请检查地址或重试", 12.5, Amber));
        searchPanel.Children.Add(search);
        searchPanel.Children.Add(ActionBar(Command("搜索插件", () => SearchPlugins(client, results, urls[source.SelectedIndex], search.Text.Trim(), 0, null), primary: true)));
        Body.Children.Add(SurfaceCard(searchPanel));
        Body.Children.Add(results);
    }

    private async Task SearchPlugins(PluginControlClient client, StackPanel results, string url, string text, int offset, long? snapshot)
    {
        var page = await client.SearchAsync(url, text, offset, snapshot, Token);
        results.Children.Clear();
        results.Children.Add(Label($"{Copy(page, "title")} · 共 {Field(page, "total")} 项"));
        foreach (var entry in page.GetProperty("entries").EnumerateArray())
        {
            var name = Required(entry, "name");
            var title = Copy(entry, "title");
            var versions = entry.GetProperty("versions").EnumerateArray().ToArray();
            var picks = versions.Select(v => Required(v, "version")).ToArray();
            var select = new ComboBox { ItemsSource = picks, SelectedIndex = Math.Max(0, Array.IndexOf(picks, Copy(entry, "defaultVersion"))) };
            var actions = new StackPanel { Spacing = 8 };
            void SelectVersion()
            {
                actions.Children.Clear();
                if (select.SelectedIndex < 0) return;
                var listing = versions[select.SelectedIndex];
                var version = picks[select.SelectedIndex];
                actions.Children.Add(Command("查看详情", async () =>
                {
                    var detail = await client.DetailAsync(url, name, version, Token);
                    var body = Label(Copy(detail, "markdown") is { Length: > 0 } markdown ? markdown : "没有可用的说明文档");
                    body.IsTextSelectionEnabled = true;
                    await new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = $"{name}@{version}",
                        Content = new ScrollViewer { Content = body, MaxHeight = 420 }, CloseButtonText = "关闭" }.ShowAsync();
                }));
                var compatibility = listing.GetProperty("compatibility");
                if (!compatibility.GetProperty("compatible").GetBoolean())
                {
                    var runtime = Required(compatibility, "runtimeVersion");
                    if (!compatibility.GetProperty("exempted").GetBoolean())
                    {
                        actions.Children.Add(Label($"与 Misi {runtime} 不兼容"));
                        actions.Children.Add(Command("添加豁免", () => GrantPluginExemption(client, $"{name}@{version}", runtime)));
                        return;
                    }
                    actions.Children.Add(Label($"已豁免 Misi {runtime} 的版本检查"));
                }
                var install = listing.GetProperty("install");
                var spec = Required(install, "spec");
                var target = $"{name}@{version}\n{spec}\n{Copy(install, "registry")}".TrimEnd();
                if (listing.GetProperty("update").GetBoolean())
                    actions.Children.Add(ConfirmButton("更新", target, () => ChangePlugin(client.UpdateBundleAsync(name, version, spec, Token))));
                else if (Required(entry.GetProperty("installation"), "status") == "not-installed")
                    actions.Children.Add(ConfirmButton("安装并启用", target, async () =>
                    {
                        if (!await ExtensionInstaller.CanInstallAsync(Api.Mux, Token)) { Notice("当前连接没有安装权限"); return; }
                        var outcome = await client.InstallAsync(name, listing, Token);
                        await _management.InventoryAsync(Token);
                        results.Children.Clear();
                        Notice(outcome);
                    }));
            }
            select.SelectionChanged += (_, _) => SelectVersion();
            SelectVersion();
            var state = entry.GetProperty("installation");
            var status = Required(state, "status") switch
            {
                "provided" => "内置", "installed" => "已安装", "update-available" => "可更新",
                "different-version" => "已安装其他版本", "not-installed" => "未安装", _ => "状态未知"
            };
            var card = new StackPanel { Spacing = 8 };
            card.Children.Add(Label(title.Length > 0 ? $"{title} · {name}" : name, 15, heading: true));
            card.Children.Add(Label($"{status} {Copy(state, "installedVersion")}\n{Copy(entry, "description")}".TrimEnd()));
            card.Children.Add(select);
            card.Children.Add(actions);
            results.Children.Add(SurfaceCard(card));
        }
        var fetched = page.GetProperty("fetchedAt").GetInt64();
        if (offset > 0) results.Children.Add(Command("上一页", () => SearchPlugins(client, results, url, text, Math.Max(0, offset - PageSize), fetched)));
        if (page.GetProperty("nextOffset") is { ValueKind: JsonValueKind.Number } next)
            results.Children.Add(Command("下一页", () => SearchPlugins(client, results, url, text, next.GetInt32(), fetched)));
    }
}
