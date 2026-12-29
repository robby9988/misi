using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.Market;
using Misi.Native.Core.Protocol;
using Misi.Native.Core.Security;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private async Task<MarketSource[]> EditMarketSources(SkillMarket market)
    {
        var original = await market.Sources(Token);
        var panel = new StackPanel { Spacing = 8 };
        var fields = new StackPanel { Spacing = 12 };
        panel.Children.Add(fields);
        var readers = new List<Func<MarketSource?>>();
        void AddSource(MarketSource? source)
        {
            var row = new StackPanel { Spacing = 8 };
            var id = new TextBox { Header = "标识（小写字母、数字和短横线）", Text = source?.Id ?? "", MaxLength = 64 };
            var title = new TextBox { Header = "名称（可选）", Text = source?.Title ?? "" };
            var kind = new ComboBox { Header = "类型", ItemsSource = new[] { "dsh-index", "well-known", "github", "skills-sh" },
                HorizontalAlignment = HorizontalAlignment.Stretch, SelectedItem = source?.Kind ?? "dsh-index" };
            var url = new TextBox { Header = "地址", Text = source?.Url ?? "" };
            var remove = new CheckBox { Content = "保存时移除此源" };
            row.Children.Add(id);
            row.Children.Add(title);
            row.Children.Add(kind);
            row.Children.Add(url);
            if (source?.Error != null) row.Children.Add(Label(source.Error, 13, Brick));
            row.Children.Add(remove);
            fields.Children.Add(Tray(row));
            readers.Add(() => remove.IsChecked == true ? null :
                new MarketSource(id.Text.Trim(), string.IsNullOrWhiteSpace(title.Text) ? null : title.Text.Trim(),
                    null, kind.SelectedItem as string ?? "", url.Text.Trim()));
        }
        foreach (var source in original) AddSource(source);
        var add = new Button { Content = "添加技能源" };
        add.Click += (_, _) => AddSource(null);
        panel.Children.Add(add);
        var error = Label("", 13, Brick);
        panel.Children.Add(error);
        var dialog = MarketDialog("管理技能源", panel, "保存列表");
        while (await dialog.ShowAsync() == ContentDialogResult.Primary && !Token.IsCancellationRequested)
        {
            var edited = readers.Select(read => read()).OfType<MarketSource>().ToArray();
            if (edited.Any(item => item.Id == "" || item.Kind == "" || item.Url == "") ||
                edited.DistinctBy(item => item.Id).Count() != edited.Length)
            {
                error.Text = "请填写唯一标识、类型和地址。";
                continue;
            }
            if (edited.Any(item => !DesktopBoundarySecurity.ValidateRemoteServiceUri(item.Url, allowLoopbackHttp: true).IsValid))
            {
                error.Text = "技能源地址仅支持 HTTPS 或本机回环 HTTP，且不能包含内嵌凭据或非法字符。";
                continue;
            }
            try
            {
                var saved = await market.SaveSources(original, edited, Token);
                Notice("已保存并核对技能源");
                return saved;
            }
            catch (RemoteError failure) when (failure.Code is "skill-market/invalid-source" or "skill-market/invalid-request")
            {
                error.Text = "技能源无效，请检查标识、类型和地址。";
            }
            catch (InvalidOperationException)
            {
                Notice("技能源已更改，请重新打开管理窗口。", true);
                return await market.Sources(Token);
            }
        }
        return original;
    }
}
