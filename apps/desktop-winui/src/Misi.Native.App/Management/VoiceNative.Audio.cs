using Misi.Native.Core.Experience;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.VoiceNative;
using Windows.Media.Capture;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Playback;
using Windows.Storage.Streams;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private async Task<string?> RecordVoice(VoiceClient client, Recognizer selected, string language, SpeechCatalog catalog)
    {
        int limit = VoiceWave.SampleLimit(catalog.MaxAudioBytes, catalog.MaxDurationSeconds);
        using var capture = new MediaCapture();
        await capture.InitializeAsync(new MediaCaptureInitializationSettings { StreamingCaptureMode = StreamingCaptureMode.Audio });
        Token.ThrowIfCancellationRequested();
        using var stream = new InMemoryRandomAccessStream();
        var profile = MediaEncodingProfile.CreateWav(AudioEncodingQuality.Auto);
        profile.Audio = AudioEncodingProperties.CreatePcm(16000, 1, 16);
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = AppStrings.Current[AppStringKeys.NativeRecording],
            Content = AppStrings.Current.Format(AppStringKeys.NativeUpToFSecondsConfirmToSend, limit / 16000d, (selected.Location == "cloud" ? AppStrings.Current[AppStringKeys.NativeCloudText] : AppStrings.Current[AppStringKeys.NativeLocalText]), selected.Name),
            PrimaryButtonText = AppStrings.Current[AppStringKeys.NativeStopAndTranscribe], CloseButtonText = AppStrings.Current[AppStringKeys.NativeDiscardRecording]
        };
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(Token);
        await capture.StartRecordToStreamAsync(profile, stream);
        ContentDialogResult choice;
        bool stoppedAtLimit;
        using var closed = Token.Register(() => DispatcherQueue.TryEnqueue(() => dialog.Hide()));
        try
        {
            Token.ThrowIfCancellationRequested();
            var showing = dialog.ShowAsync().AsTask();
            var deadline = Task.Delay(TimeSpan.FromSeconds(limit / 16000d), timer.Token);
            stoppedAtLimit = await Task.WhenAny(showing, deadline) == deadline;
            await capture.StopRecordAsync();
            if (!showing.IsCompleted) dialog.Title = AppStrings.Current[AppStringKeys.NativeRecordingEnded];
            choice = await showing;
        }
        finally
        {
            timer.Cancel();
            dialog.Hide();
        }
        if (choice != ContentDialogResult.Primary) return null;
        Token.ThrowIfCancellationRequested();
        stream.Seek(0);
        using var reader = new DataReader(stream.GetInputStreamAt(0));
        var bytes = new byte[checked((int)stream.Size)];
        if (await reader.LoadAsync((uint)bytes.Length) != bytes.Length)
            throw new InvalidDataException(AppStrings.Current[AppStringKeys.NativeIncompleteRecordingTryAgain]);
        reader.ReadBytes(bytes);
        var wave = VoiceWave.Recording(bytes, limit, stoppedAtLimit);
        return await client.Transcribe(selected.Id, language, wave, Token);
    }

    private async Task PlayVoice(Func<CancellationToken, TextBlock, Task> play)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var status = Label(AppStrings.Current[AppStringKeys.NativePreparingAudio]);
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = AppStrings.Current[AppStringKeys.NativeReadAloud],
            Content = status, CloseButtonText = AppStrings.Current[AppStringKeys.NativeStop]
        };
        dialog.Closing += (_, _) => lifetime.Cancel();
        var showing = dialog.ShowAsync().AsTask();
        try { await play(lifetime.Token, status); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally
        {
            dialog.Hide();
            await showing;
        }
    }

    private static async Task PlayWave(byte[] wave, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var buffer = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(buffer.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(wave);
            await writer.StoreAsync();
            await writer.FlushAsync();
        }
        buffer.Seek(0);
        using var source = MediaSource.CreateFromStream(buffer, "audio/wav");
        using var player = new MediaPlayer { Source = source };
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.MediaEnded += (_, _) => ended.TrySetResult();
        player.MediaFailed += (_, _) => ended.TrySetException(new InvalidDataException(AppStrings.Current[AppStringKeys.NativePlaybackFailedCheckAudioOutput]));
        ct.ThrowIfCancellationRequested();
        player.Play();
        try { await ended.Task.WaitAsync(ct); }
        finally { player.Pause(); }
    }
}
