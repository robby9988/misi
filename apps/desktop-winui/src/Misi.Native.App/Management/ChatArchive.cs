using Misi.Native.Core.Experience;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private async Task ImportChats()
    {
        var limits = await Api.DeepseekChatImportLimitsAsync(new { }, Token);
        var limit = limits.GetProperty("maxUploadBytes").GetInt64();
        var workspaces = _owner.ImportDestinations();
        if (workspaces.Length == 0)
        {
            Body.Children.Add(EmptyCard(
                "\uE8B5",
                AppStrings.Current[AppStringKeys.NativeAddAWorkspaceFirst],
                "请先返回工作区添加本地目录，再将 DeepSeek 导出的聊天压缩包导入为任务。",
                "返回工作区",
                _close));
            return;
        }
        var target = new ComboBox
        {
            Header = AppStrings.Current[AppStringKeys.NativeImportInto],
            ItemsSource = workspaces.Select(item => item.Title + " · " + item.Path).ToArray(),
            SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var limitNote = Label(AppStrings.Current.Format(AppStringKeys.NativeSelectADeepseekChatExportUpTo, limit / 1048576.0), 13, MutedText);
        var status = Label("", 13, Secondary);
        var pick = Command(AppStrings.Current[AppStringKeys.NativeSelectZipFile], async () =>
        {
            var destination = workspaces[target.SelectedIndex];
            var picker = new FileOpenPicker { FileTypeFilter = { ".zip" } };
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(_owner));
            var file = await picker.PickSingleFileAsync();
            if (file == null || Token.IsCancellationRequested) return;
            var dialog = new ContentDialog
            {
                Title = AppStrings.Current[AppStringKeys.NativeImportChats],
                Content = AppStrings.Current.Format(AppStringKeys.NativeSendToTheCurrentServiceAndCreate, file.Name, destination.Title),
                PrimaryButtonText = AppStrings.Current[AppStringKeys.NativeImport],
                CloseButtonText = AppStrings.Current[AppStringKeys.NativeCancel],
                XamlRoot = XamlRoot,
                RequestedTheme = ActualTheme,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || Token.IsCancellationRequested) return;
            await using var archive = File.OpenRead(file.Path);
            if (archive.Length == 0 || archive.Length > limit) { status.Text = AppStrings.Current[AppStringKeys.NativeFileIsEmptyOrExceedsTheSize]; return; }
            var finished = false;
            var progress = new Progress<(int Done, int Total)>(step =>
            {
                if (!finished && !Token.IsCancellationRequested) status.Text = AppStrings.Current.Format(AppStringKeys.NativeProcessed, step.Done, step.Total);
            });
            status.Text = AppStrings.Current[AppStringKeys.NativeImporting];
            try
            {
                var result = await Api.Rpc.ImportArchiveAsync(destination.WorkspaceId, archive, limit, progress, Token);
                if (!result.GetProperty("ok").GetBoolean())
                {
                    status.Text = Field(result.GetProperty("error"), "reason") switch
                    {
                        "busy" => AppStrings.Current[AppStringKeys.NativeAnImportIsInProgressTryAgain],
                        "workspace-not-found" => AppStrings.Current[AppStringKeys.NativeWorkspaceRemovedRefreshTheList],
                        "no-conversations" => AppStrings.Current[AppStringKeys.NativeNoChatsInArchive],
                        _ => AppStrings.Current[AppStringKeys.NativeImportFailedCheckTheArchiveAndSupported]
                    };
                    return;
                }
                var summary = result.GetProperty("value");
                status.Text = AppStrings.Current.Format(AppStringKeys.NativeImportedSkippedOverLimit, summary.GetProperty("sessionIds").GetArrayLength(), summary.GetProperty("skipped").GetArrayLength(), Field(summary, "omittedByLimit"));
            }
            catch (Exception) { status.Text = AppStrings.Current[AppStringKeys.NativeIncompleteResultsCheckTaskHistoryBeforeRetrying]; }
            finally
            {
                finished = true;
                await _owner.ReloadImportedTasksAsync();
            }
        }, primary: true);

        var card = new StackPanel { Spacing = 12 };
        card.Children.Add(target);
        card.Children.Add(limitNote);
        card.Children.Add(ActionBar(pick));
        card.Children.Add(status);
        Body.Children.Add(SectionTray("DeepSeek 聊天归档导入", "选择目标工作区并上传导出的 .zip 文件", SurfaceCard(card)));
    }
}
