using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.Market;
using Misi.Native.Core.Protocol;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private async Task ManageExternalSkills(SkillMarket market)
    {
        var entries = await market.External(Token);
        if (entries.Length == 0)
        {
            Notice("当前未发现外部技能");
            return;
        }
        var panel = new StackPanel { Spacing = 8 };
        var picker = new ComboBox { Header = "外部技能", HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = entries.Select(item => $"{item.Name} · {(item.Enabled ? "已启用" : "已停用")}").ToArray(),
            SelectedIndex = 0 };
        panel.Children.Add(picker);
        if (await MarketDialog("外部技能", panel, "查看详情").ShowAsync() != ContentDialogResult.Primary ||
            Token.IsCancellationRequested || picker.SelectedIndex < 0) return;
        var entry = entries[picker.SelectedIndex];
        var detail = new StackPanel { Spacing = 8 };
        detail.Children.Add(Label($"{entry.Provider} · {entry.Source}\n{entry.Description}"));
        if (entry.Path != null) detail.Children.Add(MarketDigest("本地路径", entry.Path));
        var enabled = new CheckBox { Content = "启用技能", IsChecked = entry.Enabled };
        var model = new CheckBox { Content = "允许模型自动调用", IsChecked = entry.ModelInvocable };
        detail.Children.Add(Label(entry.UserInvocable ? "允许手动调用" : "禁止手动调用", 13, Secondary));
        detail.Children.Add(enabled);
        detail.Children.Add(model);
        var dialog = MarketDialog(entry.Name, detail, "保存权限");
        dialog.SecondaryButtonText = "安全审查";
        while (!Token.IsCancellationRequested)
        {
            var result = await dialog.ShowAsync();
            if (Token.IsCancellationRequested || result == ContentDialogResult.None) return;
            if (result == ContentDialogResult.Primary)
            {
                await market.SetExternalPolicy(entry.Name, enabled.IsChecked == true, model.IsChecked == true, Token);
                Notice($"已保存并核对 {entry.Name} 的权限");
                return;
            }
            dialog.SecondaryButtonText = "";
            try { MarketReport(detail, (await market.AuditExternal(entry.Name, Token)).Report); }
            catch (RemoteError error) when (error.Code == "skill-manager/operation-failed")
            {
                detail.Children.Add(Label("无法读取此技能的本地目录，审查未完成。", 13, Brick));
            }
        }
    }

    private async Task ShowGovernance(SkillMarket market)
    {
        var report = await market.Governance(Token);
        var budget = report.Budget;
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(Label($"技能总数 {budget.TotalInstalledCount} · 允许模型调用 {budget.ActiveModelSkillCount}"));
        panel.Children.Add(Label($"目录预计占用 {budget.EstimatedTokens:N0} / {budget.BudgetTokens:N0} tokens"));
        if (report.Recommendations.Length == 0) panel.Children.Add(Label("暂无调整建议", 13, Secondary));
        foreach (var item in report.Recommendations)
        {
            var reason = item.Kind switch
            {
                "demote-stale" => "长期未使用", "resolve-overlap" => "描述相似",
                "resolve-shadow" => "同名覆盖", _ => item.Kind,
            };
            var action = item.SuggestedAction == "disable" ? "建议停用" : "建议改为手动调用";
            var target = item.TargetKind == "external" ? "外部技能" : item.Scope switch
            {
                "user" => "当前用户", "workspace" => "工作区", "session" => "本次会话", _ => item.Scope,
            };
            var related = item.RelatedSkillName == null ? "" : $" · {item.RelatedSkillName}";
            panel.Children.Add(Label($"{item.SkillName}（{target}） · {reason}{related}\n{action}"));
        }
        await MarketDialog("技能治理", panel, "").ShowAsync();
    }
}
