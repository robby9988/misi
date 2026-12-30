using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Misi.Native.Core.Security;
using Windows.System;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private WebView2? _activeBrowser;

    /// <summary>Suspends the active WebView2 renderer when the main window hides to the system tray.</summary>
    internal async Task TrySuspendBrowserAsync()
    {
        var core = _activeBrowser?.CoreWebView2;
        if (core is null) return;
        try
        {
            await core.TrySuspendAsync();
        }
        catch (Exception)
        {
            // Best-effort suspend while hiding to tray; WebView2 may already be suspended or closing.
        }
    }

    private Task Browser()
    {
        var address = new TextBox { PlaceholderText = "输入 HTTP 或 HTTPS 网址", Header = "网页地址" };
        var viewport = new Border { BorderThickness = new(1), BorderBrush = Stroke, CornerRadius = new(12),
            Height = Math.Clamp(Scroller.ActualHeight - 280, 300, 900), Visibility = Visibility.Collapsed };
        var guard = new WebViewLifecycleGuard<WebView2>(target => target.Close());
        var back = new Button { Content = "后退", IsEnabled = false, CornerRadius = new(8) };
        var forward = new Button { Content = "前进", IsEnabled = false, CornerRadius = new(8) };
        var reload = new Button { Content = "刷新网页", IsEnabled = false, CornerRadius = new(8) };
        var close = new Button { Content = "关闭网页", IsEnabled = false, CornerRadius = new(8) };
        var bar = new Grid { ColumnSpacing = 6, RowSpacing = 6 };
        bar.RowDefinitions.Add(new() { Height = GridLength.Auto });
        bar.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var open = new Button { Content = "前往", CornerRadius = new(8), Background = PrimaryAction, BorderThickness = new(0), Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.White) };
        foreach (var button in new[] { open, back, forward, reload, close })
        {
            bar.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            Add(bar, button, bar.Children.Count);
        }
        bar.SizeChanged += (_, e) =>
        {
            var small = e.NewSize.Width < 415;
            Grid.SetRow(close, small ? 1 : 0);
            Grid.SetColumn(close, small ? 1 : 4);
            Grid.SetRow(reload, small ? 1 : 0);
            Grid.SetColumn(reload, small ? 0 : 3);
        };
        Body.Children.Add(SurfaceCard(new StackPanel { Spacing = 10, Children = { address, bar } }));
        Body.Children.Add(viewport);
        var intro = EmptyCard("\uE774", "内置隔离网页视图", "在上方输入 HTTP 或 HTTPS 网址并按 Enter 前往。关闭网页后会自动释放 WebView2 实例。");
        Body.Children.Add(intro);

        void Release()
        {
            var previous = guard.ReleaseActive();
            if (ReferenceEquals(_activeBrowser, previous)) _activeBrowser = null;
            viewport.Child = null;
            viewport.Visibility = Visibility.Collapsed;
            intro.Visibility = Visibility.Visible;
            close.IsEnabled = back.IsEnabled = forward.IsEnabled = reload.IsEnabled = false;
        }
        bar.Unloaded += (_, _) => Release();
        close.Click += (_, _) => Release();
        back.Click += (_, _) => guard.Active?.GoBack();
        forward.Click += (_, _) => guard.Active?.GoForward();
        reload.Click += (_, _) => guard.Active?.Reload();

        async Task Navigate()
        {
            var hostOrigin = _owner.CurrentHostBaseUri;
            var normalized = DesktopBoundarySecurity.NormalizeWebViewAddressInput(address.Text, hostOrigin);
            if (!normalized.IsValid || normalized.Value is not { } url)
            {
                Notice("请输入有效的 HTTP/HTTPS 网页地址（禁止内嵌凭据、危险协议或本机服务端口）");
                return;
            }
            var text = url.AbsoluteUri;
            Notice("");
            if (guard.Active == null)
            {
                var browser = new WebView2();
                guard.Begin(browser);
                _activeBrowser = browser;
                viewport.Visibility = Visibility.Visible;
                viewport.Child = browser;
                intro.Visibility = Visibility.Collapsed;
                close.IsEnabled = true;
                try
                {
                    var environment = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateWithOptionsAsync(
                        null, Path.Combine(_profile, "Browser"), null);
                    if (!guard.EnsureCurrentOrClose(browser, Token.IsCancellationRequested))
                    {
                        if (ReferenceEquals(_activeBrowser, browser)) _activeBrowser = null;
                        return;
                    }
                    await browser.EnsureCoreWebView2Async(environment);
                    if (!guard.EnsureCurrentOrClose(browser, Token.IsCancellationRequested))
                    {
                        if (ReferenceEquals(_activeBrowser, browser)) _activeBrowser = null;
                        return;
                    }
                    var core = browser.CoreWebView2;
                    core.Settings.IsWebMessageEnabled = false;
                    core.Settings.AreHostObjectsAllowed = false;
                    core.Settings.AreDevToolsEnabled = false;
                    core.Settings.IsStatusBarEnabled = false;
                    core.Settings.AreDefaultScriptDialogsEnabled = false;
                    core.Settings.IsPasswordAutosaveEnabled = false;
                    core.Settings.IsGeneralAutofillEnabled = false;
                    core.NewWindowRequested += (_, e) => e.Handled = true;
                    core.PermissionRequested += (_, e) =>
                    {
                        e.State = DesktopBoundarySecurity.ShouldAllowWebViewPermission(e.PermissionKind.ToString())
                            ? CoreWebView2PermissionState.Allow
                            : CoreWebView2PermissionState.Deny;
                        e.Handled = true;
                    };
                    core.DownloadStarting += (_, e) =>
                    {
                        e.Cancel = true;
                        e.Handled = true;
                    };
                    core.NavigationStarting += (_, e) =>
                    {
                        if (!DesktopBoundarySecurity.ValidateWebViewNavigationUri(e.Uri, allowAboutBlank: false, blockedHostOrigin: _owner.CurrentHostBaseUri).IsValid)
                            e.Cancel = true;
                    };
                    core.FrameNavigationStarting += (_, e) =>
                    {
                        if (!DesktopBoundarySecurity.ValidateWebViewNavigationUri(e.Uri, allowAboutBlank: true, blockedHostOrigin: _owner.CurrentHostBaseUri).IsValid)
                            e.Cancel = true;
                    };
                    browser.CoreWebView2.NavigationCompleted += (_, e) =>
                    {
                        if (!ReferenceEquals(guard.Active, browser)) return;
                        back.IsEnabled = browser.CanGoBack;
                        forward.IsEnabled = browser.CanGoForward;
                        address.Text = browser.Source?.AbsoluteUri ?? text;
                        if (!e.IsSuccess) Notice("页面未能加载，请检查地址和网络");
                    };
                    reload.IsEnabled = true;
                }
                catch
                {
                    guard.Fail(browser);
                    if (ReferenceEquals(_activeBrowser, browser)) _activeBrowser = null;
                    throw;
                }
            }
            if (guard.Active is { } current) current.Source = url;
        }
        async Task Visit()
        {
            if (!open.IsEnabled) return;
            open.IsEnabled = false;
            try { await Navigate(); }
            catch (Exception)
            {
                Release();
                Notice("无法打开网页，请检查 WebView2 运行时");
            }
            finally { open.IsEnabled = true; }
        }
        open.Click += async (_, _) => await Visit();
        address.KeyDown += async (_, e) =>
        {
            if (e.Key != VirtualKey.Enter) return;
            e.Handled = true;
            await Visit();
        };
        return Task.CompletedTask;
    }
}
