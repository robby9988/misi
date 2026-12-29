using Misi.Native.Core.Experience;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.FeedbackNative;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private async Task FollowReading(StackPanel panel, FeedbackClient client)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var ct = lifetime.Token;
        void Stop(object sender, RoutedEventArgs args) => lifetime.Cancel();
        panel.Unloaded += Stop;
        panel.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeLoadingTaskStatus]));
        try
        {
            await using var stream = await Api.SessionStatusFollowAsync(new { }, ct);
            var ready = false;
            await foreach (var frame in stream.Reader.ReadAllAsync(ct))
            {
                if (ct.IsCancellationRequested) return;
                if (!ready && !frame.Value.GetProperty("type").ValueEquals("baseline"))
                    throw new InvalidDataException();
                var state = ReadingState.Parse(frame.Value, _session!);
                if (state == null) continue;
                ready = true;
                var action = state.Unread ? AppStrings.Current[AppStringKeys.NativeMarkAsRead] : AppStrings.Current[AppStringKeys.NativeMarkAsUnread];
                var button = ConfirmButton(action, AppStrings.Current.Format(AppStringKeys.NativeForThisTask, action), async () =>
                {
                    if (ct.IsCancellationRequested) return;
                    await client.MarkAsync(!state.Unread, state.CompletedTurn, ct);
                    var snapshot = await FirstFrame(Api.SessionStatusFollowAsync(new { }, ct));
                    if (ct.IsCancellationRequested) return;
                    var next = ReadingState.Parse(snapshot, _session!);
                    if (next == null || (state.Unread
                        ? next.ManualUnread || next.ReadTurn < state.CompletedTurn
                        : !next.ManualUnread))
                        Notice(AppStrings.Current[AppStringKeys.NativeReadStatusChangedRefreshToVerify], true);
                    else Notice(state.Unread ? AppStrings.Current.Format(AppStringKeys.NativeReadThroughTurn, state.CompletedTurn) : AppStrings.Current[AppStringKeys.NativeMarkedUnread]);
                });
                var detail = AppStrings.Current.Format(AppStringKeys.NativeReadTurnsCompleted, state.ReadTurn, state.CompletedTurn);
                if (state.Failed) detail += AppStrings.Current[AppStringKeys.NativeLastTurnFailed];
                panel.Children.Clear();
                panel.Children.Add(Feature("\uE8C3", state.Unread ? AppStrings.Current[AppStringKeys.NativeUnread] : AppStrings.Current[AppStringKeys.NativeRead], detail, button));
            }
        }
        catch (Exception) when (ct.IsCancellationRequested) { }
        catch (Exception) { Notice(AppStrings.Current[AppStringKeys.NativeCannotLoadReadStatusRefreshToRetry], true); }
        finally
        {
            panel.Unloaded -= Stop;
            if (!ct.IsCancellationRequested)
            {
                panel.Children.Clear();
                panel.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeReadStatusSyncInterruptedRefreshToRetry]));
            }
        }
    }

    private async Task InspectResult(ToolResultTarget target)
    {
        var content = Label(AppStrings.Current[AppStringKeys.NativeLoadingToolResult]);
        content.TextWrapping = TextWrapping.Wrap;
        content.IsTextSelectionEnabled = true;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = $"{target.Name} · #{target.Seq}",
            Content = new ScrollViewer { Content = content, MaxHeight = 420 }, CloseButtonText = AppStrings.Current[AppStringKeys.NativeClose],
        };
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var ct = lifetime.Token;
        async Task Observe()
        {
            try
            {
                await using var stream = await Api.ToolResultsWatchAsync(new { request = new { sessionId = _session, seq = target.Seq } }, ct);
                await foreach (var frame in stream.Reader.ReadAllAsync(ct))
                {
                    if (ct.IsCancellationRequested) return;
                    content.Text = ToolResultTarget.ReadValue(frame.Value) ?? AppStrings.Current[AppStringKeys.NativeThisTaskInstanceDidNotRetainThe];
                }
                if (!ct.IsCancellationRequested) content.Text = AppStrings.Current[AppStringKeys.NativeResultStreamEndedReopenItToCheck];
            }
            catch (Exception) when (ct.IsCancellationRequested) { }
            catch (Exception) { content.Text = AppStrings.Current[AppStringKeys.NativeCouldNotLoadTheResultCloseAnd]; }
        }
        var watch = Observe();
        try { await dialog.ShowAsync(); }
        finally
        {
            lifetime.Cancel();
            await watch;
        }
    }
}
