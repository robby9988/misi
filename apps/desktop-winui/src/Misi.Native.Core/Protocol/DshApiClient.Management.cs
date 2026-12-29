using System.Text.Json;
using Misi.Native.Core.Parity;

namespace Misi.Native.Core.Protocol;

public sealed partial class DshApiClient
{
    public Task<JsonElement> A2uiListCatalogsAsync(object args, CancellationToken ct) =>
        _rpc.CallRawAsync(RemoteEndpoint.A2ui.ListCatalogs, args, ct);

    public Task<JsonElement> DeepseekChatImportLimitsAsync(object args, CancellationToken ct) =>
        _rpc.CallRawAsync(RemoteEndpoint.DeepseekChatImport.Limits, args, ct);

    public Task<MuxStreamHandle> ForgePanelChangeRequestStatesAsync(object args, CancellationToken ct) =>
        _mux.OpenStreamAsync(RemoteEndpoint.ForgePanel.ChangeRequestStates, args, ct);

    public Task<JsonElement> ForgePanelDismissAsync(object args, CancellationToken ct) =>
        _rpc.CallRawAsync(RemoteEndpoint.ForgePanel.Dismiss, args, ct);

    public Task<MuxStreamHandle> ForgePanelFollowAsync(object args, CancellationToken ct) =>
        _mux.OpenStreamAsync(RemoteEndpoint.ForgePanel.Follow, args, ct);

    public Task<JsonElement> ForgePanelRefreshAsync(object args, CancellationToken ct) =>
        _rpc.CallRawAsync(RemoteEndpoint.ForgePanel.Refresh, args, ct);

    public Task<JsonElement> ForgePanelRevisitAsync(object args, CancellationToken ct) =>
        _rpc.CallRawAsync(RemoteEndpoint.ForgePanel.Revisit, args, ct);

    public Task<JsonElement> ForgePanelTrackAsync(object args, CancellationToken ct) =>
        _rpc.CallRawAsync(RemoteEndpoint.ForgePanel.Track, args, ct);

    public Task<MuxStreamHandle> FrameForwardingEventsAsync(object args, CancellationToken ct) =>
        _mux.OpenStreamAsync(RemoteEndpoint.FrameForwarding.Events, args, ct);

    public Task<JsonElement> InsightsGetFleetAsync(object args, CancellationToken ct) =>
        _rpc.CallRawAsync(RemoteEndpoint.Insights.GetFleet, args, ct);

    public Task<MuxStreamHandle> JobFollowAsync(object args, CancellationToken ct) =>
        _mux.OpenStreamAsync(RemoteEndpoint.Job.Follow, args, ct);

    public Task<JsonElement> LiveshareSharesAuditAsync(object args, CancellationToken ct) =>
        _rpc.CallRawAsync(RemoteEndpoint.LiveshareShares.Audit, args, ct);

    public Task<JsonElement> LiveshareSharesCapabilitiesAsync(object args, CancellationToken ct) =>
        _rpc.CallRawAsync(RemoteEndpoint.LiveshareShares.Capabilities, args, ct);

    public Task<JsonElement> LiveshareSharesIdentityAsync(object args, CancellationToken ct) =>
        _rpc.CallRawAsync(RemoteEndpoint.LiveshareShares.Identity, args, ct);

    public Task<JsonElement> LiveshareSharesListAsync(object args, CancellationToken ct) =>
        _rpc.CallRawAsync(RemoteEndpoint.LiveshareShares.List, args, ct);

    public Task<JsonElement> LiveshareSharesSetCapabilitiesAsync(object args, CancellationToken ct) =>
        _rpc.CallRawAsync(RemoteEndpoint.LiveshareShares.SetCapabilities, args, ct);

    public Task<JsonElement> LiveshareSharesTestPublishAsync(object args, CancellationToken ct) =>
        _rpc.CallRawAsync(RemoteEndpoint.LiveshareShares.TestPublish, args, ct);

    public Task<JsonElement> OfficePreviewAvailabilityAsync(object args, CancellationToken ct) =>
        _rpc.CallRawAsync(RemoteEndpoint.OfficePreview.Availability, args, ct);

    public Task<MuxStreamHandle> OfficePreviewEventsAsync(object args, CancellationToken ct) =>
        _mux.OpenStreamAsync(RemoteEndpoint.OfficePreview.Events, args, ct);

    public Task<MuxStreamHandle> OfficePreviewOpenAsync(object args, CancellationToken ct) =>
        _mux.OpenStreamAsync(RemoteEndpoint.OfficePreview.Open, args, ct);

    public Task<MuxStreamHandle> OfficePreviewRetainAsync(object args, CancellationToken ct) =>
        _mux.OpenStreamAsync(RemoteEndpoint.OfficePreview.Retain, args, ct);

    public Task<JsonElement> PluginRegistryProbeFastestAsync(object args, CancellationToken ct) =>
        _rpc.CallRawAsync(RemoteEndpoint.PluginRegistryProbe.Fastest, args, ct);

    public Task<MuxStreamHandle> SessionControlAsync(object args, CancellationToken ct) =>
        _mux.OpenStreamAsync(RemoteEndpoint.Session.Control, args, ct);

    public Task<JsonElement> SessionInitializeDefaultModelAsync(object args, CancellationToken ct) =>
        _rpc.CallRawAsync(RemoteEndpoint.Session.InitializeDefaultModel, args, ct);

    public Task<MuxStreamHandle> SessionObserveEventAsync(object args, CancellationToken ct) =>
        _mux.OpenStreamAsync(RemoteEndpoint.Session.ObserveEvent, args, ct);

    public Task<MuxStreamHandle> SessionObserveProjectionsAsync(object args, CancellationToken ct) =>
        _mux.OpenStreamAsync(RemoteEndpoint.Session.ObserveProjections, args, ct);

    public Task<JsonElement> SessionPageAsync(object args, CancellationToken ct) =>
        _rpc.CallRawAsync(RemoteEndpoint.Session.Page, args, ct);

    public Task<JsonElement> SessionProjectionsAsync(object args, CancellationToken ct) =>
        _rpc.CallRawAsync(RemoteEndpoint.Session.Projections, args, ct);

    public Task<MuxStreamHandle> SessionStatusFollowAsync(object args, CancellationToken ct) =>
        _mux.OpenStreamAsync(RemoteEndpoint.SessionStatus.Follow, args, ct);

    public Task<JsonElement> SessionTouchAsync(object args, CancellationToken ct) =>
        _rpc.CallRawAsync(RemoteEndpoint.Session.Touch, args, ct);

    public Task<JsonElement> SkillsListAsync(object args, CancellationToken ct) =>
        _rpc.CallRawAsync(RemoteEndpoint.Skills.List, args, ct);

    public Task<MuxStreamHandle> TerminalWatchAsync(object args, CancellationToken ct) =>
        _mux.OpenStreamAsync(RemoteEndpoint.Terminal.Watch, args, ct);

    public Task<MuxStreamHandle> ToolResultsWatchAsync(object args, CancellationToken ct) =>
        _mux.OpenStreamAsync(RemoteEndpoint.ToolResults.Watch, args, ct);

    public Task<JsonElement> WebListProvidersAsync(object args, CancellationToken ct) =>
        _rpc.CallRawAsync(RemoteEndpoint.Web.ListProviders, args, ct);
}
