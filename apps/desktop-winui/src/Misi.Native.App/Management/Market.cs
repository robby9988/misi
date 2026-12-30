using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.Market;
using Misi.Native.Core.Protocol;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private async Task Market()
    {
        var market = new SkillMarket(Api.Rpc, "user");
        var scopes = new[] { "当前用户", "工作区", "本次会话" };
        var scopeIndex = 0;
        var workspace = "";
        string Destination() => scopeIndex == 1 ? workspace : scopes[scopeIndex];
        MarketSource[] sources = [];
        ManagedSkill[] skills = [];
        await Request(async () => skills = await market.Installed(Token));
        await Request(async () => sources = await market.Sources(Token));
        var defaultSource = sources.FirstOrDefault(item => item.Error == null);
        var source = defaultSource;
        var installed = skills.Length > 0;
        var discoveryText = "";
        var installedText = "";
        var segments = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var header = new Grid();
        header.ColumnDefinitions.Add(new());
        header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        header.Children.Add(new Border
        {
            Background = Muted, CornerRadius = new(10), Padding = new(4),
            Child = segments, HorizontalAlignment = HorizontalAlignment.Left,
        });
        Body.Children.Add(header);

        var bar = new Grid { ColumnSpacing = 8 };
        bar.ColumnDefinitions.Add(new());
        bar.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var query = new TextBox { VerticalAlignment = VerticalAlignment.Stretch };
        AutomationProperties.SetName(query, "搜索技能");
        bar.Children.Add(query);
        Body.Children.Add(bar);
        var results = new StackPanel { Spacing = 4 };
        Body.Children.Add(results);
        Button submit = null!;
        Button filter = null!;
        submit = Command("搜索", () => SearchPage(0), true);
        filter = Command("筛选", Filter);
        Add(header, filter, 1);
        Add(bar, submit, 1);

        void Select(bool local)
        {
            if (installed == local) return;
            _ = RunAsync(() => Request(async () =>
            {
                SetView(local);
                if (local) await LoadInstalled();
                else await SearchPage(0);
            }));
        }

        void SetView(bool local)
        {
            installed = local;
            segments.Children.Clear();
            segments.Children.Add(Segment("发现", "\uE74C", !local, () => Select(false)));
            segments.Children.Add(Segment("已安装", "\uE73E", local, () => Select(true)));
            query.PlaceholderText = local ? "搜索已安装的技能" : "搜索名称、描述或标签";
            query.Text = local ? installedText : discoveryText;
            submit.Visibility = local ? Visibility.Collapsed : Visibility.Visible;
            submit.IsEnabled = source != null;
            results.Children.Clear();
            StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0 });
        }

        async Task Filter()
        {
            var scope = new ComboBox
            {
                Header = "安装范围", ItemsSource = scopes, SelectedIndex = scopeIndex,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            var path = new TextBox { Header = "已注册的工作区路径", Text = workspace };
            var panel = new StackPanel { Spacing = 12 };
            var provider = new ComboBox { Header = "技能源", HorizontalAlignment = HorizontalAlignment.Stretch };
            if (!installed)
            {
                foreach (var item in sources)
                {
                    var choice = new ComboBoxItem
                    {
                        Tag = item, Content = (item.Title ?? item.Id) + (item.Error == null ? "" : "（不可用）"),
                        IsEnabled = item.Error == null,
                    };
                    provider.Items.Add(choice);
                    if (item == source) provider.SelectedItem = choice;
                }
                panel.Children.Add(provider);
            }
            panel.Children.Add(scope);
            panel.Children.Add(path);
            var dialog = MarketDialog("筛选", panel, "应用");
            dialog.SecondaryButtonText = "管理技能源";
            void Validate()
            {
                path.Visibility = scope.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
                dialog.IsPrimaryButtonEnabled = scope.SelectedIndex != 1 || !string.IsNullOrWhiteSpace(path.Text);
            }
            scope.SelectionChanged += (_, _) => Validate();
            path.TextChanged += (_, _) => Validate();
            Validate();
            var result = await dialog.ShowAsync();
            if (Token.IsCancellationRequested) return;
            if (result == ContentDialogResult.Secondary)
            {
                sources = await EditMarketSources(market);
                defaultSource = sources.FirstOrDefault(item => item.Error == null);
                source = sources.FirstOrDefault(item => item.Id == source?.Id && item.Error == null) ?? defaultSource;
                submit.IsEnabled = source != null;
                filter.Content = scopeIndex == 0 && source == defaultSource ? "筛选" : "筛选 · 已选";
                if (!installed)
                {
                    results.Children.Clear();
                    results.Children.Add(Label(source == null ? "暂无可用技能源" : $"当前技能源 · {source.Title ?? source.Id}"));
                }
                return;
            }
            if (result != ContentDialogResult.Primary) return;
            if (provider.SelectedItem is ComboBoxItem { Tag: MarketSource selected }) source = selected;
            scopeIndex = scope.SelectedIndex;
            workspace = path.Text.Trim();
            market = new SkillMarket(Api.Rpc, scopeIndex switch { 1 => "workspace", 2 => "session", _ => "user" }, workspace);
            filter.Content = scopeIndex == 0 && source == defaultSource ? "筛选" : "筛选 · 已选";
            if (installed) await LoadInstalled();
            else await SearchPage(0);
        }

        async Task LoadInstalled()
        {
            skills = [];
            results.Children.Clear();
            skills = await market.Installed(Token);
            ShowInstalled();
        }

        void ShowInstalled()
        {
            results.Children.Clear();
            foreach (var skill in skills)
            {
                if (!skill.Name.Contains(installedText.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                var manage = Command("详情", async () =>
                {
                    var audit = await market.Audit(skill.Name, Token);
                    var changed = await ManageMarketSkill(market, skill, audit, Destination());
                    if (changed == null) return;
                    skills = changed;
                    ShowInstalled();
                });
                var version = skill.MatchingSnapshot?.Version ?? skill.Lock?.Version;
                var state = skill.Enabled ? "已启用" : "已停用";
                results.Children.Add(MarketRow(skill.Name, version == null ? state : $"{state} · {version}", manage));
            }
            if (results.Children.Count == 0)
            {
                if (skills.Length == 0)
                    results.Children.Add(EmptyStateCard("\uE74C", "此范围内还没有安装技能", "可从下方导入本地 SKILL.md 或切换到发现页安装。"));
                else
                    results.Children.Add(EmptyStateCard("\uE721", "未找到匹配的已安装技能", $"没有技能名称包含“{installedText.Trim()}”。", "清除搜索", () =>
                    {
                        query.Text = "";
                        installedText = "";
                        ShowInstalled();
                    }));
            }
            results.Children.Add(MarketRow("本地 SKILL.md", Destination(), Command("导入", async () =>
            {
                var updated = await ImportMarketDocument(market, Destination());
                if (updated == null) return;
                skills = updated;
                query.Text = "";
                ShowInstalled();
                Notice("已安装并核对本地技能");
            })));
            if (scopeIndex != 2)
            {
                results.Children.Add(MarketRow("外部技能", "审查文件和管理调用权限",
                    Command("管理", () => ManageExternalSkills(market))));
                results.Children.Add(MarketRow("技能治理", "目录预算和使用建议",
                    Command("查看", () => ShowGovernance(market))));
            }
        }

        async Task SearchPage(int offset)
        {
            results.Children.Clear();
            StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0 });
            if (source is not { } selected)
            {
                results.Children.Add(Label("暂无可用技能源", 14, Secondary));
                return;
            }
            MarketResults page;
            try
            {
                page = await market.Search(selected.Id, discoveryText.Trim(), offset, Token);
            }
            catch (Exception error) when (!Token.IsCancellationRequested)
            {
                var detail = error switch
                {
                    InvalidDataException or System.Text.Json.JsonException => "返回的技能列表格式有误，请在“筛选”中更换技能源。",
                    RemoteError { Code: "gateway/invocation-unavailable" or "http/404" } => "当前服务未开放技能搜索。",
                    _ => "请检查网络后重新搜索，或在“筛选”中更换技能源。",
                };
                results.Children.Add(EmptyStateCard("", $"无法读取技能源“{selected.Title ?? selected.Id}”",
                    detail, "查看已安装技能", () => Select(true)));
                return;
            }
            if (page.Entries.Length == 0)
                results.Children.Add(EmptyStateCard("\uE721", "未找到匹配的技能",
                    discoveryText.Trim().Length > 0 ? $"技能源中没有匹配“{discoveryText.Trim()}”的条目。" : "当前技能源暂无可展示条目。",
                    discoveryText.Trim().Length > 0 ? "清除搜索" : null,
                    discoveryText.Trim().Length > 0 ? () =>
                    {
                        query.Text = "";
                        discoveryText = "";
                        _ = RunAsync(() => Request(() => SearchPage(0)));
                    } : null));
            foreach (var entry in page.Entries)
            {
                var preview = Command("预览", async () =>
                {
                    var review = await market.Inspect(selected.Id, entry.Id, Token);
                    var changed = await PreviewMarketSkill(market, selected.Id, review, Destination());
                    if (changed == null) return;
                    skills = changed;
                    installedText = "";
                    SetView(true);
                    ShowInstalled();
                    Notice($"已安装并核对 {review.Entry.Name}");
                });
                results.Children.Add(MarketRow(MarketTitle(entry), entry.Description ?? "", preview));
            }
            var footer = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            if (offset > 0) footer.Children.Add(Command("上一页", () => SearchPage(Math.Max(0, offset - 20))));
            footer.Children.Add(Label($"共 {page.Total} 项", 13, Secondary));
            if (page.NextOffset is int next) footer.Children.Add(Command("下一页", () => SearchPage(next)));
            results.Children.Add(footer);
            foreach (var warning in page.Warnings) results.Children.Add(Label(warning, 13, Amber));
        }

        query.TextChanged += (_, _) =>
        {
            if (installed)
            {
                installedText = query.Text;
                ShowInstalled();
            }
            else if (discoveryText != query.Text)
            {
                discoveryText = query.Text;
                results.Children.Clear();
            }
        };
        query.KeyDown += async (_, e) =>
        {
            if (installed || e.Key != Windows.System.VirtualKey.Enter || !submit.IsEnabled) return;
            e.Handled = true;
            await RunAsync(() => Request(() => SearchPage(0)));
        };
        SetView(installed);
        if (installed) ShowInstalled();
        else await SearchPage(0);
    }

    private Grid MarketRow(string title, string description, Button action)
    {
        var row = new Grid
        {
            ColumnSpacing = 12, Padding = new(0, 10, 0, 10),
            BorderBrush = Stroke, BorderThickness = new(0, 0, 0, 1),
        };
        row.ColumnDefinitions.Add(new());
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var copy = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        copy.Children.Add(Label(title, 15, heading: true));
        if (description.Length > 0)
        {
            var summary = Label(description, 13, Secondary);
            summary.MaxLines = 2;
            summary.TextTrimming = TextTrimming.CharacterEllipsis;
            copy.Children.Add(summary);
        }
        row.Children.Add(copy);
        action.VerticalAlignment = VerticalAlignment.Center;
        Add(row, action, 1);
        return row;
    }

    private static string MarketTitle(MarketEntry entry) =>
        string.IsNullOrEmpty(entry.Version) ? entry.Name : $"{entry.Name} · {entry.Version}";

    private static string VersionSummary(ManagedSkill skill) =>
        skill.MatchingSnapshot is { } snapshot ? $"匹配快照 {snapshot.Version ?? snapshot.Id}" :
        skill.Lock?.Version is { } version ? $"安装版本 {version}" : "未标注版本";

    private Border MarketDigest(string title, string digest)
    {
        var value = Label($"{title}\n{digest}", 13);
        value.IsTextSelectionEnabled = true;
        value.TextWrapping = TextWrapping.Wrap;
        return Tray(value);
    }

    private ContentDialog MarketDialog(string title, StackPanel content, string action) => new()
    {
        XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = title,
        Content = new ScrollViewer { Content = content, MaxHeight = Math.Max(160, Scroller.ActualHeight * 0.55),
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
        panel.Children.Add(MarketDigest("文件摘要", audit.Digest));
        foreach (var script in audit.CompanionScripts) panel.Children.Add(Label($"附带脚本 · {script}", 13, Secondary));
        foreach (var binary in audit.BlockedBinaries) panel.Children.Add(Label($"已拦截 · {binary}", 13, Brick));
        foreach (var finding in audit.Findings)
            panel.Children.Add(MarketDigest($"{finding.File}:{finding.Line} · {finding.Severity} · {finding.RuleId}",
                $"{finding.Summary}\n{finding.Excerpt}"));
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
        if (review.Diff != null) MarketDifferences(panel, review.Diff);
        var files = new ComboBox { Header = "文件预览", HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = review.Files.Select(file => file.Path).ToArray() };
        var content = Label("");
        content.IsTextSelectionEnabled = true;
        files.SelectionChanged += (_, _) =>
        {
            if (files.SelectedIndex < 0) return;
            var file = review.Files[files.SelectedIndex];
            content.Text = MarketFileText(file);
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
        panel.Children.Add(Label($"{destination} · {VersionSummary(skill)}", 13, Secondary));
        if (skill.Lock != null) panel.Children.Add(Label($"安装来源 · {skill.Lock.Source}", 13, Secondary));
        if (skill.Files is { Length: > 0 }) InstalledFiles(panel, market, skill);
        if (audit.Tampered)
        {
            panel.Children.Add(Label("文件与安装记录不一致", 14, Brick));
            if (audit.LockedHash != null) panel.Children.Add(MarketDigest("锁定摘要", audit.LockedHash));
        }
        else if (audit.LockedHash == audit.Report.Digest) panel.Children.Add(Label("文件与锁定摘要一致", 13, Success));
        MarketReport(panel, audit.Report);
        panel.Children.Add(Label(skill.UserInvocable ? "允许手动调用" : "禁止手动调用", 13, Secondary));
        var enabled = new CheckBox { Content = "启用技能", IsChecked = skill.Enabled };
        var model = new CheckBox { Content = "允许模型自动调用", IsChecked = skill.ModelInvocable };
        panel.Children.Add(enabled);
        panel.Children.Add(model);
        var dialog = MarketDialog(skill.Name, panel, "保存权限");
        dialog.SecondaryButtonText = "卸载";
        var rollback = false;
        var snapshots = new ComboBox { Header = "恢复历史文件", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var snapshot in skill.Snapshots.Reverse())
        {
            var time = DateTimeOffset.FromUnixTimeMilliseconds(snapshot.CreatedAt).ToLocalTime();
            snapshots.Items.Add(new ComboBoxItem { Tag = snapshot, Content = $"{time:g} · {snapshot.Version ?? snapshot.Id}" });
        }
        if (snapshots.Items.Count > 0)
        {
            panel.Children.Add(snapshots);
            var restore = new Button { Content = "回滚", IsEnabled = false };
            snapshots.SelectionChanged += (_, _) => restore.IsEnabled = snapshots.SelectedIndex >= 0;
            restore.Click += (_, _) => { rollback = true; dialog.Hide(); };
            panel.Children.Add(restore);
        }
        else panel.Children.Add(Label("暂无可回滚的快照", 13, Secondary));
        var result = await dialog.ShowAsync();
        if (Token.IsCancellationRequested) return null;
        if (result == ContentDialogResult.Primary)
        {
            var updated = await market.SetPolicy(skill.Name, enabled.IsChecked == true, model.IsChecked == true, Token);
            Notice($"已保存并核对 {skill.Name} 的权限");
            return updated;
        }
        if (result == ContentDialogResult.Secondary)
        {
            var removal = new StackPanel { Spacing = 8 };
            removal.Children.Add(Label($"将删除 {destination} 中的 {skill.Name}、全部文件、快照和锁记录。此操作无法撤销。"));
            if (await MarketDialog("确认卸载", removal, "卸载").ShowAsync() != ContentDialogResult.Primary ||
                Token.IsCancellationRequested) return null;
            var remaining = await market.Uninstall(skill.Name, Token);
            Notice($"已卸载并核对 {skill.Name}");
            return remaining;
        }
        if (!rollback ||
            snapshots.SelectedItem is not ComboBoxItem { Tag: MarketSnapshot selected } choice) return null;
        var confirm = new StackPanel { Spacing = 8 };
        confirm.Children.Add(Label($"将用 {choice.Content} 覆盖 {destination} 中的 {skill.Name} 文件。"));
        confirm.Children.Add(MarketDigest("目标快照摘要", selected.Digest));
        confirm.Children.Add(Label("回滚将保留已保存的启用状态和模型调用权限。", 13, Secondary));
        if (await MarketDialog("确认回滚", confirm, "恢复文件").ShowAsync() != ContentDialogResult.Primary ||
            Token.IsCancellationRequested) return null;
        var restored = await market.Rollback(skill.Name, selected, Token);
        Notice($"已恢复 {skill.Name} 至 {selected.Version ?? selected.Id} 并核对文件摘要");
        return restored;
    }
}
