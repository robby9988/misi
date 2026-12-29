using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Misi.Native.Core.Protocol;
using Windows.ApplicationModel.DataTransfer;
using Windows.Media.SpeechRecognition;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Misi.Native.App;

public sealed partial class MainWindow
{
    private readonly TextBlock _heading = new()
    {
        Text = "今天想先处理哪件事？", FontWeight = FontWeights.Medium, CharacterSpacing = -15,
        HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap,
    };
    private readonly Button _attachButton = new();
    private readonly Button _permissionButton = new();
    private readonly FontIcon _attachIcon = new() { Glyph = "\uE723", FontSize = 14 };
    private readonly FontIcon _permissionIcon = new() { Glyph = "\uEA18", FontSize = 14 };
    private readonly FontIcon _documentIcon = new() { Glyph = "\uE8A5", FontSize = 15 };
    private readonly StackPanel _attachLabel = ComposerLabel("\uE723", "添加文件", false);
    private readonly StackPanel _permissionLabel = ComposerLabel("\uEA18", "操作确认", true);
    private readonly StackPanel _documentLabel = ComposerLabel("\uE8A5", "打开文档工作区", false);
    private readonly StackPanel _attachmentRow = new() { Orientation = Orientation.Horizontal, Spacing = 4 };
    private readonly List<string> _attachments = [];
    private readonly Dictionary<string, (string Text, string[] Paths)> _drafts = new();
    private int _conversationGeneration;
    private bool _sending;
    private bool _creating;
    private bool _explicitModel;
    private bool _loadingModels;

    private static StackPanel ComposerLabel(string glyph, string name, bool dropdown)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 7,
            Children =
            {
                new FontIcon { Glyph = glyph, FontSize = 13 },
                new TextBlock { Text = name, FontSize = 12 },
            },
        };
        if (dropdown) row.Children.Add(new FontIcon { Glyph = "\uE70D", FontSize = 10 });
        return row;
    }

    private ScrollViewer BuildComposer()
    {
        _intro.Children.Add(ShellBrand.Create());
        _heading.Foreground = _inkBrush;
        _intro.Children.Add(_heading);
        _composerGroup.Children.Add(_intro);
        var stack = new StackPanel { Spacing = 4 };
        _promptInput.PlaceholderText = "输入想办的事，或直接把文件和文件夹拖到这里...";
        _promptInput.AcceptsReturn = true;
        _promptInput.TextWrapping = TextWrapping.Wrap;
        _promptInput.MinHeight = 70;
        _promptInput.MaxHeight = 180;
        _promptInput.BorderThickness = new Thickness(0);
        _promptInput.Background = _clearBrush;
        _promptInput.Foreground = _inkBrush;
        _promptInput.PlaceholderForeground = _mutedBrush;
        _promptInput.Padding = new Thickness(2, 4, 2, 4);
        _promptInput.FontSize = 14;
        _promptInput.PreviewKeyDown += OnPromptKeyDown;
        _promptInput.AllowDrop = false;
        LabelShellControl(_promptInput, "任务输入框");
        stack.Children.Add(_promptInput);
        stack.Children.Add(new ScrollViewer
        {
            Content = _attachmentRow, HorizontalScrollMode = ScrollMode.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        });
        var toolbar = new Grid { ColumnSpacing = 6 };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition());
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new Grid { ColumnSpacing = 8 };
        left.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        left.ColumnDefinitions.Add(new ColumnDefinition { MaxWidth = 180 });
        left.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ShellButton("\uE723", "添加文件", target: _attachButton);
        var files = new MenuFlyout();
        var pickFiles = new MenuFlyoutItem { Text = "选择文件" };
        var pickFolder = new MenuFlyoutItem { Text = "选择文件夹" };
        pickFiles.Click += (_, _) => _ = PickAttachmentsAsync(false);
        pickFolder.Click += (_, _) => _ = PickAttachmentsAsync(true);
        files.Items.Add(pickFiles);
        files.Items.Add(pickFolder);
        _attachButton.Flyout = files;
        left.Children.Add(_attachButton);
        _workspaceCombo.PlaceholderText = "工作文件夹";
        _workspaceCombo.FontSize = 12;
        // The toolbar gives this combo a narrow share at small widths, so the selected
        // workspace has to end in an ellipsis instead of being cut mid-name.
        _workspaceCombo.ItemTemplate = (DataTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <TextBlock Text="{Binding Title}" FontSize="12" VerticalAlignment="Center"
                         TextTrimming="CharacterEllipsis" />
            </DataTemplate>
            """);
        _workspaceCombo.ItemsSource = _workspaces;
        _workspaceCombo.SelectionChanged += OnWorkspaceChanged;
        _workspaceCombo.MinWidth = 0;
        _workspaceCombo.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetColumn(_workspaceCombo, 1);
        _workspaceCombo.CornerRadius = new CornerRadius(8);
        _workspaceCombo.BorderBrush = _lineBrush;
        _workspaceCombo.Foreground = _secondaryBrush;
        left.Children.Add(_workspaceCombo);
        ShellButton("\uEA18", "操作确认与模型", target: _permissionButton);
        _permissionButton.BorderBrush = _lineBrush;
        _permissionButton.BorderThickness = new Thickness(1);
        _permissionButton.Flyout = BuildOptionsFlyout();
        Grid.SetColumn(_permissionButton, 2);
        left.Children.Add(_permissionButton);
        toolbar.Children.Add(left);
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var voice = ShellButton("\uE720", "语音输入");
        voice.Click += (_, _) => _ = DictateAsync(voice);
        right.Children.Add(voice);
        ShellButton("\uE71A", "停止 (Esc)", () => _ = CancelActiveTurnAsync(), target: _stopButton);
        _stopButton.Visibility = Visibility.Collapsed;
        ShellButton("\uE74A", "发送 (Ctrl+Enter)", () => _ = SendPromptAsync(), target: _sendButton);
        foreach (var button in new[] { _sendButton, _stopButton })
        {
            button.Background = _accentBrush;
            button.Foreground = new SolidColorBrush(Colors.White);
            right.Children.Add(button);
        }
        Grid.SetColumn(right, 1);
        toolbar.Children.Add(right);
        stack.Children.Add(toolbar);
        var card = new Border
        {
            BorderThickness = new Thickness(1), BorderBrush = _outlineBrush, Background = _cardBrush,
            Padding = new Thickness(14, 12, 14, 12), CornerRadius = new CornerRadius(14),
            Child = stack, MinHeight = 136, AllowDrop = true,
        };
        card.DragOver += (_, e) =>
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            e.AcceptedOperation = DataPackageOperation.Copy;
            card.BorderBrush = _accentBrush;
            e.Handled = true;
        };
        card.DragLeave += (_, _) => card.BorderBrush = _outlineBrush;
        card.Drop += async (_, e) =>
        {
            card.BorderBrush = _outlineBrush;
            if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            e.Handled = true;
            var deferral = e.GetDeferral();
            int generation = _conversationGeneration;
            try { AddAttachments(await e.DataView.GetStorageItemsAsync(), generation); }
            catch (Exception) { ShellNotice("无法读取拖入的项目，请使用“添加文件”重试"); }
            finally { deferral.Complete(); }
        };
        _composerGroup.Children.Add(card);
        _suggestions.HorizontalAlignment = HorizontalAlignment.Center;
        void Suggest(string glyph, string name, string prompt) =>
            _suggestions.Children.Add(ShellButton(glyph, name, () => InsertSuggestion(prompt), true));
        Suggest("\uE8B7", "整理文件夹", "请先只读检查文件夹，用 render_ui 展示原路径、目标路径和可勾选的整理方案，等待我确认后仅移动勾选项，跳过冲突，不删除文件：");
        Suggest("\uE80A", "汇总文档表格", "请汇总以下资料，用 render_ui 展示可搜索排序的明细表和关键指标图表，注明来源和单位：");
        Suggest("\uE721", "查资料", "请查找资料并注明来源：");
        _suggestions.Children.Add(ShellButton("\uE7F4", "协助操作电脑", () => NavigateRail("电脑协助"), true));
        _composerGroup.Children.Add(_suggestions);
        _composerGroup.Children.Add(BuildHomeActions());
        _composerViewport.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        _composerViewport.VerticalContentAlignment = VerticalAlignment.Stretch;
        // The viewport carries an explicit width, so horizontal scrolling would let the
        // heading and the suggestion row run past it instead of wrapping at that width.
        _composerViewport.HorizontalScrollMode = ScrollMode.Disabled;
        _composerViewport.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        _composerViewport.Content = _composerGroup;
        return _composerViewport;
    }

    private Flyout BuildOptionsFlyout()
    {
        _modelCombo.PlaceholderText = "选择模型";
        _modelCombo.DisplayMemberPath = nameof(ModelOption.DisplayLabel);
        _modelCombo.ItemsSource = _models;
        _modelCombo.SelectionChanged += OnModelSelectionChanged;
        _effortCombo.PlaceholderText = "推理强度";
        _effortCombo.DisplayMemberPath = nameof(ModelEffortOption.Name);
        _effortCombo.SelectionChanged += OnEffortSelectionChanged;
        _modelCombo.HorizontalAlignment = _effortCombo.HorizontalAlignment = HorizontalAlignment.Stretch;
        var flyout = new Flyout();
        var pending = ShellButton("\uEA18", "待我确认", () => { flyout.Hide(); NavigateRail("待我确认"); }, true);
        flyout.Content = new StackPanel
        {
            Width = 230, Spacing = 8,
            Children =
            {
                pending, ShellCaption("模型与推理强度"), _modelCombo, _effortCombo,
                _statusText, _metricsText,
            },
        };
        return flyout;
    }

    private void InsertSuggestion(string text)
    {
        if (_sending) return;
        _promptInput.Text += (_promptInput.Text.Length > 0 ? "\n" : "") + text;
        _promptInput.SelectionStart = _promptInput.Text.Length;
        _promptInput.Focus(FocusState.Programmatic);
    }

    private async Task DictateAsync(Button voice)
    {
        int generation = _conversationGeneration;
        voice.IsEnabled = false;
        try
        {
            using var recognizer = new SpeechRecognizer();
            var compiled = await recognizer.CompileConstraintsAsync();
            if (compiled.Status != SpeechRecognitionResultStatus.Success)
            {
                ShellNotice("无法启动语音输入，请检查 Windows 语音设置");
                return;
            }
            var result = await recognizer.RecognizeAsync();
            if (generation != _conversationGeneration) return;
            if (result.Status == SpeechRecognitionResultStatus.Success) InsertSuggestion(result.Text);
            else ShellNotice("未识别到语音，请重试");
        }
        catch (Exception) { ShellNotice("无法使用语音输入，请检查 Windows 语音和麦克风权限"); }
        finally { voice.IsEnabled = true; }
    }

    private async Task PickAttachmentsAsync(bool folder)
    {
        int generation = _conversationGeneration;
        try
        {
            if (folder)
            {
                var picker = new FolderPicker();
                InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
                picker.FileTypeFilter.Add("*");
                if (await picker.PickSingleFolderAsync() is { } item) AddAttachments([item], generation);
            }
            else
            {
                var picker = new FileOpenPicker();
                InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
                picker.FileTypeFilter.Add("*");
                AddAttachments(await picker.PickMultipleFilesAsync(), generation);
            }
        }
        catch (Exception) { ShellNotice("无法打开文件选择器，请把文件拖到输入框"); }
    }

    internal async Task AttachWorkspaceFileAsync(string sessionId, StorageFile file)
    {
        if (_sending || _creating) { ShellNotice("请等待当前任务提交完成"); return; }
        await SelectSessionAsync(sessionId);
        if (_activeSessionId != sessionId) return;
        AddAttachments([file], _conversationGeneration);
        _promptInput.Focus(FocusState.Programmatic);
    }

    private void AddAttachments(IEnumerable<IStorageItem> items, int generation)
    {
        if (generation != _conversationGeneration || _sending) return;
        foreach (var item in items)
        {
            if (!Path.IsPathFullyQualified(item.Path) || item.Path.Any(c => char.IsControl(c) || c == '"'))
            {
                ShellNotice("部分项目缺少可引用的本机路径，请先保存到本机");
                continue;
            }
            var path = item is StorageFolder ? item.Path.TrimEnd('\\', '/') + "/" : item.Path;
            if (!_attachments.Contains(path, StringComparer.OrdinalIgnoreCase)) _attachments.Add(path);
            if (item is StorageFile) RememberFile(path);
        }
        RefreshAttachments();
    }

    private void RefreshAttachments()
    {
        _attachmentRow.Children.Clear();
        foreach (var path in _attachments)
        {
            var name = Path.GetFileName(path.TrimEnd('/'));
            var button = new Button { Content = $"{name}  ×", FontSize = 12, MaxWidth = 210 };
            LabelShellControl(button, "移除 " + path);
            button.Click += (_, _) =>
            {
                _attachments.Remove(path);
                RefreshAttachments();
            };
            _attachmentRow.Children.Add(button);
        }
    }

    private void SwitchConversation(string? next, bool transferDraft = false)
    {
        _conversationGeneration++;
        _followLifetime?.Cancel();
        ResetInteractiveSurfaces();
        if (_documentVisible) CloseDocument();
        if (!transferDraft)
        {
            var oldKey = _activeSessionId ?? "";
            if (_promptInput.Text.Length > 0 || _attachments.Count > 0)
                _drafts[oldKey] = (_promptInput.Text, _attachments.ToArray());
            else _drafts.Remove(oldKey);
            _attachments.Clear();
            _promptInput.Text = "";
            if (_drafts.Remove(next ?? "", out var draft))
            {
                _promptInput.Text = draft.Text;
                _attachments.AddRange(draft.Paths);
            }
            RefreshAttachments();
        }
        _activeSessionId = next;
        ResetQuestionProjection();
        if (next != null)
        {
            var workspace = _workspaces.FirstOrDefault(w => w.SessionIds.Contains(next));
            var session = _allSessions.FirstOrDefault(s => s.SessionId == next);
            workspace ??= _workspaces.FirstOrDefault(w => string.Equals(w.Path, session?.Cwd, StringComparison.OrdinalIgnoreCase));
            if (workspace != null) _workspaceCombo.SelectedItem = workspace;
        }
        if (_terminalVisible) _ = AttachSessionTerminalAsync();
        _messages.Clear();
        SetRunning(false);
        UpdateConversationLayout();
        RedrawTranscript();
    }

    private async Task SendPromptAsync()
    {
        if (!_ready || _api == null) { ShellNotice("请等待本机服务连接后再发送"); return; }
        if (_sending || _creating || _isStreaming) return;
        string text = _promptInput.Text.Trim();
        if (_attachments.Count > 0)
            text = string.Join(" ", _attachments.Select(path => $"@\"{path}\"")) + (text.Length > 0 ? "\n" + text : "");
        if (text.Length == 0) { _promptInput.Focus(FocusState.Programmatic); return; }
        _sending = true;
        _promptInput.IsReadOnly = true;
        _attachmentRow.IsHitTestVisible = false;
        _attachButton.IsEnabled = false;
        _sendButton.IsEnabled = false;
        string? id = _activeSessionId;
        try
        {
            if (id == null)
            {
                id = await CreateAndSelectSessionAsync(true);
                if (id == null || id != _activeSessionId) return;
                if (_explicitModel) await SaveModelAsync();
            }
            if (_activeSessionId != id) return;
            SetRunning(true);
            await _api.SendPromptAsync(id, text, ct: _windowLifetime.Token);
            if (id == _activeSessionId)
            {
                _promptInput.Text = "";
                _attachments.Clear();
                RefreshAttachments();
            }
            else _drafts.Remove(id);
            await SafeLoadSessionsAsync();
        }
        catch (Exception) when (!_windowLifetime.IsCancellationRequested)
        {
            if (_activeSessionId == id) SetRunning(false);
            ShellNotice("发送未确认，草稿已保留。请检查任务记录和账号设置");
        }
        catch (OperationCanceledException) when (_windowLifetime.IsCancellationRequested) { }
        finally
        {
            _sending = false;
            _promptInput.IsReadOnly = false;
            _attachmentRow.IsHitTestVisible = true;
            _attachButton.IsEnabled = true;
            _sendButton.IsEnabled = true;
        }
    }
}
