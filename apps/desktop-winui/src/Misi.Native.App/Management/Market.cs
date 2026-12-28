using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.Market;
using Misi.Native.Core.Protocol;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private async Task Market()
    {
        var scope = new ComboBox
        {
            Header = "安装范围", ItemsSource = new[] { "当前用户", "工作区", "本次会话" },
            SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var path = new TextBox { Header = "已注册的工作区路径", Visibility = Visibility.Collapsed };
        var source = new ComboBox { Header = "技能源", HorizontalAlignment = HorizontalAlignment.Stretch };
        var query = new TextBox { Header = "搜索技能", PlaceholderText = "名称、描述或标签" };
        var results = new StackPanel { Spacing = 8 };
        var installed = new StackPanel { Spacing = 8 };
        var filters = new StackPanel { Spacing = 12 };
        var browse = Command("查看已安装技能", async () =>
        {
            if (Target() is not { } market) return;
            var items = await market.Installed(Token);
            results.Children.Clear();
            ShowInstalled(market, items);
            installed.StartBringIntoView();
        });
        var search = new StackPanel { Spacing = 8 };
        filters.Children.Add(Fields(scope, source, browse));
        filters.Children.Add(path);
        var submit = Command("搜索", () => SearchPage(0), true);
        submit.IsEnabled = false;
        filters.Children.Add(Fields(query, null, submit));
        filters.Children.Add(search);
        Body.Children.Add(Tray(SurfaceCard(filters)));

        Grid Fields(Control first, Control? second, Button command)
        {
            var grid = new Grid { ColumnSpacing = 12, RowSpacing = 8 };
            grid.ColumnDefinitions.Add(new());
            grid.ColumnDefinitions.Add(new());
            grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            grid.Children.Add(first);
            if (second != null) Add(grid, second, 1);
            command.VerticalAlignment = VerticalAlignment.Bottom;
            Add(grid, command, 2);
            grid.SizeChanged += (_, e) =>
            {
                var narrow = e.NewSize.Width < 520;
                var rows = narrow ? grid.Children.Count : 1;
                while (grid.RowDefinitions.Count < rows) grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
                for (var i = 0; i < grid.Children.Count; i++)
                {
                    var child = (FrameworkElement)grid.Children[i];
                    Grid.SetColumn(child, narrow ? 0 : child == command ? 2 : i);
                    Grid.SetColumnSpan(child, narrow ? 3 : child == first && second == null ? 2 : 1);
                    Grid.SetRow(child, narrow ? i : 0);
                }
                while (grid.RowDefinitions.Count > rows) grid.RowDefinitions.RemoveAt(rows);
                command.HorizontalAlignment = narrow ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
            };
            return grid;
        }
        Body.Children.Add(results);
        Body.Children.Add(installed);

        SkillMarket? Target()
        {
            if (scope.SelectedIndex == 1 && string.IsNullOrWhiteSpace(path.Text))
            {
                Notice("请输入已注册的工作区路径");
                return null;
            }
            return new SkillMarket(Api.Rpc, scope.SelectedIndex switch { 1 => "workspace", 2 => "session", _ => "user" },
                path.Text.Trim());
        }

        string Destination() => scope.SelectedIndex == 1 ? path.Text.Trim() : (string)scope.SelectedItem;

        void ShowInstalled(SkillMarket market, ManagedSkill[] items)
        {
            installed.Children.Clear();
            installed.Children.Add(Label($"已安装 · {items.Length}", 15, heading: true));
            foreach (var skill in items)
            {
                var state = skill.Enabled ? "已启用" : "已停用";
                var permission = skill.ModelInvocable ? "允许模型调用" : "禁止模型调用";
                var manage = Command("审查与回滚", async () =>
                {
                    var audit = await market.Audit(skill.Name, Token);
                    var changed = await ManageMarketSkill(market, skill, audit, Destination());
                    if (changed != null)
                    {
                        ShowInstalled(market, changed);
                        Notice("已核对技能状态");
                    }
                });
                installed.Children.Add(Feature("\uE73E", skill.Name, $"{state} · {permission}", manage));
            }
        }

        async Task SearchPage(int offset)
        {
            if (source.SelectedItem is not ComboBoxItem { Tag: MarketSource selected } || Target() is not { } market)
                return;
            var page = await market.Search(selected.Id, query.Text.Trim(), offset, Token);
            results.Children.Clear();
            results.Children.Add(Label($"搜索结果 · 共 {page.Total} 项", 15, heading: true));
            foreach (var warning in page.Warnings) results.Children.Add(Label(warning, 13, Amber));
            if (offset > 0)
                results.Children.Add(Command("上一页", () => SearchPage(Math.Max(0, offset - 20))));
            foreach (var entry in page.Entries)
            {
                var preview = Command("预览", async () =>
                {
                    var review = await market.Inspect(selected.Id, entry.Id, Token);
                    var changed = await PreviewMarketSkill(market, selected.Id, review, Destination());
                    if (changed != null)
                    {
                        ShowInstalled(market, changed);
                        Notice($"已安装并核对 {review.Entry.Name}");
                        installed.StartBringIntoView();
                    }
                });
                results.Children.Add(Feature("\uE74C", MarketTitle(entry), entry.Description ?? "", preview));
            }
            if (page.NextOffset is int next) results.Children.Add(Command("下一页", () => SearchPage(next)));
        }

        scope.SelectionChanged += (_, _) =>
        {
            path.Visibility = scope.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
            installed.Children.Clear();
            results.Children.Clear();
        };
        path.TextChanged += (_, _) => { installed.Children.Clear(); results.Children.Clear(); };
        source.SelectionChanged += (_, _) => results.Children.Clear();
        query.TextChanged += (_, _) => results.Children.Clear();
        query.KeyDown += async (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter || !submit.IsEnabled) return;
            e.Handled = true;
            await RunAsync(() => Request(() => SearchPage(0)));
        };

        var initial = new SkillMarket(Api.Rpc, "user");
        await Request(async () => ShowInstalled(initial, await initial.Installed(Token)));
        foreach (var item in await initial.Sources(Token))
        {
            var choice = new ComboBoxItem
            {
                Tag = item, Content = (item.Title ?? item.Id) + (item.Error == null ? "" : "（不可用）"),
                IsEnabled = item.Error == null,
            };
            source.Items.Add(choice);
            if (choice.IsEnabled && source.SelectedIndex < 0) source.SelectedItem = choice;
        }
        submit.IsEnabled = source.SelectedIndex >= 0;
        if (!submit.IsEnabled) search.Children.Add(Label("暂无可用技能源，请检查技能源配置", 13, Secondary));
    }

    private static string MarketTitle(MarketEntry entry) =>
        string.IsNullOrEmpty(entry.Version) ? entry.Name : $"{entry.Name} · {entry.Version}";

    private ContentDialog MarketDialog(string title, StackPanel content, string action) => new()
    {
        XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = title,
        Content = new ScrollViewer { Content = content, MaxHeight = Math.Max(160, ActualHeight * 0.55),
            HorizontalContentAlignment = HorizontalAlignment.Stretch },
        PrimaryButtonText = action, CloseButtonText = "关闭",
    };

    private void MarketReport(StackPanel panel, MarketAudit audit)
    {
        var risk = audit.RiskLevel switch
        {
            "clean" => "未发现风险", "info" => "提示", "warn" => "警告", "high" => "高风险",
            "blocked" => "禁止安装", _ => audit.RiskLevel,
        };
        panel.Children.Add(Label($"安全审查 · {risk}", 15, audit.Blocked ? Brick : Primary, true));
        foreach (var script in audit.CompanionScripts) panel.Children.Add(Label($"附带脚本 · {script}", 13, Secondary));
        foreach (var binary in audit.BlockedBinaries) panel.Children.Add(Label($"已拦截 · {binary}", 13, Brick));
        foreach (var finding in audit.Findings)
            panel.Children.Add(Label($"{finding.File}:{finding.Line} · {finding.Severity}\n{finding.Summary}"));
    }

    private async Task<ManagedSkill[]?> PreviewMarketSkill(SkillMarket market, string sourceId,
        MarketInspection review, string destination)
    {
        var panel = new StackPanel { Spacing = 8 };
        var entry = review.Entry;
        panel.Children.Add(Label($"{sourceId} · {entry.Id}\n安装到 {destination}", 13, Secondary));
        if (entry.Description != null) panel.Children.Add(Label(entry.Description));
        if (entry.Author != null) panel.Children.Add(Label($"作者 · {entry.Author}"));
        if (entry.Tags.Length > 0) panel.Children.Add(Label(string.Join(" · ", entry.Tags), 13, Secondary));
        MarketReport(panel, review.Audit);
        foreach (var diff in review.Diff ?? [])
        {
            if (diff.Status == "unchanged") continue;
            var change = diff.Status switch { "added" => "新增", "modified" => "修改", "removed" => "删除", _ => diff.Status };
            panel.Children.Add(Label($"{change} · {diff.Path}", 13, Secondary));
        }
        var files = new ComboBox { Header = "文件预览", HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = review.Files.Select(file => file.Path).ToArray() };
        var content = Label("");
        content.IsTextSelectionEnabled = true;
        files.SelectionChanged += (_, _) =>
        {
            if (files.SelectedIndex < 0) return;
            var file = review.Files[files.SelectedIndex];
            content.Text = $"{file.Size:N0} 字节" + (file.Truncated ? " · 仅显示部分内容" : "") + "\n" +
                (file.Binary ? "二进制文件" : file.Content);
        };
        panel.Children.Add(files);
        panel.Children.Add(Tray(content));
        if (review.Files.Length > 0)
            files.SelectedIndex = Math.Max(0, Array.FindIndex(review.Files, f => f.Path == "SKILL.md"));
        var model = new CheckBox { Content = "允许模型自动调用", IsChecked = false };
        var acknowledge = new CheckBox { Content = "我已审查并接受以上风险" };
        var dialog = MarketDialog(MarketTitle(entry), panel, "确认安装");
        if (review.Audit.Blocked || review.Audit.RiskLevel == "blocked")
        {
            dialog.PrimaryButtonText = "";
            panel.Children.Add(Label("安全审查已阻止安装", 14, Brick));
        }
        else
        {
            panel.Children.Add(model);
            if (review.Audit.RequiresConfirmation)
            {
                panel.Children.Add(acknowledge);
                dialog.IsPrimaryButtonEnabled = false;
                acknowledge.Checked += (_, _) => dialog.IsPrimaryButtonEnabled = true;
                acknowledge.Unchecked += (_, _) => dialog.IsPrimaryButtonEnabled = false;
            }
        }
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || Token.IsCancellationRequested) return null;
        try { return await market.Install(sourceId, review, model.IsChecked == true, acknowledge.IsChecked == true, Token); }
        catch (RemoteError error) when (error.Code is "skill-market/confirmation-required" or "skill-manager/confirmation-required"
            or "skill-market/audit-blocked" or "skill-manager/audit-blocked")
        {
            Notice("安装已被安全审查阻止，请重新预览并核对风险");
            return null;
        }
    }

    private async Task<ManagedSkill[]?> ManageMarketSkill(SkillMarket market, ManagedSkill skill,
        LiveSkillAudit audit, string destination)
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(Label(destination, 13, Secondary));
        if (audit.Tampered) panel.Children.Add(Label("文件与安装记录不一致", 14, Brick));
        MarketReport(panel, audit.Report);
        panel.Children.Add(Label(skill.UserInvocable ? "允许手动调用" : "禁止手动调用", 13, Secondary));
        var enabled = new CheckBox { Content = "启用技能", IsChecked = skill.Enabled };
        var model = new CheckBox { Content = "允许模型自动调用", IsChecked = skill.ModelInvocable };
        panel.Children.Add(enabled);
        panel.Children.Add(model);
        var dialog = MarketDialog(skill.Name, panel, "保存权限");
        var snapshots = new ComboBox { Header = "恢复历史文件", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var snapshot in skill.Snapshots.Reverse())
        {
            var time = DateTimeOffset.FromUnixTimeMilliseconds(snapshot.CreatedAt).ToLocalTime();
            snapshots.Items.Add(new ComboBoxItem { Tag = snapshot, Content = $"{time:g} · {snapshot.Version ?? snapshot.Id}" });
        }
        if (snapshots.Items.Count > 0)
        {
            panel.Children.Add(snapshots);
            dialog.SecondaryButtonText = "回滚";
            dialog.IsSecondaryButtonEnabled = false;
            snapshots.SelectionChanged += (_, _) => dialog.IsSecondaryButtonEnabled = snapshots.SelectedIndex >= 0;
        }
        else panel.Children.Add(Label("暂无可回滚的快照", 13, Secondary));
        var result = await dialog.ShowAsync();
        if (Token.IsCancellationRequested) return null;
        if (result == ContentDialogResult.Primary)
            return await market.SetPolicy(skill.Name, enabled.IsChecked == true, model.IsChecked == true, Token);
        if (result != ContentDialogResult.Secondary ||
            snapshots.SelectedItem is not ComboBoxItem { Tag: MarketSnapshot selected } choice) return null;
        var confirm = new StackPanel { Spacing = 8 };
        confirm.Children.Add(Label($"将用 {choice.Content} 覆盖 {destination} 中的 {skill.Name} 文件。"));
        if (await MarketDialog("确认回滚", confirm, "恢复文件").ShowAsync() != ContentDialogResult.Primary ||
            Token.IsCancellationRequested) return null;
        return await market.Rollback(skill.Name, selected, Token);
    }
}
