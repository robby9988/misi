using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.Goals;
using Misi.Native.Core.Protocol;
using System.Globalization;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private async Task Goals()
    {
        if (!HasSession()) return;
        var client = new GoalClient(Api.Rpc, _session!);
        var current = new StackPanel { Spacing = 8 };
        var children = new StackPanel { Spacing = 8 };
        Body.Children.Add(current);
        Body.Children.Add(children);
        try
        {
            RenderGoal(current, client, await client.GetAsync(Token));
        }
        catch (RemoteError error)
        {
            current.Children.Add(Feature("\uE7C1", "暂时无法读取目标", $"请刷新重试（{error.Code}）"));
        }
        await GoalChildren(children, client);
    }

    private static StackPanel GoalActions(params Button[] buttons)
    {
        var panel = new StackPanel { Spacing = 8 };
        foreach (var button in buttons) panel.Children.Add(button);
        panel.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < buttons.Length * 112;
            panel.Orientation = narrow ? Orientation.Vertical : Orientation.Horizontal;
            foreach (var button in buttons)
                button.HorizontalAlignment = narrow ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
        };
        return panel;
    }

    private void RenderGoal(StackPanel section, GoalClient client, GoalState? goal)
    {
        section.Children.Clear();
        var card = new StackPanel { Spacing = 8 };
        var objective = new TextBox
        {
            Header = "目标描述", Text = goal?.Objective ?? "", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            MinHeight = 88, MaxHeight = 240, PlaceholderText = "描述希望完成的结果",
        };
        var rounds = new TextBox
        {
            Header = "轮次上限", PlaceholderText = "使用服务默认值",
            Text = goal?.MaxGoalRounds.ToString(CultureInfo.InvariantCulture) ?? "",
        };
        async Task Save()
        {
            var text = objective.Text.Trim();
            if (text.Length == 0)
            {
                Notice("请输入目标描述");
                return;
            }
            long? cap = null;
            if (!string.IsNullOrWhiteSpace(rounds.Text))
            {
                if (!long.TryParse(rounds.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var count)
                    || count is < 1 or > GoalState.MaxSafeInteger)
                {
                    Notice($"请输入 1 到 {GoalState.MaxSafeInteger} 之间的整数");
                    return;
                }
                cap = count;
            }
            RenderGoal(section, client, await client.SaveAsync(goal, text, cap, Token));
        }

        if (goal != null)
        {
            var state = goal.Phase switch
            {
                "paused" => "已暂停",
                "blocked" => "受阻",
                "complete" => "已完成",
                _ => goal.Activation == "armed" ? "自动继续已开启" : "等待恢复",
            };
            section.Children.Add(Feature("\uE7C1", state, goal.Objective));
            card.Children.Add(Label($"已启动 {goal.RoundsStarted} / {goal.MaxGoalRounds} 轮", 14, heading: true));
            card.Children.Add(new ProgressBar { Maximum = goal.MaxGoalRounds,
                Value = Math.Min(goal.RoundsStarted, goal.MaxGoalRounds), Foreground = AccentText });
            if (goal.BlockReason != null) card.Children.Add(Label(goal.BlockReason, 13, Amber));
            if (goal.RoundsStarted >= goal.MaxGoalRounds && goal.Phase != "complete")
                card.Children.Add(Label("轮次已用尽，请提高上限后恢复", 13, Secondary));

            async Task Change(string action) =>
                RenderGoal(section, client, await client.TransitionAsync(goal, action, Token));
            var actions = new List<Button>();
            if (goal.Phase == "active") actions.Add(Command("暂停", () => Change("pause")));
            if (goal.CanResume) actions.Add(Command("恢复", () => Change("resume"), true));
            if (goal.Phase != "complete")
                actions.Add(ConfirmButton("标为完成", "完成后将停止自动继续，且无法恢复此目标。", () => Change("complete")));
            actions.Add(ConfirmButton("清除目标", "清除当前目标后可以创建新目标。", () => Change("clear")));
            card.Children.Add(GoalActions(actions.ToArray()));
        }

        var editor = new StackPanel { Spacing = 8 };
        editor.Children.Add(objective);
        editor.Children.Add(rounds);
        editor.Children.Add(Command(goal == null ? "创建目标" : "保存修改", Save, true));
        if (goal == null)
        {
            card.Children.Add(Label("创建目标", 15, heading: true));
            card.Children.Add(editor);
        }
        else
        {
            card.Children.Add(new Expander { Header = "编辑目标", Content = editor,
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch });
        }
        section.Children.Add(SurfaceCard(card));
    }
}
