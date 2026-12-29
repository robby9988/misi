using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Misi.Native.Core.Protocol;

namespace Misi.Native.App;

internal sealed class ExtensionsView : PreferenceSurface
{
    private const string All = "全部扩展", Official = "官方扩展", Enabled = "已开启", Available = "可启用", Installed = "已安装";
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal, Spacing = 4 };
    private readonly StackPanel _filters = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private readonly StackPanel _categories = new() { Spacing = 2 };
    private readonly StackPanel _results = new() { Spacing = 16 };
    private readonly Grid _toolbar = new() { ColumnSpacing = 8, RowSpacing = 8, Padding = new(28, 8, 28, 8), MinHeight = 52 };
    private readonly ScrollViewer _tabScroll;
    private ExtensionCatalog _catalog = new(false, []);
    private const string AnyState = "全部状态", Disabled = "未开启", Missing = "未安装";
    private string _scope = All;
    private string _state = AnyState;
    private bool _twoColumns;
    private bool _loaded;
    private readonly ExtensionInstaller _installs;
    private readonly Border _installFrame;
    private readonly StackPanel _installPanel = new() { Spacing = 4 };
    private readonly TextBlock _installTitle = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _installStatus = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _installLog = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap };
    private readonly Button _addButton;
    private readonly Button _installRetry;
    private readonly Button _installStop;
    private readonly SolidColorBrush _onAccent = new();
    private string? _lastSpec;
    private bool _lastSaveExact;
    private string? _activeRequestId;
    private string[]? _pendingBuilds;
    private bool _installing;
    private CancellationTokenSource? _inspection;
    private bool _canInstall;

    public ExtensionsView(DshApiClient api, Action close) : base(api, 216, "搜索扩展名称或办公场景")
    {
        _installs = new(api.Rpc);
        _onAccent.Color = Paint(0xffffff);
        var title = Label("扩展", 15, heading: true);
        title.Margin = new(8, 0, 0, 2);
        Sidebar.Children.Add(title);
        Sidebar.Children.Add(Nav("发现", "\uE707", () => Select(All), true));
        var category = Label("分类", 12, Secondary, true);
        category.Margin = new(8, 12, 0, 2);
        Sidebar.Children.Add(category);
        Sidebar.Children.Add(_categories);
        SizeChanged += (_, _) =>
        {
            category.Visibility = _categories.Visibility = Compact ? Visibility.Collapsed : Visibility.Visible;
            title.Visibility = Compact ? Visibility.Collapsed : Visibility.Visible;
        };
        Sidebar.Children.Add(Nav("返回工作区", "\uE72B", close));

        _toolbar.ColumnDefinitions.Add(new());
        _toolbar.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        _toolbar.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        _toolbar.ColumnDefinitions.Add(new() { Width = new(228) });
        _toolbar.RowDefinitions.Add(new() { Height = GridLength.Auto });
        _toolbar.RowDefinitions.Add(new() { Height = GridLength.Auto });
        _tabs.Background = Muted;
        _tabs.CornerRadius = new(16);
        _tabs.Padding = new(4);
        _tabScroll = Horizontal(_tabs);
        var module = new Grid { ColumnSpacing = 12 };
        module.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        module.ColumnDefinitions.Add(new());
        var titleLabel = Label("办公扩展", 18, heading: true);
        module.Children.Add(titleLabel);
        Add(module, _tabScroll, 1);
        _tabScroll.HorizontalAlignment = HorizontalAlignment.Right;
        module.SizeChanged += (_, e) => titleLabel.Visibility = e.NewSize.Width < 408 ? Visibility.Collapsed : Visibility.Visible;
        _toolbar.Children.Add(module);
        var refresh = new Button
        {
            Content = new FontIcon { Glyph = "\uE72C", FontSize = 14, Foreground = Secondary },
            Background = null, BorderThickness = new(0), Width = 32, Padding = new(0),
        };
        AutomationProperties.SetName(refresh, "刷新扩展");
        ToolTipService.SetToolTip(refresh, "刷新扩展");
        refresh.Click += async (_, _) => await RefreshAsync();
        Add(_toolbar, refresh, 1);
        _addButton = new Button
        {
            Content = "添加扩展", FontSize = 13, Padding = new(12, 8, 12, 8), CornerRadius = new(16),
            Background = Accent, BorderThickness = new(0), Foreground = _onAccent,
        };
        AutomationProperties.SetName(_addButton, "添加扩展");
        ToolTipService.SetToolTip(_addButton, "从软件源安装扩展");
        _addButton.Click += async (_, _) => await ShowAddExtensionDialogAsync();
        Add(_toolbar, _addButton, 2);
        Add(_toolbar, Search, 3);
        Search.TextChanged += (_, _) => Results();
        Header.Children.Add(_toolbar);
        _installTitle.Foreground = Primary;
        _installStatus.Foreground = Secondary;
        _installLog.Foreground = Secondary;
        _installRetry = new Button
        {
            Content = "重试", Height = 30, Padding = new(12, 4, 12, 4), CornerRadius = new(15), FontSize = 12,
            Background = Surface, BorderBrush = Stroke, Foreground = Secondary, BorderThickness = new(1),
            Visibility = Visibility.Collapsed,
        };
        AutomationProperties.SetName(_installRetry, "重试安装");
        _installRetry.Click += async (_, _) =>
        {
            if (_lastSpec is not null) await StartInstallAsync(_lastSpec, _lastSaveExact, _pendingBuilds);
        };
        _installStop = new Button
        {
            Content = "停止安装", Height = 30, Padding = new(12, 4, 12, 4), CornerRadius = new(15), FontSize = 12,
            Background = Surface, BorderBrush = Stroke, Foreground = Secondary, BorderThickness = new(1),
            Visibility = Visibility.Collapsed,
        };
        AutomationProperties.SetName(_installStop, "停止安装");
        _installStop.Click += async (_, _) =>
        {
            if (_activeRequestId is not null) await StopInstallAsync(_activeRequestId);
        };
        var installActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        installActions.Children.Add(_installStop);
        installActions.Children.Add(_installRetry);
        _installPanel.Children.Add(_installTitle);
        _installPanel.Children.Add(_installStatus);
        _installPanel.Children.Add(_installLog);
        _installPanel.Children.Add(installActions);
        _installFrame = new Border
        {
            BorderBrush = Stroke, BorderThickness = new(1), Background = Card, CornerRadius = new(12),
            Padding = new(16, 12, 16, 12), Visibility = Visibility.Collapsed, Child = _installPanel,
        };
        Body.Children.Add(_installFrame);
        Body.Children.Add(Horizontal(_filters));
        _results.Margin = new(0, 12, 0, 0);
        Body.Children.Add(_results);
        Body.SizeChanged += (_, e) =>
        {
            var wide = e.NewSize.Width >= 760;
            if (_twoColumns == wide) return;
            _twoColumns = wide;
            Results();
        };
        Loaded += (_, _) => Api.Mux.BroadcastEventReceived += OnInstallEvent;
        Unloaded += (_, _) => Api.Mux.BroadcastEventReceived -= OnInstallEvent;
    }

    private static ScrollViewer Horizontal(FrameworkElement child) => new()
    {
        Content = child, HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
    };

    protected override void ArrangeContent(double width)
    {
        var narrow = width < 744;
        _toolbar.Padding = new(narrow ? 12 : 24, 8, narrow ? 12 : 24, 8);
        _toolbar.ColumnDefinitions[0].Width = narrow ? new(0) : new(1, GridUnitType.Star);
        _toolbar.ColumnDefinitions[3].Width = narrow ? new(1, GridUnitType.Star) : new(228);
        Grid.SetColumnSpan((FrameworkElement)_toolbar.Children[0], narrow ? 4 : 1);
        foreach (FrameworkElement control in _toolbar.Children.Skip(1)) Grid.SetRow(control, narrow ? 1 : 0);
        Scroller.Padding = new(narrow ? 16 : 32);
    }

    protected override async Task LoadAsync()
    {
        using var runner = new Misi.Native.Core.DynamicNative.DynamicRunner(Api.Rpc);
        await runner.Inventory(Token);
        _catalog = await Settings.ExtensionsAsync(Api.Mux, Token);
        Token.ThrowIfCancellationRequested();
        _canInstall = _catalog.CanManage && await ExtensionInstaller.CanInstallAsync(Api.Mux, Token);
        Token.ThrowIfCancellationRequested();
        _loaded = true;
        if (!_catalog.CanManage) Notice("当前配置无法管理扩展");
        Render();
    }

    private void Select(string filter)
    {
        if (filter is All or Official or Installed) _scope = filter;
        else _state = filter;
        Render();
        Scroller.ChangeView(null, 0, null);
    }

    private bool Includes(ExtensionBundle bundle, string filter) => filter switch
    {
        Official => bundle.Official,
        Enabled => bundle.Enabled && bundle.Availability != "missing",
        Missing => bundle.Availability == "missing",
        Disabled => !bundle.Enabled && bundle.Availability != "missing",
        Available => _catalog.CanManage && bundle.CanToggle && !bundle.Enabled,
        Installed => bundle.Availability is "installation" or "profile",
        _ => true,
    };

    private void Render()
    {
        var visible = _catalog.Bundles.Where(bundle => bundle.Visible).ToArray();
        _addButton.Visibility = _canInstall ? Visibility.Visible : Visibility.Collapsed;
        _categories.Children.Clear();
        _tabs.Children.Clear();
        _filters.Children.Clear();
        foreach (var filter in new[] { All, Official, Installed, AnyState, Enabled, Disabled, Missing, Available })
        {
            var selected = _scope == filter || _state == filter;
            var count = visible.Count(bundle => Includes(bundle, filter));
            if (filter is All or Official or Installed)
            {
                var glyph = filter switch { All => "\uE74C", Official => "\uEA18", _ => "\uE73E" };
                _tabs.Children.Add(Segment(filter, glyph, selected, () => Select(filter)));
            }
            if (filter is Enabled or Available or Installed)
            {
                var category = new Button
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Padding = new(12, 0, 12, 0), CornerRadius = new(8), BorderThickness = new(0),
                    Background = selected ? Card : null,
                };
                var line = new Grid();
                var categoryLabel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                var glyph = filter switch { Enabled => "\uE73E", Available => "\uE823", _ => "\uE8B7" };
                categoryLabel.Children.Add(new FontIcon { Glyph = glyph, Foreground = IconTone(glyph), FontSize = 14 });
                categoryLabel.Children.Add(Label(filter, 13));
                line.Children.Add(categoryLabel);
                var number = Label(count.ToString(), 12, Secondary);
                number.HorizontalAlignment = HorizontalAlignment.Right;
                Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(number, Microsoft.UI.Xaml.FontNumeralAlignment.Tabular);
                line.Children.Add(number);
                category.Content = line;
                category.Click += (_, _) => Select(filter);
                _categories.Children.Add(category);
            }
            if (filter is All or Official or Installed) continue;
            var chip = new Button
            {
                Content = filter, FontSize = 12, CornerRadius = new(18), Padding = new(12, 4, 12, 4),
                Background = selected ? Tint : Card, BorderBrush = selected ? Accent : Stroke,
                Foreground = selected ? AccentText : Secondary,
            };
            chip.Click += (_, _) => Select(filter);
            _filters.Children.Add(chip);
        }
        Results();
    }

    private void Results()
    {
        if (!_loaded) return;
        _results.Children.Clear();
        var matches = _catalog.Bundles.Where(bundle => bundle.Visible && Includes(bundle, _scope) && Includes(bundle, _state) && bundle.Matches(Search.Text))
            .OrderByDescending(bundle => bundle.CanToggle).ThenBy(bundle => bundle.Title).ToArray();
        if (matches.Length == 0)
        {
            _results.Children.Add(Label(_catalog.Bundles.Length == 0 ? "当前配置没有可显示的扩展" : "没有匹配的扩展", 14, Secondary));
            return;
        }
        foreach (var group in matches.GroupBy(bundle => bundle.Availability == "missing" ? Missing : bundle.Enabled ? Enabled : Disabled))
        {
            _results.Children.Add(Label(group.Key, 15, heading: true));
            var list = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
            list.ColumnDefinitions.Add(new());
            if (_twoColumns) list.ColumnDefinitions.Add(new());
            foreach (var bundle in group)
            {
                var index = list.Children.Count;
                var column = index % list.ColumnDefinitions.Count;
                if (column == 0) list.RowDefinitions.Add(new() { Height = GridLength.Auto });
                Add(list, Entry(bundle), column, list.RowDefinitions.Count - 1);
            }
            _results.Children.Add(Tray(list));
        }
    }

    private async Task ShowBundleAsync(ExtensionBundle bundle)
    {
        var panel = new StackPanel { Spacing = 10 };
        var header = new Grid { ColumnSpacing = 12, Background = Tint, Padding = new(12), CornerRadius = new(10) };
        header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new());
        header.Children.Add(ExtensionIconFactory.Create(bundle, Dark));
        var status = bundle.Enabled ? "已启用" : bundle.Availability == "missing" ? "未安装" : "未启用";
        Add(header, new StackPanel { Spacing = 4, Children =
        {
            Label(bundle.Name, 13, heading: true),
            Label($"{bundle.Version ?? "未提供版本"} · {status}", 12, AccentText)
        } }, 1);
        panel.Children.Add(header);
        panel.Children.Add(Label(bundle.Summary));
        try
        {
            var result = await Settings.BundleDetailAsync(bundle.Name, "zh-CN", Token);
            if (result.GetProperty("status").GetString() == "found")
            {
                var markdown = result.GetProperty("markdown").GetString() ?? "";
                var body = System.Text.RegularExpressions.Regex.Replace(markdown,
                    @"(?m)^!\[([^\]\r\n]*)\]\([^\r\n]*\)\s*$", "插图说明 · $1",
                    System.Text.RegularExpressions.RegexOptions.NonBacktracking);
                var readme = Label(body, 13);
                readme.IsTextSelectionEnabled = true;
                panel.Children.Add(readme);
            }
        }
        catch (Misi.Native.Core.Protocol.RemoteError)
        {
            panel.Children.Add(Label("暂时无法加载完整说明，已显示本机清单信息。", 12, Secondary));
        }
        Token.ThrowIfCancellationRequested();
        await new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = bundle.Title,
            Content = new ScrollViewer { Content = panel, MaxHeight = 410 }, CloseButtonText = "关闭" }.ShowAsync();
    }

    private FrameworkElement Entry(ExtensionBundle bundle)
    {
        var row = new Grid { MinHeight = 80, ColumnSpacing = 8, Background = Card, Padding = new(12), CornerRadius = new(12), BorderBrush = Stroke, BorderThickness = new(1) };
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new());
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.Children.Add(new Border
        {
            BorderBrush = Stroke, BorderThickness = new(1), Background = bundle.Enabled ? Tint : Card, CornerRadius = new(12),
            Child = ExtensionIconFactory.Create(bundle, Dark), VerticalAlignment = VerticalAlignment.Center, Width = 40, Height = 40,
        });
        var details = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        var title = new Grid { ColumnSpacing = 6, HorizontalAlignment = HorizontalAlignment.Left };
        title.ColumnDefinitions.Add(new());
        title.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        title.Children.Add(Label(bundle.Title, 14));
        if (bundle.Official)
            Add(title, new Border { Background = Tint, CornerRadius = new(4), Padding = new(6, 1, 6, 1),
                VerticalAlignment = VerticalAlignment.Center, Child = Label("官方", 12, AccentText) }, 1);
        details.Children.Add(title);
        var description = Label(bundle.Summary, 12, Secondary);
        description.MaxLines = 2;
        description.TextTrimming = TextTrimming.CharacterEllipsis;
        details.Children.Add(description);
        ToolTipService.SetToolTip(details, new TextBlock
        {
            Text = $"{bundle.Name}  {bundle.Version}\n{bundle.Summary}", TextWrapping = TextWrapping.Wrap, MaxWidth = 350,
        });
        var inspect = new Button { Content = details, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            HorizontalAlignment = HorizontalAlignment.Stretch, BorderThickness = new(0), Padding = new(4), CornerRadius = new(8),
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        AutomationProperties.SetName(inspect, "扩展详情 " + bundle.Title);
        inspect.Click += (_, _) => _ = RunAsync(() => ShowBundleAsync(bundle));
        Add(row, inspect, 1);
        var editable = _catalog.CanManage && bundle.CanToggle;
        var installable = _canInstall && bundle.CanInstall;
        if (!editable && !installable)
        {
            var state = bundle.Availability == "missing" ? Missing : bundle.Enabled ? Enabled : "只读";
            Add(row, Label(state, 12, bundle.Enabled ? Success : Secondary), 2);
            return row;
        }
        if (!editable)
        {
            var target = bundle.InstallTarget!;
            var install = new Button
            {
                Height = 32, MinWidth = 32, Content = "安装", CornerRadius = new(18), Background = Accent,
                Foreground = _onAccent, FontSize = 12, BorderThickness = new(0), Padding = new(12, 4, 12, 4),
            };
            var installHint = "安装" + bundle.Title;
            AutomationProperties.SetName(install, installHint);
            ToolTipService.SetToolTip(install, installHint);
            install.Click += async (_, _) =>
                await StartInstallAsync(target.Spec, !target.Spec.StartsWith("link:"));
            Add(row, install, 2);
            return row;
        }
        var action = new Button
        {
            Height = 32, MinWidth = 32,
            Content = bundle.Enabled ? "已开启" : "启用",
            CornerRadius = new(18), Background = bundle.Enabled ? Muted : Surface, FontSize = 12,
            BorderBrush = Stroke, Foreground = bundle.Enabled ? Success : Secondary, Padding = new(9, 4, 9, 4),
        };
        var hint = (bundle.Enabled ? "关闭" : "启用") + bundle.Title;
        AutomationProperties.SetName(action, hint);
        ToolTipService.SetToolTip(action, hint);
        action.Click += async (_, _) => await RunAsync(async () =>
        {
            var outcome = await Settings.SetExtensionAsync(Api.Mux, bundle, !bundle.Enabled, Token);
            await LoadAsync();
            Notice(outcome switch
            {
                "applied" => bundle.Enabled ? "已关闭扩展" : "已开启扩展",
                "restart-required" => "设置已保存，重启应用后生效",
                "overridden" => "更改已被其他配置覆盖",
                _ => "未能应用更改，请检查扩展状态",
            }, outcome is not ("applied" or "restart-required"));
        });
        Add(row, action, 2);
        return row;
    }

    private async Task ShowAddExtensionDialogAsync()
    {
        if (_installing) { Notice("请等待当前安装结束"); return; }
        var input = new TextBox
        {
            PlaceholderText = "npm 包名、Git 地址、tarball 地址或本机目录", FontSize = 13, CornerRadius = new(8), MinWidth = 0,
        };
        AutomationProperties.SetName(input, "扩展安装地址");
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, RequestedTheme = ActualTheme, Title = "添加扩展",
            Content = new StackPanel
            {
                Spacing = 8, Children =
                {
                    new TextBlock
                    {
                        Text = "输入要安装的扩展包名或来源地址。安装会经由当前 Host 的扩展管理软件源读取并接入配置。",
                        TextWrapping = TextWrapping.Wrap, Foreground = Secondary, FontSize = 12,
                    },
                    input,
                },
            },
            PrimaryButtonText = "安装", CloseButtonText = "取消",
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        var spec = input.Text.Trim();
        if (spec.Length == 0) { Notice("请输入要安装的扩展包名或来源地址", true); return; }
        await StartInstallAsync(spec, false);
    }

    private async Task StartInstallAsync(string spec, bool saveExact, string[]? approvedBuilds = null)
    {
        if (_installing) return;
        _installing = true;
        _lastSpec = spec;
        _lastSaveExact = saveExact;
        _pendingBuilds = null;
        var requestId = Guid.NewGuid().ToString("N");
        _activeRequestId = requestId;
        _installFrame.Visibility = Visibility.Visible;
        _installTitle.Text = $"安装扩展 · {spec}";
        _installStatus.Text = "正在检查安装来源…";
        _installLog.Text = "";
        _installRetry.Content = "重试";
        _installRetry.Visibility = Visibility.Collapsed;
        _installStop.Visibility = Visibility.Visible;
        Notice("");
        try
        {
            using var inspectionToken = CancellationTokenSource.CreateLinkedTokenSource(Token);
            _inspection = inspectionToken;
            var inspection = await _installs.InspectAsync(spec, inspectionToken.Token);
            inspectionToken.Token.ThrowIfCancellationRequested();
            _inspection = null;
            if (_activeRequestId != requestId) return;
            if (!inspection.Accepted)
            {
                _installRetry.Visibility = Visibility.Visible;
                _installStatus.Text = ExtensionInstallText.Refusal(inspection);
                return;
            }
            _installTitle.Text = $"安装扩展 · {inspection.Name ?? spec}";
            _installStatus.Text = "正在安装…";
            ExtensionChangeResult? change;
            try
            {
                change = await _installs.InstallAsync(spec, requestId, Token, enabled: true, saveExact: saveExact,
                    approvedBuilds: approvedBuilds);
            }
            catch (Exception error) when (!Token.IsCancellationRequested &&
                error is HttpRequestException or OperationCanceledException)
            {
                _installStatus.Text = "连接中断，正在核对安装结果…";
                change = await _installs.WaitForInstallAsync(requestId, Token);
            }
            if (_activeRequestId != requestId) return;
            _activeRequestId = null;
            _installStop.Visibility = Visibility.Collapsed;
            if (change is null)
            {
                _installStatus.Text = "无法确认安装结果，请刷新扩展列表";
                return;
            }
            await SettleInstallAsync(change, spec);
        }
        catch (OperationCanceledException) when (_inspection?.IsCancellationRequested == true || Token.IsCancellationRequested)
        {
            if (!Token.IsCancellationRequested) _installStatus.Text = "已停止检查，未开始安装";
        }
        catch (RemoteError error) when (!Token.IsCancellationRequested)
        {
            _installRetry.Visibility = Visibility.Visible;
            _installStatus.Text = $"安装失败：{error.Message}";
        }
        catch (Exception)
        {
            if (!Token.IsCancellationRequested) _installStatus.Text = "无法确认安装结果，请刷新扩展列表";
        }
        finally
        {
            _inspection = null;
            _activeRequestId = null;
            _installing = false;
            _installStop.Visibility = Visibility.Collapsed;
        }
    }

    private async Task SettleInstallAsync(ExtensionChangeResult change, string spec)
    {
        if (change.Application is "applied" or "restart-required" or "overridden")
        {
            await LoadAsync();
            _installStatus.Text = ExtensionInstallText.Applied(change, spec);
            _installRetry.Visibility = Visibility.Collapsed;
            return;
        }
        if (change.Application == "cancelled")
        {
            await LoadAsync();
            _installStatus.Text = "已停止安装，配置已还原";
            _installRetry.Visibility = Visibility.Collapsed;
            return;
        }
        _installStatus.Text = ExtensionInstallText.Failure(change);
        _installRetry.Visibility = Visibility.Visible;
        if (ExtensionInstallText.NeedsBuildApproval(change))
        {
            _pendingBuilds = change.PendingBuilds;
            _installRetry.Content = "允许脚本并重试";
            _installStatus.Text += $"；这些包脚本等待允许：{ExtensionInstallText.Pending(change)}";
        }
    }

    private async Task StopInstallAsync(string requestId)
    {
        if (_inspection != null)
        {
            _inspection.Cancel();
            return;
        }
        try
        {
            var status = await _installs.CancelInstallAsync(requestId, Token);
            if (_activeRequestId != requestId) return;
            if (status == "too-late") _installStatus.Text = "扩展正在应用，无法停止";
            else if (status == "cancelled") _installStatus.Text = "正在停止安装…";
            else if (_installing) _installStatus.Text = "安装已不在运行";
        }
        catch (Exception)
        {
            if (_activeRequestId == requestId && !Token.IsCancellationRequested)
                _installStatus.Text = "无法停止安装，请稍后刷新确认";
        }
    }

    private void OnInstallEvent(string name, System.Text.Json.JsonElement args)
    {
        if (name is not ("plugin-manager/install-state" or "plugin-manager/install-log")) return;
        if (name == "plugin-manager/install-state")
        {
            var progress = ExtensionInstaller.ReadProgress(name, args);
            if (progress is null || progress.RequestId != _activeRequestId) return;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (progress.RequestId != _activeRequestId) return;
                _installStatus.Text = progress.Phase switch
                {
                    "installing" when progress.Index is long index && progress.Total is long total && total > 0
                        => $"正在安装（第 {index}/{total} 个软件源）…",
                    "installing" => "正在安装…",
                    "applying" => "正在应用扩展…",
                    "cancelling" => "正在停止安装…",
                    _ => "正在安装…",
                };
            });
            return;
        }
        var text = ExtensionInstaller.ReadLogText(name, args);
        if (string.IsNullOrWhiteSpace(text)) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_activeRequestId is null) return;
            _installLog.Text = text!;
        });
    }
}
