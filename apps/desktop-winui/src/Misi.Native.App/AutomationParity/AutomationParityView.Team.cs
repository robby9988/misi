using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.AutomationParity;
using Misi.Native.Core.Protocol;

namespace Misi.Native.App;

internal sealed partial class AutomationParityView
{
    private string? _teamSessionId;
    private SessionProjectionSnapshot? _projection;
    private bool _projectionLoaded;
    private string? _projectionError;

    private void EnsureTeamSession()
    {
        if (_teamSessionId is not null && _sessions.Any(session => session.SessionId == _teamSessionId)) return;
        _teamSessionId = _activeSessionId is not null && _sessions.Any(session => session.SessionId == _activeSessionId)
            ? _activeSessionId
            : _sessions.Length > 0 ? _sessions[0].SessionId : null;
        _projection = null;
        _projectionLoaded = false;
        _projectionError = null;
    }

    private async Task LoadProjectionCoreAsync(string? sessionId)
    {
        if (sessionId is null)
        {
            _projection = null;
            _projectionLoaded = true;
            _projectionError = null;
            return;
        }

        try
        {
            var snapshot = await _client.GetProjectionsAsync(sessionId, Token);
            if (_teamSessionId != sessionId) return;
            _projection = snapshot;
            _projectionLoaded = true;
            _projectionError = null;
        }
        catch (RemoteError error)
        {
            if (_teamSessionId != sessionId) return;
            _projection = null;
            _projectionLoaded = true;
            _projectionError = AutomationFormat.DescribeError(error);
        }
    }

    private async Task LoadTeamProjectionAsync()
    {
        var sessionId = _teamSessionId;
        if (sessionId is null || Busy || Token.IsCancellationRequested) return;
        await RunAsync(async () =>
        {
            await LoadProjectionCoreAsync(sessionId);
            if (!Token.IsCancellationRequested && _teamSessionId == sessionId) Render();
        });
    }

    private void SelectTeamSession(int index)
    {
        if (index < 0 || index >= _sessions.Length) return;
        var sessionId = _sessions[index].SessionId;
        if (sessionId == _teamSessionId && _projectionLoaded) return;
        _teamSessionId = sessionId;
        _projection = null;
        _projectionLoaded = false;
        _projectionError = null;
        _ = LoadTeamProjectionAsync();
    }

    private async Task ToggleTeamAsync(bool enabled)
    {
        var sessionId = _teamSessionId;
        if (sessionId is null || Token.IsCancellationRequested) return;
        if (Busy)
        {
            Render();
            return;
        }

        await RunAsync(async () =>
        {
            try
            {
                await _client.SetTeamEnabledAsync(sessionId, enabled, Token);
                Token.ThrowIfCancellationRequested();
                await LoadProjectionCoreAsync(sessionId);
                if (_teamSessionId == sessionId) Notice(enabled ? "已开启团队模式" : "已关闭团队模式");
            }
            catch (RemoteError error)
            {
                if (!Token.IsCancellationRequested) Notice(AutomationFormat.DescribeError(error), true);
                await LoadProjectionCoreAsync(sessionId);
            }

            if (!Token.IsCancellationRequested && _teamSessionId == sessionId) Render();
        });
    }

    private void RenderTeam()
    {
        if (_sessions.Length == 0)
        {
            _content.Children.Add(EmptyPanel("没有可查看的会话", _sessionsError ?? "请先回到工作区创建会话。", "刷新", () => _ = RefreshAsync()));
            AddTeamLimitation();
            return;
        }

        var picker = new ComboBox { Header = "团队所在会话", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var session in _sessions)
        {
            var label = session.Title.Length > 0 ? session.Title : AutomationFormat.ShortId(session.SessionId);
            picker.Items.Add($"{label} · {AutomationFormat.ShortId(session.SessionId)}");
        }

        var selectedIndex = Array.FindIndex(_sessions, session => session.SessionId == _teamSessionId);
        picker.SelectedIndex = selectedIndex >= 0 ? selectedIndex : 0;
        picker.SelectionChanged += (_, _) =>
        {
            if (!Busy && picker.SelectedIndex >= 0) SelectTeamSession(picker.SelectedIndex);
        };
        var controls = new Grid
        {
            Background = Card, BorderBrush = Stroke, BorderThickness = new(1),
            CornerRadius = new(14), Padding = new(16), ColumnSpacing = 16,
        };
        controls.ColumnDefinitions.Add(new());
        controls.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        controls.RowDefinitions.Add(new() { Height = GridLength.Auto });
        controls.RowDefinitions.Add(new() { Height = GridLength.Auto });
        controls.Children.Add(picker);
        _content.Children.Add(controls);
        if (_sessionsError is not null) _content.Children.Add(Label($"会话列表读取失败：{_sessionsError}", 12, Secondary));

        var team = _projection?.Team;
        var toggle = new ToggleSwitch
        {
            Header = "团队模式", OnContent = "已开启", OffContent = "未开启",
            IsOn = team?.Enabled ?? false,
            IsEnabled = _projectionLoaded && _projectionError is null && _projection is not null,
        };
        AutomationProperties.SetName(toggle, "团队模式");
        toggle.Toggled += (_, _) =>
        {
            if (toggle.IsEnabled && !Busy) _ = ToggleTeamAsync(toggle.IsOn);
        };
        Add(controls, toggle, 1);
        controls.SizeChanged += (_, e) =>
        {
            bool narrow = e.NewSize.Width < 480;
            controls.RowSpacing = narrow ? 12 : 0;
            Grid.SetColumnSpan(picker, narrow ? 2 : 1);
            Grid.SetColumn(toggle, narrow ? 0 : 1);
            Grid.SetRow(toggle, narrow ? 1 : 0);
        };

        if (!_projectionLoaded)
        {
            _content.Children.Add(Label("正在读取团队状态…", 13, Secondary));
            AddTeamLimitation();
            return;
        }

        if (_projectionError is not null)
        {
            _content.Children.Add(EmptyPanel("无法读取团队状态", _projectionError, "重试", () => _ = LoadTeamProjectionAsync()));
            AddTeamLimitation();
            return;
        }

        if (_projection is null)
        {
            _content.Children.Add(Label("暂时无法切换团队模式。请选择主会话或稍后刷新。", 13, Secondary));
            AddTeamLimitation();
            return;
        }

        if (_projection.Kind == "migration-required")
        {
            _content.Children.Add(Label("完成会话迁移后才能查看完整的团队状态。", 12, AccentText));
        }

        var search = Search.Text.Trim();
        if (team is null)
        {
            _content.Children.Add(Label("暂无团队状态。请在主会话中开启团队模式后刷新。", 13, Secondary));
        }
        else
        {
            if (team.Failure is not null)
            {
                _content.Children.Add(new Border
                {
                    Background = Tint, BorderBrush = Stroke, BorderThickness = new(1), CornerRadius = new(12), Padding = new(12),
                    Child = Label($"团队状态报告异常：{team.Failure}", 12, AccentText),
                });
            }

            if (!team.Enabled)
            {
                _content.Children.Add(Label("团队模式未开启。开启后可让根智能体组织团队成员处理任务。", 13, Secondary));
            }

            var tasks = team.Tasks
                .Where(task => task.Status != "deleted" && MatchesTeamTaskSearch(task, search))
                .OrderBy(task => TeamStatusOrder(task.Status))
                .ThenBy(task => task.Id, StringComparer.Ordinal)
                .ToArray();
            _content.Children.Add(Label("团队任务", 15, heading: true));
            if (tasks.Length == 0)
            {
                _content.Children.Add(Label(search.Length > 0 ? "没有匹配的团队任务。" : "没有团队任务。", 13, Secondary));
            }
            else
            {
                var cards = new StackPanel { Spacing = 8 };
                foreach (var task in tasks) cards.Children.Add(TeamTaskCard(task));
                _content.Children.Add(cards);
            }
        }

        var subagents = _projection.Subagents
            .Where(item => MatchesSubagentSearch(item, search))
            .OrderByDescending(item => item.CreatedAt)
            .ThenBy(item => item.Id, StringComparer.Ordinal)
            .ToArray();
        _content.Children.Add(Label("子智能体", 15, heading: true));
        _content.Children.Add(Label("只读 · 暂无运行状态", 12, Secondary));
        if (subagents.Length == 0)
        {
            _content.Children.Add(Label(search.Length > 0 ? "没有匹配的子智能体。" : "没有子智能体目录记录。", 13, Secondary));
        }
        else
        {
            var cards = new StackPanel { Spacing = 8 };
            foreach (var item in subagents) cards.Children.Add(SubagentCard(item));
            _content.Children.Add(cards);
        }

        AddTeamLimitation();
    }

    private void AddTeamLimitation()
    {
        _content.Children.Add(Label("此页可以切换团队模式，团队任务与子智能体仅供查看。", 13, MutedText));
    }

    private FrameworkElement TeamTaskCard(TeamTaskItem task)
    {
        var panel = new StackPanel { Spacing = 4 };
        var top = new Grid { ColumnSpacing = 8 };
        top.ColumnDefinitions.Add(new());
        top.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        Add(top, Label(task.Subject.Length > 0 ? task.Subject : "团队任务", 14, heading: true), 0);
        Add(top, new Border
        {
            Background = Tint, CornerRadius = new(8), Padding = new(8, 2, 8, 2),
            Child = Label(
                AutomationFormat.TeamTaskStatusLabel(task.Status), 11,
                task.Status == "in_progress" ? AccentText : task.Status == "completed" ? Success : Secondary),
        }, 1);
        panel.Children.Add(top);

        var owner = task.OwnerName ?? task.OwnerId;
        var meta = $"版本 {task.Revision}";
        if (!string.IsNullOrEmpty(owner)) meta += $" · 负责人 {owner}";
        if (task.Status == "pending") meta += task.Ready ? " · 就绪" : " · 等待前置任务";
        ToolTipService.SetToolTip(top, task.Id);
        panel.Children.Add(Label(meta, 12, Secondary));
        if (task.Description.Length > 0) panel.Children.Add(Label(Preview(task.Description, 260), 12));
        if (task.BlockedBy.Length > 0)
        {
            panel.Children.Add(Label($"前置任务：{string.Join("、", task.BlockedBy.Select(id => AutomationFormat.ShortId(id)).ToArray())}", 12, Secondary));
        }

        if (task.WriteScopes.Length > 0)
        {
            panel.Children.Add(Label($"写范围：{string.Join("、", task.WriteScopes)}", 12, Secondary));
        }

        if (task.WriteScopeWarnings.Length > 0)
        {
            panel.Children.Add(Label($"写范围警告：{string.Join("；", task.WriteScopeWarnings)}", 12, AccentText));
        }

        return new Border
        {
            Background = Card, BorderBrush = Stroke, BorderThickness = new(1), CornerRadius = new(12),
            Padding = new(12), Child = panel,
        };
    }

    private FrameworkElement SubagentCard(SubagentItem item)
    {
        var panel = new StackPanel { Spacing = 4 };
        var title = !string.IsNullOrEmpty(item.Label) ? item.Label
            : !string.IsNullOrEmpty(item.Name) ? item.Name
            : "子智能体";
        var top = new Grid { ColumnSpacing = 8 };
        top.ColumnDefinitions.Add(new());
        top.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        Add(top, Label(title, 14, heading: true), 0);
        Add(top, new Border
        {
            Background = Tint, CornerRadius = new(8), Padding = new(8, 2, 8, 2),
            Child = Label(AutomationFormat.SubagentModeLabel(item.Mode), 11, AccentText),
        }, 1);
        panel.Children.Add(top);

        ToolTipService.SetToolTip(top, item.Id);
        var meta = "子智能体";
        if (!string.IsNullOrEmpty(item.Label) && !string.IsNullOrEmpty(item.Name) && item.Label != item.Name)
        {
            meta += $" · 名称 {item.Name}";
        }

        meta += item.CreatedAt > 0 ? $" · 创建 {AutomationFormat.FormatUnixMs(item.CreatedAt)}" : " · 创建时间未知";
        panel.Children.Add(Label(meta, 12, Secondary));
        return new Border
        {
            Background = Card, BorderBrush = Stroke, BorderThickness = new(1), CornerRadius = new(12),
            Padding = new(12), Child = panel,
        };
    }

    private static int TeamStatusOrder(string status) => status switch
    {
        "in_progress" => 0,
        "pending" => 1,
        "completed" => 2,
        _ => 3,
    };

    private static bool MatchesTeamTaskSearch(TeamTaskItem task, string search)
        => search.Length == 0
            || task.Subject.Contains(search, StringComparison.OrdinalIgnoreCase)
            || task.Description.Contains(search, StringComparison.OrdinalIgnoreCase)
            || task.Id.Contains(search, StringComparison.OrdinalIgnoreCase)
            || (task.OwnerName?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)
            || (task.OwnerId?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false);

    private static bool MatchesSubagentSearch(SubagentItem item, string search)
        => search.Length == 0
            || item.Id.Contains(search, StringComparison.OrdinalIgnoreCase)
            || (item.Label?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)
            || (item.Name?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)
            || AutomationFormat.SubagentModeLabel(item.Mode).Contains(search, StringComparison.OrdinalIgnoreCase);
}
