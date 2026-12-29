using Misi.Native.Core.Experience;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.ForgeChanges;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private sealed partial class ForgeChangeView
    {
        private async Task Commits()
        {
            var result = await client.Commits();
            _content.Children.Clear();
            if (result.ValueKind == JsonValueKind.Null)
            {
                _content.Children.Add(page.Label(AppStrings.Current[AppStringKeys.NativeCommitsUnavailableOnThisPlatform]));
                return;
            }
            MatchHead(result);
            var commits = result.GetProperty("commits").EnumerateArray().ToArray();
            if (Yes(result, "truncated")) _content.Children.Add(page.Label(AppStrings.Current[AppStringKeys.NativeShowingSomeCommits]));
            if (commits.Length == 0)
            {
                _content.Children.Add(page.Label(AppStrings.Current[AppStringKeys.NativeNoCommits]));
                return;
            }
            var titles = commits.Select(c => Field(c, "sha") + " · " + Field(c, "title")).ToArray();
            var first = new ComboBox { Header = AppStrings.Current[AppStringKeys.NativeFirstCommitInclusive], ItemsSource = titles, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
            var last = new ComboBox { Header = AppStrings.Current[AppStringKeys.NativeLastCommitInclusive], ItemsSource = titles, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
            _content.Children.Add(first);
            _content.Children.Add(last);
            _content.Children.Add(page.Command(AppStrings.Current[AppStringKeys.NativeCompareSelectedCommits], () =>
            {
                if (first.SelectedIndex < 0 || last.SelectedIndex < 0)
                {
                    page.Notice(AppStrings.Current[AppStringKeys.NativeSelectFirstAndLastCommits]);
                    return Task.CompletedTask;
                }
                return Diff(Field(commits[first.SelectedIndex], "sha"), Field(commits[last.SelectedIndex], "sha"));
            }));
            foreach (var commit in commits)
                _content.Children.Add(page.Label($"{Field(commit, "title")} · {Field(commit, "author")}\n{Field(commit, "sha")}"));
        }

        private async Task Diff(string? from = null, string? to = null)
        {
            var diff = await client.Diff(from, to);
            if (to == null) MatchHead(diff);
            var commit = Field(diff, "headSha");
            _content.Children.Clear();
            if (diff.GetProperty("files").GetArrayLength() == 0) _content.Children.Add(page.Label(AppStrings.Current[AppStringKeys.NativeNoFileDifferences]));
            foreach (var file in diff.GetProperty("files").EnumerateArray())
            {
                var path = Field(file, "path");
                var body = new StackPanel { Spacing = 8 };
                body.Children.Add(page.Label($"{Field(file, "status")} · +{Field(file, "additions")} −{Field(file, "deletions")}"));
                if (Yes(file, "binary") || Yes(file, "oversized") || Yes(file, "submodule"))
                    body.Children.Add(page.Label(AppStrings.Current[AppStringKeys.NativeNoTextDiffAvailableForThisFile]));
                foreach (var hunk in file.GetProperty("hunks").EnumerateArray())
                {
                    var lines = hunk.GetProperty("lines").EnumerateArray().Select(l => l.GetString());
                    var patch = page.Label($"@@ -{Field(hunk, "oldStart")},{Field(hunk, "oldLines")} +{Field(hunk, "newStart")},{Field(hunk, "newLines")} @@\n" + string.Join("\n", lines));
                    patch.IsTextSelectionEnabled = true;
                    body.Children.Add(patch);
                }
                if (!Yes(file, "binary") && !Yes(file, "submodule") && Field(file, "status") != "deleted")
                {
                    var text = page.Label("");
                    text.IsTextSelectionEnabled = true;
                    body.Children.Add(page.Command(AppStrings.Current[AppStringKeys.NativeReadFullFile], async () => text.Text = (await client.Text(commit, path)).GetString() ?? ""));
                    body.Children.Add(text);
                }
                if (to == null)
                {
                    var marks = new StackPanel { Spacing = 6 };
                    async Task ReadMark()
                    {
                        var viewed = await client.Viewed();
                        marks.Children.Clear();
                        if (viewed.ValueKind == JsonValueKind.Null)
                        {
                            marks.Children.Add(page.Label(AppStrings.Current[AppStringKeys.NativeReadMarkersUnavailableOnThisPlatform]));
                            return;
                        }
                        MatchHead(viewed);
                        if (!viewed.GetProperty("files").TryGetProperty(path, out var state))
                        {
                            marks.Children.Add(page.Label(AppStrings.Current[AppStringKeys.NativeNoMarkerAvailable]));
                            return;
                        }
                        var seen = state.GetString() == "viewed";
                        marks.Children.Add(page.Label(seen ? AppStrings.Current[AppStringKeys.NativeRead] : state.GetString() == "dismissed" ? AppStrings.Current[AppStringKeys.NativeContentChanged] : AppStrings.Current[AppStringKeys.NativeUnread]));
                        Write(marks, seen ? AppStrings.Current[AppStringKeys.NativeMarkAsUnread] : AppStrings.Current[AppStringKeys.NativeMarkAsRead], () => client.SetViewed(path, !seen), ReadMark);
                    }
                    body.Children.Add(page.Command(AppStrings.Current[AppStringKeys.NativeGetReadStatus], ReadMark));
                    body.Children.Add(marks);
                    if (file.GetProperty("hunks").GetArrayLength() > 0)
                    {
                        var editor = new StackPanel { Spacing = 6 };
                        body.Children.Add(page.Command(AppStrings.Current[AppStringKeys.NativeAddLineComment], async () =>
                        {
                            var review = await client.Review();
                            MatchHead(review);
                            editor.Children.Clear();
                            if (Yes(review, "viewerCanReview") || review.GetProperty("pendingReview").ValueKind == JsonValueKind.Null)
                                LineEditor(editor, path, review);
                            else editor.Children.Add(page.Label(AppStrings.Current[AppStringKeys.NativeThisAccountCannotReviewTheChange]));
                        }));
                        body.Children.Add(editor);
                    }
                }
                _content.Children.Add(new Expander { Header = page.Label(path), Content = body,
                    HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch });
            }
        }

        private void LineEditor(StackPanel editor, string path, JsonElement review)
        {
            var side = new ComboBox { Header = AppStrings.Current[AppStringKeys.NativeFileVersion], ItemsSource = new[] { AppStrings.Current[AppStringKeys.NativeNewVersion], AppStrings.Current[AppStringKeys.NativeOldVersion] }, SelectedIndex = 0 };
            var first = new TextBox { Header = AppStrings.Current[AppStringKeys.NativeStartLine] };
            var last = new TextBox { Header = AppStrings.Current[AppStringKeys.NativeEndLineOptionalForOneLine] };
            var body = new TextBox { Header = AppStrings.Current[AppStringKeys.NativeLineComment], AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
            editor.Children.Add(side);
            editor.Children.Add(first);
            editor.Children.Add(last);
            editor.Children.Add(body);
            bool Valid() => !string.IsNullOrWhiteSpace(body.Text) && int.TryParse(first.Text, out var start) && start > 0 &&
                (last.Text.Length == 0 || int.TryParse(last.Text, out var end) && end >= start);
            ForgeLine Comment() => new(path, side.SelectedIndex == 0 ? "R" : "L", int.Parse(first.Text),
                int.Parse(last.Text.Length == 0 ? first.Text : last.Text), body.Text);
            if (review.GetProperty("pendingReview").ValueKind == JsonValueKind.Null)
                Write(editor, AppStrings.Current[AppStringKeys.NativePostLineComment], () => client.Comment(Comment(), false), Review, Valid);
            if (Yes(review, "viewerCanReview"))
                Write(editor, AppStrings.Current[AppStringKeys.NativeAddToPendingReview], () => client.Comment(Comment(), true), Review, Valid);
        }
    }
}
