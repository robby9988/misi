using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Misi.Native.Core.Experience;
using Misi.Native.Core.Protocol;
using Windows.ApplicationModel.DataTransfer;

namespace Misi.Native.App;

public sealed partial class MainWindow
{
    private readonly StackPanel _railItems = new() { Spacing = 4 };
    private readonly StackPanel _folderItems = new() { Spacing = 4 };
    private readonly Button _back = new();
    private readonly Button _forward = new();
    private readonly Stack<string?> _previousSessions = new();
    private readonly Stack<string?> _nextSessions = new();
    private readonly Dictionary<string, string> _railGlyphs = new()
    {
        ["首页"] = "\uE80F", ["定时任务"] = "\uE823", ["待我确认"] = "\uE715", ["扩展"] = "\uECA5",
        ["工具中心"] = "\uE80A", ["文档工作区"] = "\uE8A5", ["电脑协助"] = "\uE7F4", ["个人资料库"] = "\uE8E5", ["快捷便签"] = "\uE70B",
        ["模型与权限"] = "\uE72E",
        ["工作区与文件"] = "\uE8B7",
        ["插件与 MCP"] = "\uE74C", ["用量与记忆"] = "\uE9D2", ["终端与分享"] = "\uE756",
        ["任务目标"] = "\uE7C1", ["技能市场"] = "\uE8F1",
        ["代码与审查"] = "\uE943", ["文件与语音"] = "\uE720", ["任务记录"] = "\uE81C",
    };
    private List<string> _pins = ["首页", "定时任务", "待我确认", "扩展"];
    private string _pageSelection = "";
    private string? _movingPin;
    private StackPanel? _moreMenuContent;
    private Flyout? _moreMenuFlyout;

    private string LocalizedRailName(string name) =>
        _railNameKeys.TryGetValue(name, out var key) ? T(key) : name;
    private string PinPath => Path.Combine(_options.ProfileDir ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MisiNative", "profile"),
        "native-navigation.json");

    private StackPanel BuildTitleBar()
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(12, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
        };
        row.Children.Add(RememberLocalized(ShellButton("\uE8A1", T(AppStringKeys.TitleToggleSidebar), ToggleSidebar), AppStringKeys.TitleToggleSidebar));
        row.Children.Add(RememberLocalized(ShellButton("\uE72B", T(AppStringKeys.TitleBack), () => BrowseHistory(_previousSessions, _nextSessions), target: _back), AppStringKeys.TitleBack));
        row.Children.Add(RememberLocalized(ShellButton("\uE72A", T(AppStringKeys.TitleForward), () => BrowseHistory(_nextSessions, _previousSessions), target: _forward), AppStringKeys.TitleForward));
        var menu = RememberLocalized(ShellButton("\uE700", T(AppStringKeys.TitleAppMenu)), AppStringKeys.TitleAppMenu);
        var commands = new MenuFlyout();
        void Command(string key, Action run)
        {
            var entry = new MenuFlyoutItem { Text = T(key) };
            RememberLocalized(entry, key);
            entry.Click += (_, _) => run();
            commands.Items.Add(entry);
        }
        Command(AppStringKeys.MenuNewTask, () => _ = CreateAndSelectSessionAsync());
        Command(AppStringKeys.MenuCommandPalette, () => _ = ShowCommandPaletteAsync());
        Command(AppStringKeys.MenuTerminal, ToggleTerminal);
        Command(AppStringKeys.MenuRefreshHistory, () => _ = SafeLoadSessionsAsync());
        Command(AppStringKeys.MenuModels, () => NavigateRail("模型与权限"));
        Command(AppStringKeys.MenuAccountNotifications, () => _ = OpenSurfaceAsync("账户与通知"));
        Command(AppStringKeys.MenuSettings, () => _ = ShowSettingsAsync());
        commands.Items.Add(new MenuFlyoutSeparator());
        commands.Items.Add(BuildLanguageMenu());
        var onboarding = new MenuFlyoutItem { Text = T(AppStringKeys.MenuShowOnboarding) };
        RememberLocalized(onboarding, AppStringKeys.MenuShowOnboarding);
        onboarding.Click += (_, _) => _ = ShowOnboardingAsync(manual: true);
        commands.Items.Add(onboarding);
        menu.Flyout = commands;
        row.Children.Add(menu);
        foreach (Button button in row.Children)
        {
            button.Width = button.Height = 28;
            button.CornerRadius = new CornerRadius(6);
        }
        return row;
    }

    private void RefreshHistoryButtons()
    {
        _back.IsEnabled = _previousSessions.Count > 0 || _pageHost.Content != null || _documentVisible || _taskDrawer.IsPaneOpen;
        _forward.IsEnabled = _nextSessions.Count > 0;
    }

    private void BrowseHistory(Stack<string?> source, Stack<string?> target)
    {
        if (_pageHost.Content != null) { CloseWorkspacePage(); return; }
        if (_taskDrawer.IsPaneOpen) { CloseTaskDrawer(); return; }
        if (_documentVisible) { CloseDocument(); return; }
        if (!source.TryPop(out var id)) return;
        target.Push(_activeSessionId);
        if (id == null) GoHome(false);
        else _ = SelectSessionAsync(id, false);
    }

    private void GoHome() => GoHome(true);

    private void GoHome(bool record)
    {
        _pendingReconnectSessionId = null;
        CloseWorkspacePage();
        if (_documentVisible) CloseDocument();
        if (_narrow) _workspaceView.IsPaneOpen = false;
        if (_activeSessionId != null)
        {
            if (record)
            {
                _previousSessions.Push(_activeSessionId);
                _nextSessions.Clear();
            }
            SwitchConversation(null);
            _ = SafeLoadSessionsAsync();
        }
        _promptInput.Focus(FocusState.Programmatic);
    }

    private FrameworkElement BuildNavigationRail()
    {
        try
        {
            if (File.Exists(PinPath) && JsonSerializer.Deserialize(File.ReadAllText(PinPath), MisiJsonContext.Default.StringArray) is { } pins)
                _pins = pins.Where(_railGlyphs.ContainsKey).Distinct().ToList();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            LocalizedShellNotice(AppStringKeys.NavigationLoadFailed);
        }
        BuildPinnedRail();
        var bottom = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
        RememberLocalized(ShellButton("\uE706", T(AppStringKeys.NavTheme), () => _ = ToggleThemeAsync(), target: _themeButton), AppStringKeys.NavTheme);
        _themeIcon.FontSize = 16;
        _themeButton.Content = _themeIcon;
        bottom.Children.Add(_themeButton);
        bottom.Children.Add(RememberLocalized(ShellButton("\uE713", T(AppStringKeys.NavSettings), () => _ = ShowSettingsAsync()), AppStringKeys.NavSettings));
        var account = RememberLocalized(ShellButton("\uE77B", T(AppStringKeys.NavAccount), () => _ = ShowSettingsAsync(true)), AppStringKeys.NavAccount);
        account.Background = _washBrush;
        account.CornerRadius = new CornerRadius(16);
        bottom.Children.Add(account);
        var rail = new Grid { Margin = new Thickness(8, 8, 8, 8), RowSpacing = 12 };
        rail.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rail.RowDefinitions.Add(new RowDefinition());
        rail.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rail.Children.Add(_railItems);
        Grid.SetRow(bottom, 2);
        rail.Children.Add(bottom);
        return new ScrollViewer
        {
            Content = rail, VerticalContentAlignment = VerticalAlignment.Stretch,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
        };
    }

    private void BuildPinnedRail()
    {
        _railItems.Children.Clear();
        foreach (var name in _pins)
        {
            var item = ShellButton(_railGlyphs[name], name, () => NavigateRail(name));
            item.Tag = name;
            _railItems.Children.Add(item);
        }
        ApplyRailLanguage();
        var more = RememberLocalized(ShellButton("\uE712", T(AppStringKeys.NavMore)), AppStringKeys.NavMore);
        var content = new StackPanel { Spacing = 4 };
        var search = new TextBox { PlaceholderText = T(AppStringKeys.MoreSearch) };
        var list = new ScrollViewer { Content = content, MaxHeight = 440 };
        var menu = new Grid { Width = 242, RowSpacing = 4 };
        menu.RowDefinitions.Add(new() { Height = GridLength.Auto });
        menu.RowDefinitions.Add(new());
        menu.Children.Add(search);
        Grid.SetRow(list, 1);
        menu.Children.Add(list);
        var flyout = new Flyout
        {
            Placement = FlyoutPlacementMode.RightEdgeAlignedTop,
            Content = menu,
            FlyoutPresenterStyle = new Style(typeof(FlyoutPresenter))
            {
                Setters =
                {
                    new Setter(Control.PaddingProperty, new Thickness(8)),
                    new Setter(Control.BackgroundProperty, _railBrush),
                    new Setter(Control.CornerRadiusProperty, new CornerRadius(12)),
                    new Setter(FrameworkElement.MinWidthProperty, 196d),
                },
            },
        };
        void FilterMenu()
        {
            PopulatePinMenu(content, flyout, search.Text.Trim());
            list.ChangeView(null, 0, null);
        }
        search.TextChanged += (_, _) => FilterMenu();
        flyout.Opening += (_, _) =>
        {
            search.PlaceholderText = T(AppStringKeys.MoreSearch);
            AutomationProperties.SetName(search, search.PlaceholderText);
            search.Text = "";
            FilterMenu();
        };
        _moreMenuContent = content;
        _moreMenuFlyout = flyout;
        more.Flyout = flyout;
        _railItems.Children.Add(more);
        UpdateRailSelection();
    }

    private void UpdateRailSelection()
    {
        var active = _pageHost.Content != null ? _pageSelection : _documentVisible ? "文档工作区" : "首页";
        foreach (Button item in _railItems.Children)
        {
            if (item.Tag is not string name)
            {
                NativeStyles.ApplyMicroButton(item);
                item.Width = item.Height = 36;
                continue;
            }
            if (name == active) NativeStyles.ApplyRailSelected(item);
            else NativeStyles.ApplyGhost(item);
            item.Foreground = ShellTone(_railGlyphs[name]);
            item.Width = item.Height = 36;
            item.Padding = new Thickness(0);
            item.CornerRadius = new CornerRadius(10);
        }
        RefreshHistoryButtons();
    }

    private void PopulatePinMenu(StackPanel panel, Flyout flyout, string query = "")
    {
        panel.Children.Clear();
        void Save(List<string> next)
        {
            string temp = PinPath + "." + Guid.NewGuid().ToString("N");
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(PinPath)!);
                File.WriteAllText(temp, JsonSerializer.Serialize(next, MisiJsonContext.Default.ListString));
                File.Move(temp, PinPath, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                LocalizedShellNotice(AppStringKeys.NavigationSaveFailed);
                return;
            }
            _pins = next;
            flyout.Hide();
            BuildPinnedRail();
        }
        if (query.Length == 0) panel.Children.Add(ShellCaption(T(AppStringKeys.MoreDragHint)));
        else
        {
            foreach (var tab in ManagementPage.Destinations)
            {
                if (_railGlyphs.ContainsKey(tab.Title) || !tab.Title.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                var direct = ShellButton(tab.Glyph, tab.Title, () =>
                {
                    flyout.Hide();
                    _ = OpenSurfaceAsync(tab.Group, requestedTab: tab.Title);
                }, true);
                direct.HorizontalAlignment = HorizontalAlignment.Stretch;
                direct.HorizontalContentAlignment = HorizontalAlignment.Left;
                panel.Children.Add(direct);
            }
        }
        foreach (bool pinned in new[] { true, false })
        {
            var names = pinned ? _pins.AsEnumerable() : _railGlyphs.Keys.Except(_pins);
            var matches = names.Where(name => (pinned || query.Length > 0 || name == "工具中心" || !ToolCenter.Handles(name))
                && LocalizedRailName(name).Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length == 0) continue;
            var heading = ShellCaption(T(pinned ? AppStringKeys.MorePinned : AppStringKeys.MoreAvailable));
            heading.Foreground = pinned ? _primaryActionBrush : _mutedBrush;
            heading.FontWeight = Microsoft.UI.Text.FontWeights.Medium;
            panel.Children.Add(heading);
            var groupList = new StackPanel { Spacing = 4 };
            foreach (var name in matches)
            {
                var row = new Grid { Height = 30, CanDrag = pinned, AllowDrop = pinned };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
                if (pinned)
                {
                    row.Children.Add(new FontIcon { Glyph = "\uE700", Foreground = _mutedBrush, FontSize = 10 });
                    row.DragStarting += (_, args) =>
                    {
                        _movingPin = name;
                        args.Data.SetText(name);
                        args.Data.RequestedOperation = DataPackageOperation.Move;
                    };
                    row.DropCompleted += (_, _) => _movingPin = null;
                    row.DragOver += (_, args) =>
                    {
                        if (_movingPin != null) args.AcceptedOperation = DataPackageOperation.Move;
                    };
                    row.Drop += (_, args) =>
                    {
                        if (_movingPin is not { } from || from == name) return;
                        var next = new List<string>(_pins);
                        next.Remove(from);
                        next.Insert(_pins.IndexOf(name), from);
                        _movingPin = null;
                        args.Handled = true;
                        Save(next);
                    };
                }
                var displayName = LocalizedRailName(name);
                var open = ShellButton(_railGlyphs[name], displayName, () => { flyout.Hide(); NavigateRail(name); }, true);
                open.HorizontalAlignment = HorizontalAlignment.Stretch;
                open.HorizontalContentAlignment = HorizontalAlignment.Left;
                open.Height = 28;
                open.Foreground = _inkBrush;
                Grid.SetColumn(open, 1);
                row.Children.Add(open);
                var pin = ShellButton(pinned ? "\uE77A" : "\uE718", _strings.Format(pinned ? AppStringKeys.MoreUnpin : AppStringKeys.MorePin, displayName),
                    () => Save(pinned ? _pins.Except([name]).ToList() : [.. _pins, name]));
                pin.Width = 28;
                pin.Height = 28;
                pin.Foreground = pinned ? _primaryActionBrush : _mutedBrush;
                Grid.SetColumn(pin, 2);
                row.Children.Add(pin);
                groupList.Children.Add(row);
            }
            panel.Children.Add(new Border
            {
                Background = _trayBrush,
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(4),
                Child = groupList,
            });
        }
        if (panel.Children.Count == 0) panel.Children.Add(ShellCaption(T(AppStringKeys.MoreEmpty)));
    }

    internal void StartNewSessionFromManagement()
    {
        CloseWorkspacePage();
        _ = CreateAndSelectSessionAsync();
    }

    internal void OpenAutomationFromManagement() => _ = OpenAutomationParityAsync();
    internal void OpenExtensionsFromManagement() => _ = OpenExtensionsAsync();
    internal void OpenPreferencesFromManagement(bool account = false) => _ = ShowSettingsAsync(account);

    private void NavigateRail(string name)
    {
        switch (name)
        {
            case "首页": GoHome(); break;
            case "定时任务": _ = OpenAutomationParityAsync(); break;
            case "待我确认":
                CloseTaskDrawer();
                CloseWorkspacePage();
                if (_documentVisible) CloseDocument();
                if (_pendingApprovalEventId == null) LocalizedShellNotice(AppStringKeys.NavigationNoPending);
                else _approvalBar.StartBringIntoView();
                break;
            case "扩展": _ = OpenExtensionsAsync(); break;
            case "工具中心" or "任务目标" or "技能市场" or "模型与权限":
            case "代码与审查" or "文件与语音" or "任务记录": _ = OpenSurfaceAsync(name); break;
            case "工作区与文件": _ = OpenSurfaceAsync(name); break;
            case "文档工作区": CloseWorkspacePage(); _ = OpenDocumentAsync(); break;
            case "电脑协助" or "插件与 MCP" or "用量与记忆" or "终端与分享": _ = OpenSurfaceAsync(name); break;
            case "个人资料库": GoHome(); _ = PickAttachmentsAsync(true); break;
            case "快捷便签": GoHome(); InsertSuggestion("请将以下内容整理为便签："); break;
        }
    }

    private TextBlock ShellCaption(string label) => new()
    {
        Text = label, FontSize = 12, Foreground = _secondaryBrush, Margin = new Thickness(6, 6, 0, 4),
    };

    private FrameworkElement BuildSidebar()
    {
        var panel = new Grid { Padding = new Thickness(8, 0, 8, 8), RowSpacing = 4 };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition());
        var actions = new StackPanel { Spacing = 4 };
        var brand = new Grid { Height = 44, Padding = new Thickness(8, 0, 0, 0) };
        brand.Children.Add(ShellBrand.Create(compact: true));
        var collapse = NativeMotion.StyleMicroButton(
            ShellButton("\uE76B", "收起侧边栏", ToggleSidebar),
            _cardBrush, _lineBrush, _secondaryBrush);
        collapse.HorizontalAlignment = HorizontalAlignment.Right;
        collapse.VerticalAlignment = VerticalAlignment.Center;
        brand.Children.Add(collapse);
        actions.Children.Add(brand);
        Button AddRow(string glyph, string label, Action action)
        {
            var button = ShellButton(glyph, label, action, true);
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            button.Foreground = _secondaryBrush;
            actions.Children.Add(button);
            return button;
        }
        var newTask = AddRow("\uE710", "新任务", () => _ = CreateAndSelectSessionAsync());
        newTask.Background = _tintBrush;
        newTask.Foreground = _inkBrush;
        newTask.Height = 38;
        newTask.Margin = new Thickness(0, 4, 0, 6);
        AddRow("\uE787", "定时任务", () => NavigateRail("定时任务"));
        AddRow("\uE8B7", "工作区与文件", () => NavigateRail("工作区与文件"));
        RememberLocalized(AddRow("\uE80A", T(AppStringKeys.ToolCenter), () => NavigateRail("工具中心")), AppStringKeys.ToolCenter);
        AddRow("\uE721", "搜索", () =>
        {
            bool opening = _sessionSearchBox.Visibility == Visibility.Collapsed;
            _sessionSearchBox.Visibility = opening ? Visibility.Visible : Visibility.Collapsed;
            if (opening) _sessionSearchBox.Focus(FocusState.Programmatic);
            else _sessionSearchBox.Text = "";
        });
        _sessionSearchBox.PlaceholderText = "搜索任务";
        _sessionSearchBox.CornerRadius = new CornerRadius(8);
        LabelShellControl(_sessionSearchBox, "搜索任务");
        _sessionSearchBox.Visibility = Visibility.Collapsed;
        _sessionSearchBox.TextChanged += (_, _) => RefreshFilteredSessionList();
        actions.Children.Add(_sessionSearchBox);
        Button Group(string title, FrameworkElement content)
        {
            var toggle = ShellButton("\uE70D", title, showText: true);
            toggle.HorizontalAlignment = HorizontalAlignment.Stretch;
            toggle.HorizontalContentAlignment = HorizontalAlignment.Left;
            var icon = (FontIcon)((StackPanel)toggle.Content).Children[0];
            icon.FontSize = 12;
            icon.Foreground = _mutedBrush;
            toggle.Click += (_, _) =>
            {
                var expanded = content.Visibility == Visibility.Collapsed;
                content.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
                icon.Glyph = expanded ? "\uE70D" : "\uE76C";
                if (expanded) NativeMotion.AnimateEnter(content, 6f);
            };
            return toggle;
        }
        var folders = new Border { BorderBrush = _outlineBrush, BorderThickness = new Thickness(1, 0, 0, 0),
            Margin = new Thickness(16, 0, 0, 0), Padding = new Thickness(4, 0, 0, 0), Child = _folderItems };
        var folderToggle = Group("常用文件夹", folders);
        folderToggle.Margin = new Thickness(0, 16, 0, 0);
        actions.Children.Add(folderToggle);
        actions.Children.Add(folders);
        var recent = Group("最近任务", _sessionListView);
        _workspaces.CollectionChanged += (_, _) =>
        {
            RefreshFolders();
            UpdateGroups();
        };
        recent.Margin = new Thickness(0, 12, 0, 0);
        actions.Children.Add(recent);
        panel.Children.Add(actions);
        _sessionListView.SelectionMode = ListViewSelectionMode.Single;
        _sessionListView.ItemsSource = _sessions;
        _sessionListView.ItemTemplate = (DataTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                <Grid Height="40" ColumnSpacing="8" Padding="8,0,0,0">
                    <Grid.ColumnDefinitions>
                        <ColumnDefinition Width="16" />
                        <ColumnDefinition Width="*" />
                        <ColumnDefinition Width="Auto" />
                    </Grid.ColumnDefinitions>
                    <TextBlock Grid.Column="1" FontSize="13" VerticalAlignment="Center" TextTrimming="CharacterEllipsis" />
                    <TextBlock Grid.Column="2" FontSize="12" VerticalAlignment="Center" />
                    <FontIcon Glyph="&#xE8BD;" FontSize="12" />
                </Grid>
            </DataTemplate>
            """);
        _sessionListView.ContainerContentChanging += (_, e) =>
        {
            if (e.InRecycleQueue || e.Item is not SessionSummaryItem item ||
                e.ItemContainer.ContentTemplateRoot is not Grid line) return;
            line.BorderBrush = _outlineBrush;
            ((FontIcon)line.Children[2]).Foreground = _blueIcon;
            var title = (TextBlock)line.Children[0];
            title.Text = SessionLabel(item);
            title.Foreground = _secondaryBrush;
            var stamp = (TextBlock)line.Children[1];
            stamp.Text = item.Running ? "运行中" : HistoryTime(item.UpdatedAt);
            stamp.Foreground = item.Running ? _greenIcon : _mutedBrush;
            Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(stamp, FontNumeralAlignment.Tabular);
            e.ItemContainer.Padding = new Thickness(12, 0, 8, 0);
            e.ItemContainer.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            LabelShellControl(e.ItemContainer, SessionLabel(item));
            e.Handled = true;
        };
        _sessionListView.IsItemClickEnabled = true;
        _sessionListView.ItemClick += (_, args) =>
        {
            if (_followTask.IsCompleted && args.ClickedItem is SessionSummaryItem session && session.SessionId == _activeSessionId)
                _ = SelectSessionAsync(session.SessionId);
        };
        _sessionListView.SelectionChanged += (_, _) =>
        {
            if (_updatingSessions) return;
            if (_sessionListView.SelectedItem is SessionSummaryItem selected && selected.SessionId != _activeSessionId)
                _ = SelectSessionAsync(selected.SessionId);
        };
        Grid.SetRow(_sessionListView, 1);
        panel.Children.Add(_sessionListView);
        void UpdateGroups()
        {
            var showFolders = panel.ActualHeight >= 520 && _workspaces.Count > 0;
            folderToggle.Visibility = showFolders ? Visibility.Visible : Visibility.Collapsed;
            folders.MaxHeight = showFolders ? double.PositiveInfinity : 0;
            recent.Visibility = _sessions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        panel.SizeChanged += (_, _) => UpdateGroups();
        _sessions.CollectionChanged += (_, _) => UpdateGroups();
        return panel;
    }

    private void UpdateWorkspace(WorkspaceItem workspace)
    {
        var previous = _workspaces.FirstOrDefault(item => item.WorkspaceId == workspace.WorkspaceId);
        bool select = _activeWorkspace == null || _activeWorkspace.WorkspaceId == workspace.WorkspaceId;
        if (previous == null) _workspaces.Add(workspace);
        else _workspaces[_workspaces.IndexOf(previous)] = workspace;
        if (select) _workspaceCombo.SelectedItem = workspace;
    }

    private void RefreshFolders()
    {
        _folderItems.Children.Clear();
        foreach (var workspace in _workspaces.Take(3))
        {
            string label = _workspaces.Count(w => w.Title == workspace.Title) > 1
                ? $"{workspace.Title} · {Path.GetFileName(Path.GetDirectoryName(workspace.Path))}"
                : workspace.Title;
            var row = ShellButton("\uE8B7", label, () =>
            {
                GoHome();
                _workspaceCombo.SelectedItem = workspace;
            }, true);
            row.HorizontalAlignment = HorizontalAlignment.Stretch;
            row.HorizontalContentAlignment = HorizontalAlignment.Left;
            if (row.Content is StackPanel stack && stack.Children[1] is TextBlock text)
            {
                text.MaxWidth = 136;
                text.TextTrimming = TextTrimming.CharacterEllipsis;
            }
            LabelShellControl(row, workspace.Path);
            _folderItems.Children.Add(row);
        }
    }

    private static string SessionLabel(SessionSummaryItem? item) =>
        item == null || string.IsNullOrWhiteSpace(item.Title) || item.Title == "New session" ? AppStrings.Current[AppStringKeys.NativeNewTask] : item.Title.Trim();

    private static string HistoryTime(long timestamp)
    {
        if (timestamp <= 0 || timestamp > 253402300799999) return "";
        var local = DateTimeOffset.FromUnixTimeMilliseconds(timestamp).LocalDateTime;
        return (DateTime.Today - local.Date).Days switch
        {
            0 => local.ToString("HH:mm"), 1 => "昨天", _ => local.ToString(local.Year == DateTime.Today.Year ? "MM/dd" : "yyyy/MM/dd"),
        };
    }
}
