using Misi.Native.Core.Experience;
using Misi.Native.Core.Protocol;

namespace Misi.Native.App;

public sealed partial class MainWindow
{
    private bool _sessionWindowActive;

    internal WorkspaceItem[] ImportDestinations() => _workspaces.ToArray();
    internal Task ReloadImportedTasksAsync() => SafeLoadSessionsAsync();
    internal Task ReloadModelChoicesAsync() => SafeLoadCatalogAsync();

    internal void InsertSkill(string sessionId, string name)
    {
        if (_activeSessionId != sessionId) { ShellNotice(AppStrings.Current[AppStringKeys.NativeTaskChangedSelectTheSkillAgain]); return; }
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
                if (!_sessionWindowActive)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), ct);
                    continue;
                }
                var interval = await api.SessionTouchAsync(new { sessionId }, ct);
                await Task.Delay(Math.Max(1000, interval.GetInt32()), ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception) { if (!ct.IsCancellationRequested) ShellNotice(AppStrings.Current[AppStringKeys.NativeConnectionLostReopenTheTask]); }
    }

    private async Task WatchSessionTitlesAsync(DshApiClient api, CancellationToken ct)
    {
        try
        {
            await using var stream = await api.SessionControlAsync(new { }, ct);
            await foreach (var item in stream.Reader.ReadAllAsync(ct))
            {
                var frame = item.Value;
                if (frame.GetProperty("type").GetString() != "projection") continue;
                if (frame.GetProperty("changes").EnumerateArray().Any(change =>
                    change.GetProperty("key").GetString() is "title" or "sessionTitle"))
                    await SafeLoadSessionsAsync();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception) { if (!ct.IsCancellationRequested) ShellNotice(AppStrings.Current[AppStringKeys.NativeNameSyncInterruptedRefreshHistoryFromThe]); }
    }
}
