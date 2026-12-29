using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.AutomationParity;
using Windows.Storage;

namespace Misi.Native.App;

public sealed partial class MainWindow
{
    private readonly StackPanel _homeActions = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _pendingSummary = new();
    private readonly TextBlock _scheduleSummary = new();
    private readonly TextBlock _recentSummary = new() { MaxWidth = 200, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly List<string> _recentFiles = [];
    private int _scheduleRead;

    private StackPanel BuildHomeActions()
    {
        var shortcuts = new Grid { ColumnSpacing = 10, RowSpacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        void Shortcut(string glyph, string title, Action action)
        {
            var button = ShellButton(glyph, title, action, true);
            button.Background = _cardBrush;
            button.BorderBrush = _lineBrush;
            button.BorderThickness = new(1);
            button.CornerRadius = new(18);
            button.Height = 36;
            button.Padding = new(14, 0, 14, 0);
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            shortcuts.Children.Add(button);
        }
        Shortcut("\uE8B7", "整理文件夹", () => InsertSuggestion("请列出文件原路径和建议的新路径，供我勾选。确认后只移动勾选的文件，跳过冲突，不删除文件。"));
        Shortcut("\uE80A", "汇总文档", () => InsertSuggestion("请把文档和表格汇总成可搜索、排序的明细表，用图表展示关键数据，注明来源和单位。"));
        Shortcut("\uE721", "查资料", () => InsertSuggestion("请查找以下资料并注明来源："));
        Shortcut("\uE7F4", "电脑协助", () => NavigateRail("电脑协助"));
        void ArrangeShortcuts(double width)
        {
            int columns = width >= 510 ? 4 : width >= 260 ? 2 : 1;
            if (columns == shortcuts.ColumnDefinitions.Count) return;
            shortcuts.ColumnDefinitions.Clear();
            shortcuts.RowDefinitions.Clear();
            for (int i = 0; i < columns; i++) shortcuts.ColumnDefinitions.Add(new());
            for (int i = 0; i < shortcuts.Children.Count; i++)
            {
                if (i % columns == 0) shortcuts.RowDefinitions.Add(new() { Height = GridLength.Auto });
                var button = (Button)shortcuts.Children[i];
                Grid.SetColumn(button, i % columns);
                Grid.SetRow(button, i / columns);
            }
        }
        ArrangeShortcuts(_composerViewport.ActualWidth);
        _composerViewport.SizeChanged += (_, e) => ArrangeShortcuts(e.NewSize.Width);
        var items = new StackPanel { Spacing = 8, Children = { shortcuts } };
        _homeActions.Children.Add(items);

        Button Summary(string glyph, string title, TextBlock detail)
        {
            var button = ShellButton(glyph, title);
            button.Width = double.NaN;
            button.HorizontalAlignment = HorizontalAlignment.Center;
            button.Padding = new(8, 0, 8, 0);
            detail.FontSize = 12;
            button.Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children = { new FontIcon { Glyph = glyph, FontSize = 14 }, detail }
            };
            button.Visibility = Visibility.Collapsed;
            detail.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
            {
                bool visible = detail == _pendingSummary ? _approvals.Count > 0 : detail.Text.Length > 0;
                button.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            });
            items.Children.Add(button);
            return button;
        }
        var recent = Summary("\uE8E5", "最近文件", _recentSummary);
        recent.Click += (_, _) =>
        {
            var menu = new MenuFlyout();
            foreach (var path in _recentFiles)
            {
                var entry = new MenuFlyoutItem { Text = "添加 " + Path.GetFileName(path) };
                ToolTipService.SetToolTip(entry, path);
                entry.Click += async (_, _) =>
                {
                    var generation = _conversationGeneration;
                    try { AddAttachments([await StorageFile.GetFileFromPathAsync(path)], generation); }
                    catch (Exception) { ShellNotice("文件不可用，请重新选择"); }
                };
                menu.Items.Add(entry);
            }
            var browse = new MenuFlyoutItem { Text = "选择其他文件…" };
            browse.Click += (_, _) => _ = PickAttachmentsAsync(false);
            menu.Items.Add(browse);
            menu.ShowAt(recent);
        };
        Summary("\uEA18", "待我确认", _pendingSummary).Click += (_, _) => NavigateRail("待我确认");
        Summary("\uE823", "定时任务", _scheduleSummary).Click += (_, _) => NavigateRail("定时任务");
        return _homeActions;
    }

    private void RememberFile(string path)
    {
        _recentFiles.RemoveAll(item => string.Equals(item, path, StringComparison.OrdinalIgnoreCase));
        _recentFiles.Insert(0, path);
        if (_recentFiles.Count > 6) _recentFiles.RemoveAt(6);
        _recentSummary.Text = "最近文件 · " + Path.GetFileName(path);
    }

    private async Task RefreshScheduleSummaryAsync()
    {
        if (_rpc == null || !_ready) return;
        var read = ++_scheduleRead;
        try
        {
            var tasks = await new AutomationParityClient(_rpc).CatalogAsync(_windowLifetime.Token);
            if (read != _scheduleRead) return;
            _scheduleSummary.Text = tasks.Length == 0 ? "" :
                $"定时任务 · {tasks.Length} 项，{tasks.Count(t => t.Status == "active")} 项已启用";
        }
        catch (OperationCanceledException) when (_windowLifetime.IsCancellationRequested) { }
        catch (Exception) { if (read == _scheduleRead) _scheduleSummary.Text = ""; }
    }
}
