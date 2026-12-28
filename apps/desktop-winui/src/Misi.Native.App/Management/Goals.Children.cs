using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.AutomationParity;
using Misi.Native.Core.Goals;
using Misi.Native.Core.Protocol;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private async Task GoalChildren(StackPanel section, GoalClient client)
    {
        var catalog = new AutomationParityClient(Api.Rpc);
        var snapshot = await catalog.GetProjectionsAsync(_session!, Token);
        section.Children.Add(Label("子代理", 15, heading: true));
        if (snapshot?.Kind != "sequenced" || snapshot.Subagents.Length == 0)
        {
            section.Children.Add(Label(snapshot?.Kind != "sequenced" ? "无法读取最新子代理目录" : "当前任务暂无子代理", 13, Secondary));
            return;
        }

        foreach (var child in snapshot.Subagents)
        {
            var title = child.Label ?? child.Name ?? child.Id;
            var mode = AutomationFormat.SubagentModeLabel(child.Mode);
            if (child.Mode is not ("continuable" or "one-shot" or "external") || string.IsNullOrWhiteSpace(child.Id))
            {
                section.Children.Add(Feature("\uE716", title, "无法控制此子代理"));
                continue;
            }

            async Task ReadBack(string status)
            {
                Notice(status);
                try
                {
                    if (child.Mode == "external")
                    {
                        var latest = await catalog.GetProjectionsAsync(_session!, Token);
                        if (latest?.Kind != "sequenced" || !latest.Subagents.Any(item => item.Id == child.Id))
                            Notice(status + "，请刷新核对子代理目录", true);
                        return;
                    }
                    var state = await client.ReadChildAsync(child.Id, Token);
                    var timing = state.OpenTurn ? "当前轮次尚未结束" : "当前没有进行中的轮次";
                    var model = state.NextModel == null ? "" : $" · 下一步模型 {state.NextModel}";
                    Notice($"{status} · {timing}{model}");
                }
                catch (Exception) when (!Token.IsCancellationRequested)
                {
                    Notice(status + "，子代理状态回读失败", true);
                }
            }

            var interrupt = ConfirmButton("请求中断", $"向「{title}」发送中断请求？", async () =>
            {
                await client.InterruptAsync(child.Id, Token);
                await ReadBack("中断请求已受理");
            });
            var summary = Feature("\uE716", title, mode, interrupt);
            ToolTipService.SetToolTip(summary, child.Id);
            section.Children.Add(summary);
            if (child.Mode != "continuable") continue;

            var form = new StackPanel { Spacing = 8 };
            var input = new TextBox { Header = "补充指令", AcceptsReturn = true, MinHeight = 72,
                MaxHeight = 200, TextWrapping = TextWrapping.Wrap };
            async Task Send(string delivery)
            {
                if (string.IsNullOrWhiteSpace(input.Text))
                {
                    Notice("请输入补充指令");
                    return;
                }
                await client.PromptAsync(child.Id, input.Text, delivery, Token);
                input.Text = "";
                await ReadBack(delivery == "queue" ? "排队指令已受理" : "引导指令已受理");
            }

            form.Children.Add(input);
            form.Children.Add(GoalActions(Command("排队发送", () => Send("queue"), true),
                Command("引导下一步", () => Send("steer")),
                Command("切换模型", async () =>
                {
                    var label = await ChooseChildModel(client, child.Id);
                    if (label != null) await ReadBack($"已选择 {label}");
                })));
            section.Children.Add(new Expander { Header = $"干预 · {title}", Content = form,
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch });
        }
    }

    private async Task<string?> ChooseChildModel(GoalClient client, string childId)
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
        picker.SelectedIndex = 0;
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(picker);
        panel.Children.Add(effort);
        var dialog = new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = "切换子代理模型",
            Content = panel, PrimaryButtonText = "应用", CloseButtonText = "取消" };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || Token.IsCancellationRequested) return null;
        var model = models[picker.SelectedIndex];
        var level = effort.SelectedIndex > 0 ? model.Efforts[effort.SelectedIndex - 1].Id : null;
        await client.SelectModelAsync(childId, model.ProviderId, model.ModelId, level, Token);
        return model.DisplayLabel;
    }
}
