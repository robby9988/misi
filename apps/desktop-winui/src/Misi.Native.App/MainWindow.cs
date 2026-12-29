using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Misi.Native.Core.Experience;
using Misi.Native.Core.Host;
using Misi.Native.Core.Interaction;
using Misi.Native.Core.Protocol;
using Misi.Native.Core.Rendering;
using Misi.Native.Core.Terminal;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;

namespace Misi.Native.App;

/// <summary>
/// Windows 11 minimalist engineering client (Fluent 2 + Mica Alt + custom titlebar + zero WebView2).
/// Connects directly to the local Desktop Host via /api HTTP RPC and /api/remote.mux WebSocket.
/// </summary>
public sealed partial class MainWindow : Window
{
    private static readonly FontFamily MonoFont = new("Cascadia Code, Consolas, Courier New");

    private readonly AppStartupOptions _options;
    private HostProcessManager _hostManager = new();
    private DshRpcClient? _rpc;
    private RemoteMuxClient? _mux;
    private DshApiClient? _api;

    private MuxStreamHandle? _workspaceStream;
    private readonly CancellationTokenSource _windowLifetime = new();
    private CancellationTokenSource? _followLifetime;
    private Task _followTask = Task.CompletedTask;
    private int _conversationSize = 14;
    private readonly List<NativeConversationMessage> _rendered = [];
    private bool _confirmingTerminalExit;
    private TerminalAttachment? _terminal;
    private readonly Dictionary<string, string> _terminalIds = new();
    private Task _terminalDetach = Task.CompletedTask;
    private int _terminalGeneration;
    private bool _closingTerminals;

    private readonly ObservableCollection<WorkspaceItem> _workspaces = [];
    private readonly ObservableCollection<SessionSummaryItem> _sessions = [];
    private readonly ObservableCollection<ModelOption> _models = [];
    private readonly List<NativeConversationMessage> _messages = [];

    private WorkspaceItem? _activeWorkspace;
    private string? _activeSessionId;
    private long _windowReadyMs;
    private bool _sidebarVisible = true;
    private bool _terminalVisible;
    private bool _isStreaming;
    private string? _pendingApprovalEventId;
    private readonly Dictionary<string, RemoteWaterfallRequest> _approvals = [];
    private bool _replying;

    // UI Elements
    private readonly Grid _rootGrid = new();
    private readonly RowDefinition _terminalRow = new() { Height = new GridLength(0) };

    private readonly TextBlock _statusDot = new();
    private readonly TextBlock _statusText = new();
    private readonly TextBlock _metricsText = new();
    private readonly ComboBox _workspaceCombo = new();
    private readonly TextBox _sessionSearchBox = new();
    private readonly ListView _sessionListView = new();

    private readonly ScrollViewer _transcriptScroll = new();
    private readonly StackPanel _transcriptPanel = new();
    private readonly Border _approvalBar = new();
    private readonly Button _allow = new() { FontSize = 12 };
    private readonly Button _deny = new() { Content = AppStrings.Current[AppStringKeys.NativeDeny], FontSize = 12 };
    private readonly TextBlock _approvalText = new();

    private readonly TextBox _promptInput = new();
    private readonly ComboBox _modelCombo = new();
    private readonly ComboBox _effortCombo = new();
    private readonly Button _sendButton = new();
    private readonly Button _stopButton = new();

    private readonly Border _terminalPane = new();
    private readonly TerminalView _terminalOutput = new(MonoFont);
    private readonly TextBlock _terminalStatus = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _terminalInput = new();

    public MainWindow(AppStartupOptions options)
    {
        Activated += (_, args) => _sessionWindowActive = args.WindowActivationState != WindowActivationState.Deactivated;
        _options = options;
        Title = "Misi";

        ApplyWindows11Chrome();
        AppWindow.Closing += OnSystemIntegrationWindowClosing;
        LoadUiPreferences();
        BuildLayout();
        ApplyShellLanguage();
        RegisterKeyboardShortcuts();
        InitializeSystemIntegration();
        InitializeMultimodal();
        _themeButton.IsEnabled = false;

        _windowReadyMs = Program.ProcessStopwatch.ElapsedMilliseconds;
        Closed += OnWindowClosed;

        _ = InitializeHostAndConnectAsync();
    }

    private void ApplyWindows11Chrome()
    {
        ExtendsContentIntoTitleBar = true;
        if (MicaController.IsSupported())
        {
            SystemBackdrop = new MicaBackdrop { Kind = MicaKind.BaseAlt };
        }
        else if (DesktopAcrylicController.IsSupported())
        {
            SystemBackdrop = new DesktopAcrylicBackdrop();
        }

        if (AppWindow is not null)
        {
            WindowPlacement.Center(this, 1440, 900);
            var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "Brand", "Misi.ico");
            if (File.Exists(icon)) AppWindow.SetIcon(icon);
            AppWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
            AppWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        }
    }

    private Grid BuildWorkspaceArea()
    {
        var area = new Grid();
        area.RowDefinitions.Add(_historyRow);
        area.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Approval bar
        area.RowDefinitions.Add(_inputRow);
        area.RowDefinitions.Add(_terminalRow); // Collapsible terminal

        // Center the width-limited transcript within the viewport, independent of message length.
        _transcriptScroll.Content = new Grid { Children = { _transcriptPanel } };
        _transcriptScroll.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        _transcriptScroll.HorizontalScrollMode = ScrollMode.Disabled;
        _transcriptPanel.SizeChanged += (_, change) =>
        {
            var previousBottom = change.PreviousSize.Height - _transcriptScroll.ViewportHeight;
            if (previousBottom - _transcriptScroll.VerticalOffset < 24)
                _transcriptScroll.ChangeView(0, change.NewSize.Height, null, true);
        };
        _transcriptScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        Grid.SetRow(_transcriptScroll, 0);
        area.Children.Add(_transcriptScroll);

        // Native approval / interaction bar (collapsed until Host sends waterfall)
        _approvalBar.Visibility = Visibility.Collapsed;
        _approvalBar.Padding = new Thickness(16, 8, 16, 8);
        _approvalBar.Background = new SolidColorBrush(Color.FromArgb(40, 245, 158, 11));
        _approvalBar.BorderThickness = new Thickness(0, 1, 0, 1);
        _approvalBar.BorderBrush = new SolidColorBrush(Color.FromArgb(120, 245, 158, 11));
        var approvalGrid = new Grid { ColumnSpacing = 8 };
        approvalGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        approvalGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        approvalGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _approvalText.TextWrapping = TextWrapping.Wrap;
        _approvalText.IsTextSelectionEnabled = true;
        _approvalText.VerticalAlignment = VerticalAlignment.Center;
        _approvalText.FontSize = 12;
        var allowBtn = _allow;
        allowBtn.Click += (_, _) => _ = RespondApprovalAsync("allowed-once");
        var denyBtn = _deny;
        denyBtn.Click += (_, _) => _ = RespondApprovalAsync("rejected");
        Grid.SetColumn(allowBtn, 1);
        Grid.SetColumn(denyBtn, 2);
        approvalGrid.Children.Add(new ScrollViewer { Content = _approvalText, MaxHeight = 120 });
        approvalGrid.Children.Add(allowBtn);
        approvalGrid.Children.Add(denyBtn);
        _approvalBar.Child = approvalGrid;
        var interactions = new StackPanel();
        interactions.Children.Add(_approvalBar);
        interactions.Children.Add(_questionPanel);
        var viewport = new ScrollViewer
        {
            Content = interactions, MaxHeight = 320,
            HorizontalScrollMode = ScrollMode.Disabled, HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        Grid.SetRow(viewport, 1);
        area.Children.Add(viewport);

        // Composer
        var composer = BuildComposer();
        Grid.SetRow(composer, 2);
        area.Children.Add(composer);

        // Native collapsible terminal pane
        BuildTerminalPane();
        Grid.SetRow(_terminalPane, 3);
        area.Children.Add(_terminalPane);

        return area;
    }

    private void BuildTerminalPane()
    {
        var grid = new Grid { Padding = new Thickness(12, 6, 12, 8), RowSpacing = 6 };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        header.Children.Add(new TextBlock
        {
            Text = "终端",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            CharacterSpacing = 80,
            Opacity = 0.72,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var newTermBtn = new Button { Content = "连接终端", FontSize = 11, Padding = new Thickness(8, 2, 8, 2) };
        newTermBtn.Click += (_, _) => _ = AttachSessionTerminalAsync();
        header.Children.Add(newTermBtn);
        header.Children.Add(_terminalStatus);
        AppWindow.Closing += OnTerminalWindowClosing;
        Grid.SetRow(header, 0);
        grid.Children.Add(header);

        Grid.SetRow(_terminalOutput, 1);
        grid.Children.Add(_terminalOutput);
        _terminalInput.IsEnabled = false;

        _terminalInput.PlaceholderText = "输入命令，按 Enter 执行";
        _terminalInput.FontFamily = MonoFont;
        _terminalInput.FontSize = 12;
        _terminalInput.PreviewKeyDown += OnTerminalInputKeyDown;
        Grid.SetRow(_terminalInput, 2);
        grid.Children.Add(_terminalInput);

        _terminalPane.BorderThickness = new Thickness(0, 1, 0, 0);
        _terminalPane.BorderBrush = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128));
        _terminalPane.Background = new SolidColorBrush(Color.FromArgb(30, 0, 0, 0));
        _terminalPane.Child = grid;
    }

    private void RegisterKeyboardShortcuts()
    {
        _rootGrid.KeyboardAccelerators.Add(MakeAccel(VirtualKey.N, VirtualKeyModifiers.Control, () => _ = CreateAndSelectSessionAsync()));
        _rootGrid.KeyboardAccelerators.Add(MakeAccel(VirtualKey.K, VirtualKeyModifiers.Control, () =>
        {
            if (!FocusPreferencesSearch()) _ = ShowCommandPaletteAsync();
        }));
        _rootGrid.KeyboardAccelerators.Add(MakeAccel(VirtualKey.B, VirtualKeyModifiers.Control, ToggleSidebar));
        _rootGrid.KeyboardAccelerators.Add(MakeAccel(VirtualKey.J, VirtualKeyModifiers.Control, ToggleTerminal));
        _rootGrid.KeyboardAccelerators.Add(MakeAccel(VirtualKey.Escape, VirtualKeyModifiers.None, () => _ = CancelActiveTurnAsync()));
    }

    private static KeyboardAccelerator MakeAccel(VirtualKey key, VirtualKeyModifiers mods, Action action)
    {
        var acc = new KeyboardAccelerator { Key = key, Modifiers = mods };
        acc.Invoked += (_, args) =>
        {
            args.Handled = true;
            action();
        };
        return acc;
    }

    private void ToggleTerminal()
    {
        CloseWorkspacePage();
        if (_documentVisible) CloseDocument();
        _terminalVisible = !_terminalVisible;
        _terminalRow.Height = _terminalVisible ? new GridLength(220) : new GridLength(0);
        _ = AttachSessionTerminalAsync();
    }

    private async Task InitializeHostAndConnectAsync()
    {
        try
        {
            if (_options.AttachStartupError is not null)
            {
                throw new HostAttachException(_options.AttachStartupError);
            }

            var conn = await _hostManager.StartAsync(new HostLaunchOptions
            {
                AttachUrl = _options.AttachUrl,
                AttachSecret = _options.AttachSecret,
                RepoRoot = _options.RepoRoot,
                ProfileDir = _options.ProfileDir,
                HomeDir = _options.HomeDir,
            }, _windowLifetime.Token);
            _windowLifetime.Token.ThrowIfCancellationRequested();

            RegisterHostSecret(conn.Secret);
            _rpc = new DshRpcClient(conn.BaseUri, conn.Secret);
            _mux = new RemoteMuxClient(conn.BaseUri, conn.Secret);
            _mux.Disconnected += HandleMuxDisconnected;
            _mux.WaterfallRequested += req => DispatcherQueue.TryEnqueue(() => HandleWaterfall(req));
            _mux.WaterfallCancelled += id => DispatcherQueue.TryEnqueue(() =>
            {
                RemoveQuestion(id);
                if (_approvals.Remove(id)) RefreshApproval();
            });
            _mux.ReadyReceived += _ => DispatcherQueue.TryEnqueue(ResetDeliveries);
            _api = new DshApiClient(_rpc, _mux);
            _questions = new UserQuestionClient(_api);

            var ready = await _mux.ConnectAsync(_windowLifetime.Token);
            _windowLifetime.Token.ThrowIfCancellationRequested();
            SetStartupLabel(AppStringKeys.StartupLoadingWorkspace);

            var hostMs = _hostManager.StartupMilliseconds ?? 0;
            var totalMs = Program.ProcessStopwatch.ElapsedMilliseconds;
            var proc = Process.GetCurrentProcess();
            var wsMiB = proc.WorkingSet64 / (1024.0 * 1024.0);
            var privMiB = proc.PrivateMemorySize64 / (1024.0 * 1024.0);

            SetLocalizedStatus(connected: true, AppStringKeys.StatusConnected, $"UI {_windowReadyMs}ms · Host {hostMs}ms · {wsMiB:F1} MiB");

            // Load initial workspaces, model catalog, and sessions in parallel
            var catalogTask = SafeLoadCatalogAsync();
            var sessionsTask = SafeLoadSessionsAsync();
            _ = WatchSessionTitlesAsync(_api, _windowLifetime.Token);
            var wsStreamTask = StartWorkspaceFollowAsync();
            await Task.WhenAll(catalogTask, sessionsTask, wsStreamTask, LoadAppearanceAsync());
            _windowLifetime.Token.ThrowIfCancellationRequested();

            if (_workspaces.Count == 0)
            {
                try
                {
                    var defWs = await _api.InitializeDefaultWorkspaceAsync(_windowLifetime.Token);
                    if (defWs is not null) UpdateWorkspace(defWs);
                }
                catch (Exception) when (!_windowLifetime.IsCancellationRequested)
                {
                    LocalizedShellNotice(AppStringKeys.StartupDefaultWorkspaceFailed);
                }
            }

            if (_workspaces.Count > 0 && _workspaceCombo.SelectedIndex < 0)
            {
                _workspaceCombo.SelectedIndex = 0;
            }

            _ready = true;
            UpdateRecoveryBanner(_recovery.OnConnected());
            var workspaceReadyMs = Program.ProcessStopwatch.ElapsedMilliseconds;
            _startupProgress.IsActive = false;
            _startupBanner.Visibility = Visibility.Collapsed;
            _sessionHeading.Visibility = Visibility.Visible;
            _sendButton.IsEnabled = true;
            if (_options.AttachWarning is not null)
            {
                ShellNotice(_options.AttachWarning);
            }
            if (!_options.SmokeExit)
            {
                _ = RefreshScheduleSummaryAsync();
                _ = FlushPendingDeepLinkAsync();
            }
            _ = MaybeShowOnboardingAsync();
            _themeButton.IsEnabled = true;
            if (_options.SmokeExit)
            {
                var loadedModules = proc.Modules.Cast<ProcessModule>()
                    .Select(m => m.ModuleName)
                    .ToList();
                var hasWebView2Module = loadedModules.Any(m =>
                    m.Contains("WebView2", StringComparison.OrdinalIgnoreCase)
                    || m.Contains("msedge", StringComparison.OrdinalIgnoreCase));
                var report = new
                {
                    ok = true,
                    windowReadyMs = _windowReadyMs,
                    hostReadyMs = hostMs,
                    totalConnectedMs = totalMs,
                    workspaceReadyMs,
                    appWorkingSetMiB = Math.Round(wsMiB, 2),
                    appPrivateCommitMiB = Math.Round(privMiB, 2),
                    appLoadedWebView2Dll = hasWebView2Module,
                    clientId = ready.ClientId,
                    hostHome = ready.HostHome,
                    workspaceCount = _workspaces.Count,
                    sessionCount = _sessions.Count,
                    modelCount = _models.Count,
                };
                if (!string.IsNullOrWhiteSpace(_options.SmokeReportPath))
                {
                    var dir = Path.GetDirectoryName(_options.SmokeReportPath);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    await File.WriteAllTextAsync(_options.SmokeReportPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
                }
                NativeApp.ExitCode = 0;
                await TeardownAsync();
                Close();
            }
        }
        catch (Exception) when (_windowLifetime.IsCancellationRequested)
        {
            // The window closed during startup.
            return;
        }
        catch (Exception ex)
        {
            if (_reconnectingHost) throw;
            _startupProgress.IsActive = false;
            _startupProgress.Visibility = Visibility.Collapsed;
            SetStartupLabel(AppStringKeys.StartupConnectionFailed);
            _themeButton.IsEnabled = true;
            SetLocalizedStatus(connected: false, AppStringKeys.StatusConnectionFailed, "");
            if (ex is HostAttachException) ShellNotice(ex.Message);
            else LocalizedShellNotice(AppStringKeys.StartupConnectionFailedNotice);
            if (ex is not HostAttachException)
            {
                HandleHostStartupFailure(ex);
            }
            if (_options.SmokeExit)
            {
                if (!string.IsNullOrWhiteSpace(_options.SmokeReportPath))
                {
                    await File.WriteAllTextAsync(_options.SmokeReportPath, JsonSerializer.Serialize(new { ok = false, error = ex.ToString() }));
                }
                NativeApp.ExitCode = 1;
                await TeardownAsync();
                Close();
            }
        }
    }

    private async Task SafeLoadCatalogAsync()
    {
        if (_api is null) return;
        try
        {
            var cat = await _api.GetModelCatalogAsync();
            _loadingModels = true;
            _models.Clear();
            foreach (var m in cat.Models) _models.Add(m);
            var defIdx = -1;
            for (var i = 0; i < _models.Count; i++)
            {
                if (_models[i].ProviderId == cat.DefaultProvider && _models[i].ModelId == cat.DefaultModel)
                {
                    defIdx = i;
                    break;
                }
            }
            if (defIdx >= 0) _modelCombo.SelectedIndex = defIdx;
            else if (_models.Count > 0) _modelCombo.SelectedIndex = 0;
        }
        catch (Exception)
        {
            LocalizedShellNotice(AppStringKeys.StartupModelCatalogFailed);
        }
        finally { _loadingModels = false; }
    }

    private List<SessionSummaryItem> _allSessions = [];
    private int _sessionListRequest;

    private async Task SafeLoadSessionsAsync()
    {
        if (_api is not { } api) return;
        try
        {
            var request = ++_sessionListRequest;
            var items = await api.ListSessionsAsync(_windowLifetime.Token);
            if (request != _sessionListRequest || _windowLifetime.IsCancellationRequested) return;
            if (!ReferenceEquals(api, _api)) return;
            _allSessions = items.OrderByDescending(s => s.UpdatedAt).ToList();
            _sessionListApi = api;
            RefreshFilteredSessionList();
            UpdateConversationLayout();
        }
        catch (Exception)
        {
            LocalizedShellNotice(AppStringKeys.StartupHistoryFailed);
        }
    }

    private void RefreshFilteredSessionList()
    {
        var filter = _sessionSearchBox.Text.Trim();
        _sessions.Clear();
        foreach (var s in _allSessions)
        {
            if (string.IsNullOrEmpty(filter)
                || SessionLabel(s).Contains(filter, StringComparison.OrdinalIgnoreCase)
                || s.Title.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || s.SessionId.Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                _sessions.Add(s);
            }
        }
        _sessionListView.SelectedItem = _sessions.FirstOrDefault(s => s.SessionId == _activeSessionId);
    }

    private async Task StartWorkspaceFollowAsync()
    {
        if (_api is null) return;
        try
        {
            var stream = await _api.FollowWorkspacesAsync();
            _workspaceStream = stream;
            var baselineTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = Task.Run(async () =>
            {
                try
                {
                    await foreach (var item in stream.Reader.ReadAllAsync())
                    {
                        var frame = item.Value;
                        var type = frame.TryGetProperty("type", out var tp) ? tp.GetString() : null;
                        if (type is "baseline" or "replace" && frame.TryGetProperty("value", out var val) && val.TryGetProperty("items", out var arr))
                        {
                            var parsed = arr.EnumerateArray().Select(DshApiClient.ParseWorkspace).ToList();
                            DispatcherQueue.TryEnqueue(() =>
                            {
                                var selected = _activeWorkspace?.WorkspaceId;
                                _workspaces.Clear();
                                foreach (var ws in parsed.DistinctBy(w => w.WorkspaceId)) _workspaces.Add(ws);
                                _workspaceCombo.SelectedItem = _workspaces.FirstOrDefault(w => w.WorkspaceId == selected);
                                if (_workspaces.Count > 0 && _workspaceCombo.SelectedIndex < 0)
                                    _workspaceCombo.SelectedIndex = 0;
                                baselineTcs.TrySetResult();
                            });
                        }
                        else if (type == "upsert" && frame.TryGetProperty("workspace", out var wsEl))
                        {
                            var ws = DshApiClient.ParseWorkspace(wsEl);
                            DispatcherQueue.TryEnqueue(() =>
                            {
                                UpdateWorkspace(ws);
                            });
                        }
                    }
                }
                catch { baselineTcs.TrySetResult(); }
            });
            await Task.WhenAny(baselineTcs.Task, Task.Delay(1500));
        }
        catch { }
    }

    private async Task<string?> CreateAndSelectSessionAsync(bool transferDraft = false)
    {
        if (!_ready || _api == null) { LocalizedShellNotice(AppStringKeys.ServiceNotConnected); return null; }
        if (_creating) return null;
        int generation = _conversationGeneration;
        _creating = true;
        try
        {
            var id = await _api.CreateSessionAsync(_activeWorkspace?.WorkspaceId, ct: _windowLifetime.Token);
            if (generation == _conversationGeneration)
                await SelectSessionAsync(id, transferDraft: transferDraft);
            await SafeLoadSessionsAsync();
            return id;
        }
        catch (OperationCanceledException) when (_windowLifetime.IsCancellationRequested) { return null; }
        catch (Exception)
        {
            ShellNotice("无法创建任务，请检查本机服务连接");
            return null;
        }
        finally { _creating = false; }
    }

    private Task SelectSessionAsync(string sessionId, bool record = true, bool transferDraft = false)
    {
        if (_api == null) return Task.CompletedTask;
        CloseWorkspacePage();
        if (_narrow) _workspaceView.IsPaneOpen = false;
        if (_activeSessionId == sessionId && !_followTask.IsCompleted) return Task.CompletedTask;
        if (_activeSessionId == sessionId && _pendingReconnectSessionId == sessionId && !transferDraft)
        {
            // Reopening the same conversation during recovery must not reset its composer.
            if (!_reconnectingHost && _ready &&
                _allSessions.Any(s => string.Equals(s.SessionId, sessionId, StringComparison.Ordinal)))
            {
                RestoreSessionSubscription(sessionId);
                _pendingReconnectSessionId = null;
            }
            return Task.CompletedTask;
        }
        if (record && _activeSessionId != sessionId)
        {
            _previousSessions.Push(_activeSessionId);
            _nextSessions.Clear();
        }
        SwitchConversation(sessionId, transferDraft);
        _followLifetime = CancellationTokenSource.CreateLinkedTokenSource(_windowLifetime.Token);
        _followApi = _api;
        _ = KeepActiveSessionAsync(_api, sessionId, _followLifetime.Token);
        _followTask = FollowAsync(_api, sessionId, _followLifetime);
        return Task.CompletedTask;
    }

    private void SetRunning(bool running)
    {
        bool finished = _isStreaming && !running;
        _isStreaming = running;
        if (_preferenceSurface is ManagementPage management) management.UpdateSteps(_activeSessionId, running, _messages);
        _sendButton.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        _stopButton.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        if (finished && !_windowLifetime.IsCancellationRequested) _ = SafeLoadSessionsAsync();
    }

    private async Task FollowAsync(DshApiClient api, string sessionId, CancellationTokenSource lifetime)
    {
        var ct = lifetime.Token;
        var transcript = new SessionTranscript(_messages);
        var failures = 0;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                using var observation = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var updates = Task.CompletedTask;
                try
                {
                    if (!api.Mux.IsConnected)
                    {
                        await api.Mux.ConnectAsync(_windowLifetime.Token);
                        ct.ThrowIfCancellationRequested();
                        await StartWorkspaceFollowAsync();
                    }
                    ct.ThrowIfCancellationRequested();
                    await using var follow = await api.FollowSessionAsync(sessionId, ct);
                    updates = ObserveQuestionsAsync(sessionId, observation.Token);
                    while (await follow.Reader.WaitToReadAsync(ct))
                    {
                        await Task.Delay(33, ct);
                        ct.ThrowIfCancellationRequested();
                        var previousTitle = transcript.TitleSequence;
                        var wasRunning = _isStreaming;
                        for (var i = 0; i < 1024 && follow.Reader.TryRead(out var item); i++)
                        {
                            if (UserQuestionClient.ReadProjection(item.Value, sessionId) is { } projection)
                                ApplyQuestions(sessionId, projection);
                            transcript.Apply(item.Value);
                        }
                        SetRunning(transcript.Running);
                        if (previousTitle != transcript.TitleSequence && !(wasRunning && !transcript.Running))
                            _ = SafeLoadSessionsAsync();
                        RedrawTranscript();
                        if (failures > 0) SetLocalizedStatus(true, AppStringKeys.StatusConnected, "");
                        failures = 0;
                    }
                }
                catch (Exception error) when (!ct.IsCancellationRequested &&
                    error is InvalidDataException or System.Net.WebSockets.WebSocketException
                        or RemoteError { Code: "gateway/carrier-lost" })
                {
                    SetLocalizedStatus(false, AppStringKeys.StatusReconnecting, "");
                }
                finally
                {
                    observation.Cancel();
                    await updates;
                }
                if (++failures > 5) throw new IOException("Session follow unavailable.");
                await Task.Delay(250 * failures, ct);
            }
        }
        catch (Exception) when (ct.IsCancellationRequested) { }
        catch (Exception)
        {
            SetRunning(false);
            AppendSystemNote("任务更新已停止，请重新打开此任务");
        }
        finally
        {
            if (_followLifetime == lifetime) _followLifetime = null;
            lifetime.Dispose();
        }
    }

    private async Task CancelActiveTurnAsync()
    {
        if (_api is null || _activeSessionId is null || !_isStreaming) return;
        try
        {
            await _api.CancelSessionAsync(_activeSessionId);
        }
        catch (Exception)
        {
            SetStatus(false, "无法确认停止结果，请重试", "");
        }
    }

    private async Task AttachSessionTerminalAsync(string? shellPath = null)
    {
        if (_closingTerminals) return;
        int generation = ++_terminalGeneration;
        var previous = _terminal;
        _terminal = null;
        _terminalOutput.Bind(null);
        _terminalInput.IsEnabled = false;
        _terminalInput.Text = "";
        _terminalStatus.Text = _activeSessionId == null ? "请选择任务" : "正在连接…";
        if (previous != null)
        {
            previous.Changed -= OnTerminalChanged;
            _terminalDetach = previous.DisposeAsync().AsTask();
        }
        await _terminalDetach;
        if (generation != _terminalGeneration || !_terminalVisible || _activeSessionId is not { } session ||
            _mux == null || _rpc == null || _closingTerminals) return;
        if (!_terminalIds.TryGetValue(session, out var id))
            _terminalIds[session] = id = $"native-{Guid.NewGuid():N}";
        else shellPath = null;
        _terminal = new TerminalAttachment(_mux, _rpc, session, id, shellPath);
        _terminalOutput.Bind(_terminal);
        _terminal.Changed += OnTerminalChanged;
        _ = _terminal.RunAsync(_terminalOutput.ActualWidth > 0 ? _terminalOutput.Columns : 80,
            _terminalOutput.ActualHeight > 0 ? _terminalOutput.Rows : 24);
    }

    private void OnTerminalChanged()
    {
        if (_terminal == null) return;
        _terminalStatus.Text = _terminal.Status;
        _terminalInput.IsEnabled = _terminal.Writable;
        _terminalOutput.Refresh();
    }

    private void OnTerminalInputKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter) return;
        e.Handled = true;
        if (_terminalOutput.Write(_terminalInput.Text + "\r")) _terminalInput.Text = "";
    }

    private async void OnTerminalWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (args.Cancel || _terminalIds.Count == 0) return;
        args.Cancel = true;
        if (_closingTerminals || _confirmingTerminalExit) return;
        _confirmingTerminalExit = true;
        try
        {
            if (!await ConfirmDocumentExitAsync()) return;
        }
        finally { _confirmingTerminalExit = false; }
        await ReleaseTerminalsAsync();
        DispatcherQueue.TryEnqueue(Close);
    }

    private async Task ReleaseTerminalsAsync()
    {
        _closingTerminals = true;
        if (_terminal != null)
        {
            _terminal.Changed -= OnTerminalChanged;
            await _terminal.DisposeAsync();
            _terminal = null;
        }
        await _terminalDetach;
        foreach (var (session, id) in _terminalIds)
        {
            try { await TerminalAttachment.CloseAsync(_rpc!, session, id); }
            catch (Exception error)
            {
                Debug.WriteLine($"Terminal close failed ({error.GetType().Name}).");
            }
        }
        _terminalIds.Clear();
    }

    private void OnPromptKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            var ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);
            if (ctrl)
            {
                e.Handled = true;
                _ = SendPromptAsync();
            }
        }
    }

    private void OnWorkspaceChanged(object sender, SelectionChangedEventArgs e)
    {
        _activeWorkspace = _workspaceCombo.SelectedItem as WorkspaceItem;
        LabelShellControl(_workspaceCombo, _activeWorkspace?.Path ?? "工作文件夹");
    }

    private void OnModelSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_modelCombo.SelectedItem is not ModelOption model) return;
        bool wasLoading = _loadingModels;
        _loadingModels = true;
        _effortCombo.ItemsSource = model.Efforts;
        if (model.Efforts.Count > 0)
        {
            var idx = 0;
            for (var i = 0; i < model.Efforts.Count; i++)
                if (model.Efforts[i].Id == model.DefaultEffort) { idx = i; break; }
            _effortCombo.SelectedIndex = idx;
        }
        _loadingModels = wasLoading;
        ApplyModelSelection();
    }

    private void OnEffortSelectionChanged(object sender, SelectionChangedEventArgs e) => ApplyModelSelection();

    private async void ApplyModelSelection()
    {
        if (_loadingModels) return;
        _explicitModel = true;
        try { await SaveModelAsync(); }
        catch (Exception) { ShellNotice("模型切换失败，请重新选择"); }
    }

    private Task SaveModelAsync()
    {
        if (_api == null || _activeSessionId == null || _modelCombo.SelectedItem is not ModelOption model)
            return Task.CompletedTask;
        var effort = (_effortCombo.SelectedItem as ModelEffortOption)?.Id;
        return _api.SelectModelAsync(_activeSessionId, model.ProviderId, model.ModelId, effort, _windowLifetime.Token);
    }

    internal Uri? CurrentHostBaseUri => _hostManager.Connection?.BaseUri;

    private void HandleWaterfall(RemoteWaterfallRequest req)
    {
        if (req.IsQuestion)
        {
            ShowQuestion(req);
            return;
        }
        if (req.EventName != "approval/request")
        {
            Trace.TraceWarning("Unknown waterfall request: {0}", req.EventName);
            return;
        }
        _approvals[req.EventId] = req;
        RefreshApproval();
    }

    private void RefreshApproval()
    {
        _pendingSummary.Text = _approvals.Count == 0 ? "暂无待确认操作" : $"{_approvals.Count} 项操作待确认";
        var current = _approvals.Values.FirstOrDefault();
        _pendingApprovalEventId = current?.EventId;
        if (_preferenceSurface is ManagementPage management) management.UpdateDecision();
        _approvalBar.Visibility = current == null ? Visibility.Collapsed : Visibility.Visible;
        if (current == null) return;
        var owner = _allSessions.FirstOrDefault(s => s.SessionId == current.AgentId);
        var title = owner == null ? current.AgentId : SessionLabel(owner);
        _allow.Content = AppStrings.Current[AppStringKeys.NativeAllowOnce];
        _approvalText.Text = AppStrings.Current.Format(AppStringKeys.NativeConfirm, title, current.Request.GetRawText());
    }

    internal IEnumerable<RemoteWaterfallRequest> PendingOperations => _approvals.Values;

    internal void RefreshSteps(ManagementPage page) => page.UpdateSteps(_activeSessionId, _isStreaming, _messages);

    internal async Task RespondApprovalAsync(string decision, string? requestedId = null)
    {
        if (_replying || _api == null || _mux?.ReadyInfo == null || _pendingApprovalEventId == null) return;
        var eventId = requestedId ?? _pendingApprovalEventId;
        if (!_approvals.ContainsKey(eventId)) return;
        _replying = true;
        _approvalBar.IsHitTestVisible = false;
        try
        {
            await _api.ReplyWaterfallAsync(_mux.ReadyInfo.ClientId, eventId, new { kind = "result", value = decision });
            _approvals.Remove(eventId);
            RefreshApproval();
        }
        catch (Exception) { ShellNotice("未能确认授权回复，请检查连接和任务状态"); }
        finally
        {
            _replying = false;
            _approvalBar.IsHitTestVisible = true;
        }
    }

    private async Task LoadAppearanceAsync()
    {
        if (_rpc is null) return;
        try { ApplyAppearance(await new HostSettings(_rpc).AppearanceAsync(_windowLifetime.Token)); }
        catch (OperationCanceledException) when (_windowLifetime.IsCancellationRequested) { }
        catch (Exception) { LocalizedShellNotice(AppStringKeys.StartupAppearanceFailed); }
    }

    private void ApplyAppearance(Appearance appearance)
    {
        _rootGrid.RequestedTheme = appearance.Preference switch
        {
            "dark" => ElementTheme.Dark,
            "light" => ElementTheme.Light,
            _ => ElementTheme.Default,
        };
        if (_conversationSize == appearance.FontSize) return;
        _conversationSize = appearance.FontSize;
        _rendered.Clear();
        RedrawTranscript();
    }

    private Task ShowSettingsAsync(bool account = false)
    {
        _pageSelection = account ? "账号" : "设置";
        return OpenPreferencesAsync(account);
    }

    private async Task ShowCommandPaletteAsync()
    {
        var input = new TextBox { PlaceholderText = "任务名称、新任务、设置、登录、终端或侧边栏" };
        var dialog = new ContentDialog
        {
            Title = "命令面板",
            Content = input,
            PrimaryButtonText = "运行",
            CloseButtonText = "取消",
            XamlRoot = _rootGrid.XamlRoot,
        };
        var res = await dialog.ShowAsync();
        if (res != ContentDialogResult.Primary) return;
        var cmd = input.Text.Trim().ToLowerInvariant();
        if (cmd is "登录" or "login" or "account") await ShowSettingsAsync(account: true);
        else if (cmd is "设置" or "settings") await ShowSettingsAsync();
        else if (cmd is "新任务" or "new" or "new session") await CreateAndSelectSessionAsync();
        else if (cmd is "终端" or "terminal" or "term") ToggleTerminal();
        else if (cmd is "侧边栏" or "sidebar") ToggleSidebar();
        else
        {
            var match = _allSessions.FirstOrDefault(s => SessionLabel(s).Contains(cmd, StringComparison.OrdinalIgnoreCase));
            if (match is not null) await SelectSessionAsync(match.SessionId);
        }
    }

    private void SetLocalizedStatus(bool connected, string key, string metrics)
    {
        SetStatus(connected, T(key), metrics);
        _statusKey = key;
        if (!connected) _noticeKey = key;
    }

    private void SetStatus(bool connected, string text, string metrics)
    {
        _statusKey = null;
        _statusDot.Foreground = connected
            ? new SolidColorBrush(Color.FromArgb(255, 34, 197, 94))
            : new SolidColorBrush(Color.FromArgb(255, 239, 68, 68));
        if (!connected) ShellNotice(text);
        _statusText.Text = text;
        _metricsText.Text = metrics;
    }

    private async Task TeardownAsync()
    {
        if (_windowLifetime.IsCancellationRequested) return;
        TeardownSystemIntegration();
        DisposeMultimodal();
        ResetInteractiveSurfaces();
        if (_documentVisible) CloseDocument();
        _windowLifetime.Cancel();
        await _followTask;
        if (_workspaceStream is not null) await _workspaceStream.DisposeAsync();
        await ReleaseTerminalsAsync();
        if (_mux is not null) await _mux.DisposeAsync();
        _rpc?.Dispose();
        await _hostManager.DisposeAsync();
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _ = TeardownAsync();
    }
}
