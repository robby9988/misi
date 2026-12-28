using Misi.Native.Core.Protocol;

namespace Misi.Native.Core.Devices;

public sealed record DeviceStatus(string Url, string Availability, bool LoginUrlAllowed, string Ticket);
public sealed record DevicePairing(string Id, string Code, string Authority, string? SourceIp, long ExpiresInMs);
public sealed record DeviceRequests(DevicePairing[] Requests);

/// <summary>Only the public invitation ID survives a refresh. Login links are bearer credentials.</summary>
public sealed class RemoteDevices(DshRpcClient rpc)
{
    private string? _invitationId;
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

    public async Task<DevicePairing[]> RequestsAsync(CancellationToken ct)
    {
        var pending = await rpc.CallAsync<DeviceRequests>("remoteConnection/pairingRequests", new { }, ct);
        if (pending?.Requests == null || pending.Requests.Any(row => row == null ||
            string.IsNullOrWhiteSpace(row.Id) || string.IsNullOrWhiteSpace(row.Code) ||
            string.IsNullOrWhiteSpace(row.Authority)))
            throw new InvalidDataException();
        return pending.Requests.Where(row => row.ExpiresInMs > 0).ToArray();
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

    public async Task<(string Outcome, DevicePairing[] Requests)> DecideAsync(
        DevicePairing selected, bool allow, CancellationToken ct)
    {
        // Applicants supply their own IDs and can reuse them after expiry.
        var current = await RequestsAsync(ct);
        if (!current.Any(row => row.Id == selected.Id && row.Code == selected.Code &&
            row.Authority == selected.Authority && row.SourceIp == selected.SourceIp))
            return ("unavailable", current);

        var result = await rpc.CallAsync<string>("remoteConnection/decidePairing",
            new { id = selected.Id, decision = allow ? "allow" : "deny" }, ct);
        var updated = await RequestsAsync(ct);
        if (result is not ("approved" or "denied" or "unavailable")) throw new InvalidDataException();
        return (result, updated);
    }
}
