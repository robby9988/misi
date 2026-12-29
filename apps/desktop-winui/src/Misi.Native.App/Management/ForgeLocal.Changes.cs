using Misi.Native.Core.Experience;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.ForgeLocal;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private async Task ForgeLocalChanges(StackPanel view, ForgeLocalClient client)
    {
        var scope = _localScope;
        var kinds = new[] { "unstaged", "staged", "uncommitted", "branch" };
        var picker = ForgePicker(AppStrings.Current[AppStringKeys.NativeChangeScope]);
        foreach (var title in new[] { AppStrings.Current[AppStringKeys.NativeUnstaged], AppStrings.Current[AppStringKeys.NativeStaged], AppStrings.Current[AppStringKeys.NativeAllUncommitted], AppStrings.Current[AppStringKeys.NativeCompareBranches] }) picker.Items.Add(title);
        picker.SelectedIndex = Array.IndexOf(kinds, scope.Kind);
        view.Children.Add(picker);
        var query = new TextBox { Header = AppStrings.Current[AppStringKeys.NativeFindBranchToCompare], PlaceholderText = AppStrings.Current[AppStringKeys.NativeLeaveBlankToListBranches] };
        var head = ForgePicker(AppStrings.Current[AppStringKeys.NativeViewBranch]);
        var basis = ForgePicker(AppStrings.Current[AppStringKeys.NativeComparisonBase]);
        void Fill(ComboBox box, string first, string? selected, IEnumerable<LocalBranch> branches)
        {
            box.Items.Clear();
            box.Items.Add(first);
            if (selected != null) box.Items.Add(selected);
            foreach (var branch in branches)
                if (branch.Ref != selected) box.Items.Add(branch.Ref);
            box.SelectedIndex = selected == null ? 0 : 1;
        }
        Fill(head, AppStrings.Current[AppStringKeys.NativeCurrentWorkspace], scope.Head, []);
        Fill(basis, AppStrings.Current[AppStringKeys.NativeAutomatic], scope.Base, []);
        string? Selected(ComboBox box) => box.SelectedIndex > 0 ? (string)box.SelectedItem : null;
        var options = new StackPanel { Spacing = 8 };
        options.Children.Add(query);
        options.Children.Add(Command(AppStrings.Current[AppStringKeys.NativeFindABranch], async () =>
        {
            var branches = await client.DiffBasesAsync(null, query.Text.Trim());
            Fill(head, AppStrings.Current[AppStringKeys.NativeCurrentWorkspace], Selected(head), branches);
        }));
        options.Children.Add(head);
        head.SelectionChanged += (_, _) => Fill(basis, AppStrings.Current[AppStringKeys.NativeAutomatic], null, []);
        options.Children.Add(Command(AppStrings.Current[AppStringKeys.NativeFindABase], async () =>
        {
            var branches = await client.DiffBasesAsync(Selected(head), query.Text.Trim());
            Fill(basis, AppStrings.Current[AppStringKeys.NativeAutomatic], Selected(basis), branches);
        }));
        options.Children.Add(basis);
        view.Children.Add(new Expander { Header = AppStrings.Current[AppStringKeys.NativeBranchesAndCommits], Content = options,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            IsExpanded = scope.Kind == "branch" || scope.Head != null });
        Task Show(LocalScope selection)
        {
            _localScope = selection;
            return LoadAsync();
        }
        var history = new StackPanel { Spacing = 8 };
        options.Children.Add(Command(AppStrings.Current[AppStringKeys.NativeLoadCommits], async () =>
        {
            history.Children.Clear();
            var selectedHead = Selected(head);
            var selectedBase = Selected(basis);
            var list = await client.HistoryAsync(selectedHead, selectedBase);
            if (list.Truncated) history.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeCommitListTruncated]));
            if (list.Commits.Length == 0) { history.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeNoCommitsToCompare])); return; }
            var first = ForgePicker(AppStrings.Current[AppStringKeys.NativeFirstCommitInclusive]);
            var last = ForgePicker(AppStrings.Current[AppStringKeys.NativeLastCommitInclusive]);
            foreach (var commit in list.Commits)
            {
                var title = $"{commit.Sha[..8]} · {commit.Title} · {commit.Author}";
                first.Items.Add(title);
                last.Items.Add(title);
            }
            first.SelectedIndex = last.SelectedIndex = list.Commits.Length - 1;
            history.Children.Add(first);
            history.Children.Add(last);
            history.Children.Add(Command(AppStrings.Current[AppStringKeys.NativeCompareSelectedCommitsText], () =>
            {
                if (first.SelectedIndex > last.SelectedIndex)
                {
                    Notice(AppStrings.Current[AppStringKeys.NativeEndCommitMustBeAtOrAfter]);
                    return Task.CompletedTask;
                }
                return Show(new("branch", selectedHead, selectedBase,
                    new(list.Commits[first.SelectedIndex].Sha, list.Commits[last.SelectedIndex].Sha)));
            }));
        }));
        options.Children.Add(history);
        head.SelectionChanged += (_, _) => history.Children.Clear();
        basis.SelectionChanged += (_, _) => history.Children.Clear();
        view.Children.Add(Command(AppStrings.Current[AppStringKeys.NativeLoadChanges], () => Show(new(kinds[picker.SelectedIndex], Selected(head),
            picker.SelectedIndex == 3 ? Selected(basis) : null)), true));
        view.Children.Add(Command(AppStrings.Current[AppStringKeys.NativeBackToWorkspace], () => Show(new("unstaged"))));
        if (_localUndo is { } undo)
            view.Children.Add(ConfirmButton(AppStrings.Current[AppStringKeys.NativeUndoLastStagingOperation], AppStrings.Current[AppStringKeys.NativeRestoreStagedContentForThesePathsAnd] +
                string.Join("\n", undo.Paths), () => ForgeMutation(async () =>
            {
                _localUndo = null;
                await client.UndoAsync(undo);
            })));

        var diff = await client.DiffAsync(scope);
        var description = AppStrings.Current.Format(AppStringKeys.NativeFiles, picker.SelectedItem, scope.Head ?? _localRoot, diff.Files.Length);
        if (diff.Worktree != null) description += "\n" + diff.Worktree;
        if (diff.Base != null) description += AppStrings.Current[AppStringKeys.NativeNbase] + diff.Base;
        if (scope.Commits is { } range) description += $"\n{range.From[..8]} … {range.To[..8]}";
        if (diff.Omitted > 0) description += AppStrings.Current.Format(AppStringKeys.NativeNMoreUntrackedFilesOmitted, diff.Omitted);
        view.Children.Add(Label(description, 14, heading: true));
        if (diff.Files.Length == 0) return;

        var filters = new StackPanel { Spacing = 8 };
        var files = new StackPanel { Spacing = 8 };
        view.Children.Add(filters);
        view.Children.Add(files);
        ForgeFiles(files, client, scope, diff.Files, null);
        var lenses = await client.LensesAsync();
        if (lenses.Length == 0) return;
        var lens = ForgePicker(AppStrings.Current[AppStringKeys.NativeFilterChanges]);
        lens.Items.Add(AppStrings.Current[AppStringKeys.NativeAllFiles]);
        foreach (var id in lenses) lens.Items.Add(id);
        lens.SelectedIndex = 0;
        filters.Children.Add(lens);
        var progress = Label("");
        filters.Children.Add(Command(AppStrings.Current[AppStringKeys.NativeApplyFilter], async () =>
        {
            progress.Text = AppStrings.Current[AppStringKeys.NativeFiltering];
            try
            {
                var kept = lens.SelectedIndex == 0 ? null : await client.FilterAsync(scope, diff, (string)lens.SelectedItem,
                    (done, total) => progress.Text = AppStrings.Current.Format(AppStringKeys.NativeProcessed, done, total));
                ForgeFiles(files, client, scope, diff.Files, kept);
                progress.Text = kept == null ? "" : AppStrings.Current.Format(AppStringKeys.NativeMatchingFiles, kept.Count);
            }
            catch
            {
                progress.Text = AppStrings.Current[AppStringKeys.NativeFilterFailedReloadChanges];
                throw;
            }
        }));
        filters.Children.Add(progress);
    }

    private void ForgeFiles(StackPanel files, ForgeLocalClient client, LocalScope scope, LocalFile[] all,
        Dictionary<string, LensKeep>? kept)
    {
        files.Children.Clear();
        var visible = kept == null ? all : all.Where(file => kept.ContainsKey(file.Path)).ToArray();
        if (visible.Length == 0) { files.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeNoMatchingFiles])); return; }
        var picker = ForgePicker(AppStrings.Current[AppStringKeys.NativeChangedFiles]);
        foreach (var item in visible) picker.Items.Add($"{item.Path}  +{item.Additions} −{item.Deletions}");
        files.Children.Add(picker);
        var detail = new StackPanel { Spacing = 8 };
        files.Children.Add(detail);
        var writable = scope.Head == null && scope.Kind is "staged" or "unstaged";
        var stage = scope.Kind == "unstaged";
        Button Write(string title, string kind, LocalFile[] targets)
        {
            var warning = kind == "restore" ? AppStrings.Current[AppStringKeys.NativeThisCannotBeUndoneUntrackedFilesWill] : "";
            return ConfirmButton(title, warning + string.Join("\n", LocalScope.Paths(targets)), () =>
                ForgeMutation(async () =>
                {
                    _localUndo = null;
                    _localUndo = await client.WriteAsync(scope, kind, targets);
                }));
        }
        if (writable && visible.Length > 1)
            files.Children.Add(Write(stage ? AppStrings.Current.Format(AppStringKeys.NativeStageFiles, visible.Length) : AppStrings.Current.Format(AppStringKeys.NativeUnstageFiles, visible.Length),
                stage ? "stage" : "unstage", visible));
        picker.SelectionChanged += (_, _) =>
        {
            detail.Children.Clear();
            if (picker.SelectedIndex < 0) return;
            var file = visible[picker.SelectedIndex];
            var status = file.Status switch
            {
                "added" => file.Untracked ? AppStrings.Current[AppStringKeys.NativeUntracked] : AppStrings.Current[AppStringKeys.NativeAdded], "deleted" => AppStrings.Current[AppStringKeys.NativeDeleted],
                "renamed" => AppStrings.Current[AppStringKeys.NativeRenamed], "modified" => AppStrings.Current[AppStringKeys.NativeModified], _ => file.Status
            };
            detail.Children.Add(Label($"{status} · {(file.PreviousPath == null ? "" : file.PreviousPath + " → ")}{file.Path}", 14, heading: true));
            if (file.Binary || file.Oversized || file.Submodule)
                detail.Children.Add(Label(file.Binary ? AppStrings.Current[AppStringKeys.NativeBinaryFile] : file.Submodule ? AppStrings.Current[AppStringKeys.NativeSubmodule] : AppStrings.Current[AppStringKeys.NativeLargeFileLimitedDiff]));
            if (writable)
            {
                detail.Children.Add(Write(stage ? AppStrings.Current[AppStringKeys.NativeStageFile] : AppStrings.Current[AppStringKeys.NativeUnstageFile], stage ? "stage" : "unstage", [file]));
                if (stage && !file.Submodule && (file.Untracked || file.Status is "modified" or "deleted"))
                    detail.Children.Add(Write(file.Untracked ? AppStrings.Current[AppStringKeys.NativeDeleteUntrackedFile] : AppStrings.Current[AppStringKeys.NativeDiscardUnstagedChanges], "restore", [file]));
            }
            var ranges = kept?[file.Path].Ranges;
            var text = Label("");
            text.IsTextSelectionEnabled = true;
            text.FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas");
            text.TextWrapping = TextWrapping.Wrap;
            void Diff(bool filtered)
            {
                var hunks = file.Hunks.Where(hunk => !filtered || hunk.Matches(ranges));
                text.Text = string.Join("\n", hunks.Select(hunk =>
                    $"@@ -{hunk.OldStart},{hunk.OldLines} +{hunk.NewStart},{hunk.NewLines} @@\n" + string.Join("\n", hunk.Lines)));
            }
            Diff(true);
            if (ranges != null) detail.Children.Add(Command(AppStrings.Current[AppStringKeys.NativeShowMatchingHunksOnly], () => { Diff(true); return Task.CompletedTask; }));
            detail.Children.Add(Command(AppStrings.Current[AppStringKeys.NativeShowFullDiff], () => { Diff(false); return Task.CompletedTask; }));
            if (!file.Binary && !file.Submodule && file.Status != "deleted")
                detail.Children.Add(Command(AppStrings.Current[AppStringKeys.NativeReadNewFile], async () => text.Text = await client.TextAsync(scope, file.Path)));
            detail.Children.Add(new ScrollViewer { Content = text, MaxHeight = 520 });
        };
        picker.SelectedIndex = 0;
    }
}
