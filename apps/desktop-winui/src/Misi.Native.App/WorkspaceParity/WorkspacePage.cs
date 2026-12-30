using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.Protocol;
using Misi.Native.Core.WorkspaceParity;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Misi.Native.App;

/// <summary>Manage workspaces and sessions, and browse files in the selected session scope.</summary>
internal sealed partial class WorkspacePage : PreferenceSurface
{
    private readonly WorkspaceParityClient _client;
    private readonly WorkspaceParitySnapshot _snapshot = new();
    private readonly MainWindow _owner;
    private readonly string? _current;
    private readonly Func<string, Task> _select;
    private readonly Func<Task> _refreshHistory;
    private readonly ComboBox _filter = new() { ItemsSource = new[] { "当前任务", "包括归档", "仅归档" }, SelectedIndex = 0 };
    private IReadOnlyList<WorkspaceParitySession> _sessions = [];
    private string? _scope;
    private string _directory = "";

    public WorkspacePage(DshApiClient api, MainWindow owner, string? current, Action close,
        Func<string, Task> select, Func<Task> refreshHistory) : base(api, 206, "搜索任务标题或内容")
    {
        _client = new(api.Rpc, api.Mux);
        _owner = owner;
        _current = current;
        _select = select;
        _refreshHistory = refreshHistory;
        Sidebar.Children.Add(Nav("返回工作区", "\uE72B", close));
        Sidebar.Children.Add(Nav("所有工作区", "\uE8B7", () => _ = RefreshAsync()));
        Sidebar.Children.Add(Nav("添加文件夹", "\uE8F4", () => _ = Execute(AddFolderAsync)));
        _filter.HorizontalAlignment = HorizontalAlignment.Stretch;
        AutomationProperties.SetName(_filter, "归档筛选");
        _filter.SelectionChanged += (_, _) => Render();
        var bar = new Grid { ColumnSpacing = 10, Margin = new(24, 20, 24, 8) };
        bar.ColumnDefinitions.Add(new());
        bar.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        bar.RowDefinitions.Add(new() { Height = GridLength.Auto });
        bar.RowDefinitions.Add(new() { Height = GridLength.Auto });
        bar.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        bar.Children.Add(Search);
        Add(bar, _filter, 2);
        bar.SizeChanged += (_, e) =>
        {
            bool narrow = e.NewSize.Width < 460;
            bar.RowSpacing = narrow && _filter.Visibility == Visibility.Visible ? 8 : 0;
            Grid.SetRow(_filter, narrow ? 1 : 0);
            Grid.SetColumn(_filter, narrow ? 0 : 2);
            Grid.SetColumnSpan(_filter, narrow ? 3 : 1);
        };
        Add(bar, Action("查找", FindAsync), 1);
        Header.MaxWidth = Scroller.MaxWidth = 1100;
        Header.Children.Add(bar);
        Body.Margin = new(8, 0, 8, 0);
        Body.HorizontalAlignment = HorizontalAlignment.Stretch;
        Body.Padding = new(16, 12, 16, 32);
    }

    private Task Execute(Func<Task> operation) => RunAsync(async () =>
    {
        try { await operation(); }
        catch (Exception error) when (!Token.IsCancellationRequested)
        {
            Notice(WorkspaceParityErrors.Describe(error, "操作失败，请刷新后重试"), true);
        }
    });

    private Button Action(string label, Func<Task> operation)
    {
        var button = NativeStyles.ApplySecondary(new Button { Content = label, Padding = new(10, 5, 10, 5), CornerRadius = new(8) });
        button.Click += (_, _) => _ = Execute(operation);
        return button;
    }

    private void Option(MenuFlyout menu, string label, Func<Task> operation)
    {
        var item = new MenuFlyoutItem { Text = label };
        item.Click += (_, _) => _ = Execute(operation);
        menu.Items.Add(item);
    }

    private void Row(string title, string glyph, Func<Task> open, MenuFlyout? menu = null,
        FrameworkElement? browse = null, StackPanel? target = null)
    {
        var row = new Grid { ColumnSpacing = 8, MinHeight = 36 };
        row.ColumnDefinitions.Add(new());
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var button = Nav(title, glyph, () => _ = Execute(open));
        button.Height = double.NaN;
        button.MinHeight = 36;
        if (button.Content is StackPanel line && line.Children.Last() is TextBlock text)
            button.SizeChanged += (_, e) => text.MaxWidth = Math.Max(0, e.NewSize.Width - 50);
        row.Children.Add(button);
        if (browse != null)
        {
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            Add(row, browse, 1);
        }
        if (menu != null)
        {
            var more = NativeMotion.StyleMicroButton(
                new Button { Content = new FontIcon { Glyph = "\uE712", FontSize = 13, Foreground = Secondary }, Flyout = menu },
                Card, Stroke, Secondary);
            AutomationProperties.SetName(more, title + "的操作");
            ToolTipService.SetToolTip(more, "更多操作");
            Add(row, more, row.ColumnDefinitions.Count - 1);
        }
        if (_scope != null || browse != null)
        {
            row.Background = Card;
            row.CornerRadius = new(10);
            row.Padding = new(8, 6, 8, 6);
            row.BorderBrush = Stroke;
            row.BorderThickness = new(1);
        }
        (target ?? Body).Children.Add(row);
    }

    protected override async Task LoadAsync()
    {
        await using var follow = await _client.OpenWorkspaceFollowAsync(Token);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var frame = await follow.Reader.ReadAsync(timeout.Token);
        if (!_snapshot.ApplyFrame(frame.Value) || !_snapshot.HasBaseline) throw new InvalidDataException();
        _sessions = await _client.ListSessionsAsync(Token);
        Token.ThrowIfCancellationRequested();
        Render();
    }

    private async Task Change(Task request)
    {
        await request;
        Token.ThrowIfCancellationRequested();
        await _refreshHistory();
        await LoadAsync();
    }

    private async Task AddFolderAsync()
    {
        var picker = new FolderPicker { FileTypeFilter = { "*" } };
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(_owner));
        if (await picker.PickSingleFolderAsync() is { } folder)
            await Change(_client.CreateWorkspaceAsync(folder.Path, Token));
    }

    private async Task Rename(string title, Func<string, Task> save)
    {
        var input = new TextBox { Header = "名称", Text = title };
        var dialog = new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Content = input,
            Title = "重命名", PrimaryButtonText = "保存", CloseButtonText = "取消" };
        input.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(input.Text);
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) await Change(save(input.Text.Trim()));
    }

    private async Task Remove(string id, string title)
    {
        var dialog = new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = ActualTheme,
            Title = "移除工作区", Content = $"移除“{title}”？磁盘文件和任务记录会保留。",
            PrimaryButtonText = "移除", CloseButtonText = "取消" };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) await Change(_client.DeleteWorkspaceAsync(id, Token));
    }

    private WorkspaceArchivedFilter Filter => _filter.SelectedIndex switch
    {
        1 => WorkspaceArchivedFilter.Show,
        2 => WorkspaceArchivedFilter.Only,
        _ => WorkspaceArchivedFilter.Default,
    };

    private void Render()
    {
        _watch?.Cancel();
        _scope = null;
        _preview = null;
        _treePane = null;
        _previewPane = null;
        AutomationProperties.SetName(Search, "搜索任务标题或内容");
        Search.Text = "";
        Search.PlaceholderText = "搜索任务标题或内容";
        _filter.Visibility = Visibility.Visible;
        Body.Children.Clear();
        Body.Children.Add(Label("工作区与文件", 24, heading: true));
        Body.Children.Add(Label("点击工作区名称在系统中打开文件夹。要在此处浏览文件，请打开或新建任务，再选择任务旁的“浏览文件”。", 13, Secondary));
        var groups = WorkspaceParityTree.BuildTree(_snapshot, _sessions, Filter, _current);
        foreach (var group in groups)
        {
            if (group.WorkspaceId is { } id)
            {
                var menu = new MenuFlyout();
                Option(menu, "重命名", () => Rename(group.Title, name => _client.RenameWorkspaceAsync(id, name, Token)));
                foreach (var delta in new[] { -1, 1 })
                    if (_snapshot.WorkspaceAnchorForMove(id, delta) is { } anchor)
                        Option(menu, delta < 0 ? "上移" : "下移", () => Change(_client.InsertWorkspaceBeforeAsync(id, anchor, Token)));
                Option(menu, "移除工作区", () => Remove(id, group.Title));
                var create = Action("新建任务", async () => await _select(await _client.CreateSessionAsync(id, Token)));
                Row(group.Title, "\uE8B7", () => _client.OpenWorkspacePathAsync(group.Path!, ct: Token), menu, create);
            }
            else Body.Children.Add(Label(group.Title, 15, heading: true));
            foreach (var session in group.Sessions) SessionRow(session, group.WorkspaceId);
        }
        if (groups.Count == 0)
            Body.Children.Add(EmptyStateCard("\uE8B7", "没有符合条件的工作区或任务", "可尝试切换归档筛选或添加新文件夹。"));
    }

    private void SessionRow(WorkspaceParitySession session, string? workspaceId)
    {
        var id = session.SessionId;
        var title = WorkspaceParityTree.SessionDisplayTitle(session, _current);
        var menu = new MenuFlyout();
        var pinned = _snapshot.IsPinned(id);
        var archived = _snapshot.IsArchived(id);
        var folder = session.Cwd ?? _snapshot.FindWorkspace(workspaceId ?? "")?.Path;
        var browse = Action("浏览文件", () => Browse(id, "."));
        _folders[id] = folder;
        Option(menu, "重命名", () => Rename(title, name => _client.RenameSessionAsync(id, name, Token)));
        Option(menu, pinned ? "取消置顶" : "置顶", () => Change(pinned ? _client.UnpinSessionAsync(id, Token) : _client.PinSessionAsync(id, Token)));
        Option(menu, "创建分支", async () => await _select(await _client.ForkSessionAsync(id, Token)));
        if (workspaceId != null)
            foreach (var delta in new[] { -1, 1 })
                if (_snapshot.SessionAnchorForMove(workspaceId, id, delta) is { } anchor)
                    Option(menu, delta < 0 ? "上移" : "下移", () => Change(_client.InsertSessionBeforeAsync(workspaceId, id, anchor, Token)));
        Option(menu, archived ? "恢复" : "归档", () => Change(archived ? _client.UnarchiveSessionAsync(id, Token) : _client.ArchiveSessionAsync(id, ct: Token)));
        Row(archived ? title + " · 已归档" : title, pinned ? "\uE718" : "\uE8BD", () => _select(id), menu, browse);
    }

    private readonly Dictionary<string, string?> _folders = new();
    private CancellationTokenSource? _watch;

    private async Task WatchDirectoryAsync(string id, string path, TextBlock status)
    {
        using var watch = CancellationTokenSource.CreateLinkedTokenSource(Token);
        _watch = watch;
        try
        {
            await using var stream = await _client.OpenFileChangesAsync(id, path, watch.Token);
            await foreach (var frame in stream.Reader.ReadAllAsync(watch.Token))
            {
                if (frame.Value.GetProperty("kind").GetString() == "change")
                {
                    status.Text = "目录已变化，请刷新文件";
                    return;
                }
                status.Text = "正在监听目录变化";
            }
            status.Text = "监听已结束，请手动刷新";
        }
        catch (OperationCanceledException) when (watch.IsCancellationRequested) { }
        catch (Exception) { status.Text = "无法监听目录变化，请手动刷新"; }
        finally { if (_watch == watch) _watch = null; }
    }


    private async Task FindAsync()
    {
        var query = Search.Text.Trim();
        if (_scope is { } id)
        {
            if (query.Length == 0) { await Browse(id, _directory); return; }
            var results = await _client.SearchFilesAsync(id, new(query, [], false, true), Token);
            _watch?.Cancel();
            var rows = FilePanes(Action("返回目录", () => Browse(id, _directory)));
            foreach (var match in results.Matches) FileRow(rows, id, match.Path, match.Kind, search: true);
            if (results.Matches.Count == 0)
                rows.Children.Add(EmptyStateCard("\uE721", "未找到匹配的文件", $"工作区中没有包含“{query}”的文件。", "重置搜索", () =>
                {
                    Search.Text = "";
                    _ = Execute(() => Browse(id, _directory));
                }));
            if (results.Truncated || results.Incomplete) Notice("部分搜索结果未显示");
        }
        else
        {
            if (query.Length == 0) { Render(); return; }
            var results = await _client.SearchSessionsAsync(query, Token);
            var hits = WorkspaceParityTree.SearchSessions(_snapshot, _sessions, query, Filter, _current, results);
            Body.Children.Clear();
            Body.Children.Add(Action("返回任务", () => { Render(); return Task.CompletedTask; }));
            foreach (var hit in hits)
            {
                var session = _sessions.FirstOrDefault(s => s.SessionId == hit.SessionId);
                if (session != null) SessionRow(session, _snapshot.Items.FirstOrDefault(w => w.SessionIds.Contains(hit.SessionId))?.WorkspaceId);
            }
            if (results.HasMore || hits.Count == 20) Notice("请缩小搜索范围以查看其他匹配任务");
        }
        if (_scope == null && Body.Children.Count == 1)
            Body.Children.Add(EmptyStateCard("\uE721", "未找到匹配的任务", $"没有任务匹配“{query}”。", "重置搜索", Render));
    }
}
