using Misi.Native.Core.Experience;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml;
using Misi.Native.Core.SettingsParity;
using System.Text.Json;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private async Task Overview()
    {
        var summary = await _management.OverviewAsync(Token);
        var totals = summary.GetProperty("kpis");
        var date = new CalendarDatePicker { Header = "日期（UTC）", Date = DateTimeOffset.UtcNow };
        Metrics(summary.GetProperty("dailySeries"), date,
            ("总用量（tokens）", Field(totals, "totalTokens")), ("模型请求", Field(totals, "requestCount")),
            ("预估费用（USD）", Field(totals, "estimatedCostUsd")));
        Distribution("用量构成", ("输入", totals.GetProperty("totalPromptTokens").GetDouble()),
            ("输出", totals.GetProperty("outputTokens").GetDouble()));

        var summaryNote = $"{Field(totals, "sessionCount")} 个任务 · 活跃 {Field(totals, "activeDays")} 天 · {Field(totals, "unpricedRequests")} 次请求未计价";
        var modelsList = new StackPanel { Spacing = 8 };
        foreach (var model in summary.GetProperty("byModel").EnumerateArray())
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new());
            row.ColumnDefinitions.Add(new());
            row.Children.Add(IconTile("\uE9D2", 32, 16, 8));
            var modelInfo = new StackPanel { Spacing = 4 };
            modelInfo.Children.Add(Label(Field(model, "model"), 13, Secondary));
            modelInfo.Children.Add(Label($"{Field(model, "requests")} 次请求", 12, MutedText));
            Add(row, modelInfo, 1);
            var total = model.GetProperty("totalTokens").GetDouble();
            var amount = NativeMotion.CreateOpticalNumeral($"{total:N0} tokens", 20, Primary, MutedText, lightCore: false);
            Add(row, new Viewbox { Child = amount, HorizontalAlignment = HorizontalAlignment.Right, StretchDirection = StretchDirection.DownOnly }, 2);
            modelsList.Children.Add(SurfaceCard(row));
        }
        if (modelsList.Children.Count == 0)
            modelsList.Children.Add(EmptyCard("\uE9D2", "暂无记录", "发起模型请求后可查看用量。"));
        Body.Children.Add(SectionTray("模型用量", summaryNote, modelsList));

        var result = Label("选择日期后查询当天的任务用量。", 13, MutedText);
        result.IsTextSelectionEnabled = true;
        var queryDay = Command("查询当天任务", async () =>
        {
            if (date.Date is not { } selected) { Notice("请选择日期"); return; }
            var day = selected.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            var report = await _management.DaySessionsAsync(day, Token);
            var sessions = report.GetProperty("sessions");
            var rows = sessions.EnumerateArray()
                .Select(row =>
                {
                    var title = Field(row, "title");
                    if (string.IsNullOrWhiteSpace(title) || title is "—" or "New session")
                    {
                        var created = DateTimeOffset.FromUnixTimeMilliseconds(row.GetProperty("createdAt").GetInt64());
                        title = $"未命名任务（{created:yyyy-MM-dd HH:mm} UTC）";
                    }
                    return $"{title} · {Field(row, "totalTokens")} tokens";
                });
            var ids = sessions.EnumerateArray().Select(row => Field(row, "sessionId"));
            ToolTipService.SetToolTip(result, sessions.GetArrayLength() == 0 ? null : string.Join("\n", ids));
            result.Text = string.Join("\n", rows.DefaultIfEmpty("当天没有任务"));
        }, primary: true);
        Body.Children.Add(SectionTray("任务明细", "点击点阵图中的日期柱可选中当天",
            SurfaceCard(new StackPanel { Spacing = 12, Children = { date, ActionBar(queryDay), result } })));
    }

    private async Task Context()
    {
        if (!HasSession()) return;
        var commands = await CommandList();
        var context = await _management.InspectContextAsync(Token);
        var counts = context.GetProperty("breakdown");
        FrameworkElement? compactAction = commands.Contains("compact")
            ? ConfirmButton("压缩上下文", "压缩当前任务的历史记录，可能产生模型费用。", () => ExecuteCommand("/compact"), primary: true)
            : null;
        Body.Children.Add(Feature("\uE8A5", $"{Field(context, "provider")} · {Field(context, "model")}",
            "当前会话上下文模型与压缩控制", compactAction));
        Distribution("上下文估算 · tokens", ("系统", counts.GetProperty("systemTokens").GetDouble()),
            ("工具", counts.GetProperty("toolsTokens").GetDouble()), ("消息", counts.GetProperty("messageTokens").GetDouble()));

        var history = context.GetProperty("compactions");
        if (history.GetArrayLength() == 0)
        {
            Body.Children.Add(EmptyCard("\uE8A5", "暂无上下文压缩记录", "当会话历史触发自动压缩或手动执行压缩后，历史记录会展示在此。"));
            return;
        }
        var items = new StackPanel { Spacing = 8 };
        int number = 0;
        foreach (var item in history.EnumerateArray())
        {
            var kind = Field(item, "kind") switch
            {
                "summary" => "生成摘要",
                "prune" => "裁剪历史",
                _ => "压缩上下文",
            };
            number++;
            items.Children.Add(Feature("\uE8A5", $"第 {number} 次压缩 · {kind}", $"已折叠 {Field(item, "shadowedTokens")} tokens"));
        }
        Body.Children.Add(SectionTray($"历史压缩记录 · {history.GetArrayLength()} 次", null, items));
    }

    private async Task<string[]> CommandList()
    {
        var commands = await _management.CommandsAsync(Token);
        return commands.EnumerateArray().Select(c => Field(c, "name")).ToArray();
    }

    private async Task<string?> RunCommand(string line)
    {
        var reply = await _management.ExecuteCommandAsync(line, Token);
        if (reply.ValueKind != JsonValueKind.Object) { Notice("当前任务不支持该命令"); return null; }
        var result = reply.GetProperty("result");
        if (Field(result, "kind") == "error") { Notice(Field(result, "text")); return null; }
        return result.TryGetProperty("text", out var output) ? output.ToString() : "命令已完成";
    }

    private async Task ExecuteCommand(string line)
    {
        if (await RunCommand(line) is { } text) Line(text);
    }

    private async Task Memory()
    {
        if (!HasSession()) return;
        if (!(await CommandList()).Contains("memory"))
        {
            Body.Children.Add(EmptyCard("\uE8F1", "当前任务未启用记忆命令", "请在扩展与配置中开启持久化记忆能力后刷新。"));
            return;
        }
        var listAction = Command("列出全部记忆", LoadEntries, primary: true);
        var statusAction = Command("查看记忆状态", () => ExecuteCommand("/memory status"));
        Body.Children.Add(Feature("\uE8F1", "工作区与个人记忆", "查询和编辑内容会记入当前任务历史。", ActionBar(listAction, statusAction)));
    }

    private async Task LoadEntries()
    {
        if (await RunCommand("/memory entries") is not { } json) return;
        var entries = JsonSerializer.Deserialize<JsonElement>(json);
        while (Body.Children.Count > 1) Body.Children.RemoveAt(1);
        var filter = new TextBox { PlaceholderText = "搜索记忆标题或摘要" };
        var host = new StackPanel { Spacing = 8 };
        Body.Children.Add(SurfaceCard(filter));
        Body.Children.Add(host);
        void Filter()
        {
            host.Children.Clear();
            var list = new StackPanel { Spacing = 8 };
            foreach (var entry in entries.EnumerateArray())
            {
                var title = Field(entry, "title");
                var summary = Field(entry, "summary");
                if (!(title + " " + summary).Contains(filter.Text.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                var scope = Field(entry, "scope") == "project" ? "工作区" : "个人";
                var state = Field(entry, "state") switch
                {
                    "active" => "生效中", "archived" => "已归档", "stale" => "待核对", _ => "候选",
                };
                var pinned = entry.GetProperty("pinned").GetBoolean();
                list.Children.Add(Feature(pinned ? "\uE718" : "\uE8A5", title, $"{scope} · {state}\n{summary}",
                    Command("查看与编辑", () => EditEntry(entry)), pinned));
            }
            if (list.Children.Count == 0)
            {
                var hasQuery = !string.IsNullOrWhiteSpace(filter.Text);
                host.Children.Add(hasQuery
                    ? EmptyCard("\uE8F1", "暂无匹配记忆", "试试其他标题或摘要关键词。", "清除搜索", () => filter.Text = "")
                    : EmptyCard("\uE8F1", "还没有记忆", "当前工作区和个人记忆列表为空。"));
            }
            else host.Children.Add(SectionTray($"记忆条目 · {list.Children.Count} 条", null, list));
        }
        filter.TextChanged += (_, _) => Filter();
        Filter();
    }

    private async Task EditEntry(JsonElement entry)
    {
        var id = Field(entry, "id");
        if (id.Any(char.IsWhiteSpace) || await RunCommand("/memory detail " + id) is not { } text) return;
        var detail = JsonSerializer.Deserialize<JsonElement>(text);
        var title = new TextBox { Header = "标题", Text = Field(detail, "title") };
        var summary = new TextBox { Header = "摘要", Text = Field(detail, "summary") };
        var content = new TextBox { Header = "正文（至少 16 个字符）", Text = Field(detail, "content"), AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, MinHeight = 120, MaxHeight = 260 };
        var actions = new Dictionary<string, string> { ["保存修改"] = "revise" };
        if (entry.GetProperty("pinned").GetBoolean()) actions.Add("取消置顶", "unpin");
        else actions.Add("置顶", "pin");
        if (Field(entry, "state") != "active") actions.Add("启用", "promote");
        if (Field(entry, "state") != "archived") actions.Add("归档", "archive");
        actions.Add("永久删除", "delete");
        var operation = new ComboBox { Header = "操作", ItemsSource = actions.Keys.ToArray(), SelectedIndex = 0 };
        var form = new StackPanel { Spacing = 10, Children = { operation, title, summary, content } };
        foreach (var field in new[] { title, summary, content })
            field.TextChanged += (_, _) => field.Description = null;
        var dialog = new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = ActualTheme,
            Title = "记忆详情", Content = new ScrollViewer { Content = form, MaxHeight = 440 },
            PrimaryButtonText = "保存修改", CloseButtonText = "取消" };
        operation.SelectionChanged += (_, _) =>
        {
            dialog.PrimaryButtonText = (string)operation.SelectedItem;
            title.Description = summary.Description = content.Description = null;
            title.IsReadOnly = summary.IsReadOnly = content.IsReadOnly = operation.SelectedIndex != 0;
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            if (operation.SelectedIndex != 0) return;
            var invalid = string.IsNullOrWhiteSpace(title.Text) ? title
                : string.IsNullOrWhiteSpace(summary.Text) ? summary
                : content.Text.Trim().Length < 16 ? content : null;
            if (invalid is null) return;
            args.Cancel = true;
            invalid.Description = invalid == content ? "请补充正文至至少 16 个字符。" : "此项不能为空。";
            invalid.Focus(FocusState.Programmatic);
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        var action = actions[(string)operation.SelectedItem];
        if (action == "delete")
        {
            var confirm = new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = ActualTheme,
                Title = "永久删除记忆", Content = Field(detail, "title"), PrimaryButtonText = "删除", CloseButtonText = "取消" };
            if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
        }
        var line = $"/memory {action} {id}";
        if (action == "revise")
            line += " " + JsonSerializer.Serialize(new { title = title.Text, summary = summary.Text,
                content = content.Text, updatedAt = detail.GetProperty("updatedAt") });
        if (await RunCommand(line) != null) await LoadEntries();
    }

    private async Task Permissions()
    {
        if (!HasSession()) return;
        _center.SetSummary(this, "");
        var client = new SettingsParityClient(Api.Rpc);
        var catalog = await client.PermissionCatalogAsync(Token);
        var snapshot = await _management.ProjectionsAsync(Token);
        var current = snapshot.TryGetProperty("values", out var values) && values.TryGetProperty("permissions", out var permission)
            ? Field(permission, "currentValue") : null;
        var options = new StackPanel { Spacing = 8 };
        foreach (var option in catalog.Options)
        {
            var (glyph, title, help) = option.Value switch
            {
                "read-only" => ("\uE72E", "只读", "适合查资料、审阅文件和分析问题。"),
                "workspace-write" => ("\uE8B7", "允许写入工作区", "适合整理文件和编辑文档。"),
                "danger-full-access" => ("\uEA18", "完全访问", "允许修改工作区外的文件，请确认任务需要此权限。"),
                _ => ("\uE9D5", option.Name, option.Description ?? ""),
            };
            var selected = option.Value == current;
            if (selected) _center.SetSummary(this, title);
            FrameworkElement control = selected ? Label("✓  当前使用", 13, Success, true) :
                ConfirmButton("切换", $"将当前任务切换到“{title}”？\n{help}", async () =>
                {
                    await client.PermissionSetAsync(_session!, option.Value, Token);
                    await LoadAsync();
                }, primary: option.Value != "danger-full-access", destructive: option.Value == "danger-full-access");
            options.Children.Add(Feature(glyph, title, help, control, selected));
        }
        if (_center.InConversation)
        {
            Body.Children.Add(options);
            return;
        }
        Body.Children.Add(SectionTray("本次任务访问范围", "根据操作风险按需授权，可随时收敛", options));

        var stop = ConfirmButton("停止当前轮次", "请求停止当前任务正在执行的操作？", async () =>
        {
            await Api.CancelSessionAsync(_session!, Token);
            Notice("已发出停止请求，请在任务中确认结果");
        }, destructive: true);
        Body.Children.Add(SectionTray("紧急控制", null, Feature("\uE71A", "中断执行", "已经完成的操作会保留，正在进行的工具调用将收到停止信号。", stop)));
    }

    private async Task Jobs()
    {
        if (!HasSession()) return;
        var frame = await FirstFrame(_management.WatchJobsAsync(Token));
        var jobs = frame.GetProperty("jobs");
        if (jobs.GetArrayLength() == 0)
        {
            Body.Children.Add(EmptyCard("\uE823", "没有后台作业", "任务启动长时间运行的后台进程后，可在这里查看实时输出并随时停止。", "刷新状态", () => _ = RefreshAsync()));
            return;
        }
        var list = new StackPanel { Spacing = 8 };
        foreach (var job in jobs.EnumerateArray())
        {
            var jobId = job.GetProperty("id").GetString();
            var title = Field(job, "label");
            var jobStatus = Field(job, "status");
            var buttons = new List<FrameworkElement>
            {
                Command(AppStrings.Current[AppStringKeys.NativeViewOutput], () => JobOutput(title, jobId!), primary: true),
            };
            if (jobStatus == "running")
            {
                buttons.Add(ConfirmButton("停止作业", $"请求停止“{title}”？", async () =>
                {
                    await _management.KillJobAsync(jobId, Token);
                    await LoadAsync();
                }, destructive: true));
            }
            list.Children.Add(Feature("\uE823", title, $"状态 · {jobStatus}", ActionBar(buttons.ToArray()), jobStatus == "running"));
        }
        Body.Children.Add(SectionTray($"后台作业 · {jobs.GetArrayLength()} 项", null, list));
    }

    private async Task Commands()
    {
        if (!HasSession()) return;
        var commands = await _management.CommandsAsync(Token);
        var input = new TextBox { Header = "命令与参数", PlaceholderText = "从下方选择命令，按需填写参数" };
        var runBtn = Command("运行命令", async () =>
        {
            var line = input.Text.Trim();
            if (!line.StartsWith('/') || !commands.EnumerateArray().Any(c => Field(c, "name") == line.Split(' ')[0][1..]))
            {
                Notice("请输入列表中的命令");
                return;
            }
            await ExecuteCommand(line);
        }, primary: true);
        Body.Children.Add(SectionTray("执行斜杠命令", "选择下方任意命令填入输入框并按需追加参数",
            SurfaceCard(new StackPanel { Spacing = 10, Children = { input, ActionBar(runBtn) } })));

        var catalog = new StackPanel { Spacing = 8 };
        foreach (var command in commands.EnumerateArray())
        {
            var name = "/" + Field(command, "name");
            var choose = Command("填入", () =>
            {
                input.Text = name + " ";
                input.Focus(FocusState.Programmatic);
                input.SelectionStart = input.Text.Length;
                input.StartBringIntoView();
                return Task.CompletedTask;
            });
            catalog.Children.Add(Feature("\uE756", name, Field(command, "description"), choose));
        }
        if (catalog.Children.Count == 0)
            Body.Children.Add(EmptyCard("\uE756", "暂无可用斜杠命令", "当前任务环境未注册额外命令。"));
        else Body.Children.Add(SectionTray($"可用命令目录 · {catalog.Children.Count} 项", null, catalog));
    }
}
