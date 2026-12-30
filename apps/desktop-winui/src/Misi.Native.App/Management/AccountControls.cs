using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.AccountControls;
using Misi.Native.Core.Protocol;
using Misi.Native.Core.Security;
using System.Text.Json;
using Windows.System;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private async Task AccountControls()
    {
        var panel = new StackPanel { Spacing = 12 };
        Body.Children.Add(panel);
        var page = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(page.Token);
        var ct = lifetime.Token;
        panel.Unloaded += (_, _) =>
        {
            page.Cancel();
            lifetime.Dispose();
            page.Dispose();
        };
        var client = new AccountClient(Api.Rpc);

        void Invalidate(string message)
        {
            if (ct.IsCancellationRequested) return;
            panel.Children.Clear();
            panel.Children.Add(Label(message));
            lifetime.Cancel();
        }

        // Credential removal can reach account/watch before the expiry event.
        var expiry = await AccountClient.WatchExpiryAsync(Api.Mux, page.Token);
        _ = ObserveAccount(expiry, page.Token, message =>
        {
            if (page.IsCancellationRequested) return;
            panel.Children.Clear();
            panel.Children.Add(Label(message));
            page.Cancel();
        });
        var watch = await AccountClient.WatchAsync(Api.Mux, ct);
        JsonElement state;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            state = (await watch.Reader.ReadAsync(timeout.Token)).Value.GetProperty("state");
        }
        catch
        {
            await watch.DisposeAsync();
            lifetime.Cancel();
            throw;
        }
        _ = ObserveAccount(watch, ct, Invalidate);
        if (ct.IsCancellationRequested) return;
        if (state.GetProperty("status").GetString() != "credential-stored")
        {
            panel.Children.Add(EmptyCard(
                "\uE77B",
                "尚未登录 DeepSeek 账户",
                "前往个人资料登录 DeepSeek 账户或配置凭据后，可在此查看余额、活跃任务与账户通知。",
                "前往个人资料登录",
                () => _owner.OpenPreferencesFromManagement(account: true),
                "刷新状态",
                () => _ = RefreshAsync()));
            return;
        }

        async Task<T?> Read<T>(Task<T?> request, string failure) where T : class
        {
            try
            {
                var result = await request;
                if (result == null) Invalidate("账户已变更，请刷新。");
                return result;
            }
            catch (Exception error) when (error is RemoteError or HttpRequestException or JsonException)
            {
                if (!ct.IsCancellationRequested) panel.Children.Add(Label(failure));
                return null;
            }
        }

        var profile = await Read(client.ProfileAsync(ct), "无法读取个人资料，请刷新重试。");
        if (ct.IsCancellationRequested) return;
        if (profile is { Status: "ready", Value: { } user })
        {
            panel.Children.Add(Feature("\uE77B", user.Name ?? "DeepSeek 账户",
                string.Join("\n", new[] { user.Contact, user.Id }.Where(value => !string.IsNullOrEmpty(value)))));
        }
        else if (profile != null) panel.Children.Add(Label("无法读取个人资料，请刷新重试。"));

        var balance = await Read(client.BalanceAsync(ct), "无法读取余额，请刷新重试。");
        if (ct.IsCancellationRequested) return;
        if (balance is { Status: "ready", Value: { } wallets, BonusWallets: { } bonus })
        {
            static string Amounts(Wallet[] entries) => entries.Length == 0 ? "暂无" :
                string.Join("、", entries.Select(entry => $"{entry.Balance} {entry.Currency}"));
            panel.Children.Add(Feature("\uE9D2", "账户余额", $"充值余额　{Amounts(wallets)}\n赠送余额　{Amounts(bonus)}"));
        }
        else if (balance != null) panel.Children.Add(Label("无法读取余额，请刷新重试。"));

        var links = state.GetProperty("links");
        var linkButtons = new List<Microsoft.UI.Xaml.FrameworkElement>();
        void Link(string title, string field)
        {
            var validated = DesktopBoundarySecurity.ValidateExternalOpenUri(
                links.GetProperty(field).GetString(),
                requireHttps: true,
                allowLoopbackHttp: false);
            if (validated.IsValid && validated.Value is { } url)
                linkButtons.Add(Command(title, async () =>
                {
                    if (!ct.IsCancellationRequested && !await Launcher.LaunchUriAsync(url)) Notice("无法打开账户页面");
                }));
        }
        Link("查看用量", "usageUrl");
        Link("充值", "topUpUrl");
        if (linkButtons.Count > 0) panel.Children.Add(SurfaceCard(ActionBar(linkButtons.ToArray())));

        string taskStatus;
        try
        {
            taskStatus = await client.RunningAsync(ct) ? "有任务正在使用此账户" : "当前没有使用此账户的运行中任务";
        }
        catch (Exception error) when (error is RemoteError or HttpRequestException)
        {
            taskStatus = "无法获取任务状态，退出前将重新检查。";
        }
        if (ct.IsCancellationRequested) return;
        panel.Children.Add(Feature("\uE823", "账户任务", taskStatus,
            Command("退出登录", async () =>
            {
                if (!await SettingsPage.ConfirmLogoutAsync(this, client, ct)) return;
                await Settings.SignOutAsync(Token);
                await LoadAsync();
            }, destructive: true)));

        var batch = await Read(client.NotificationsAsync(ct), "无法读取账户通知，请刷新重试。");
        if (ct.IsCancellationRequested || batch == null) return;
        var notices = new StackPanel { Spacing = 8 };
        foreach (var item in batch.Notifications.Where(item => !item.Expired(DateTimeOffset.UtcNow)))
            AddAccountNotification(client, notices, item, ct, Invalidate);
        if (notices.Children.Count == 0)
            panel.Children.Add(EmptyCard("\uEA8F", "暂无账户通知", "账户安全、余额变动与服务公告将显示在此处。"));
        else panel.Children.Add(SectionTray($"账户通知 · {notices.Children.Count} 条", null, notices));
    }

    private static async Task ObserveAccount(MuxStreamHandle stream, CancellationToken ct, Action<string> invalidate)
    {
        await using var subscription = stream;
        try
        {
            await foreach (var frame in stream.Reader.ReadAllAsync(ct))
            {
                if (frame.Value.ValueKind == JsonValueKind.String && frame.Value.GetString() == "session-expired")
                    invalidate("登录已过期，请在个人资料中重新登录。");
                else if (frame.Value.ValueKind == JsonValueKind.Object &&
                    frame.Value.GetProperty("type").GetString() == "credentials-changed")
                    invalidate("账户已变更，请刷新。");
            }
            invalidate("账户状态连接已断开，请刷新。");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception) { invalidate("无法获取账户状态，请刷新。"); }
    }
}
