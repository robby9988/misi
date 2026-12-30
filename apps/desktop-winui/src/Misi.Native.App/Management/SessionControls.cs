using Misi.Native.Core.Experience;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.Protocol;
using Misi.Native.Core.SessionControls;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private async Task SessionControls()
    {
        if (!HasSession()) return;
        _center.SetSummary(this, "");
        var client = new SessionControlClient(Api.Rpc, _session!);
        var state = await client.StateAsync(Token);
        var composition = await client.CompositionAsync(Token);
        foreach (var pending in composition.Continued)
        {
            Body.Children.Add(_owner.QuestionCard(_session!, pending.Questions, async answer =>
            {
                var accepted = await new Misi.Native.Core.Interaction.UserQuestionClient(Api)
                    .AnswerAsync(_session!, pending.CallId, answer, Token);
                await LoadAsync();
                Notice(accepted ? AppStrings.Current[AppStringKeys.NativeAnswerAddedToTask] : AppStrings.Current[AppStringKeys.NativeQuestionClosedCheckRecentMessages]);
            }));
        }
        var panel = new StackPanel { Spacing = 12 };
        var choices = new List<Button>();
        var canSelect = composition.Blank && composition.CanManage;
        void Render(SessionStatus current)
        {
            panel.Children.Clear();
            RenderSessionStatus(panel, client, current, composition.CanManage);
            if (current.Running) canSelect = false;
            state = current;
            foreach (var button in choices) button.IsEnabled = current.Active && canSelect;
        }
        Render(state);
        panel.Loaded += async (_, _) => await ObserveSession(client, panel, state, Render);
        Body.Children.Add(panel);
        if (_center.InConversation && !composition.Blank) return;
        Body.Children.Add(Feature("\uE770", AppStrings.Current[AppStringKeys.NativeInitializeDefaultModel], AppStrings.Current[AppStringKeys.NativeKeepTheAccountDefaultIfValidOtherwise],
            ConfirmButton(AppStrings.Current[AppStringKeys.NativeInitializeDefaultModel], AppStrings.Current[AppStringKeys.NativeKeepTheAccountDefaultIfValidOtherwise], async () =>
            {
                await Api.SessionInitializeDefaultModelAsync(new { }, Token);
                await _owner.ReloadModelChoicesAsync();
                var catalog = await Api.GetModelCatalogAsync(Token);
                Notice(string.IsNullOrWhiteSpace(catalog.DefaultModel) ? AppStrings.Current[AppStringKeys.NativeNoDefaultModelAvailable] : AppStrings.Current.Format(AppStringKeys.NativeDefaultModelIs, catalog.DefaultModel));
            })));
        var presets = await client.PresetsAsync(Token);
        var presetList = new StackPanel { Spacing = 8 };
        string? presetNote = null;
        if (composition.Preset != null && !presets.Any(p => p.Id == composition.Preset))
            presetNote = "当前预设 · " + composition.Preset;
        if (presets.Length == 0) presetList.Children.Add(EmptyCard("\uE77B", "当前服务没有可用预设", "服务端未声明可切换的智能体预设。"));
        else if (!composition.Blank || !state.Active || !composition.CanManage)
            presetNote = (presetNote == null ? "" : presetNote + " · ") + "仅可在已连接的空白任务中切换预设";
        else if (presets.Length == 1 && presets[0].Id == composition.Preset)
            presetNote = (presetNote == null ? "" : presetNote + " · ") + "当前服务仅提供此预设";
        foreach (var preset in presets)
        {
            var selected = preset.Id == composition.Preset;
            var title = preset.Name + (selected ? " · 当前" : "") + (preset.IsDefault ? " · 默认" : "");
            var description = preset.Broken ?? preset.Description ?? "";
            var view = Command("查看配置", async () =>
            {
                var content = await client.DocumentAsync(preset.Id, Token);
                if (Token.IsCancellationRequested) return;
                var text = Label(content);
                text.IsTextSelectionEnabled = true;
                await new ContentDialog
                {
                    XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = preset.Name,
                    Content = new ScrollViewer { Content = text, MaxHeight = 400 }, CloseButtonText = "关闭",
                }.ShowAsync();
            });
            var actions = new List<FrameworkElement> { view };
            if (!selected && preset.Broken == null && composition.Blank && composition.CanManage)
            {
                var select = Command("切换预设", () => SessionChange(() => client.SelectAsync(preset, Token), "已切换预设"), primary: true);
                select.IsEnabled = state.Active && canSelect;
                choices.Add(select);
                actions.Add(select);
            }
            presetList.Children.Add(Feature("\uE77B", title, description, ActionBar(actions.ToArray()), selected));
        }
        Body.Children.Add(SectionTray("智能体预设", presetNote, presetList));
    }

    private async Task ObserveSession(SessionControlClient client, StackPanel panel, SessionStatus previous, Action<SessionStatus> render)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(Token);
        void Stop(object sender, RoutedEventArgs args) => lifetime.Cancel();
        panel.Unloaded += Stop;
        try
        {
            await using var stream = await client.ObserveStateAsync(Api.Mux, lifetime.Token);
            await foreach (var frame in stream.Reader.ReadAllAsync(lifetime.Token))
            {
                if (lifetime.IsCancellationRequested) return;
                var next = SessionStatus.Parse(frame.Value);
                if (next.Active != previous.Active || next.Running != previous.Running ||
                    !next.PendingInput.SequenceEqual(previous.PendingInput) ||
                    !(next.Queue ?? []).SequenceEqual(previous.Queue ?? []))
                    render(next);
                previous = next;
            }
            if (!lifetime.IsCancellationRequested)
            {
                _center.SetSummary(this, "");
                Notice("任务状态同步已结束，请刷新", true);
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception)
        {
            if (!lifetime.IsCancellationRequested)
            {
                _center.SetSummary(this, "");
                Notice("无法同步任务状态，请刷新", true);
            }
        }
        finally { panel.Unloaded -= Stop; }
    }

    private void RenderSessionStatus(StackPanel panel, SessionControlClient client, SessionStatus state, bool canManage)
    {
        var status = !state.Active ? "未连接" : state.Running ? "运行中" : "空闲";
        var pending = string.Join("、", state.PendingInput.Select(kind => kind switch
        {
            "approval" => "等待授权", "question" => "等待答复", _ => "等待输入",
        }));
        if (_center.InConversation)
        {
            var queue = "";
            if (state.Queue is { } entries)
            {
                var queued = entries.Count(item => item.Placement == "queued");
                var steering = entries.Count(item => item.Placement == "steering");
                if (steering > 0) queue += $" · 当前轮次 {steering} 条";
                if (queued > 0) queue += $" · 排队中 {queued} 条";
                if (queued == 0 && steering == 0) queue = " · 暂无排队消息";
            }
            _center.SetSummary(this, (pending.Length > 0 ? pending : status) + queue);
        }
        var actions = new List<FrameworkElement>();
        if (state.Running && canManage)
            actions.Add(ConfirmButton("停止当前轮次", "已排队的消息将保留。", () =>
                SessionChange(() => Api.CancelSessionAsync(_session!, Token), "已请求停止当前轮次"), destructive: true));
        if (state.Running)
            actions.Add(Command("等待 5 秒", async () =>
            {
                var reason = await client.WaitAsync(state.Cursor, Token);
                await LoadAsync();
                Notice(reason switch
                {
                    "idle" => "任务已空闲", "input-required" => "任务正在等待输入", _ => "等待超时，已刷新任务状态",
                });
            }));
        panel.Children.Add(Feature("\uE823", status, pending.Length > 0 ? pending : "当前无阻塞操作", actions.Count > 0 ? ActionBar(actions.ToArray()) : null, state.Running));
        if (state.Queue == null)
            panel.Children.Add(EmptyCard("\uE8BD", "任务未连接", "重新连接会话后可查看和调整排队消息。"));
        else if (state.Queue.Length == 0 && _center.InConversation)
            panel.Children.Add(Label("暂无排队消息", 13, Secondary));
        else if (state.Queue.Length == 0)
            panel.Children.Add(EmptyCard("\uE8BD", "暂无排队消息", "任务执行过程中发送的新指令会按顺序进入此处队列，支持编辑或优先发送。"));
        else
        {
            var queueCards = new StackPanel { Spacing = 8 };
            foreach (var item in state.Queue)
            {
                var title = item.Placement switch
                {
                    "queued" => "下一轮", "steering" => "当前轮次", "context" => "上下文", _ => "待处理",
                };
                if (item.Attachments > 0) title += $" · 含 {item.Attachments} 项非文本内容，无法编辑";
                var buttons = new List<FrameworkElement>();
                if (canManage && item.Placement == "queued")
                {
                    if (item.CanEdit) buttons.Add(Command("编辑", () => EditQueuedMessage(client, item)));
                    if (state.Running) buttons.Add(Command("优先发送", () =>
                        SessionChange(() => client.SteerAsync(item, Token), "已转入当前轮次"), primary: true));
                    buttons.Add(ConfirmButton("移除", "从队列中移除此消息？", () =>
                        SessionChange(() => client.RemoveAsync(item, Token), "已移除消息"), destructive: true));
                }
                queueCards.Children.Add(Feature("\uE8BD", title, item.Text, buttons.Count > 0 ? ActionBar(buttons.ToArray()) : null));
            }
            panel.Children.Add(SectionTray($"消息队列 · {state.Queue.Length} 条", null, queueCards));
        }
    }

    private async Task EditQueuedMessage(SessionControlClient client, QueueEntry item)
    {
        var editor = new TextBox { Text = item.Text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            MinHeight = 100, MaxHeight = 320, Header = "消息内容" };
        var error = Label("", 13, Brick);
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = "编辑排队消息",
            Content = new StackPanel { Spacing = 6, Children = { editor, error } },
            PrimaryButtonText = "保存", CloseButtonText = "取消",
        };
        editor.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(editor.Text);
        dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(editor.Text);
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                editor.IsReadOnly = true;
                var current = await client.StateAsync(Token);
                if (current.Queue?.Contains(item) != true)
                {
                    args.Cancel = true;
                    error.Text = "消息已更改或离开队列，请复制草稿后刷新";
                    return;
                }
                await client.EditAsync(item, editor.Text, Token);
            }
            catch (Exception)
            {
                args.Cancel = !Token.IsCancellationRequested;
                error.Text = "无法确认保存结果，请复制草稿后刷新";
            }
            finally
            {
                editor.IsReadOnly = false;
                deferral.Complete();
            }
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && !Token.IsCancellationRequested)
            await LoadAsync();
    }

    private async Task SessionChange(Func<Task> change, string success)
    {
        try { await change(); }
        catch (RemoteError e) when (e.Code is "session/queue-item-not-found" or "session/steer-unavailable" or "agent-preset/locked")
        {
            Notice(e.Code switch
            {
                "agent-preset/locked" => "任务已经开始，请在空白任务中切换预设",
                "session/steer-unavailable" => "当前轮次已结束，请刷新队列",
                _ => "消息已离开队列，请刷新",
            }, true);
            return;
        }
        await LoadAsync();
        Notice(success);
    }
}
