using Misi.Native.Core.Experience;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.ForgeReview;
using Misi.Native.Core.Protocol;
using System.Text.Json;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private ReviewClient Reviews => new(Api.Rpc, Api.Mux, Token);
    private string _reviewRepository = "";
    private string _reviewSearch = "";
    private int _reviewFilter;
    private string? _reviewUrl;
    private readonly StackPanel _reviewContent = new() { Spacing = 10 };

    private async Task ForgeReview()
    {
        _reviewContent.Children.Clear();
        Body.Children.Add(_reviewContent);
        if (_reviewUrl is string url)
        {
            _reviewContent.Children.Add(Command(AppStrings.Current[AppStringKeys.NativeBackToReviews], () => ReviewLists(false)));
            await ReviewDetail(url, true);
        }
        else await ReviewLists(false);
    }

    private void ReviewShow(StackPanel page)
    {
        Token.ThrowIfCancellationRequested();
        _reviewContent.Children.Clear();
        _reviewContent.Children.Add(page);
        Scroller.ChangeView(null, 0, null);
    }

    private TextBlock ReviewText(string text, bool code = false)
    {
        var block = Label(text);
        block.IsTextSelectionEnabled = true;
        if (code) block.FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas");
        return block;
    }

    private static TextBox ReviewInput(string header, bool multiline = false) => new()
    {
        Header = header, AcceptsReturn = multiline, TextWrapping = TextWrapping.Wrap,
        MinHeight = multiline ? 88 : 32, MaxHeight = 240,
    };

    private async Task ReviewLists(bool refresh)
    {
        var page = new StackPanel { Spacing = 10 };
        var direct = ReviewInput(AppStrings.Current[AppStringKeys.NativeChangeRequestUrl]);
        page.Children.Add(direct);
        page.Children.Add(Command(AppStrings.Current[AppStringKeys.NativeOpenReview], async () =>
        {
            if (string.IsNullOrWhiteSpace(direct.Text)) { Notice(AppStrings.Current[AppStringKeys.NativeEnterAChangeRequestUrl]); return; }
            await ReviewDetail(direct.Text.Trim(), false);
        }));
        var repository = ReviewInput(AppStrings.Current[AppStringKeys.NativeRepositoryHostOwnerRepositoryBlankForAll]);
        repository.Text = _reviewRepository;
        var search = ReviewInput(AppStrings.Current[AppStringKeys.NativeSearchLoadedTitlesAuthorsOrUrls]);
        search.Text = _reviewSearch;
        var filter = new ComboBox { Header = AppStrings.Current[AppStringKeys.NativeReviewScope], ItemsSource = new[] { AppStrings.Current[AppStringKeys.NativeRequestedFromMe], AppStrings.Current[AppStringKeys.NativeCreatedByMe], AppStrings.Current[AppStringKeys.NativeInvolvingMe] },
            SelectedIndex = _reviewFilter, HorizontalAlignment = HorizontalAlignment.Stretch };
        page.Children.Add(repository);
        page.Children.Add(filter);
        page.Children.Add(search);
        var results = new StackPanel { Spacing = 10 };
        ReviewInbox? inbox = null;
        void Render()
        {
            if (inbox == null || filter.SelectedIndex < 0) return;
            _reviewFilter = filter.SelectedIndex;
            _reviewSearch = search.Text.Trim();
            string key = _reviewFilter switch { 0 => "review-requested", 1 => "authored", _ => "involved" };
            results.Children.Clear();
            if (inbox.Count is int count) results.Children.Add(Label(AppStrings.Current.Format(AppStringKeys.NativeAwaitingMyReviewAcrossRepositories, count), 16, heading: true));
            var hosts = inbox.Lists.Rows("hosts");
            if (!hosts.Any()) results.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeNoProviderAvailableCheckRepositoryAndExtension]));
            foreach (var host in hosts)
            {
                var list = host.Part("lists").Part(key);
                results.Children.Add(Label($"{host.TextOf("host")}   {host.TextOf("viewer")}", 15, heading: true));
                if (list.ValueKind != JsonValueKind.Object) { results.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeFilterUnsupportedByThisHost])); continue; }
                if (list.Part("failure").ValueKind == JsonValueKind.Object)
                    results.Children.Add(ReviewText(AppStrings.Current.Format(AppStringKeys.NativeLoadFailedResultsMayBeStale, list.Part("failure").TextOf("code"), host.TextOf("signIn"))));
                if (list.Part("items").ValueKind != JsonValueKind.Array) continue;
                var matches = list.Rows("items").Where(item =>
                    $"{item.TextOf("title")} {item.Part("author").TextOf("login")} {item.TextOf("url")}"
                        .Contains(_reviewSearch, StringComparison.OrdinalIgnoreCase)).ToArray();
                results.Children.Add(Label(AppStrings.Current.Format(AppStringKeys.NativeMatchesLoaded, matches.Length, list.Part("items").GetArrayLength(), list.TextOf("total")), 13, Secondary));
                foreach (var item in matches)
                {
                    var url = item.GetProperty("url").GetString()!;
                    var reference = item.Part("ref");
                    var repo = reference.Part("repository");
                    var subtitle = $"{repo.TextOf("owner")}/{repo.TextOf("name")} #{reference.TextOf("number")} · {item.Part("author").TextOf("login")}\n" +
                        $"{item.TextOf("reviewDecision")} · {item.TextOf("checksRollup")} · {item.TextOf("updatedAt")}";
                    results.Children.Add(Feature("\uE8A5", (item.Flag("draft") ? AppStrings.Current[AppStringKeys.NativeDraft] : "") + item.TextOf("title"),
                        subtitle, Command(AppStrings.Current[AppStringKeys.NativeView], () => ReviewDetail(url, false))));
                }
            }
        }
        async Task Fetch(bool force)
        {
            ReviewRepository? scope;
            try { scope = ReviewRepository.Parse(repository.Text); }
            catch (ArgumentException error) { Notice(error.Message); return; }
            inbox = await Reviews.Inbox(scope, force);
            _reviewRepository = repository.Text;
            Render();
        }
        filter.SelectionChanged += (_, _) => Render();
        search.TextChanged += (_, _) => Render();
        page.Children.Add(Command(AppStrings.Current[AppStringKeys.NativeRefreshRepositories], () => Fetch(true), true));
        page.Children.Add(results);
        _reviewUrl = null;
        ReviewShow(page);
        await Fetch(refresh);
    }

    private async Task ReviewDetail(string url, bool refresh)
    {
        var reviews = Reviews;
        var stream = await reviews.WatchDetail(url, Token);
        StackPanel? page = null;
        JsonElement frame;
        try
        {
            frame = await reviews.Detail(stream, url, refresh);
            page = ShowReviewDetail(url, frame);
        }
        finally
        {
            if (page == null) await stream.DisposeAsync();
        }
        if (page != null) _ = KeepReviewOpen(page, stream, frame.Part("snapshot").TextOf("headSha"));
    }

    // The Host retains the change request snapshot only while it has a watcher.
    private async Task KeepReviewOpen(StackPanel page, MuxStreamHandle stream, string? frameHead)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(Token);
        void Stop(object sender, RoutedEventArgs args) => lifetime.Cancel();
        page.Unloaded += Stop;
        try
        {
            await foreach (var item in stream.Reader.ReadAllAsync(lifetime.Token))
            {
                if (lifetime.IsCancellationRequested) return;
                var head = item.Value.Part("snapshot").TextOf("headSha");
                if (!string.IsNullOrEmpty(head) && head != frameHead)
                    Notice(AppStrings.Current[AppStringKeys.NativeNewCommitsRefreshTheChangeRequestTo]);
            }
            if (!lifetime.IsCancellationRequested) Notice(AppStrings.Current[AppStringKeys.NativeReviewConnectionClosedRefreshTheRequest], true);
        }
        catch (Exception) when (lifetime.IsCancellationRequested) { }
        catch (Exception) { Notice(AppStrings.Current[AppStringKeys.NativeReviewDisconnectedRefreshTheRequest], true); }
        finally
        {
            page.Unloaded -= Stop;
            await stream.DisposeAsync();
        }
    }

    private StackPanel? ShowReviewDetail(string url, JsonElement frame)
    {
        var snapshot = frame.Part("snapshot");
        var page = new StackPanel { Spacing = 10 };
        page.Children.Add(Command(AppStrings.Current[AppStringKeys.NativeBackToReviews], () => ReviewLists(false)));
        page.Children.Add(ReviewText(url));
        page.Children.Add(Command(AppStrings.Current[AppStringKeys.NativeRefreshChangeRequest], () => ReviewDetail(url, true)));
        if (frame.Part("update").Part("failure").ValueKind == JsonValueKind.Object)
        {
            Notice(AppStrings.Current.Format(AppStringKeys.NativeCouldNotLoadChangeRequestCheckAccess, frame.Part("update").Part("failure").TextOf("code")), true);
            return null;
        }
        var head = snapshot.GetProperty("headSha").GetString()!;
        ArgumentException.ThrowIfNullOrWhiteSpace(head);
        page.Children.Add(Label(snapshot.TextOf("title"), 19, heading: true));
        page.Children.Add(ReviewText(AppStrings.Current.Format(AppStringKeys.NativeN, snapshot.TextOf("author"), snapshot.TextOf("state"), (snapshot.Flag("draft") ? AppStrings.Current[AppStringKeys.NativeDraftText] : "")) +
            $"{snapshot.TextOf("headBranch")} → {snapshot.TextOf("baseBranch")}   +{snapshot.TextOf("additions")} −{snapshot.TextOf("deletions")}\n{head}"));
        page.Children.Add(Label(AppStrings.Current.Format(AppStringKeys.NativeReviewChecksMergeUnresolved, snapshot.TextOf("reviewDecision"), snapshot.TextOf("checksRollup"), snapshot.TextOf("mergeability"), snapshot.TextOf("unresolvedThreads"))));
        var content = new StackPanel { Spacing = 10 };
        async Task Show(Func<Task<StackPanel>> read)
        {
            var section = await read();
            content.Children.Clear();
            content.Children.Add(section);
            section.StartBringIntoView();
        }
        Task Overview() => Show(() => ReviewOverview(url, head, snapshot, Overview));
        Task Conversation() => Show(() => ReviewConversation(url, head, Conversation));
        Task Changes() => Show(() => ReviewFiles(url, head, null, Conversation));
        Task Checks() => Show(() => ReviewChecks(url, head, Checks));
        page.Children.Add(Command(AppStrings.Current[AppStringKeys.NativeDescriptionAndActivity], Overview));
        page.Children.Add(Command(AppStrings.Current[AppStringKeys.NativeFileDifferences], Changes));
        page.Children.Add(Command(AppStrings.Current[AppStringKeys.NativeDiscussAndSubmitReview], Conversation));
        page.Children.Add(Command(AppStrings.Current[AppStringKeys.NativeCheckResults], Checks));
        page.Children.Add(Command(AppStrings.Current[AppStringKeys.NativeCommitHistory], () => Show(() => ReviewCommits(url, head, range =>
            Show(() => ReviewFiles(url, head, range, Conversation))))));
        ReviewActions(page, url, head, snapshot);
        page.Children.Add(content);
        _reviewUrl = url;
        ReviewShow(page);
        return page;
    }

    private Button ReviewConfirm(string title, string target, Func<Task> write, Func<Task>? read,
        TextBox? input = null, bool required = false) => Command(title, async () =>
    {
        if (required && string.IsNullOrWhiteSpace(input?.Text)) { Notice(AppStrings.Current[AppStringKeys.NativeEnterContentFirst]); return; }
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = title,
            Content = new ScrollViewer { MaxHeight = 320, Content = ReviewText(target + (input == null ? "" : "\n\n" + input.Text)) },
            PrimaryButtonText = AppStrings.Current[AppStringKeys.NativeConfirmText], CloseButtonText = AppStrings.Current[AppStringKeys.NativeCancel], DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || Token.IsCancellationRequested) return;
        try { await write(); }
        catch (RemoteError error) when (error.Code is "forgePanel/stale-head" or "forgePanel/action-failed")
        {
            Notice(error.Code == "forgePanel/stale-head" ? AppStrings.Current[AppStringKeys.NativeCommitsChangedRefreshAndReviewAgain] : AppStrings.Current[AppStringKeys.NativeProviderRefusedTheActionCheckPermissionsAnd], true);
            return;
        }
        catch (Exception) when (!Token.IsCancellationRequested)
        {
            Notice(AppStrings.Current[AppStringKeys.NativeOutcomeUnknownRefreshAndVerifyBeforeRetrying], true);
            return;
        }
        if (input != null) input.Text = "";
        Notice(AppStrings.Current[AppStringKeys.NativeServiceAcceptedTheOperation]);
        if (read == null) return;
        try { await read(); }
        catch (Exception) when (!Token.IsCancellationRequested)
        {
            Notice(AppStrings.Current[AppStringKeys.NativeServiceAcceptedTheOperationRefreshToVerify], true);
        }
    });
}
