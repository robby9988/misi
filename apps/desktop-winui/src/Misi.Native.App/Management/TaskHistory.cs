using Misi.Native.Core.Experience;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.Rendering;
using System.Text.Json;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private async Task SessionHistory()
    {
        if (!HasSession()) return;
        var address = new { kind = "session", sessionId = _session };
        var title = Label("当前任务", 15, Primary, heading: true);
        var status = Label("正在读取历史记录…", 12.5, MutedText);
        var panel = new StackPanel { Spacing = 8 };
        long? cursor = null;
        long? before = null;
        long latest = -1;
        long titleSeq = -1;
        Button earlier = null!;
        earlier = Command(AppStrings.Current[AppStringKeys.NativeViewEarlierRecords], ReadPage);
        earlier.Visibility = Visibility.Collapsed;

        var summaryHeader = new Grid { ColumnSpacing = 12 };
        summaryHeader.ColumnDefinitions.Add(new());
        summaryHeader.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        summaryHeader.Children.Add(new StackPanel { Spacing = 2, Children = { title, status } });
        Add(summaryHeader, earlier, 1);
        Body.Children.Add(SurfaceCard(summaryHeader));
        Body.Children.Add(Tray(panel));

        ObserveWhileVisible(status, ct => Api.SessionObserveEventAsync(new { request = new { address } }, ct),
            frame =>
            {
                if (!frame.TryGetProperty("event", out var entry)) return;
                latest = entry.GetProperty("seq").GetInt64();
                if (latest > cursor) status.Text = AppStrings.Current[AppStringKeys.NativeRefreshForNewRecords];
            });
        ObserveWhileVisible(title, ct => Api.SessionObserveProjectionsAsync(new { request = new { sessionId = _session } }, ct), frame =>
            {
                if (!frame.TryGetProperty("changes", out var changes)) return;
                foreach (var change in changes.EnumerateArray())
                    if (Field(change, "key") == "title") SetTitle(change.GetProperty("val"), frame.GetProperty("seq").GetInt64());
            });
        var baseline = await Api.SessionProjectionsAsync(new { request = new { sessionId = _session } }, Token);
        if (baseline.ValueKind == JsonValueKind.Object && baseline.TryGetProperty("values", out var values) &&
            values.TryGetProperty("title", out var initial)) SetTitle(initial, baseline.GetProperty("asOfSeq").GetInt64());
        await ReadPage();

        void SetTitle(JsonElement value, long seq)
        {
            if (seq < titleSeq || value.ValueKind != JsonValueKind.String) return;
            titleSeq = seq;
            title.Text = value.GetString();
        }

        async Task ReadPage()
        {
            object request = before.HasValue
                ? new { address, maxMessages = 30, beforeSeq = before.Value, throughSeq = cursor }
                : new { address, maxMessages = 30 };
            var page = await Api.SessionPageAsync(new { request }, Token);
            if (Token.IsCancellationRequested || !Body.Children.Any()) return;
            cursor ??= page.GetProperty("cursor").GetInt64();
            var messages = new List<NativeConversationMessage>();
            long? first = null;
            foreach (var record in page.GetProperty("records").EnumerateArray())
            {
                var entry = record.GetProperty("event");
                first ??= entry.GetProperty("seq").GetInt64();
                TranscriptParser.ApplySessionEvent(messages, entry);
            }
            var block = new StackPanel { Spacing = 8 };
            foreach (var message in messages.Where(m => !string.IsNullOrWhiteSpace(m.RawText)))
            {
                var (roleLabel, glyph) = message.Role switch
                {
                    MessageRole.User => (AppStrings.Current[AppStringKeys.NativeYou], "\uE77B"),
                    MessageRole.Assistant => (AppStrings.Current[AppStringKeys.NativeAssistant], "\uE8BD"),
                    _ => (AppStrings.Current[AppStringKeys.NativeSystem], "\uE946"),
                };
                var body = Label(message.RawText, 13.5, Primary);
                body.IsTextSelectionEnabled = true;
                var entryCard = new StackPanel { Spacing = 6 };
                entryCard.Children.Add(new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    Children = { IconTile(glyph, 22, 11, 6), Label(roleLabel, 12.5, Secondary, heading: true) },
                });
                entryCard.Children.Add(body);
                block.Children.Add(SurfaceCard(entryCard));
            }
            if (block.Children.Count > 0) panel.Children.Insert(0, block);
            var more = page.GetProperty("hasMore").GetBoolean() && first != null && (before == null || first < before);
            before = first;
            earlier.Visibility = more ? Visibility.Visible : Visibility.Collapsed;
            if (panel.Children.Count == 0)
            {
                panel.Children.Add(EmptyCard(
                    "\uE81C",
                    AppStrings.Current[AppStringKeys.NativeNoConversationsHere],
                    "返回工作区发送首条消息后，完整任务对话记录将归档在此处。",
                    "返回工作区",
                    _close));
                status.Text = AppStrings.Current[AppStringKeys.NativeNoConversationsHere];
            }
            else
            {
                status.Text = latest > cursor
                    ? AppStrings.Current[AppStringKeys.NativeRefreshForNewRecords]
                    : "可自由划选复制任意历史消息内容";
            }
        }
    }
}
