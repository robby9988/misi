using Misi.Native.Core.Experience;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.AutomationParity;
using Misi.Native.Core.Protocol;

namespace Misi.Native.App;

internal sealed partial class AutomationParityView
{
    private sealed record EditorForm(FrameworkElement View, FrameworkElement Actions, Func<ScheduleDraft> Collect, Action<string> ShowError);

    private async Task EditLatestAsync(string id)
    {
        ScheduleTask? latest = null;
        await RunAsync(async () =>
        {
            var result = await _client.ViewAsync(id, Token);
            if (result.Task?.Id == id) latest = result.Task;
            else Notice(AppStrings.Current[AppStringKeys.NativeTaskUnavailableRefreshTheList], true);
        });
        if (latest != null) OpenEditor(latest);
    }

    private void OpenEditor(ScheduleTask? task)
    {
        if (Busy || Token.IsCancellationRequested) return;
        _editingTask = task;
        var draft = task is null ? new ScheduleDraft() : ScheduleDraftBuilder.FromTask(task);
        _editorForm = BuildEditorForm(draft);
        _mode = EditorMode;
        Render();
    }

    private void CancelEditor()
    {
        if (Busy || Token.IsCancellationRequested) return;
        _mode = ListMode;
        _editingTask = null;
        _editorForm = null;
        Render();
    }

    private void RenderEditor()
    {
        if (_editorForm is not null)
        {
            _content.Children.Add(_editorForm.View);
            return;
        }

        _content.Children.Add(EmptyPanel("编辑器状态已失效", "请返回任务列表后重试。", "返回任务列表", () =>
        {
            _mode = ListMode;
            Render();
        }));
    }

    private EditorForm BuildEditorForm(ScheduleDraft draft)
    {
        var ruleKinds = new List<ScheduleRuleKind>
        {
            ScheduleRuleKind.After, ScheduleRuleKind.Every, ScheduleRuleKind.At, ScheduleRuleKind.Daily,
            ScheduleRuleKind.Weekly, ScheduleRuleKind.Cron, ScheduleRuleKind.Rrule,
        };

        TextBox Input(string header, string value, string placeholder)
        {
            var box = new TextBox
            {
                Header = header, Text = value, PlaceholderText = placeholder, FontSize = 13,
                CornerRadius = new(8), MinWidth = 0, TextWrapping = TextWrapping.Wrap,
            };
            AutomationProperties.SetName(box, header);
            return box;
        }

        var title = Input("标题", draft.Title, "最多 120 个字符");
        var prompt = new TextBox
        {
            Header = "任务内容", Text = draft.Prompt, PlaceholderText = "到点后发送给目标会话的任务内容",
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 88, FontSize = 13,
            CornerRadius = new(8), MinWidth = 0,
        };
        AutomationProperties.SetName(prompt, "任务内容");

        var rule = new ComboBox { Header = "计时规则", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var kind in ruleKinds)
        {
            rule.Items.Add(AutomationFormat.RuleLabel(RuleWire(kind)));
        }

        if (draft.Kind == ScheduleRuleKind.Unknown)
        {
            ruleKinds.Add(ScheduleRuleKind.Unknown);
            rule.Items.Add("未知规则（不可编辑）");
        }

        var ruleIndex = ruleKinds.IndexOf(draft.Kind);
        rule.SelectedIndex = ruleIndex >= 0 ? ruleIndex : 0;

        TextBox DurationInput(string label, string value, string placeholder)
        {
            var box = Input(label, value, placeholder);
            void UpdateHeader()
            {
                box.Header = long.TryParse(box.Text, out var seconds) && seconds >= 60
                    ? $"{label} · {AutomationFormat.DurationLabel(seconds)}"
                    : label;
            }
            box.TextChanged += (_, _) => UpdateHeader();
            UpdateHeader();
            return box;
        }

        var after = DurationInput("延后执行（秒）", draft.AfterSeconds, "例如 60 表示一分钟后执行");
        var every = DurationInput("重复间隔（秒，至少 60）", draft.EverySeconds, "例如 3600 表示每小时执行一次");
        var at = Input("绝对时间（UTC，RFC 3339）", draft.AtUtc, "例如 2026-12-31T09:00:00Z，必须晚于当前时间");
        var time = new TextBox
        {
            Text = draft.LocalTime,
            PlaceholderText = "09:00",
            FontSize = 24,
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(time, "执行时间，24 小时制，例如 09:00 或 09:00:00");
        ToolTipService.SetToolTip(time, "24 小时制，例如 09:00 或 09:00:00");

        var clockControls = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        var hours = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var minutes = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        clockControls.Children.Add(hours);
        clockControls.Children.Add(minutes);
        void StepButton(StackPanel group, string label, Action step)
        {
            var button = ActionButton(label, step);
            button.MinHeight = 34;
            button.Padding = new(6, 4, 6, 4);
            button.MinWidth = 58;
            group.Children.Add(button);
        }
        StepButton(hours, "−1 小时", () => time.Text = ClockTimeStepper.StepHours(time.Text, -1));
        StepButton(hours, "+1 小时", () => time.Text = ClockTimeStepper.StepHours(time.Text, 1));
        StepButton(minutes, "−5 分钟", () => time.Text = ClockTimeStepper.StepMinutes(time.Text, -5));
        StepButton(minutes, "+5 分钟", () => time.Text = ClockTimeStepper.StepMinutes(time.Text, 5));

        var clockGrid = new Grid { ColumnSpacing = 12 };
        clockGrid.ColumnDefinitions.Add(new());
        clockGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        clockGrid.Children.Add(time);
        Add(clockGrid, clockControls, 1);
        clockGrid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        clockGrid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        clockGrid.RowSpacing = 6;
        clockGrid.SizeChanged += (_, e) =>
        {
            bool stacked = e.NewSize.Width < 420;
            clockControls.Orientation = e.NewSize.Width < 268 ? Orientation.Vertical : Orientation.Horizontal;
            Grid.SetColumnSpan(time, stacked ? 2 : 1);
            Grid.SetRow(clockControls, stacked ? 1 : 0);
            Grid.SetColumn(clockControls, stacked ? 0 : 1);
            Grid.SetColumnSpan(clockControls, stacked ? 2 : 1);
        };
        var clockCard = new Border
        {
            Background = Muted,
            BorderBrush = Stroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 10, 14, 10),
            Child = clockGrid,
        };
        var weekdays = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var days = new List<Microsoft.UI.Xaml.Controls.Primitives.ToggleButton>();
        var selectedDays = draft.Weekdays.Split(',', StringSplitOptions.TrimEntries);
        foreach (var day in "一二三四五六日")
        {
            var toggle = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton
            {
                Content = day.ToString(), IsChecked = selectedDays.Contains((days.Count + 1).ToString()),
                CornerRadius = new(8), MinWidth = 28, Padding = new(6, 5, 6, 5)
            };
            AutomationProperties.SetName(toggle, $"周{day}");
            weekdays.Children.Add(toggle);
            days.Add(toggle);
        }
        var dayPicker = Horizontal(weekdays);
        var timeZone = Input("时区（例如新加坡 Asia/Singapore）", draft.TimeZone, "例如 UTC 或上海的 Asia/Shanghai");
        var cron = Input("Cron 表达式", draft.CronExpression, "例如 0 9 * * *");
        var rrule = Input("重复规则", draft.Rrule, "RRULE 文本，例如 FREQ=DAILY");

        var targetKinds = new[] { "new_once", "new", "session" };
        var target = new ComboBox { Header = "将任务发到哪个会话？", HorizontalAlignment = HorizontalAlignment.Stretch };
        target.Items.Add("首次新建会话，之后复用");
        target.Items.Add("每次执行都新建会话");
        target.Items.Add("使用已有会话");
        var targetIndex = Array.IndexOf(targetKinds, draft.TargetKind);
        target.SelectedIndex = targetIndex >= 0 ? targetIndex : 0;

        var sessionIds = new List<string>();
        var sessionBox = new ComboBox { Header = "已有会话", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var session in _sessions)
        {
            sessionIds.Add(session.SessionId);
            var label = session.Title.Length > 0 ? session.Title : AutomationFormat.ShortId(session.SessionId);
            sessionBox.Items.Add($"{label} · {AutomationFormat.ShortId(session.SessionId)}");
        }

        if (!string.IsNullOrEmpty(draft.TargetSessionId) && !sessionIds.Contains(draft.TargetSessionId))
        {
            sessionIds.Add(draft.TargetSessionId);
            sessionBox.Items.Add($"当前目标会话 · {AutomationFormat.ShortId(draft.TargetSessionId)}");
        }

        sessionBox.SelectedIndex = sessionIds.IndexOf(draft.TargetSessionId);
        if (_sessionsError is not null)
        {
            sessionBox.Header = $"已有会话（列表读取失败：{_sessionsError}）";
        }

        var sessionHint = Label("当前没有可选会话；可先返回工作区创建会话，或选择“首次新建会话”/“每次新建会话”。", 12, Secondary);
        var cwd = Input("新建会话目录（可选）", draft.CreateCwd, "留空使用默认工作目录");
        var preset = Input("智能体预设（可选）", draft.CreateAgentPreset, "填写负责执行任务的智能体预设名称，留空使用默认设置");

        var error = new TextBlock
        {
            FontSize = 12, Foreground = Danger, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed,
        };

        void UpdateVisibility()
        {
            var kind = ruleKinds[rule.SelectedIndex < 0 ? 0 : rule.SelectedIndex];
            SetVisible(after, kind == ScheduleRuleKind.After);
            SetVisible(every, kind == ScheduleRuleKind.Every);
            SetVisible(at, kind == ScheduleRuleKind.At);
            SetVisible(clockCard, kind is ScheduleRuleKind.Daily or ScheduleRuleKind.Weekly);
            SetVisible(dayPicker, kind == ScheduleRuleKind.Weekly);
            SetVisible(timeZone, kind is ScheduleRuleKind.Daily or ScheduleRuleKind.Weekly or ScheduleRuleKind.Cron);
            SetVisible(cron, kind == ScheduleRuleKind.Cron);
            SetVisible(rrule, kind == ScheduleRuleKind.Rrule);

            var selectedTarget = targetKinds[target.SelectedIndex < 0 ? 0 : target.SelectedIndex];
            SetVisible(sessionBox, selectedTarget == "session");
            SetVisible(sessionHint, selectedTarget == "session" && sessionIds.Count == 0);
            SetVisible(cwd, selectedTarget != "session");
            SetVisible(preset, selectedTarget != "session");
        }

        rule.SelectionChanged += (_, _) => UpdateVisibility();
        target.SelectionChanged += (_, _) => UpdateVisibility();
        UpdateVisibility();

        ScheduleDraft Collect()
        {
            var kind = ruleKinds[rule.SelectedIndex < 0 ? 0 : rule.SelectedIndex];
            var selectedTarget = targetKinds[target.SelectedIndex < 0 ? 0 : target.SelectedIndex];
            var sessionIndex = sessionBox.SelectedIndex;
            return new ScheduleDraft
            {
                Title = title.Text,
                Prompt = prompt.Text,
                Kind = kind,
                AfterSeconds = after.Text,
                EverySeconds = every.Text,
                AtUtc = at.Text,
                LocalTime = time.Text,
                TimeZone = timeZone.Text,
                Weekdays = string.Join(",", Enumerable.Range(1, 7).Where(i => days[i - 1].IsChecked == true)),
                CronExpression = cron.Text,
                Rrule = rrule.Text,
                TargetKind = selectedTarget,
                TargetSessionId = sessionIndex >= 0 && sessionIndex < sessionIds.Count ? sessionIds[sessionIndex] : string.Empty,
                CreateCwd = cwd.Text,
                CreateAgentPreset = preset.Text,
            };
        }

        var form = new StackPanel { Spacing = 12, HorizontalAlignment = HorizontalAlignment.Stretch };
        StackPanel Stage(string icon, string caption)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            line.Children.Add(IconTile(icon, 28, 14, 8));
            line.Children.Add(Label(caption, 17, heading: true));
            var section = new StackPanel
            {
                Background = Card, BorderBrush = Stroke, BorderThickness = new(1),
                Padding = new(16), CornerRadius = new(14), Spacing = 12, Children = { line },
            };
            form.Children.Add(section);
            return section;
        }
        var timing = Stage("\uE823", "何时执行");
        var shortcuts = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        void Timing(string caption, ScheduleRuleKind kind, string hour)
        {
            shortcuts.Children.Add(ActionButton(caption, () =>
            {
                rule.SelectedIndex = ruleKinds.IndexOf(kind);
                if (kind == ScheduleRuleKind.After) { after.Text = "3600"; return; }
                time.Text = hour;
                if (TimeZoneInfo.TryConvertWindowsIdToIanaId(TimeZoneInfo.Local.Id, out var local)) timeZone.Text = local;
                for (int i = 0; i < days.Count; i++) days[i].IsChecked = i < 5;
            }));
        }
        Timing("一小时后", ScheduleRuleKind.After, "");
        Timing("每天早上", ScheduleRuleKind.Daily, "09:00");
        Timing("工作日傍晚", ScheduleRuleKind.Weekly, "17:30");
        timing.Children.Add(Horizontal(shortcuts));
        timing.Children.Add(rule);
        timing.Children.Add(after);
        timing.Children.Add(every);
        timing.Children.Add(at);
        timing.Children.Add(clockCard);
        timing.Children.Add(dayPicker);
        timing.Children.Add(timeZone);
        timing.Children.Add(cron);
        timing.Children.Add(rrule);
        var content = Stage("\uE8A5", "执行内容");
        content.Children.Add(title);
        content.Children.Add(prompt);
        var delivery = Stage("\uE724", "发送到");
        delivery.Children.Add(target);
        delivery.Children.Add(sessionBox);
        delivery.Children.Add(sessionHint);
        delivery.Children.Add(cwd);
        delivery.Children.Add(preset);
        form.Children.Add(error);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(ActionButton(_editingTask is null ? "创建任务" : "保存修改", () => _ = SaveEditorAsync(), primary: true));
        buttons.Children.Add(ActionButton("取消", CancelEditor));

        form.MaxWidth = 760;
        return new EditorForm(form, buttons, Collect, message =>
        {
            error.Text = message;
            error.Visibility = Visibility.Visible;
            error.StartBringIntoView();
        });
    }

    private static string RuleWire(ScheduleRuleKind kind) => kind switch
    {
        ScheduleRuleKind.After => "after",
        ScheduleRuleKind.Every => "every",
        ScheduleRuleKind.At => "at",
        ScheduleRuleKind.Daily => "daily",
        ScheduleRuleKind.Weekly => "weekly",
        ScheduleRuleKind.Cron => "cron",
        ScheduleRuleKind.Rrule => "rrule",
        _ => "unknown",
    };

    private async Task SaveEditorAsync()
    {
        if (Busy || Token.IsCancellationRequested || _editorForm is null) return;
        var draft = _editorForm.Collect();
        try
        {
            if (_editingTask is null) _ = ScheduleDraftBuilder.BuildCreateRequest(draft);
            else _ = ScheduleDraftBuilder.BuildPatch(draft);
        }
        catch (ScheduleDraftException error)
        {
            _editorForm.ShowError(error.Message);
            return;
        }

        var editing = _editingTask;
        await RunAsync(async () =>
        {
            try
            {
                if (editing is null)
                {
                    await _client.CreateAsync(draft, Token);
                    Token.ThrowIfCancellationRequested();
                    ReturnToList();
                    Notice("已创建定时任务");
                }
                else
                {
                    var outcome = await _client.EditAsync(editing.Id, draft, editing.UpdatedAt, Token);
                    Token.ThrowIfCancellationRequested();
                    if (outcome.IsConflict)
                    {
                        ReturnToList();
                        Notice("任务已被其他窗口或设备修改，列表已刷新，请重新打开编辑", true);
                    }
                    else if (outcome.IsNotFound || outcome.IsDeleted)
                    {
                        ReturnToList();
                        Notice("任务已不存在，可能已被删除", true);
                    }
                    else if (outcome.HasTask)
                    {
                        ReturnToList();
                        Notice("已保存定时任务修改");
                    }
                    else
                    {
                        _editorForm?.ShowError("保存结果无法确认，请取消后刷新重试");
                        return;
                    }
                }
            }
            catch (ScheduleDraftException error)
            {
                if (_mode == EditorMode && _editorForm is not null) _editorForm.ShowError(error.Message);
                else Notice(error.Message, true);
                return;
            }
            catch (RemoteError error)
            {
                if (_mode == EditorMode && _editorForm is not null) _editorForm.ShowError(AutomationFormat.DescribeError(error));
                else Notice(AutomationFormat.DescribeError(error), true);
                return;
            }

            await ReloadScheduleCoreAsync();
            if (!Token.IsCancellationRequested) Render();
        });
    }

    private void ReturnToList()
    {
        _mode = ListMode;
        _editingTask = null;
        _editorForm = null;
    }
}
