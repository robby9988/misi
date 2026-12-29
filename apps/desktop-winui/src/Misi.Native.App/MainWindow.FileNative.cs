using Misi.Native.Core.Experience;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Misi.Native.App;

public sealed partial class MainWindow
{
    private readonly Dictionary<string, (string Id, string Text, string[] Paths)> _pendingFileRequests = [];
    private CancellationTokenSource? _fileSubmission;
    private string? _fileSubmissionSession;

    private string FileRequestId(string session, string text, string[] files)
    {
        if (_pendingFileRequests.TryGetValue(session, out var prior) && prior.Text == text && prior.Paths.SequenceEqual(files))
            return prior.Id;
        var id = Guid.NewGuid().ToString("N");
        _pendingFileRequests[session] = (id, text, files);
        return id;
    }

    private async Task<bool> ConfirmFilePromptAsync(string[] files)
    {
        var generation = _conversationGeneration;
        var dialog = new ContentDialog
        {
            XamlRoot = _promptInput.XamlRoot,
            RequestedTheme = _promptInput.ActualTheme,
            Title = AppStrings.Current.Format(AppStringKeys.NativeUploadFilesAndSend, files.Length),
            Content = new ScrollViewer
            {
                MaxHeight = 320,
                Content = new TextBlock { Text = string.Join("\n", files), TextWrapping = TextWrapping.Wrap },
            },
            PrimaryButtonText = AppStrings.Current[AppStringKeys.NativeUploadAndSend],
            CloseButtonText = AppStrings.Current[AppStringKeys.NativeCancel],
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary && generation == _conversationGeneration
            && !_windowLifetime.IsCancellationRequested;
    }

    internal bool InsertFileNativeReference(string? session, string mention)
    {
        if (_sending || _creating || _activeSessionId != session || string.IsNullOrWhiteSpace(mention)) return false;
        InsertSuggestion(mention + " ");
        return true;
    }

    internal string? FileReferenceDirectory(string session) =>
        _allSessions.FirstOrDefault(item => item.SessionId == session)?.Cwd;
}
