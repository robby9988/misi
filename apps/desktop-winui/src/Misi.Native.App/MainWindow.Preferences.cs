using Microsoft.UI.Xaml;

namespace Misi.Native.App;

public sealed partial class MainWindow : Window
{
    private PreferenceSurface? _preferenceSurface;

    private bool FocusPreferencesSearch() => _preferenceSurface?.FocusSearch() == true;

    private Task OpenExtensionsAsync() => OpenSurfaceAsync("扩展");

    private Task OpenPreferencesAsync(bool account) => OpenSurfaceAsync(account ? "账号" : "设置");

    private async Task OpenSurfaceAsync(string section, bool installedOnly = false, string? requestedTab = null)
    {
        if (_nativeChatMode && !await EnsureDesktopHostPromotedAsync()) return;
        if (_api is null)
        {
            ShellNotice("正在连接服务，请稍后重试");
            return;
        }
        try
        {
            var session = _activeSessionId;
            var target = requestedTab ?? section;
            if (session != null && _pageHost.Content == null && ToolCenter.SupportsConversation(target))
            {
                OpenTaskDrawer(target);
                return;
            }
            if (_preferenceSurface is ToolCenter center && center.Session == session && ToolCenter.Handles(section))
            {
                center.Open(section, requestedTab);
                _pageSelection = section;
                UpdateRailSelection();
                return;
            }
            PreferenceSurface page = section switch
            {
                _ when ToolCenter.Handles(section) =>
                    CreateTools(_api, section, requestedTab, false),
                "工作区与文件" => new WorkspacePage(_api, this, _activeSessionId, CloseWorkspacePage,
                    id => SelectSessionAsync(id), SafeLoadSessionsAsync),
                "扩展" => new ExtensionsView(_api, CloseWorkspacePage, installedOnly, name => _ = OpenSurfaceAsync(name)),
                "设置" or "账号" or "模型与权限" => new PreferencesView(_api, CloseWorkspacePage, ApplyAppearance,
                    () => OpenSurfaceAsync("扩展", installedOnly: true),
                    (group, tab) => _ = OpenSurfaceAsync(group, requestedTab: tab), section),
                _ => throw new ArgumentOutOfRangeException(nameof(section)),
            };
            _pageSelection = section;
            _preferenceSurface = page;
            page.Unloaded += (_, _) =>
            {
                if (_preferenceSurface == page) _preferenceSurface = null;
            };
            ShowWorkspacePage(page);
            await page.RefreshAsync();
        }
        catch (Exception)
        {
            if (!_windowLifetime.IsCancellationRequested) ShellNotice("页面打开失败，请重试");
        }
    }
}
