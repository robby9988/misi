using Misi.Native.Core.Experience;
using System.Text.Json;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.ForgeChanges;
using Misi.Native.Core.Protocol;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private sealed partial class ForgeChangeView(ManagementPage page, StackPanel panel, ForgeChangeClient client,
        string url, string head, Func<Task> refresh, Func<bool> current)
    {
        private readonly StackPanel _content = new() { Spacing = 8 };

        private void Write(StackPanel target, string title, Func<Task> action, Func<Task>? read = null,
            Func<bool>? valid = null)
        {
            target.Children.Add(page.ConfirmButton(title, url + "\n" + head, async () =>
            {
                if (!current()) return;
                if (valid != null && !valid())
                {
                    page.Notice(AppStrings.Current[AppStringKeys.NativeEnterAValidCommentAndLineNumber]);
                    return;
                }
                try
                {
                    await action();
                }
                catch (RemoteError error) when (error.Code is "forgePanel/stale" or "forgePanel/stale-head" or
                    "forgePanel/unsupported" or "forgePanel/failed")
                {
                    page.Notice(error.Code switch
                    {
                        "forgePanel/unsupported" => AppStrings.Current[AppStringKeys.NativeUnsupportedOnThisPlatform],
                        "forgePanel/failed" => AppStrings.Current[AppStringKeys.NativeOperationFailedCheckPermissionsAndRefresh],
                        _ => AppStrings.Current[AppStringKeys.NativeChangesUpdatedRefreshAndReviewAgain],
                    }, true);
                    return;
                }
                catch (Exception) when (current())
                {
                    panel.Children.Clear();
                    page.Notice(AppStrings.Current[AppStringKeys.NativeWriteStatusUnknownRefreshAndVerifyBefore], true);
                    return;
                }
                if (!current()) return;
                try
                {
                    if (read != null) await read();
                    else panel.Children.Clear();
                    await refresh();
                    page.Notice(AppStrings.Current[AppStringKeys.NativeSubmittedStatusWillUpdateAfterSync]);
                }
                catch (Exception) when (current())
                {
                    panel.Children.Clear();
                    page.Notice(AppStrings.Current[AppStringKeys.NativeSubmittedRefreshToVerifyTheResult], true);
                }
            }));
        }

        private static bool Yes(JsonElement value, string name) =>
            value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var flag) && flag.ValueKind == JsonValueKind.True;

        private void MatchHead(JsonElement value)
        {
            if (value.GetProperty("headSha").GetString() != head || !current())
                throw new RemoteError("forgePanel/stale-head", "Change request head moved.");
        }

        public void Show(JsonElement snapshot)
        {
            panel.Children.Add(page.Label(Field(snapshot, "title"), 17, heading: true));
            panel.Children.Add(page.Label(AppStrings.Current.Format(AppStringKeys.NativeNNmergeStatusReview, Field(snapshot, "headBranch"), Field(snapshot, "baseBranch"), Field(snapshot, "additions"), Field(snapshot, "deletions"), head, Field(snapshot, "mergeability"), Field(snapshot, "reviewDecision"))));
            var open = Field(snapshot, "state") == "open";
            if (open)
            {
                if (Yes(snapshot, "draft")) Write(panel, AppStrings.Current[AppStringKeys.NativeMarkReadyForReview], client.MarkReady);
                else
                {
                    snapshot.TryGetProperty("autoMerge", out var auto);
                    if (Yes(auto, "enabled"))
                    {
                        panel.Children.Add(page.Label(AppStrings.Current[AppStringKeys.NativeAutoMergeEnabled] + Field(auto, "method")));
                        if (Yes(auto, "canDisable")) Write(panel, AppStrings.Current[AppStringKeys.NativeDisableAutoMerge], () => client.AutoMerge(null));
                    }
                    foreach (var choice in snapshot.GetProperty("mergeMethods").EnumerateArray())
                    {
                        var method = choice.GetString()!;
                        if (Yes(snapshot, "mergeReady")) Write(panel, AppStrings.Current[AppStringKeys.NativeMerge] + method, () => client.Merge(method));
                        else if (!Yes(auto, "enabled") && Yes(auto, "canEnable"))
                            Write(panel, AppStrings.Current[AppStringKeys.NativeEnableAutoMerge] + method, () => client.AutoMerge(method));
                    }
                }
                foreach (var choice in snapshot.GetProperty("branchUpdates").EnumerateArray())
                {
                    var method = choice.GetString()!;
                    Write(panel, AppStrings.Current[AppStringKeys.NativeUpdateBranch] + method, () => client.UpdateBranch(method));
                }
            }
            panel.Children.Add(page.Command(AppStrings.Current[AppStringKeys.NativeViewChecks], Checks));
            panel.Children.Add(page.Command(AppStrings.Current[AppStringKeys.NativeReviewers], () => Reviewers(snapshot)));
            panel.Children.Add(page.Command(AppStrings.Current[AppStringKeys.NativeCommits], Commits));
            panel.Children.Add(page.Command(AppStrings.Current[AppStringKeys.NativeFileDifferences], () => Diff()));
            panel.Children.Add(page.Command(AppStrings.Current[AppStringKeys.NativeDiscussionAndReview], Review));
            panel.Children.Add(_content);
        }

        private async Task Checks()
        {
            var result = await client.Checks();
            MatchHead(result);
            _content.Children.Clear();
            _content.Children.Add(page.Label(AppStrings.Current[AppStringKeys.NativeChecks] + Field(result, "checksRollup"), 15, heading: true));
            foreach (var check in result.GetProperty("checks").EnumerateArray())
                _content.Children.Add(page.Label($"{Field(check, "workflow")} / {Field(check, "name")} · {Field(check, "state")}"));
            if (Yes(result, "checksTruncated")) _content.Children.Add(page.Label(AppStrings.Current[AppStringKeys.NativeShowingSomeChecks]));
            if (ForgeChangeClient.Rerunnable(result)) Write(_content, AppStrings.Current[AppStringKeys.NativeRerunFailedChecks], client.Rerun, Checks);
        }

        private Task Reviewers(JsonElement snapshot)
        {
            _content.Children.Clear();
            var allowed = Yes(snapshot, "canRequestReviews") && Field(snapshot, "state") == "open";
            foreach (var reviewer in snapshot.GetProperty("reviewers").EnumerateArray())
            {
                var login = Field(reviewer, "login");
                var kind = Field(reviewer, "kind");
                var requested = Yes(reviewer, "requested");
                _content.Children.Add(page.Label(login + " · " + (requested ? AppStrings.Current[AppStringKeys.NativeInvited] : Field(reviewer, "verdict"))));
                if (allowed && !requested && kind != "bot")
                    Write(_content, AppStrings.Current[AppStringKeys.NativeInviteAgain] + login, () => client.RequestReview(kind, login));
            }
            if (Yes(snapshot, "reviewersTruncated")) _content.Children.Add(page.Label(AppStrings.Current[AppStringKeys.NativeShowingSomeReviewers]));
            if (_content.Children.Count == 0) _content.Children.Add(page.Label(AppStrings.Current[AppStringKeys.NativeNoReviewers]));
            if (allowed)
            {
                var query = new TextBox { Header = AppStrings.Current[AppStringKeys.NativeFindReviewers] };
                var results = new StackPanel { Spacing = 6 };
                _content.Children.Add(query);
                _content.Children.Add(page.Command(AppStrings.Current[AppStringKeys.NativeFindCandidates], async () =>
                {
                    results.Children.Clear();
                    var candidates = await client.Candidates(query.Text.Trim());
                    foreach (var candidate in candidates.EnumerateArray())
                    {
                        var login = Field(candidate, "login");
                        Write(results, AppStrings.Current[AppStringKeys.NativeInvite] + login, () => client.RequestReview("user", login));
                    }
                    if (results.Children.Count == 0) results.Children.Add(page.Label(AppStrings.Current[AppStringKeys.NativeNoMatchingCandidates]));
                }));
                _content.Children.Add(results);
            }
            return Task.CompletedTask;
        }
    }
}
