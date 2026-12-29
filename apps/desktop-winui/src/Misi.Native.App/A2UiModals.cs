using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Misi.Native.App;

internal sealed partial class A2UiView
{
    private sealed record ModalRequest(string Key, string Title, FrameworkElement Content, Action Dismiss);

    private readonly List<ModalRequest> _modals = [];
    private readonly Dictionary<string, ContentDialog> _modalDialogs = [];

    private void RegisterModal((string Id, string? Scope) stateKey, string title, FrameworkElement content, Action dismiss)
    {
        var key = $"{stateKey.Id}|{stateKey.Scope ?? ""}";
        var ordinal = 0;
        while (_modals.Any(item => item.Key == key)) key = $"{stateKey.Id}|{stateKey.Scope ?? ""}|{++ordinal}";
        _modals.Add(new ModalRequest(key, title.Length > 0 ? title : _surface.Title, content, dismiss));
    }

    /// <summary>
    /// Opens, refreshes, or hides the native dialogs requested by the latest build. Dialogs follow the
    /// surface lifecycle: a dismissed modal, closed surface, or disposed view releases its dialog.
    /// </summary>
    private void SyncModals()
    {
        if (_disposed)
        {
            CloseModals();
            return;
        }
        var requested = new Dictionary<string, ModalRequest>();
        foreach (var request in _modals) requested[request.Key] = request;
        foreach (var key in _modalDialogs.Keys.ToArray())
        {
            if (requested.ContainsKey(key)) continue;
            _modalDialogs.Remove(key, out var removed);
            removed!.Hide();
        }
        foreach (var (key, request) in requested)
        {
            if (_modalDialogs.TryGetValue(key, out var present))
            {
                present!.RequestedTheme = Root.ActualTheme;
                present.Content = request.Content;
                continue;
            }
            var dialog = new ContentDialog
            {
                RequestedTheme = Root.ActualTheme,
                Title = request.Title,
                Content = request.Content,
                CloseButtonText = "关闭",
                DefaultButton = ContentDialogButton.Close,
            };
            _modalDialogs[key] = dialog;
            if (Root.XamlRoot is not null)
            {
                dialog.XamlRoot = Root.XamlRoot;
                _ = ShowModalAsync(key, dialog, request);
                continue;
            }
            // A surface that has not been attached yet has no XamlRoot; open once the tree hosts it.
            RoutedEventHandler onLoaded = null!;
            onLoaded = (_, _) =>
            {
                Root.Loaded -= onLoaded;
                if (_disposed || !_modalDialogs.TryGetValue(key, out var held) || !ReferenceEquals(held, dialog)) return;
                dialog.XamlRoot = Root.XamlRoot;
                _ = ShowModalAsync(key, dialog, request);
            };
            Root.Loaded += onLoaded;
        }
    }

    private async Task ShowModalAsync(string key, ContentDialog dialog, ModalRequest request)
    {
        var token = _lifetime.Token;
        try
        {
            await dialog.ShowAsync();
        }
        catch (Exception error) when (error is InvalidOperationException or InvalidDataException)
        {
            // A dialog whose host window was torn down reports an invalid operation; keep the modal
            // registered so the next rebuild can present it again instead of silently losing it.
            if (token.IsCancellationRequested || _disposed) return;
            Notice("模态窗口无法打开：" + error.GetType().Name, true);
            return;
        }
        if (token.IsCancellationRequested || _disposed) return;
        if (!_modalDialogs.TryGetValue(key, out var current) || !ReferenceEquals(current, dialog)) return;
        _modalDialogs.Remove(key);
        request.Dismiss();
    }

    private void CloseModals()
    {
        _modals.Clear();
        foreach (var dialog in _modalDialogs.Values) dialog.Hide();
        _modalDialogs.Clear();
    }

    /// <summary>Re-applies the host theme to dialogs that are already open.</summary>
    public void RefreshModalTheme()
    {
        foreach (var dialog in _modalDialogs.Values) dialog.RequestedTheme = Root.ActualTheme;
    }
}
