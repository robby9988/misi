using Misi.Native.Core.Experience;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.Security;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private async Task Terminals()
    {

        if (!HasSession()) return;
        var rows = await _management.TerminalsAsync(Token);
        var open = Command("打开任务终端", () => { _openTerminal(null); return Task.CompletedTask; }, true);
        Body.Children.Add(Feature("\uE756", "本机终端", $"当前任务 · {rows.GetArrayLength()} 个终端", open, true));
        var changes = new TextBlock { TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap };
        Body.Children.Add(changes);
        ObserveWhileVisible(changes, ct => Api.TerminalWatchAsync(new { sessionId = _session }, ct),
            current => changes.Text = current.GetRawText() == rows.GetRawText()
                ? "" : AppStrings.Current.Format(AppStringKeys.NativeTerminalCountChangedToRefreshTheList, current.GetArrayLength()));
        foreach (var row in rows.EnumerateArray())
        {
            var id = row.GetProperty("id").GetString();
            var title = new TextBox { Header = $"{Field(row, "state")} · {Field(row.GetProperty("shell"), "name")}",
                Text = Field(row, "title") };
            Body.Children.Add(title);
            ActionButton("重命名", async () =>
            {
                if (string.IsNullOrWhiteSpace(title.Text)) { Notice("请输入终端名称"); return; }
                await _management.RenameTerminalAsync(id, title.Text.Trim(), Token);
                await LoadAsync();
            });
        }
        var shells = await _management.ShellsAsync(Token);
        Body.Children.Add(Label("选择启动环境", 17, heading: true));
        Body.Children.Add(Label("首次创建时使用所选环境，已有终端将继续运行。", 13, Secondary));
        foreach (var shell in shells.EnumerateArray())
        {
            var path = shell.GetProperty("path").GetString();
            var name = Field(shell, "name");
            var launch = Command("打开", () =>
            {
                _openTerminal(path);
                return Task.CompletedTask;
            });
            Body.Children.Add(Feature("\uE943", name, path ?? "", launch));
        }
    }

    private async Task Shares()
    {
        var list = await _management.SharesAsync(Token);
        var relay = await _management.RelayAsync(Token);
        var saved = relay.TryGetProperty("effective", out var effective) ? effective.GetString() : null;
        var address = new TextBox { Header = "分享中继地址", Text = saved ?? "", PlaceholderText = "https://relay.example.com" };
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(address);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        actions.Children.Add(ConfirmButton("保存地址", "新分享将使用此中继。留空会清除已保存的地址。", async () =>
        {
            var value = address.Text.Trim();
            if (value.Length > 0 && !DesktopBoundarySecurity.ValidateRemoteServiceUri(value, allowLoopbackHttp: true).IsValid)
            {
                Notice("请使用 HTTPS 地址或本机回环地址");
                return;
            }
            await _management.SetRelayAsync(value.Length == 0 ? null : value, Token);
            await LoadAsync();
        }));
        if (saved != null)
            actions.Children.Add(Command("测试已保存地址", async () =>
            {
                var state = await _management.TestRelayAsync(Token);
                Notice(state.GetProperty("ok").GetBoolean() ? "中继连接正常" : "连接未通过，请检查中继地址");
            }));
        panel.Children.Add(actions);
        Body.Children.Add(SurfaceCard(panel));
        if (saved != null)
        {
            ActionButton(AppStrings.Current[AppStringKeys.NativeCheckSharingIdentity], async () =>
            {
                var identity = await Api.LiveshareSharesIdentityAsync(new { request = new { relay = saved } }, Token);
                Notice(Field(identity, "state") switch
                {
                    "verified" => AppStrings.Current[AppStringKeys.NativeIdentityVerified] + Field(identity, "displayName"),
                    "expired" => AppStrings.Current[AppStringKeys.NativeSignInExpired],
                    "relay-unsupported" => AppStrings.Current[AppStringKeys.NativeThisRelayDoesNotSupportAuthentication],
                    _ => AppStrings.Current[AppStringKeys.NativeIdentityUnverified]
                });
            });
            if (_session != null)
                ActionButton(AppStrings.Current[AppStringKeys.NativeCheckTaskSharingPermissions], async () =>
                {
                    var result = await Api.LiveshareSharesTestPublishAsync(new { request = new { sessionId = _session } }, Token);
                    Notice(result.GetProperty("ok").GetBoolean() ? AppStrings.Current[AppStringKeys.NativeSharingAllowed] : AppStrings.Current[AppStringKeys.NativeCheckTheRelayAndAccountPermissions]);
                });
        }
        if (_session != null && saved != null)
            Confirm("分享当前任务", "创建一小时有效的只读链接。持有链接的人可查看本任务内容。", async () =>
            {
                await _management.CreateShareAsync(Token);
                await LoadAsync();
            });
        var shares = list.GetProperty("shares");
        if (saved == null) Body.Children.Add(Feature("\uE968", "设置分享中继", "保存可用的中继地址后即可创建分享。"));
        else if (shares.GetArrayLength() == 0)
            Body.Children.Add(Feature("\uE72D", "没有进行中的分享", "新链接默认只读，有效期一小时。"));
        foreach (var share in shares.EnumerateArray())
        {
            var shareId = share.GetProperty("shareId").GetString();
            var title = Field(share, "sessionTitle");
            var writable = Field(share, "sessionMode") == "write";
            var fork = share.GetProperty("allowsFork").GetBoolean();
            var sessions = share.GetProperty("sessionIds");
            Body.Children.Add(Feature("\uE72D", title, $"{(writable ? "可编辑" : "只读")} · {(fork ? "允许分支" : "禁止分支")}"));
            if (_session != null && !sessions.EnumerateArray().Any(item => item.GetString() == _session))
                Confirm("加入当前任务", $"将当前任务加入“{title}”？原有访问者也能访问当前任务。", async () =>
                {
                    await _management.AddSessionAsync(shareId, Token);
                    await LoadAsync();
                });
            ActionButton(AppStrings.Current[AppStringKeys.NativeAccessHistory], async () =>
            {
                var audit = await Api.LiveshareSharesAuditAsync(new { request = new { shareId } }, Token);
                var rows = new StackPanel { Spacing = 8 };
                foreach (var entry in audit.GetProperty("events").EnumerateArray())
                    rows.Children.Add(Label($"{Field(entry, "createdAt")}  {Field(entry, "actor")}  {Field(entry, "action")}"));
                if (rows.Children.Count == 0) rows.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeNoRecords]));
                await new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = ActualTheme,
                    Title = title, CloseButtonText = AppStrings.Current[AppStringKeys.NativeClose], Content = new ScrollViewer { Content = rows, MaxHeight = 380 } }.ShowAsync();
            });
            ActionButton(AppStrings.Current[AppStringKeys.NativeGuestPluginPermissions], () => EditViewerAccess(share));
            ActionButton("查看链接", async () =>
            {
                var dialog = new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = ActualTheme,
                    Title = title, CloseButtonText = "关闭", Content = new TextBox { Text = Field(share, "link"), IsReadOnly = true } };
                await dialog.ShowAsync();
            });
            Confirm(writable ? "改为只读" : "允许编辑", $"更改“{title}”所有访问者的编辑权限？", async () =>
            {
                await _management.SetShareModeAsync(shareId, writable ? "view" : "write", Token);
                await LoadAsync();
            });
            Confirm(fork ? "禁止分支" : "允许分支", $"更改“{title}”所有访问者的分支权限？", async () =>
            {
                await _management.SetShareForkAsync(shareId, !fork, Token);
                await LoadAsync();
            });
            if (!share.GetProperty("online").GetBoolean())
                ActionButton("重新连接", async () =>
                {
                    await _management.ReconnectShareAsync(shareId, Token);
                    await LoadAsync();
                });
            Confirm("停止分享", $"停止分享“{title}”？", async () =>
            {
                var result = await _management.StopShareAsync(shareId, Token);
                if (Field(result, "relay") == "unreachable") Notice("中继暂时不可达，远端撤销尚未确认");
                await LoadAsync();
            });
        }
    }
}
