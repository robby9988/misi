using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.AutomationParity;
using Misi.Native.Core.Goals;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private async Task GoalChildren(StackPanel section, GoalClient client)
    {
        var catalog = new AutomationParityClient(Api.Rpc);
        var snapshot = await catalog.GetProjectionsAsync(_session!, Token);
        section.Children.Add(Label("协作成员", 15, heading: true));
        if (snapshot?.Kind != "sequenced" || snapshot.Subagents.Length == 0)
        {
            section.Children.Add(Label(snapshot?.Kind != "sequenced" ? "暂时无法加载成员" : "暂无协作成员", 13, Secondary));
            return;
        }

        var list = new StackPanel { Spacing = 14 };
        section.Children.Add(SurfaceCard(list));
        foreach (var child in snapshot.Subagents)
        {
            var title = child.Label ?? child.Name ?? child.Id;
            if (list.Children.Count > 0) list.Children.Add(new Border { Height = 1, Background = Stroke });
            var card = new StackPanel { Spacing = 8 };
            list.Children.Add(card);
            var details = new StackPanel { Spacing = 4 };
            var status = Label("正在读取状态…", 13, Secondary);
            var heading = Label(title, 15, heading: true);
            ToolTipService.SetToolTip(heading, child.Id);
            details.Children.Add(heading);
            details.Children.Add(status);
            if (child.Mode is not ("continuable" or "one-shot" or "external") || string.IsNullOrWhiteSpace(child.Id))
            {
                status.Text = "暂时无法操作";
                card.Children.Add(details);
                continue;
            }

            var menu = new MenuFlyout();
            card.Children.Add(GoalRow(details, GoalMenu($"{title}的操作", menu)));
            var confirmation = $"要中断「{title}」当前的工作吗？";
            if (child.Mode == "external")
            {
                status.Text = "外部成员 · 状态不可用";
                menu.Items.Add(GoalItem("请求中断", async () =>
                {
                    await client.InterruptAsync(child.Id, Token);
                    Notice("已提交中断请求");
                }, confirmation));
                continue;
            }

            var mode = child.Mode == "continuable" ? "可继续沟通" : "单次任务";
            var route = Label("", 13, Secondary);
            route.Visibility = Visibility.Collapsed;
            card.Children.Add(route);
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            ChildProgress? progress = null;
            var revision = 0;
            MenuFlyoutItem interrupt = null!;
            interrupt = GoalItem("请求中断", async () =>
            {
                await client.InterruptAsync(child.Id, Token);
                await ReadBack("中断请求已受理");
            }, confirmation);
            interrupt.IsEnabled = false;

            async Task ReadBack(string? receipt = null)
            {
                timer.Stop();
                var read = ++revision;
                if (receipt != null) Notice(receipt);
                try
                {
                    var state = await client.ReadChildAsync(child.Id, Token);
                    if (read != revision || Token.IsCancellationRequested) return;
                    progress = state;
                    interrupt.IsEnabled = state.OpenTurn;
                    var timing = state.OpenTurn ? "进行中" : state.LastTurnCompleted switch
                    {
                        true => "上轮已完成",
                        false => "上轮未完成",
                        null => "空闲",
                    };
                    var pending = state.Queued > 0 ? $" · 排队中 {state.Queued}" : "";
                    if (state.Steering > 0) pending += $" · 优先处理 {state.Steering}";
                    status.Text = $"{timing} · {mode}{pending}";
                    status.Foreground = state.OpenTurn ? Success : state.LastTurnCompleted == false ? Amber : Secondary;
                    var last = state.LastModel == null || state.LastModel == state.NextModel ? "" : $"上次使用 {state.LastModel} · ";
                    var effort = state.NextEffort == null ? "" : $"（{state.NextEffort}）";
                    route.Text = $"{last}下次使用 {state.NextModel ?? "默认模型"}{effort}";
                    route.Visibility = Visibility.Visible;
                    if (card.IsLoaded && (state.OpenTurn || state.Queued > 0 || state.Steering > 0)) timer.Start();
                }
                catch (Exception)
                {
                    if (read != revision || Token.IsCancellationRequested) return;
                    progress = null;
                    status.Text = "无法读取状态，请刷新";
                    status.Foreground = Amber;
                    route.Visibility = Visibility.Collapsed;
                    interrupt.IsEnabled = false;
                }
            }

            timer.Tick += async (_, _) =>
            {
                if (!Busy) await ReadBack();
            };
            card.Loaded += async (_, _) => await ReadBack();
            card.Unloaded += (_, _) =>
            {
                revision++;
                timer.Stop();
            };
            menu.Items.Add(GoalItem("刷新状态", () => ReadBack()));
            menu.Items.Add(interrupt);
            if (child.Mode != "continuable") continue;

            var form = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed };
            var input = new TextBox { Header = "补充说明", AcceptsReturn = true, MinHeight = 72,
                MaxHeight = 200, TextWrapping = TextWrapping.Wrap };
            var compose = new MenuFlyoutItem { Text = "补充说明" };
            void ShowForm(bool visible)
            {
                form.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                compose.Text = visible ? "收起说明" : "补充说明";
                if (visible) input.Focus(FocusState.Programmatic);
            }
            compose.Click += (_, _) => ShowForm(form.Visibility != Visibility.Visible);
            async Task Send(string delivery)
            {
                if (string.IsNullOrWhiteSpace(input.Text))
                {
                    Notice("请输入补充指令");
                    return;
                }
                await client.PromptAsync(child.Id, input.Text, delivery, Token);
                input.Text = "";
                ShowForm(false);
                await ReadBack(delivery == "queue" ? "已加入队列" : "已提交，将在下一步处理");
            }

            form.Children.Add(input);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            actions.Children.Add(Command("排队发送", () => Send("queue"), true));
            actions.Children.Add(Command("优先发送", () => Send("steer")));
            form.Children.Add(actions);
            card.Children.Add(form);
            menu.Items.Insert(0, compose);
            menu.Items.Insert(1, GoalItem("切换模型", async () =>
            {
                var label = await ChooseChildModel(client, child.Id, progress);
                if (label != null) await ReadBack($"已选择 {label}");
            }));
        }
    }

    private async Task<string?> ChooseChildModel(GoalClient client, string childId, ChildProgress? progress)
    {
        var models = (await Api.GetModelCatalogAsync(Token)).Models;
        if (models.Count == 0)
        {
            Notice("暂无可用模型");
            return null;
        }
        var picker = new ComboBox { Header = "模型", HorizontalAlignment = HorizontalAlignment.Stretch };
        var effort = new ComboBox { Header = "推理强度", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var option in models) picker.Items.Add(option.DisplayLabel);
        picker.SelectionChanged += (_, _) =>
        {
            effort.Items.Clear();
            effort.Items.Add("模型默认值");
            foreach (var choice in models[picker.SelectedIndex].Efforts) effort.Items.Add(choice.Name);
            effort.SelectedIndex = 0;
        };
        var selected = models.ToList().FindIndex(option =>
            option.ProviderId == progress?.NextProvider && option.ModelId == progress?.NextModel);
        picker.SelectedIndex = Math.Max(0, selected);
        if (selected >= 0 && progress?.NextEffort is string current)
            effort.SelectedIndex = models[selected].Efforts.ToList().FindIndex(option => option.Id == current) + 1;
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(picker);
        panel.Children.Add(effort);
        var dialog = new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = "切换模型",
            Content = panel, PrimaryButtonText = "应用", CloseButtonText = "取消" };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || Token.IsCancellationRequested) return null;
        var model = models[picker.SelectedIndex];
        var level = effort.SelectedIndex > 0 ? model.Efforts[effort.SelectedIndex - 1].Id : null;
        await client.SelectModelAsync(childId, model.ProviderId, model.ModelId, level, Token);
        return model.DisplayLabel;
    }
}
