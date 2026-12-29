using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.Market;
using Misi.Native.Core.Protocol;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private static string MarketFileText(MarketFile file) =>
        $"{file.Size:N0} 字节\n" + (file.Binary ? "二进制文件" :
            file.Truncated ? "文件超过预览大小限制" : file.Content);

    private void InstalledFiles(StackPanel panel, SkillMarket market, ManagedSkill skill)
    {
        var files = new ComboBox { Header = "已安装文件", ItemsSource = skill.Files,
            HorizontalAlignment = HorizontalAlignment.Stretch };
        var preview = Label("");
        preview.IsTextSelectionEnabled = true;
        files.SelectionChanged += async (_, _) =>
        {
            if (files.SelectedItem is not string path) return;
            preview.Text = "正在读取文件…";
            try
            {
                var file = await market.PreviewFile(skill.Name, path, Token);
                if (files.SelectedItem as string == path) preview.Text = MarketFileText(file);
            }
            catch (OperationCanceledException) when (Token.IsCancellationRequested) { }
            catch (Exception)
            {
                if (files.SelectedItem as string == path) preview.Text = "无法读取文件，请刷新已安装技能。";
            }
        };
        panel.Children.Add(files);
        panel.Children.Add(Tray(preview));
    }

    private void MarketDifferences(StackPanel panel, MarketDiff[] differences)
    {
        var changed = differences.Where(item => item.Status != "unchanged").ToArray();
        if (changed.Length == 0)
        {
            panel.Children.Add(Label("文件内容一致", 13, Secondary));
            return;
        }
        var picker = new ComboBox { Header = $"文件差异 · {changed.Length} 项", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var diff in changed)
        {
            var action = diff.Status switch { "added" => "新增", "modified" => "修改", "removed" => "删除", _ => diff.Status };
            picker.Items.Add($"{action} · {diff.Path}");
        }
        var detail = new StackPanel { Spacing = 8 };
        picker.SelectionChanged += (_, _) =>
        {
            detail.Children.Clear();
            if (picker.SelectedIndex < 0) return;
            var diff = changed[picker.SelectedIndex];
            var missing = diff.Binary ? "二进制文件" : "文件超过预览大小限制";
            if (diff.Status != "added") detail.Children.Add(MarketDigest("当前文件", diff.Before ?? missing));
            if (diff.Status != "removed") detail.Children.Add(MarketDigest("待安装文件", diff.After ?? missing));
        };
        panel.Children.Add(picker);
        panel.Children.Add(detail);
        picker.SelectedIndex = 0;
    }

    private async Task<ManagedSkill[]?> ImportMarketDocument(SkillMarket market, string destination)
    {
        var panel = new StackPanel { Spacing = 8 };
        var name = new TextBox { Header = "技能名称（与文档中的 name 一致）" };
        var text = new TextBox { Header = "SKILL.md 全文", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(name);
        panel.Children.Add(text);
        var dialog = MarketDialog("导入本地技能", panel, "预览");
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || Token.IsCancellationRequested) return null;
        var key = name.Text.Trim();
        var document = text.Text.ReplaceLineEndings("\n");
        if (key == "" || string.IsNullOrWhiteSpace(document))
        {
            Notice("请填写名称和完整的 SKILL.md。", true);
            return null;
        }
        var review = new StackPanel { Spacing = 8 };
        review.Children.Add(Label($"安装到 {destination}，关闭模型自动调用。"));
        review.Children.Add(Label("如有同名技能，安装会用单个 SKILL.md 替换整个目录并删除其余文件。", 14, Brick));
        var exists = (await market.Installed(Token)).Any(item => item.Name == key);
        if (exists)
            MarketDifferences(review, await market.PreviewDocument(key, document, Token));
        else review.Children.Add(MarketDigest("SKILL.md", document));
        if (await MarketDialog(key, review, exists ? "确认替换" : "确认安装").ShowAsync() != ContentDialogResult.Primary ||
            Token.IsCancellationRequested) return null;
        try { return await market.InstallDocument(key, document, Token); }
        catch (RemoteError error) when (error.Code == "skill-manager/invalid-request")
        {
            Notice("请检查技能名称和 SKILL.md 中的 name、description 字段。", true);
            return null;
        }
        catch (RemoteError error) when (error.Code is "skill-manager/confirmation-required" or "skill-manager/audit-blocked")
        {
            using var details = JsonDocument.Parse(error.DetailsJson ?? "{}");
            if (!details.RootElement.TryGetProperty("report", out var report)) throw;
            var audit = report.Deserialize<MarketAudit>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
            if (audit == null || string.IsNullOrWhiteSpace(audit.Digest)) throw;
            var risk = new StackPanel { Spacing = 8 };
            MarketReport(risk, audit);
            var blocked = error.Code == "skill-manager/audit-blocked" || audit.Blocked || audit.RiskLevel == "blocked";
            var confirm = MarketDialog(key, risk, blocked ? "" : "接受风险并安装");
            if (await confirm.ShowAsync() != ContentDialogResult.Primary || blocked || Token.IsCancellationRequested) return null;
            return await market.InstallDocument(key, document, Token, audit.Digest);
        }
    }
}
