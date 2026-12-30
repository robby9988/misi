using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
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

    private static Grid GoalRow(UIElement content, FrameworkElement action)
    {
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new());
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.Children.Add(content);
        Grid.SetColumn(action, 1);
        row.Children.Add(action);
        return row;
    }

    private static DropDownButton GoalMenu(string name, MenuFlyout menu)
    {
        var button = new DropDownButton { Content = "操作", Flyout = menu, CornerRadius = new(8) };
        AutomationProperties.SetName(button, name);
        return button;
    }

    private MenuFlyoutItem GoalItem(string title, Func<Task> action, string? confirmation = null)
    {
        var item = new MenuFlyoutItem { Text = title };
        item.Click += async (_, _) => await RunAsync(() => Request(async () =>
        {
            if (confirmation != null)
            {
                var dialog = new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = ActualTheme,
                    Title = title, Content = confirmation, PrimaryButtonText = "确认", CloseButtonText = "取消" };
                if (await dialog.ShowAsync() != ContentDialogResult.Primary || Token.IsCancellationRequested) return;
            }
            await action();
        }));
        return item;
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
            Header = "最多执行轮数", PlaceholderText = "默认",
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

        var editor = new StackPanel { Spacing = 10, Visibility = Visibility.Collapsed };
        editor.Children.Add(objective);
        editor.Children.Add(rounds);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(Command(goal == null ? "创建目标" : "保存修改", Save, true));
        buttons.Children.Add(Command("取消", () =>
        {
            RenderGoal(section, client, goal);
            return Task.CompletedTask;
        }));
        editor.Children.Add(buttons);
        Task Edit()
        {
            editor.Visibility = Visibility.Visible;
            DispatcherQueue.TryEnqueue(() => objective.Focus(FocusState.Programmatic));
            return Task.CompletedTask;
        }

        if (goal == null)
        {
            var create = Command("设置目标", Edit, true);
            var empty = GoalRow(Label("尚未设置目标", 15, Secondary), create);
            create.Click += (_, _) => empty.Visibility = Visibility.Collapsed;
            card.Children.Add(empty);
        }
        else
        {
            var state = goal.Phase switch
            {
                "paused" => "已暂停",
                "blocked" => "需要处理",
                "complete" => "已完成",
                _ => goal.Activation == "armed" ? "已开启自动执行" : "等待恢复",
            };
            async Task Change(string action) =>
                RenderGoal(section, client, await client.TransitionAsync(goal, action, Token));
            var menu = new MenuFlyout();
            menu.Items.Add(GoalItem("编辑目标", Edit));
            if (goal.Phase == "active") menu.Items.Add(GoalItem("暂停", () => Change("pause")));
            if (goal.CanResume) menu.Items.Add(GoalItem("恢复", () => Change("resume")));
            if (goal.Phase != "complete")
                menu.Items.Add(GoalItem("标为完成", () => Change("complete"), "完成后将停止自动执行，且无法恢复此目标。"));
            menu.Items.Add(GoalItem("清除目标", () => Change("clear"), "清除当前目标后可以创建新目标。"));
            card.Children.Add(GoalRow(Label(goal.Objective, 17, heading: true), GoalMenu("目标操作", menu)));
            var metricRow = new Grid { ColumnSpacing = 12 };
            metricRow.ColumnDefinitions.Add(new());
            metricRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            metricRow.Children.Add(NativeMotion.CreateOpticalNumeral(
                $"{goal.RoundsStarted} / {goal.MaxGoalRounds} 轮", 22, Primary, MutedText, lightCore: false));
            Add(metricRow, Label(state, 12.5, goal.Phase == "complete" ? Success : MutedText), 1);
            card.Children.Add(metricRow);
            card.Children.Add(new ProgressBar { Maximum = goal.MaxGoalRounds,
                Value = Math.Min(goal.RoundsStarted, goal.MaxGoalRounds),
                Foreground = goal.Phase == "complete" ? Success : PrimaryAction });
            if (goal.BlockReason != null) card.Children.Add(Label(goal.BlockReason, 13, Amber));
            if (goal.RoundsStarted >= goal.MaxGoalRounds && goal.Phase != "complete")
                card.Children.Add(Label("已达到执行上限，请提高轮数后恢复", 13, Secondary));
        }
        card.Children.Add(editor);
        section.Children.Add(SurfaceCard(card));
    }
}
