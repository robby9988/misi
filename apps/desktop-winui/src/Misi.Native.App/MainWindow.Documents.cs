using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Misi.Native.Core.Documents;
using Misi.Native.Core.Rendering;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Misi.Native.App;

public sealed partial class MainWindow : Window
{
    private readonly TextBox _documentEditor = new()
    {
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 320,
        PlaceholderText = "开始撰写，或从文档菜单打开本机文件和会话产物",
        Padding = new Thickness(0, 6, 0, 6), BorderThickness = new Thickness(0),
        FontSize = 14, VerticalContentAlignment = VerticalAlignment.Top
    };
    private readonly TextBlock _documentName = new()
    {
        Text = "新文档", FontSize = 13, FontWeight = FontWeights.Medium,
        TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
    };
    private readonly TextBlock _documentNotice = new()
    {
        FontSize = 12, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed,
        Margin = new Thickness(16, 6, 16, 0)
    };
    private readonly StackPanel _documentPage = new() { Spacing = 14 };
    private readonly ScrollViewer _documentScroll = new();
    private readonly Button _documentSave = new();
    private readonly Button _documentRead = new();
    private readonly Button _documentReview = new();
    private readonly SolidColorBrush _paperCanvas = new();
    private readonly SolidColorBrush _paperAccent = new();
    private readonly SolidColorBrush _paperAccentBorder = new();
    private string _savedDocument = "";
    private WordDocument? _wordSource;
    private bool _documentBusy;
    private bool _documentReading;
    private DocumentRevision? _proposal;
    private bool DocumentDirty => _documentEditor.Text != _savedDocument || _proposal != null;

    private Task OpenDocumentAsync()
    {
        if (DocumentHost.Children.Count == 0)
        {
            BuildDocumentWorkspace();
            AppWindow.Closing += OnDocumentClosing;
            Closed += (_, _) => _wordSource?.Dispose();
        }
        SetDocumentVisible(true);
        return Task.CompletedTask;
    }

    private void CloseDocument() => SetDocumentVisible(false);

    private async void OnDocumentClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (args.Cancel || (!_documentBusy && !DocumentDirty)) return;
        args.Cancel = true;
        if (await ConfirmDocumentExitAsync())
        {
            AppWindow.Closing -= OnDocumentClosing;
            DispatcherQueue.TryEnqueue(Close);
        }
    }

    private async Task<bool> ConfirmDocumentExitAsync()
    {
        if (_documentBusy) return false;
        if (!DocumentDirty) return true;
        _documentBusy = true;
        try
        {
            if (!await DiscardDocumentAsync()) return false;
            _proposal = null;
            _savedDocument = _documentEditor.Text;
            return true;
        }
        catch (Exception) { DocumentNotice("请先关闭其他对话框，再退出文档"); return false; }
        finally { _documentBusy = false; }
    }

    private async Task<bool> DiscardDocumentAsync()
    {
        if (!DocumentDirty) return true;
        var dialog = new ContentDialog
        {
            XamlRoot = _rootGrid.XamlRoot, RequestedTheme = _rootGrid.ActualTheme,
            Title = "放弃未保存的文档修改？",
            Content = $"{_documentName.Text} 的未保存内容和待处理建议将丢失。",
            PrimaryButtonText = "放弃修改", CloseButtonText = "继续编辑",
            DefaultButton = ContentDialogButton.Close
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private void DocumentNotice(string text)
    {
        _documentNotice.Text = text;
        _documentNotice.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private async Task DocumentActionAsync(Func<Task> action)
    {
        if (_documentBusy) return;
        _documentBusy = true;
        DocumentHost.IsHitTestVisible = false;
        _documentEditor.IsReadOnly = true;
        try { await action(); }
        catch (InvalidDataException error) { DocumentNotice(error.Message); }
        catch (OperationCanceledException) { DocumentNotice("文档操作已取消"); }
        catch (Exception) { DocumentNotice("操作失败，请检查文件格式、访问权限和会话连接后重试"); }
        finally
        {
            _documentEditor.IsReadOnly = false;
            DocumentHost.IsHitTestVisible = true;
            _documentBusy = false;
        }
    }

    private void UpdateDocumentStatus()
    {
        _documentSave.Content = DocumentDirty ? "保存副本 *" : "保存副本";
        _documentReview.Content = _proposal == null ? "修订" : "修订 (1)";
        _documentRead.Content = _documentReading && _proposal == null ? "编辑" : "阅读";
        var readActive = _proposal == null ? _documentReading : !_documentReading;
        var reviewActive = _proposal != null && _documentReading;
        if (readActive) NativeStyles.ApplySelectedPill(_documentRead);
        else NativeStyles.ApplyGhost(_documentRead);
        if (reviewActive) NativeStyles.ApplySelectedPill(_documentReview);
        else NativeStyles.ApplyGhost(_documentReview);
        _documentRead.Height = _documentReview.Height = 24;
        _documentRead.MinHeight = _documentReview.MinHeight = 24;
        _documentRead.CornerRadius = _documentReview.CornerRadius = new CornerRadius(6);
        _documentRead.Padding = _documentReview.Padding = new Thickness(10, 0, 10, 0);
    }

    private string? LastDocumentReply() => _messages.LastOrDefault(message =>
        message.Role == MessageRole.Assistant && !message.IsStreaming &&
        !string.IsNullOrWhiteSpace(message.RawText))?.RawText;

    private async Task ReplaceDocumentAsync(string name, string text, bool imported, string notice,
        WordDocument? source = null)
    {
        try
        {
            text = DocumentFiles.Validate(text);
            if (!await DiscardDocumentAsync()) return;
            _wordSource?.Dispose();
            _wordSource = source;
        }
        finally
        {
            if (!ReferenceEquals(source, _wordSource)) source?.Dispose();
        }
        _documentName.Text = name;
        ToolTipService.SetToolTip(_documentName, name);
        _proposal = null;
        _documentEditor.Text = text;
        _savedDocument = imported ? "" : _documentEditor.Text;
        DocumentNotice(notice);
        ShowDocument(text.Length > 0);
    }

    private async Task PickDocumentAsync()
    {
        var picker = new FileOpenPicker { FileTypeFilter = { ".md", ".txt", ".docx" } };
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        var file = await picker.PickSingleFileAsync();
        if (file == null) return;
        var path = file.Path;
        RememberFile(path);
        if (Path.GetExtension(path).Equals(".docx", StringComparison.OrdinalIgnoreCase))
        {
            var source = await Task.Run(() => WordDocument.Open(path));
            await ReplaceDocumentAsync(file.Name, source.Text, false,
                "正在编辑正文。保存为 Word 副本时会沿用原文档格式。", source);
            return;
        }
        var body = await Task.Run(() => DocumentFiles.Read(path));
        await ReplaceDocumentAsync(file.Name, body, false, "");
    }

    private async Task PickSessionDocumentAsync()
    {
        var sessionId = _activeSessionId;
        var api = _api;
        if (sessionId == null || api == null) throw new InvalidDataException("请先打开会话");
        DocumentNotice("正在读取会话产物…");
        var page = await api.GetSessionEventsPageAsync(sessionId, ct: _windowLifetime.Token);
        var files = DocumentFiles.Presented(page);
        DocumentNotice("");
        if (sessionId != _activeSessionId) return;
        if (files.Count == 0) throw new InvalidDataException("最近 200 条消息中没有已发布的 TXT、Markdown 或 Word 文档");
        var choices = new ListView { ItemsSource = files, MaxHeight = 320, SelectedIndex = 0 };
        var dialog = new ContentDialog
        {
            XamlRoot = _rootGrid.XamlRoot, RequestedTheme = _rootGrid.ActualTheme,
            Title = "打开会话产物", Content = choices, PrimaryButtonText = "打开", CloseButtonText = "取消"
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || choices.SelectedItem is not string path) return;
        if (sessionId != _activeSessionId) return;
        if (Path.GetExtension(path).Equals(".docx", StringComparison.OrdinalIgnoreCase))
        {
            DocumentNotice($"请从本机选择原始 Word 文件 · {path}");
            await PickDocumentAsync();
            return;
        }
        var text = await DocumentFiles.ReadSessionTextAsync(api, sessionId, path, _windowLifetime.Token);
        if (sessionId == _activeSessionId)
            await ReplaceDocumentAsync(Path.GetFileName(path), text, false, "来自当前会话 · 保存时创建新副本");
    }

    private async Task SaveDocumentAsync(string extension)
    {
        if (_proposal != null) throw new InvalidDataException("请先采纳润色或保留原文，再保存");
        var name = new TextBox { Text = Path.GetFileNameWithoutExtension(_documentName.Text) + " - 副本" };
        var dialog = new ContentDialog
        {
            XamlRoot = _rootGrid.XamlRoot, RequestedTheme = _rootGrid.ActualTheme,
            Title = "保存新副本 " + extension,
            Content = new StackPanel
            {
                Spacing = 8, Children =
                {
                    name, new TextBlock
                    {
                        Text = extension switch
                        {
                            ".docx" when _wordSource != null => "将正文修改写入原文档的副本，保留图片、表格和页眉页脚。",
                            ".docx" or ".pdf" => "按当前正文文字导出，保留 Markdown 标记。请选择新文件名。",
                            _ => "以 UTF-8 保存。请选择新文件名，已有文件会保留。"
                        },
                        TextWrapping = TextWrapping.Wrap
                    }
                }
            },
            PrimaryButtonText = "选择文件夹", CloseButtonText = "取消"
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        var stem = name.Text.Trim();
        if (stem.Length == 0 || stem.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || stem is "." or "..")
            throw new InvalidDataException("请输入有效文件名");
        var picker = new FolderPicker { FileTypeFilter = { "*" } };
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        var folder = await picker.PickSingleFolderAsync();
        if (folder == null) return;
        var destination = Path.Combine(folder.Path, stem + extension);
        var text = _documentEditor.Text;
        string? notice;
        var source = _wordSource;
        try { notice = await Task.Run(() => DocumentFiles.SaveCopy(destination, text, source)); }
        catch (IOException) when (File.Exists(destination))
        {
            throw new InvalidDataException("同名文件已存在，请更换文件名再试");
        }
        if (extension is ".md" or ".txt" or ".docx")
        {
            _savedDocument = text;
            _documentName.Text = Path.GetFileName(destination);
            ToolTipService.SetToolTip(_documentName, destination);
            UpdateDocumentStatus();
        }
        DocumentNotice(notice == null ? $"已保存到 {destination}" : $"已保存到 {destination}。{notice}");
    }

    private void CopyDocument()
    {
        var package = new DataPackage();
        package.SetText(_documentEditor.Text);
        Clipboard.SetContent(package);
        DocumentNotice("已复制全文");
    }

    private void ReviewCard(string original, string replacement)
    {
        Activate();
        _ = DocumentActionAsync(async () =>
        {
            await OpenDocumentAsync();
            if (_proposal != null) throw new InvalidDataException("请先处理已有修订");
            var before = DocumentFiles.Validate(original);
            var after = DocumentFiles.Validate(replacement);
            var draft = _documentEditor.Text;
            if (before.Length == 0) throw new InvalidDataException("卡片缺少原文，无法定位修订");
            var start = draft.IndexOf(before, StringComparison.Ordinal);
            if (start < 0) throw new InvalidDataException("当前文档与卡片原文不匹配，请核对文档");
            if (_documentEditor.SelectedText == before) start = _documentEditor.SelectionStart;
            else if (draft.IndexOf(before, start + 1, StringComparison.Ordinal) >= 0)
                throw new InvalidDataException("有多处相同原文，请先在文档中选中要修改的段落");
            DocumentFiles.Validate(draft.Remove(start, before.Length).Insert(start, after));
            _proposal = new DocumentRevision(draft, start, before.Length, after);
            ShowDocument(true);
        });
    }

    private void ComposeDocumentEdit()
    {
        var selected = _documentEditor.SelectedText;
        if (selected.Length == 0) throw new InvalidDataException("请切换到编辑并选中需要润色的段落");
        if (_promptInput.Text.Length > 0) throw new InvalidDataException("请先处理左侧输入框中的草稿");
        _promptInput.Text = $"请润色以下段落，用 render_ui 的 Diff 组件逐字保留原文并展示修改建议，最后回复修改后的正文：\r{selected}";
        if (_chatBody.Visibility == Visibility.Collapsed) CloseDocument();
        _promptInput.Focus(FocusState.Programmatic);
        DocumentNotice("发送后，选中原文并点击“修订”对比最新回复");
    }
}
