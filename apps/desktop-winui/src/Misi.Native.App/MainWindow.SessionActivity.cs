using Misi.Native.Core.Experience;
using Misi.Native.Core.Protocol;

namespace Misi.Native.App;

public sealed partial class MainWindow
{
    private readonly WindowActivationGate _windowActivationGate = new();
    private SessionControlHub? _sessionControlHub;
    private DshApiClient? _sessionControlApi;

    internal WorkspaceItem[] ImportDestinations() => _workspaces.ToArray();
    internal Task ReloadImportedTasksAsync() => SafeLoadSessionsAsync();
    internal Task ReloadModelChoicesAsync() => SafeLoadCatalogAsync();

    internal void InsertSkill(string sessionId, string name)
    {
        if (_activeSessionId != sessionId) { ShellNotice(AppStrings.Current[AppStringKeys.NativeTaskChangedSelectTheSkillAgain]); return; }
        CloseTaskDrawer();
        CloseWorkspacePage();
        _promptInput.Text = "/" + name + " " + _promptInput.Text;
        _promptInput.SelectionStart = _promptInput.Text.Length;
        _promptInput.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
    }

    private async Task KeepActiveSessionAsync(DshApiClient api, string sessionId, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && sessionId == _activeSessionId)
            {
                if (!_windowActivationGate.IsActive)
                {
                    await _windowActivationGate.WaitUntilActiveAsync(ct);
                    continue;
                }
                var interval = await api.SessionTouchAsync(new { sessionId }, ct);
                await Task.Delay(Math.Max(1000, interval.GetInt32()), ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception) { if (!ct.IsCancellationRequested) ShellNotice(AppStrings.Current[AppStringKeys.NativeConnectionLostReopenTheTask]); }
    }

    private SessionControlHub EnsureSessionControlHub(DshApiClient api)
    {
        if (_sessionControlHub is null || !ReferenceEquals(_sessionControlApi, api))
        {
            var previous = _sessionControlHub;
            if (previous is not null) _ = previous.DisposeAsync();

            _sessionControlApi = api;
            _sessionControlHub = new SessionControlHub(
                api,
                onTitlesChanged: () => DispatcherQueue.TryEnqueue(() =>
                {
                    if (!_windowLifetime.IsCancellationRequested) _ = SafeLoadSessionsAsync();
                }),
                onStreamFaulted: _ => DispatcherQueue.TryEnqueue(() =>
                {
                    if (!_windowLifetime.IsCancellationRequested)
                    {
                        ShellNotice(AppStrings.Current[AppStringKeys.NativeNameSyncInterruptedRefreshHistoryFromThe]);
                    }
                }));
        }
        _sessionControlHub.EnsureStarted(_windowLifetime.Token);
        return _sessionControlHub;
    }

    private IDisposable SubscribeSessionQuestions(DshApiClient api, string sessionId)
    {
        var hub = EnsureSessionControlHub(api);
        return hub.SubscribeQuestions(sessionId, (targetSessionId, projection) =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!_windowLifetime.IsCancellationRequested) ApplyQuestions(targetSessionId, projection);
            });
        });
    }

    private async Task DisposeSessionControlHubAsync()
    {
        var hub = _sessionControlHub;
        _sessionControlHub = null;
        _sessionControlApi = null;
        if (hub is not null)
        {
            try { await hub.DisposeAsync(); }
            catch (Exception) { /* Best-effort stream teardown. */ }
        }
    }
}
