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
        var title = Label("", 16, heading: true);
        var status = Label("", 13, Secondary);
        var panel = new StackPanel { Spacing = 8 };
        long? cursor = null;
        long? before = null;
        long latest = -1;
        long titleSeq = -1;
        Button earlier = null!;
        earlier = Command(AppStrings.Current[AppStringKeys.NativeViewEarlierRecords], ReadPage);
        Body.Children.Add(title);
        Body.Children.Add(status);
        Body.Children.Add(earlier);
        Body.Children.Add(panel);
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
            if (Token.IsCancellationRequested || !Body.Children.Contains(panel)) return;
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
                var body = Label(message.RawText);
                body.IsTextSelectionEnabled = true;
                block.Children.Add(Label(message.Role switch
                {
                    MessageRole.User => AppStrings.Current[AppStringKeys.NativeYou], MessageRole.Assistant => AppStrings.Current[AppStringKeys.NativeAssistant], _ => AppStrings.Current[AppStringKeys.NativeSystem]
                }, 13, Secondary));
                block.Children.Add(body);
            }
            if (block.Children.Count > 0) panel.Children.Insert(0, block);
            var more = page.GetProperty("hasMore").GetBoolean() && first != null && (before == null || first < before);
            before = first;
            earlier.Visibility = more ? Visibility.Visible : Visibility.Collapsed;
            status.Text = latest > cursor ? AppStrings.Current[AppStringKeys.NativeRefreshForNewRecords] : panel.Children.Count == 0 ? AppStrings.Current[AppStringKeys.NativeNoConversationsHere] : "";
        }
    }
}
