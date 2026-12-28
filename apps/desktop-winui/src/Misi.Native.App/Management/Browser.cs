using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private Task Browser()
    {
        var address = new TextBox { PlaceholderText = "输入网址", Header = "网页地址" };
        Body.Children.Add(address);
        var viewport = new Border { BorderThickness = new(1), BorderBrush = Stroke, CornerRadius = new(10),
            Height = Math.Clamp(ActualHeight - 240, 300, 900), Visibility = Visibility.Collapsed };
        WebView2? view = null;
        var back = new Button { Content = "后退", IsEnabled = false };
        var forward = new Button { Content = "前进", IsEnabled = false };
        var reload = new Button { Content = "刷新网页", IsEnabled = false };
        var close = new Button { Content = "关闭网页", IsEnabled = false };
        var bar = new Grid { ColumnSpacing = 4, RowSpacing = 5 };
        bar.RowDefinitions.Add(new() { Height = GridLength.Auto });
        bar.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var open = new Button { Content = "前往", Background = AccentText, Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.White) };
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
        Body.Children.Add(bar);
        Body.Children.Add(viewport);
        var intro = Feature("\uE774", "浏览网页", "输入 HTTP 或 HTTPS 网址并前往。关闭网页后释放浏览器。");
        Body.Children.Add(intro);

        void Release()
        {
            var previous = view;
            view = null;
            viewport.Child = null;
            viewport.Visibility = Visibility.Collapsed;
            intro.Visibility = Visibility.Visible;
            close.IsEnabled = back.IsEnabled = forward.IsEnabled = reload.IsEnabled = false;
            previous?.Close();
        }
        bar.Unloaded += (_, _) => Release();
        close.Click += (_, _) => Release();
        back.Click += (_, _) => view?.GoBack();
        forward.Click += (_, _) => view?.GoForward();
        reload.Click += (_, _) => view?.Reload();

        async Task Navigate()
        {
            var text = address.Text.Trim();
            if (!text.Contains("://")) text = "https://" + text;
            if (!Uri.TryCreate(text, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https") || url.UserInfo.Length > 0)
            {
                Notice("请输入有效的网页地址");
                return;
            }
            Notice("");
            if (view == null)
            {
                var browser = new WebView2();
                view = browser;
                viewport.Visibility = Visibility.Visible;
                viewport.Child = browser;
                intro.Visibility = Visibility.Collapsed;
                close.IsEnabled = true;
                var environment = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateWithOptionsAsync(
                    null, Path.Combine(_profile, "Browser"), null);
                if (view != browser) return;
                await browser.EnsureCoreWebView2Async(environment);
                if (view != browser) return;
                browser.CoreWebView2.NewWindowRequested += (_, e) => e.Handled = true;
                browser.CoreWebView2.NavigationStarting += (_, e) =>
                {
                    if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var page) || page.Scheme is not ("http" or "https"))
                        e.Cancel = true;
                };
                browser.CoreWebView2.NavigationCompleted += (_, e) =>
                {
                    if (view != browser) return;
                    back.IsEnabled = browser.CanGoBack;
                    forward.IsEnabled = browser.CanGoForward;
                    address.Text = browser.Source?.AbsoluteUri ?? text;
                    if (!e.IsSuccess) Notice("页面未能加载，请检查地址和网络");
                };
                reload.IsEnabled = true;
            }
            view.Source = url;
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
