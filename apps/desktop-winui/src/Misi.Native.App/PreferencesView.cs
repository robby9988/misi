using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Misi.Native.Core.Protocol;
using Windows.System;

namespace Misi.Native.App;

internal sealed class PreferencesView : PreferenceSurface
{
    private const string General = "常规与外观", Profile = "个人资料", Tasks = "任务与协作", Extensions = "已装扩展";
    private readonly Action<Appearance> _apply;
    private readonly Func<Task> _extensions;
    private readonly StackPanel _groups = new() { Spacing = 2 };
    private WorkPreferences? _values;
    private string _selected;
    private bool _selecting;

    public PreferencesView(DshApiClient api, Action close, Action<Appearance> apply, Func<Task> extensions, bool account)
        : base(api, 236, "搜索设置…")
    {
        _apply = apply;
        _extensions = extensions;
        _selected = account ? Profile : General;
        Sidebar.Children.Add(Nav("返回工作区", "\uE72B", close));
        var searchRow = new Grid { Margin = new(0, 11, 0, 0) };
        Search.Padding = new(32, 5, 58, 5);
        searchRow.Children.Add(Search);
        searchRow.Children.Add(new FontIcon
        {
            Glyph = "\uE721", FontSize = 14, Foreground = Secondary, HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new(12, 0, 0, 0), IsHitTestVisible = false,
        });
        searchRow.Children.Add(new Border
        {
            Background = Muted, CornerRadius = new(4), HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center, Padding = new(5, 1, 5, 1), Margin = new(0, 0, 8, 0),
            Child = Label("Ctrl+K", 12, Secondary), IsHitTestVisible = false,
        });
        Sidebar.Children.Add(searchRow);
        Sidebar.Children.Add(_groups);
        var picker = new ComboBox
        {
            ItemsSource = new[] { Profile, General, Tasks, Extensions }, SelectedItem = _selected,
            HorizontalAlignment = HorizontalAlignment.Stretch, Visibility = Visibility.Collapsed,
        };
        AutomationProperties.SetName(picker, "设置分组");
        Sidebar.Children.Add(picker);
        picker.SelectionChanged += (_, _) =>
        {
            if (picker.SelectedItem is not string name) return;
            if (name == Extensions) _ = _extensions();
            else if (name != _selected || Search.Text.Length > 0) Select(name);
        };
        SizeChanged += (_, _) =>
        {
            picker.Visibility = Compact ? Visibility.Visible : Visibility.Collapsed;
            _groups.Visibility = Compact ? Visibility.Collapsed : Visibility.Visible;
            if (Compact) picker.SelectedItem = _selected;
        };
        Search.TextChanged += (_, _) => { if (!_selecting) Render(); };
        Loaded += (_, _) => Api.Mux.BroadcastEventReceived += OnSettingsChanged;
        Unloaded += (_, _) => Api.Mux.BroadcastEventReceived -= OnSettingsChanged;
        Scroller.MaxWidth = 860;
        Body.VerticalAlignment = VerticalAlignment.Top;
        Scroller.VerticalContentAlignment = VerticalAlignment.Top;
        Render();
    }

    private void OnSettingsChanged(string name, System.Text.Json.JsonElement args)
    {
        if (name != "settings/document-updated" || args.ValueKind != System.Text.Json.JsonValueKind.Array
            || args.GetArrayLength() < 2 || args[0].GetString() != "ui-theme" || !args[1].TryGetInt64(out var revision)) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_values is null || _values.Appearance.Revision >= revision || Busy || Token.IsCancellationRequested) return;
            _ = RunAsync(async () =>
            {
                var appearance = await Settings.AppearanceAsync(Token);
                Token.ThrowIfCancellationRequested();
                _values = _values with { Appearance = appearance };
                _apply(appearance);
                if (_selected == General || Search.Text.Length > 0) Render();
            });
        });
    }

    protected override void ArrangeContent(double width)
    {
        var padding = width < 580 ? 12 : 40;
        Scroller.Padding = new(padding, width < 580 ? 20 : 58, padding, 24);
    }

    protected override async Task LoadAsync()
    {
        _values = await Settings.PreferencesAsync(Token);
        Token.ThrowIfCancellationRequested();
        _apply(_values.Appearance);
        if (!_values.Appearance.Writable) Notice("当前配置为只读");
        if (_selected != Profile || Search.Text.Length > 0) Render();
    }

    private void Select(string name)
    {
        _selected = name;
        _selecting = true;
        Search.Text = "";
        _selecting = false;
        Render();
        Scroller.ChangeView(null, 0, null);
    }

    private void Render()
    {
        var query = Search.Text.Trim();
        var searching = query.Length > 0;
        bool Match(string keywords) => keywords.Contains(query, StringComparison.OrdinalIgnoreCase);
        _groups.Children.Clear();
        Body.Children.Clear();
        void Group(string label)
        {
            var title = Label(label, 12, Secondary, true);
            title.Margin = new(8, 16, 0, 4);
            _groups.Children.Add(title);
        }
        void Item(string name, string glyph) => _groups.Children.Add(Nav(name, glyph,
            () => Select(name), !searching && _selected == name));

        bool profile = Match("个人资料 账户 账号 登录 退出 密钥 凭据 DeepSeek API");
        bool theme = Match("常规与外观 界面主题 浅色 深色 跟随系统 象牙白 天蓝 石墨黑 机甲红");
        bool font = Match("常规与外观 对话文字大小 字号 字体");
        bool notifications = Match("常规与外观 系统通知设置 提醒 Windows");
        bool tools = Match("任务与协作 并行工具调用上限");
        bool agents = Match("任务与协作 子智能体 数量 并发 深度");
        bool extensions = Match("已装扩展 插件 发现 扩展中心");
        if (profile || theme || font || notifications)
        {
            Group("常用偏好");
            if (profile) Item(Profile, "\uE77B");
            if (theme || font || notifications) Item(General, "\uE713");
        }
        if (tools || agents)
        {
            Group("工作与安全");
            Item(Tasks, "\uE8B7");
        }
        if (extensions)
        {
            Group("扩展管理");
            _groups.Children.Add(Nav(Extensions, "\uE74C", () => _ = _extensions()));
        }

        Body.Children.Add(Label(searching ? "搜索结果" : _selected, 20, heading: true));
        if (!searching && _selected == Profile)
        {
            Section("账户与 API 密钥", new LoginPage(Api, Settings));
            return;
        }
        if (searching && profile)
            Section("个人资料", Nav("账户与 API 密钥", "\uE77B", () => Select(Profile)));
        if (_values is { } values)
        {
            var appearance = values.Appearance;
            if (searching || _selected == General)
            {
                var rows = new List<FrameworkElement>();
                if (theme) rows.Add(ThemeRow(appearance));
                if (font)
                {
                    var size = new ComboBox
                    {
                        ItemsSource = Enumerable.Range(10, 13).Select(i => $"{i} px").ToArray(),
                        SelectedIndex = appearance.FontSize - 10, IsEnabled = appearance.Writable, Width = 100,
                    };
                    AutomationProperties.SetName(size, "对话文字大小");
                    size.SelectionChanged += async (_, _) =>
                    {
                        if (size.SelectedIndex >= 0 && size.SelectedIndex + 10 != appearance.FontSize)
                            await SaveThemeAsync(appearance with { FontSize = size.SelectedIndex + 10 });
                    };
                    rows.Add(Row("对话文字大小", "调整会话正文的字号", size));
                }
                if (rows.Count > 0) Section("外观与显示", rows.ToArray());
                if (notifications)
                {
                    var open = new Button { Content = "打开系统设置", FontSize = 13 };
                    open.Click += async (_, _) => await RunAsync(async () =>
                    {
                        if (!await Launcher.LaunchUriAsync(new Uri("ms-settings:notifications")))
                            Notice("无法打开系统设置，请在 Windows 设置中选择通知");
                    });
                    Section("通知与提醒", Row("系统通知设置", "在 Windows 设置中管理提醒样式", open));
                }
            }
            if (searching || _selected == Tasks)
            {
                if (tools) Section("工具调用", Limit(values, "并行工具调用上限", "每轮可同时执行的工具数量",
                    "maxParallelToolCalls", values.ParallelTools));
                if (agents) Section("子智能体", Limit(values, "最大并发数量", "可同时运行的子智能体数量",
                    "maxActiveSubagents", values.MaxAgents), Limit(values, "最大委派深度", "设为 0 可禁止继续委派",
                    "maxDepth", values.MaxDepth));
            }
        }
        if (searching && extensions)
            Section("扩展管理", Nav("打开扩展中心", "\uE74C", () => _ = _extensions()));
        if (searching && Body.Children.Count == 1) Body.Children.Add(Label("没有匹配的设置", 14, Secondary));
    }

    private FrameworkElement Limit(WorkPreferences current, string title, string description, string field, int value)
    {
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var input = new TextBox { Text = value.ToString(), Width = 84, IsEnabled = current.Appearance.Writable };
        AutomationProperties.SetName(input, title);
        var save = new Button { Content = "保存", IsEnabled = false };
        input.TextChanged += (_, _) => save.IsEnabled = current.Appearance.Writable && input.Text != value.ToString();
        save.Click += async (_, _) =>
        {
            var min = field == "maxDepth" ? 0 : 1;
            if (!int.TryParse(input.Text, out var number) || number < min)
            {
                Notice($"请输入大于或等于 {min} 的整数");
                return;
            }
            await RunAsync(async () =>
            {
                await Settings.SaveLimitAsync(current, field, number, Token);
                await LoadAsync();
                Notice("已保存");
            });
        };
        actions.Children.Add(input);
        actions.Children.Add(save);
        return Row(title, description, actions);
    }

    private Task SaveThemeAsync(Appearance draft) => RunAsync(async () =>
    {
        var previous = _values!.Appearance;
        _apply(draft);
        try
        {
            var saved = await Settings.SaveAppearanceAsync(draft, Token);
            Token.ThrowIfCancellationRequested();
            _values = _values with { Appearance = saved };
            _apply(saved);
        }
        catch
        {
            _apply(previous);
            throw;
        }
        finally { if (!Token.IsCancellationRequested) Render(); }
    });

    private FrameworkElement ThemeRow(Appearance current)
    {
        var row = new StackPanel { Spacing = 2 };
        row.Children.Add(Label("界面主题", 14));
        row.Children.Add(Label("切换浅色或深色工作空间外观", 12, Secondary));
        var choices = new Grid { Margin = new(0, 8, 0, 0), ColumnSpacing = 12, RowSpacing = 8 };
        var modes = new[] { ("light", "象牙白 · 天蓝"), ("dark", "石墨黑 · 机甲红"), ("system", "跟随系统") };
        foreach (var (mode, title) in modes)
        {
            choices.ColumnDefinitions.Add(new());
            choices.RowDefinitions.Add(new() { Height = GridLength.Auto });
            var selected = current.Preference == mode;
            var stack = new StackPanel { Spacing = 10 };
            var preview = new Grid { Height = 40, CornerRadius = new(6) };
            preview.ColumnDefinitions.Add(new());
            preview.ColumnDefinitions.Add(new() { Width = mode == "system" ? new(1, GridUnitType.Star) : new(0) });
            preview.Children.Add(Miniature(mode == "dark"));
            if (mode == "system") Add(preview, Miniature(true), 1);
            if (selected)
            {
                var check = new Border
                {
                    Background = Accent, CornerRadius = new(8), Width = 16, Height = 16,
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                    Child = new FontIcon { Glyph = "\uE73E", FontSize = 10, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) },
                };
                Grid.SetColumnSpan(check, 2);
                preview.Children.Add(check);
            }
            stack.Children.Add(preview);
            stack.Children.Add(Label(title, 12));
            var button = new Button
            {
                Content = stack, Background = Surface, BorderBrush = selected ? Accent : Stroke,
                BorderThickness = new(selected ? 2 : 1), Padding = new(selected ? 8 : 9), CornerRadius = new(8),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                IsEnabled = current.Writable, MinHeight = 90,
            };
            AutomationProperties.SetName(button, title + (selected ? "，已选中" : ""));
            button.Click += async (_, _) => { if (!selected) await SaveThemeAsync(current with { Preference = mode }); };
            Add(choices, button, choices.Children.Count);
        }
        choices.SizeChanged += (_, args) =>
        {
            var narrow = args.NewSize.Width < 390;
            for (var i = 0; i < 3; i++)
            {
                var button = (Button)choices.Children[i];
                Grid.SetColumn(button, narrow ? 0 : i);
                Grid.SetColumnSpan(button, narrow ? 3 : 1);
                Grid.SetRow(button, narrow ? i : 0);
            }
        };
        row.Children.Add(choices);
        return row;
    }

    private static Grid Miniature(bool dark)
    {
        var accent = new SolidColorBrush(Paint(dark ? 0xe53935u : 0x1684e6u));
        var edge = new SolidColorBrush(Paint(dark ? 0x3a404du : 0xd7d0c3u));
        var grid = new Grid { Background = new SolidColorBrush(Paint(dark ? 0x121316u : 0xf6f3ecu)), Padding = new(6) };
        grid.ColumnDefinitions.Add(new() { Width = new(0.2, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new());
        grid.Children.Add(new Border { Height = 6, MaxWidth = 20, Background = accent, CornerRadius = new(3),
            VerticalAlignment = VerticalAlignment.Top, Margin = new(1, 3, 4, 0) });
        var pane = new Grid { Background = new SolidColorBrush(Paint(dark ? 0x191b20u : 0xffffffu)),
            BorderBrush = edge, BorderThickness = new(1), CornerRadius = new(4), Padding = new(4) };
        pane.Children.Add(new Border { Height = 4, MaxWidth = 40, Background = edge, CornerRadius = new(2),
            HorizontalAlignment = HorizontalAlignment.Left, Width = 32, VerticalAlignment = VerticalAlignment.Top });
        pane.Children.Add(new Border { Width = 16, Height = 8, Background = accent, CornerRadius = new(4),
            VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Right });
        Add(grid, pane, 1);
        return grid;
    }

    private FrameworkElement Row(string title, string description, FrameworkElement control)
    {
        var row = new Grid { ColumnSpacing = 12, RowSpacing = 4 };
        row.ColumnDefinitions.Add(new());
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.RowDefinitions.Add(new() { Height = GridLength.Auto });
        row.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var labels = new StackPanel();
        labels.Children.Add(Label(title, 14));
        labels.Children.Add(Label(description, 12, Secondary));
        row.Children.Add(labels);
        Add(row, control, 1);
        row.SizeChanged += (_, args) =>
        {
            bool narrow = args.NewSize.Width < 350;
            Grid.SetColumn(control, narrow ? 0 : 1);
            Grid.SetRow(control, narrow ? 1 : 0);
        };
        return row;
    }

    private void Section(string title, params FrameworkElement[] rows)
    {
        var group = new StackPanel { Spacing = 6 };
        group.Children.Add(Label(title, 12, Secondary, true));
        var card = new StackPanel { Background = Card, BorderBrush = Stroke, BorderThickness = new(1), CornerRadius = new(12) };
        foreach (var row in rows)
            card.Children.Add(new Border { Padding = new(16, 10, 16, 10), BorderBrush = Stroke,
                BorderThickness = new(0, card.Children.Count == 0 ? 0 : 1, 0, 0), Child = row });
        group.Children.Add(card);
        Body.Children.Add(group);
    }
}
