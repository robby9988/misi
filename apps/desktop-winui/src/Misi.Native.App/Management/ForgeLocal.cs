using Misi.Native.Core.Experience;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.ForgeLocal;
using Misi.Native.Core.Protocol;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private LocalScope _localScope = new("unstaged");
    private LocalUndo? _localUndo;
    private string? _localRoot;

    private async Task ForgeLocal()
    {
        if (!HasSession()) return;
        var client = new ForgeLocalClient(Api, _session!, Token);
        var panel = await client.PanelAsync();
        var checkout = panel.GetProperty("checkout");
        var ready = Field(checkout, "state") == "ready";
        var directory = Field(panel, "directory");
        var summary = Field(checkout, "state") switch
        {
            "ready" => $"{Field(checkout.GetProperty("checkout"), "branch")} · {Field(checkout.GetProperty("checkout"), "commit")}",
            "failed" => Field(checkout, "message"),
            "none" => AppStrings.Current[AppStringKeys.NativeCurrentDirectoryIsOutsideAGitRepository],
            _ => AppStrings.Current[AppStringKeys.NativeCheckingRepository]
        };
        var repoCards = new StackPanel { Spacing = 8 };
        repoCards.Children.Add(Feature("\uE8B7", summary, directory));
        if (panel.GetProperty("repository") is { ValueKind: JsonValueKind.Object } repository)
        {
            var host = Field(repository, "host");
            var status = Label("", 13, Secondary);
            var check = Command(AppStrings.Current[AppStringKeys.NativeCheck] + host + AppStrings.Current[AppStringKeys.NativeSignInStatus], async () =>
            {
                var result = await client.ReadinessAsync(Field(repository, "forge"), host);
                status.Text = Field(result, "state") switch
                {
                    "ready" => AppStrings.Current[AppStringKeys.NativeSignedIn],
                    "unauthenticated" => AppStrings.Current[AppStringKeys.NativeSignInRequired] + Field(result, "message"),
                    _ => AppStrings.Current[AppStringKeys.NativeServiceUnavailable] + Field(result, "message")
                };
                if (result.GetProperty("signIn") is { ValueKind: JsonValueKind.Object } signIn)
                    status.Text += "\n" + Field(signIn, "command");
                status.IsTextSelectionEnabled = true;
            });
            repoCards.Children.Add(SurfaceCard(new StackPanel { Spacing = 8, Children = { ActionBar(check), status } }));
        }
        Body.Children.Add(SectionTray("仓库与分支状态", null, repoCards));

        var tree = new StackPanel { Spacing = 8 };
        var lastTree = panel.GetProperty("worktree").GetRawText();
        ForgeTree(tree, panel.GetProperty("worktree"), client, directory);
        Body.Children.Add(Tray(new Expander { Header = AppStrings.Current[AppStringKeys.NativeManageWorktrees], Content = tree,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            IsExpanded = !ready || panel.GetProperty("worktree").GetProperty("waiting").ValueKind == JsonValueKind.String }));
        var changes = new StackPanel { Spacing = 10 };
        var changeHost = new ContentControl { Content = changes, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        Body.Children.Add(changeHost);
        ObserveWhileVisible(changes,
            ct => Api.ForgePanelFollowAsync(new { sessionId = _session }, ct), frame =>
            {
                var current = frame.GetProperty("worktree");
                if (current.GetRawText() != lastTree)
                {
                    lastTree = current.GetRawText();
                    ForgeTree(tree, current, client, Field(frame, "directory"));
                }
                if (Field(frame, "directory") != directory || frame.GetProperty("checkout").GetRawText() != checkout.GetRawText())
                {
                    changeHost.IsEnabled = false;
                    _localUndo = null;
                    Notice(AppStrings.Current[AppStringKeys.NativeDirectoryOrBranchChangedRefresh], true);
                }
            });
        if (!ready) return;
        var root = Field(checkout.GetProperty("checkout"), "root");
        if (_localRoot != root)
        {
            _localRoot = root;
            _localUndo = null;
            _localScope = new("unstaged");
        }
        try { await ForgeLocalChanges(changes, client); }
        catch (RemoteError error) when (!Token.IsCancellationRequested)
        {
            Notice(error.Code switch
            {
                "forgePanel/no-working-tree" => AppStrings.Current[AppStringKeys.NativeNoCheckoutForThisBranchUseBranch],
                "forgePanel/diff-too-large" => AppStrings.Current[AppStringKeys.NativeDiffExceedsTheHostLimitNarrowThe],
                "forgePanel/no-fork-point" => AppStrings.Current[AppStringKeys.NativeNoCommonAncestorChooseAnotherBase],
                _ => AppStrings.Current.Format(AppStringKeys.NativeFailedToLoadLocalChangesCheckThe, error.Code)
            }, true);
        }
    }

    private async Task ForgeMutation(Func<Task> write)
    {
        string? failure = null;
        try { await write(); }
        catch (Exception error) when (!Token.IsCancellationRequested)
        {
            failure = error is RemoteError remote ? remote.Code switch
            {
                "forgePanel/local-stale" => AppStrings.Current[AppStringKeys.NativeFileChangedReviewTheDiffAgain],
                "forgePanel/local-path-replaced" => AppStrings.Current[AppStringKeys.NativeADirectoryReplacedTheFileCheckThe],
                "forgePanel/branch-exists" => AppStrings.Current[AppStringKeys.NativeBranchAlreadyExistsChooseAnotherName],
                "forgePanel/invalid-name" => AppStrings.Current[AppStringKeys.NativeInvalidBranchName],
                "forgePanel/session-busy" => AppStrings.Current[AppStringKeys.NativeTaskBusyTryLater],
                _ => AppStrings.Current.Format(AppStringKeys.NativeOperationUnconfirmedVerifyStatus, remote.Code)
            } : AppStrings.Current[AppStringKeys.NativeOutcomeUnknownVerifyStatus];
        }
        Token.ThrowIfCancellationRequested();
        try { await LoadAsync(); }
        catch (Exception) when (!Token.IsCancellationRequested)
        {
            Notice((failure ?? AppStrings.Current[AppStringKeys.NativeHostAcceptedTheOperation]) + AppStrings.Current[AppStringKeys.NativeRefreshToVerifyTheResult], true);
            return;
        }
        if (failure != null) Notice(failure, true);
    }

    private void ForgeTree(StackPanel tree, JsonElement state, ForgeLocalClient client, string directory)
    {
        tree.Children.Clear();
        var request = state.GetProperty("request");
        var creation = state.GetProperty("creation");
        var failure = state.GetProperty("failure");
        var created = state.GetProperty("created");
        void Action(string title, string detail, Func<Task> write) =>
            tree.Children.Add(ConfirmButton(title, detail, () => ForgeMutation(write)));

        if (request.ValueKind == JsonValueKind.Object)
            tree.Children.Add(Label(AppStrings.Current.Format(AppStringKeys.NativeRequestedBase, request.GetProperty("name").GetString() ?? AppStrings.Current[AppStringKeys.NativeAutomaticName], request.GetProperty("from").GetString() ?? "HEAD")));
        if (creation.ValueKind == JsonValueKind.Object)
        {
            tree.Children.Add(Label(AppStrings.Current.Format(AppStringKeys.NativeCreating, Field(creation, "branch"), Field(creation, "phase"))));
            if (creation.GetProperty("held").GetBoolean())
                Action(AppStrings.Current[AppStringKeys.NativeStopCreation], AppStrings.Current[AppStringKeys.NativeStopCreationAndKeepPendingMessagesQueued], client.StopAsync);
        }
        else
        {
            if (failure.ValueKind == JsonValueKind.Object) tree.Children.Add(Label(Field(failure, "message")));
            if (Field(state, "waiting") == "creation")
            {
                Action(AppStrings.Current[AppStringKeys.NativeRetryCreation], AppStrings.Current[AppStringKeys.NativeFetchTheBranchAgainCreateTheWorktree], () => client.RetryAsync(true));
                if (failure.ValueKind == JsonValueKind.Object && Field(failure, "phase") == "fetch")
                    Action(AppStrings.Current[AppStringKeys.NativeUseFetchedBranch], AppStrings.Current[AppStringKeys.NativeCreateFromExistingReferencesWithoutFetching], () => client.RetryAsync(false));
            }
            if (request.ValueKind == JsonValueKind.Object)
                Action(AppStrings.Current[AppStringKeys.NativeWithdrawRequest], AppStrings.Current[AppStringKeys.NativeWithdrawTheWorktreeRequestAndUseThe], client.CancelAsync);
            if (state.GetProperty("blocker").GetString() is string blocker)
                tree.Children.Add(Label(blocker switch
                {
                    "not-git" => AppStrings.Current[AppStringKeys.NativeWorktreesRequireAGitRepository],
                    "read-only" => AppStrings.Current[AppStringKeys.NativeWorkspaceIsReadOnly],
                    _ => AppStrings.Current[AppStringKeys.NativeRepositoryOutsideWritableRoots]
                }));
            else if (state.GetProperty("editable").GetBoolean()) ForgeRequest(tree, request, client);
            else if (created.ValueKind == JsonValueKind.Null) tree.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeCannotRequestAnotherWorktreeForThisTask]));
        }
        if (created.ValueKind == JsonValueKind.Object)
        {
            var path = Field(created, "path");
            tree.Children.Add(Label($"{Field(created, "branch")} · {path}"));
            if (state.GetProperty("restoration") is { ValueKind: JsonValueKind.Object } restoration)
                tree.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeRestoring] + Field(restoration, "phase")));
            else
            {
                if (state.GetProperty("missing") is { ValueKind: JsonValueKind.Object } missing)
                {
                    tree.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeMissingWorktreeDirectory]));
                    var note = missing.GetProperty("branchExists").ValueKind switch
                    {
                        JsonValueKind.False => AppStrings.Current[AppStringKeys.NativeOriginalBranchDeletedRecreateItFromThe],
                        JsonValueKind.True => AppStrings.Current[AppStringKeys.NativeUseExistingBranch],
                        _ => AppStrings.Current[AppStringKeys.NativeUnknownBranchStatus]
                    };
                    Action(AppStrings.Current[AppStringKeys.NativeRestoreWorktree], AppStrings.Current.Format(AppStringKeys.NativeCheckOutToAndResumeQueuedMessages, note, path), client.RestoreAsync);
                }
                if (directory != Field(created, "repositoryRoot"))
                    Action(AppStrings.Current[AppStringKeys.NativeContinueInOriginalProject], AppStrings.Current[AppStringKeys.NativeTheTaskWillLeaveThisWorktreeAnd] + Field(created, "repositoryRoot"), client.LeaveAsync);
            }
        }
        var cleanup = Label("");
        tree.Children.Add(Command(AppStrings.Current[AppStringKeys.NativeCheckArchiveCleanup], async () =>
        {
            var result = await client.CleanupAsync(null);
            if (result.ValueKind == JsonValueKind.Object && Field(result, "status") == "scheduled")
            {
                cleanup.Text = AppStrings.Current[AppStringKeys.NativeWaitingForCleanup];
                result = await client.CleanupAsync(result.GetProperty("revision").GetInt64());
            }
            cleanup.Text = result.ValueKind != JsonValueKind.Object ? AppStrings.Current[AppStringKeys.NativeNoCleanupRecords] : Field(result, "status") switch
            {
                "removed" => AppStrings.Current[AppStringKeys.NativeWorktreeRemoved], "retained" => AppStrings.Current[AppStringKeys.NativeWorktreeRetained], "failed" => AppStrings.Current[AppStringKeys.NativeCleanupFailedCheckTheDirectory], _ => AppStrings.Current[AppStringKeys.NativeAwaitingCleanup]
            };
        }));
        tree.Children.Add(cleanup);
    }

    private void ForgeRequest(StackPanel tree, JsonElement request, ForgeLocalClient client)
    {
        var existing = request.ValueKind == JsonValueKind.Object;
        var name = new TextBox { Header = AppStrings.Current[AppStringKeys.NativeNewBranchName], PlaceholderText = AppStrings.Current[AppStringKeys.NativeLeaveBlankForAutomaticNaming],
            Text = existing ? request.GetProperty("name").GetString() ?? "" : "" };
        var query = new TextBox { Header = AppStrings.Current[AppStringKeys.NativeFindStartingBranch] };
        var start = ForgePicker(AppStrings.Current[AppStringKeys.NativeStartingBranch]);
        start.Items.Add(AppStrings.Current[AppStringKeys.NativeCurrentHead]);
        if (existing && request.GetProperty("from").GetString() is string previous) start.Items.Add(previous);
        start.SelectedIndex = start.Items.Count - 1;
        tree.Children.Add(query);
        tree.Children.Add(Command(AppStrings.Current[AppStringKeys.NativeFindBranch], async () =>
        {
            var branches = await client.WorktreeBasesAsync(query.Text.Trim());
            start.Items.Clear();
            start.Items.Add(AppStrings.Current[AppStringKeys.NativeCurrentHead]);
            foreach (var branch in branches) start.Items.Add(branch.Ref);
            start.SelectedIndex = 0;
            if (branches.Length == 0) Notice(AppStrings.Current[AppStringKeys.NativeNoMatchingBranches]);
        }));
        tree.Children.Add(start);
        tree.Children.Add(name);
        tree.Children.Add(Command(existing ? AppStrings.Current[AppStringKeys.NativeEditWorktreeRequest] : AppStrings.Current[AppStringKeys.NativeRequestWorktree], async () =>
        {
            var from = start.SelectedIndex > 0 ? (string)start.SelectedItem : null;
            var branch = string.IsNullOrWhiteSpace(name.Text) ? null : name.Text.Trim();
            var dialog = new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = ActualTheme,
                Title = AppStrings.Current[AppStringKeys.NativeConfirmWorktreeRequest], Content = AppStrings.Current.Format(AppStringKeys.NativeBaseNnewBranchNcreateAndEnterThe, from ?? "HEAD", branch ?? AppStrings.Current[AppStringKeys.NativeAutomaticName]),
                PrimaryButtonText = AppStrings.Current[AppStringKeys.NativeConfirmText], CloseButtonText = AppStrings.Current[AppStringKeys.NativeCancel] };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && !Token.IsCancellationRequested)
                await ForgeMutation(() => client.RequestAsync(from, branch));
        }));
    }

    private static ComboBox ForgePicker(string header) =>
        new() { Header = header, MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
}
