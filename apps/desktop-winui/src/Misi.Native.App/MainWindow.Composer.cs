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
        Text = "", FontWeight = FontWeights.SemiBold, CharacterSpacing = -12,
        VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
    };
    private readonly Button _attachButton = new();
    private readonly Button _permissionButton = new();
    private readonly FontIcon _attachIcon = new() { Glyph = "\uE723", FontSize = 14 };
    private readonly FontIcon _permissionIcon = new() { Glyph = "\uEA18", FontSize = 14 };
    private readonly FontIcon _documentIcon = new() { Glyph = "\uE8A5", FontSize = 15 };
    private readonly StackPanel _attachLabel = ComposerLabel("\uE723", "添加文件", true);
    private readonly StackPanel _permissionLabel = ComposerLabel("\uEA18", "模型与权限", true);
    private readonly StackPanel _documentLabel = ComposerLabel("\uE8A5", "打开文档工作区", false);
    private MenuFlyoutItem _pickFilesItem = new();
    private MenuFlyoutItem _pickFolderItem = new();
    private Button? _snapButton;
    private Button? _voiceButton;
    private Button? _optionsPendingButton;
    private Button? _optionsModelsButton;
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
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new FontIcon { Glyph = glyph, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = name, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center },
            },
        };
        if (dropdown)
        {
            row.Children.Add(new FontIcon
            {
                Glyph = "\uE70D",
                FontSize = 9.5,
                Margin = new Thickness(0, 1, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        return row;
    }

    private void SetComposerFocused(bool active)
    {
        if (_composerCard is null) return;
        _composerCard.BorderBrush = active ? _focusBrush : _outlineBrush;
        _composerCard.BorderThickness = new Thickness(active ? 1.5 : 1);
        _composerCard.Padding = active
            ? new Thickness(13.5, 11.5, 11.5, 9.5)
            : new Thickness(14, 12, 12, 10);
    }

    private ScrollViewer BuildComposer()
    {
        _intro.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _intro.ColumnDefinitions.Add(new ColumnDefinition());
        _intro.Children.Add(ShellBrand.Create());
        Grid.SetColumn(_heading, 1);
        _heading.Foreground = _inkBrush;
        _intro.Children.Add(_heading);
        _composerGroup.Children.Add(_intro);
        var stack = new StackPanel { Spacing = 6 };
        NativeStyles.ApplyBorderlessTextBox(_promptInput);
        _promptInput.PlaceholderText = T(AppStringKeys.PromptPlaceholder);
        _promptInput.AcceptsReturn = true;
        _promptInput.TextWrapping = TextWrapping.Wrap;
        _promptInput.MinHeight = 62;
        _promptInput.MaxHeight = 180;
        _promptInput.Foreground = _inkBrush;
        _promptInput.PlaceholderForeground = _mutedBrush;
        _promptInput.Padding = new Thickness(4, 2, 4, 6);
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
        var toolbar = new Grid { ColumnSpacing = 8, VerticalAlignment = VerticalAlignment.Center };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition());
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new Grid { ColumnSpacing = 4, VerticalAlignment = VerticalAlignment.Center };
        left.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        left.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        left.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ShellButton("\uE723", "添加文件", target: _attachButton);
        _attachButton.Padding = new Thickness(8, 0, 8, 0);
        var files = new MenuFlyout();
        if (_nativeChatMode)
        {
            files.Opened += async (_, _) =>
            {
                if (!_nativeChatMode) return;
                files.Hide();
                if (await EnsureDesktopHostPromotedAsync()) files.ShowAt(_attachButton);
            };
        }
        var pickFiles = new MenuFlyoutItem { Text = T(AppStringKeys.PickFiles) };
        _pickFilesItem = pickFiles;
        var pickFolder = new MenuFlyoutItem { Text = T(AppStringKeys.PickFolder) };
        _pickFolderItem = pickFolder;
        pickFiles.Click += (_, _) => _ = PickAttachmentsAsync(false);
        pickFolder.Click += (_, _) => _ = PickAttachmentsAsync(true);
        files.Items.Add(pickFiles);
        files.Items.Add(pickFolder);
        var references = new MenuFlyoutItem { Text = AppStrings.Current[AppStringKeys.NativeFileAndSessionReferences] };
        references.Click += (_, _) =>
        {
            if (_activeSessionId == null) NavigateRail("文件与语音");
            else OpenTaskDrawer(T(AppStringKeys.NativeFilesAndReferences));
        };
        files.Items.Add(references);
        _attachButton.Flyout = files;
        left.Children.Add(_attachButton);
        NativeStyles.ApplyToolbarComboBox(_workspaceCombo);
        _workspaceCombo.PlaceholderText = T(AppStringKeys.WorkspacePlaceholder);
        _workspaceCombo.FontSize = 12.5;
        // The toolbar gives this combo a bounded share at small widths, so the selected
        // workspace ends in an ellipsis instead of being cut mid-name or leaving excess gap.
        _workspaceCombo.ItemTemplate = (DataTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <TextBlock Text="{Binding Title}" FontSize="12.5" VerticalAlignment="Center"
                         TextTrimming="CharacterEllipsis" />
            </DataTemplate>
            """);
        _workspaceCombo.ItemsSource = _workspaces;
        _workspaceCombo.SelectionChanged += OnWorkspaceChanged;
        _workspaceCombo.HorizontalAlignment = HorizontalAlignment.Left;
        _workspaceCombo.MaxWidth = 180;
        _workspaceCombo.Foreground = _secondaryBrush;
        Grid.SetColumn(_workspaceCombo, 1);
        left.Children.Add(_workspaceCombo);
        ShellButton("\uEA18", "操作确认与模型", target: _permissionButton);
        _permissionButton.Padding = new Thickness(8, 0, 8, 0);
        _permissionButton.Flyout = BuildOptionsFlyout();
        Grid.SetColumn(_permissionButton, 2);
        left.Children.Add(_permissionButton);
        toolbar.Children.Add(left);
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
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
        NativeStyles.ApplyDanger(_stopButton);
        _stopButton.Visibility = Visibility.Collapsed;
        _stopButton.Width = 32;
        _stopButton.Height = 32;
        _stopButton.MinHeight = 32;
        _stopButton.Padding = new Thickness(0);
        _stopButton.CornerRadius = new CornerRadius(16);
        _stopButton.Content = new FontIcon { Glyph = "\uE71A", FontSize = 12 };
        ShellButton("\uE74A", T(AppStringKeys.Send), () => _ = SendPromptAsync(), target: _sendButton);
        NativeStyles.ApplyPrimary(_sendButton);
        _sendButton.Width = 32;
        _sendButton.Height = 32;
        _sendButton.MinHeight = 32;
        _sendButton.Padding = new Thickness(0);
        _sendButton.CornerRadius = new CornerRadius(16);
        _sendButton.Content = new FontIcon { Glyph = "\uE74A", FontSize = 14 };
        _promptInput.TextChanged += (_, _) => UpdateSendVisibility();
        right.Children.Add(_sendButton);
        right.Children.Add(_stopButton);
        toolbar.RowDefinitions.Add(new() { Height = GridLength.Auto });
        toolbar.RowDefinitions.Add(new() { Height = GridLength.Auto });
        right.HorizontalAlignment = HorizontalAlignment.Right;
        toolbar.SizeChanged += (_, e) =>
        {
            bool stacked = e.NewSize.Width < 340;
            Grid.SetColumnSpan(left, stacked ? 2 : 1);
            Grid.SetRow(right, stacked ? 1 : 0);
            Grid.SetColumn(right, stacked ? 0 : 1);
            Grid.SetColumnSpan(right, stacked ? 2 : 1);
        };
        Grid.SetColumn(right, 1);
        toolbar.Children.Add(right);
        stack.Children.Add(new Border
        {
            BorderBrush = _lineBrush,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 8, 0, 0),
            Child = toolbar,
        });
        var card = new Border
        {
            BorderThickness = new Thickness(1), BorderBrush = _outlineBrush, Background = _cardBrush,
            Padding = new Thickness(14, 12, 12, 10), CornerRadius = new CornerRadius(16),
            Child = stack, AllowDrop = true,
        };
        _composerCard = card;
        _promptInput.GotFocus += (_, _) => SetComposerFocused(true);
        _promptInput.LostFocus += (_, _) => SetComposerFocused(false);
        ConfigureComposerDropTarget(card);
        _composerGroup.Children.Add(card);
        _composerGroup.Children.Add(BuildHomeActions());
        _composerViewport.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        _composerViewport.VerticalContentAlignment = VerticalAlignment.Stretch;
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
        var models = _optionsModelsButton = ShellButton("\uE72E", T(AppStringKeys.MenuModels), () => { flyout.Hide(); NavigateRail("模型与权限"); }, true);
        RememberLocalized(ShellButton("\uEA18", T(AppStringKeys.TaskAccess), () =>
        {
            flyout.Hide();
            OpenTaskDrawer("任务授权");
        }, true, _taskAccessButton), AppStringKeys.TaskAccess);
        var pending = _optionsPendingButton = ShellButton("\uEA18", T(AppStringKeys.MenuPending), () => { flyout.Hide(); NavigateRail("待我确认"); }, true);
        var multimodal = _optionsMultimodalButton = ShellButton("\uE720", T(AppStringKeys.MenuMultimodal), () => { flyout.Hide(); _ = OpenMultimodalSettingsDialogAsync(); }, true);
        flyout.Content = new StackPanel
        {
            Width = 230, Spacing = 8,
            Children =
            {
                pending, _taskAccessButton, multimodal,
                models,
                ShellCaption("模型与推理强度"), _modelCombo, _effortCombo,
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
        if (_nativeChatMode && !await EnsureDesktopHostPromotedAsync()) return;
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
        UpdateSendVisibility();
        _attachmentRow.Children.Clear();
        foreach (var path in _attachments)
        {
            var name = Path.GetFileName(path.TrimEnd('/'));
            var button = NativeStyles.ApplySecondary(new Button
            {
                Content = AppStrings.Current.Format(AppStringKeys.NativeAttachmentChip, (path.EndsWith('/') ? AppStrings.Current[AppStringKeys.NativeReference] : AppStrings.Current[AppStringKeys.NativeUpload]), name),
                FontSize = 12,
                MinHeight = 28,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 3, 8, 3),
                MaxWidth = 210,
            });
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
        if (_nativeChatMode && _sending) { ShellNotice("请先停止当前原生对话"); return; }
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
        if (_terminalVisible && !_terminalAwaitingHost) _ = AttachSessionTerminalAsync();
        _messages.Clear();
        SetRunning(false);
        UpdateConversationLayout();
        RedrawTranscript();
    }

    private void UpdateSendVisibility()
    {
        var show = !_isStreaming || (_attachments.Count == 0 && !string.IsNullOrWhiteSpace(_promptInput.Text));
        _sendButton.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateComposerActions()
    {
        UpdateSendVisibility();
        SetShellButtonText(_sendButton, T(_isStreaming ? AppStringKeys.QueueText : AppStringKeys.Send));
        SetShellButtonText(_stopButton, T(_taskDrawer.IsPaneOpen ? AppStringKeys.NativeStop : AppStringKeys.Stop));
    }

    private async Task SendPromptAsync()
    {
        if (_nativeChatMode)
        {
            if (_attachments.Count == 0)
            {
                if (_nativeHostPromoter?.IsPromoting == true) { ShellNotice("请等待桌面服务启动"); return; }
                await SendNativePromptAsync();
                return;
            }
            if (!await EnsureDesktopHostPromotedAsync()) return;
        }
        if (!_ready || _api == null) { ShellNotice("请等待本机服务连接后再发送"); return; }
        if (_sending || _creating) return;
        var queueing = _isStreaming;
        if (queueing && (_activeSessionId == null || _attachments.Count > 0)) return;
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
            if (!queueing) SetRunning(true);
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
            if (!queueing && _activeSessionId == id) SetRunning(false);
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
        SetComposerFocused(_promptInput.FocusState != FocusState.Unfocused);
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
            SetComposerFocused(true);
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
