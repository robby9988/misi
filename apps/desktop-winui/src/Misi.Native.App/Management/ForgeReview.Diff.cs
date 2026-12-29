using Misi.Native.Core.Experience;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.ForgeReview;
using System.Text.Json;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private async Task<StackPanel> ReviewCommits(string url, string head, Func<CommitRange, Task> show)
    {
        var section = new StackPanel { Spacing = 10 };
        var list = await Reviews.Commits(url);
        if (list.ValueKind == JsonValueKind.Null) { section.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeCommitHistoryUnavailable])); return section; }
        list.RequireHead(head);
        if (list.Flag("truncated")) section.Children.Add(Label(AppStrings.Current[AppStringKeys.NativePartialCommitList]));
        var commits = list.Rows("commits").ToArray();
        if (commits.Length == 0) { section.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeNoCommitsToView])); return section; }
        var titles = commits.Select(row => $"{row.TextOf("title")} · {row.TextOf("sha")}").ToArray();
        var from = new ComboBox { Header = AppStrings.Current[AppStringKeys.NativeStartCommit], ItemsSource = titles, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var to = new ComboBox { Header = AppStrings.Current[AppStringKeys.NativeEndCommit], ItemsSource = titles, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        section.Children.Add(from);
        section.Children.Add(to);
        section.Children.Add(Command(AppStrings.Current[AppStringKeys.NativeViewSelectedRange], async () =>
        {
            if (from.SelectedIndex < 0 || to.SelectedIndex < from.SelectedIndex) { Notice(AppStrings.Current[AppStringKeys.NativeEndCommitMustBeAtOrAfterText]); return; }
            await show(new(commits[from.SelectedIndex].TextOf("sha"), commits[to.SelectedIndex].TextOf("sha")));
        }));
        foreach (var commit in commits)
        {
            var sha = commit.TextOf("sha");
            section.Children.Add(Feature("\uE8A5", commit.TextOf("title"), $"{commit.TextOf("author")} · {commit.TextOf("authoredAt")}\n{sha}",
                Command(AppStrings.Current[AppStringKeys.NativeViewDiff], () => show(new(sha, sha)))));
        }
        return section;
    }

    private async Task<StackPanel> ReviewFiles(string url, string head, CommitRange? range, Func<Task> reload)
    {
        var diff = await Reviews.Diff(url, range);
        var commit = range?.To ?? head;
        diff.RequireHead(commit);
        var section = new StackPanel { Spacing = 10 };
        if (range != null) section.Children.Add(ReviewText($"{range.From} → {range.To}"));
        var files = diff.Rows("files").ToArray();
        if (files.Length == 0) { section.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeNoFileDifferences])); return section; }
        JsonElement viewed = default;
        if (range == null)
        {
            try
            {
                viewed = await Reviews.Viewed(url, head);
                if (viewed.ValueKind == JsonValueKind.Object) viewed.RequireHead(head);
            }
            catch (Exception) when (!Token.IsCancellationRequested)
            {
                viewed = default;
                section.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeCannotLoadReadStatusReopenTheDiff]));
            }
        }
        if (viewed.Flag("truncated")) section.Children.Add(Label(AppStrings.Current[AppStringKeys.NativePartialReadMarkers]));
        var selector = new ComboBox { Header = AppStrings.Current.Format(AppStringKeys.NativeChangedFilesText, files.Length), HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = files.Select(file => file.TextOf("path")).ToArray() };
        section.Children.Add(selector);
        var detail = new StackPanel { Spacing = 8 };
        section.Children.Add(detail);
        void SelectFile()
        {
            detail.Children.Clear();
            if (selector.SelectedIndex < 0) return;
            var file = files[selector.SelectedIndex];
            var path = file.TextOf("path");
            var previous = file.TextOf("previousPath");
            detail.Children.Add(ReviewText($"{(previous.Length > 0 ? previous + " → " : "")}{path}\n{file.TextOf("status")} · {file.TextOf("layer")} · +{file.TextOf("additions")} −{file.TextOf("deletions")}"));
            if (viewed.ValueKind == JsonValueKind.Object)
            {
                var marked = viewed.Part("files").TextOf(path) == "viewed";
                detail.Children.Add(ReviewConfirm(marked ? AppStrings.Current[AppStringKeys.NativeMarkUnread] : AppStrings.Current[AppStringKeys.NativeMarkViewed], $"{url}\n{head}\n{path}",
                    () => Reviews.SetViewed(url, head, path, !marked), async () =>
                    {
                        var next = await Reviews.Viewed(url, head);
                        next.RequireHead(head);
                        if (next.Part("files").TextOf(path) != (marked ? "unviewed" : "viewed")) throw new InvalidDataException();
                        viewed = next;
                        SelectFile();
                    }));
            }
            if (file.Flag("binary") || file.Flag("oversized") || file.Flag("submodule"))
            {
                detail.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeTextDiffUnavailableForBinaryFilesLarge]));
                return;
            }
            var output = new StackPanel { Spacing = 6 };
            if (file.TextOf("status") != "deleted")
                detail.Children.Add(Command(AppStrings.Current[AppStringKeys.NativeReadThisVersion], async () =>
                {
                    var text = await Reviews.FileText(url, commit, path);
                    output.Children.Clear();
                    output.Children.Add(ReviewText(text ?? throw new InvalidDataException(), true));
                }));
            if (range == null && file.Rows("hunks").Any())
                detail.Children.Add(Command(AppStrings.Current[AppStringKeys.NativeAddLineComment], async () =>
                {
                    var data = await Reviews.Threads(url, head);
                    data.RequireHead(head);
                    var editor = ReviewLineEditor(url, head, file, data, reload);
                    output.Children.Clear();
                    output.Children.Add(editor);
                }));
            detail.Children.Add(output);
            detail.Children.Add(ReviewText(file.Patch(), true));
        }
        selector.SelectionChanged += (_, _) => SelectFile();
        selector.SelectedIndex = 0;
        return section;
    }

    private StackPanel ReviewLineEditor(string url, string head, JsonElement file, JsonElement data, Func<Task> reload)
    {
        var editor = new StackPanel { Spacing = 6 };
        var path = file.TextOf("path");
        var lines = new ComboBox { Header = AppStrings.Current[AppStringKeys.NativeSelectLine], HorizontalAlignment = HorizontalAlignment.Stretch };
        var actions = new StackPanel { Spacing = 6 };
        var message = ReviewInput(AppStrings.Current[AppStringKeys.NativeLineComment], true);
        var options = new List<(string Side, int Number, string Text)>();
        foreach (var hunk in file.Rows("hunks"))
        {
            var left = hunk.GetProperty("oldStart").GetInt32();
            var right = hunk.GetProperty("newStart").GetInt32();
            foreach (var row in hunk.Rows("lines"))
            {
                var text = row.GetString()!;
                if (text.StartsWith('-')) options.Add(("L", left++, text));
                else if (text.StartsWith('+')) options.Add(("R", right++, text));
                else if (text.StartsWith(' ')) { options.Add(("R", right++, text)); left++; }
            }
        }
        lines.ItemsSource = options.Select(option => $"{option.Side} {option.Number}  {option.Text}").ToArray();
        lines.SelectionChanged += (_, _) =>
        {
            actions.Children.Clear();
            if (lines.SelectedIndex < 0) return;
            var (side, number, text) = options[lines.SelectedIndex];
            var target = $"{url}\n{head}\n{path} · {side} {number}\n{text}";
            LineComment Comment() => new(path, side, number, number, message.Text);
            if (data.Part("pendingReview").ValueKind == JsonValueKind.Null)
                actions.Children.Add(ReviewConfirm(AppStrings.Current[AppStringKeys.NativePostLineCommentNow], target,
                    () => Reviews.Submit(url, new { kind = "comment", headSha = head, comment = Comment() }), reload, message, true));
            if (data.Flag("viewerCanReview"))
                actions.Children.Add(ReviewConfirm(AppStrings.Current[AppStringKeys.NativeAddToPendingReviewText], target,
                    () => Reviews.Write(url, new { kind = "add-pending", headSha = head, comment = Comment() }), reload, message, true));
        };
        editor.Children.Add(lines);
        editor.Children.Add(message);
        editor.Children.Add(actions);
        return editor;
    }
}
