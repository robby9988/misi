using Misi.Native.Core.Experience;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.ForgeReview;
using System.Text.Json;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private void ReviewActions(StackPanel page, string url, string head, JsonElement snapshot)
    {
        Task Reload() => ReviewDetail(url, true);
        string target = $"{url}\n{head}";
        var actions = new StackPanel { Spacing = 8 };
        if (_session is string session)
        {
            actions.Children.Add(ReviewConfirm(AppStrings.Current[AppStringKeys.NativeLinkNextMessageToThisChange], AppStrings.Current.Format(AppStringKeys.NativeNtaskNreplaceTheStagedChangeForThis, url, session), () => Reviews.Stage(session, url), null));
            actions.Children.Add(ReviewConfirm(AppStrings.Current[AppStringKeys.NativeClearStagedChange], AppStrings.Current.Format(AppStringKeys.NativeTaskNclearAnyStagedChangeReference, session), () => Reviews.Stage(session, null), null));
        }
        if (snapshot.TextOf("state") == "open")
        {
            if (snapshot.Flag("draft"))
                actions.Children.Add(ReviewConfirm(AppStrings.Current[AppStringKeys.NativeMarkReadyForReviewText], target, () => Reviews.Ready(url), Reload));
            foreach (var value in snapshot.Rows("branchUpdates"))
            {
                var method = value.GetString()!;
                actions.Children.Add(ReviewConfirm(AppStrings.Current.Format(AppStringKeys.NativeUpdateBranchText, method), target, () => Reviews.UpdateBranch(url, method, head), Reload));
            }
            var auto = snapshot.Part("autoMerge");
            if (auto.Flag("enabled"))
            {
                actions.Children.Add(Label(AppStrings.Current.Format(AppStringKeys.NativeAutoMergeEnabledText, auto.TextOf("method"), auto.TextOf("enabledBy"))));
                if (auto.Flag("canDisable"))
                    actions.Children.Add(ReviewConfirm(AppStrings.Current[AppStringKeys.NativeDisableAutoMerge], target, () => Reviews.AutoMerge(url, null, head), Reload));
            }
            foreach (var value in snapshot.Rows("mergeMethods"))
            {
                var method = value.GetString()!;
                if (snapshot.Flag("mergeReady") && !snapshot.Flag("draft"))
                    actions.Children.Add(ReviewConfirm(AppStrings.Current.Format(AppStringKeys.NativeMergeNow, method), target, () => Reviews.Merge(url, method, head), Reload));
                else if (auto.Flag("canEnable"))
                    actions.Children.Add(ReviewConfirm(AppStrings.Current.Format(AppStringKeys.NativeEnableAutoMergeText, method), target, () => Reviews.AutoMerge(url, method, head), Reload));
            }
        }
        if (actions.Children.Count > 0)
            page.Children.Add(new Expander { Header = AppStrings.Current[AppStringKeys.NativeBranchAndTaskActions], Content = actions, HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Stretch });
    }

    private async Task<StackPanel> ReviewOverview(string url, string head, JsonElement snapshot, Func<Task> reload)
    {
        var section = new StackPanel { Spacing = 10 };
        foreach (var reviewer in snapshot.Rows("reviewers"))
            section.Children.Add(Label(AppStrings.Current.Format(AppStringKeys.NativeReviewerStatus, reviewer.TextOf("login"), (reviewer.Flag("requested") ? AppStrings.Current[AppStringKeys.NativeReviewRequested] : reviewer.TextOf("verdict")))));
        if (snapshot.Flag("reviewersTruncated")) section.Children.Add(Label(AppStrings.Current[AppStringKeys.NativePartialReviewerList]));
        if (snapshot.Flag("canRequestReviews"))
        {
            var query = ReviewInput(AppStrings.Current[AppStringKeys.NativeFindReviewerByLoginOrName]);
            section.Children.Add(query);
            var candidates = new StackPanel { Spacing = 6 };
            section.Children.Add(Command(AppStrings.Current[AppStringKeys.NativeFindReviewer], async () =>
            {
                var people = await Reviews.Candidates(url, query.Text.Trim());
                candidates.Children.Clear();
                if (people.GetArrayLength() == 0) candidates.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeNoCandidates]));
                foreach (var person in people.EnumerateArray())
                {
                    var login = person.GetProperty("login").GetString()!;
                    candidates.Children.Add(Feature("\uE77B", login, person.TextOf("name"),
                        ReviewConfirm(AppStrings.Current[AppStringKeys.NativeRequestReview], $"{url}\n@{login}", () => Reviews.Invite(url, login), () => ReviewDetail(url, true))));
                }
            }));
            section.Children.Add(candidates);
        }
        foreach (var issue in snapshot.Rows("closingIssues"))
            section.Children.Add(ReviewText(AppStrings.Current.Format(AppStringKeys.NativeLinkedIssuesN, issue.TextOf("title"), issue.TextOf("url"))));
        async Task Description()
        {
            var description = await Reviews.Description(url);
            section.Children.Add(Label(AppStrings.Current.Format(AppStringKeys.NativeDescription, description.TextOf("createdAt")), 15, heading: true));
            section.Children.Add(Label(string.Join(" · ", description.Rows("labels").Select(label => label.TextOf("name")))));
            section.Children.Add(ReviewText(description.TextOf("body")));
        }
        try { await Description(); }
        catch (Exception) when (!Token.IsCancellationRequested) { section.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeCouldNotLoadDescriptionReopenDescriptionAnd])); }
        JsonElement activity;
        try { activity = await Reviews.Activity(url); }
        catch (Exception) when (!Token.IsCancellationRequested)
        {
            section.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeCouldNotLoadActivityReopenDescriptionAnd]));
            return section;
        }
        if (activity.ValueKind == JsonValueKind.Null) { section.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeActivityUnavailable])); return section; }
        if (activity.Flag("viewerCanComment"))
        {
            var message = ReviewInput(AppStrings.Current[AppStringKeys.NativeComment], true);
            section.Children.Add(message);
            section.Children.Add(ReviewConfirm(AppStrings.Current[AppStringKeys.NativePostComment], $"{url}\n{head}", () => Reviews.Comment(url, message.Text), reload, message, true));
        }
        if (activity.Flag("truncated")) section.Children.Add(Label(AppStrings.Current[AppStringKeys.NativePartialActivityList]));
        foreach (var item in activity.Rows("items"))
        {
            var text = string.Join("\n", new[] { "title", "body", "verdict", "reviewer", "from", "to", "text", "sha" }
                .Select(key => item.TextOf(key)).Where(value => value.Length > 0));
            section.Children.Add(SurfaceCard(ReviewText($"{item.Part("actor").TextOf("login")} · {item.TextOf("kind")} · {item.TextOf("at")}\n{text}")));
        }
        return section;
    }

    private async Task<StackPanel> ReviewChecks(string url, string head, Func<Task> reload)
    {
        var checks = await Reviews.Checks(url, head);
        checks.RequireHead(head);
        var section = new StackPanel { Spacing = 10 };
        section.Children.Add(Label(AppStrings.Current.Format(AppStringKeys.NativeChecksText, checks.TextOf("checksRollup")), 15, heading: true));
        if (checks.Flag("canRerunChecks"))
            section.Children.Add(ReviewConfirm(AppStrings.Current[AppStringKeys.NativeRerunFailedChecks], $"{url}\n{head}", () => Reviews.Rerun(url, head), reload));
        if (checks.Flag("checksTruncated")) section.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeShowingSomeChecks]));
        foreach (var check in checks.Rows("checks"))
            section.Children.Add(SurfaceCard(ReviewText($"{check.TextOf("workflow")} · {check.TextOf("name")} · {check.TextOf("state")}\n{check.TextOf("url")}")));
        return section;
    }
}
