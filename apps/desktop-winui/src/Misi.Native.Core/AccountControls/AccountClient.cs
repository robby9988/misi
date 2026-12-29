using System.Globalization;
using Misi.Native.Core.Protocol;

namespace Misi.Native.Core.AccountControls;

public sealed record AccountProfile(string? Id, string? Name, string? Contact, string? AvatarUrl);
public sealed record ProfileResult(string Status, AccountProfile? Value);
public sealed record Wallet(string Currency, string Balance);
public sealed record BalanceResult(string Status, Wallet[]? Value, Wallet[]? BonusWallets);
public sealed record NotificationBatch(double NextPollAfterSeconds, AccountNotification[] Notifications);
public sealed record NotificationTarget(string Type, string? Name);
public sealed record NotificationAction(string Label, string Style, NotificationTarget Target);

public sealed record AccountNotification(string Id, DateTimeOffset CreatedAt, DateTimeOffset? DisplayUntil,
    string Title, string Body, NotificationAction[] Actions)
{
    public bool Expired(DateTimeOffset now) => DisplayUntil <= now;
}

public enum NotificationEvent { Displayed, Clicked, Dismissed }

/// <summary>Null details or rejected events invalidate the displayed account grant.</summary>
public sealed class AccountClient(DshRpcClient rpc)
{
    private static object Client => new
    {
        version = typeof(AccountClient).Assembly.GetName().Version!.ToString(3),
        locale = CultureInfo.CurrentUICulture.Name,
        timezoneOffsetSeconds = (int)DateTimeOffset.Now.Offset.TotalSeconds,
    };

    public Task<ProfileResult?> ProfileAsync(CancellationToken ct) =>
        rpc.CallAsync<ProfileResult>("account/getProfile", new { client = Client }, ct);

    public Task<BalanceResult?> BalanceAsync(CancellationToken ct) =>
        rpc.CallAsync<BalanceResult>("account/getBalance", new { client = Client }, ct);

    public async Task<bool> RunningAsync(CancellationToken ct) =>
        (await rpc.CallRawAsync("account/hasRunningAccountTasks", new { }, ct)).GetBoolean();

    public Task<NotificationBatch?> NotificationsAsync(CancellationToken ct) =>
        rpc.CallAsync<NotificationBatch>("account/getNotifications", new { client = Client }, ct);

    public async Task<AccountNotification?> ContentAsync(string id, CancellationToken ct)
    {
        var item = await rpc.CallAsync<AccountNotification>("account/getNotificationContent", new { id, client = Client }, ct);
        if (item != null && item.Id != id) throw new InvalidDataException("Unexpected notification ID.");
        return item;
    }

    public Task<bool> ReportAsync(string id, NotificationEvent interaction, CancellationToken ct)
    {
        var name = interaction switch
        {
            NotificationEvent.Displayed => "displayed",
            NotificationEvent.Clicked => "cta_clicked",
            NotificationEvent.Dismissed => "dismissed",
            _ => throw new ArgumentOutOfRangeException(nameof(interaction)),
        };
        return rpc.CallAsync<bool>("account/reportNotificationEvent", new { id, @event = name, client = Client }, ct);
    }

    public static Task<MuxStreamHandle> WatchExpiryAsync(RemoteMuxClient mux, CancellationToken ct) =>
        mux.OpenStreamAsync("account/watchExpiry", new { }, ct);
}
