using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.Protocol;
using Misi.Native.Core.SettingsParity;

namespace Misi.Native.App;

internal sealed partial class SettingsParityView
{
    private async Task DiscoverAsync(LlmConfigurableProviderInfo provider)
    {
        var models = new List<string>();
        try
        {
            var reply = await _client.DiscoverModelsAsync(provider, Token);
            foreach (var item in reply.EnumerateArray())
            {
                var id = item.GetProperty("id").GetString()!;
                if (item.TryGetProperty("contextWindow", out var window)) id += $"   ·   上下文 {window.GetInt64():N0}";
                models.Add(id);
            }
        }
        catch (RemoteError e) when (e.Code == "llm/model-discovery-rejected")
        {
            Notice("该供应商未返回发现结果，显示任务模型目录");
        }
        if (models.Count == 0)
        {
            var catalog = await Api.GetModelCatalogAsync(Token);
            models.AddRange(catalog.Models.Where(m => m.ProviderId == provider.Provider).Select(m => m.ModelId));
        }
        if (models.Count == 0) { Notice("此路由暂无可用模型，请检查供应商配置"); return; }
        var search = new TextBox { PlaceholderText = "查找模型" };
        var list = new ListView { ItemsSource = models, MaxHeight = 320, SelectionMode = ListViewSelectionMode.None };
        search.TextChanged += (_, _) => list.ItemsSource = models.Where(m =>
            m.Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
        await new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = ActualTheme,
            Title = $"{provider.DisplayName} · {models.Count} 个模型", CloseButtonText = "关闭",
            Content = new StackPanel { Spacing = 10, Children = { search, list } } }.ShowAsync();
    }

    private async Task CompareRatesAsync()
    {
        var catalog = await _client.PricingCatalogAsync(Token);
        var entries = catalog.EnumerateArray().OrderBy(row => row.GetProperty("key").GetString()).ToArray();
        if (entries.Length == 0) { Notice("当前没有可比较的费率"); return; }
        var keys = entries.Select(row => row.GetProperty("key").GetString()).ToArray();
        var panel = new StackPanel { Spacing = 10 };
        ComboBox Picker(string title, int index)
        {
            var picker = new ComboBox { Header = title, ItemsSource = keys, SelectedIndex = index,
                HorizontalAlignment = HorizontalAlignment.Stretch };
            panel.Children.Add(picker);
            return picker;
        }
        var first = Picker("模型 A", 0);
        var second = Picker("模型 B", Math.Min(1, keys.Length - 1));
        var chart = new StackPanel { Spacing = 6 };
        panel.Children.Add(chart);
        void RenderRates()
        {
            chart.Children.Clear();
            if (first.SelectedIndex < 0 || second.SelectedIndex < 0) return;
            var a = entries[first.SelectedIndex].GetProperty("rates");
            var b = entries[second.SelectedIndex].GetProperty("rates");
            foreach (var (field, label) in new[] { ("input", "输入"), ("output", "输出"), ("cacheRead", "缓存读取") })
            {
                var x = a.GetProperty(field).GetDouble();
                var y = b.GetProperty(field).GetDouble();
                var peak = Math.Max(x, y);
                var heading = Label($"{label}     A  {x:G6}     B  {y:G6}", 13, Primary, true);
                Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(heading, Microsoft.UI.Xaml.FontNumeralAlignment.Tabular);
                chart.Children.Add(heading);
                chart.Children.Add(new ProgressBar { Value = x, Maximum = peak > 0 ? peak : 1, Foreground = PrimaryAction });
                chart.Children.Add(new ProgressBar { Value = y, Maximum = peak > 0 ? peak : 1, Foreground = Amber });
            }
        }
        first.SelectionChanged += (_, _) => RenderRates();
        second.SelectionChanged += (_, _) => RenderRates();
        RenderRates();
        panel.Children.Add(Label("美元 / 百万 tokens · 仅显示目录基础价，分时、阶梯和自定义费率另计。", 12, Secondary));
        await new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = "基础费率对比",
            CloseButtonText = "关闭", Content = new ScrollViewer { Content = panel, MaxHeight = 460 } }.ShowAsync();
    }
}
