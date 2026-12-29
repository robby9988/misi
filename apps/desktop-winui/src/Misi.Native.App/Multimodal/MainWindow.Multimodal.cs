using System.Text;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.App.Multimodal;
using Misi.Native.Core.Multimodal;
using Windows.Media.SpeechRecognition;
using WinRT.Interop;

namespace Misi.Native.App;

public sealed partial class MainWindow
{
    private readonly PttVoiceStateMachine _voiceState = new();
    private readonly StringBuilder _voiceAccumulatedText = new();
    private MultimodalPreferences _multimodalPrefs = MultimodalPreferences.Default;
    private GlobalHotkeyAndPttService? _hotkeyService;
    private FloatingVoiceCapsuleWindow? _voiceCapsule;
    private SnapOverlayWindow? _snapOverlay;
    private SpeechRecognizer? _activeRecognizer;
    private DispatcherQueueTimer? _capsuleDismissTimer;
    private bool _mainWindowFocused = true;
    private bool _multimodalDisposed;
    private int _voiceSessionToken;

    private string MultimodalProfileDir => Path.GetDirectoryName(PinPath)
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MisiNative");

    private void InitializeMultimodal()
    {
        _multimodalPrefs = MultimodalPreferencesStore.Load(MultimodalProfileDir);
        _ = SnapFileHelper.PruneStaleTempFiles(MultimodalProfileDir, TimeSpan.FromHours(24), maxFilesToKeep: 30);

        Activated += OnMainWindowActivatedForMultimodal;

        _capsuleDismissTimer = DispatcherQueue.CreateTimer();
        _capsuleDismissTimer.Interval = TimeSpan.FromMilliseconds(2200);
        _capsuleDismissTimer.IsRepeating = false;
        _capsuleDismissTimer.Tick += (_, _) =>
        {
            _voiceState.DismissFeedback();
            SyncVoiceCapsule();
        };

        if (_options.SmokeExit) return;

        var hwnd = WindowNative.GetWindowHandle(this);
        _hotkeyService = new GlobalHotkeyAndPttService(hwnd, DispatcherQueue, () => _voiceState.IsSessionActive);
        _hotkeyService.VoiceToggleTriggered += () => TriggerVoiceToggle();
        _hotkeyService.SnapTriggered += () => TriggerSnapOverlay();
        _hotkeyService.PttKeyDown += () => HandleVoiceAction(_voiceState.OnPttKeyDown(Environment.TickCount64));
        _hotkeyService.PttKeyUp += () => HandleVoiceAction(_voiceState.OnPttKeyUp(Environment.TickCount64));
        _hotkeyService.PttCancelled += reason => HandleVoiceAction(_voiceState.OnPttComboOrAltGr(Environment.TickCount64, reason));
        _hotkeyService.EscapePressedWhileActive += () => HandleVoiceAction(_voiceState.OnEscape(Environment.TickCount64));

        _hotkeyService.ApplyPreferences(_multimodalPrefs);
        NotifyShortcutRegistrationIssues();
    }

    private void OnMainWindowActivatedForMultimodal(object sender, WindowActivatedEventArgs args)
    {
        _mainWindowFocused = args.WindowActivationState != WindowActivationState.Deactivated;
        SyncVoiceCapsule();
    }

    private void NotifyShortcutRegistrationIssues()
    {
        if (_hotkeyService is null) return;
        if (!string.IsNullOrWhiteSpace(_hotkeyService.VoiceShortcutError))
        {
            ShellNotice(_hotkeyService.VoiceShortcutError);
        }
        else if (!string.IsNullOrWhiteSpace(_hotkeyService.SnapShortcutError))
        {
            ShellNotice(_hotkeyService.SnapShortcutError);
        }
    }

    private void TriggerVoiceToggle()
    {
        if (_multimodalDisposed) return;
        HandleVoiceAction(_voiceState.OnToggleShortcut(Environment.TickCount64));
    }

    private void TriggerSnapOverlay()
    {
        if (_multimodalDisposed) return;
        if (_snapOverlay is not null)
        {
            _snapOverlay.Open();
            return;
        }

        try
        {
            var (mapper, buffer) = Win32MultimodalInterop.CaptureVirtualDesktop();
            var theme = Content is FrameworkElement fe ? fe.ActualTheme : ElementTheme.Default;
            _snapOverlay = new SnapOverlayWindow(
                mapper,
                buffer,
                MultimodalProfileDir,
                theme,
                pngPath => DispatcherQueue.TryEnqueue(() => AddSnapAttachment(pngPath)),
                notice => DispatcherQueue.TryEnqueue(() => ShellNotice(notice)),
                () => _snapOverlay = null);
            _snapOverlay.Open();
        }
        catch (Exception)
        {
            _snapOverlay = null;
            ShellNotice("无法捕获屏幕画面，请重试");
        }
    }

    private void AddSnapAttachment(string pngPath)
    {
        if (_sending)
        {
            ShellNotice("请等待当前任务提交完成后再附加截图");
            return;
        }
        if (!Path.IsPathFullyQualified(pngPath) || !File.Exists(pngPath))
        {
            ShellNotice("截图文件不可用，请重新截图");
            return;
        }
        if (!_attachments.Contains(pngPath, StringComparer.OrdinalIgnoreCase))
        {
            _attachments.Add(pngPath);
        }
        RefreshAttachments();
        _ = SnapFileHelper.PruneStaleTempFiles(MultimodalProfileDir, TimeSpan.FromHours(24), maxFilesToKeep: 30);
        Activate();
        _promptInput.Focus(FocusState.Programmatic);
    }

    private void HandleVoiceAction(VoiceStateAction action)
    {
        _capsuleDismissTimer?.Stop();

        switch (action)
        {
            case VoiceStateAction.StartRecognition:
                SyncVoiceCapsule(forceShowWhileActive: true);
                _ = StartContinuousSpeechRecognitionAsync(++_voiceSessionToken);
                break;
            case VoiceStateAction.StopAndFinalize:
                SyncVoiceCapsule(forceShowWhileActive: true);
                _ = StopContinuousSpeechRecognitionAsync(_voiceSessionToken);
                break;
            case VoiceStateAction.CancelRecognition:
                _voiceSessionToken++;
                _ = CancelContinuousSpeechRecognitionAsync();
                SyncVoiceCapsule(forceShowWhileActive: true);
                _capsuleDismissTimer?.Start();
                break;
            default:
                SyncVoiceCapsule();
                break;
        }
    }

    private async Task StartContinuousSpeechRecognitionAsync(int sessionToken)
    {
        await CancelContinuousSpeechRecognitionAsync();
        if (_multimodalDisposed || sessionToken != _voiceSessionToken) return;

        _voiceAccumulatedText.Clear();
        SpeechRecognizer? recognizer = null;
        try
        {
            recognizer = new SpeechRecognizer();
            var compiled = await recognizer.CompileConstraintsAsync();
            if (_multimodalDisposed || sessionToken != _voiceSessionToken)
            {
                recognizer.Dispose();
                return;
            }
            if (compiled.Status != SpeechRecognitionResultStatus.Success)
            {
                recognizer.Dispose();
                _voiceState.OnRecognitionError("无法启动语音输入，请检查 Windows 语音设置", Environment.TickCount64);
                ShellNotice(_voiceState.StatusMessage);
                SyncVoiceCapsule(forceShowWhileActive: true);
                _capsuleDismissTimer?.Start();
                return;
            }

            recognizer.HypothesisGenerated += (_, args) =>
            {
                if (sessionToken != _voiceSessionToken) return;
                var live = BuildVoicePreview(args.Hypothesis.Text);
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (sessionToken != _voiceSessionToken) return;
                    _voiceState.OnPartialTranscript(live, 0.65);
                    SyncVoiceCapsule(forceShowWhileActive: true);
                });
            };

            recognizer.ContinuousRecognitionSession.ResultGenerated += (_, args) =>
            {
                if (sessionToken != _voiceSessionToken) return;
                var text = args.Result?.Text?.Trim();
                if (!string.IsNullOrEmpty(text))
                {
                    if (_voiceAccumulatedText.Length > 0) _voiceAccumulatedText.Append(' ');
                    _voiceAccumulatedText.Append(text);
                    var combined = _voiceAccumulatedText.ToString();
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (sessionToken != _voiceSessionToken) return;
                        _voiceState.OnPartialTranscript(combined, 0.35);
                        SyncVoiceCapsule(forceShowWhileActive: true);
                    });
                }
            };

            recognizer.ContinuousRecognitionSession.Completed += (_, args) =>
            {
                if (sessionToken != _voiceSessionToken) return;
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (sessionToken != _voiceSessionToken) return;
                    FinalizeVoiceRecognition(args.Status);
                });
            };

            _activeRecognizer = recognizer;
            await recognizer.ContinuousRecognitionSession.StartAsync();
        }
        catch (Exception)
        {
            recognizer?.Dispose();
            if (_activeRecognizer == recognizer) _activeRecognizer = null;
            if (sessionToken != _voiceSessionToken) return;
            _voiceState.OnRecognitionError("无法使用语音输入，请检查 Windows 语音和麦克风权限", Environment.TickCount64);
            ShellNotice(_voiceState.StatusMessage);
            SyncVoiceCapsule(forceShowWhileActive: true);
            _capsuleDismissTimer?.Start();
        }
    }

    private async Task StopContinuousSpeechRecognitionAsync(int sessionToken)
    {
        var recognizer = _activeRecognizer;
        if (recognizer is null)
        {
            FinalizeVoiceRecognition(SpeechRecognitionResultStatus.Success);
            return;
        }

        try
        {
            await recognizer.ContinuousRecognitionSession.StopAsync();
        }
        catch (Exception)
        {
            if (sessionToken == _voiceSessionToken)
            {
                FinalizeVoiceRecognition(SpeechRecognitionResultStatus.Success);
            }
        }
    }

    private async Task CancelContinuousSpeechRecognitionAsync()
    {
        var recognizer = _activeRecognizer;
        _activeRecognizer = null;
        if (recognizer is null) return;

        try
        {
            await recognizer.ContinuousRecognitionSession.CancelAsync();
        }
        catch (Exception) { /* best-effort cancel */ }
        finally
        {
            try { recognizer.Dispose(); } catch { /* ignore */ }
        }
    }

    private void FinalizeVoiceRecognition(SpeechRecognitionResultStatus status)
    {
        var recognizer = _activeRecognizer;
        _activeRecognizer = null;
        if (recognizer is not null)
        {
            try { recognizer.Dispose(); } catch { /* ignore */ }
        }

        var finalText = _voiceAccumulatedText.Length > 0
            ? _voiceAccumulatedText.ToString().Trim()
            : _voiceState.PartialText.Trim();
        _voiceAccumulatedText.Clear();

        if (!string.IsNullOrEmpty(finalText))
        {
            _voiceState.OnRecognitionCompleted(finalText, Environment.TickCount64);
            InsertSuggestion(finalText);
        }
        else if (status != SpeechRecognitionResultStatus.Success && status != SpeechRecognitionResultStatus.UserCanceled)
        {
            _voiceState.OnRecognitionError("语音识别未完成，请检查 Windows 语音与麦克风权限", Environment.TickCount64);
            ShellNotice(_voiceState.StatusMessage);
        }
        else
        {
            _voiceState.OnRecognitionCompleted(string.Empty, Environment.TickCount64);
            ShellNotice(_voiceState.StatusMessage);
        }

        SyncVoiceCapsule(forceShowWhileActive: true);
        _capsuleDismissTimer?.Start();
    }

    private string BuildVoicePreview(string? hypothesis)
    {
        var h = hypothesis?.Trim() ?? string.Empty;
        if (_voiceAccumulatedText.Length == 0) return h;
        if (h.Length == 0) return _voiceAccumulatedText.ToString();
        return $"{_voiceAccumulatedText} {h}";
    }

    private void SyncVoiceCapsule(bool forceShowWhileActive = false)
    {
        if (_multimodalDisposed || _options.SmokeExit) return;

        var hwnd = WindowNative.GetWindowHandle(this);
        bool visible = hwnd == IntPtr.Zero || Win32MultimodalInterop.IsWindowVisible(hwnd);
        bool minimized = hwnd != IntPtr.Zero && Win32MultimodalInterop.IsIconic(hwnd);

        var snapshot = _voiceState.GetCapsuleSnapshot(
            mainWindowFocused: _mainWindowFocused,
            mainWindowVisible: visible,
            mainWindowMinimized: minimized,
            forceShowWhileActive: forceShowWhileActive);

        if (!snapshot.IsVisible)
        {
            _voiceCapsule?.HideWithoutFocus();
            return;
        }

        if (_voiceCapsule is null)
        {
            _voiceCapsule = new FloatingVoiceCapsuleWindow();
            _voiceCapsule.StopRequested += () => HandleVoiceAction(_voiceState.OnToggleShortcut(Environment.TickCount64));
            _voiceCapsule.CancelRequested += () => HandleVoiceAction(_voiceState.OnEscape(Environment.TickCount64));
        }

        var theme = Content is FrameworkElement fe ? fe.ActualTheme : ElementTheme.Default;
        _voiceCapsule.ApplySnapshot(snapshot, theme);
    }

    private async Task OpenMultimodalSettingsDialogAsync()
    {
        if (Content?.XamlRoot is null) return;

        var voiceBox = new TextBox
        {
            Header = "全局语音开关快捷键（留空禁用）",
            PlaceholderText = MultimodalPreferences.DefaultVoiceToggleAccelerator,
            Text = _multimodalPrefs.VoiceToggleAccelerator,
        };
        var snapBox = new TextBox
        {
            Header = "全局截图标注快捷键（留空禁用）",
            PlaceholderText = MultimodalPreferences.DefaultSnapAccelerator,
            Text = _multimodalPrefs.SnapAccelerator,
        };
        var pttToggle = new ToggleSwitch
        {
            Header = "启用 Win32 按住说话（Push-to-Talk）",
            IsOn = _multimodalPrefs.Win32PttEnabled,
        };
        var pttKeyCombo = new ComboBox
        {
            Header = "按住说话触发键",
            ItemsSource = new[] { "Right Alt (右 Alt)", "Right Ctrl (右 Ctrl)" },
            SelectedIndex = _multimodalPrefs.ResolvedPttKey == PttKey.RightCtrl ? 1 : 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var statusNote = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Text = BuildMultimodalStatusSummary(),
        };

        var dialog = new ContentDialog
        {
            Title = "多模态快捷键与语音设置",
            PrimaryButtonText = "保存并应用",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Content.XamlRoot,
            Content = new StackPanel
            {
                Spacing = 12,
                MinWidth = 360,
                Children = { voiceBox, snapBox, pttToggle, pttKeyCombo, statusNote },
            },
        };

        var result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary) return;

        var voiceRaw = voiceBox.Text.Trim();
        var snapRaw = snapBox.Text.Trim();
        if (voiceRaw.Length > 0 && !ShortcutParser.Parse(voiceRaw).Success)
        {
            ShellNotice($"语音快捷键无效：{ShortcutParser.Parse(voiceRaw).Error}");
            return;
        }
        if (snapRaw.Length > 0 && !ShortcutParser.Parse(snapRaw).Success)
        {
            ShellNotice($"截图快捷键无效：{ShortcutParser.Parse(snapRaw).Error}");
            return;
        }

        var next = new MultimodalPreferences
        {
            VoiceToggleAccelerator = voiceRaw,
            SnapAccelerator = snapRaw,
            Win32PttEnabled = pttToggle.IsOn,
            Win32PttKey = pttKeyCombo.SelectedIndex == 1 ? "right_ctrl" : "right_alt",
        };

        _multimodalPrefs = MultimodalPreferencesStore.Save(MultimodalProfileDir, next);
        _hotkeyService?.ApplyPreferences(_multimodalPrefs);
        NotifyShortcutRegistrationIssues();
        if (string.IsNullOrWhiteSpace(_hotkeyService?.VoiceShortcutError)
            && string.IsNullOrWhiteSpace(_hotkeyService?.SnapShortcutError))
        {
            ShellNotice("已保存并应用多模态快捷键设置");
        }
    }

    private string BuildMultimodalStatusSummary()
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(_hotkeyService?.VoiceShortcutError))
            parts.Add($"语音快捷键异常：{_hotkeyService.VoiceShortcutError}");
        if (!string.IsNullOrWhiteSpace(_hotkeyService?.SnapShortcutError))
            parts.Add($"截图快捷键异常：{_hotkeyService.SnapShortcutError}");
        if (_multimodalPrefs.Win32PttEnabled && _hotkeyService is not null && !_hotkeyService.PttHookActive)
            parts.Add("Win32 按住说话钩子未就绪");
        return parts.Count == 0
            ? "状态正常：支持全局语音开关、右 Alt/Ctrl 按住说话（Esc 取消）与冻结屏幕截图标注。"
            : string.Join("\n", parts);
    }

    private void DisposeMultimodal()
    {
        if (_multimodalDisposed) return;
        _multimodalDisposed = true;
        _voiceSessionToken++;
        Activated -= OnMainWindowActivatedForMultimodal;
        _capsuleDismissTimer?.Stop();
        _hotkeyService?.Dispose();
        _hotkeyService = null;
        _snapOverlay?.CloseSafely();
        _snapOverlay = null;
        _voiceCapsule?.CloseSafely();
        _voiceCapsule = null;
        var recognizer = _activeRecognizer;
        _activeRecognizer = null;
        if (recognizer is not null)
        {
            try { recognizer.Dispose(); } catch { /* ignore */ }
        }
    }
}
