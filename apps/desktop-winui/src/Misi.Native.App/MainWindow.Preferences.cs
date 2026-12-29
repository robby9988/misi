using Microsoft.UI.Xaml;

namespace Misi.Native.App;

public sealed partial class MainWindow : Window
{
    private PreferenceSurface? _preferenceSurface;

    private bool FocusPreferencesSearch() => _preferenceSurface?.FocusSearch() == true;

    private Task OpenExtensionsAsync() => OpenSurfaceAsync("扩展");

    private Task OpenPreferencesAsync(bool account) => OpenSurfaceAsync(account ? "账号" : "设置");

    private async Task OpenSurfaceAsync(string section)
    {
        if (_api is null)
        {
            ShellNotice("正在连接服务，请稍后重试");
            return;
        }
        try
        {
            var session = _activeSessionId;
            PreferenceSurface page = section switch
            {
                "电脑协助" or "插件与 MCP" or "用量与记忆" or "终端与分享" or "任务目标" or "技能市场" or "账户与通知"
                    or "代码与审查" or "文件与语音" or "任务记录" =>
                    new ManagementPage(_api, section, session, System.IO.Path.GetDirectoryName(PinPath)!, CloseWorkspacePage, shell =>
                    {
                        if (session == null || session != _activeSessionId) return;
                        CloseWorkspacePage();
                        _terminalVisible = true;
                        _terminalRow.Height = new GridLength(220);
                        _ = AttachSessionTerminalAsync(shell);
                    }, this),
                "模型与权限" => new SettingsParityView(_api, CloseWorkspacePage, ApplyAppearance),
                "工作区与文件" => new WorkspacePage(_api, this, _activeSessionId, CloseWorkspacePage,
                    id => SelectSessionAsync(id), SafeLoadSessionsAsync),
                "扩展" => new ExtensionsView(_api, CloseWorkspacePage),
                "设置" or "账号" => new PreferencesView(_api, CloseWorkspacePage, ApplyAppearance, OpenExtensionsAsync, section == "账号"),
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
