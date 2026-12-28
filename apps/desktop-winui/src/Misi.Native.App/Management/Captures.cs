using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Text.Json;
using Windows.Storage.Streams;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private async Task Captures()
    {
        if (!HasSession()) return;
        Line("最近 200 条消息中的设备和浏览器工具记录。截图反映执行当时的画面。");
        var page = await Api.GetSessionEventsPageAsync(_session!, ct: Token);
        var calls = new Dictionary<string, string>();
        var count = 0;
        foreach (var record in page.GetProperty("records").EnumerateArray())
        {
            if (!record.TryGetProperty("event", out var item)) continue;
            var type = Field(item, "type");
            if (type is not ("tool/call" or "tool/result")) continue;
            var data = item.GetProperty("data");
            if (type == "tool/call")
            {
                calls[Field(data, "callId")] = Field(data, "name");
                continue;
            }
            var message = data.GetProperty("message");
            var id = message.TryGetProperty("callId", out var call) ? call.GetString() : Field(message, "toolCallId");
            if (id == null || !calls.Remove(id, out var tool)) continue;
            if (!tool.StartsWith("device_", StringComparison.Ordinal) && !tool.StartsWith("browser_", StringComparison.Ordinal)) continue;
            count++;
            var failed = message.TryGetProperty("isError", out var error) && error.ValueKind == JsonValueKind.True;
            Line($"{tool} · {(failed ? "失败" : "已返回")}");
            if (!message.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array) continue;
            foreach (var part in content.EnumerateArray())
            {
                if (Field(part, "type") == "image" && part.TryGetProperty("attachment", out var attachment))
                    ActionButton("查看截图", () => Preview(attachment));
            }
        }
        if (count == 0) Line("没有匹配的操作记录");
    }

    private async Task Preview(JsonElement attachment)
    {
        var response = await Api.Rpc.CallRawAsync("session/attachment", new { request = new { sessionId = _session, attachment } }, Token);
        using var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream))
        {
            writer.WriteBytes(response.GetProperty("data").GetBytesFromBase64());
            await writer.StoreAsync();
            writer.DetachStream();
        }
        stream.Seek(0);
        var bitmap = new BitmapImage { DecodePixelWidth = Math.Min(1600, attachment.GetProperty("width").GetInt32()) };
        await bitmap.SetSourceAsync(stream);
        Token.ThrowIfCancellationRequested();
        var dialog = new ContentDialog { Title = "操作截图", XamlRoot = XamlRoot, RequestedTheme = ActualTheme,
            Content = new Image { Source = bitmap }, CloseButtonText = "关闭" };
        await dialog.ShowAsync();
    }
}
