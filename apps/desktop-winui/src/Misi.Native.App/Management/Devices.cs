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

        void RenderRequests(DevicePairing[] rows)
        {
            requests.Children.Clear();
            requests.Children.Add(Feature("\uE8CC", rows.Length == 0 ? "暂无待处理请求" : $"待处理请求（{rows.Length}）",
                "在另一台设备的登录页发起配对，然后刷新并核对两端的配对码。",
                Command("刷新状态", RefreshDevices)));
            foreach (var row in rows)
            {
                var received = Environment.TickCount64;
                var code = row.Code.Length == 8 ? row.Code.Insert(4, " ") : row.Code;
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
                    if (Environment.TickCount64 - received >= row.ExpiresInMs)
                    {
                        RenderRequests(await service.RequestsAsync(Token));
                        Notice("配对码已过期，请重新核对");
                        return;
                    }
                    var decision = await service.DecideAsync(row, allow, Token);
                    RenderRequests(decision.Requests);
                    Notice(decision.Outcome switch
                    {
                        "approved" => "已允许该设备配对",
                        "denied" => "已拒绝该设备配对",
                        _ => "请求已失效或已处理，请重新核对"
                    });
                }
            }
        }

        async Task RefreshDevices()
        {
            try
            {
                RenderConnection(await service.StatusAsync(Token));
                RenderRequests(await service.RequestsAsync(Token));
            }
            catch (RemoteError error) when (error.Code == "remote-connection/owner-required")
            {
                connection.Children.Clear();
                requests.Children.Clear();
                connection.Children.Add(Feature("\uEA18", "需要所有者权限", "请使用所有者身份登录后刷新。"));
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
