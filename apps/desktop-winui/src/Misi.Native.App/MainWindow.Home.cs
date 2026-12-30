using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.AutomationParity;
using Windows.Storage;

namespace Misi.Native.App;

public sealed partial class MainWindow
{
    private readonly StackPanel _homeActions = new()
    {
        Orientation = Orientation.Vertical,
        HorizontalAlignment = HorizontalAlignment.Stretch,
    };
    private readonly TextBlock _pendingSummary = new();
    private readonly TextBlock _scheduleSummary = new();
    private readonly TextBlock _recentSummary = new() { MaxWidth = 260, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly List<string> _recentFiles = [];
    private int _scheduleRead;

    private StackPanel BuildHomeActions()
    {
        var shortcuts = new Grid { ColumnSpacing = 12, RowSpacing = 12, HorizontalAlignment = HorizontalAlignment.Stretch };
        var cards = new List<(Button Button, Grid Layout, StackPanel Copy)>();
        void Shortcut(string glyph, string title, string detail, Action action)
        {
            var button = NativeStyles.ApplyCardButton(ShellButton(glyph, title, action));
            button.Width = double.NaN;
            button.Height = double.NaN;
            button.MinHeight = 68;
            button.CornerRadius = new CornerRadius(12);
            button.Padding = new Thickness(14, 12, 14, 12);
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var tile = NativeMotion.CreateDuotoneIconTile(glyph, ShellTone(glyph), ShellToneTint(glyph), null, 34, 17, 10);
            tile.HorizontalAlignment = HorizontalAlignment.Left;
            row.Children.Add(tile);
            var copy = new StackPanel { Spacing = 2 };
            copy.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = _inkBrush, TextWrapping = TextWrapping.Wrap });
            copy.Children.Add(new TextBlock { Text = detail, FontSize = 13, Foreground = _mutedBrush, TextWrapping = TextWrapping.Wrap });
            cards.Add((button, row, copy));
            row.Children.Add(copy);
            button.Content = row;
            shortcuts.Children.Add(button);
        }
        void DraftWithAttachments(string text)
        {
            if (_sending) return;
            if (!_promptInput.Text.EndsWith(text, StringComparison.Ordinal)) InsertSuggestion(text);
            if (_attachments.Count == 0) _attachButton.Flyout.ShowAt(_attachButton);
        }

        Shortcut("\uE8B7", "整理文件夹", "预览移动方案", () => DraftWithAttachments("请只整理我附加的文件夹。如果没有附加文件夹，请先询问我。\n列出文件原路径和建议的新路径，供我勾选。确认后只移动勾选的文件，跳过冲突，不删除文件。"));
        Shortcut("\uE80A", "汇总文档", "生成明细表和图表", () => DraftWithAttachments("请把文档和表格汇总成可搜索、排序的明细表，用图表展示关键数据，注明来源和单位。"));
        Shortcut("\uE721", "查资料", "附上信息来源", () => InsertSuggestion("请查找以下资料并注明来源："));
        Shortcut("\uE7F4", "电脑协助", "查看协助选项", () => NavigateRail("电脑协助"));

        void ArrangeShortcuts(double width)
        {
            var effective = width > 0 ? width : 780;
            int columns = effective >= 700 ? 4 : effective >= 380 ? 2 : 1;
            if (columns == shortcuts.ColumnDefinitions.Count) return;
            shortcuts.ColumnDefinitions.Clear();
            shortcuts.RowDefinitions.Clear();
            for (int i = 0; i < columns; i++) shortcuts.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i = 0; i < cards.Count; i++)
            {
                if (i % columns == 0) shortcuts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var (button, layout, copy) = cards[i];
                bool wide = columns == 4;
                layout.RowSpacing = wide ? 10 : 0;
                Grid.SetColumn(copy, wide ? 0 : 1);
                Grid.SetColumnSpan(copy, wide ? 2 : 1);
                Grid.SetRow(copy, wide ? 1 : 0);
                Grid.SetColumn(button, i % columns);
                Grid.SetRow(button, i / columns);
            }
        }
        ArrangeShortcuts(_composerViewport.ActualWidth);
        shortcuts.SizeChanged += (_, e) => ArrangeShortcuts(e.NewSize.Width);

        _homeActions.Spacing = 8;
        _homeActions.Children.Add(shortcuts);

        Button Summary(string glyph, string title, TextBlock detail)
        {
            var button = NativeStyles.ApplyCardButton(ShellButton(glyph, title));
            button.Width = double.NaN;
            button.Height = 36;
            button.CornerRadius = new CornerRadius(12);
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            button.Padding = new Thickness(12, 0, 12, 0);
            detail.FontSize = 12;
            detail.Foreground = _secondaryBrush;
            detail.VerticalAlignment = VerticalAlignment.Center;
            button.Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { new FontIcon { Glyph = glyph, FontSize = 13, Foreground = ShellTone(glyph) }, detail },
            };
            button.Visibility = Visibility.Collapsed;
            detail.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
            {
                bool visible = detail == _pendingSummary ? _approvals.Count > 0 : detail.Text.Length > 0;
                button.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            });
            _homeActions.Children.Add(button);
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
