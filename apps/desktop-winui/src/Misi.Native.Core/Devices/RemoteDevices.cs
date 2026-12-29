using Misi.Native.Core.Protocol;

namespace Misi.Native.Core.Devices;

public sealed record DeviceStatus(string Url, string Availability, bool LoginUrlAllowed, string Ticket);
public sealed record DevicePairing(string Id, string Code, string Authority, string? SourceIp, long ExpiresInMs)
{
    public bool Matches(DevicePairing other) => Id == other.Id && Code == other.Code &&
        Authority == other.Authority && SourceIp == other.SourceIp;

    public override string ToString() => nameof(DevicePairing);
}
public sealed record DeviceRequests(DevicePairing[] Requests, int PollIntervalMs);
public sealed record BrowserLogin(string Id, string Authority, string Browser, long IssuedAt, long ExpiresAt, bool Current);

/// <summary>Only the public invitation ID survives a refresh. Login links are bearer credentials.</summary>
public sealed class RemoteDevices(DshRpcClient rpc)
{
    private string? _invitationId;

    public async Task<BrowserLogin[]> LoginsAsync(CancellationToken ct)
    {
        var logins = await rpc.CallAsync<BrowserLogin[]>("remoteConnection/browserSessions", new { }, ct);
        if (logins == null || logins.Any(login => login == null || string.IsNullOrWhiteSpace(login.Id) ||
            string.IsNullOrWhiteSpace(login.Authority) || string.IsNullOrWhiteSpace(login.Browser) ||
            login.IssuedAt < 0 || login.ExpiresAt <= login.IssuedAt || login.ExpiresAt > 253402300799999L))
            throw new InvalidDataException();
        return logins;
    }

    public async Task<bool> RevokeAsync(BrowserLogin login, CancellationToken ct)
    {
        if (login.Current) throw new InvalidOperationException();
        var result = await rpc.CallRawAsync("remoteConnection/revokeBrowserSession", new { id = login.Id }, ct);
        return result.GetBoolean();
    }
    private sealed record Invitation(string Id, string Url, long LifetimeMs)
    {
        public override string ToString() => nameof(Invitation);
    }

    public async Task<DeviceStatus> StatusAsync(CancellationToken ct)
    {
        var status = await rpc.CallAsync<DeviceStatus>("remoteConnection/status", new { id = _invitationId }, ct);
        if (status is null || string.IsNullOrWhiteSpace(status.Url) ||
            status.Availability is not ("available" or "unreachable-host" or "untrusted-host") ||
            status.Ticket is not ("none" or "pending" or "used" or "expired" or "cancelled" or "replaced"))
            throw new InvalidDataException();
        return status;
    }

    public async Task<DeviceRequests> PendingAsync(CancellationToken ct)
    {
        var pending = await rpc.CallAsync<DeviceRequests>("remoteConnection/pairingRequests", new { }, ct);
        if (pending?.Requests == null || pending.PollIntervalMs <= 0 || pending.Requests.Any(row => row == null ||
            string.IsNullOrWhiteSpace(row.Id) || row.Code is not { Length: 8 } ||
            row.Code.Any(c => !"23456789ABCDEFGHJKLMNPQRSTUVWXYZ".Contains(c)) ||
            string.IsNullOrWhiteSpace(row.Authority)))
            throw new InvalidDataException();
        return pending with { Requests = pending.Requests.Where(row => row.ExpiresInMs > 0).ToArray() };
    }

    public async Task<string> LoginUrlAsync(CancellationToken ct) =>
        await rpc.CallAsync<string>("remoteConnection/loginUrl", new { }, ct) ?? throw new InvalidDataException();

    public async Task<(DeviceStatus Status, string? Link, long LifetimeMs)> CreateAsync(CancellationToken ct)
    {
        var started = Environment.TickCount64;
        var invitation = await rpc.CallAsync<Invitation>("remoteConnection/create", new { }, ct);
        if (invitation == null || string.IsNullOrWhiteSpace(invitation.Id)) throw new InvalidDataException();
        _invitationId = invitation.Id;
        var status = await StatusAsync(ct);
        var remaining = invitation.LifetimeMs - (Environment.TickCount64 - started);
        return (status, status.Ticket == "pending" && remaining > 0 ? invitation.Url : null, remaining);
    }

    public async Task<DeviceStatus> CancelAsync(CancellationToken ct)
    {
        var id = _invitationId ?? throw new InvalidOperationException();
        await rpc.CallRawAsync("remoteConnection/cancel", new { id }, ct);
        return await StatusAsync(ct);
    }

    public async Task<string> DecideAsync(
        DevicePairing selected, bool allow, CancellationToken ct)
    {
        // Applicants supply their own IDs and can reuse them after expiry.
        var current = await PendingAsync(ct);
        if (!current.Requests.Any(selected.Matches)) return "unavailable";

        var result = await rpc.CallAsync<string>("remoteConnection/decidePairing",
            new { id = selected.Id, decision = allow ? "allow" : "deny" }, ct);
        if (result is not ("approved" or "denied" or "unavailable")) throw new InvalidDataException();
        return result;
    }
}
