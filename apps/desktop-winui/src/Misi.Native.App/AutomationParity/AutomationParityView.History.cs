using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.AutomationParity;
using Misi.Native.Core.Protocol;

namespace Misi.Native.App;

internal sealed partial class AutomationParityView
{
    private const int HistoryPageSize = 20;

    private ScheduleTask? _historyTask;
    private ScheduleDelivery[] _historyRecords = [];
    private string? _historyNextBefore;
    private bool _historyLoaded;
    private bool _historyMissing;
    private string? _historyError;
    private bool _historyUnavailable;
    private bool _historyPruned;
    private bool _historyCursorLost;
    private int _historyRetentionDays;
    private int _historyRetentionRecords;

    private void ClearHistory()
    {
        _historyTask = null;
        _historyRecords = [];
        _historyNextBefore = null;
        _historyLoaded = false;
        _historyMissing = false;
        _historyError = null;
        _historyUnavailable = false;
        _historyPruned = false;
        _historyCursorLost = false;
        _historyRetentionDays = 0;
        _historyRetentionRecords = 0;
    }

    private void CloseHistory()
    {
        if (Busy || Token.IsCancellationRequested) return;
        ClearHistory();
        _mode = ListMode;
        Render();
    }

    private async Task OpenHistoryAsync(ScheduleTask task)
    {
        if (Busy || Token.IsCancellationRequested) return;
        ClearHistory();
        _historyTask = task;
        _mode = HistoryMode;
        Render();
        await RunHistoryLoadAsync(task.Id, null);
    }

    private async Task ReloadHistoryAsync()
    {
        if (Busy || Token.IsCancellationRequested || _historyTask is null) return;
        await RunHistoryLoadAsync(_historyTask.Id, null);
    }

    private async Task LoadMoreHistoryAsync()
    {
        if (Busy || Token.IsCancellationRequested || _historyTask is null || _historyNextBefore is null || _historyCursorLost) return;
        await RunHistoryLoadAsync(_historyTask.Id, _historyNextBefore);
    }

    private async Task RunHistoryLoadAsync(string taskId, string? before)
    {
        await RunAsync(async () =>
        {
            _historyError = null;
            try
            {
                await LoadHistoryPageCoreAsync(taskId, before);
            }
            catch (RemoteError error)
            {
                _historyError = AutomationFormat.DescribeError(error);
            }

            if (_historyMissing)
            {
                _historyMissing = false;
                ClearHistory();
                _mode = ListMode;
                Notice("任务已不存在，可能已被删除", true);
                await ReloadScheduleCoreAsync();
            }

            if (!Token.IsCancellationRequested)
            {
                _historyLoaded = true;
                Render();
            }
        });
    }

    private async Task LoadHistoryPageCoreAsync(string taskId, string? before)
    {
        var outcome = await _client.HistoryAsync(taskId, HistoryPageSize, before, Token);
        Token.ThrowIfCancellationRequested();
        if (outcome.IsTaskNotFound)
        {
            _historyMissing = true;
            return;
        }

        if (outcome.IsCursorNotFound)
        {
            _historyCursorLost = true;
            _historyNextBefore = null;
            return;
        }

        var page = outcome.Page;
        if (page is null)
        {
            _historyError = "历史记录响应缺少数据";
            return;
        }

        if (before is null)
        {
            _historyRecords = page.Records;
        }
        else
        {
            var seen = new HashSet<string>(_historyRecords.Select(record => record.MessageId), StringComparer.Ordinal);
            var combined = new List<ScheduleDelivery>(_historyRecords);
            foreach (var record in page.Records)
            {
                if (seen.Add(record.MessageId)) combined.Add(record);
            }

            _historyRecords = combined.ToArray();
        }

        _historyNextBefore = page.NextBefore;
        _historyUnavailable = page.EarlierRecordsUnavailable;
        _historyPruned = page.EarlierRecordsPruned;
        _historyRetentionDays = page.RetentionDays;
        _historyRetentionRecords = page.RetentionRecords;
    }

    private void RenderHistory()
    {
        var task = _historyTask;
        if (task is null)
        {
            _mode = ListMode;
            Render();
            return;
        }

        var top = new StackPanel { Spacing = 8 };
        var back = ActionButton("返回任务列表", CloseHistory);
        back.HorizontalAlignment = HorizontalAlignment.Left;
        top.Children.Add(back);
        top.Children.Add(Label(task.Title, 20, heading: true));
        top.Children.Add(Label($"{AutomationFormat.StatusLabel(task.Status)} · {AutomationFormat.RuleSummary(task)} · 目标：{AutomationFormat.TargetLabel(task.Target)}", 12, Secondary));
        _content.Children.Add(top);

        if (_historyRetentionDays > 0 || _historyRetentionRecords > 0)
        {
            _content.Children.Add(Label($"历史保留策略：最近 {_historyRetentionDays} 天、最多 {_historyRetentionRecords} 条。", 12, Secondary));
        }

        if (!_historyLoaded)
        {
            _content.Children.Add(Label("正在读取投递历史…", 13, Secondary));
            return;
        }

        if (_historyError is not null)
        {
            var retryPanel = new StackPanel { Spacing = 8 };
            retryPanel.Children.Add(Label(_historyError, 13, Danger));
            var retry = ActionButton(_historyNextBefore is not null ? "重试加载更早记录" : "刷新历史", () =>
            {
                if (_historyNextBefore is not null) _ = LoadMoreHistoryAsync();
                else _ = ReloadHistoryAsync();
            });
            retry.HorizontalAlignment = HorizontalAlignment.Left;
            retryPanel.Children.Add(retry);
            _content.Children.Add(new Border
            {
                Background = Tint, BorderBrush = Stroke, BorderThickness = new(1), CornerRadius = new(10),
                Padding = new(12), Child = retryPanel,
            });
        }

        if (_historyRecords.Length == 0)
        {
            if (_historyError is null)
            {
                _content.Children.Add(EmptyPanel("还没有投递记录", "任务触发或立即运行后，投递记录会显示在这里。"));
            }

            return;
        }

        foreach (var record in _historyRecords)
        {
            _content.Children.Add(DeliveryCard(record));
        }

        if (_historyNextBefore is not null)
        {
            var more = ActionButton("加载更早记录", () => _ = LoadMoreHistoryAsync());
            more.HorizontalAlignment = HorizontalAlignment.Left;
            _content.Children.Add(more);
        }
        else if (_historyCursorLost)
        {
            var panel = new StackPanel { Spacing = 8 };
            panel.Children.Add(Label("更早记录游标已失效；请刷新历史后重试。", 12, Secondary));
            var refresh = ActionButton("刷新历史", () => _ = ReloadHistoryAsync());
            refresh.HorizontalAlignment = HorizontalAlignment.Left;
            panel.Children.Add(refresh);
            _content.Children.Add(panel);
        }
        else if (_historyPruned)
        {
            _content.Children.Add(Label("更早的投递记录已按保留策略清理。", 12, Secondary));
        }
        else if (_historyUnavailable)
        {
            _content.Children.Add(Label("更早的投递记录已不可用。", 12, Secondary));
        }
    }

    private FrameworkElement DeliveryCard(ScheduleDelivery record)
    {
        var panel = new StackPanel { Spacing = 5 };
        var heading = record.DeliveredAt is not null
            ? $"发送于 {AutomationFormat.FormatUtc(record.DeliveredAt)}"
            : $"计划时间 {AutomationFormat.FormatUtc(record.ScheduledAt)}（尚无送达时间）";
        panel.Children.Add(Label(heading, 15, heading: true));
        panel.Children.Add(Label($"目标会话 {AutomationFormat.ShortId(record.TargetSessionId)} · 消息 {AutomationFormat.ShortId(record.MessageId)} · 计划 {AutomationFormat.FormatUtc(record.ScheduledAt)}", 12, Secondary));
        if (!string.IsNullOrEmpty(record.Prompt))
        {
            panel.Children.Add(Label(Preview(record.Prompt, 240), 12));
        }

        return new Border
        {
            Background = Card, BorderBrush = Stroke, BorderThickness = new(1), CornerRadius = new(10),
            Padding = new(16), Child = panel,
        };
    }
}
