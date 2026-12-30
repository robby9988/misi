using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.Protocol;

namespace Misi.Native.App;

public sealed partial class MainWindow
{
    private readonly Button _taskDetailsButton = new();
    private readonly Button _taskAccessButton = new();
    private readonly SplitView _taskDrawer = new()
    {
        PanePlacement = SplitViewPanePlacement.Right,
        DisplayMode = SplitViewDisplayMode.Overlay,
        IsPaneOpen = false,
    };

    private ToolCenter CreateTools(DshApiClient api, string section, string? target, bool inConversation)
    {
        var session = _activeSessionId;
        return new ToolCenter(api, section, session, Path.GetDirectoryName(PinPath)!,
            inConversation ? CloseTaskDrawer : CloseWorkspacePage, shell =>
            {
                if (session == null || session != _activeSessionId) return;
                CloseWorkspacePage();
                _terminalVisible = true;
                _terminalRow.Height = new GridLength(220);
                _ = AttachSessionTerminalAsync(shell);
            }, this, target, inConversation);
    }

    private void ArrangeTaskDrawer()
    {
        var width = _taskDrawer.ActualWidth;
        if (width <= 0) return;
        var inline = width >= 840 && !_documentVisible && _a2uiSidebarIds.Count == 0;
        _taskDrawer.DisplayMode = inline ? SplitViewDisplayMode.Inline : SplitViewDisplayMode.Overlay;
        _taskDrawer.OpenPaneLength = inline ? Math.Clamp(width * 0.38, 380, 480) : Math.Min(width, 420);
    }

    private void ToggleTaskDrawer()
    {
        if (_taskDrawer.IsPaneOpen) CloseTaskDrawer();
        else OpenTaskDrawer();
    }

    private void OpenTaskDrawer(string? target = null)
    {
        if (_api == null || _activeSessionId == null) return;
        if (_taskDrawer.Pane is ToolCenter tools && tools.Session == _activeSessionId)
        {
            if (target != null) tools.OpenConversationTool(target);
        }
        else _taskDrawer.Pane = CreateTools(_api, "工具中心", target, true);
        ArrangeTaskDrawer();
        _taskDrawer.IsPaneOpen = true;
        UpdateComposerActions();
        RefreshHistoryButtons();
    }

    private void CloseTaskDrawer()
    {
        if (_taskDrawer.Pane == null) return;
        _taskDrawer.Pane = null;
        _taskDrawer.IsPaneOpen = false;
        UpdateComposerActions();
        RefreshHistoryButtons();
    }
}
