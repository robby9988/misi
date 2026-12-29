using Misi.Native.Core.Experience;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.ForgeReview;
using System.Text.Json;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private async Task<StackPanel> ReviewConversation(string url, string head, Func<Task> reload)
    {
        var data = await Reviews.Threads(url, head);
        data.RequireHead(head);
        var section = new StackPanel { Spacing = 10 };
        var pending = data.Part("pendingReview");
        var review = pending.TextOf("id");
        var target = $"{url}\n{head}";
        if (review.Length > 0)
        {
            target += AppStrings.Current.Format(AppStringKeys.NativeNpendingReviewComments, pending.TextOf("comments"));
            section.Children.Add(Label(target, 14, heading: true));
        }
        if (data.Flag("viewerCanReview"))
        {
            var body = ReviewInput(AppStrings.Current[AppStringKeys.NativeReviewCommentsText], true);
            section.Children.Add(body);
            foreach (var decision in data.Rows("reviewEvents"))
            {
                var verdict = decision.GetString();
                var title = verdict switch
                {
                    "comment" => AppStrings.Current[AppStringKeys.NativeSubmitComment],
                    "approve" => AppStrings.Current[AppStringKeys.NativeApproveChanges],
                    "request-changes" => AppStrings.Current[AppStringKeys.NativeRequestChangesText],
                    _ => null
                };
                if (title == null) continue;
                Task Send() => review.Length > 0
                    ? Reviews.Write(url, new { kind = "submit-pending", headSha = head, review, @event = verdict, body = body.Text })
                    : Reviews.Submit(url, new { kind = "review", headSha = head, @event = verdict, body = body.Text, comments = Array.Empty<LineComment>() });
                section.Children.Add(ReviewConfirm(title, target, Send, reload, body,
                    verdict == "request-changes" || (verdict == "comment" && review.Length == 0)));
            }
            if (review.Length > 0)
                section.Children.Add(ReviewConfirm(AppStrings.Current[AppStringKeys.NativeDiscardPendingReview], target,
                    () => Reviews.Write(url, new { kind = "discard-pending", headSha = head, review }), reload));
        }
        if (data.Flag("truncated")) section.Children.Add(Label(AppStrings.Current[AppStringKeys.NativePartialDiscussionList]));
        if (!data.Rows("threads").Any()) section.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeNoDiscussions]));
        foreach (var item in data.Rows("threads"))
        {
            var thread = item.GetProperty("id").GetString()!;
            var card = new StackPanel { Spacing = 8 };
            var anchor = item.Part("current");
            var location = item.TextOf("path");
            if (item.TextOf("subject") == "line")
                location += anchor.ValueKind == JsonValueKind.Object
                    ? $" · {item.TextOf("side")} {anchor.TextOf("startLine")}–{anchor.TextOf("endLine")}" : AppStrings.Current[AppStringKeys.NativeOutdated];
            var address = $"{url}\n{head}\n{location}\n{thread}";
            card.Children.Add(Label(AppStrings.Current.Format(AppStringKeys.NativeDiscussionStatus, location, (item.Flag("resolved") ? AppStrings.Current[AppStringKeys.NativeResolvedText] : AppStrings.Current[AppStringKeys.NativeUnresolvedText])), 15, heading: true));
            if (item.TextOf("diffHunk").Length > 0) card.Children.Add(ReviewText(item.TextOf("diffHunk"), true));
            foreach (var entry in item.Rows("comments"))
            {
                var comment = entry.GetProperty("id").GetString()!;
                var author = entry.Part("author").TextOf("login");
                var text = entry.TextOf("body");
                card.Children.Add(Label(AppStrings.Current.Format(AppStringKeys.NativeCommentAuthorAndTime, author, entry.TextOf("createdAt"), (entry.Flag("pending") ? AppStrings.Current[AppStringKeys.NativePendingText] : "")), 13, Secondary));
                card.Children.Add(ReviewText(text));
                if (entry.Flag("viewerCanEdit"))
                {
                    var edit = ReviewInput(AppStrings.Current[AppStringKeys.NativeEditComment], true);
                    edit.Text = text;
                    var controls = new StackPanel { Spacing = 6 };
                    controls.Children.Add(edit);
                    controls.Children.Add(ReviewConfirm(AppStrings.Current[AppStringKeys.NativeSaveComment], $"{address}\n{author} · {comment}",
                        () => Reviews.Write(url, new { kind = "edit-comment", headSha = head, comment, body = edit.Text }), reload, edit, true));
                    card.Children.Add(new Expander { Header = AppStrings.Current[AppStringKeys.NativeEditCommentText], Content = controls, HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Stretch });
                }
                if (entry.Flag("viewerCanDelete"))
                    card.Children.Add(ReviewConfirm(AppStrings.Current[AppStringKeys.NativeDeleteComment], $"{address}\n{author} · {comment}\n{text}",
                        () => Reviews.Write(url, new { kind = "delete-comment", headSha = head, comment }), reload));
            }
            if (item.Flag("viewerCanReply"))
            {
                var reply = ReviewInput(AppStrings.Current[AppStringKeys.NativeReplyToDiscussion], true);
                card.Children.Add(reply);
                var queue = review.Length > 0;
                card.Children.Add(ReviewConfirm(queue ? AppStrings.Current[AppStringKeys.NativeAddPendingReply] : AppStrings.Current[AppStringKeys.NativePostReply], address,
                    () => Reviews.Write(url, new { kind = "reply", headSha = head, thread, body = reply.Text, pending = queue }), reload, reply, true));
            }
            if (item.Flag("viewerCanResolve"))
            {
                var resolved = !item.Flag("resolved");
                card.Children.Add(ReviewConfirm(resolved ? AppStrings.Current[AppStringKeys.NativeResolveDiscussion] : AppStrings.Current[AppStringKeys.NativeReopenDiscussion], address,
                    () => Reviews.Write(url, new { kind = "resolve", headSha = head, thread, resolved }), reload));
            }
            section.Children.Add(SurfaceCard(card));
        }
        return section;
    }
}
