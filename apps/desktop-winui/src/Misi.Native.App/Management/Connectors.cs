using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.Security;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private async Task Connectors()
    {
        var list = await FirstFrame(Api.Mux.OpenStreamAsync("connectors/watchServers", new { }, Token));
        if (!list.GetProperty("available").GetBoolean()) { Line("当前配置不支持自定义服务"); return; }
        var revision = list.GetProperty("revision").GetString();
        var server = new TextBox { Header = "新服务名称" };
        var address = new TextBox { Header = "服务地址（无需认证的 HTTP 流式传输）", PlaceholderText = "https://example.com/mcp" };
        var form = new StackPanel { Spacing = 10, Children = { server, address } };
        form.Children.Add(ConfirmButton("添加并连接", "将服务写入当前配置并立即连接？", async () =>
        {
            var validatedName = DesktopBoundarySecurity.ValidateServiceDisplayName(server.Text);
            var validatedUri = DesktopBoundarySecurity.ValidateRemoteServiceUri(address.Text, allowLoopbackHttp: true);
            if (!validatedName.IsValid || validatedName.Value is not { } safeName ||
                !validatedUri.IsValid || validatedUri.Value is not { } uri)
            {
                Notice("请填写有效服务名称（不含控制字符）和 HTTPS 地址，本机回环可用 HTTP");
                return;
            }
            var draft = new
            {
                name = safeName, transport = "streamable-http", url = uri.AbsoluteUri,
                headers = Array.Empty<object>(), command = "", args = Array.Empty<string>(),
                env = Array.Empty<object>(), cwd = "", auth = "none", token = "", clientId = "", scope = "",
            };
            await Api.Rpc.CallRawAsync("connectors/saveServer", new { draft, revision }, Token);
            await LoadAsync();
        }, true));
        Body.Children.Add(SurfaceCard(form));
        if (list.GetProperty("servers").GetArrayLength() == 0)
            Body.Children.Add(Feature("\uE71B", "暂无连接器", "连接后可在 MCP 服务中检测工具。"));
        foreach (var row in list.GetProperty("servers").EnumerateArray())
        {
            var name = Field(row, "name");
            var id = row.GetProperty("id").GetString();
            var state = Field(row, "state");
            var enabled = state == "off";
            var toggle = ConfirmButton(enabled ? "开启服务" : "关闭服务", $"更改 {name} 的运行状态？", async () =>
            {
                await Api.Rpc.CallRawAsync("connectors/setServerEnabled", new { id, enabled, revision }, Token);
                await LoadAsync();
            });
            Body.Children.Add(Feature("\uE71B", name, state switch { "on" => "运行中", "off" => "已关闭", _ => "启动失败" }, toggle));
            if (!row.GetProperty("inherited").GetBoolean())
                Confirm("移除服务", $"删除 {name} 的配置及关联授权？", async () =>
                {
                    await Api.Rpc.CallRawAsync("connectors/removeServer", new { id, revision }, Token);
                    await LoadAsync();
                });
        }
    }
}
