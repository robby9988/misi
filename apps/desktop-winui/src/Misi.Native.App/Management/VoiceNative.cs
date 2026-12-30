using System.Text.Json;
using Misi.Native.Core.Experience;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.Protocol;
using Misi.Native.Core.VoiceNative;

namespace Misi.Native.App;

public sealed partial class MainWindow
{
    internal bool AppendVoiceDraft(string? session, string text)
    {
        if (_sending || _creating || session != _activeSessionId) return false;
        InsertSuggestion(text);
        return true;
    }
}

internal sealed partial class ManagementPage
{
    private async Task VoiceNative()
    {
        var client = new VoiceClient(Api.Rpc, Api.Mux);
        try { SpeechControls(client, await client.Catalog(Token)); }
        catch (RemoteError error) when (error.Code is "http/404" or "gateway/invocation-unavailable")
        {
            await OfferBundle("@deepseek-ai/dsh-experimental-voice-input-bundle", AppStrings.Current[AppStringKeys.NativeVoiceInput], AppStrings.Current[AppStringKeys.NativeTranscribeAudioIntoAnEditableDraft], "\uE720");
        }
        catch (Exception) when (!Token.IsCancellationRequested)
        {
            Body.Children.Add(EmptyCard("\uE720", AppStrings.Current[AppStringKeys.NativeCheckTheVoiceExtensionAndRefresh], "未能读取语音输入扩展状态。", "刷新", () => _ = RefreshAsync()));
        }

        Body.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeReadRepliesAloud], 15, heading: true));
        try
        {
            var status = VoiceClient.Decode<ReadingStatus>(await FirstFrame(client.FollowReading(Token)));
            await ReadingControls(client, status);
        }
        catch (RemoteError error) when (error.Code is "http/404" or "gateway/invocation-unavailable")
        {
            await OfferBundle("@deepseek-ai/dsh-read-aloud-bundle", AppStrings.Current[AppStringKeys.NativeReadAloud], AppStrings.Current[AppStringKeys.NativeChooseAVoiceAndPlayTaskReplies], "\uE767");
        }
        catch (Exception) when (!Token.IsCancellationRequested)
        {
            Body.Children.Add(EmptyCard("\uE767", AppStrings.Current[AppStringKeys.NativeCouldNotLoadNarrationOrRepliesRefresh], "请检查朗读服务与账户状态后重试。", "刷新", () => _ = RefreshAsync()));
        }
    }

    private static ComboBox VoiceMenu(string title, string[] options, string? selected) => new()
    {
        Header = title, ItemsSource = options, SelectedItem = selected,
        HorizontalAlignment = HorizontalAlignment.Stretch
    };

    private async Task VoiceAction(Func<Task> work)
    {
        try { await work(); }
        catch (OperationCanceledException) when (Token.IsCancellationRequested) { }
        catch (InvalidDataException error) { Notice(error.Message, true); }
        catch (UnauthorizedAccessException) { Notice(AppStrings.Current[AppStringKeys.NativeAllowDesktopMicrophoneAccessInWindowsPrivacy], true); }
        catch (RemoteError error)
        {
            Notice(error.Code switch
            {
                "readAloud/stale-plan" or "readAloud/message-not-found" => AppStrings.Current[AppStringKeys.NativeReplyOrVoiceChangedRefreshAndSelect],
                "readAloud/synthesis-failed" => NarrationFailure(error),
                "speech/transcription-failed" => AppStrings.Current[AppStringKeys.NativeTranscriptionFailedCheckServiceAndSignIn],
                "speech/invalid-audio" => AppStrings.Current[AppStringKeys.NativeInvalidRecordingFormatOrDurationRecordAgain],
                _ => AppStrings.Current[AppStringKeys.NativeUnconfirmedVoiceOperationRefreshToCheck]
            }, true);
        }
        catch (Exception) { Notice(AppStrings.Current[AppStringKeys.NativeVoiceOperationIncompleteCheckAudioDevicesAnd], true); }
    }

    private static string NarrationFailure(RemoteError error)
    {
        using var details = JsonDocument.Parse(error.DetailsJson ?? "{}");
        var root = details.RootElement;
        var code = root.ValueKind == JsonValueKind.Object ? Field(root, "code") : null;
        return AppStrings.Current[code switch
        {
            "api-key-invalid" or "sign-in-required" => AppStringKeys.NativeSynthesisFailedCheckSignInAndAccount,
            "quota-exceeded" => AppStringKeys.NativeNarrationQuota,
            "text-rejected" => AppStringKeys.NativeNarrationText,
            _ => AppStringKeys.NativeNarrationRetry
        }];
    }

    private void SpeechControls(VoiceClient client, SpeechCatalog catalog)
    {
        if (catalog.Providers.Length == 0)
        {
            Body.Children.Add(EmptyCard("\uE720", AppStrings.Current[AppStringKeys.NativeNoTranscriptionServiceAvailable], "请在扩展中心检查语音转写模块状态。"));
            return;
        }
        var panel = new StackPanel { Spacing = 10 };
        Body.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeVoiceInput], 15, heading: true));
        var ids = catalog.Providers.Select(p => p.Id).Prepend("auto").ToArray();
        var provider = VoiceMenu(AppStrings.Current[AppStringKeys.NativeTranscriptionService], catalog.Providers.Select(p => p.Name +
            (p.Location == "cloud" ? AppStrings.Current[AppStringKeys.NativeCloud] : AppStrings.Current[AppStringKeys.NativeLocal])).Prepend(AppStrings.Current[AppStringKeys.NativeAutomatic]).ToArray(), null);
        provider.SelectedIndex = Array.IndexOf(ids, catalog.Selection.Mode == "auto" ? "auto" : catalog.Selection.ProviderId);
        var language = VoiceMenu(AppStrings.Current[AppStringKeys.NativeRecognitionLanguage], catalog.Providers.SelectMany(p => p.Languages).Distinct().ToArray(),
            catalog.Selection.Language);
        var source = new ComboBox { Header = AppStrings.Current[AppStringKeys.NativeDownloadSource], HorizontalAlignment = HorizontalAlignment.Stretch };
        var state = Label("");
        var result = new TextBox { Header = AppStrings.Current[AppStringKeys.NativeTranscript], AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 200 };
        Recognizer? Current() => provider.SelectedIndex < 0 ? null : catalog.Providers.FirstOrDefault(p =>
            p.Id == (provider.SelectedIndex == 0 ? catalog.Selection.ProviderId : ids[provider.SelectedIndex]));

        Action<SpeechCatalog> applySnapshot = null!;
        var save = ConfirmButton(AppStrings.Current[AppStringKeys.NativeSaveTranscriptionSettings], AppStrings.Current[AppStringKeys.NativeSaveTheSelectedServiceAndLanguageTo], () => VoiceAction(async () =>
        {
            var saved = await client.SaveSpeech(ids[provider.SelectedIndex], (string)language.SelectedItem, Token);
            applySnapshot(saved);
            Notice(AppStrings.Current[AppStringKeys.NativeTranscriptionSettingsSavedAndVerified]);
        }));
        var prepare = ConfirmButton(AppStrings.Current[AppStringKeys.NativePrepareTranscription], AppStrings.Current[AppStringKeys.NativeLocalTranscriptionMayDownloadAModelAnd],
            () => VoiceAction(async () => applySnapshot(await client.Prepare(Current()!.Id, source.SelectedItem as string, Token))));
        var cancel = ConfirmButton(AppStrings.Current[AppStringKeys.NativeCancelSetup], AppStrings.Current[AppStringKeys.NativeStopPreparingThisService],
            () => VoiceAction(async () => applySnapshot(await client.CancelPreparation(Current()!.Id, Token))), destructive: true);
        var record = Command(AppStrings.Current[AppStringKeys.NativeStartRecording], () => VoiceAction(async () =>
        {
            var selected = Current()!;
            var text = await RecordVoice(client, selected, (string)language.SelectedItem, catalog);
            if (text != null) result.Text += (result.Text.Length == 0 ? "" : "\r") + text;
        }), true);
        var append = ConfirmButton(AppStrings.Current[AppStringKeys.NativeAppendToTaskDraft], AppStrings.Current[AppStringKeys.NativeAppendTheTranscriptToYourExistingDraft], () =>
        {
            if (_owner.AppendVoiceDraft(_session, result.Text))
            {
                result.Text = "";
                Notice(AppStrings.Current[AppStringKeys.NativeAddedToDraftReturnToTheWorkspaceText]);
            }
            else Notice(AppStrings.Current[AppStringKeys.NativeTaskChangedOrSendingCopyTheTranscript]);
            return Task.CompletedTask;
        });
        append.IsEnabled = false;
        result.TextChanged += (_, _) => append.IsEnabled = !string.IsNullOrWhiteSpace(result.Text);
        string? displayed = null;
        void Update(SpeechCatalog snapshot)
        {
            catalog = snapshot;
            var current = Current();
            if (displayed != current?.Id)
            {
                displayed = current?.Id;
                source.ItemsSource = current?.DownloadSources;
                source.SelectedIndex = source.Items.Count > 0 ? 0 : -1;
            }
            var phase = current?.Preparation.Phase;
            save.IsEnabled = provider.SelectedIndex >= 0 && language.SelectedIndex >= 0;
            record.IsEnabled = language.SelectedIndex >= 0 && phase is "ready" or "standby" or "waking";
            prepare.Visibility = phase is "unprepared" or "cancelled" or "failed" ? Visibility.Visible : Visibility.Collapsed;
            source.Visibility = source.Items.Count > 0 ? prepare.Visibility : Visibility.Collapsed;
            cancel.Visibility = phase is "checking" or "loading" or "downloading" ? Visibility.Visible : Visibility.Collapsed;
            state.Text = current == null ? AppStrings.Current[AppStringKeys.NativeServiceUnavailableSelectAnother] :
                current.Name + " · " + (current.Location == "cloud" ? AppStrings.Current[AppStringKeys.NativeCloudText] : AppStrings.Current[AppStringKeys.NativeLocalText]) + " · " + (phase switch
                {
                    "ready" => AppStrings.Current[AppStringKeys.NativeReady],
                    "standby" => AppStrings.Current[AppStringKeys.NativeWakeWhenRecording],
                    "waking" => AppStrings.Current[AppStringKeys.NativeWakingUp],
                    "unprepared" => AppStrings.Current[AppStringKeys.NativeSetupRequired],
                    "checking" => AppStrings.Current[AppStringKeys.NativeChecking],
                    "loading" => AppStrings.Current[AppStringKeys.NativeLoadingText],
                    "downloading" => AppStrings.Current.Format(AppStringKeys.NativeDownloadingFMb, current.Preparation.CompletedBytes / 1048576d) +
                        (current.Preparation.TotalBytes is long total ? $" / {total / 1048576d:F1} MB" : ""),
                    "cancelling" => AppStrings.Current[AppStringKeys.NativeCanceling],
                    "cancelled" => AppStrings.Current[AppStringKeys.NativeCanceled],
                    "failed" => AppStrings.Current[AppStringKeys.NativeSetupFailedCheckNetworkAndDiskSpace],
                    _ => current.Preparation.Reason == "sign-in-required" ? AppStrings.Current[AppStringKeys.NativeSignInOrConfigureAnApiKey] : AppStrings.Current[AppStringKeys.NativeServiceUnavailableText]
                });
        }
        applySnapshot = Update;
        provider.SelectionChanged += (_, _) => Update(catalog);
        Update(catalog);
        foreach (var child in new FrameworkElement[] { provider, language, state, source, ActionBar(record, save, prepare, cancel), result, ActionBar(append) })
            panel.Children.Add(child);
        Body.Children.Add(Tray(SurfaceCard(panel)));
        ObserveWhileVisible(state, client.FollowSpeech, frame => Update(VoiceClient.Decode<SpeechCatalog>(frame)));
    }
}
