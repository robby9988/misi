using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml;
using Misi.Native.Core.SettingsParity;
using System.Text.Json;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private async Task Overview()
    {
        var summary = await Api.Rpc.CallRawAsync("insights/getOverview", new { }, Token);
        var totals = summary.GetProperty("kpis");
        var date = new CalendarDatePicker { Header = "查看指定日期（UTC）", Date = DateTimeOffset.UtcNow };
        Metrics(summary.GetProperty("dailySeries"), date,
            ("总用量（tokens）", Field(totals, "totalTokens")), ("模型请求", Field(totals, "requestCount")),
            ("预估费用（美元）", Field(totals, "estimatedCostUsd")));
        Distribution("用量构成", ("输入", totals.GetProperty("totalPromptTokens").GetDouble()),
            ("输出", totals.GetProperty("outputTokens").GetDouble()));
        Body.Children.Add(Label($"{Field(totals, "sessionCount")} 个任务  ·  活跃 {Field(totals, "activeDays")} 天  ·  {Field(totals, "unpricedRequests")} 次请求未计价", 12, Secondary));
        foreach (var model in summary.GetProperty("byModel").EnumerateArray())
            Line($"{Field(model, "model")} · {Field(model, "requests")} 次 · {Field(model, "totalTokens")} tokens");
        Body.Children.Add(date);
        var result = Label("");
        ActionButton("查询当天任务", async () =>
        {
            if (date.Date is not { } selected) { Notice("请选择日期"); return; }
            var day = selected.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            var report = await Api.Rpc.CallRawAsync("insights/getDaySessions", new { request = new { day } }, Token);
            var rows = report.GetProperty("sessions").EnumerateArray()
                .Select(row => $"{Field(row, "sessionId")} · {Field(row, "totalTokens")} tokens");
            result.Text = string.Join("\n", rows.DefaultIfEmpty("当天没有任务"));
        });
        Body.Children.Add(result);
    }

    private async Task Context()
    {
        if (!HasSession()) return;
        var commands = await CommandList();
        if (commands.Contains("compact"))
            Confirm("压缩上下文", "压缩当前任务的历史记录，可能产生模型费用。", () => ExecuteCommand("/compact"));
        var context = await Api.Rpc.CallRawAsync("insights/inspectContext", new { sessionId = _session }, Token);
        var counts = context.GetProperty("breakdown");
        Line($"{Field(context, "provider")} · {Field(context, "model")}");
        Distribution("上下文估算 · tokens", ("系统", counts.GetProperty("systemTokens").GetDouble()),
            ("工具", counts.GetProperty("toolsTokens").GetDouble()), ("消息", counts.GetProperty("messageTokens").GetDouble()));
        var history = context.GetProperty("compactions");
        Line($"压缩记录 · {history.GetArrayLength()} 次");
        foreach (var item in history.EnumerateArray())
            Line($"#{Field(item, "seq")} · {Field(item, "kind")} · {Field(item, "shadowedTokens")} tokens");
    }

    private async Task<string[]> CommandList()
    {
        var commands = await Api.Rpc.CallRawAsync("commands/list", new { agentId = _session }, Token);
        return commands.EnumerateArray().Select(c => Field(c, "name")).ToArray();
    }

    private async Task<string?> RunCommand(string line)
    {
        var reply = await Api.Rpc.CallRawAsync("commands/execute",
            new { agentId = _session, line, submittedAttachments = Array.Empty<object>() }, Token);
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
        if (!(await CommandList()).Contains("memory")) { Line("当前任务未启用记忆命令"); return; }
        Body.Children.Add(Feature("\uE8F1", "工作区与个人记忆", "查询和编辑内容会记入当前任务历史。",
            Command("列出全部记忆", LoadEntries, true)));
        ActionButton("查看记忆状态", () => ExecuteCommand("/memory status"));
    }

    private async Task LoadEntries()
    {
        if (await RunCommand("/memory entries") is not { } json) return;
        var entries = JsonSerializer.Deserialize<JsonElement>(json);
        while (Body.Children.Count > 3) Body.Children.RemoveAt(3);
        var filter = new TextBox { PlaceholderText = "搜索标题或摘要" };
        Body.Children.Add(filter);
        void Filter()
        {
            while (Body.Children.Count > 4) Body.Children.RemoveAt(4);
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
                Body.Children.Add(Feature(pinned ? "\uE718" : "\uE8A5", title, $"{scope} · {state}\n{summary}",
                    Command("查看与编辑", () => EditEntry(entry)), pinned));
            }
            if (Body.Children.Count == 4) Body.Children.Add(Feature("\uE8F1", "暂无匹配记忆", "可切换工作区或调整搜索内容。"));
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
        var content = new TextBox { Header = "正文", Text = Field(detail, "content"), AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, MinHeight = 120, MaxHeight = 260 };
        var actions = new Dictionary<string, string> { ["保存修改"] = "revise" };
        if (entry.GetProperty("pinned").GetBoolean()) actions.Add("取消置顶", "unpin");
        else actions.Add("置顶", "pin");
        if (Field(entry, "state") != "active") actions.Add("启用", "promote");
        if (Field(entry, "state") != "archived") actions.Add("归档", "archive");
        actions.Add("永久删除", "delete");
        var operation = new ComboBox { Header = "操作", ItemsSource = actions.Keys.ToArray(), SelectedIndex = 0 };
        var form = new StackPanel { Spacing = 10, Children = { operation, title, summary, content } };
        var dialog = new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = ActualTheme,
            Title = "记忆详情", Content = new ScrollViewer { Content = form, MaxHeight = 440 },
            PrimaryButtonText = "保存修改", CloseButtonText = "取消" };
        operation.SelectionChanged += (_, _) =>
        {
            dialog.PrimaryButtonText = (string)operation.SelectedItem;
            title.IsReadOnly = summary.IsReadOnly = content.IsReadOnly = operation.SelectedIndex != 0;
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            if (operation.SelectedIndex != 0 || title.Text.Trim().Length > 0 && summary.Text.Trim().Length > 0 && content.Text.Trim().Length >= 16) return;
            args.Cancel = true;
            dialog.Title = "请填写标题、摘要及至少 16 个字符的正文";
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
        var client = new SettingsParityClient(Api.Rpc);
        var catalog = await client.PermissionCatalogAsync(Token);
        var snapshot = await Api.Rpc.CallRawAsync("session/projections", new { request = new { sessionId = _session } }, Token);
        var current = snapshot.TryGetProperty("values", out var values) && values.TryGetProperty("permissions", out var permission)
            ? Field(permission, "currentValue") : null;
        Body.Children.Add(Label("选择本次任务的访问范围", 14, Secondary));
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
            FrameworkElement control = selected ? Label("✓  当前使用", 13, AccentText, true) :
                ConfirmButton("切换", $"将当前任务切换到“{title}”？\n{help}", async () =>
                {
                    await client.PermissionSetAsync(_session!, option.Value, Token);
                    await LoadAsync();
                });
            Body.Children.Add(Feature(glyph, title, help, control, selected));
        }
        Body.Children.Add(Label("任务控制", 17, heading: true));
        var stop = ConfirmButton("停止当前轮次", "请求停止当前任务正在执行的操作？", async () =>
        {
            await Api.CancelSessionAsync(_session!, Token);
            Notice("已发出停止请求，请在任务中确认结果");
        });
        Body.Children.Add(Feature("\uE71A", "中断执行", "已经完成的操作会保留。", stop));
    }

    private async Task Jobs()
    {
        if (!HasSession()) return;
        var frame = await FirstFrame(Api.Mux.OpenStreamAsync("job/list", new { request = new { sessionId = _session } }, Token));
        var jobs = frame.GetProperty("jobs");
        if (jobs.GetArrayLength() == 0) Body.Children.Add(Feature("\uE823", "没有后台作业", "任务启动后台进程后，可在这里查看状态和停止运行。"));
        foreach (var job in jobs.EnumerateArray())
        {
            var jobId = job.GetProperty("id").GetString();
            var title = Field(job, "label");
            Line($"{title} · {Field(job, "status")}");
            if (Field(job, "status") == "running")
                Confirm("停止作业", $"请求停止“{title}”？", async () =>
                {
                    await Api.Rpc.CallRawAsync("job/kill", new { request = new { sessionId = _session, jobId } }, Token);
                    await LoadAsync();
                });
        }
    }

    private async Task Commands()
    {
        if (!HasSession()) return;
        var commands = await Api.Rpc.CallRawAsync("commands/list", new { agentId = _session }, Token);
        var input = new TextBox { Header = "命令与参数", PlaceholderText = "从下方选择命令，按需填写参数" };
        Body.Children.Add(input);
        ActionButton("运行命令", async () =>
        {
            var line = input.Text.Trim();
            if (!line.StartsWith('/') || !commands.EnumerateArray().Any(c => Field(c, "name") == line.Split(' ')[0][1..]))
            {
                Notice("请输入列表中的命令");
                return;
            }
            await ExecuteCommand(line);
        });
        foreach (var command in commands.EnumerateArray())
        {
            var name = "/" + Field(command, "name");
            var choose = new Button { Content = "填入" };
            choose.Click += (_, _) =>
            {
                input.Text = name + " ";
                input.Focus(FocusState.Programmatic);
                input.SelectionStart = input.Text.Length;
                input.StartBringIntoView();
            };
            Body.Children.Add(Feature("\uE756", name, Field(command, "description"), choose));
        }
    }
}
