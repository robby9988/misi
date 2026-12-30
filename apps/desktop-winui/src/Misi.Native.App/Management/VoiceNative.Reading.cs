using Misi.Native.Core.Experience;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.VoiceNative;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private async Task ReadingControls(VoiceClient client, ReadingStatus status)
    {
        if (status.Synthesis is not { } facts)
        {
            Body.Children.Add(EmptyCard("\uE767", AppStrings.Current[AppStringKeys.NativeNoNarrationServiceAvailable], "当前主机未配置朗读合成服务。"));
            return;
        }
        var panel = new StackPanel { Spacing = 10 };
        var state = Label("");
        var account = Nav(AppStrings.Current[AppStringKeys.OnboardingAccountAction], "",
            () => _owner.OpenPreferencesFromManagement(account: true));
        var voice = VoiceMenu(AppStrings.Current[AppStringKeys.NativeVoice], facts.Voices, facts.Voice);
        var language = VoiceMenu(AppStrings.Current[AppStringKeys.NativePreviewLanguage], [AppStrings.Current[AppStringKeys.NativeChinese], "English", AppStrings.Current[AppStringKeys.NativeJapanese]], AppStrings.Current[AppStringKeys.NativeChinese]);
        Action<ReadingStatus> applySnapshot = null!;
        var save = ConfirmButton(AppStrings.Current[AppStringKeys.NativeSaveVoice], AppStrings.Current[AppStringKeys.NativeUseThisVoiceForFutureNarration],
            () => VoiceAction(async () =>
            {
                applySnapshot(await client.SaveVoice((string)voice.SelectedItem, Token));
                Notice(AppStrings.Current[AppStringKeys.NativeVoiceSavedAndVerified]);
            }));
        var sample = ConfirmButton(AppStrings.Current[AppStringKeys.NativePreview], AppStrings.Current[AppStringKeys.NativeSynthesizingTheExampleMayIncurChargesContinue],
            () => VoiceAction(() => PlayVoice(async (ct, progress) =>
            {
                var code = language.SelectedIndex switch { 0 => "zh", 2 => "ja", _ => "en" };
                var wave = await VoiceClient.Receive(client.Sample((string)voice.SelectedItem, code, ct),
                    status.Synthesis!.SampleRate, ct);
                progress.Text = AppStrings.Current[AppStringKeys.NativePlayingPreview];
                await PlayWave(wave, ct);
            })));
        var replies = new ComboBox { Header = AppStrings.Current[AppStringKeys.NativeAssistantRepliesInTheLastMessages], HorizontalAlignment = HorizontalAlignment.Stretch };
        var read = ConfirmButton(AppStrings.Current[AppStringKeys.NativeReadSelectedReply], AppStrings.Current[AppStringKeys.NativeReadingThisReplyWithTheSavedVoice],
            () => VoiceAction(() => PlayVoice(async (ct, progress) =>
            {
                var target = (ReadingTarget)((ComboBoxItem)replies.SelectedItem).Tag;
                var plan = await client.Plan(target, ct);
                if (plan.Segments.Length == 0) throw new InvalidDataException(AppStrings.Current[AppStringKeys.NativeNoReadableTextInThisReply]);
                for (int i = 0; i < plan.Segments.Length; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    progress.Text = AppStrings.Current.Format(AppStringKeys.NativeSynthesizingPart, i + 1, plan.Segments.Length);
                    var wave = await VoiceClient.Receive(client.Synthesize(target, plan, plan.Segments[i], ct), plan.SampleRate, ct);
                    progress.Text = AppStrings.Current.Format(AppStringKeys.NativePlayingPart, i + 1, plan.Segments.Length);
                    await PlayWave(wave, ct);
                }
            })), true);

        void Update(ReadingStatus snapshot)
        {
            status = snapshot;
            var current = snapshot.Synthesis;
            account.Visibility = snapshot.State == "sign-in-required" ? Visibility.Visible : Visibility.Collapsed;
            state.Text = snapshot.State switch
            {
                "ready" => AppStrings.Current.Format(AppStringKeys.NativeCurrentVoice, current?.Voice),
                "sign-in-required" => AppStrings.Current[AppStringKeys.NativeNarrationSignIn],
                _ => AppStrings.Current[AppStringKeys.NativeNarrationUnavailableRefresh]
            };
            // While saving, the disabled parent also makes save.IsEnabled read false.
            bool available = current?.Voices.Contains(voice.SelectedItem as string) == true;
            save.IsEnabled = available;
            sample.IsEnabled = available && snapshot.State == "ready";
            read.IsEnabled = snapshot.State == "ready" && replies.SelectedIndex >= 0;
        }

        applySnapshot = Update;
        voice.SelectionChanged += (_, _) => Update(status);
        foreach (var child in new FrameworkElement[] { voice, language, state, account, ActionBar(save, sample) })
            panel.Children.Add(child);
        Body.Children.Add(Tray(SurfaceCard(panel)));
        Update(status);
        ObserveWhileVisible(state, client.FollowReading, frame => Update(VoiceClient.Decode<ReadingStatus>(frame)));
        if (_session == null) { panel.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeOpenATaskToReadRepliesAloud])); return; }
        var page = await Api.GetSessionEventsPageAsync(_session, ct: Token);
        foreach (var record in page.GetProperty("records").EnumerateArray().Reverse())
        {
            if (!record.TryGetProperty("event", out var item) || Field(item, "type") != "assistant/message") continue;
            var message = item.GetProperty("data").GetProperty("message");
            var text = string.Concat(message.GetProperty("content").EnumerateArray()
                .Where(part => Field(part, "type") == "text").Select(part => Field(part, "text"))).Trim();
            if (text.Length == 0 || message.GetProperty("id").GetString() is not string id) continue;
            var caption = text.ReplaceLineEndings(" ");
            replies.Items.Add(new ComboBoxItem
            {
                Content = caption.Length > 64 ? caption[..64] + "…" : caption,
                Tag = new ReadingTarget(_session, id)
            });
        }
        if (replies.Items.Count == 0) { panel.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeNoRecentRepliesToReadAloud])); return; }
        replies.SelectedIndex = 0;
        panel.Children.Add(replies);
        panel.Children.Add(read);
        Update(status);
    }
}
