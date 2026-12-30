using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.Experience;
using Misi.Native.Core.Protocol;

namespace Misi.Native.App;

/// <summary>Shared tool sections for the full center and the current conversation.</summary>
internal sealed class ToolCenter : PreferenceSurface
{
    private static readonly (string Key, string Glyph)[] Categories =
    [
        (AppStringKeys.TaskTools, "\uE81C"),
        (AppStringKeys.FileTools, "\uE8B7"),
        (AppStringKeys.CodeTools, "\uE756"),
        (AppStringKeys.ExtensionTools, "\uE74C"),
        (AppStringKeys.AccountTools, "\uE77B"),
    ];

    private sealed record Section(ManagementPage.Destination Tool, StackPanel Panel, Button Toggle,
        FontIcon Arrow, Button Refresh, TextBlock? Summary)
    {
        internal ManagementPage? Content { get; set; }
    }

    private readonly Grid _catalog = new() { ColumnSpacing = 12, RowSpacing = 12 };
    private readonly List<Section> _sections = [];
    private readonly StackPanel _filters = new() { Spacing = 4 };
    private readonly DropDownButton _picker = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _heading;
    private readonly TextBlock _empty;
    private readonly Func<ManagementPage.Destination, ManagementPage> _create;
    private string _category = AppStringKeys.TaskTools;
    private static AppStrings Strings => AppStrings.Current;
    internal string? Session { get; }
    internal bool InConversation { get; }
    private static string[] ConversationTools =>
    [
        "任务控制", "任务授权", "任务目标", Strings[AppStringKeys.NativeFilesAndReferences],
        Strings[AppStringKeys.NativeAvailableSkills], "后台作业", "上下文与压缩",
        Strings[AppStringKeys.NativeRelatedTaskUsage], "可用命令",
    ];

    internal static bool SupportsConversation(string title) => ConversationTools.Contains(title);

    internal ManagementPage? Preview => _sections.FirstOrDefault(s => s.Content?.HostsPreview == true)?.Content;
    internal ManagementPage? Browser => _sections.FirstOrDefault(s => s.Content?.HostsBrowser == true)?.Content;

    internal static bool Handles(string section) => section is "工具中心" or "任务目标" or "技能市场" or "账户与通知"
        or "代码与审查" or "文件与语音" or "任务记录" or "插件与 MCP" or "电脑协助" or "用量与记忆" or "终端与分享";

    internal ToolCenter(DshApiClient api, string section, string? session, string profile, Action close,
        Action<string?> openTerminal, MainWindow owner, string? requestedTab, bool inConversation = false)
        : base(api, inConversation ? 0 : 194, AppStrings.Current[AppStringKeys.MoreSearch])
    {
        Session = session;
        _create = tool => new ManagementPage(api, tool, session, profile, close, openTerminal, owner, this, Scroller);
        InConversation = inConversation;
        _heading = Label(Strings[inConversation ? AppStringKeys.TaskDetails : AppStringKeys.ToolCenter], inConversation ? 17 : 24, heading: true);
        _empty = Label(Strings[AppStringKeys.MoreEmpty], 14, Secondary);
        if (inConversation)
        {
            Margin = new Thickness(6, 0, 0, 0);
            Header.Margin = new Thickness(16, 6, 8, 6);
            Header.ColumnDefinitions.Add(new());
            Header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            Header.Children.Add(_heading);
            var dismiss = NativeStyles.ApplyGhost(new Button
            {
                Width = 32, Height = 32, Padding = new Thickness(0), CornerRadius = new(8),
                Content = new FontIcon { Glyph = "\uE711", FontSize = 14, Foreground = Secondary },
            });
            AutomationProperties.SetName(dismiss, Strings[AppStringKeys.CloseTaskDetails]);
            ToolTipService.SetToolTip(dismiss, Strings[AppStringKeys.CloseTaskDetails]);
            dismiss.Click += (_, _) => close();
            Add(Header, dismiss, 1);
            Body.Spacing = 4;
            var destinations = ManagementPage.Destinations;
            foreach (var title in ConversationTools)
                AddTool(destinations.Single(tool => tool.Title == title));
            foreach (var row in _sections.Where(row => row.Summary != null)) LoadSection(row);
            if (requestedTab != null) OpenConversationTool(requestedTab);
            return;
        }

        var back = Nav(Strings[AppStringKeys.NativeBackToWorkspace], "\uE72B", close);
        var navigation = new Grid { ColumnSpacing = 6 };
        navigation.ColumnDefinitions.Add(new());
        navigation.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        navigation.Children.Add(back);
        Add(navigation, _picker, 1);
        Sidebar.Children.Add(navigation);
        Sidebar.Children.Add(_filters);

        var menu = new MenuFlyout();
        foreach (var (key, glyph) in Categories)
        {
            var option = new MenuFlyoutItem { Text = Strings[key], Icon = new FontIcon { Glyph = glyph } };
            option.Click += (_, _) => SelectCategory(key);
            menu.Items.Add(option);
        }
        _picker.Flyout = menu;
        Header.Margin = new Thickness(0, 20, 0, 20);
        Header.ColumnSpacing = 12;
        Header.MaxWidth = 936;
        Header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        Header.ColumnDefinitions.Add(new());
        Header.Children.Add(_heading);
        Search.PlaceholderText = Strings[AppStringKeys.SearchAllTools];
        Search.MaxWidth = 400;
        Search.HorizontalAlignment = HorizontalAlignment.Right;
        Add(Header, Search, 1);
        Body.Children.Add(_catalog);
        _catalog.SizeChanged += (_, e) =>
        {
            if ((e.NewSize.Width >= 720) != (e.PreviousSize.Width >= 720)) ArrangeTools();
        };
        foreach (var tool in ManagementPage.Destinations) AddTool(tool);
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.Margin = new Thickness(0, 24, 0, 24);
        Body.Children.Add(_empty);
        Search.TextChanged += (_, _) => Filter();
        Open(section, requestedTab);
    }

    private void AddTool(ManagementPage.Destination tool)
    {
        var row = BuildSection(tool);
        _sections.Add(row);
        if (InConversation) Body.Children.Add(row.Panel);
        else _catalog.Children.Add(row.Panel);
    }

    internal void OpenConversationTool(string title) => Expand(_sections.Single(row => row.Tool.Title == title));

    protected override void ArrangeContent(double width)
    {
        if (InConversation)
        {
            Body.Padding = new Thickness(8, 0, 8, 20);
            return;
        }
        _filters.Visibility = Compact ? Visibility.Collapsed : Visibility.Visible;
        _picker.Visibility = Compact ? Visibility.Visible : Visibility.Collapsed;
        _heading.Visibility = width < 400 ? Visibility.Collapsed : Visibility.Visible;
        double inset = width < 560 ? 14 : 28;
        double available = Math.Clamp(width - 2 * inset, 0, 936);
        Header.Width = available;
        Search.Width = Math.Min(360, Math.Max(0, available - (_heading.Visibility == Visibility.Visible ? 140 : 0)));
        Body.Width = available;
        Body.Padding = new Thickness(0, 0, 0, 28);
    }

    internal void Open(string section, string? requestedTab)
    {
        if (section == "工具中心")
        {
            SelectCategory(_category);
            return;
        }
        var target = requestedTab ?? (section == "插件与 MCP" ? "MCP 服务" : section);
        var row = _sections.FirstOrDefault(s => s.Tool.Title == target)
            ?? _sections.First(s => s.Tool.Group == section);
        SelectCategory(row.Tool.Category);
        Expand(row);
    }

    private void SelectCategory(string category)
    {
        _category = category;
        Search.Text = "";
        Filter();
    }

    private void Filter()
    {
        var query = Search.Text.Trim();
        _picker.Content = Strings[query.Length == 0 ? _category : AppStringKeys.AllTools];
        _filters.Children.Clear();
        foreach (var (key, glyph) in Categories)
            _filters.Children.Add(Nav(Strings[key], glyph, () => SelectCategory(key), query.Length == 0 && key == _category));
        var any = false;
        foreach (var row in _sections)
        {
            var visible = query.Length == 0 ? row.Tool.Category == _category
                : row.Tool.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || row.Tool.Group.Contains(query, StringComparison.OrdinalIgnoreCase);
            if (!visible && row.Content?.ReleaseWhenHidden == true) Collapse(row, arrange: false);
            row.Panel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            any |= visible;
        }
        ArrangeTools();
        _empty.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        Scroller.ChangeView(null, 0, null, true);
    }

    private void ArrangeTools()
    {
        if (InConversation) return;
        int columns = _catalog.ActualWidth >= 720 ? 2 : 1;
        _catalog.ColumnDefinitions.Clear();
        _catalog.RowDefinitions.Clear();
        for (int i = 0; i < columns; i++) _catalog.ColumnDefinitions.Add(new());
        int column = 0;
        foreach (var section in _sections)
        {
            if (section.Panel.Visibility == Visibility.Collapsed) continue;
            bool expanded = section.Content?.Visibility == Visibility.Visible;
            if (expanded) column = 0;
            if (column == 0) _catalog.RowDefinitions.Add(new() { Height = GridLength.Auto });
            Grid.SetRow(section.Panel, _catalog.RowDefinitions.Count - 1);
            Grid.SetColumn(section.Panel, column);
            Grid.SetColumnSpan(section.Panel, expanded ? columns : 1);
            column = expanded ? 0 : (column + 1) % columns;
        }
    }

    private Section BuildSection(ManagementPage.Destination tool)
    {
        var line = new Grid { ColumnSpacing = 12 };
        line.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new());
        line.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        line.Children.Add(IconTile(tool.Glyph, InConversation ? 30 : 38, 16, 10));
        var title = InConversation && tool.Title == "任务控制" ? Strings[AppStringKeys.TaskQueue] : tool.Title;
        var caption = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        caption.Children.Add(Label(title, 14, heading: true));
        TextBlock? summary = null;
        if (InConversation && tool.Title is "任务控制" or "任务授权")
        {
            summary = Label("", 13, Secondary);
            summary.Visibility = Visibility.Collapsed;
            caption.Children.Add(summary);
        }
        Add(line, caption, 1);
        var arrow = new FontIcon { Glyph = "\uE70D", FontSize = 12, Foreground = Secondary };
        Add(line, arrow, 2);
        var toggle = NativeStyles.ApplyCardButton(new Button
        {
            Content = line, Padding = InConversation ? new Thickness(10) : new Thickness(16),
            CornerRadius = new(14),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
        });
        AutomationProperties.SetName(toggle, title);
        var refresh = NativeMotion.StyleMicroButton(
            new Button { Content = new FontIcon { Glyph = "\uE72C", FontSize = 14, Foreground = Secondary } },
            Card, Stroke, Secondary);
        AutomationProperties.SetName(refresh, Strings[AppStringKeys.RefreshTool]);
        ToolTipService.SetToolTip(refresh, Strings[AppStringKeys.RefreshTool] + " · " + tool.Title);
        refresh.Visibility = Visibility.Collapsed;
        var bar = new Grid { ColumnSpacing = 6 };
        bar.ColumnDefinitions.Add(new());
        bar.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        bar.Children.Add(toggle);
        Add(bar, refresh, 1);
        var panel = new StackPanel { Spacing = 8, Children = { bar } };
        var row = new Section(tool, panel, toggle, arrow, refresh, summary);
        toggle.Click += (_, _) =>
        {
            if (row.Content?.Visibility != Visibility.Visible) Expand(row);
            else Collapse(row);
        };
        refresh.Click += async (_, _) =>
        {
            if (row.Content is { } content) await content.RefreshAsync();
        };
        return row;
    }

    private ManagementPage LoadSection(Section row)
    {
        var content = _create(row.Tool);
        row.Content = content;
        content.Visibility = Visibility.Collapsed;
        row.Panel.Children.Add(content);
        _ = content.RefreshAsync();
        return content;
    }

    internal void SetSummary(ManagementPage content, string text)
    {
        if (!InConversation) return;
        var row = _sections.FirstOrDefault(item => item.Content == content);
        if (row?.Summary is not { } summary) return;
        summary.Text = text;
        summary.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetHelpText(row.Toggle, text);
    }

    private void Expand(Section row)
    {
        var content = row.Content ?? LoadSection(row);
        content.Visibility = Visibility.Visible;
        row.Toggle.Background = Tint;
        row.Arrow.Glyph = "\uE70E";
        row.Refresh.Visibility = Visibility.Visible;
        ArrangeTools();
        if (row.Toggle.IsLoaded) BringToTop(row);
        else
        {
            void Ready(object sender, RoutedEventArgs args)
            {
                row.Toggle.Loaded -= Ready;
                BringToTop(row);
            }
            row.Toggle.Loaded += Ready;
        }
    }

    private static void BringToTop(Section row) =>
        row.Toggle.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0 });

    private void Collapse(Section row, bool arrange = true)
    {
        if (row.Content == null) return;
        if (row.Summary == null && row.Content.ReleaseWhenHidden)
        {
            row.Panel.Children.Remove(row.Content);
            row.Content = null;
        }
        else row.Content.Visibility = Visibility.Collapsed;
        row.Toggle.ClearValue(BackgroundProperty);
        row.Arrow.Glyph = "\uE70D";
        row.Refresh.Visibility = Visibility.Collapsed;
        if (arrange) ArrangeTools();
    }

    internal async Task RefreshServersAsync()
    {
        var servers = _sections.First(row => row.Tool.Title == "MCP 服务");
        if (servers.Content != null) await servers.Content.RefreshAsync();
    }

    protected override Task LoadAsync() => Task.CompletedTask;
}
