using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Misi.Native.App.SystemIntegration;
using Misi.Native.Core.AutomationParity;
using Misi.Native.Core.Experience;
using Misi.Native.Core.Host;
using Misi.Native.Core.Protocol;
using Misi.Native.Core.Security;
using Misi.Native.Core.SystemIntegration;
using Windows.UI;
using WinRT.Interop;

namespace Misi.Native.App;

public sealed partial class MainWindow
{
    private const int SwRestore = 9;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint hWnd);

    private readonly object _diagLock = new();
    private readonly Queue<string> _recentDiagnostics = new();
    private const int MaxRecentDiagnosticLines = 64;

    private readonly FatalRecoveryStateMachine _recovery = new(maxAutoRetries: 3);
    private CrashReportStore? _crashReports;
    private TrayPreferencesStore? _trayPreferencesStore;
    private TrayPreferences _trayPreferences = new();
    private TrayIconService? _trayIcon;

    private readonly Border _recoveryBanner = new()
    {
        Visibility = Visibility.Collapsed,
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(12, 8, 12, 8),
        Margin = new Thickness(12, 4, 12, 6),
        BorderThickness = new Thickness(1),
        BorderBrush = new SolidColorBrush(Color.FromArgb(140, 220, 38, 38)),
        Background = new SolidColorBrush(Color.FromArgb(32, 220, 38, 38)),
    };
    private readonly TextBlock _recoveryText = new()
    {
        FontSize = 12,
        TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly Button _recoveryReconnectButton = new() { FontSize = 12 };
    private readonly Button _recoveryLogsButton = new() { FontSize = 12 };

    private DeepLinkRoute? _pendingDeepLink;
    private CancellationTokenSource? _autoReconnectCts;
    private readonly SemaphoreSlim _dialogGate = new(1, 1);
    private readonly object _pendingDisconnectLock = new();
    private bool _hasPendingReconnectDisconnect;
    private Exception? _pendingReconnectDisconnectReason;
    private bool _explicitQuitRequested;
    private bool _windowHiddenToTray;
    private bool _handlingSystemClose;
    private bool _reconnectingHost;
    private string? _pendingReconnectSessionId;
    private bool _conversationChangedDuringReconnect;
    private DshApiClient? _followApi;
    private DshApiClient? _sessionListApi;

    private void RememberReconnectSession()
    {
        if (string.IsNullOrEmpty(_pendingReconnectSessionId) && !string.IsNullOrEmpty(_activeSessionId))
        {
            _pendingReconnectSessionId = _activeSessionId;
        }
    }

    private bool IsTrayAvailable => _trayIcon is { IsCreated: true };

    private void RegisterHostSecret(string? secret)
    {
        if (string.IsNullOrWhiteSpace(secret)) return;
        _crashReports?.RegisterSecret(secret);
        Program.RegisterCrashReportSecret(secret);
    }

    private async Task<ContentDialogResult?> TryShowDialogAsync(ContentDialog dialog)
    {
        if (_rootGrid.XamlRoot is null || _windowLifetime.IsCancellationRequested)
        {
            return null;
        }
        if (!await _dialogGate.WaitAsync(0))
        {
            return null;
        }
        try
        {
            dialog.XamlRoot = _rootGrid.XamlRoot;
            return await dialog.ShowAsync();
        }
        catch (COMException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
        finally
        {
            _dialogGate.Release();
        }
    }

    internal string CrashReportsDirectory => _crashReports?.DirectoryPath
        ?? Path.Combine(ResolveDataRoot(), "crash-reports");

    private string ResolveDataRoot()
    {
        if (!string.IsNullOrWhiteSpace(_options.ProfileDir))
        {
            return Path.GetFullPath(_options.ProfileDir);
        }
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MisiNative");
    }

    private void BuildRecoveryBanner()
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _recoveryReconnectButton.Click += (_, _) => _ = ReconnectOrRestartHostAsync(manual: true);
        _recoveryLogsButton.Click += (_, _) => OpenCrashReportsFolder();

        Grid.SetColumn(_recoveryText, 0);
        Grid.SetColumn(_recoveryReconnectButton, 1);
        Grid.SetColumn(_recoveryLogsButton, 2);

        grid.Children.Add(_recoveryText);
        grid.Children.Add(_recoveryReconnectButton);
        grid.Children.Add(_recoveryLogsButton);
        _recoveryBanner.Child = grid;
    }

    private void InitializeSystemIntegration()
    {
        var dataRoot = ResolveDataRoot();
        _crashReports = Program.CrashReports ?? new CrashReportStore(Path.Combine(dataRoot, "crash-reports"));
        _trayPreferencesStore = new TrayPreferencesStore(Path.Combine(dataRoot, "tray-preferences.json"));
        _trayPreferences = _trayPreferencesStore.Load();

        _hostManager.DiagnosticReceived += RecordHostDiagnostic;

        if (DeepLinkRouter.TryParse(_options.InitialDeepLink, out var initialRoute, out _) && initialRoute is not null)
        {
            _pendingDeepLink = initialRoute;
        }

        if (!_options.SmokeExit)
        {
            _ = Task.Run(() => ProtocolRegistrationHelper.EnsureCurrentUserRegistered());
            InitializeTrayIcon();
        }
    }

    private void InitializeTrayIcon()
    {
        try
        {
            var hwnd = WindowNative.GetWindowHandle(this);
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Brand", "Misi.ico");
            _trayIcon = new TrayIconService(
                hwnd,
                iconPath,
                isWindowVisible: () => !_windowHiddenToTray,
                isCloseToTrayEnabled: () => _trayPreferences.CloseToTray);

            _trayIcon.ActivateRequested += () => DispatcherQueue.TryEnqueue(RestoreAndActivateWindow);
            _trayIcon.ToggleWindowRequested += () => DispatcherQueue.TryEnqueue(() =>
            {
                if (_windowHiddenToTray) RestoreAndActivateWindow();
                else HideWindowToTray();
            });
            _trayIcon.NewTaskRequested += () => DispatcherQueue.TryEnqueue(() =>
            {
                RestoreAndActivateWindow();
                if (_ready) _ = CreateAndSelectSessionAsync();
            });
            _trayIcon.ToggleCloseToTrayRequested += () => DispatcherQueue.TryEnqueue(() =>
            {
                _trayPreferences = _trayPreferences with { CloseToTray = !_trayPreferences.CloseToTray };
                _trayPreferencesStore?.TrySave(_trayPreferences);
                ShellNotice(T(_trayPreferences.CloseToTray ? AppStringKeys.TrayCloseToTrayEnabled : AppStringKeys.TrayCloseToTrayDisabled));
            });
            _trayIcon.ExitRequested += () => DispatcherQueue.TryEnqueue(RequestExplicitQuit);
            _trayIcon.MenuLabelsProvider = () => new TrayMenuLabels(
                T(AppStringKeys.TrayShow), T(AppStringKeys.TrayHide), T(AppStringKeys.TrayNewTask),
                T(AppStringKeys.TrayCloseToTray), T(AppStringKeys.TrayExit));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Tray initialization failed: {ex.GetType().Name}");
        }
    }

    internal void HandleSingleInstanceMessage(SingleInstanceMessage message)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_windowLifetime.IsCancellationRequested) return;
            RestoreAndActivateWindow();
            switch (message.Kind)
            {
                case SingleInstanceCommandKind.Activate:
                    break;
                case SingleInstanceCommandKind.NewTask:
                    if (_ready) _ = CreateAndSelectSessionAsync();
                    else _pendingDeepLink = new DeepLinkRoute(DeepLinkActionKind.NewTask, "misi://new");
                    break;
                case SingleInstanceCommandKind.OpenDeepLink:
                    if (DeepLinkRouter.TryParse(message.DeepLinkUri, out var route, out _) && route is not null)
                    {
                        _ = HandleDeepLinkRouteAsync(route);
                    }
                    break;
            }
        });
    }

    private async Task FlushPendingDeepLinkAsync()
    {
        var route = _pendingDeepLink;
        _pendingDeepLink = null;
        if (route is not null)
        {
            await HandleDeepLinkRouteAsync(route);
        }
    }

    private async Task HandleDeepLinkRouteAsync(DeepLinkRoute route)
    {
        if (!_ready)
        {
            _pendingDeepLink = route;
            return;
        }

        RestoreAndActivateWindow();
        switch (route.Kind)
        {
            case DeepLinkActionKind.Open:
                break;
            case DeepLinkActionKind.NewTask:
                await CreateAndSelectSessionAsync();
                break;
            case DeepLinkActionKind.OpenSession when !string.IsNullOrWhiteSpace(route.SessionId):
                await SelectSessionAsync(route.SessionId);
                break;
            case DeepLinkActionKind.OpenSettings:
                await ShowSettingsAsync(account: false);
                break;
            case DeepLinkActionKind.OpenAccount:
                await ShowSettingsAsync(account: true);
                break;
        }
    }

    private void RestoreAndActivateWindow()
    {
        _windowHiddenToTray = false;
        try
        {
            AppWindow.Show();
            var hwnd = WindowNative.GetWindowHandle(this);
            if (hwnd != 0)
            {
                ShowWindow(hwnd, SwRestore);
                SetForegroundWindow(hwnd);
            }
            Activate();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"RestoreAndActivateWindow failed: {ex.GetType().Name}");
        }
    }

    private Task TrySuspendBrowserAsync() =>
        (_preferenceSurface as ToolCenter)?.Browser?.TrySuspendBrowserAsync() ?? Task.CompletedTask;

    private void HideWindowToTray()
    {
        _windowHiddenToTray = true;
        try
        {
            AppWindow.Hide();
            _ = TrySuspendBrowserAsync();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"HideWindowToTray failed: {ex.GetType().Name}");
        }
    }

    private void RequestExplicitQuit()
    {
        _explicitQuitRequested = true;
        RestoreAndActivateWindow();
        Close();
    }

    private async void OnSystemIntegrationWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (args.Cancel || _options.SmokeExit || _windowLifetime.IsCancellationRequested) return;
        if (_handlingSystemClose)
        {
            args.Cancel = true;
            return;
        }

        var hasActiveTasks = _isStreaming || _approvals.Count > 0;
        var inspection = new QuitInspectionState(
            HasActiveTasks: hasActiveTasks,
            HasEnabledScheduledTasks: false,
            InspectionUnknown: false);

        // Quick path: hide directly to tray only if the tray icon was created successfully.
        if (!_explicitQuitRequested && IsTrayAvailable && _trayPreferences.CloseToTray && _trayPreferences.BackgroundNoticeShown)
        {
            args.Cancel = true;
            HideWindowToTray();
            return;
        }

        args.Cancel = true;
        _handlingSystemClose = true;
        try
        {
            if (!_explicitQuitRequested && IsTrayAvailable && _trayPreferences.CloseToTray && !_trayPreferences.BackgroundNoticeShown)
            {
                var noticeDialog = new ContentDialog
                {
                    Title = T(AppStringKeys.BackgroundNoticeTitle),
                    Content = T(AppStringKeys.BackgroundNoticeBody),
                    PrimaryButtonText = T(AppStringKeys.MinimizeToTray),
                    SecondaryButtonText = T(AppStringKeys.QuitDirectly),
                    CloseButtonText = T(AppStringKeys.Cancel),
                    DefaultButton = ContentDialogButton.Primary,
                };
                var noticeResult = await TryShowDialogAsync(noticeDialog);
                if (noticeResult is null or ContentDialogResult.None)
                {
                    return;
                }
                if (noticeResult == ContentDialogResult.Primary)
                {
                    _trayPreferences = _trayPreferences with { BackgroundNoticeShown = true };
                    _trayPreferencesStore?.TrySave(_trayPreferences);
                    HideWindowToTray();
                    return;
                }

                // User chose "直接退出" on the first-close notice.
                _explicitQuitRequested = true;
            }

            // Explicit quit or CloseToTray disabled: inspect scheduled tasks as well.
            if (_ready && _rpc is not null)
            {
                try
                {
                    using var inspectCts = CancellationTokenSource.CreateLinkedTokenSource(_windowLifetime.Token);
                    inspectCts.CancelAfter(TimeSpan.FromSeconds(2));
                    var tasks = await new AutomationParityClient(_rpc).CatalogAsync(inspectCts.Token);
                    var hasScheduled = tasks.Any(t => string.Equals(t.Status, "active", StringComparison.OrdinalIgnoreCase));
                    inspection = inspection with { HasEnabledScheduledTasks = hasScheduled };
                }
                catch
                {
                    inspection = inspection with { InspectionUnknown = !hasActiveTasks };
                }
            }

            var prompt = TrayAndExitPolicy.ResolveQuitPrompt(inspection);
            if (prompt != QuitConfirmationPrompt.None)
            {
                var canMinimizeToTray = IsTrayAvailable;
                var confirmDialog = new ContentDialog
                {
                    Title = T(AppStringKeys.QuitConfirmTitle),
                    Content = LocalizedQuitMessage(prompt),
                    PrimaryButtonText = T(AppStringKeys.QuitAnyway),
                    SecondaryButtonText = canMinimizeToTray ? T(AppStringKeys.MinimizeToTray) : null,
                    CloseButtonText = T(AppStringKeys.Cancel),
                    DefaultButton = canMinimizeToTray ? ContentDialogButton.Secondary : ContentDialogButton.Close,
                };
                var confirmResult = await TryShowDialogAsync(confirmDialog);
                if (canMinimizeToTray && confirmResult == ContentDialogResult.Secondary)
                {
                    _explicitQuitRequested = false;
                    HideWindowToTray();
                    return;
                }
                if (confirmResult != ContentDialogResult.Primary)
                {
                    _explicitQuitRequested = false;
                    return;
                }
            }

            if (!await ConfirmDocumentExitAsync())
            {
                _explicitQuitRequested = false;
                return;
            }

            if (_terminalIds.Count > 0)
            {
                await ReleaseTerminalsAsync();
            }

            _explicitQuitRequested = true;
            // Temporarily bypass this handler on the confirmed close.
            AppWindow.Closing -= OnSystemIntegrationWindowClosing;
            DispatcherQueue.TryEnqueue(Close);
        }
        finally
        {
            _handlingSystemClose = false;
        }
    }

    private void RecordHostDiagnostic(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        lock (_diagLock)
        {
            if (_recentDiagnostics.Count >= MaxRecentDiagnosticLines)
            {
                _recentDiagnostics.Dequeue();
            }
            _recentDiagnostics.Enqueue(line);
        }
    }

    private IReadOnlyList<string> SnapshotDiagnostics()
    {
        lock (_diagLock)
        {
            return _recentDiagnostics.ToArray();
        }
    }

    private string? WriteSanitizedCrashReport(CrashReportSource source, string summary, Exception? ex = null)
    {
        var secrets = new List<string>();
        if (!string.IsNullOrWhiteSpace(_options.AttachSecret)) secrets.Add(_options.AttachSecret);
        if (!string.IsNullOrWhiteSpace(_hostManager.Connection?.Secret)) secrets.Add(_hostManager.Connection.Secret);

        return _crashReports?.TryWriteReport(new CrashReportInput(
            Source: source,
            Summary: summary,
            Exception: ex,
            RecentDiagnostics: SnapshotDiagnostics(),
            AppVersion: typeof(MainWindow).Assembly.GetName().Version?.ToString() ?? "dev",
            TimestampUtc: DateTimeOffset.UtcNow,
            KnownSecrets: secrets));
    }

    private void HandleMuxDisconnected(Exception? reason)
    {
        if (_windowLifetime.IsCancellationRequested) return;

        if (_reconnectingHost)
        {
            lock (_pendingDisconnectLock)
            {
                _hasPendingReconnectDisconnect = true;
                _pendingReconnectDisconnectReason = reason;
            }
            return;
        }

        var reportPath = WriteSanitizedCrashReport(
            CrashReportSource.Host,
            reason?.Message ?? "Desktop Host WebSocket connection closed unexpectedly.",
            reason);

        var snapshot = _recovery.OnDisconnected(reason?.Message ?? "本机服务连接已断开", reportPath);
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_windowLifetime.IsCancellationRequested) return;
            RememberReconnectSession();
            _ready = false;
            _sendButton.IsEnabled = false;
            SetLocalizedStatus(connected: false, AppStringKeys.StatusDisconnected, "");
            UpdateRecoveryBanner(snapshot);
            if (snapshot.CanAutoRetry && snapshot.NextRetryDelay is { } delay)
            {
                ScheduleAutoReconnect(delay);
            }
        });
    }

    private void HandleHostStartupFailure(Exception ex)
    {
        var reportPath = WriteSanitizedCrashReport(
            CrashReportSource.Startup,
            "Desktop Host startup or initial connection failed.",
            ex);
        var snapshot = _recovery.OnFatal(ex.Message, reportPath);
        UpdateRecoveryBanner(snapshot);
    }

    private void UpdateRecoveryBanner(HostRecoverySnapshot snapshot)
    {
        if (!snapshot.NeedsUserAttention)
        {
            _recoveryBanner.Visibility = Visibility.Collapsed;
            return;
        }

        _lastRecoverySnapshot = snapshot;
        var status = LocalizedRecoveryStatus(snapshot);
        _recoveryText.Text = string.IsNullOrWhiteSpace(snapshot.LastErrorSummary)
            ? status
            : $"{status}（{snapshot.LastErrorSummary}）";
        _recoveryReconnectButton.Content = T(AppStringKeys.RecoveryReconnect);
        _recoveryLogsButton.Content = T(AppStringKeys.RecoveryOpenLogs);
        _recoveryReconnectButton.IsEnabled = snapshot.State != HostRecoveryState.Reconnecting;
        _recoveryBanner.Visibility = Visibility.Visible;
    }

    private void ScheduleAutoReconnect(TimeSpan delay)
    {
        _autoReconnectCts?.Cancel();
        _autoReconnectCts?.Dispose();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_windowLifetime.Token);
        _autoReconnectCts = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delay, cts.Token).ConfigureAwait(false);
                DispatcherQueue.TryEnqueue(() => _ = ReconnectOrRestartHostAsync(manual: false));
            }
            catch (OperationCanceledException)
            {
                // Cancelled by manual reconnect, successful connection, or window close.
            }
        });
    }

    private async Task ReconnectOrRestartHostAsync(bool manual)
    {
        if (_windowLifetime.IsCancellationRequested || _reconnectingHost) return;
        if (!_recovery.TryBeginReconnect(manual, out var snapshot))
        {
            UpdateRecoveryBanner(snapshot);
            return;
        }

        _autoReconnectCts?.Cancel();
        RememberReconnectSession();
        _conversationChangedDuringReconnect = false;
        lock (_pendingDisconnectLock)
        {
            _hasPendingReconnectDisconnect = false;
            _pendingReconnectDisconnectReason = null;
        }
        _reconnectingHost = true;
        UpdateRecoveryBanner(snapshot);

        var reconnected = false;
        try
        {
            // Keep the active conversation and its composer intact while replacing the host connection.
            while (_followLifetime is { } previousLifetime)
            {
                var previousTask = _followTask;
                try { previousLifetime.Cancel(); } catch { }
                try { await previousTask; } catch { }
                if (ReferenceEquals(_followLifetime, previousLifetime))
                {
                    previousLifetime.Dispose();
                    _followLifetime = null;
                }
            }

            await DisposeSessionControlHubAsync();
            if (_workspaceStream is not null)
            {
                try { await _workspaceStream.DisposeAsync(); } catch { }
                _workspaceStream = null;
            }
            if (_mux is not null)
            {
                _mux.Disconnected -= HandleMuxDisconnected;
                try { await _mux.DisposeAsync(); } catch { }
                _mux = null;
            }
            _followLifetime?.Cancel();
            _followLifetime = null;
            _rpc?.Dispose();
            _rpc = null;
            CloseTaskDrawer();
            _api = null;

            if (string.IsNullOrWhiteSpace(_options.AttachUrl))
            {
                _hostManager.DiagnosticReceived -= RecordHostDiagnostic;
                try { await _hostManager.DisposeAsync(); } catch { }
                _hostManager = new HostProcessManager();
                _hostManager.DiagnosticReceived += RecordHostDiagnostic;
            }

            await InitializeHostAndConnectAsync();
            reconnected = true;

            if (!_windowLifetime.IsCancellationRequested)
            {
                await RestoreSessionAfterReconnectAsync();
            }
        }
        catch (Exception ex) when (!_windowLifetime.IsCancellationRequested)
        {
            var reportPath = WriteSanitizedCrashReport(CrashReportSource.Host, "Host reconnect failed.", ex);
            var failed = _recovery.OnReconnectFailed(ex.Message, reportPath);
            UpdateRecoveryBanner(failed);
            if (failed.CanAutoRetry && failed.NextRetryDelay is { } delay)
            {
                ScheduleAutoReconnect(delay);
            }
        }
        finally
        {
            _reconnectingHost = false;
        }

        if (reconnected && !_windowLifetime.IsCancellationRequested)
        {
            bool hadPendingDisconnect;
            Exception? pendingReason;
            lock (_pendingDisconnectLock)
            {
                hadPendingDisconnect = _hasPendingReconnectDisconnect;
                pendingReason = _pendingReconnectDisconnectReason;
                _hasPendingReconnectDisconnect = false;
                _pendingReconnectDisconnectReason = null;
            }
            if (hadPendingDisconnect)
            {
                HandleMuxDisconnected(pendingReason);
            }
        }
    }

    private async Task RestoreSessionAfterReconnectAsync()
    {
        var targetSessionId = _pendingReconnectSessionId;
        var restoringUserSelection = false;
        if (targetSessionId is null && _conversationChangedDuringReconnect &&
            _activeSessionId is { } selectedSessionId &&
            (_followLifetime is null || _followTask.IsCompleted || !ReferenceEquals(_followApi, _api)))
        {
            // Keep the user's newer choice and subscribe it to the replacement host.
            targetSessionId = selectedSessionId;
            restoringUserSelection = true;
        }

        if (string.IsNullOrWhiteSpace(targetSessionId) ||
            !string.Equals(_activeSessionId, targetSessionId, StringComparison.Ordinal)) return;

        var api = _api ?? throw new InvalidOperationException("本机服务尚未连接，无法恢复会话订阅");
        var generation = _conversationGeneration;
        if (!ReferenceEquals(_sessionListApi, api))
        {
            // Never conclude that a session was deleted using a stale or failed session list.
            var sessions = await api.ListSessionsAsync(_windowLifetime.Token);
            if (_windowLifetime.IsCancellationRequested) return;
            if (!ReferenceEquals(api, _api))
                throw new InvalidOperationException("本机服务连接已变化，无法恢复会话订阅");
            ++_sessionListRequest;
            _allSessions = sessions.OrderByDescending(s => s.UpdatedAt).ToList();
            _sessionListApi = api;
            RefreshFilteredSessionList();
            UpdateConversationLayout();
        }

        if (_windowLifetime.IsCancellationRequested || generation != _conversationGeneration ||
            !string.Equals(_activeSessionId, targetSessionId, StringComparison.Ordinal)) return;
        if (!restoringUserSelection &&
            !string.Equals(_pendingReconnectSessionId, targetSessionId, StringComparison.Ordinal)) return;

        var sessionExists = _allSessions.Any(s =>
            string.Equals(s.SessionId, targetSessionId, StringComparison.Ordinal));
        if (sessionExists)
        {
            RestoreSessionSubscription(targetSessionId);
            _pendingReconnectSessionId = null;
        }
        else
        {
            ClearMissingSession();
            _pendingReconnectSessionId = null;
            await SafeLoadSessionsAsync();
            ShellNotice("本机服务已重启，原会话已不存在，已刷新会话列表");
        }
    }

    private void RestoreSessionSubscription(string sessionId)
    {
        var api = _api ?? throw new InvalidOperationException("本机服务尚未连接，无法恢复会话订阅");
        _followLifetime?.Cancel();
        ResetInteractiveSurfaces();
        _activeSessionId = sessionId;

        var workspace = _workspaces.FirstOrDefault(w => w.SessionIds.Contains(sessionId));
        var session = _allSessions.FirstOrDefault(s => s.SessionId == sessionId);
        workspace ??= _workspaces.FirstOrDefault(w => string.Equals(w.Path, session?.Cwd, StringComparison.OrdinalIgnoreCase));
        if (workspace != null) _workspaceCombo.SelectedItem = workspace;
        if (_terminalVisible) _ = AttachSessionTerminalAsync();

        // FollowAsync creates a fresh transcript; its first snapshot replaces the message history.
        _messages.Clear();
        SetRunning(false);
        UpdateConversationLayout();
        RedrawTranscript();

        _followLifetime = CancellationTokenSource.CreateLinkedTokenSource(_windowLifetime.Token);
        _followApi = api;
        _followTask = FollowAsync(api, sessionId, _followLifetime);
        _sessionListView.SelectedItem = _sessions.FirstOrDefault(s => s.SessionId == sessionId);
    }

    private void ClearMissingSession()
    {
        _conversationGeneration++;
        CancelVoiceForConversationSwitch();
        _followLifetime?.Cancel();
        _followLifetime = null;
        ResetInteractiveSurfaces();
        if (_documentVisible) CloseDocument();

        // Keep unsent content on Home together with any existing Home draft.
        if (_drafts.Remove("", out var homeDraft))
        {
            if (homeDraft.Text.Length > 0 && _promptInput.Text.Length > 0)
                _promptInput.Text = homeDraft.Text + Environment.NewLine + _promptInput.Text;
            else if (homeDraft.Text.Length > 0)
                _promptInput.Text = homeDraft.Text;
            foreach (var path in homeDraft.Paths)
            {
                if (!_attachments.Contains(path, StringComparer.OrdinalIgnoreCase))
                    _attachments.Add(path);
            }
            RefreshAttachments();
        }

        _activeSessionId = null;
        if (_terminalVisible) _ = AttachSessionTerminalAsync();
        _messages.Clear();
        SetRunning(false);
        UpdateConversationLayout();
        RedrawTranscript();
        _sessionListView.SelectedItem = null;
    }

    private void OpenCrashReportsFolder()
    {
        try
        {
            var allowedRoot = ResolveDataRoot();
            var preCheck = DesktopBoundarySecurity.ValidateSafeLocalDirectoryOpen(
                CrashReportsDirectory,
                allowedRoot,
                requireExists: false);
            if (!preCheck.IsValid || preCheck.Value is not { } safeDir)
            {
                ShellNotice("崩溃日志目录路径无效，已阻止打开");
                return;
            }

            Directory.CreateDirectory(safeDir);
            var verified = DesktopBoundarySecurity.ValidateSafeLocalDirectoryOpen(
                safeDir,
                allowedRoot,
                requireExists: true);
            if (!verified.IsValid || verified.Value is not { } verifiedDir)
            {
                ShellNotice("崩溃日志目录安全校验未通过，已阻止打开");
                return;
            }

            var explorer = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                "explorer.exe");
            var startInfo = new ProcessStartInfo
            {
                FileName = explorer,
                UseShellExecute = false,
            };
            startInfo.ArgumentList.Add(verifiedDir);
            using var _ = Process.Start(startInfo);
        }
        catch (Exception)
        {
            ShellNotice("无法打开崩溃日志目录");
        }
    }

    private void TeardownSystemIntegration()
    {
        try { _autoReconnectCts?.Cancel(); } catch { }
        _autoReconnectCts?.Dispose();
        _autoReconnectCts = null;
        _hostManager.DiagnosticReceived -= RecordHostDiagnostic;
        _trayIcon?.Dispose();
        _trayIcon = null;
    }
}
