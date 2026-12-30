using System.Diagnostics;
using System.Text.Json;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Misi.Native.Core.Host;
using Misi.Native.Core.Kernel;
using Misi.Native.Core.Protocol;

namespace Misi.Native.App;

public sealed partial class MainWindow
{
    private bool _nativeChatMode => _options.NativeChat && !_hostPromoted;
    private bool _hostPromoted;
    private readonly LazyHostPromoter? _nativeHostPromoter;
    private bool _hostStartRequested;
    private HostLaunchOptions NativeLaunch => new()
    {
        HomeDir = _options.HomeDir, RepoRoot = _options.RepoRoot, ProfileDir = _options.ProfileDir,
    };
    private DshKernelClient? _nativeKernel;
    private string _nativeCwd = "";
    private string? _nativeKey;
    private Dictionary<string, LocalSession> _nativeSessions = [];
    private DshKernelChatTurn? _nativeTurn;
    private Task _nativeWorker = Task.CompletedTask;
    private int _nativeSelection;

    private async Task InitializeNativeChatModeAsync()
    {
        await Task.Yield();
        try
        {
            _nativeCwd = Path.GetFullPath(_options.NativeCwd ?? Environment.CurrentDirectory);
            if (_nativeCwd.StartsWith(@"\\") || !Directory.Exists(_nativeCwd))
                throw new InvalidDataException();
            if (!DshKernelClient.TryCreate(out var kernel) || !kernel.SupportsNativeChat)
                throw new NotSupportedException();
            _nativeKernel = kernel;
            if (_options.NativeApiKeyStdin)
            {
                if (!Console.IsInputRedirected) throw new InvalidDataException();
                _nativeKey = (await Task.Run(Console.ReadLine).WaitAsync(TimeSpan.FromSeconds(10), _windowLifetime.Token))?.Trim();
                if (string.IsNullOrWhiteSpace(_nativeKey)) throw new InvalidDataException();
                Program.RegisterCrashReportSecret(_nativeKey);
            }
            await RefreshNativeSessionsAsync(kernel);
            _windowLifetime.Token.ThrowIfCancellationRequested();
            _workspaces.Add(new WorkspaceItem("local", _nativeCwd, _nativeCwd, []));
            _workspaceCombo.SelectedIndex = 0;
            _modelCombo.PlaceholderText = NativeChatSessionConfig.ResolveModel(_options.NativeModel);
            _modelCombo.IsEnabled = _effortCombo.IsEnabled = false;
            _attachButton.IsEnabled = true;
            _startupProgress.IsActive = false;
            _startupBanner.Visibility = Visibility.Collapsed;
            _sessionHeading.Visibility = Visibility.Visible;
            _ready = _promptInput.IsEnabled = _sendButton.IsEnabled = true;
            _promptInput.IsReadOnly = false;
            UpdateConversationLayout();
            var ready = Program.ProcessStopwatch.ElapsedMilliseconds;
            using var process = Process.GetCurrentProcess();
            var workingSet = Math.Round(process.WorkingSet64 / 1048576d, 2);
            SetStatus(true, "原生内核（零 Node）", $"UI {_windowReadyMs}ms · Kernel {ready}ms · WorkingSet {workingSet:F2} MiB");
            if (_options.SmokeExit)
            {
                await WriteNativeReportAsync(new
                {
                    ok = true, mode = "native-chat", nodeHostStarted = _hostStartRequested,
                    windowReadyMs = _windowReadyMs, nativeReadyMs = ready, appWorkingSetMiB = workingSet,
                    appPrivateCommitMiB = Math.Round(process.PrivateMemorySize64 / 1048576d, 2),
                    appLoadedWebView2Dll = process.Modules.Cast<ProcessModule>().Any(m =>
                        m.ModuleName.Contains("WebView2", StringComparison.OrdinalIgnoreCase) ||
                        m.ModuleName.Contains("msedge", StringComparison.OrdinalIgnoreCase)),
                    supportsNativeChat = kernel.SupportsNativeChat, sessionCount = _allSessions.Count, cwd = _nativeCwd
                });
            }
        }
        catch (OperationCanceledException) when (_windowLifetime.IsCancellationRequested) { return; }
        catch (Exception error)
        {
            if (_windowLifetime.IsCancellationRequested) return;
            NativeApp.ExitCode = 1;
            _startupProgress.IsActive = false;
            SetStatus(false, "原生对话启动失败，请检查内核、工作目录和标准输入", "");
            if (_options.SmokeExit)
            {
                try { await WriteNativeReportAsync(new { ok = false, mode = "native-chat", error = error.GetType().Name }); }
                catch (Exception) { ShellNotice("无法写入启动报告，请检查路径和权限"); }
            }
        }
        if (_options.SmokeExit)
        {
            await TeardownAsync();
            Close();
        }
    }

    private async Task<bool> EnsureDesktopHostPromotedAsync()
    {
        if (_nativeHostPromoter == null || _options.SmokeExit || _windowLifetime.IsCancellationRequested) return false;
        if (!_ready && !_nativeHostPromoter.IsPromoting)
        {
            ShellNotice("请等待原生内核就绪");
            return false;
        }
        var result = await _nativeHostPromoter.PromoteAsync(_windowLifetime.Token);
        if (_windowLifetime.IsCancellationRequested) return false;
        switch (result.Status)
        {
            case PromotionStatus.AlreadyPromoted:
            case PromotionStatus.Promoted:
                return true;
            case PromotionStatus.BlockedByActiveNativeTurn:
                ShellNotice("请先等待或停止当前原生对话后再启用完整桌面服务");
                break;
            case PromotionStatus.Failed:
                var reason = result.Error switch
                {
                    TimeoutException => "连接超时",
                    UnauthorizedAccessException => "没有访问权限",
                    FileNotFoundException => "找不到运行时或服务入口",
                    _ => result.Error?.GetType().Name ?? "连接失败",
                };
                ShellNotice($"完整桌面服务启动失败（{reason}），可继续原生对话或重试");
                break;
            case PromotionStatus.Cancelled:
                ShellNotice("已取消启动完整桌面服务，可重试");
                break;
        }
        return false;
    }

    private async Task<bool> StartDesktopHostAsync(CancellationToken lifetimeToken)
    {
        lifetimeToken.ThrowIfCancellationRequested();
        ++_nativeSelection;
        _ready = _sendButton.IsEnabled = false;
        ShellNotice("正在按需启动完整桌面服务…");
        var sessions = _allSessions;
        var metrics = _metricsText.Text;
        try
        {
            await ConnectToDesktopHostAsync(NativeLaunch, isPromotion: true);
            return true;
        }
        catch
        {
            _hostPromoted = false;
            try { await DisposeFailedPromotionAsync(); }
            finally
            {
                _mux = null;
                _rpc = null;
                _hostManager = new HostProcessManager();
                if (!lifetimeToken.IsCancellationRequested)
                {
                    _hostManager.DiagnosticReceived += RecordHostDiagnostic;
                    _allSessions = sessions;
                    RefreshFilteredSessionList();
                    _workspaces.Clear();
                    _workspaces.Add(new WorkspaceItem("local", _nativeCwd, _nativeCwd, []));
                    _workspaceCombo.SelectedIndex = 0;
                    _models.Clear();
                    _modelCombo.IsEnabled = _effortCombo.IsEnabled = _themeButton.IsEnabled = false;
                    _ready = _sendButton.IsEnabled = _attachButton.IsEnabled = true;
                    SetStatus(true, "原生内核（零 Node）", metrics);
                }
            }
            throw;
        }
    }

    private async Task DisposeFailedPromotionAsync()
    {
        _hostManager.DiagnosticReceived -= RecordHostDiagnostic;
        if (_mux != null) _mux.Disconnected -= HandleMuxDisconnected;
        _api = _sessionListApi = null;
        _questions = null;
        var stream = _workspaceStream;
        _workspaceStream = null;
        try
        {
            await DisposeSessionControlHubAsync();
            if (stream != null) await stream.DisposeAsync();
        }
        finally { await DisposeHostTransportAsync(); }
    }

    private async Task AdoptNativeSessionAsync()
    {
        _hostPromoted = true;
        _modelCombo.IsEnabled = _effortCombo.IsEnabled = _attachButton.IsEnabled = _themeButton.IsEnabled = true;
        if (_activeSessionId is { } id)
        {
            if (_nativeSessions.ContainsKey(id)) await SelectSessionAsync(id, record: false);
            else SwitchConversation(null, transferDraft: true);
        }
        _nativeKey = null;
    }

    private async Task WriteNativeReportAsync(object report)
    {
        if (string.IsNullOrWhiteSpace(_options.SmokeReportPath)) return;
        var path = Path.GetFullPath(_options.SmokeReportPath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(report));
    }

    private async Task RefreshNativeSessionsAsync(DshKernelClient kernel)
    {
        var launch = NativeLaunch;
        var token = _windowLifetime.Token;
        var scan = await Task.Run(() =>
        {
            var root = DshKernelClient.SessionsRoot(launch);
            var cache = new SessionProjectionCacheReader(DshKernelClient.ResolveHomeDir(launch));
            var sessions = new Dictionary<string, LocalSession>();
            var items = new List<SessionSummaryItem>();
            if (Directory.Exists(root))
            {
                foreach (var item in kernel.ListLocalSessions(root).Items.OrderByDescending(s => s.UpdatedAt))
                {
                    token.ThrowIfCancellationRequested();
                    if (item.Header.ParentSession != null || !sessions.TryAdd(item.Header.Id, item)) continue;
                    items.Add(item.ToSessionSummaryItem() with { Title = cache.ReadTitle(item.Header) ?? item.Header.Id });
                }
            }
            return (sessions, items);
        }, token);
        token.ThrowIfCancellationRequested();
        _nativeSessions = scan.sessions;
        _allSessions = scan.items;
        RefreshFilteredSessionList();
    }

    private string? CreateNativeSession(bool transferDraft)
    {
        if (!_ready || _sending) { ShellNotice("请等待原生内核就绪或停止当前对话"); return null; }
        ++_nativeSelection;
        var id = Guid.NewGuid().ToString("N");
        CloseWorkspacePage();
        SwitchConversation(id, transferDraft);
        RefreshFilteredSessionList();
        _promptInput.Focus(FocusState.Programmatic);
        return id;
    }

    private async Task SelectNativeSessionAsync(string id, bool record)
    {
        if (!_ready || _sending)
        {
            RefreshFilteredSessionList();
            ShellNotice(_sending ? "请先停止当前原生对话" : "请等待桌面服务启动");
            return;
        }
        if (_nativeKernel is not { } kernel || !_nativeSessions.TryGetValue(id, out var item)) return;
        var request = ++_nativeSelection;
        var generation = _conversationGeneration;
        var cache = DshKernelClient.IndexCacheDir(NativeLaunch);
        try
        {
            var preview = await Task.Run(() =>
            {
                var snapshot = kernel.ReadLocalSessionTailIndexed(item.SessionFile, cache, tailEvents: 120);
                if (snapshot.Header.Id != id || snapshot.Header.CreatedAt != item.Header.CreatedAt ||
                    snapshot.Header.ParentSession != null) throw new InvalidDataException();
                return WarmSessionPreview.BuildPreviewMessages(snapshot);
            });
            if (request != _nativeSelection || generation != _conversationGeneration || _windowLifetime.IsCancellationRequested) return;
            if (record && id != _activeSessionId)
            {
                _previousSessions.Push(_activeSessionId);
                _nextSessions.Clear();
            }
            CloseWorkspacePage();
            SwitchConversation(id);
            _messages.AddRange(preview);
            RedrawTranscript();
            RefreshFilteredSessionList();
            if (_narrow) _workspaceView.IsPaneOpen = false;
        }
        catch (Exception)
        {
            if (request != _nativeSelection || _windowLifetime.IsCancellationRequested) return;
            RefreshFilteredSessionList();
            ShellNotice("无法读取本地会话，请检查会话文件");
        }
    }

    private async Task SendNativePromptAsync()
    {
        if (!_ready || _sending || _nativeKernel is not { } kernel) return;
        if (_attachments.Count != 0) { ShellNotice("原生对话支持纯文本，请移除附件"); return; }
        var text = _promptInput.Text.Trim();
        if (text.Length == 0) return;
        var launch = NativeLaunch;
        var key = NativeChatSessionConfig.ResolveApiKey(DshKernelClient.ResolveHomeDir(launch), _nativeKey);
        if (key == null) { ShellNotice("请配置 DEEPSEEK_API_KEY 后再发送"); return; }
        Program.RegisterCrashReportSecret(key);
        var id = _activeSessionId ?? CreateNativeSession(true);
        if (id == null) return;
        ++_nativeSelection;
        _nativeSessions.TryGetValue(id, out var existing);
        var directory = existing == null
            ? NativeChatSessionConfig.SessionDirectory(DshKernelClient.SessionsRoot(launch), _nativeCwd, id)
            : Path.GetDirectoryName(existing.SessionFile)!;
        var cwd = existing == null ? _nativeCwd : existing.Header.Cwd;
        var tools = !_options.NativeNoTools && string.Equals(cwd, _nativeCwd, StringComparison.OrdinalIgnoreCase);
        if (!tools && !_options.NativeNoTools) ShellNotice("此会话的工作目录不同，本轮已停用只读工具");
        var request = new NativeChatRequest(directory, id, NativeChatSessionConfig.ResolveBaseUrl(_options.NativeBaseUrl),
            key, NativeChatSessionConfig.ResolveModel(_options.NativeModel), text, Cwd: cwd,
            EnableReadOnlyTools: tools, MaxSteps: _options.NativeMaxSteps);
        var dispatcher = DispatcherQueue;
        var queue = new NativeChatFrameCoalescer(action => dispatcher.TryEnqueue(action.Invoke), batch =>
        {
            if (_windowLifetime.IsCancellationRequested) return;
            foreach (var frame in batch)
            {
                var safe = frame.Type == "error"
                    ? frame with { Message = frame.Status is int status ? $"原生请求失败（HTTP {status}）" : "原生请求失败" }
                    : frame;
                NativeChatTranscriptBridge.Apply(_messages, safe);
            }
            RedrawTranscript();
        });
        _sending = _promptInput.IsReadOnly = true;
        _sendButton.IsEnabled = false;
        try
        {
            var turn = kernel.StartNativeChatTurn(request);
            _nativeTurn = turn;
            _nativeWorker = Task.Run(async () =>
            {
                using (turn)
                {
                    await foreach (var frame in turn.StreamAsync()) queue.Enqueue(frame);
                }
            });
            _promptInput.Text = "";
            SetRunning(true);
            try { await _nativeWorker; }
            finally { await queue.Complete(); }
        }
        catch (Exception)
        {
            if (!_windowLifetime.IsCancellationRequested)
            {
                NativeChatTranscriptBridge.Finish(_messages);
                RedrawTranscript();
                ShellNotice("原生对话失败，请检查模型、网络和会话目录");
            }
        }
        finally
        {
            _nativeTurn = null;
            if (!_windowLifetime.IsCancellationRequested)
            {
                SetRunning(false);
                try { await RefreshNativeSessionsAsync(kernel); }
                catch (Exception)
                {
                    if (!_windowLifetime.IsCancellationRequested) ShellNotice("本地会话列表刷新失败");
                }
                if (!_windowLifetime.IsCancellationRequested)
                {
                    _sending = _promptInput.IsReadOnly = false;
                    _sendButton.IsEnabled = true;
                }
            }
        }
    }

    private void CancelNativeTurn()
    {
        try { _nativeTurn?.Cancel(); }
        catch (InvalidDataException) { ShellNotice("未能确认停止结果，请重试"); }
    }

    private async void OnNativeChatClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (args.Cancel || (_nativeWorker.IsCompleted && _nativeHostPromoter?.IsPromoting != true)) return;
        args.Cancel = true;
        if (_windowLifetime.IsCancellationRequested) return;
        await TeardownAsync();
        DispatcherQueue.TryEnqueue(Close);
    }
}
