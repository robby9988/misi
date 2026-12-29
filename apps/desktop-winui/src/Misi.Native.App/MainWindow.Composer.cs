using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Misi.Native.Core.Experience;
using Misi.Native.Core.Protocol;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Misi.Native.App;

public sealed partial class MainWindow
{
    private readonly TextBlock _heading = new()
    {
        Text = "", FontWeight = FontWeights.Medium, CharacterSpacing = -15,
        HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap,
    };
    private readonly Button _attachButton = new();
    private readonly Button _permissionButton = new();
    private readonly FontIcon _attachIcon = new() { Glyph = "\uE723", FontSize = 14 };
    private readonly FontIcon _permissionIcon = new() { Glyph = "\uEA18", FontSize = 14 };
    private readonly FontIcon _documentIcon = new() { Glyph = "\uE8A5", FontSize = 15 };
    private readonly StackPanel _attachLabel = ComposerLabel("\uE723", "添加文件", false);
    private readonly StackPanel _permissionLabel = ComposerLabel("\uEA18", "模型与权限", true);
    private readonly StackPanel _documentLabel = ComposerLabel("\uE8A5", "打开文档工作区", false);
    private MenuFlyoutItem _pickFilesItem = new();
    private MenuFlyoutItem _pickFolderItem = new();
    private Button? _snapButton;
    private Button? _voiceButton;
    private Button? _optionsPendingButton;
    private Button? _optionsMultimodalButton;
    private Border? _composerCard;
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
        _promptInput.PlaceholderText = T(AppStringKeys.PromptPlaceholder);
        _promptInput.AcceptsReturn = true;
        _promptInput.TextWrapping = TextWrapping.Wrap;
        _promptInput.MinHeight = 70;
        _promptInput.MaxHeight = 180;
        _promptInput.BorderThickness = new Thickness(0);
        _promptInput.Background = _clearBrush;
        _promptInput.Foreground = _inkBrush;
        _promptInput.PlaceholderForeground = _mutedBrush;
        _promptInput.Padding = new Thickness(2, 4, 2, 4);
        _promptInput.FontSize = 15;
        _promptInput.PreviewKeyDown += OnPromptKeyDown;
        ConfigureComposerDropTarget(_promptInput);
        LabelShellControl(_promptInput, T(AppStringKeys.PromptAccessibleName));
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
        var pickFiles = new MenuFlyoutItem { Text = T(AppStringKeys.PickFiles) };
        _pickFilesItem = pickFiles;
        var pickFolder = new MenuFlyoutItem { Text = T(AppStringKeys.PickFolder) };
        _pickFolderItem = pickFolder;
        pickFiles.Click += (_, _) => _ = PickAttachmentsAsync(false);
        pickFolder.Click += (_, _) => _ = PickAttachmentsAsync(true);
        files.Items.Add(pickFiles);
        files.Items.Add(pickFolder);
        var references = new MenuFlyoutItem { Text = AppStrings.Current[AppStringKeys.NativeFileAndSessionReferences] };
        references.Click += (_, _) => NavigateRail("文件与语音");
        files.Items.Add(references);
        _attachButton.Flyout = files;
        left.Children.Add(_attachButton);
        _workspaceCombo.PlaceholderText = T(AppStringKeys.WorkspacePlaceholder);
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
        _workspaceCombo.BorderBrush = _clearBrush;
        _workspaceCombo.Background = _clearBrush;
        _workspaceCombo.Foreground = _secondaryBrush;
        left.Children.Add(_workspaceCombo);
        ShellButton("\uEA18", "操作确认与模型", target: _permissionButton);
        _permissionButton.Flyout = BuildOptionsFlyout();
        Grid.SetColumn(_permissionButton, 2);
        left.Children.Add(_permissionButton);
        toolbar.Children.Add(left);
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var snap = ShellButton("\uE722", T(AppStringKeys.SnapButton));
        _snapButton = snap;
        snap.Click += (_, _) => TriggerSnapOverlay();
        right.Children.Add(snap);
        var voice = ShellButton("\uE720", T(AppStringKeys.VoiceButton));
        _voiceButton = voice;
        voice.Click += (_, _) => TriggerVoiceToggle();
        right.Children.Add(voice);
        ShellButton("\uE71A", T(AppStringKeys.Stop), () =>
        {
            if (_fileSubmission != null && _fileSubmissionSession == _activeSessionId) _fileSubmission.Cancel();
            else _ = CancelActiveTurnAsync();
        }, target: _stopButton);
        _stopButton.Visibility = Visibility.Collapsed;
        ShellButton("\uE74A", T(AppStringKeys.Send), () => _ = SendPromptAsync(), target: _sendButton);
        foreach (var button in new[] { _sendButton, _stopButton })
        {
            button.CornerRadius = new(16);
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
            Padding = new Thickness(14, 12, 14, 12), CornerRadius = new CornerRadius(18),
            Child = stack, MinHeight = 136, AllowDrop = true,
        };
        _composerCard = card;
        _promptInput.GotFocus += (_, _) => card.BorderBrush = _accentBrush;
        _promptInput.LostFocus += (_, _) => card.BorderBrush = _outlineBrush;
        ConfigureComposerDropTarget(card);
        _composerGroup.Children.Add(card);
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
        var pending = _optionsPendingButton = ShellButton("\uEA18", T(AppStringKeys.MenuPending), () => { flyout.Hide(); NavigateRail("待我确认"); }, true);
        var multimodal = _optionsMultimodalButton = ShellButton("\uE720", T(AppStringKeys.MenuMultimodal), () => { flyout.Hide(); _ = OpenMultimodalSettingsDialogAsync(); }, true);
        flyout.Content = new StackPanel
        {
            Width = 230, Spacing = 8,
            Children =
            {
                pending, multimodal, ShellCaption("模型与推理强度"), _modelCombo, _effortCombo,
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
            var button = new Button { Content = AppStrings.Current.Format(AppStringKeys.NativeAttachmentChip, (path.EndsWith('/') ? AppStrings.Current[AppStringKeys.NativeReference] : AppStrings.Current[AppStringKeys.NativeUpload]), name), FontSize = 12, MaxWidth = 210 };
            LabelShellControl(button, "移除 " + path);
            button.Click += (_, _) =>
            {
                if (_sending) return;
                _attachments.Remove(path);
                RefreshAttachments();
            };
            _attachmentRow.Children.Add(button);
        }
    }

    private void SwitchConversation(string? next, bool transferDraft = false)
    {
        if (!string.Equals(_activeSessionId, next, StringComparison.Ordinal))
        {
            // Explicit navigation supersedes any automatic restoration after reconnect.
            _pendingReconnectSessionId = null;
            if (_reconnectingHost) _conversationChangedDuringReconnect = true;
        }
        _conversationGeneration++;
        CancelVoiceForConversationSwitch();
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
        var files = _attachments.Where(path => !path.EndsWith('/')).ToArray();
        var folders = _attachments.Where(path => path.EndsWith('/')).ToArray();
        if (folders.Length > 0)
            text = string.Join(" ", folders.Select(path => $"@\"{path}\"")) + (text.Length > 0 ? "\n" + text : "");
        if (text.Length == 0 && files.Length == 0) { _promptInput.Focus(FocusState.Programmatic); return; }
        _sending = true;
        _promptInput.IsReadOnly = true;
        _attachmentRow.IsHitTestVisible = false;
        _attachButton.IsEnabled = false;
        _sendButton.IsEnabled = false;
        string? id = _activeSessionId;
        try
        {
            if (files.Length > 0 && !await ConfirmFilePromptAsync(files)) return;
            if (id == null)
            {
                id = await CreateAndSelectSessionAsync(true);
                if (id == null || id != _activeSessionId) return;
                if (_explicitModel) await SaveModelAsync();
            }
            if (_activeSessionId != id) return;
            SetRunning(true);
            if (files.Length == 0) await _api.SendPromptAsync(id, text, ct: _windowLifetime.Token);
            else
            {
                var requestId = FileRequestId(id, text, files);
                using var submission = CancellationTokenSource.CreateLinkedTokenSource(_windowLifetime.Token);
                _fileSubmission = submission;
                _fileSubmissionSession = id;
                var progress = AppStrings.Current.Format(AppStringKeys.NativeUploadingFilesAndSendingYourMessage, files.Length);
                try
                {
                    ShellNotice(progress);
                    await _api.Rpc.SendFilePromptAsync(id, requestId, text, files, submission.Token);
                }
                finally
                {
                    if (_notice.Text == progress) ShellNotice("");
                    _fileSubmission = null;
                    _fileSubmissionSession = null;
                }
                _pendingFileRequests.Remove(id);
            }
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
            ShellNotice(files.Length > 0 ? AppStrings.Current[AppStringKeys.NativeUploadOrDeliveryUnconfirmedYourDraftIs]
                : AppStrings.Current[AppStringKeys.NativeDeliveryUnconfirmedYourDraftIsSavedCheck]);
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

    private void RestoreComposerBorder()
    {
        if (_composerCard is null) return;
        _composerCard.BorderBrush = _promptInput.FocusState == FocusState.Unfocused ? _outlineBrush : _accentBrush;
    }

    /// <summary>
    /// Enables file drag-and-drop on the composer card and the prompt input itself.
    /// Only drops that carry shell storage items are accepted as attachments.
    /// </summary>
    private void ConfigureComposerDropTarget(UIElement target)
    {
        target.AllowDrop = true;
        target.DragOver += (_, e) =>
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            e.AcceptedOperation = DataPackageOperation.Copy;
            if (_composerCard is not null) _composerCard.BorderBrush = _accentBrush;
            e.Handled = true;
        };
        target.DragLeave += (_, _) => RestoreComposerBorder();
        target.Drop += async (_, e) =>
        {
            RestoreComposerBorder();
            if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            e.Handled = true;
            var deferral = e.GetDeferral();
            int generation = _conversationGeneration;
            try
            {
                var items = await e.DataView.GetStorageItemsAsync();
                AddDroppedAttachments(items, generation);
            }
            catch (Exception) { ShellNotice(T(AppStringKeys.DropReadFailed)); }
            finally { deferral.Complete(); }
        };
    }

    private void AddDroppedAttachments(IReadOnlyList<IStorageItem> items, int generation)
    {
        // Keep conversation consistency: a drop that started in another conversation is ignored.
        if (generation != _conversationGeneration) return;
        if (_sending || _creating)
        {
            ShellNotice(T(AppStringKeys.DropBusy));
            return;
        }
        var candidates = items.Select(item => new DroppedItemCandidate(item.Path, item is StorageFolder)).ToList();
        var result = DroppedFileValidator.Validate(candidates, _attachments);
        foreach (var path in result.Accepted)
        {
            if (!_attachments.Contains(path, StringComparer.OrdinalIgnoreCase)) _attachments.Add(path);
            RememberFile(path);
        }
        if (result.Accepted.Count > 0) RefreshAttachments();
        if (result.HasRejections) ShellNotice(DroppedFileValidator.FormatRejectionSummary(result, Strings));
    }
}
