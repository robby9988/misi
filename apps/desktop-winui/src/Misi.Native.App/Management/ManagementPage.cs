using Misi.Native.Core.Experience;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Misi.Native.Core.Protocol;
using System.Text.Json;

namespace Misi.Native.App;

internal sealed partial class ManagementPage : PreferenceSurface
{
    private readonly ManagementClient _management;
    private readonly string? _session;
    private readonly string _profile;
    private readonly Action<string?> _openTerminal;
    private Func<Task> _load = null!;
    private readonly List<(string Title, string Glyph, Func<Task> Load)> _tabs = [];
    private readonly StackPanel _menu = new() { Spacing = 4 };
    private readonly Grid _compactMenu = new() { ColumnSpacing = 8, Visibility = Visibility.Collapsed };
    private string _title = "";

    private readonly MainWindow _owner;
    public ManagementPage(DshApiClient api, string section, string? session, string profile, Action close, Action<string?> openTerminal, MainWindow owner)
        : base(api, 208, "")
    {
        _management = new(api, session);
        _session = session;
        _owner = owner;
        _profile = profile;
        _openTerminal = openTerminal;
        var back = Nav("返回工作区", "\uE72B", close);
        var fullMenu = new StackPanel { Spacing = 16, Children = { back, _menu } };
        Sidebar.Children.Add(fullMenu);
        Sidebar.Children.Add(_compactMenu);
        _compactMenu.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        _compactMenu.ColumnDefinitions.Add(new());
        _compactMenu.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        _compactMenu.Children.Add(Tool("返回工作区", "\uE72B", close));
        Add(_compactMenu, Tool("刷新", "\uE72C", () => _ = RefreshAsync()), 2);
        SizeChanged += (_, _) =>
        {
            fullMenu.Visibility = Compact ? Visibility.Collapsed : Visibility.Visible;
            _compactMenu.Visibility = Compact ? Visibility.Visible : Visibility.Collapsed;
            if (Body.Children.FirstOrDefault() is Grid title) title.Visibility = Compact ? Visibility.Collapsed : Visibility.Visible;
        };
        Body.Spacing = 12;
        switch (section)
        {
            case "代码与审查":
                Tab(AppStrings.Current[AppStringKeys.NativeLocalChanges], "\uE943", ForgeLocal);
                Tab(AppStrings.Current[AppStringKeys.NativeChangeRequests], "\uE8AB", ForgeChanges);
                Tab(AppStrings.Current[AppStringKeys.NativeCodeReview], "\uE8A1", ForgeReview);
                break;
            case "文件与语音":
                Tab(AppStrings.Current[AppStringKeys.NativeFilesAndReferences], "\uE8B7", FileNative);
                Tab(AppStrings.Current[AppStringKeys.NativeOfficePreview], "\uE8A5", OfficeNative);
                Tab(AppStrings.Current[AppStringKeys.NativeVoiceAndNarration], "\uE720", VoiceNative);
                Tab(AppStrings.Current[AppStringKeys.NativeImportChats], "\uE8B5", ImportChats);
                break;
            case "任务记录":
                Tab(AppStrings.Current[AppStringKeys.NativeTaskHistory], "\uE81C", SessionHistory);
                Tab(AppStrings.Current[AppStringKeys.NativeMessageFeedbackText], "\uE939", FeedbackNative);
                Tab(AppStrings.Current[AppStringKeys.NativeRelatedTaskUsage], "\uE9D2", Fleet);
                Tab(AppStrings.Current[AppStringKeys.NativeAvailableSkills], "\uE74C", SessionSkills);
                Tab(AppStrings.Current[AppStringKeys.NativeUpcoming], "\uE787", Upcoming);
                break;
            case "技能市场":
            case "插件与 MCP":
                Tab("扩展版本", "\uE8F1", Bundles);
                Tab("技能市场", "\uE74C", Market);
                Tab("单个插件", "\uE74C", Plugins);
                Tab("插件市场与授权", "\uE8B8", PluginControls);
                Tab("MCP 服务", "\uE968", Servers);
                Tab("连接器配置", "\uE71B", Connectors);
                Tab("动态扩展", "\uE945", DynamicPlugins);
                Tab(AppStrings.Current[AppStringKeys.NativeExtensionRuntime], "\uE756", DynamicNative);
                Tab(AppStrings.Current[AppStringKeys.NativeInteractiveComponents], "\uECA5", Catalogs);
                break;
            case "任务目标":
            case "电脑协助":
                Tab("窗口预览", "\uE7F4", WindowPreview);
                Tab("任务目标", "\uE7C1", Goals);
                Tab("任务控制", "\uE9D5", SessionControls);
                Tab("任务授权", "\uEA18", Permissions);
                Tab("网页浏览", "\uE774", Browser);
                Tab("操作记录与截图", "\uE722", Captures);
                Tab("后台作业", "\uE823", Jobs);
                Tab("可用命令", "\uE756", Commands);
                break;
            case "用量与记忆":
            case "账户与通知":
                Tab("用量与费用", "\uE9D2", Overview);
                Tab("账户与通知", "\uE77B", AccountControls);
                Tab("上下文与压缩", "\uE8A5", Context);
                Tab("工作区记忆", "\uE8F1", Memory);
                Tab(AppStrings.Current[AppStringKeys.NativeSearchAndWebAccess], "\uE774", WebProviders);
                break;
            case "终端与分享":
                Tab("任务终端", "\uE756", Terminals);
                Tab("SSH 目标", "\uE968", SshTargets);
                Tab("分享管理", "\uE72D", Shares);
                break;
            default: throw new ArgumentOutOfRangeException(nameof(section));
        }
        foreach (var tab in _tabs)
            if (tab.Title == section) (_title, _load) = (tab.Title, tab.Load);
        UpdateMenu();
    }

    private void Tab(string title, string glyph, Func<Task> load)
    {
        if (_title.Length == 0) (_title, _load) = (title, load);
        _tabs.Add((title, glyph, load));
    }

    private Button Tool(string name, string glyph, Action action)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 16, Foreground = Secondary },
            Width = 36, Height = 36, Padding = new(0), CornerRadius = new(12),
            Background = Surface, BorderThickness = new(0)
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);
        button.Click += (_, _) => action();
        return button;
    }

    private void UpdateMenu()
    {
        _menu.Children.Clear();
        var flyout = new MenuFlyout();
        foreach (var tab in _tabs)
        {
            void SelectTab()
            {
                if (Busy) return;
                (_title, _load) = (tab.Title, tab.Load);
                UpdateMenu();
                _ = RefreshAsync();
            }
            _menu.Children.Add(Nav(tab.Title, tab.Glyph, SelectTab, tab.Title == _title));
            var item = new MenuFlyoutItem { Text = tab.Title, Icon = new FontIcon { Glyph = tab.Glyph, Foreground = IconTone(tab.Glyph) } };
            item.Click += (_, _) => SelectTab();
            flyout.Items.Add(item);
        }
        if (_compactMenu.Children.Count > 2) _compactMenu.Children.RemoveAt(2);
        Add(_compactMenu, new DropDownButton { Content = _title, Flyout = flyout, CornerRadius = new(16),
            HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 0 }, 1);
    }

    protected override async Task LoadAsync()
    {
        Body.Children.Clear();
        var heading = new Grid { Visibility = Compact ? Visibility.Collapsed : Visibility.Visible, Margin = new(0, 0, 0, 8) };
        heading.ColumnDefinitions.Add(new());
        heading.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        heading.Children.Add(Label(_title, 20, heading: true));
        Add(heading, Tool("刷新", "\uE72C", () => _ = RefreshAsync()), 1);
        Body.Children.Add(heading);
        Scroller.ChangeView(null, 0, null);
        try
        {
            if (_load == ForgeLocal || _load == ForgeChanges || _load == ForgeReview)
            {
                const string forge = "@deepseek-ai/dsh-experimental-forge-bundle";
                var catalog = await Settings.ExtensionsAsync(Api.Mux, Token);
                if (catalog.Bundles.Any(item => item.Name == forge && !item.Enabled))
                {
                    await OfferBundle(forge, AppStrings.Current[AppStringKeys.NativeCodeAndReviews], AppStrings.Current[AppStringKeys.NativeViewLocalChangesAndManageRequestsAnd], "\uE943", catalog);
                    return;
                }
            }
            await _load();
        }
        catch (RemoteError e) when (e.Code is "http/404" or "gateway/invocation-unavailable")
        {
            if (_load == Shares)
                await OfferBundle("@deepseek-ai/dsh-experimental-liveshare", "分享管理", "开启后可创建和管理任务链接。分享前会再次请求确认。", "\uE72D");
            else if (_load == Connectors)
                await OfferBundle("@deepseek-ai/dsh-connectors", "连接器", "启用本机 MCP 配置管理，可添加、启停和移除服务。", "\uE71B");
            else if (_load == ForgeLocal || _load == ForgeReview || _load == ForgeChanges)
                await OfferBundle("@deepseek-ai/dsh-experimental-forge-bundle", AppStrings.Current[AppStringKeys.NativeCodeAndReviews], AppStrings.Current[AppStringKeys.NativeViewLocalChangesAndManageRequestsAnd], "\uE943");
            else if (_load == ImportChats)
                await OfferBundle("@deepseek-ai/dsh-deepseek-chat-import", AppStrings.Current[AppStringKeys.NativeChatImport], AppStrings.Current[AppStringKeys.NativeCreateTasksFromADeepseekZipExport], "\uE8B5");
            else Notice("当前服务未开放此功能", true);
        }
    }

    private async Task Request(Func<Task> action)
    {
        try { await action(); }
        catch (RemoteError error) when (!Token.IsCancellationRequested)
        {
            Notice(error.Code is "http/404" or "gateway/invocation-unavailable" ? "当前服务未开放此功能" :
                "操作未确认，请刷新后检查结果", true);
        }
    }

    private void Line(string text)
    {
        var label = Label(text, 14);
        label.IsTextSelectionEnabled = true;
        label.TextWrapping = TextWrapping.Wrap;
        Body.Children.Add(label);
    }

    private void ActionButton(string title, Func<Task> action) => Body.Children.Add(Command(title, action));

    private void Confirm(string title, string detail, Func<Task> action) =>
        Body.Children.Add(ConfirmButton(title, detail, action));

    private async Task<JsonElement> FirstFrame(Task<MuxStreamHandle> open)
    {
        await using var handle = await open;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        // WaitToReadAsync propagates the original Host failure when the stream closes before its first frame.
        if (await handle.Reader.WaitToReadAsync(timeout.Token) && handle.Reader.TryRead(out var frame))
            return frame.Value.Clone();
        throw new InvalidDataException("Missing initial service snapshot.");
    }

    private static string Field(JsonElement row, string key) =>
        row.TryGetProperty(key, out var value) && value.ValueKind != JsonValueKind.Null ? value.ToString() : "—";

    private bool HasSession()
    {
        if (_session != null) return true;
        Line("请先打开一个任务");
        return false;
    }
}
