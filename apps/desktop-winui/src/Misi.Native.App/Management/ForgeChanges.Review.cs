using Misi.Native.Core.Experience;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private sealed partial class ForgeChangeView
    {
        private async Task Review()
        {
            var review = await client.Review();
            MatchHead(review);
            _content.Children.Clear();
            var pending = review.GetProperty("pendingReview");
            var reviewId = pending.ValueKind == JsonValueKind.Null ? null : Field(pending, "id");
            if (reviewId != null)
            {
                _content.Children.Add(page.Label(AppStrings.Current.Format(AppStringKeys.NativePendingReviewComments, Field(pending, "comments"))));
                Write(_content, AppStrings.Current[AppStringKeys.NativeDiscardPendingReviewAndComments], () => client.Discard(reviewId), Review);
            }
            var events = review.GetProperty("reviewEvents").EnumerateArray();
            if (events.Any())
            {
                var body = new TextBox { Header = AppStrings.Current[AppStringKeys.NativeReviewComments], AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
                _content.Children.Add(body);
                foreach (var item in events)
                {
                    var verdict = item.GetString()!;
                    var title = verdict switch
                    {
                        "approve" => AppStrings.Current[AppStringKeys.NativeApprove],
                        "request-changes" => AppStrings.Current[AppStringKeys.NativeRequestChanges],
                        "comment" => AppStrings.Current[AppStringKeys.NativeComment],
                        _ => throw new InvalidDataException("Unknown review event."),
                    };
                    Write(_content, reviewId == null ? title : AppStrings.Current[AppStringKeys.NativeSubmitPendingCommentsAnd] + title,
                        () => reviewId == null ? client.Submit(verdict, body.Text) : client.SubmitPending(reviewId, verdict, body.Text),
                        Review, () => verdict == "approve" || (reviewId != null && verdict == "comment") || !string.IsNullOrWhiteSpace(body.Text));
                }
            }
            if (Yes(review, "truncated")) _content.Children.Add(page.Label(AppStrings.Current[AppStringKeys.NativeShowingSomeDiscussions]));
            if (review.GetProperty("threads").GetArrayLength() == 0) _content.Children.Add(page.Label(AppStrings.Current[AppStringKeys.NativeNoDiscussions]));
            foreach (var thread in review.GetProperty("threads").EnumerateArray())
            {
                var id = Field(thread, "id");
                var resolved = Yes(thread, "resolved");
                var row = new StackPanel { Spacing = 8 };
                var anchor = thread.GetProperty("current");
                var location = anchor.ValueKind == JsonValueKind.Object
                    ? $" · {Field(thread, "side")} {Field(anchor, "startLine")}–{Field(anchor, "endLine")}" : "";
                row.Children.Add(page.Label(Field(thread, "path") + location + (resolved ? AppStrings.Current[AppStringKeys.NativeResolved] : AppStrings.Current[AppStringKeys.NativeUnresolved]), 14, heading: true));
                if (thread.GetProperty("diffHunk").GetString() is string patch) row.Children.Add(page.Label(patch));
                foreach (var comment in thread.GetProperty("comments").EnumerateArray())
                {
                    var commentId = Field(comment, "id");
                    var author = comment.GetProperty("author");
                    var name = author.ValueKind == JsonValueKind.Null ? AppStrings.Current[AppStringKeys.NativeAnonymous] : Field(author, "login");
                    row.Children.Add(page.Label(name + (Yes(comment, "pending") ? AppStrings.Current[AppStringKeys.NativePending] : "") + " · " + Field(comment, "createdAt"), 13, page.Secondary));
                    var text = Field(comment, "body");
                    if (Yes(comment, "viewerCanEdit"))
                    {
                        var edit = new TextBox { Header = AppStrings.Current[AppStringKeys.NativeCommentText], Text = text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
                        row.Children.Add(edit);
                        Write(row, AppStrings.Current[AppStringKeys.NativeSaveChanges], () => client.Edit(commentId, edit.Text), Review,
                            () => !string.IsNullOrWhiteSpace(edit.Text));
                    }
                    else row.Children.Add(page.Label(text));
                    if (Yes(comment, "viewerCanDelete"))
                        Write(row, AppStrings.Current[AppStringKeys.NativeDeleteComment], () => client.Delete(commentId), Review);
                }
                if (Yes(thread, "viewerCanReply"))
                {
                    var reply = new TextBox { Header = AppStrings.Current[AppStringKeys.NativeReply], AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
                    row.Children.Add(reply);
                    if (reviewId == null)
                        Write(row, AppStrings.Current[AppStringKeys.NativePostReply], () => client.Reply(id, reply.Text, false), Review,
                            () => !string.IsNullOrWhiteSpace(reply.Text));
                    if (Yes(review, "viewerCanReview"))
                        Write(row, AppStrings.Current[AppStringKeys.NativeAddReplyToPendingReview], () => client.Reply(id, reply.Text, true), Review,
                            () => !string.IsNullOrWhiteSpace(reply.Text));
                }
                if (Yes(thread, "viewerCanResolve"))
                    Write(row, resolved ? AppStrings.Current[AppStringKeys.NativeReopenDiscussion] : AppStrings.Current[AppStringKeys.NativeResolveDiscussion], () => client.Resolve(id, !resolved), Review);
                _content.Children.Add(page.SurfaceCard(row));
            }
        }
    }
}
