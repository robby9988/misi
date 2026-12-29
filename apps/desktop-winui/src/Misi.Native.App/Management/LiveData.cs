using Misi.Native.Core.Experience;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.Protocol;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private void ObserveWhileVisible(FrameworkElement element, Func<CancellationToken, Task<MuxStreamHandle>> open,
        Action<JsonElement> receive)
    {
        CancellationTokenSource? active = null;
        element.Loaded += Start;
        element.Unloaded += (_, _) => active?.Cancel();
        if (element.IsLoaded) Start(element, null!);

        async void Start(object sender, RoutedEventArgs args)
        {
            active?.Cancel();
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(Token);
            active = lifetime;
            try
            {
                await using var stream = await open(lifetime.Token);
                await foreach (var frame in stream.Reader.ReadAllAsync(lifetime.Token))
                {
                    if (lifetime.IsCancellationRequested) return;
                    receive(frame.Value);
                }
            }
            catch (Exception) when (lifetime.IsCancellationRequested) { }
            catch (Exception) { Notice(AppStrings.Current[AppStringKeys.NativeUpdatesInterruptedRefreshToRetry], true); }
            finally { if (active == lifetime) active = null; }
        }
    }

    private async Task JobOutput(string title, string jobId)
    {
        var output = Label("");
        output.IsTextSelectionEnabled = true;
        var state = Label(AppStrings.Current[AppStringKeys.NativeConnecting]);
        var text = new StringBuilder();
        ObserveWhileVisible(output, ct => Api.JobFollowAsync(new { request = new { sessionId = _session, jobId } }, ct), frame =>
        {
            if (Field(frame, "type") != "output")
            {
                state.Text = Field(frame.GetProperty("job"), "status") switch
                {
                    "running" => AppStrings.Current[AppStringKeys.NativeRunning], "completed" => AppStrings.Current[AppStringKeys.NativeCompleted], "failed" => AppStrings.Current[AppStringKeys.NativeFailed],
                    _ => AppStrings.Current[AppStringKeys.NativeEnded]
                };
                return;
            }
            if (frame.TryGetProperty("lossy", out _)) text.AppendLine(AppStrings.Current[AppStringKeys.NativeEarlierOutputExpired]);
            foreach (var chunk in frame.GetProperty("chunks").EnumerateArray())
            {
                if (chunk.TryGetProperty("gapBefore", out _)) text.AppendLine("…");
                text.Append(Field(chunk, "text"));
            }
            const int limit = 64000;
            if (text.Length > limit)
            {
                var cut = text.Length - limit;
                if (char.IsLowSurrogate(text[cut])) cut++;
                text.Remove(0, cut).Insert(0, AppStrings.Current[AppStringKeys.NativeShowingRecentOutputOnlyN]);
            }
            output.Text = text.ToString();
        });
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(state);
        body.Children.Add(new ScrollViewer { Content = output, MaxHeight = XamlRoot.Size.Height * 0.5 });
        await new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = ActualTheme,
            Title = title, Content = body, CloseButtonText = AppStrings.Current[AppStringKeys.NativeClose] }.ShowAsync();
    }
}
