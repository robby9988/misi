using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.Devices;
using Misi.Native.Core.Protocol;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private RemoteDevices? _devices;

    private async Task Devices()
    {
        var service = _devices ??= new RemoteDevices(Api.Rpc);
        var connection = new StackPanel { Spacing = 8 };
        var requests = new StackPanel { Spacing = 8 };
        Body.Children.Add(Tray(connection));
        Body.Children.Add(Label("配对请求", 15, heading: true));
        Body.Children.Add(Tray(requests));
        var logins = new StackPanel { Spacing = 8 };
        Body.Children.Add(Label("已配对的浏览器", 15, heading: true));
        Body.Children.Add(logins);
        BrowserLogin[]? known = null;
        var loginRevision = 0;
        var canList = true;
        var timer = new DispatcherTimer();
        DeviceRequests? displayed = null;
        requests.Loaded += (_, _) => { if (displayed != null) timer.Start(); };
        requests.Unloaded += (_, _) => timer.Stop();
        timer.Tick += async (_, _) =>
        {
            if (Busy || Token.IsCancellationRequested || !requests.IsLoaded) return;
            timer.Stop();
            var previous = displayed;
            try
            {
                var pending = await service.PendingAsync(Token);
                if (!Busy && requests.IsLoaded && ReferenceEquals(previous, displayed) && !Token.IsCancellationRequested)
                {
                    RenderRequests(pending);
                    if (canList) await ReadLogins(true);
                }
            }
            catch (Exception)
            {
                if (!Busy && requests.IsLoaded && ReferenceEquals(previous, displayed) && !Token.IsCancellationRequested)
                    ShowRefreshFailure();
            }
            finally
            {
                if (requests.IsLoaded && displayed != null && !Token.IsCancellationRequested) timer.Start();
            }
        };

        async Task ReadLogins(bool polling = false)
        {
            var revision = ++loginRevision;
            bool Stale() => revision != loginRevision || Token.IsCancellationRequested ||
                (polling && (Busy || !requests.IsLoaded));
            BrowserLogin[] rows;
            try
            {
                rows = await service.LoginsAsync(Token);
            }
            catch (Exception error)
            {
                if (Stale()) return;
                canList = false;
                known = null;
                logins.Children.Clear();
                var missing = error is RemoteError { Code: "http/404" or "gateway/invocation-unavailable" };
                logins.Children.Add(Label(missing ? "请更新本机服务后管理登录记录" : "登录状态未确认，请刷新重试", 13, Secondary));
                return;
            }
            if (Stale()) return;
            canList = true;
            if (known != null && known.SequenceEqual(rows)) return;
            known = rows;
            logins.Children.Clear();
            if (rows.Length == 0) logins.Children.Add(Label("暂无已配对的浏览器", 13, Secondary));
            foreach (var login in rows)
            {
                var time = DateTimeOffset.FromUnixTimeMilliseconds(login.IssuedAt).ToLocalTime();
                var detail = $"{login.Authority} · {time:yyyy-MM-dd HH:mm:ss} 登录";
                var revoke = login.Current ? null : ConfirmButton("撤销访问",
                    $"{login.Browser}\n{detail}\n撤销后，此浏览器需要重新配对。", async () =>
                    {
                        ++loginRevision;
                        bool revoked;
                        try { revoked = await service.RevokeAsync(login, Token); }
                        finally { await ReadLogins(); }
                        if (known == null || known.Any(item => item.Id == login.Id))
                            Notice("撤销结果未确认，请刷新后检查", true);
                        else Notice(revoked ? "已撤销访问" : "该登录已失效");
                    });
                logins.Children.Add(Feature("\uE774", login.Current ? $"{login.Browser}（当前）" : login.Browser, detail, revoke));
            }
        }

        void RenderConnection(DeviceStatus status)
        {
            connection.Children.Clear();
            var title = status.Availability switch
            {
                "available" => "可远程登录",
                "unreachable-host" => "其他设备无法访问此地址",
                _ => "请先将此地址设为受信任的主机"
            };
            var address = Label(status.Url, 13, Secondary);
            address.IsTextSelectionEnabled = true;
            address.TextWrapping = TextWrapping.Wrap;
            var info = new StackPanel { Spacing = 4 };
            info.Children.Add(Label(title, 15, heading: true));
            info.Children.Add(address);
            if (status.LoginUrlAllowed)
                info.Children.Add(ConfirmButton("查看登录链接", "链接可重复使用，直到服务重启。持有者可取得所有者权限，请仅在可信环境中查看。", async () =>
                {
                    try { await ShowDeviceLink("登录链接", await service.LoginUrlAsync(Token)); }
                    catch (RemoteError error) when (error.Code == "remote-connection/token-unavailable")
                    {
                        Notice("当前服务未启用登录链接");
                    }
                }));
            connection.Children.Add(SurfaceCard(info));

            var pending = status.Ticket == "pending";
            var state = status.Ticket switch
            {
                "pending" => "等待登录",
                "used" => "已用于登录",
                "expired" => "已过期",
                "replaced" => "已由新邀请替换",
                "cancelled" => "已取消",
                _ => status.Availability == "available" ? "每个链接仅可使用一次" : "需要可访问且受信任的服务地址"
            };
            Button? action = null;
            if (pending)
                action = ConfirmButton("取消邀请", "取消后，尚未使用的链接将失效。已登录的设备仍可访问。", async () =>
                    RenderConnection(await service.CancelAsync(Token)));
            else if (status.Availability == "available")
                action = ConfirmButton("创建邀请", "新链接将替换之前的邀请。使用链接的设备会获得所有者权限。", async () =>
                {
                    var invitation = await service.CreateAsync(Token);
                    RenderConnection(invitation.Status);
                    if (invitation.Link != null)
                        await ShowDeviceLink("一次性邀请", invitation.Link, invitation.LifetimeMs);
                    RenderConnection(await service.StatusAsync(Token));
                }, true);
            connection.Children.Add(Feature("\uE72D", "一次性邀请", state, action));
        }

        void ShowRefreshFailure()
        {
            timer.Stop();
            displayed = null;
            requests.Children.Clear();
            requests.Children.Add(Feature("\uE7BA", "配对请求未更新", "请检查连接后刷新。", Command("刷新状态", RefreshDevices)));
        }

        void RenderRequests(DeviceRequests pending)
        {
            timer.Interval = TimeSpan.FromMilliseconds(pending.PollIntervalMs);
            if (requests.IsLoaded) timer.Start();
            var rows = pending.Requests;
            var previous = displayed;
            displayed = pending;
            if (previous != null && previous.Requests.Length == rows.Length &&
                previous.Requests.Zip(rows).All(pair => pair.First.Matches(pair.Second))) return;
            requests.Children.Clear();
            requests.Children.Add(Feature("\uE8CC", rows.Length == 0 ? "暂无待处理请求" : $"待处理请求（{rows.Length}）",
                "在另一台设备的登录页发起配对。请求会自动更新，请核对两端的配对码。",
                Command("刷新状态", RefreshDevices)));
            foreach (var row in rows)
            {
                var received = Environment.TickCount64;
                var code = row.Code.Insert(4, " ");
                var source = $"{row.Authority}\n来源 IP  {row.SourceIp ?? "未知"}";
                var panel = new StackPanel { Spacing = 8 };
                panel.Children.Add(Label(code, 22, heading: true));
                panel.Children.Add(Label(source, 13, Secondary));
                panel.Children.Add(Label($"预计 {DateTime.Now.AddMilliseconds(row.ExpiresInMs):HH:mm:ss} 过期", 13, Secondary));
                var actions = new Grid { ColumnSpacing = 8 };
                actions.ColumnDefinitions.Add(new());
                actions.ColumnDefinitions.Add(new());
                var approve = ConfirmButton("允许配对", $"{source}\n请核对另一台设备上的配对码为 {code}。允许后，该设备会获得完整的所有者权限。",
                    () => Decide(true), true);
                var reject = Command("拒绝", () => Decide(false));
                Add(actions, approve, 0);
                Add(actions, reject, 1);
                panel.Children.Add(actions);
                requests.Children.Add(SurfaceCard(panel));

                async Task Decide(bool allow)
                {
                    var expired = Environment.TickCount64 - received >= row.ExpiresInMs;
                    string decision;
                    try
                    {
                        decision = expired ? "unavailable" : await service.DecideAsync(row, allow, Token);
                    }
                    catch
                    {
                        ShowRefreshFailure();
                        throw;
                    }
                    Notice(decision switch
                    {
                        "approved" => "已允许配对，请在申请设备上完成登录",
                        "denied" => "已拒绝该设备配对",
                        _ => "请求已失效或已处理，请重新核对"
                    });
                    try { RenderRequests(await service.PendingAsync(Token)); }
                    catch (Exception) when (!Token.IsCancellationRequested) { ShowRefreshFailure(); }
                }
            }
        }

        async Task RefreshDevices()
        {
            ++loginRevision;
            try
            {
                RenderConnection(await service.StatusAsync(Token));
                RenderRequests(await service.PendingAsync(Token));
                await ReadLogins();
            }
            catch (RemoteError error) when (error.Code == "remote-connection/owner-required")
            {
                timer.Stop();
                displayed = null;
                connection.Children.Clear();
                requests.Children.Clear();
                logins.Children.Clear();
                known = null;
                connection.Children.Add(Feature("\uEA18", "需要所有者权限", "请使用所有者身份登录后刷新。"));
            }
            catch
            {
                ShowRefreshFailure();
                throw;
            }
        }

        await RefreshDevices();
    }

    private async Task ShowDeviceLink(string title, string link, long? lifetimeMs = null)
    {
        Token.ThrowIfCancellationRequested();
        var text = Label(link, 14);
        text.IsTextSelectionEnabled = true;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = title,
            Content = new ScrollViewer { Content = text, MaxHeight = 240 }, CloseButtonText = "关闭"
        };
        var timer = new DispatcherTimer();
        if (lifetimeMs is long duration)
        {
            timer.Interval = TimeSpan.FromMilliseconds(duration);
            timer.Tick += (_, _) => dialog.Hide();
            timer.Start();
        }
        try { await dialog.ShowAsync(); }
        finally
        {
            timer.Stop();
            text.Text = "";
        }
    }
}
