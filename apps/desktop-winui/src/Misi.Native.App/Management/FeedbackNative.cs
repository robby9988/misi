using Misi.Native.Core.Experience;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.FeedbackNative;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private static (string? Id, string Title)[] FeedbackCategories =>
    [
        (null, AppStrings.Current[AppStringKeys.NativeUncategorized]), ("task-result", AppStrings.Current[AppStringKeys.NativeTaskOutcome]), ("instruction-following", AppStrings.Current[AppStringKeys.NativeInstructionFollowing]),
        ("product-interaction", AppStrings.Current[AppStringKeys.NativeInteraction]), ("service-stability", AppStrings.Current[AppStringKeys.NativeReliability]),
        ("resource-cost", AppStrings.Current[AppStringKeys.NativeResourceUsage]), ("security-privacy-permission", AppStrings.Current[AppStringKeys.NativeSecurityPrivacyAndPermissions]), ("other", AppStrings.Current[AppStringKeys.NativeOther]),
    ];

    private async Task FeedbackNative()
    {
        if (!HasSession()) return;
        var client = new FeedbackClient(Api.Rpc, _session!);
        var state = new StackPanel();
        state.Loaded += async (_, _) => await FollowReading(state, client);
        Body.Children.Add(state);
        Body.Children.Add(Feature("\uE939", AppStrings.Current[AppStringKeys.NativeTaskFeedback], AppStrings.Current[AppStringKeys.NativeEachSubmissionIsRecordedInTaskHistory],
            Command(AppStrings.Current[AppStringKeys.NativeWriteFeedback], async () =>
            {
                try
                {
                    if (await EditFeedback(this, client, null, null, Token))
                    {
                        await LoadAsync();
                        Notice(AppStrings.Current[AppStringKeys.NativeTaskFeedbackVerified]);
                    }
                }
                catch (FeedbackFailure error) { Notice(error.Message, true); }
            }, primary: true)));

        var history = await client.HistoryAsync(Token);
        var ratings = new Dictionary<string, MessageRating>();
        bool available = true;
        try { ratings = await client.ListAsync(Token); }
        catch (Exception) when (!Token.IsCancellationRequested)
        {
            available = false;
            Line(AppStrings.Current[AppStringKeys.NativeMessageRatingsUnavailableRefreshToRetry]);
        }

        void RenderPage(FeedbackHistory page)
        {
            var items = new StackPanel { Spacing = 8 };
            foreach (var remark in page.Remarks.AsEnumerable().Reverse())
                items.Children.Add(Feature("\uE8BD", AppStrings.Current.Format(AppStringKeys.NativeTaskFeedbackText, remark.Seq, CategoryName(remark.Category)),
                    remark.Text ?? AppStrings.Current[AppStringKeys.NativeRequestTaskReview]));
            if (available)
            {
                foreach (var target in page.Messages.AsEnumerable().Reverse())
                {
                    var current = ratings.GetValueOrDefault(target.MessageId);
                    var slot = new StackPanel();
                    void RenderRating()
                    {
                        var preview = target.Preview;
                        if (preview.Length > 160) preview = preview[..160] + "…";
                        var title = AppStrings.Current.Format(AppStringKeys.NativeAssistantMessage, target.Seq);
                        if (current != null)
                        {
                            title += (current.Rating == "positive" ? AppStrings.Current[AppStringKeys.NativeHelpful] : AppStrings.Current[AppStringKeys.NativeUnhelpful]) + " · " + CategoryName(current.Category);
                            if (current.Note != null) preview += AppStrings.Current[AppStringKeys.NativeNfeedbackDetails] + current.Note;
                        }
                        var edit = Command(current == null ? AppStrings.Current[AppStringKeys.NativeRate] : AppStrings.Current[AppStringKeys.NativeEditOrWithdraw], async () =>
                        {
                            try
                            {
                                if (!await EditFeedback(this, client, target, current, Token)) return;
                                Notice(AppStrings.Current[AppStringKeys.NativeMessageFeedbackVerified]);
                            }
                            catch (FeedbackFailure error) { Notice(error.Message, true); }
                            current = (await client.ListAsync(Token)).GetValueOrDefault(target.MessageId);
                            RenderRating();
                        });
                        slot.Children.Clear();
                        slot.Children.Add(Feature("\uE8F2", title, preview, edit, current != null));
                    }
                    RenderRating();
                    items.Children.Add(slot);
                }
            }
            if (items.Children.Count > 0) Body.Children.Add(SectionTray("消息评价与反馈记录", null, items));
            if (page.Messages.Count == 0 && page.Remarks.Count == 0)
                Body.Children.Add(EmptyCard("\uE939", AppStrings.Current[AppStringKeys.NativeNoAssistantMessagesToRateOnThis], "完成一轮对话后，可在此对每条助手回复评分或提交任务反馈。", "返回工作区", _close));
            if (page.Tools.Count > 0)
            {
                var tools = new ComboBox { Header = AppStrings.Current[AppStringKeys.NativeToolResults], HorizontalAlignment = HorizontalAlignment.Stretch,
                    ItemsSource = page.Tools.AsEnumerable().Reverse().Select(t => $"#{t.Seq} · {t.Name}").ToArray(),
                    SelectedIndex = 0 };
                Body.Children.Add(SurfaceCard(new StackPanel
                {
                    Spacing = 10,
                    Children =
                    {
                        tools,
                        ActionBar(Command(AppStrings.Current[AppStringKeys.NativeViewLiveResult], () => InspectResult(page.Tools[page.Tools.Count - 1 - tools.SelectedIndex]), primary: true)),
                    },
                }));
            }
            if (page.BeforeSeq is long before)
            {
                Button earlier = null!;
                earlier = Command(AppStrings.Current[AppStringKeys.NativeLoadEarlierRecords], async () =>
                {
                    var older = await client.HistoryAsync(Token, before);
                    Body.Children.Remove(earlier);
                    RenderPage(older);
                });
                Body.Children.Add(earlier);
            }
        }
        RenderPage(history);
    }

    private static string CategoryName(string? id) => FeedbackCategories.First(x => x.Id == id).Title;

    internal static async Task<bool> EditFeedback(FrameworkElement owner, FeedbackClient client,
        FeedbackTarget? target, MessageRating? current, CancellationToken ct)
    {
        var panel = new StackPanel { Spacing = 12 };
        var rating = new ComboBox { Header = AppStrings.Current[AppStringKeys.NativeRate], ItemsSource = new[] { AppStrings.Current[AppStringKeys.NativeHelpfulText], AppStrings.Current[AppStringKeys.NativeUnhelpfulText] },
            SelectedIndex = current?.Rating switch { "positive" => 0, "negative" => 1, _ => -1 },
            HorizontalAlignment = HorizontalAlignment.Stretch };
        if (target != null)
        {
            panel.Children.Add(new TextBlock { Text = target.Preview, TextWrapping = TextWrapping.Wrap,
                MaxLines = 5, TextTrimming = TextTrimming.CharacterEllipsis });
            panel.Children.Add(rating);
        }
        var category = new ComboBox { Header = AppStrings.Current[AppStringKeys.NativeCategory], ItemsSource = FeedbackCategories.Select(x => x.Title).ToArray(),
            SelectedIndex = Array.FindIndex(FeedbackCategories, x => x.Id == current?.Category),
            HorizontalAlignment = HorizontalAlignment.Stretch };
        var note = new TextBox { Header = AppStrings.Current[AppStringKeys.NativeDetailsOptional], AcceptsReturn = true, MinHeight = 86, MaxHeight = 180,
            TextWrapping = TextWrapping.Wrap, Text = current?.Note ?? "" };
        panel.Children.Add(category);
        panel.Children.Add(note);
        panel.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Text = target == null
            ? AppStrings.Current[AppStringKeys.NativeSubmittingRequestsAReviewAndMayInclude]
            : AppStrings.Current[AppStringKeys.NativeSubmitToSaveYourRatingAndComments] });
        var dialog = new ContentDialog
        {
            XamlRoot = owner.XamlRoot, RequestedTheme = owner.ActualTheme,
            Title = target == null ? AppStrings.Current[AppStringKeys.NativeTaskFeedback] : AppStrings.Current.Format(AppStringKeys.NativeMessageFeedback, target.Seq),
            Content = new ScrollViewer { Content = panel, MaxHeight = 420 },
            PrimaryButtonText = AppStrings.Current[AppStringKeys.NativeConfirmSubmission], SecondaryButtonText = current == null ? "" : AppStrings.Current[AppStringKeys.NativeConfirmWithdrawal],
            IsPrimaryButtonEnabled = target == null || rating.SelectedIndex >= 0, CloseButtonText = AppStrings.Current[AppStringKeys.NativeCancel],
        };
        rating.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = rating.SelectedIndex >= 0;
        var choice = await dialog.ShowAsync();
        if (choice == ContentDialogResult.None || ct.IsCancellationRequested) return false;
        var selected = FeedbackCategories[category.SelectedIndex].Id;
        if (choice == ContentDialogResult.Secondary && current != null) await client.DeleteAsync(current, ct);
        else if (target == null) await client.RecordAsync(note.Text, selected, ct);
        else await client.PutAsync(target.MessageId, current?.Version,
            rating.SelectedIndex == 0 ? "positive" : "negative", note.Text, selected, ct);
        return true;
    }
}
