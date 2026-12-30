using Misi.Native.Core.Experience;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.ForgeChanges;
using Misi.Native.Core.Protocol;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private async Task ForgeChanges()
    {
        if (!HasSession()) return;
        var sessionId = _session!;
        var link = new TextBox { Header = AppStrings.Current[AppStringKeys.NativeChangeRequestUrl], PlaceholderText = "https://…" };
        var requests = new StackPanel { Spacing = 12 };
        var details = new StackPanel { Spacing = 10 };
        var states = new StackPanel { Spacing = 6 };
        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var ct = lifetime.Token;
        void Stop(object sender, RoutedEventArgs args) => lifetime.Cancel();
        requests.Unloaded += Stop;
        string? selected = null;
        string? selectedHead = null;
        var connected = false;

        Task Refresh() => Api.ForgePanelRefreshAsync(new { sessionId }, ct);

        var track = ConfirmButton(AppStrings.Current[AppStringKeys.NativeTrackChangeRequest], AppStrings.Current[AppStringKeys.NativeLinkTheUrlToThisTask], async () =>
        {
            var url = link.Text.Trim();
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") || uri.UserInfo.Length > 0)
            {
                Notice(AppStrings.Current[AppStringKeys.NativeEnterAValidChangeRequestUrl]);
                return;
            }
            await Api.ForgePanelTrackAsync(new { sessionId, url }, ct);
            link.Text = "";
            await Refresh();
        }, primary: true);
        var refresh = Command(AppStrings.Current[AppStringKeys.NativeRefreshProviderStatus], Refresh);
        var viewSummaries = Command(AppStrings.Current[AppStringKeys.NativeViewChangeSummariesForAccessibleTasks], async () =>
        {
            var frame = await FirstFrame(Api.ForgePanelChangeRequestStatesAsync(new { }, Token));
            states.Children.Clear();
            foreach (var item in frame.GetProperty("states").EnumerateArray())
                states.Children.Add(Feature("\uE8AB", $"#{Field(item, "number")} {Field(item, "title")}", $"{Field(item, "state")} · {Field(item, "checksRollup")}\n{Field(item, "url")}"));
            if (states.Children.Count == 0) states.Children.Add(EmptyCard("\uE8AB", AppStrings.Current[AppStringKeys.NativeNoChanges], "当前可访问任务暂无关联的变更请求。"));
        });
        track.IsEnabled = refresh.IsEnabled = false;
        Body.Children.Add(SectionTray("关联变更请求", "粘贴 PR / MR 链接以跟踪评审与 CI 状态", SurfaceCard(new StackPanel
        {
            Spacing = 10,
            Children = { link, ActionBar(track, refresh, viewSummaries) },
        })));
        Body.Children.Add(requests);
        Body.Children.Add(details);
        Body.Children.Add(states);

        void Render(JsonElement frame)
        {
            requests.Children.Clear();
            var valid = false;
            foreach (var entry in frame.GetProperty("changeRequests").EnumerateArray())
            {
                var url = entry.GetProperty("url").GetString()!;
                var snapshot = entry.GetProperty("snapshot");
                var update = entry.GetProperty("update");
                var row = new StackPanel { Spacing = 6 };
                row.Children.Add(Label(url, 13, Secondary));
                if (update.ValueKind == JsonValueKind.Object && update.TryGetProperty("failure", out var failure))
                    row.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeCouldNotReadStatus] + Field(failure, "code")));
                else if (snapshot.ValueKind == JsonValueKind.Object)
                {
                    var head = snapshot.GetProperty("headSha").GetString()!;
                    valid |= selected == url && selectedHead == head;
                    row.Children.Add(Label($"{Field(snapshot, "title")} · {Field(snapshot, "state")} · {Field(snapshot, "checksRollup")}", 15, heading: true));
                    row.Children.Add(Command(AppStrings.Current[AppStringKeys.NativeOpenChangeDetails], () =>
                    {
                        selected = url;
                        selectedHead = head;
                        details.Children.Clear();
                        var client = new ForgeChangeClient(Api.Rpc, sessionId, url, head, ct);
                        var view = new ForgeChangeView(this, details, client, url, head, Refresh,
                            () => connected && !ct.IsCancellationRequested && selected == url && selectedHead == head);
                        view.Show(snapshot);
                        return Task.CompletedTask;
                    }));
                }
                else row.Children.Add(Label(entry.GetProperty("ref").ValueKind == JsonValueKind.Null ? AppStrings.Current[AppStringKeys.NativeNoMatchingProvider] : AppStrings.Current[AppStringKeys.NativeLoadingChangeStatus]));
                row.Children.Add(ActionBar(ConfirmButton(AppStrings.Current[AppStringKeys.NativeStopTracking], url, async () =>
                {
                    await Api.ForgePanelDismissAsync(new { sessionId, url }, ct);
                    await Refresh();
                }, destructive: true)));
                requests.Children.Add(SurfaceCard(row));
            }
            if (requests.Children.Count == 0)
                requests.Children.Add(EmptyCard("\uE8AB", AppStrings.Current[AppStringKeys.NativeNoChangeRequestsTrackedForThisTask], "在上方输入框粘贴变更请求链接即可开始实时同步状态。"));
            if (selected != null && !valid)
            {
                selected = null;
                details.Children.Clear();
                details.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeVersionOrLinkChangedReopenDetails]));
            }
        }

        async Task Follow(MuxStreamHandle handle)
        {
            try
            {
                await using var stream = handle;
                var first = true;
                await foreach (var item in stream.Reader.ReadAllAsync(ct))
                {
                    if (ct.IsCancellationRequested) return;
                    Render(item.Value);
                    if (first)
                    {
                        first = false;
                        connected = track.IsEnabled = refresh.IsEnabled = true;
                        await Api.ForgePanelRevisitAsync(new { sessionId }, ct);
                    }
                }
            }
            catch (Exception)
            {
                if (!ct.IsCancellationRequested) Notice(AppStrings.Current[AppStringKeys.NativeSyncFailedCheckProviderConnectionAndRefresh], true);
            }
            finally
            {
                requests.Unloaded -= Stop;
                connected = track.IsEnabled = refresh.IsEnabled = false;
                if (!ct.IsCancellationRequested)
                {
                    requests.Children.Clear();
                    requests.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeSyncInterruptedRefreshThePage]));
                    details.Children.Clear();
                }
                lifetime.Dispose();
            }
        }

        requests.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeSyncingChangeRequests]));
        try
        {
            var stream = await Api.ForgePanelFollowAsync(new { sessionId }, ct);
            _ = Follow(stream);
        }
        catch
        {
            requests.Unloaded -= Stop;
            lifetime.Dispose();
            requests.Children.Clear();
            throw;
        }
    }
}
