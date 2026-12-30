using System.Diagnostics;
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
    private readonly object _voiceTextLock = new();
    private readonly VoiceSessionCoordinator _voiceSessions = new();
    private MultimodalPreferences _multimodalPrefs = MultimodalPreferences.Default;
    private GlobalHotkeyAndPttService? _hotkeyService;
    private FloatingVoiceCapsuleWindow? _voiceCapsule;
    private SnapOverlayWindow? _snapOverlay;
    private SpeechRecognizer? _activeRecognizer;
    private DispatcherQueueTimer? _capsuleDismissTimer;
    private DispatcherQueueTimer? _capsuleIdleCloseTimer;
    private bool _mainWindowFocused = true;
    private bool _multimodalDisposed;
    private int _voiceSessionToken;
    private VoiceSessionLease _voiceLease;

    private string MultimodalProfileDir => Path.GetDirectoryName(PinPath)
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MisiNative");

    private void InitializeMultimodal()
    {
        _multimodalPrefs = MultimodalPreferencesStore.Load(MultimodalProfileDir);
        ScheduleSnapTempPruning(MultimodalProfileDir);

        Activated += OnMainWindowActivatedForMultimodal;

        _capsuleDismissTimer = DispatcherQueue.CreateTimer();
        _capsuleDismissTimer.Interval = TimeSpan.FromMilliseconds(2200);
        _capsuleDismissTimer.IsRepeating = false;
        _capsuleDismissTimer.Tick += (_, _) =>
        {
            _voiceState.DismissFeedback();
            SyncVoiceCapsule();
        };

        _capsuleIdleCloseTimer = DispatcherQueue.CreateTimer();
        _capsuleIdleCloseTimer.Interval = TimeSpan.FromSeconds(60);
        _capsuleIdleCloseTimer.IsRepeating = false;
        _capsuleIdleCloseTimer.Tick += (_, _) =>
        {
            if (_multimodalDisposed || _voiceState.IsSessionActive) return;
            var capsule = _voiceCapsule;
            _voiceCapsule = null;
            capsule?.CloseSafely();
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

    private static void ScheduleSnapTempPruning(string profileDirectory)
    {
        _ = Task.Run(() =>
        {
            try
            {
                _ = SnapFileHelper.PruneStaleTempFiles(profileDirectory, TimeSpan.FromHours(24), maxFilesToKeep: 30);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Snap temp cleanup skipped: {ex.GetType().Name}");
            }
        });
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
        else if (!string.IsNullOrWhiteSpace(_hotkeyService.PttShortcutError))
        {
            ShellNotice(_hotkeyService.PttShortcutError);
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
            if (!_snapOverlay.IsClosed)
            {
                try
                {
                    _snapOverlay.Open();
                    return;
                }
                catch (Exception)
                {
                    // Stale window; drop it and create a fresh overlay below.
                }
            }
            _snapOverlay = null;
        }

        SnapOverlayWindow? created = null;
        try
        {
            var (mapper, buffer) = Win32MultimodalInterop.CaptureVirtualDesktop();
            var theme = Content is FrameworkElement fe ? fe.ActualTheme : ElementTheme.Default;
            int startedGeneration = _conversationGeneration;
            string? startedSessionId = _activeSessionId;
            created = new SnapOverlayWindow(
                mapper,
                buffer,
                MultimodalProfileDir,
                theme,
                pngPath => DispatcherQueue.TryEnqueue(() => AddSnapAttachment(pngPath, startedGeneration, startedSessionId)),
                notice => DispatcherQueue.TryEnqueue(() => ShellNotice(notice)),
                () =>
                {
                    if (ReferenceEquals(_snapOverlay, created)) _snapOverlay = null;
                });
            _snapOverlay = created;
            created.Open();
        }
        catch (Exception)
        {
            if (created is not null)
            {
                if (ReferenceEquals(_snapOverlay, created)) _snapOverlay = null;
                try { created.CloseSafely(); } catch { /* ignore */ }
            }
            ShellNotice("无法捕获屏幕画面，请重试");
        }
    }

    private void AddSnapAttachment(string pngPath, int startedGeneration, string? startedSessionId)
    {
        if (!VoiceSessionCoordinator.MatchesConversation(
                startedGeneration, _conversationGeneration, startedSessionId, _activeSessionId))
        {
            TryDeleteSnapTempFile(pngPath);
            ShellNotice("会话已切换，已取消写入截图");
            return;
        }
        if (_sending)
        {
            TryDeleteSnapTempFile(pngPath);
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
        ScheduleSnapTempPruning(MultimodalProfileDir);
        Activate();
        _promptInput.Focus(FocusState.Programmatic);
    }

    private void TryDeleteSnapTempFile(string pngPath)
    {
        try
        {
            if (!Path.IsPathFullyQualified(pngPath) || !SnapFileHelper.IsSafeSnapFileName(Path.GetFileName(pngPath))) return;
            var expectedDir = Path.GetFullPath(Path.Combine(MultimodalProfileDir, "SnapTemp"));
            var actualDir = Path.GetDirectoryName(Path.GetFullPath(pngPath));
            if (!string.Equals(expectedDir, actualDir, StringComparison.OrdinalIgnoreCase)) return;
            if (File.Exists(pngPath)) File.Delete(pngPath);
        }
        catch (Exception)
        {
            // best-effort cleanup of an unused capture
        }
    }

    private void HandleVoiceAction(VoiceStateAction action)
    {
        _capsuleDismissTimer?.Stop();

        switch (action)
        {
            case VoiceStateAction.StartRecognition:
                SyncVoiceCapsule(forceShowWhileActive: true);
                VoiceSessionLease lease;
                lock (_voiceTextLock) lease = _voiceSessions.Begin(_conversationGeneration, _activeSessionId);
                _voiceSessionToken = lease.Token;
                _voiceLease = lease;
                _ = StartContinuousSpeechRecognitionAsync(lease);
                break;
            case VoiceStateAction.StopAndFinalize:
                SyncVoiceCapsule(forceShowWhileActive: true);
                // Stop recording even while initializing. A listening session drains its final results.
                var stop = RequestVoiceStop(cancelled: false);
                _voiceSessionToken = stop.NewToken;
                _ = StopContinuousSpeechRecognitionAsync(stop);
                break;
            case VoiceStateAction.CancelRecognition:
                var cancel = RequestVoiceStop(cancelled: true);
                _voiceSessionToken = cancel.NewToken;
                _ = CancelContinuousSpeechRecognitionAsync();
                SyncVoiceCapsule(forceShowWhileActive: true);
                _capsuleDismissTimer?.Start();
                break;
            default:
                SyncVoiceCapsule();
                break;
        }
    }

    private async Task StartContinuousSpeechRecognitionAsync(VoiceSessionLease lease)
    {
        int sessionToken = lease.Token;
        // A stale start must not dispose a newer session's recognizer.
        if (_multimodalDisposed || !_voiceSessions.IsCurrent(sessionToken)) return;
        await CancelContinuousSpeechRecognitionAsync();
        if (_multimodalDisposed || !_voiceSessions.IsCurrent(sessionToken)) return;

        lock (_voiceTextLock) _voiceAccumulatedText.Clear();
        SpeechRecognizer? recognizer = null;
        try
        {
            recognizer = new SpeechRecognizer();
            var compiled = await recognizer.CompileConstraintsAsync();
            if (_multimodalDisposed || !_voiceSessions.IsCurrent(sessionToken) || lease.CancellationToken.IsCancellationRequested)
            {
                DisposeRecognizer(recognizer);
                return;
            }
            if (compiled.Status != SpeechRecognitionResultStatus.Success)
            {
                DisposeRecognizer(recognizer);
                RequestVoiceStop(cancelled: true);
                _voiceSessionToken = _voiceSessions.CurrentToken;
                _voiceState.OnRecognitionError("无法启动语音输入，请检查 Windows 语音设置", Environment.TickCount64);
                ShellNotice(_voiceState.StatusMessage);
                SyncVoiceCapsule(forceShowWhileActive: true);
                _capsuleDismissTimer?.Start();
                return;
            }

            recognizer.HypothesisGenerated += (_, args) =>
            {
                if (!_voiceSessions.IsCurrent(sessionToken)) return;
                var live = BuildVoicePreview(args.Hypothesis.Text);
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!_voiceSessions.IsCurrent(sessionToken)) return;
                    _voiceState.OnPartialTranscript(live, 0.65);
                    SyncVoiceCapsule(forceShowWhileActive: true);
                });
            };

            recognizer.ContinuousRecognitionSession.ResultGenerated += (_, args) =>
            {
                var text = args.Result?.Text?.Trim();
                if (!string.IsNullOrEmpty(text))
                {
                    string combined;
                    lock (_voiceTextLock)
                    {
                        if (!_voiceSessions.CanAcceptFinalResult(sessionToken)) return;
                        if (_voiceAccumulatedText.Length > 0) _voiceAccumulatedText.Append(' ');
                        _voiceAccumulatedText.Append(text);
                        combined = _voiceAccumulatedText.ToString();
                    }
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (!_voiceSessions.IsCurrent(sessionToken)) return;
                        _voiceState.OnPartialTranscript(combined, 0.35);
                        SyncVoiceCapsule(forceShowWhileActive: true);
                    });
                }
            };

            recognizer.ContinuousRecognitionSession.Completed += (_, args) =>
            {
                if (!_voiceSessions.IsCurrent(sessionToken)) return;
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!_voiceSessions.IsCurrent(sessionToken)) return;
                    VoiceStopResult ended;
                    lock (_voiceTextLock)
                    {
                        // The recognizer has already completed; no further results are expected.
                        ended = _voiceSessions.RequestStop(cancelled: false);
                        _voiceSessions.CompleteStop(ended.PreviousToken);
                    }
                    _voiceSessionToken = ended.NewToken;
                    FinalizeVoiceRecognition(args.Status, lease);
                });
            };

            _activeRecognizer = recognizer;
            if (!_voiceSessions.TryBeginStart(sessionToken))
            {
                if (_activeRecognizer == recognizer) _activeRecognizer = null;
                DisposeRecognizer(recognizer);
                return;
            }

            await recognizer.ContinuousRecognitionSession.StartAsync();

            if (_multimodalDisposed || !_voiceSessions.TryConfirmStarted(sessionToken))
            {
                // Stopped or cancelled while StartAsync was running: make sure capture is off.
                if (_activeRecognizer == recognizer) _activeRecognizer = null;
                await StopAndDisposeRecognizerAsync(recognizer);
            }
        }
        catch (Exception)
        {
            if (_activeRecognizer == recognizer) _activeRecognizer = null;
            if (recognizer is not null) await StopAndDisposeRecognizerAsync(recognizer);
            if (!_voiceSessions.IsCurrent(sessionToken)) return;
            RequestVoiceStop(cancelled: true);
            _voiceSessionToken = _voiceSessions.CurrentToken;
            _voiceState.OnRecognitionError("无法使用语音输入，请检查 Windows 语音和麦克风权限", Environment.TickCount64);
            ShellNotice(_voiceState.StatusMessage);
            SyncVoiceCapsule(forceShowWhileActive: true);
            _capsuleDismissTimer?.Start();
        }
    }

    private VoiceStopResult RequestVoiceStop(bool cancelled)
    {
        // Serialize invalidation with checking and appending recognition results.
        lock (_voiceTextLock) return _voiceSessions.RequestStop(cancelled);
    }

    private void CancelVoiceForConversationSwitch()
    {
        if (_voiceSessions.Phase == VoiceLifecyclePhase.Idle && !_voiceState.IsSessionActive) return;
        var cancel = RequestVoiceStop(cancelled: true);
        _voiceSessionToken = cancel.NewToken;
        lock (_voiceTextLock) _voiceAccumulatedText.Clear();
        _voiceState.OnEscape(Environment.TickCount64);
        _capsuleDismissTimer?.Stop();
        _ = CancelContinuousSpeechRecognitionAsync();
        if (_multimodalDisposed) return;
        ShellNotice("会话已切换，已取消写入语音结果");
        SyncVoiceCapsule(forceShowWhileActive: true);
        _capsuleDismissTimer?.Start();
    }

    private async Task StopContinuousSpeechRecognitionAsync(VoiceStopResult stop)
    {
        var recognizer = _activeRecognizer;
        try
        {
            if (recognizer is not null)
            {
                try
                {
                    await recognizer.ContinuousRecognitionSession.StopAsync();
                }
                catch (Exception)
                {
                    // Fall through and finalize whatever was recognized.
                }
            }
        }
        finally
        {
            lock (_voiceTextLock) _voiceSessions.CompleteStop(stop.PreviousToken);
        }

        if (recognizer is null)
        {
            // Either nothing was captured yet (initialization still running; it will dispose itself
            // once it observes the invalidated token) or the session already ended.
            if (stop.WasActive) FinalizeVoiceRecognition(SpeechRecognitionResultStatus.Success, _voiceLease);
            return;
        }

        if (_voiceSessions.CurrentToken != stop.NewToken) return; // superseded by a newer session or cancel
        FinalizeVoiceRecognition(SpeechRecognitionResultStatus.Success, _voiceLease);
    }

    private async Task CancelContinuousSpeechRecognitionAsync()
    {
        var recognizer = _activeRecognizer;
        _activeRecognizer = null;
        if (recognizer is null) return;
        await StopAndDisposeRecognizerAsync(recognizer, cancel: true);
    }

    private static async Task StopAndDisposeRecognizerAsync(SpeechRecognizer recognizer, bool cancel = true)
    {
        try
        {
            if (cancel) await recognizer.ContinuousRecognitionSession.CancelAsync();
            else await recognizer.ContinuousRecognitionSession.StopAsync();
        }
        catch (Exception) { /* best-effort stop */ }
        finally
        {
            DisposeRecognizer(recognizer);
        }
    }

    private static void DisposeRecognizer(SpeechRecognizer recognizer)
    {
        try { recognizer.Dispose(); } catch { /* ignore */ }
    }

    private void FinalizeVoiceRecognition(SpeechRecognitionResultStatus status, VoiceSessionLease lease)
    {
        var recognizer = _activeRecognizer;
        _activeRecognizer = null;
        if (recognizer is not null) DisposeRecognizer(recognizer);

        string accumulated;
        lock (_voiceTextLock)
        {
            accumulated = _voiceAccumulatedText.ToString().Trim();
            _voiceAccumulatedText.Clear();
        }
        var finalText = accumulated.Length > 0 ? accumulated : _voiceState.PartialText.Trim();

        if (!VoiceSessionCoordinator.MatchesConversation(
                lease.ConversationGeneration, _conversationGeneration, lease.SessionId, _activeSessionId))
        {
            _voiceState.OnRecognitionCompleted(string.Empty, Environment.TickCount64);
            ShellNotice("会话已切换，已取消写入语音结果");
            SyncVoiceCapsule(forceShowWhileActive: true);
            _capsuleDismissTimer?.Start();
            return;
        }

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
        lock (_voiceTextLock)
        {
            if (_voiceAccumulatedText.Length == 0) return h;
            if (h.Length == 0) return _voiceAccumulatedText.ToString();
            return $"{_voiceAccumulatedText} {h}";
        }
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
            if (_voiceCapsule is not null)
            {
                _voiceCapsule.HideWithoutFocus();
                if (_capsuleIdleCloseTimer is not null && !_capsuleIdleCloseTimer.IsRunning)
                {
                    _capsuleIdleCloseTimer.Start();
                }
            }
            return;
        }

        _capsuleIdleCloseTimer?.Stop();

        if (_voiceCapsule is null || _voiceCapsule.IsClosed)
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
        var existingComboPtt = _multimodalPrefs.ResolvedPttComboShortcut;
        var pttKeyItems = existingComboPtt is not null
            ? new[] { "Right Alt (右 Alt)", "Right Ctrl (右 Ctrl)", existingComboPtt.Canonical }
            : new[] { "Right Alt (右 Alt)", "Right Ctrl (右 Ctrl)" };
        var pttKeyCombo = new ComboBox
        {
            Header = "按住说话触发键",
            ItemsSource = pttKeyItems,
            SelectedIndex = existingComboPtt is not null ? 2 : (_multimodalPrefs.ResolvedPttKey == PttKey.RightCtrl ? 1 : 0),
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
            Win32PttKey = pttKeyCombo.SelectedIndex == 2 && existingComboPtt is not null
                ? existingComboPtt.Canonical
                : pttKeyCombo.SelectedIndex == 1 ? "right_ctrl" : "right_alt",
        };

        _multimodalPrefs = MultimodalPreferencesStore.Save(MultimodalProfileDir, next);
        _hotkeyService?.ApplyPreferences(_multimodalPrefs);
        NotifyShortcutRegistrationIssues();
        if (string.IsNullOrWhiteSpace(_hotkeyService?.VoiceShortcutError)
            && string.IsNullOrWhiteSpace(_hotkeyService?.SnapShortcutError)
            && string.IsNullOrWhiteSpace(_hotkeyService?.PttShortcutError))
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
        if (!string.IsNullOrWhiteSpace(_hotkeyService?.PttShortcutError))
            parts.Add($"按住说话快捷键异常：{_hotkeyService.PttShortcutError}");
        if (_multimodalPrefs.Win32PttEnabled && _hotkeyService is not null && !_hotkeyService.PttHookActive)
            parts.Add("Win32 按住说话钩子未就绪");
        return parts.Count == 0
            ? "状态正常：支持全局语音开关、按住说话与冻结屏幕截图标注。"
            : string.Join("\n", parts);
    }

    private void DisposeMultimodal()
    {
        if (_multimodalDisposed) return;
        _multimodalDisposed = true;
        RequestVoiceStop(cancelled: true);
        _voiceSessionToken = _voiceSessions.CurrentToken;
        Activated -= OnMainWindowActivatedForMultimodal;
        _capsuleDismissTimer?.Stop();
        _capsuleIdleCloseTimer?.Stop();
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
