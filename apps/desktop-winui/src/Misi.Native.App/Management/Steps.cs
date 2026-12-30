using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.Rendering;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private StackPanel? _steps;
    private StackPanel? _decision;
    private Button? _cancelTask;
    private ToolCallBlock[] _lastSteps = [];

    private FrameworkElement BuildSteps()
    {
        var pane = new StackPanel { Spacing = 10 };
        pane.Children.Add(Label("当前任务", 16, heading: true));
        if (_session == null)
        {
            pane.Children.Add(Label("打开任务后可查看操作和处理授权。", 13, Secondary));
            return SurfaceCard(pane);
        }
        _decision = new StackPanel { Spacing = 6 };
        _steps = new StackPanel { Spacing = 8 };
        _cancelTask = Command("停止任务", async () =>
        {
            await Api.CancelSessionAsync(_session, Token);
            Notice("已请求停止，请等待任务状态更新");
        }, destructive: true);
        pane.Children.Add(_decision);
        pane.Children.Add(_cancelTask);
        pane.Children.Add(_steps);
        _owner.RefreshSteps(this);
        UpdateDecision();
        return SurfaceCard(pane);
    }

    internal void UpdateSteps(string? session, bool running, List<NativeConversationMessage> messages)
    {
        if (_load != WindowPreview || _steps == null || session != _session || session == null) return;
        _cancelTask!.IsEnabled = running;
        _cancelTask.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        var calls = new List<ToolCallBlock>(5);
        for (int i = messages.Count - 1; i >= 0 && calls.Count < 5; i--)
        {
            var tools = messages[i].ToolCalls;
            for (int j = tools.Count - 1; j >= 0 && calls.Count < 5; j--) calls.Add(tools[j]);
        }
        if (_steps.Children.Count > 0 && calls.SequenceEqual(_lastSteps)) return;
        _lastSteps = calls.ToArray();
        _steps.Children.Clear();
        if (calls.Count == 0) _steps.Children.Add(Label("尚无工具操作", 13, Secondary));
        foreach (var call in calls)
        {
            var name = call.ToolName switch { "load_tools" => "加载工具", "render_ui" => "生成交互卡片", _ => call.ToolName };
            var status = call.IsError ? "失败" : call.IsCompleted ? "完成" : call.SurfaceCreated ? "等待交互" : "处理中";
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new());
            row.Children.Add(new FontIcon
            {
                Glyph = call.IsError ? "\uE783" : call.IsCompleted ? "\uE73E" : "\uE823",
                Foreground = call.IsError ? Danger : call.IsCompleted ? Success : Amber, FontSize = 14,
            });
            Add(row, Label($"{name}  ·  {status}", 13, call.IsError ? Danger : call.IsCompleted ? Secondary : Primary), 1);
            _steps.Children.Add(row);
        }
    }

    internal void UpdateDecision()
    {
        if (_load != WindowPreview || _decision == null) return;
        _decision.Children.Clear();
        var request = _owner.PendingOperations.FirstOrDefault(r => r.AgentId == _session);
        if (request == null) return;
        _decision.Children.Add(Label(request.EventName, 14, Amber, true));
        var detail = Label(request.Request.ToString(), 13);
        detail.TextWrapping = TextWrapping.Wrap;
        detail.IsTextSelectionEnabled = true;
        _decision.Children.Add(new ScrollViewer { Content = detail, MaxHeight = 130 });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        buttons.Children.Add(Command("允许一次", () => _owner.RespondApprovalAsync("allowed-once", request.EventId), primary: true));
        buttons.Children.Add(Command("拒绝", () => _owner.RespondApprovalAsync("rejected", request.EventId)));
        _decision.Children.Add(buttons);
    }
}
