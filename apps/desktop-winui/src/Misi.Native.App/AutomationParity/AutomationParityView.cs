using Misi.Native.Core.Experience;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Misi.Native.Core.AutomationParity;
using Misi.Native.Core.Protocol;

namespace Misi.Native.App;

/// <summary>Workspace page for scheduled tasks, team state and the subagent catalog.</summary>
internal sealed partial class AutomationParityView : PreferenceSurface
{
    private const string ScheduleSection = "schedule", TeamSection = "team";
    private const string AllFilter = "all", ActiveFilter = "active", PausedFilter = "paused", EndedFilter = "ended";
    private const string ListMode = "list", EditorMode = "editor", HistoryMode = "history";

    private readonly AutomationParityClient _client;
    private readonly Action _close;
    private readonly string? _activeSessionId;
    private readonly SolidColorBrush _onAccent = new() { Color = Paint(0xffffff) };
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private readonly ScrollViewer _tabsScroll;
    private readonly Grid _toolbar = new() { ColumnSpacing = 8, RowSpacing = 8, Padding = new(28, 8, 28, 8), MinHeight = 52 };
    private readonly StackPanel _content = new() { Spacing = 12 };
    private readonly Button _newButton;
    private readonly Button _scheduleNav;
    private readonly Button _teamNav;
    private readonly FontIcon _scheduleIcon;
    private readonly FontIcon _teamIcon;
    private readonly TextBlock _scheduleNavText;
    private readonly TextBlock _teamNavText;
    private readonly TextBlock _sidebarTitle;

    private string _section = ScheduleSection;
    private string _mode = ListMode;
    private string _filter = AllFilter;
    private ScheduleTask[] _tasks = [];
    private bool _loaded;
    private ScheduleDeliveryLimits? _limits;
    private string? _limitsError;
    private SessionSummaryItem[] _sessions = [];
    private string? _sessionsError;
    private ScheduleTask? _editingTask;
    private EditorForm? _editorForm;

    public AutomationParityView(DshApiClient api, string? activeSessionId, Action close)
        : base(api, 216, "搜索定时任务、团队任务或智能体")
    {
        _activeSessionId = activeSessionId;
        _close = close;
        _client = new AutomationParityClient(api.Rpc);

        Sidebar.Children.Add(_sidebarTitle = CreateSidebarTitle());
        var schedule = CreateNav("定时任务", "\uE823", () => ShowSection(ScheduleSection));
        _scheduleNav = schedule.Button;
        _scheduleIcon = schedule.Icon;
        _scheduleNavText = schedule.Text;
        Sidebar.Children.Add(_scheduleNav);
        var team = CreateNav("智能体与团队", "\uE716", () => ShowSection(TeamSection));
        _teamNav = team.Button;
        _teamIcon = team.Icon;
        _teamNavText = team.Text;
        Sidebar.Children.Add(_teamNav);
        Sidebar.Children.Add(Nav("返回工作区", "\uE72B", _close));
        SizeChanged += (_, _) => _sidebarTitle.Visibility = Compact ? Visibility.Collapsed : Visibility.Visible;

        _toolbar.ColumnDefinitions.Add(new());
        _toolbar.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        _toolbar.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        _toolbar.ColumnDefinitions.Add(new() { Width = new(228) });
        _toolbar.RowDefinitions.Add(new() { Height = GridLength.Auto });
        _toolbar.RowDefinitions.Add(new() { Height = GridLength.Auto });
        _tabsScroll = Horizontal(_tabs);
        _tabsScroll.HorizontalAlignment = HorizontalAlignment.Right;
        var module = new Grid { ColumnSpacing = 12 };
        module.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        module.ColumnDefinitions.Add(new());
        var title = Label("自动化", 18, heading: true);
        module.Children.Add(title);
        Add(module, _tabsScroll, 1);
        module.SizeChanged += (_, e) => title.Visibility = e.NewSize.Width < 468 ? Visibility.Collapsed : Visibility.Visible;
        _toolbar.Children.Add(module);
        var refresh = new Button
        {
            Content = new FontIcon { Glyph = "\uE72C", FontSize = 14, Foreground = Secondary },
            Background = null, BorderThickness = new(0), Width = 32, Padding = new(0),
        };
        AutomationProperties.SetName(refresh, "刷新自动化页面");
        ToolTipService.SetToolTip(refresh, "刷新");
        refresh.Click += async (_, _) =>
        {
            if (_mode != ListMode || Busy) return;
            await RefreshAsync();
        };
        Add(_toolbar, refresh, 1);
        _newButton = new Button
        {
            Content = "新建任务", FontSize = 13, Padding = new(12, 8, 12, 8), CornerRadius = new(16),
            Background = Accent, BorderThickness = new(0), Foreground = _onAccent,
        };
        AutomationProperties.SetName(_newButton, "新建定时任务");
        ToolTipService.SetToolTip(_newButton, "直接调用 Schedule 服务创建定时任务");
        _newButton.Click += (_, _) => OpenEditor(null);
        Add(_toolbar, _newButton, 2);
        Add(_toolbar, Search, 3);
        Search.TextChanged += (_, _) =>
        {
            if (_mode == ListMode) RenderContent();
        };
        Header.Children.Add(_toolbar);

        Body.Spacing = 0;
        _content.Margin = new(0, 8, 0, 0);
        Body.Children.Add(_content);
        Scroller.MaxWidth = 980;
        Scroller.Padding = new Thickness(32);
        Render();
    }

    private TextBlock CreateSidebarTitle()
    {
        var title = Label("自动化", 15, heading: true);
        title.Margin = new(8, 0, 0, 2);
        return title;
    }

    private NavParts CreateNav(string text, string glyph, Action select)
    {
        var icon = new FontIcon { Glyph = glyph, FontSize = 15 };
        var label = Label(text, 13);
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        line.Children.Add(icon);
        line.Children.Add(label);
        var button = new Button
        {
            Content = line, Height = 36, Padding = new(12, 0, 12, 0), CornerRadius = new(18),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
            BorderThickness = new(0),
        };
        button.Click += (_, _) => select();
        AutomationProperties.SetName(button, text);
        ToolTipService.SetToolTip(button, text);
        return new NavParts(button, icon, label);
    }

    private sealed record NavParts(Button Button, FontIcon Icon, TextBlock Text);

    private static ScrollViewer Horizontal(FrameworkElement child) => new()
    {
        Content = child, HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
    };

    private static void SetVisible(UIElement element, bool visible)
        => element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    protected override void ArrangeContent(double width)
    {
        var narrow = width < 856;
        _toolbar.Padding = new(narrow ? 12 : 24, 8, narrow ? 12 : 24, 8);
        _toolbar.ColumnDefinitions[0].Width = narrow ? new(0) : new(1, GridUnitType.Star);
        _toolbar.ColumnDefinitions[3].Width = narrow ? new(1, GridUnitType.Star) : new(228);
        Grid.SetColumnSpan((FrameworkElement)_toolbar.Children[0], narrow ? 4 : 1);
        foreach (FrameworkElement control in _toolbar.Children.Skip(1)) Grid.SetRow(control, narrow ? 1 : 0);
        Scroller.Padding = new(narrow ? 16 : 32);
    }

    protected override async Task LoadAsync()
    {
        try
        {
            _tasks = await _client.CatalogAsync(Token);
            Token.ThrowIfCancellationRequested();
            _loaded = true;
        }
        catch (RemoteError error)
        {
            Notice(AutomationFormat.DescribeError(error), true);
            Render();
            return;
        }

        try
        {
            _limits = await _client.DeliveryLimitsAsync(Token);
            _limitsError = null;
        }
        catch (RemoteError error)
        {
            _limitsError = AutomationFormat.DescribeError(error);
        }

        try
        {
            _sessions = (await Api.ListSessionsAsync(Token)).ToArray();
            _sessionsError = null;
        }
        catch (RemoteError error)
        {
            _sessionsError = AutomationFormat.DescribeError(error);
        }

        Token.ThrowIfCancellationRequested();
        if (_section == TeamSection)
        {
            EnsureTeamSession();
            _projectionLoaded = false;
            await LoadProjectionCoreAsync(_teamSessionId);
        }

        Render();
    }

    private void ShowSection(string section)
    {
        if (Busy || Token.IsCancellationRequested || _section == section) return;
        _section = section;
        _mode = ListMode;
        _editingTask = null;
        _editorForm = null;
        ClearHistory();
        if (section == TeamSection)
        {
            EnsureTeamSession();
            _projectionLoaded = false;
            _projectionError = null;
            Render();
            if (_teamSessionId is not null) _ = LoadTeamProjectionAsync();
            return;
        }

        Render();
    }

    private void Render()
    {
        if (Token.IsCancellationRequested) return;
        StyleNav(_scheduleNav, _scheduleIcon, _scheduleNavText, _section == ScheduleSection);
        StyleNav(_teamNav, _teamIcon, _teamNavText, _section == TeamSection);
        var listVisible = _section == ScheduleSection && _mode == ListMode;
        SetVisible(_newButton, listVisible);
        SetVisible(_tabsScroll, listVisible);
        Search.PlaceholderText = _section == TeamSection
            ? "搜索智能体、团队任务或会话"
            : listVisible ? "搜索定时任务标题、内容或目标" : "当前页面不可搜索";
        Search.IsEnabled = _mode == ListMode;
        RenderContent();
    }

    private void StyleNav(Button button, FontIcon icon, TextBlock text, bool active)
    {
        button.Background = active ? Card : null;
        icon.Foreground = IconTone(icon.Glyph);
        text.Foreground = active ? Primary : Secondary;
    }

    private void RenderContent()
    {
        _content.Children.Clear();
        if (_section == TeamSection)
        {
            RenderTeam();
            return;
        }

        switch (_mode)
        {
            case EditorMode: RenderEditor(); break;
            case HistoryMode: RenderHistory(); break;
            default: RenderScheduleList(); break;
        }
    }

    private void RenderTabs()
    {
        _tabs.Children.Clear();
        _tabs.Background = Muted;
        _tabs.CornerRadius = new(16);
        _tabs.Padding = new(4);
        _tabs.Spacing = 4;
        if (_section != ScheduleSection || _mode != ListMode)
        {
            return;
        }

        var active = _tasks.Count(task => task.Status == "active");
        var paused = _tasks.Count(task => task.Status == "paused");
        var ended = _tasks.Count(task => task.Status == "ended");
        _tabs.Children.Add(Pill($"全部 {_tasks.Length}", _filter == AllFilter, () => SetFilter(AllFilter)));
        _tabs.Children.Add(Pill($"运行中 {active}", _filter == ActiveFilter, () => SetFilter(ActiveFilter)));
        _tabs.Children.Add(Pill($"已暂停 {paused}", _filter == PausedFilter, () => SetFilter(PausedFilter)));
        _tabs.Children.Add(Pill($"已结束 {ended}", _filter == EndedFilter, () => SetFilter(EndedFilter)));
    }

    private Button Pill(string text, bool active, Action select)
    {
        var glyph = _tabs.Children.Count switch { 0 => "\uE8A9", 1 => "\uE73E", 2 => "\uE823", _ => "\uE783" };
        return Segment(text, glyph, active, select);
    }

    private Button ActionButton(string text, Action select, bool primary = false, bool danger = false)
    {
        var button = new Button
        {
            Content = text, FontSize = 12, Padding = new(12, 4, 12, 4), CornerRadius = new(8),
            Background = primary ? Accent : null, Foreground = primary ? _onAccent : danger ? Accent : AccentText,
            BorderBrush = Stroke, BorderThickness = new(1),
        };
        button.Click += (_, _) => select();
        AutomationProperties.SetName(button, text);
        return button;
    }

    private void SetFilter(string filter)
    {
        if (_filter == filter) return;
        _filter = filter;
        Render();
    }

    private void RenderScheduleList()
    {
        RenderTabs();

        if (!_loaded)
        {
            _content.Children.Add(EmptyPanel("尚未读取到定时任务", "无法确认当前任务列表。请点击上方刷新重试。"));
            return;
        }

        var notes = new List<string>();
        if (_limits is not null) notes.Add($"新会话投递最小间隔：{AutomationFormat.DurationLabel(_limits.NewSessionIntervalSeconds)}");
        if (_limitsError is not null) notes.Add($"投递间隔配置暂不可读：{_limitsError}");
        if (_sessionsError is not null) notes.Add($"会话列表读取失败：{_sessionsError}");
        if (notes.Count > 0) _content.Children.Add(Label(string.Join(" · ", notes), 12, Secondary));

        if (_tasks.Length == 0)
        {
            _content.Children.Add(EmptyPanel("还没有定时任务", "设置执行时间后，任务内容会自动发送到指定会话。", "新建定时任务", () => OpenEditor(null)));
            return;
        }

        var search = Search.Text.Trim();
        var matches = _tasks
            .Where(task => MatchesFilter(task) && MatchesTaskSearch(task, search))
            .OrderBy(task => StatusOrder(task.Status))
            .ThenBy(task => task.ScheduledAt, StringComparer.Ordinal)
            .ToArray();
        if (matches.Length == 0)
        {
            _content.Children.Add(EmptyPanel(
                search.Length > 0 ? "没有匹配的定时任务" : "当前筛选没有定时任务",
                search.Length > 0 ? $"没有任务匹配“{search}”。" : "切换上方状态筛选可查看其他任务。",
                "查看全部任务",
                () =>
                {
                    Search.Text = string.Empty;
                    _filter = AllFilter;
                    Render();
                }));
            return;
        }

        var list = new StackPanel { Spacing = 8 };
        foreach (var task in matches) list.Children.Add(TaskCard(task));
        _content.Children.Add(Tray(list));

        var ended = _tasks.Count(task => task.Status == "ended");
        if (ended > 0)
        {
            var footer = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            footer.Children.Add(ActionButton($"清理已结束任务（{ended}）", () => _ = ConfirmDeleteInactiveAsync(), danger: true));
            _content.Children.Add(footer);
        }
    }

    private FrameworkElement TaskCard(ScheduleTask task)
    {
        var card = new StackPanel { Spacing = 8 };
        var top = new Grid { ColumnSpacing = 8 };
        top.ColumnDefinitions.Add(new());
        top.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        Add(top, Label(task.Title, 15, heading: true), 0);
        Add(top, StatusBadge(task.Status), 1);
        card.Children.Add(top);
        card.Children.Add(Label($"{AutomationFormat.RuleSummary(task)} · 计划时间 {AutomationFormat.FormatUtc(task.ScheduledAt)}", 12, Secondary));
        card.Children.Add(Label($"目标：{AutomationFormat.TargetLabel(task.Target)}", 12, Secondary));
        if (task.Prompt.Length > 0) card.Children.Add(Label(Preview(task.Prompt, 240), 13));
        if (task.ExecutionActive) card.Children.Add(Label("正在执行一次投递…", 12, AccentText));
        if (task.LastDelivery?.DeliveredAt is { } delivered)
        {
            card.Children.Add(Label($"最近投递：{AutomationFormat.FormatUtc(delivered)} · 会话 {AutomationFormat.ShortId(task.LastDelivery.TargetSessionId)}", 12, Secondary));
        }

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (task.Status == "active")
        {
            actions.Children.Add(ActionButton("暂停", () => _ = ToggleActiveAsync(task)));
        }
        else if (task.Status == "paused")
        {
            actions.Children.Add(ActionButton("恢复", () => _ = ToggleActiveAsync(task)));
        }

        if (task.Status != "ended")
        {
            actions.Children.Add(ActionButton("立即运行", () => _ = RunTaskAsync(task), primary: true));
        }

        actions.Children.Add(ActionButton(AppStrings.Current[AppStringKeys.NativeEdit], () => _ = EditLatestAsync(task.Id)));
        actions.Children.Add(ActionButton("历史", () => _ = OpenHistoryAsync(task)));
        actions.Children.Add(ActionButton("删除", () => _ = ConfirmDeleteAsync(task), danger: true));
        card.Children.Add(Horizontal(actions));

        return new Border
        {
            Background = Card, BorderBrush = Stroke, BorderThickness = new(1), CornerRadius = new(12),
            Padding = new(16), Child = card,
        };
    }

    private Border StatusBadge(string status)
    {
        var color = status switch
        {
            "active" => Success,
            "paused" => AccentText,
            _ => Secondary,
        };
        return new Border
        {
            Background = Tint, CornerRadius = new(8), Padding = new(8, 2, 8, 2),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = Label(AutomationFormat.StatusLabel(status), 11, color),
        };
    }

    private FrameworkElement EmptyPanel(string title, string detail, string? action = null, Action? select = null)
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(Label(title, 15, heading: true));
        if (detail.Length > 0) panel.Children.Add(Label(detail, 13, Secondary));
        if (action is not null && select is not null)
        {
            var button = ActionButton(action, select, primary: true);
            button.HorizontalAlignment = HorizontalAlignment.Left;
            panel.Children.Add(button);
        }

        return new Border
        {
            Background = Card, BorderBrush = Stroke, BorderThickness = new(1), CornerRadius = new(12),
            Padding = new(18), Child = panel,
        };
    }

    private static string Preview(string text, int max)
    {
        var trimmed = text.Trim();
        return trimmed.Length <= max ? trimmed : trimmed[..max] + "…";
    }

    private static int StatusOrder(string status) => status switch
    {
        "active" => 0,
        "paused" => 1,
        "ended" => 2,
        _ => 3,
    };

    private bool MatchesFilter(ScheduleTask task) => _filter switch
    {
        ActiveFilter => task.Status == "active",
        PausedFilter => task.Status == "paused",
        EndedFilter => task.Status == "ended",
        _ => true,
    };

    private static bool MatchesTaskSearch(ScheduleTask task, string search)
        => search.Length == 0
            || task.Title.Contains(search, StringComparison.OrdinalIgnoreCase)
            || task.Prompt.Contains(search, StringComparison.OrdinalIgnoreCase)
            || task.Id.Contains(search, StringComparison.OrdinalIgnoreCase)
            || AutomationFormat.RuleLabel(task.Kind).Contains(search, StringComparison.OrdinalIgnoreCase)
            || AutomationFormat.TargetLabel(task.Target).Contains(search, StringComparison.OrdinalIgnoreCase);

    private async Task ReloadScheduleCoreAsync()
    {
        try
        {
            _tasks = await _client.CatalogAsync(Token);
            Token.ThrowIfCancellationRequested();
            _loaded = true;
            try
            {
                _limits = await _client.DeliveryLimitsAsync(Token);
                _limitsError = null;
            }
            catch (RemoteError error)
            {
                _limitsError = AutomationFormat.DescribeError(error);
            }
        }
        catch (RemoteError error)
        {
            Notice($"操作已提交，但刷新任务列表失败：{AutomationFormat.DescribeError(error)}", true);
        }
    }

    private async Task ToggleActiveAsync(ScheduleTask task)
    {
        if (Busy || Token.IsCancellationRequested) return;
        var resuming = task.Status == "paused";
        await RunAsync(async () =>
        {
            try
            {
                var outcome = await _client.SetActiveAsync(task.Id, resuming, task.UpdatedAt, Token);
                Token.ThrowIfCancellationRequested();
                if (outcome.IsConflict) Notice("任务已被其他窗口或设备修改，列表已刷新，请重试", true);
                else if (outcome.IsNotFound || outcome.IsDeleted) Notice("任务已不存在，可能已被删除", true);
                else if (outcome.HasTask) Notice(resuming ? "已恢复定时任务" : "已暂停定时任务");
                else Notice("操作结果无法确认，请刷新后重试", true);
            }
            catch (RemoteError error)
            {
                Notice(AutomationFormat.DescribeError(error), true);
            }

            await ReloadScheduleCoreAsync();
            if (!Token.IsCancellationRequested) Render();
        });
    }

    private async Task RunTaskAsync(ScheduleTask task)
    {
        if (Busy || Token.IsCancellationRequested) return;
        await RunAsync(async () =>
        {
            try
            {
                var outcome = await _client.RunAsync(task.Id, Token);
                Token.ThrowIfCancellationRequested();
                if (outcome.Kind == ScheduleLookupKind.ExecutionPending) Notice("该任务已有一次运行正在执行，请稍后重试");
                else if (outcome.Kind == ScheduleLookupKind.NotFound) Notice("任务已不存在，可能已被删除", true);
                else Notice("已触发立即运行，稍后可在历史中查看投递记录");
            }
            catch (RemoteError error)
            {
                Notice(AutomationFormat.DescribeError(error), true);
            }

            await ReloadScheduleCoreAsync();
            if (!Token.IsCancellationRequested) Render();
        });
    }

    private async Task ConfirmDeleteAsync(ScheduleTask task)
    {
        if (Busy || Token.IsCancellationRequested) return;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = "删除定时任务",
            Content = $"确定删除“{task.Title}”吗？删除后该任务不再触发，此任务名下的投递历史也将不再可查。",
            PrimaryButtonText = "确认删除", CloseButtonText = "取消",
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || Token.IsCancellationRequested || Busy) return;
        await RunAsync(async () =>
        {
            try
            {
                var outcome = await _client.DeleteAsync(task.Id, task.UpdatedAt, Token);
                Token.ThrowIfCancellationRequested();
                if (outcome.IsConflict) Notice("任务已被其他窗口或设备修改，列表已刷新，请重试", true);
                else if (outcome.IsNotFound) Notice("任务已不存在，可能已被删除", true);
                else if (outcome.IsDeleted) Notice($"已删除定时任务“{task.Title}”");
                else if (outcome.HasTask) Notice("任务未被删除，后端返回了更新后的任务", true);
                else Notice("删除结果无法确认，请刷新后重试", true);
            }
            catch (RemoteError error)
            {
                Notice(AutomationFormat.DescribeError(error), true);
            }

            await ReloadScheduleCoreAsync();
            if (!Token.IsCancellationRequested) Render();
        });
    }

    private async Task ConfirmDeleteInactiveAsync()
    {
        if (Busy || Token.IsCancellationRequested) return;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = "清理已结束任务",
            Content = "将删除所有已结束（不再触发）的定时任务。运行中和已暂停的任务不受影响。",
            PrimaryButtonText = "清理", CloseButtonText = "取消",
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || Token.IsCancellationRequested || Busy) return;
        await RunAsync(async () =>
        {
            try
            {
                var outcome = await _client.DeleteInactiveAsync(Token);
                Token.ThrowIfCancellationRequested();
                Notice(outcome.Deleted == 0 ? "没有可清理的已结束任务" : $"已清理 {outcome.Deleted} 个已结束任务");
            }
            catch (RemoteError error)
            {
                Notice(AutomationFormat.DescribeError(error), true);
            }

            await ReloadScheduleCoreAsync();
            if (!Token.IsCancellationRequested) Render();
        });
    }
}
