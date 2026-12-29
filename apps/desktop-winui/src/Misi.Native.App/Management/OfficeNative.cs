using Misi.Native.Core.Experience;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Misi.Native.Core.OfficeNative;
using Misi.Native.Core.Protocol;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private static ScrollViewer OfficeTools(params FrameworkElement[] actions)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var action in actions) row.Children.Add(action);
        return new ScrollViewer { Content = row, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Enabled, VerticalScrollMode = ScrollMode.Disabled };
    }

    private async Task OfficeNative()
    {
        if (string.IsNullOrEmpty(_session))
        {
            Line(AppStrings.Current[AppStringKeys.NativeOpenAWorkspaceSessionToPreviewOffice]);
            return;
        }
        var path = new TextBox { Header = AppStrings.Current[AppStringKeys.NativeWorkspaceFilePath], PlaceholderText = AppStrings.Current[AppStringKeys.NativeExampleReportsBudgetXlsx] };
        var status = Label(AppStrings.Current[AppStringKeys.NativeCheckingPreviewService]);
        var result = new StackPanel { Spacing = 12 };
        OfficeView? active = null;
        CancellationTokenSource? preview = null;
        async Task Close()
        {
            var view = active;
            active = null;
            preview?.Cancel();
            preview?.Dispose();
            preview = null;
            result.Children.Clear();
            if (view != null) await view.Release();
        }
        result.Unloaded += async (_, _) =>
        {
            try { await Close(); }
            catch (Exception) { if (!Token.IsCancellationRequested) Notice(AppStrings.Current[AppStringKeys.NativeReleaseUnconfirmedLeaseInterrupted], true); }
        };

        async Task Open(bool interactive)
        {
            var file = path.Text.Trim();
            var extension = Path.GetExtension(file).ToLowerInvariant();
            if (extension is not (".xlsx" or ".docx" or ".pptx") &&
                (interactive || extension is not (".xls" or ".doc" or ".ppt")))
            {
                Notice(interactive ? AppStrings.Current[AppStringKeys.NativeInteractivePreviewSupportsDocxXlsxAndPptx] : AppStrings.Current[AppStringKeys.NativeEnterAWordExcelOrPowerpointPath], true);
                return;
            }
            await Close();
            preview = CancellationTokenSource.CreateLinkedTokenSource(Token);
            var ct = preview.Token;
            status.Text = AppStrings.Current.Format(AppStringKeys.NativeOpening, file);
            try
            {
                if (!interactive)
                {
                    await OfficePdfPages(result, await Api.Rpc.OfficePdfAsync(_session, file, ct), ct);
                }
                else
                {
                    var request = new { path = file, address = file, owner = Guid.NewGuid().ToString("N"), revision = 0 };
                    await using var stream = await Api.OfficePreviewOpenAsync(new { workspaceFileScopeId = _session, request }, ct);
                    await foreach (var item in stream.Reader.ReadAllAsync(ct))
                    {
                        ct.ThrowIfCancellationRequested();
                        var frame = item.Value;
                        if (Field(frame, "kind") == "opened")
                        {
                            active = new OfficeView(Api.Rpc, frame.GetProperty("document"), ct);
                            break;
                        }
                        status.Text = Field(frame, "stage") switch
                        {
                            "fonts" => AppStrings.Current[AppStringKeys.NativeLoadingFonts], "engine" => AppStrings.Current[AppStringKeys.NativeStartingDocumentEngine], _ => AppStrings.Current[AppStringKeys.NativeReadingDocument]
                        };
                    }
                    if (active == null) throw new InvalidDataException();
                    await OfficeInteractive(result, active, ct);
                }
                status.Text = file;
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                status.Text = interactive ? AppStrings.Current[AppStringKeys.NativeInteractivePreviewFailedRetryOrOpenPdf] : AppStrings.Current[AppStringKeys.NativeConversionFailedCheckTheFilePermissionsAnd];
                await Close();
                throw;
            }
        }

        var native = Command(AppStrings.Current[AppStringKeys.NativeInteractivePreview], () => Open(true));
        native.IsEnabled = false;
        Body.Children.Add(path);
        Body.Children.Add(OfficeTools(Command(AppStrings.Current[AppStringKeys.NativePdfPreview], () => Open(false), true), native,
            Command(AppStrings.Current[AppStringKeys.NativeClosePreview], async () => { await Close(); status.Text = AppStrings.Current[AppStringKeys.NativeClosed]; })));
        Body.Children.Add(status);
        Body.Children.Add(result);
        try
        {
            var availability = await Api.OfficePreviewAvailabilityAsync(new { }, Token);
            native.IsEnabled = availability.GetProperty("local").GetBoolean();
            status.Text = native.IsEnabled ? AppStrings.Current[AppStringKeys.NativeInteractivePreviewSupportsDocxXlsxAndPptx] : AppStrings.Current[AppStringKeys.NativeInteractivePreviewUnavailableOnThisHostTry];
        }
        catch (RemoteError error) when (error.Code is "http/404" or "gateway/invocation-unavailable")
        {
            status.Text = AppStrings.Current[AppStringKeys.NativeInteractivePreviewDisabled];
            await OfferBundle("@deepseek-ai/dsh-office-frame-forwarding-bundle", AppStrings.Current[AppStringKeys.NativeOfficePreview], AppStrings.Current[AppStringKeys.NativeViewDocumentsSpreadsheetsAndPresentationsInThe], "\uE8A5");
        }
        catch (RemoteError) { status.Text = AppStrings.Current[AppStringKeys.NativeCannotConnectToInteractivePreviewTryPdf]; }
    }

    private async Task OfficePdfPages(StackPanel panel, OfficePdf pdf, CancellationToken ct)
    {
        var source = new InMemoryRandomAccessStream();
        try
        {
            using (var writer = new DataWriter(source))
            {
                writer.WriteBytes(pdf.Data);
                await writer.StoreAsync().AsTask(ct);
                writer.DetachStream();
            }
            source.Seek(0);
            var document = await PdfDocument.LoadFromStreamAsync(source).AsTask(ct);
            var image = new Image();
            var counter = Label("");
            uint index = 0;
            async Task Show(uint target)
            {
                using var page = document.GetPage(target);
                using var bitmap = new InMemoryRandomAccessStream();
                var scale = 1800 / Math.Max(page.Size.Width, page.Size.Height);
                await page.RenderToStreamAsync(bitmap, new PdfPageRenderOptions
                {
                    DestinationWidth = (uint)Math.Max(1, page.Size.Width * scale),
                    DestinationHeight = (uint)Math.Max(1, page.Size.Height * scale)
                }).AsTask(ct);
                bitmap.Seek(0);
                var picture = new BitmapImage();
                await picture.SetSourceAsync(bitmap).AsTask(ct);
                image.Source = picture;
                index = target;
                counter.Text = AppStrings.Current.Format(AppStringKeys.NativePage, index + 1, document.PageCount);
            }
            await Show(0);
            image.Unloaded += (_, _) => source.Dispose();
            if (pdf.MissingFonts.Length > 0) panel.Children.Add(Label(AppStrings.Current[AppStringKeys.NativeMissingFonts] + string.Join("、", pdf.MissingFonts)));
            panel.Children.Add(OfficeTools(Command(AppStrings.Current[AppStringKeys.NativePreviousPage], () => Show(index > 0 ? index - 1 : 0)),
                counter, Command(AppStrings.Current[AppStringKeys.NativeNextPage], () => Show(Math.Min(index + 1, document.PageCount - 1)))));
            panel.Children.Add(image);
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }
}
