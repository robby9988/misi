using Microsoft.UI.Xaml;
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
        var page = await Api.GetSessionEventsPageAsync(_session!, ct: Token);
        var calls = new Dictionary<string, string>();
        var list = new StackPanel { Spacing = 8 };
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
            var failed = message.TryGetProperty("isError", out var error) && error.ValueKind == JsonValueKind.True;
            var actions = new List<FrameworkElement>();
            if (message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
            {
                foreach (var part in content.EnumerateArray())
                {
                    if (Field(part, "type") == "image" && part.TryGetProperty("attachment", out var attachment))
                        actions.Add(Command("查看截图", () => Preview(attachment), primary: true));
                }
            }
            list.Children.Add(Feature(
                failed ? "\uE783" : "\uE722",
                tool,
                failed ? "执行失败" : "已返回结果",
                actions.Count > 0 ? ActionBar(actions.ToArray()) : null));
        }

        if (list.Children.Count == 0)
        {
            Body.Children.Add(EmptyCard(
                "\uE722",
                "暂无设备与浏览器操作记录",
                "最近 200 条消息中还没有设备控制或浏览器工具调用。执行电脑协助或网页操作后，记录与现场截图将归档于此。",
                "刷新记录",
                () => _ = RefreshAsync()));
            return;
        }
        Body.Children.Add(SectionTray($"近期操作记录 · {list.Children.Count} 条", "来自最近 200 条会话消息，截图反映执行当时的画面", list));
    }

    private async Task Preview(JsonElement attachment)
    {
        var response = await _management.AttachmentAsync(attachment, Token);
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
        var dialog = new ContentDialog
        {
            Title = "操作截图",
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Content = new Image { Source = bitmap },
            CloseButtonText = "关闭",
        };
        await dialog.ShowAsync();
    }
}
