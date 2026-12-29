using System.Globalization;
using Misi.Native.Core.Parity;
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
        rpc.CallAsync<ProfileResult>(RemoteEndpoint.Account.GetProfile, new { client = Client }, ct);

    public Task<BalanceResult?> BalanceAsync(CancellationToken ct) =>
        rpc.CallAsync<BalanceResult>(RemoteEndpoint.Account.GetBalance, new { client = Client }, ct);

    public async Task<bool> RunningAsync(CancellationToken ct) =>
        (await rpc.CallRawAsync(RemoteEndpoint.Account.HasRunningAccountTasks, new { }, ct)).GetBoolean();

    public Task<NotificationBatch?> NotificationsAsync(CancellationToken ct) =>
        rpc.CallAsync<NotificationBatch>(RemoteEndpoint.Account.GetNotifications, new { client = Client }, ct);

    public async Task<AccountNotification?> ContentAsync(string id, CancellationToken ct)
    {
        var item = await rpc.CallAsync<AccountNotification>(RemoteEndpoint.Account.GetNotificationContent, new { id, client = Client }, ct);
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
        return rpc.CallAsync<bool>(RemoteEndpoint.Account.ReportNotificationEvent, new { id, @event = name, client = Client }, ct);
    }

    public static Task<MuxStreamHandle> WatchAsync(RemoteMuxClient mux, CancellationToken ct) =>
        mux.OpenStreamAsync(RemoteEndpoint.Account.Watch, new { }, ct);

    public static Task<MuxStreamHandle> WatchExpiryAsync(RemoteMuxClient mux, CancellationToken ct) =>
        mux.OpenStreamAsync(RemoteEndpoint.Account.WatchExpiry, new { }, ct);
}
