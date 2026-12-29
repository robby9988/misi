using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace Misi.Native.App;

public sealed partial class MainWindow
{
    private Window? _hostClient;

    private void OpenHostClient()
    {
        if (_hostClient != null)
        {
            _hostClient.Activate();
            return;
        }
        if (!_ready || _hostManager.Connection is not { IsExternal: false } connection ||
            !connection.BaseUri.IsLoopback)
        {
            ShellNotice("请先连接本机启动的服务");
            return;
        }
        var origin = connection.BaseUri;
        var window = new Window { Title = "Misi · 网页版" };
        _hostClient = window;
        var view = new WebView2();
        var panel = new Grid();
        panel.RowDefinitions.Add(new() { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new());
        var back = new Button { Content = "在主窗口核对配对码", Margin = new(12, 8, 12, 8) };
        back.Click += async (_, _) =>
        {
            Activate();
            await OpenSurfaceAsync("远程设备");
        };
        panel.Children.Add(back);
        Grid.SetRow(view, 1);
        panel.Children.Add(view);
        window.Content = panel;
        WindowPlacement.Center(window, 1120, 800);
        window.Closed += (_, _) =>
        {
            _hostClient = null;
            view.Close();
            if (!_windowLifetime.IsCancellationRequested) _ = SafeLoadSessionsAsync();
        };
        view.Loaded += Initialize;
        window.Activate();

        async void Initialize(object sender, RoutedEventArgs args)
        {
            view.Loaded -= Initialize;
            try
            {
                // Use the Host's normal browser login. The private desktop credential stays in native code.
                var folder = Path.Combine(Path.GetDirectoryName(PinPath)!, "HostWeb");
                var environment = await CoreWebView2Environment.CreateWithOptionsAsync(null, folder, null);
                if (_hostClient != window) return;
                await view.EnsureCoreWebView2Async(environment);
                if (_hostClient != window) return;
                var core = view.CoreWebView2;
                core.NewWindowRequested += (_, e) => e.Handled = true;
                core.NavigationStarting += (_, e) =>
                {
                    if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var url) ||
                        url.GetLeftPart(UriPartial.Authority) != origin.GetLeftPart(UriPartial.Authority))
                        e.Cancel = true;
                };
                core.NavigationCompleted += (_, e) =>
                {
                    if (_hostClient != window) return;
                    back.Visibility = e.HttpStatusCode == 401 ? Visibility.Visible : Visibility.Collapsed;
                    if (!e.IsSuccess && e.HttpStatusCode != 401)
                        ShellNotice("网页版加载失败，请检查本机服务");
                };
                view.Source = origin;
            }
            catch (Exception) when (_hostClient != window) { /* Closed during WebView initialization. */ }
            catch (Exception)
            {
                window.Close();
                ShellNotice("无法打开网页版，请检查 WebView2 运行时");
            }
        }
    }
}
