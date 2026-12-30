using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.Protocol;
using Misi.Native.Core.Security;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private async Task Connectors()
    {
        var list = await FirstFrame(_management.WatchConnectorsAsync(Token));
        if (!list.GetProperty("available").GetBoolean())
        {
            Body.Children.Add(EmptyCard(
                "\uE71B",
                "当前配置不支持自定义服务",
                "当前 Host 配置未启用连接器管理写入能力，请在配置文件中开启后刷新。"));
            return;
        }
        var revision = list.GetProperty("revision").GetString();
        var server = new TextBox { Header = "新服务名称", PlaceholderText = "例如 docs-mcp" };
        var address = new TextBox { Header = "服务地址（无需认证的 HTTP 流式传输）", PlaceholderText = "https://example.com/mcp" };
        var form = new StackPanel { Spacing = 10, Children = { server, address } };
        form.Children.Add(ActionBar(ConfirmButton("添加并连接", "将服务写入当前配置并立即连接？", async () =>
        {
            var validatedName = DesktopBoundarySecurity.ValidateServiceDisplayName(server.Text);
            var validatedUri = DesktopBoundarySecurity.ValidateRemoteServiceUri(address.Text, allowLoopbackHttp: true);
            if (!validatedName.IsValid || validatedName.Value is not { } safeName ||
                !validatedUri.IsValid || validatedUri.Value is not { } uri)
            {
                Notice("请填写有效服务名称（不含控制字符）和 HTTPS 地址，本机回环可用 HTTP");
                return;
            }
            await _management.SaveHttpServerAsync(safeName, uri.AbsoluteUri, revision, Token);
            await LoadAsync();
            await _center.RefreshServersAsync();
        }, primary: true)));
        Body.Children.Add(SectionTray("新增 HTTP MCP 连接器", "添加后，在“MCP 服务”中点击“检测工具”验证连接。", SurfaceCard(form)));

        var servers = list.GetProperty("servers");
        if (servers.GetArrayLength() == 0) return;
        var rows = new StackPanel { Spacing = 8 };
        foreach (var row in servers.EnumerateArray())
        {
            var name = Field(row, "name");
            var id = row.GetProperty("id").GetString();
            var state = Field(row, "state");
            var enabled = state == "off";
            var buttons = new List<Microsoft.UI.Xaml.FrameworkElement>
            {
                ConfirmButton(enabled ? "开启服务" : "关闭服务", $"更改 {name} 的运行状态？", async () =>
                {
                    try
                    {
                        await _management.SetServerEnabledAsync(id, enabled, revision, Token);
                    }
                    catch (RemoteError error) when (error.Code == "connectors/refused")
                    {
                        Notice($"“{name}”的开关更改未立即生效。请退出并重新打开 Misi，核对服务状态后再操作。");
                        return;
                    }
                    catch (RemoteError error) when (error.Code == "connectors/conflict")
                    {
                        Notice("连接器列表已更改，请刷新后再操作。", true);
                        return;
                    }
                    await LoadAsync();
                    await _center.RefreshServersAsync();
                }, primary: enabled),
            };
            if (!row.GetProperty("inherited").GetBoolean())
            {
                buttons.Add(ConfirmButton("移除服务", $"删除 {name} 的配置及关联授权？", async () =>
                {
                    await _management.RemoveServerAsync(id, revision, Token);
                    await LoadAsync();
                    await _center.RefreshServersAsync();
                }, destructive: true));
            }
            rows.Children.Add(Feature("\uE71B", name, state switch { "on" => "已开启", "off" => "已关闭", _ => "启动失败" }, ActionBar(buttons.ToArray()), state == "on"));
        }
        Body.Children.Add(SectionTray($"已配置连接器 · {servers.GetArrayLength()} 项", null, rows));
    }
}
