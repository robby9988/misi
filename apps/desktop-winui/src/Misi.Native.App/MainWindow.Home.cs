using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.AutomationParity;
using Windows.Storage;

namespace Misi.Native.App;

public sealed partial class MainWindow
{
    private readonly StackPanel _homeActions = new() { Spacing = 8 };
    private readonly TextBlock _pendingSummary = new() { Text = "暂无待确认操作" };
    private readonly TextBlock _scheduleSummary = new() { Text = "正在连接…" };
    private readonly TextBlock _recentSummary = new() { Text = "添加本机文件" };
    private readonly List<string> _recentFiles = [];
    private int _scheduleRead;

    private StackPanel BuildHomeActions()
    {
        Button Tile(string glyph, string title, TextBlock detail)
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new());
            row.Children.Add(new Border
            {
                Background = _canvasBrush, Width = 36, Height = 36, CornerRadius = new(12),
                Child = new FontIcon { Glyph = glyph, Foreground = ShellTone(glyph), FontSize = 16 }
            });
            var copy = new StackPanel { Spacing = 4 };
            copy.Children.Add(new TextBlock { Text = title, Foreground = _inkBrush, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            detail.FontSize = 12;
            detail.Foreground = _secondaryBrush;
            detail.TextTrimming = TextTrimming.CharacterEllipsis;
            copy.Children.Add(detail);
            Grid.SetColumn(copy, 1);
            row.Children.Add(copy);
            var tile = new Button
            {
                Background = _cardBrush, BorderBrush = _lineBrush, CornerRadius = new(12),
                Content = row, Padding = new(16, 12, 16, 12), HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            LabelShellControl(tile, title);
            _homeActions.Children.Add(tile);
            return tile;
        }
        var recent = Tile("\uE8E5", "最近文件", _recentSummary);
        recent.Click += (_, _) =>
        {
            if (_recentFiles.Count == 0) { _ = PickAttachmentsAsync(false); return; }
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
        Tile("\uEA18", "待我确认", _pendingSummary).Click += (_, _) => NavigateRail("待我确认");
        Tile("\uE823", "定时任务", _scheduleSummary).Click += (_, _) => NavigateRail("定时任务");
        _homeActions.SizeChanged += (_, e) =>
        {
            var width = e.NewSize.Width;
            foreach (var child in _homeActions.Children.OfType<Button>())
                child.Width = width < 630 ? Math.Max(0, width - 16) : Math.Floor((width - 32) / 3);
        };
        _homeActions.Background = _canvasBrush;
        _homeActions.CornerRadius = new(20);
        _homeActions.Padding = new(8);
        return _homeActions;
    }

    private void RememberFile(string path)
    {
        _recentFiles.RemoveAll(item => string.Equals(item, path, StringComparison.OrdinalIgnoreCase));
        _recentFiles.Insert(0, path);
        if (_recentFiles.Count > 6) _recentFiles.RemoveAt(6);
        _recentSummary.Text = Path.GetFileName(path);
    }

    private async Task RefreshScheduleSummaryAsync()
    {
        if (_rpc == null || !_ready) return;
        var read = ++_scheduleRead;
        try
        {
            var tasks = await new AutomationParityClient(_rpc).CatalogAsync(_windowLifetime.Token);
            if (read != _scheduleRead) return;
            _scheduleSummary.Text = tasks.Length == 0 ? "创建自动化" :
                $"{tasks.Count(t => t.Status == "active")} 已启用 · {tasks.Count(t => t.Status == "paused")} 已暂停";
        }
        catch (OperationCanceledException) when (_windowLifetime.IsCancellationRequested) { }
        catch (Exception) { if (read == _scheduleRead) _scheduleSummary.Text = "打开查看状态"; }
    }
}
