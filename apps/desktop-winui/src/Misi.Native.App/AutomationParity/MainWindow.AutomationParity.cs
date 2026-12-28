using Microsoft.UI.Xaml;

namespace Misi.Native.App;

public sealed partial class MainWindow : Window
{
    private async Task OpenAutomationParityAsync()
    {
        if (_api is null)
        {
            ShellNotice("正在连接服务，请稍后重试");
            return;
        }

        try
        {
            _pageSelection = "定时任务";
            var page = new AutomationParityView(_api, _activeSessionId, CloseWorkspacePage);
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
