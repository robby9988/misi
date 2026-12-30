using Misi.Native.Core.Experience;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Misi.Native.Core.OfficeNative;
using Misi.Native.Core.Protocol;
using Windows.ApplicationModel.DataTransfer;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private async Task OfficeInteractive(StackPanel panel, OfficeView view, CancellationToken ct)
    {
        var info = await view.Info();
        var geometry = Label("");
        var channel = Label(AppStrings.Current[AppStringKeys.NativeConnectingSharedChannel]);
        var state = Label(AppStrings.Current[AppStringKeys.NativeRequestingDocumentLease]);
        var selection = new TextBox { Header = AppStrings.Current[AppStringKeys.NativeSelection], IsReadOnly = true, AcceptsReturn = true,
            TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap, MaxHeight = 180 };
        var image = new Image { Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform };
        var sheet = info.DocumentType == "spreadsheet";
        var slides = info.DocumentType == "presentation";
        var zoom = new NumberBox { Header = AppStrings.Current[AppStringKeys.NativeZoomPercentage], Value = 100, Minimum = 25, Maximum = 400, SmallChange = 25,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
        var part = new ComboBox { Header = sheet ? AppStrings.Current[AppStringKeys.NativeSheet] : AppStrings.Current[AppStringKeys.NativeSlide], DisplayMemberPath = "Name",
            ItemsSource = info.Parts, SelectedItem = info.Parts.FirstOrDefault(p => p.Index == info.Part) };
        var x = 0;
        var y = 0;
        OfficeRegion area = Region();
        OfficeRegion Region()
        {
            var scale = (double.IsFinite(zoom.Value) ? zoom.Value : 100) / 100;
            var width = Math.Min(info.Width, (int)((sheet ? 15000 : info.Width) / scale));
            var height = Math.Min(info.Height, (int)((slides ? info.Height : 19500) / scale));
            width = Math.Clamp(width, 1, 1000000);
            height = Math.Clamp(height, 1, 1000000);
            x = Math.Clamp(x, 0, Math.Max(0, info.Width - width));
            y = Math.Clamp(y, 0, Math.Max(0, info.Height - height));
            var edge = Math.Min(1600, Math.Sqrt(view.Limit / 4.0));
            var ratio = edge / Math.Max(width, height);
            return new(x, y, width, height, Math.Max(1, (int)(width * ratio)), Math.Max(1, (int)(height * ratio)));
        }

        OfficeRegion SlideRegion()
        {
            var width = Math.Max(1, info.Width);
            var height = Math.Max(1, info.Height);
            var zoomFactor = (double.IsFinite(zoom.Value) ? zoom.Value : 100) / 100;
            var logicalWidth = panel.ActualWidth > 0 ? panel.ActualWidth : area.PixelWidth;
            var physicalWidth = logicalWidth * (panel.XamlRoot?.RasterizationScale ?? 1) * zoomFactor;
            var maxEdge = Math.Min(4096, Math.Sqrt(view.Limit / 4.0));
            var scale = Math.Min(physicalWidth / width, maxEdge / Math.Max(width, height));
            return new(0, 0, width, height, Math.Max(1, (int)(width * scale)), Math.Max(1, (int)(height * scale)));
        }

        void Picture(ReadOnlySpan<byte> bytes)
        {
            ct.ThrowIfCancellationRequested();
            var bitmap = image.Source as WriteableBitmap;
            if (bitmap == null || bitmap.PixelWidth != area.PixelWidth || bitmap.PixelHeight != area.PixelHeight)
                bitmap = new WriteableBitmap(area.PixelWidth, area.PixelHeight);
            using (var pixels = bitmap.PixelBuffer.AsStream()) pixels.Write(bytes);
            bitmap.Invalidate();
            if (image.Source != bitmap) image.Source = bitmap;
        }

        // Lease and channel events can arrive while a user command awaits a Host acknowledgement.
        var display = new SemaphoreSlim(1, 1);
        async Task Serial(Func<Task> operation)
        {
            await display.WaitAsync(ct);
            try
            {
                ct.ThrowIfCancellationRequested();
                await operation();
            }
            finally { display.Release(); }
        }
        async Task OnEvent(Func<Task> operation)
        {
            try { await Serial(operation); }
            catch (Exception) when (ct.IsCancellationRequested) { return; }
            catch (Exception) { channel.Text = AppStrings.Current[AppStringKeys.NativeDisplayUpdateFailedReopenTheDocument]; }
        }

        var navigation = new StackPanel { Spacing = 12 };
        var editing = new StackPanel { Spacing = 12 };
        var playbackControls = new StackPanel { Spacing = 12, Visibility = Visibility.Collapsed };
        bool playing = false, streaming = false, paused = false;
        bool shareSlides = true;
        int slide = info.Part;
        Button? start = null;
        void SetPlaying(bool value)
        {
            playing = value;
            if (start != null) start.IsEnabled = !value;
            image.IsHitTestVisible = !value;
            playbackControls.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            navigation.Visibility = editing.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
        }

        async Task Draw()
        {
            if (playing) return;
            var next = Region();
            var preview = await view.Preview(next);
            ct.ThrowIfCancellationRequested();
            area = next;
            Picture(preview.Pixels);
            channel.Text = preview.Shared ? AppStrings.Current[AppStringKeys.NativeShowingSharedFrames] : AppStrings.Current[AppStringKeys.NativeShowingStaticPreview];
            geometry.Text = AppStrings.Current.Format(AppStringKeys.NativePositionTwipsAreaTwips, x, y, area.Width, area.Height);
        }

        async Task Refresh()
        {
            info = await view.Info();
            part.SelectedIndex = Array.FindIndex(info.Parts, p => p.Index == info.Part);
            await Draw();
        }

        Task Move(int dx, int dy)
        {
            x += dx * area.Width;
            y += dy * area.Height;
            return Draw();
        }

        async Task Select(string name, string? cell = null)
        {
            await view.Command(name, cell);
            selection.Text = await view.Selection(false);
            if (name == "GoToStartOfDoc") y = 0;
            if (name == "GoToEndOfDoc") y = info.Height;
            await Draw();
        }

        image.Tapped += async (_, e) =>
        {
            var point = e.GetPosition(image);
            if (playing || image.ActualWidth <= 0 || image.ActualHeight <= 0) return;
            await RunAsync(() => Request(() => Serial(async () =>
            {
                await view.Input(area.X + (int)(point.X * area.Width / image.ActualWidth),
                    area.Y + (int)(point.Y * area.Height / image.ActualHeight));
                selection.Text = await view.Selection(false);
                await Draw();
            })));
        };

        async Task Poster()
        {
            var index = slide;
            var bytes = await Api.Rpc.OfficePixelsAsync(view.Id, area, view.Limit, ct, index);
            if (playing && !streaming && index == slide) Picture(bytes);
        }

        async Task ShowFrames()
        {
            try
            {
                await foreach (var frame in view.StreamFrames())
                {
                    using (frame) Picture(frame.Pixels.Span);
                }
            }
            catch (Exception) when (ct.IsCancellationRequested) { return; }
            catch (Exception)
            {
                await OnEvent(async () =>
                {
                    streaming = false;
                    await view.StopStream();
                    channel.Text = AppStrings.Current[AppStringKeys.NativePlaybackInterruptedShowingStaticPreview];
                    await Poster();
                });
            }
        }

        async Task Play(bool enabled)
        {
            streaming = false;
            if (enabled && view.Rx != null)
            {
                channel.Text = AppStrings.Current[AppStringKeys.NativeWaitingForSlides];
                try
                {
                    using (var first = await view.StartStream(area))
                    {
                        Picture(first.Pixels.Span);
                    }
                    streaming = true;
                    channel.Text = AppStrings.Current[AppStringKeys.NativeShowingSharedFrames];
                    _ = ShowFrames();
                    return;
                }
                catch (Exception) when (!ct.IsCancellationRequested)
                {
                    await view.StopStream();
                    channel.Text = AppStrings.Current[AppStringKeys.NativeNoSlidesReceivedShowingStaticPreviewReconnect];
                }
            }
            else
            {
                await view.StopStream();
                channel.Text = AppStrings.Current[AppStringKeys.NativeShowingStaticPreview];
            }
            await Poster();
        }

        async Task Stop()
        {
            if (!playing) return;
            streaming = false;
            try { await view.StopStream(); }
            finally
            {
                await view.Presentation("stop", area, slide, false);
                SetPlaying(false);
                state.Text = AppStrings.Current[AppStringKeys.NativePresentationEnded];
                info = await view.Info(slide);
                await Refresh();
            }
        }

        async Task Control(string action, bool enabled)
        {
            if (action == "start")
            {
                if (playing) return;
                slide = info.Part;
                paused = false;
                shareSlides = true;
                var target = SlideRegion();
                await view.Presentation(action, target, slide, false);
                area = target;
                SetPlaying(true);
                state.Text = AppStrings.Current.Format(AppStringKeys.NativePresentingSlide, slide + 1);
                await Play(true);
                return;
            }
            if (!playing) return;
            if (action == "stop") { await Stop(); return; }
            if (action == "stream")
            {
                shareSlides = enabled;
                if (streaming != enabled) await Play(enabled);
                return;
            }
            if (action == "resize")
            {
                var target = SlideRegion();
                streaming = false;
                await view.StopStream();
                await view.Presentation(action, target, slide, false);
                area = target;
                await Play(shareSlides);
                return;
            }
            await view.Presentation(action, area, slide, enabled);
            if (action == "pause")
            {
                paused = enabled;
                state.Text = paused ? AppStrings.Current.Format(AppStringKeys.NativePausedOnSlide, slide + 1) : AppStrings.Current.Format(AppStringKeys.NativePresentingSlide, slide + 1);
            }
        }

        async Task Reconnect(bool automatic)
        {
            var previous = view.Rx;
            streaming = false;
            channel.Text = AppStrings.Current[AppStringKeys.NativeReconnecting];
            try
            {
                await view.Reconnect(automatic);
                if (playing)
                {
                    if (previous != view.Rx)
                    {
                        // A replacement channel stops the Host slideshow and selects its last slide.
                        SetPlaying(false);
                        info = await view.Info();
                        slide = info.Part;
                        await view.Presentation("start", area, slide, false);
                        SetPlaying(true);
                        if (paused) await view.Presentation("pause", area, slide, true);
                    }
                    await Play(shareSlides);
                }
                else await Refresh();
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                channel.Text = AppStrings.Current[AppStringKeys.NativeChannelUnavailableTryLater];
                if (playing) await Poster();
                else Picture(await Api.Rpc.OfficePixelsAsync(view.Id, area, view.Limit, ct));
            }
        }

        var clientId = Guid.NewGuid().ToString("N");
        ObserveWhileVisible(state, token => Api.OfficePreviewRetainAsync(new { documentId = view.Id, clientId }, token), frame =>
        {
            if (ct.IsCancellationRequested) return;
            if (!frame.TryGetProperty("presentation", out var playback))
            {
                if (!playing) state.Text = AppStrings.Current[AppStringKeys.NativeDocumentConnected];
                return;
            }
            var index = playback.GetProperty("part").GetInt32();
            var ended = playback.GetProperty("ended").GetBoolean();
            _ = OnEvent(async () =>
            {
                if (!playing) return;
                slide = index;
                if (ended) { await Stop(); return; }
                state.Text = paused ? AppStrings.Current.Format(AppStringKeys.NativePausedOnSlide, slide + 1) : AppStrings.Current.Format(AppStringKeys.NativePresentingSlide, slide + 1);
                if (!streaming) await Poster();
            });
        });
        ObserveWhileVisible(state, token => Api.OfficePreviewEventsAsync(new { }, token), frame =>
        {
            if (ct.IsCancellationRequested || Field(frame, "documentId") != view.Id) return;
            var item = frame.GetProperty("event");
            if (Field(item, "kind") == "failure")
            {
                state.Text = AppStrings.Current[AppStringKeys.NativeDocumentEngineStoppedReopenTheDocument];
                _ = OnEvent(view.StopStream);
            }
        });
        string? knownChannel = null;
        void ChannelLost(string rx)
        {
            knownChannel = null;
            _ = OnEvent(() => rx == view.Rx ? Reconnect(true) : Task.CompletedTask);
        }

        void ChannelState(JsonElement frame)
        {
            var rx = view.Rx;
            if (ct.IsCancellationRequested || rx == null || Field(frame, "rx") != rx) return;
            if (Field(frame, "kind") == "error")
            {
                if (!view.Interrupt(frame)) return;
                _ = OnEvent(async () =>
                {
                    if (rx != view.Rx || !streaming) return;
                    await Play(false);
                    channel.Text = AppStrings.Current[AppStringKeys.NativeSharedFramesUnavailableShowingStaticPreviewReconnect];
                });
            }
            else if (Field(frame.GetProperty("channel"), "state") == "closed")
            {
                view.Interrupt(frame);
                ChannelLost(rx);
            }
            else knownChannel = rx;
        }
        if (view.Rx != null)
        {
            ObserveWhileVisible(channel, token => Api.FrameForwardingEventsAsync(new { }, token), frame =>
            {
                if (Field(frame, "kind") != "snapshot") { ChannelState(frame); return; }
                var previous = knownChannel;
                knownChannel = null;
                foreach (var entry in frame.GetProperty("channels").EnumerateArray())
                {
                    if (Field(entry, "rx") == previous) previous = null;
                    ChannelState(entry);
                }
                if (previous != null && previous == view.Rx) ChannelLost(previous);
            });
        }
        panel.Children.Add(state);
        panel.Children.Add(channel);
        Button ViewCommand(string title, Func<Task> action) => Command(title, () => Serial(action));
        if (view.Rx != null)
            panel.Children.Add(OfficeTools(ViewCommand(AppStrings.Current[AppStringKeys.NativeReconnectChannel], () => Reconnect(false)),
                ViewCommand(AppStrings.Current[AppStringKeys.NativeRequestSharedFrame], () => playing ? Control("stream", true) : Draw())));
        if (slides)
        {
            Button PlaybackButton(string title, string action, bool enabled = false) =>
                ViewCommand(title, () => Control(action, enabled));
            start = PlaybackButton(AppStrings.Current[AppStringKeys.NativeStartPresentation], "start");
            panel.Children.Add(start);
            panel.Children.Add(playbackControls);
            playbackControls.Children.Add(OfficeTools(PlaybackButton(AppStrings.Current[AppStringKeys.NativePreviousSlide], "previous"),
                PlaybackButton(AppStrings.Current[AppStringKeys.NativeNextSlide], "next"), PlaybackButton(AppStrings.Current[AppStringKeys.NativePause], "pause", true), PlaybackButton(AppStrings.Current[AppStringKeys.NativeResume], "pause"),
                PlaybackButton(AppStrings.Current[AppStringKeys.NativeStop], "stop")));
            playbackControls.Children.Add(PlaybackButton(AppStrings.Current[AppStringKeys.NativeResizePresentation], "resize"));
            if (view.Rx != null)
                playbackControls.Children.Add(OfficeTools(PlaybackButton(AppStrings.Current[AppStringKeys.NativeStartStreaming], "stream", true), PlaybackButton(AppStrings.Current[AppStringKeys.NativeStopStreaming], "stream")));
        }
        panel.Children.Add(zoom);
        panel.Children.Add(navigation);
        panel.Children.Add(image);
        panel.Children.Add(editing);
        if (sheet || slides)
        {
            navigation.Children.Add(part);
            navigation.Children.Add(ViewCommand(AppStrings.Current[AppStringKeys.NativeSwitch], async () =>
            {
                if (part.SelectedItem is not OfficePart target) return;
                info = await view.Info(target.Index);
                x = y = 0;
                await Refresh();
            }));
        }
        navigation.Children.Add(OfficeTools(ViewCommand(AppStrings.Current[AppStringKeys.NativeApplyZoom], Refresh), ViewCommand(AppStrings.Current[AppStringKeys.NativeMoveUp], () => Move(0, -1)),
            ViewCommand(AppStrings.Current[AppStringKeys.NativeMoveDown], () => Move(0, 1)), ViewCommand(AppStrings.Current[AppStringKeys.NativeMoveLeft], () => Move(-1, 0)), ViewCommand(AppStrings.Current[AppStringKeys.NativeMoveRight], () => Move(1, 0))));
        navigation.Children.Add(geometry);
        editing.Children.Add(OfficeTools(ViewCommand(AppStrings.Current[AppStringKeys.NativeStartOfDocument], () => Select("GoToStartOfDoc")),
            ViewCommand(AppStrings.Current[AppStringKeys.NativeEndOfDocument], () => Select("GoToEndOfDoc")), ViewCommand(AppStrings.Current[AppStringKeys.NativeSelectAll], () => Select("SelectAll")),
            ViewCommand(AppStrings.Current[AppStringKeys.NativeNext], async () => { await view.Input(0, 0, 1282); await Draw(); })));
        if (sheet)
        {
            var cell = new TextBox { Header = AppStrings.Current[AppStringKeys.NativeCellOrRange], PlaceholderText = "A1:B5" };
            editing.Children.Add(cell);
            editing.Children.Add(OfficeTools(ViewCommand(AppStrings.Current[AppStringKeys.NativeSelectRange], () => Select("GoToCell", cell.Text.Trim())),
                ViewCommand(AppStrings.Current[AppStringKeys.NativeViewRowAndColumnHeaders], async () => geometry.Text = await view.Headers(area))));
        }
        editing.Children.Add(selection);
        editing.Children.Add(OfficeTools(ViewCommand(AppStrings.Current[AppStringKeys.NativeReadText], async () => selection.Text = await view.Selection(false)),
            ViewCommand(AppStrings.Current[AppStringKeys.NativeReadHtml], async () => selection.Text = await view.Selection(true)),
            ConfirmButton(AppStrings.Current[AppStringKeys.NativeCopySelection], AppStrings.Current[AppStringKeys.NativeCopyTheSelectedPlainTextToThe], async () =>
            {
                await view.Command("Copy");
                selection.Text = await view.Selection(false);
                var package = new DataPackage();
                package.SetText(selection.Text);
                Clipboard.SetContent(package);
                if (await Clipboard.GetContent().GetTextAsync() != selection.Text)
                    throw new InvalidDataException();
                Notice(AppStrings.Current[AppStringKeys.NativeSelectionCopied]);
            })));
        await Serial(Draw);
    }
}
