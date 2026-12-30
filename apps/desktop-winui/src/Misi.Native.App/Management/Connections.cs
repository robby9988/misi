using Misi.Native.Core.Experience;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.Security;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private async Task Terminals()
    {
        if (!HasSession()) return;
        var rows = await _management.TerminalsAsync(Token);
        var open = Command("打开任务终端", () => { _openTerminal(null); return Task.CompletedTask; }, primary: true);
        Body.Children.Add(Feature("\uE756", "本机终端", $"当前任务 · {rows.GetArrayLength()} 个终端", open, true));
        var changes = Label("", 12.5, Amber);
        Body.Children.Add(changes);
        ObserveWhileVisible(changes, ct => Api.TerminalWatchAsync(new { sessionId = _session }, ct),
            current => changes.Text = current.GetRawText() == rows.GetRawText()
                ? "" : AppStrings.Current.Format(AppStringKeys.NativeTerminalCountChangedToRefreshTheList, current.GetArrayLength()));

        if (rows.GetArrayLength() > 0)
        {
            var termList = new StackPanel { Spacing = 8 };
            foreach (var row in rows.EnumerateArray())
            {
                var id = row.GetProperty("id").GetString();
                var title = new TextBox
                {
                    Header = $"{Field(row, "state")} · {Field(row.GetProperty("shell"), "name")}",
                    Text = Field(row, "title"),
                };
                var rename = Command("重命名", async () =>
                {
                    if (string.IsNullOrWhiteSpace(title.Text)) { Notice("请输入终端名称"); return; }
                    await _management.RenameTerminalAsync(id, title.Text.Trim(), Token);
                    await LoadAsync();
                });
                termList.Children.Add(SurfaceCard(new StackPanel { Spacing = 8, Children = { title, ActionBar(rename) } }));
            }
            Body.Children.Add(SectionTray($"已打开终端 · {rows.GetArrayLength()} 个", null, termList));
        }

        var shells = await _management.ShellsAsync(Token);
        var shellCards = new StackPanel { Spacing = 8 };
        foreach (var shell in shells.EnumerateArray())
        {
            var path = shell.GetProperty("path").GetString();
            var name = Field(shell, "name");
            var launch = Command("打开", () =>
            {
                _openTerminal(path);
                return Task.CompletedTask;
            });
            shellCards.Children.Add(Feature("\uE943", name, path ?? "", launch));
        }
        Body.Children.Add(SectionTray("选择启动环境", "首次创建时使用所选环境，已有终端将继续运行。", shellCards));
    }

    private async Task Shares()
    {
        var list = await _management.SharesAsync(Token);
        var relay = await _management.RelayAsync(Token);
        var saved = relay.TryGetProperty("effective", out var effective) ? effective.GetString() : null;
        var address = new TextBox { Header = "分享中继地址", Text = saved ?? "", PlaceholderText = "https://relay.example.com" };
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(address);
        var relayActions = new List<FrameworkElement>
        {
            ConfirmButton("保存地址", "新分享将使用此中继。留空会清除已保存的地址。", async () =>
            {
                var value = address.Text.Trim();
                if (value.Length > 0 && !DesktopBoundarySecurity.ValidateRemoteServiceUri(value, allowLoopbackHttp: true).IsValid)
                {
                    Notice("请使用 HTTPS 地址或本机回环地址");
                    return;
                }
                await _management.SetRelayAsync(value.Length == 0 ? null : value, Token);
                await LoadAsync();
            }, primary: true),
        };
        if (saved != null)
        {
            relayActions.Add(Command("测试已保存地址", async () =>
            {
                var state = await _management.TestRelayAsync(Token);
                Notice(state.GetProperty("ok").GetBoolean() ? "地址可访问。分享前请检查当前任务的分享权限。" : "地址无法访问，请检查中继地址和网络。");
            }));
            relayActions.Add(Command(AppStrings.Current[AppStringKeys.NativeCheckSharingIdentity], async () =>
            {
                var identity = await Api.LiveshareSharesIdentityAsync(new { request = new { relay = saved } }, Token);
                Notice(Field(identity, "state") switch
                {
                    "verified" => AppStrings.Current[AppStringKeys.NativeIdentityVerified] + Field(identity, "displayName"),
                    "expired" => AppStrings.Current[AppStringKeys.NativeSignInExpired],
                    "relay-unsupported" => AppStrings.Current[AppStringKeys.NativeThisRelayDoesNotSupportAuthentication],
                    _ => AppStrings.Current[AppStringKeys.NativeIdentityUnverified]
                });
            }));
            if (_session != null)
            {
                relayActions.Add(Command(AppStrings.Current[AppStringKeys.NativeCheckTaskSharingPermissions], async () =>
                {
                    var result = await Api.LiveshareSharesTestPublishAsync(new { request = new { sessionId = _session } }, Token);
                    Notice(result.GetProperty("ok").GetBoolean() ? AppStrings.Current[AppStringKeys.NativeSharingAllowed] : AppStrings.Current[AppStringKeys.NativeCheckTheRelayAndAccountPermissions]);
                }));
                relayActions.Add(ConfirmButton("分享当前任务", "创建一小时有效的只读链接。持有链接的人可查看本任务内容。", async () =>
                {
                    await _management.CreateShareAsync(Token);
                    await LoadAsync();
                }, primary: true));
            }
        }
        panel.Children.Add(ActionBar(relayActions.ToArray()));
        Body.Children.Add(SectionTray("中继配置与发布检查", "配置中继地址后可创建一小时有效的只读任务链接", SurfaceCard(panel)));

        var shares = list.GetProperty("shares");
        if (saved == null)
        {
            Body.Children.Add(EmptyCard("\uE968", "请先设置分享中继", "在上方保存可用的 HTTPS 或回环中继地址后即可创建和管理任务分享。"));
            return;
        }
        if (shares.GetArrayLength() == 0)
        {
            Body.Children.Add(EmptyCard("\uE72D", "没有进行中的分享", "新链接默认只读、有效期一小时，可随时调整权限或停止分享。"));
            return;
        }

        var shareCards = new StackPanel { Spacing = 10 };
        foreach (var share in shares.EnumerateArray())
        {
            var shareId = share.GetProperty("shareId").GetString();
            var title = Field(share, "sessionTitle");
            var writable = Field(share, "sessionMode") == "write";
            var fork = share.GetProperty("allowsFork").GetBoolean();
            var online = share.GetProperty("online").GetBoolean();
            var sessions = share.GetProperty("sessionIds");
            var shareBody = new StackPanel { Spacing = 10 };
            shareBody.Children.Add(Feature("\uE72D", title, $"{(online ? "在线" : "已离线")} · {(writable ? "可编辑" : "只读")} · {(fork ? "允许分支" : "禁止分支")}", selected: online));
            var buttons = new List<FrameworkElement>
            {
                Command("查看链接", async () =>
                {
                    var dialog = new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = ActualTheme,
                        Title = title, CloseButtonText = "关闭", Content = new TextBox { Text = Field(share, "link"), IsReadOnly = true } };
                    await dialog.ShowAsync();
                }, primary: true),
                Command(AppStrings.Current[AppStringKeys.NativeAccessHistory], async () =>
                {
                    var audit = await Api.LiveshareSharesAuditAsync(new { request = new { shareId } }, Token);
                    var rows = new StackPanel { Spacing = 8 };
                    foreach (var entry in audit.GetProperty("events").EnumerateArray())
                        rows.Children.Add(Label($"{Field(entry, "createdAt")}  {Field(entry, "actor")}  {Field(entry, "action")}"));
                    if (rows.Children.Count == 0) rows.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeNoRecords]));
                    await new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = ActualTheme,
                        Title = title, CloseButtonText = AppStrings.Current[AppStringKeys.NativeClose], Content = new ScrollViewer { Content = rows, MaxHeight = 380 } }.ShowAsync();
                }),
                Command(AppStrings.Current[AppStringKeys.NativeGuestPluginPermissions], () => EditViewerAccess(share)),
                ConfirmButton(writable ? "改为只读" : "允许编辑", $"更改“{title}”所有访问者的编辑权限？", async () =>
                {
                    await _management.SetShareModeAsync(shareId, writable ? "view" : "write", Token);
                    await LoadAsync();
                }),
                ConfirmButton(fork ? "禁止分支" : "允许分支", $"更改“{title}”所有访问者的分支权限？", async () =>
                {
                    await _management.SetShareForkAsync(shareId, !fork, Token);
                    await LoadAsync();
                }),
            };
            if (_session != null && !sessions.EnumerateArray().Any(item => item.GetString() == _session))
                buttons.Add(ConfirmButton("加入当前任务", $"将当前任务加入“{title}”？原有访问者也能访问当前任务。", async () =>
                {
                    await _management.AddSessionAsync(shareId, Token);
                    await LoadAsync();
                }));
            if (!online)
                buttons.Add(Command("重新连接", async () =>
                {
                    await _management.ReconnectShareAsync(shareId, Token);
                    await LoadAsync();
                }));
            buttons.Add(ConfirmButton("停止分享", $"停止分享“{title}”？", async () =>
            {
                var result = await _management.StopShareAsync(shareId, Token);
                if (Field(result, "relay") == "unreachable") Notice("中继暂时不可达，远端撤销尚未确认");
                await LoadAsync();
            }, destructive: true));
            shareBody.Children.Add(ActionBar(buttons.ToArray()));
            shareCards.Children.Add(SurfaceCard(shareBody));
        }
        Body.Children.Add(SectionTray($"进行中的分享 · {shares.GetArrayLength()} 项", null, shareCards));
    }
}
