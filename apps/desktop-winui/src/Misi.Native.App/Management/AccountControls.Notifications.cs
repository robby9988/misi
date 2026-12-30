using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.AccountControls;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private void AddAccountNotification(AccountClient client, StackPanel notices, AccountNotification item,
        CancellationToken ct, Action<string> invalidate)
    {
        var content = new StackPanel { Spacing = 8 };
        var card = SurfaceCard(content);
        notices.Children.Add(card);
        var expiry = new DispatcherTimer();
        expiry.Tick += (_, _) => ScheduleExpiry();
        card.Unloaded += (_, _) => expiry.Stop();

        void ScheduleExpiry()
        {
            expiry.Stop();
            if (ct.IsCancellationRequested || item.DisplayUntil is not { } deadline) return;
            var remaining = deadline - DateTimeOffset.UtcNow;
            if (remaining <= TimeSpan.Zero) { Remove(); return; }
            expiry.Interval = remaining > TimeSpan.FromDays(1) ? TimeSpan.FromDays(1) : remaining;
            expiry.Start();
        }

        void Remove()
        {
            expiry.Stop();
            if (!notices.Children.Contains(card)) return;
            notices.Children.Remove(card);
            if (notices.Children.Count == 0) notices.Children.Add(Label("暂无通知"));
        }

        async Task Report(NotificationEvent interaction)
        {
            if (ct.IsCancellationRequested || item.Expired(DateTimeOffset.UtcNow))
            {
                Remove();
                return;
            }
            var accepted = await client.ReportAsync(item.Id, interaction, ct);
            if (ct.IsCancellationRequested) return;
            if (!accepted) invalidate("账户已变更，请刷新。");
            else if (interaction == NotificationEvent.Dismissed) Remove();
            else if (interaction == NotificationEvent.Clicked) StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0 });
        }

        async Task Show()
        {
            if (item.Expired(DateTimeOffset.UtcNow)) { Remove(); return; }
            var detail = await client.ContentAsync(item.Id, ct);
            if (ct.IsCancellationRequested || !notices.Children.Contains(card)) return;
            if (detail == null) { invalidate("账户已变更，请刷新。"); return; }
            item = detail;
            if (item.Expired(DateTimeOffset.UtcNow)) { Remove(); return; }
            ScheduleExpiry();
            content.Children.Clear();
            content.Children.Add(Label(item.Title, 15, heading: true));
            var body = Label(item.Body);
            body.IsTextSelectionEnabled = true;
            body.Loaded += Displayed;
            content.Children.Add(body);
            foreach (var action in item.Actions)
            {
                if (action.Target.Type == "dismiss")
                    content.Children.Add(Command(action.Label, () => Report(NotificationEvent.Dismissed), action.Style == "primary"));
                else if (action.Target is { Type: "app_route", Name: "account" })
                    content.Children.Add(Command(action.Label, () => Report(NotificationEvent.Clicked), action.Style == "primary"));
            }
            if (!item.Actions.Any(action => action.Target.Type == "dismiss"))
                content.Children.Add(Command("关闭通知", () => Report(NotificationEvent.Dismissed)));
        }

        async void Displayed(object sender, RoutedEventArgs args)
        {
            ((TextBlock)sender).Loaded -= Displayed;
            try { await Report(NotificationEvent.Displayed); }
            catch (Exception)
            {
                if (!ct.IsCancellationRequested) content.Children.Add(Label("通知显示状态未能同步。"));
            }
        }

        content.Children.Add(Label(item.Title, 15, heading: true));
        content.Children.Add(Label(item.CreatedAt.ToLocalTime().ToString("g"), 13, Secondary));
        content.Children.Add(Command("查看通知", Show));
        ScheduleExpiry();
    }
}
