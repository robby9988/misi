using Misi.Native.Core.Experience;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Misi.Native.Core.SettingsParity;

namespace Misi.Native.App;

/// <summary>Fields, provider directory and key management rendering of SettingsParityView.</summary>
internal sealed partial class SettingsParityView
{
    private void RenderFields(string query, Func<string, bool> match)
    {
        if (_document is null) return;
        _content.Children.Add(Heading(query.Length > 0 ? "搜索结果" : "设置字段"));
        var groups = _document.Namespaces.Where(ns => match(ns.Ns) ||
            ns.Value.ValueKind == JsonValueKind.Object && ns.Value.EnumerateObject().Any(p => match(p.Name))).ToArray();
        if (groups.Length > 0) _content.Children.Add(NamespaceEditor(groups, _document.Writable));
        var rendered = 0;
        foreach (var (section, fields) in SettingsParityCatalog.Groups)
        {
            var matched = fields.Where(field => match(field.Title) || match(field.Field) || match(field.Description)
                || match(field.Ns)).ToArray();
            if (matched.Length == 0) continue;
            _content.Children.Add(GroupTitle(section));
            var rows = new List<FrameworkElement>();
            foreach (var (ns, field, title, description, kind) in matched)
            {
                var view = _document.Namespace(ns);
                if (view is null)
                {
                    rows.Add(GapCard(title, $"后端未挂载 {ns} 命名空间，无法读取或写入该字段"));
                    rendered++;
                    continue;
                }
                rows.Add(FieldCard(view, field, title, description, kind));
                rendered++;
            }
            _content.Children.Add(SettingsCard(rows.ToArray()));
        }
        _content.Children.Add(DocumentCard(_document));
        if (rendered == 0 && groups.Length == 0)
            _content.Children.Add(EmptyStateCard("\uE721", "没有匹配的设置", $"没有找到包含“{query}”的设置字段。", "清除搜索", () => { _filter.Text = ""; }));
    }

    private FrameworkElement NamespaceEditor(NamespaceView[] groups, bool writable)
    {
        var group = new ComboBox { Header = "高级设置", PlaceholderText = "选择配置组",
            ItemsSource = groups.Select(g => g.Ns).Order().ToArray(), HorizontalAlignment = HorizontalAlignment.Stretch };
        var field = new ComboBox { PlaceholderText = "选择字段", HorizontalAlignment = HorizontalAlignment.Stretch };
        var input = new TextBox { Header = "字段值（JSON）", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            MaxHeight = 180, IsEnabled = false };
        var save = NativeStyles.ApplyPrimary(new Button { Content = "应用修改", IsEnabled = false, CornerRadius = new(8) });
        var reset = NativeStyles.ApplyDangerOutline(new Button { Content = AppStrings.Current[AppStringKeys.NativeResetThisGroup], IsEnabled = false, CornerRadius = new(8) });
        NamespaceView? current = null;
        group.SelectionChanged += (_, _) =>
        {
            current = groups.FirstOrDefault(g => g.Ns == group.SelectedItem as string);
            reset.IsEnabled = writable && current is { HasUser: true, Secrets.Length: 0 };
            input.Text = "";
            save.IsEnabled = input.IsEnabled = false;
            if (current == null || current.Value.ValueKind != JsonValueKind.Object) { field.ItemsSource = null; return; }
            field.ItemsSource = current.Value.EnumerateObject().Select(p => p.Name)
                .Where(name => !current.Secrets.Any(s => s.Path.Length == 0 || s.Path[0] == name)).Order().ToArray();
        };
        field.SelectionChanged += (_, _) =>
        {
            var name = field.SelectedItem as string;
            input.Text = name != null && current != null ? current.Field(name).GetRawText() : "";
            save.IsEnabled = input.IsEnabled = writable && name != null;
        };
        save.Click += async (_, _) =>
        {
            if (current == null || field.SelectedItem is not string name) return;
            JsonElement value;
            try { value = JsonSerializer.Deserialize<JsonElement>(input.Text); }
            catch (JsonException) { Notice("字段值需要符合 JSON 格式"); return; }
            var target = current;
            var dialog = new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = ActualTheme,
                Title = "应用修改", Content = $"更新 {target.Ns} 的 {name} 字段？",
                PrimaryButtonText = "保存", CloseButtonText = "取消" };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                await SaveFieldAsync(target, name, value);
        };
        reset.Click += async (_, _) =>
        {
            if (current is not { HasUser: true, Secrets.Length: 0 } target || !writable) return;
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot, RequestedTheme = ActualTheme,
                Title = AppStrings.Current[AppStringKeys.NativeResetThisGroup],
                Content = AppStrings.Current.Format(AppStringKeys.NativeClearAllCustomSettingsIn, target.Ns),
                PrimaryButtonText = AppStrings.Current[AppStringKeys.NativeResetDefaults], CloseButtonText = AppStrings.Current[AppStringKeys.NativeCancel],
                DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            await RunAsync(async () =>
            {
                await _client.ReplaceAsync(target.Ns, new Dictionary<string, JsonElement>(), target.Revision, Token);
                _document = await _client.DescribeAsync(Token);
                var updated = _document.Namespace(target.Ns) ?? throw new InvalidDataException();
                if (updated.User.ValueKind == JsonValueKind.Object && updated.User.EnumerateObject().Any())
                    throw new InvalidDataException();
                await FinishSaveAsync(updated);
            });
        };
        return new Expander { Header = AppStrings.Current[AppStringKeys.NativeEditByGroup], Content = SettingsCard(group, field, input, save, reset),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    }

    private FrameworkElement GroupTitle(string text)
    {
        var title = Label(text, 16, Primary, true);
        title.Margin = new(2, 10, 0, 0);
        return title;
    }

    private FrameworkElement GapCard(string title, string reason)
    {
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(Label(title, 14));
        var note = Label(reason, 12, AccentText);
        note.TextWrapping = TextWrapping.Wrap;
        panel.Children.Add(note);
        var card = new Border
        {
            Background = Muted, BorderBrush = Stroke, BorderThickness = new(1), CornerRadius = new(10),
            Padding = new(14, 12, 14, 12), Child = panel, Opacity = 0.85,
        };
        AutomationProperties.SetName(card, $"{title}（不可用）");
        return card;
    }

    private FrameworkElement FieldCard(NamespaceView view, string field, string title, string description, string kind)
    {
        if (kind.StartsWith("enum:", StringComparison.Ordinal))
        {
            var options = kind["enum:".Length..].Split('|');
            return Row(title, description, EnumEditor(view, field, title, options));
        }
        if (kind.StartsWith("int:", StringComparison.Ordinal))
        {
            var bounds = kind["int:".Length..].Split('|');
            var min = int.Parse(bounds[0]);
            var max = bounds.Length > 1 ? int.Parse(bounds[1]) : int.MaxValue;
            return Row(title, description, IntEditor(view, field, title, min, max));
        }
        if (kind == "bool") return Row(title, description, BoolEditor(view, field, title));
        if (kind == "credential") return Row(title, description, TextEditor(view, field, title, true));
        if (kind == "permission") return _permissions is { } catalog
            ? PermissionCard(catalog)
            : GapCard(title, "后端未提供 permissionPresets/catalog，无法列出可选项");
        return Row(title, description, TextEditor(view, field, title, false));
    }

    private FrameworkElement EnumEditor(NamespaceView view, string field, string title, string[] options)
    {
        var current = view.Field(field).ValueKind == JsonValueKind.String ? view.Field(field).GetString() : null;
        var picker = new ComboBox
        {
            ItemsSource = options.Select(value => value switch
            {
                "system" => "跟随系统", "light" => "浅色", "dark" => "深色",
                "enabled" => "开启", "disabled" or "off" => "关闭",
                "low" => "低", "high" => "高", "max" => "最高", "auto" => "自动",
                "account" => "账户", "api-key" => "API 密钥", _ => value,
            }).ToArray(), Width = 160, IsEnabled = _document?.Writable == true,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        AutomationProperties.SetName(picker, title);
        var selectedIndex = Array.IndexOf(options, current);
        picker.SelectedIndex = selectedIndex;
        picker.SelectionChanged += async (_, _) =>
        {
            if (picker.SelectedIndex < 0 || picker.SelectedIndex == selectedIndex) return;
            await SaveFieldAsync(view, field, JsonSerializer.SerializeToElement(options[picker.SelectedIndex]));
        };
        return picker;
    }

    private FrameworkElement IntEditor(NamespaceView view, string field, string title, int min, int max)
    {
        var current = view.Field(field).ValueKind == JsonValueKind.Number ? view.Field(field).GetInt32() : min;
        var input = new TextBox { Text = current.ToString(), Width = 96, IsEnabled = _document?.Writable == true };
        AutomationProperties.SetName(input, title);
        var save = NativeStyles.ApplyPrimary(new Button { Content = "保存", IsEnabled = false, Width = 68, CornerRadius = new(8) });
        input.TextChanged += (_, _) => save.IsEnabled = _document?.Writable == true
            && input.Text != current.ToString()
            && int.TryParse(input.Text, out var candidate) && candidate >= min && candidate <= max;
        save.Click += async (_, _) =>
        {
            if (!int.TryParse(input.Text, out var value)) return;
            await SaveFieldAsync(view, field, JsonSerializer.SerializeToElement(value));
        };
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        panel.Children.Add(input);
        panel.Children.Add(save);
        return panel;
    }

    private FrameworkElement BoolEditor(NamespaceView view, string field, string title)
    {
        var current = view.Field(field).ValueKind == JsonValueKind.True;
        var toggle = new ToggleSwitch
        {
            IsOn = current, IsEnabled = _document?.Writable == true,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, -2, -4, -6),
        };
        AutomationProperties.SetName(toggle, title);
        toggle.Toggled += async (_, _) =>
        {
            if (toggle.IsOn == (current == true)) return;
            await SaveFieldAsync(view, field, JsonSerializer.SerializeToElement(toggle.IsOn));
        };
        return toggle;
    }

    private FrameworkElement TextEditor(NamespaceView view, string field, string title, bool credential)
    {
        var current = view.Field(field).ValueKind == JsonValueKind.String ? view.Field(field).GetString() ?? "" : "";
        var input = new TextBox
        {
            Text = credential ? "" : current, PlaceholderText = credential ? "环境变量名" : current.Length > 0 ? current : "默认",
            Width = 200, IsEnabled = _document?.Writable == true,
        };
        AutomationProperties.SetName(input, title);
        var save = NativeStyles.ApplyPrimary(new Button { Content = "保存", IsEnabled = false, Width = 68, CornerRadius = new(8) });
        input.TextChanged += (_, _) => save.IsEnabled = _document?.Writable == true && input.Text != current;
        save.Click += async (_, _) => await SaveFieldAsync(view, field, JsonSerializer.SerializeToElement(input.Text));
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        panel.Children.Add(input);
        panel.Children.Add(save);
        return panel;
    }

    private FrameworkElement PermissionCard(PermissionCatalogView catalog)
    {
        var picker = new ComboBox
        {
            Width = 200, IsEnabled = _document?.Writable == true, HorizontalAlignment = HorizontalAlignment.Right,
        };
        AutomationProperties.SetName(picker, "新会话默认权限");
        picker.ItemsSource = catalog.DefaultOptions.Select(option => option.Name).ToArray();
        var index = Array.FindIndex(catalog.DefaultOptions, option => option.Value == catalog.DefaultPreset);
        picker.SelectedIndex = index;
        var view = _document?.Namespace("permission");
        picker.SelectionChanged += async (_, _) =>
        {
            if (picker.SelectedIndex < 0 || picker.SelectedIndex == index || view is null) return;
            await SaveFieldAsync(view, "defaultPreset",
                JsonSerializer.SerializeToElement(catalog.DefaultOptions[picker.SelectedIndex].Value));
        };
        return Row("新会话默认权限", "未来会话启动时的权限预设", picker);
    }

    private FrameworkElement DocumentCard(SettingsDocumentView document)
    {
        var revision = document.Namespaces.Length > 0
            ? document.Namespaces.Max(item => item.Revision) : 0;
        var open = NativeStyles.ApplySecondary(new Button { Content = AppStrings.Current[AppStringKeys.NativeOpenSettingsFileInLocalEditor] });
        open.Click += (_, _) => _ = RunAsync(() => _client.OpenDocumentAsync(Token));
        return SettingsCard(
            Label("设置状态", 13, heading: true),
            Label(document.HasDocument
                ? $"共 {document.Namespaces.Length} 组设置，{(document.Writable ? "可编辑" : "只读")}，最新修订 {revision}"
                : AppStrings.Current[AppStringKeys.NativeUsingDefaults], 12, Secondary), open);
    }

    private Task SaveFieldAsync(NamespaceView view, string field, JsonElement value) => RunAsync(async () =>
    {
        var patch = new Dictionary<string, JsonElement>(StringComparer.Ordinal) { [field] = value };
        var updated = await _client.UpdateAsync(view.Ns, patch, view.Revision, Token);
        Token.ThrowIfCancellationRequested();
        if (_document is { } document)
        {
            _document = new SettingsDocumentView(document.Writable, document.HasDocument,
                document.Namespaces.Select(item => item.Ns == updated.Ns ? updated : item).ToArray());
        }
        await FinishSaveAsync(updated);
    });

    private async Task FinishSaveAsync(NamespaceView view)
    {
        if (view.Ns == "ui-theme")
            _applyAppearance(await Settings.AppearanceAsync(Token));
        if (view.Ns == "permission") _permissions = await _client.PermissionCatalogAsync(Token);
        Notice("设置已保存");
        Render();
    }

    private void RenderProviders(string query, Func<string, bool> match)
    {
        _content.Children.Add(Heading("模型供应商"));
        if (query.Length == 0 || match("API 密钥") || _credentials.Any(item => match(item.Reference)))
            RenderKeys();
        var prices = NativeStyles.ApplySecondary(new Button { Content = "比较模型费率", CornerRadius = new(8) });
        prices.Click += (_, _) => _ = RunAsync(CompareRatesAsync);
        _content.Children.Add(Row("用量预算", "查看本机计价目录中的基础费率", prices));
        var rows = _configurable.Where(item => match(item.DisplayName) || match(item.Provider)
            || match(item.SettingsNs)).ToArray();
        if (rows.Length == 0 && query.Length == 0) rows = _configurable;
        if (rows.Length == 0)
            _content.Children.Add(EmptyStateCard("\uE7F1", query.Length > 0 ? "没有匹配的模型供应商" : "后端未声明可配置供应商",
                query.Length > 0 ? $"没有找到匹配“{query}”的供应商。" : "请检查宿主配置文件中的模型提供方声明。",
                query.Length > 0 ? "清除搜索" : null, query.Length > 0 ? () => { _filter.Text = ""; } : null));
        else
        {
            var providerList = new StackPanel { Spacing = 8 };
            foreach (var item in rows) providerList.Children.Add(ProviderCard(item));
            _content.Children.Add(providerList);
        }
        var registered = _providers.Where(item => match(item.Name) || match(item.Id)).ToArray();
        if (registered.Length > 0 || query.Length > 0)
        {
            _content.Children.Add(GroupTitle("已注册路由"));
            if (registered.Length == 0) _content.Children.Add(EmptyStateCard("\uE721", "没有匹配的路由", "清空搜索词以查看全部已注册模型路由。", "清除搜索", () => { _filter.Text = ""; }));
            else
            {
                var routeList = new StackPanel { Spacing = 8 };
                foreach (var provider in registered)
                {
                    routeList.Children.Add(SettingsCard(
                        Label(provider.Name, 14, Primary, heading: true),
                        Label($"路由 {provider.Id}", 12, MutedText)));
                }
                _content.Children.Add(routeList);
            }
        }
    }

    private FrameworkElement ProviderCard(LlmConfigurableProviderInfo item)
    {
        var active = _providers.Any(provider => provider.Id == item.Provider);
        var lines = new List<FrameworkElement>
        {
            new Grid
            {
                ColumnSpacing = 8,
                ColumnDefinitions = { new(), new() { Width = GridLength.Auto } },
                Children =
                {
                    Label(item.DisplayName, 14),
                    ProviderBadge(active ? "已启用" : "未启用", active ? Success : Secondary, 1, 0),
                },
            },
            Label($"路由 {item.Provider} · 设置命名空间 {item.SettingsNs}", 12, Secondary),
        };
        var discover = NativeStyles.ApplySecondary(new Button { Content = "查看模型", CornerRadius = new(8) });
        AutomationProperties.SetName(discover, "查看模型 " + item.DisplayName);
        discover.Click += (_, _) => _ = RunAsync(() => DiscoverAsync(item));
        lines.Add(discover);
        var info = new StackPanel { Spacing = 6 };
        lines.Add(new Expander { Header = "连接信息", Content = info, HorizontalAlignment = HorizontalAlignment.Stretch });
        if (item.DefaultBaseURL is { Length: > 0 } url) info.Children.Add(Label($"默认端点 {url}", 12, Secondary));
        if (item.BaseURLEnv.Length > 0) info.Children.Add(Label($"端点环境变量 {string.Join(", ", item.BaseURLEnv)}", 12, Secondary));
        if (item.NativeAuthEnv.Length > 0)
            info.Children.Add(Label($"认证环境变量 {string.Join(", ", item.NativeAuthEnv)}", 12, Secondary));
        if (item.SupportsOAuth) info.Children.Add(Label("支持 OAuth 登录", 12, Secondary));
        if (item.Error is { Length: > 0 } error) lines.Add(Label($"配置诊断：{error}", 12, AccentText));
        if (!active && item.Declared == true)
        {
            lines.Add(Label("该路由仅由配置声明，配置其命名空间后启用", 12, Secondary));
        }
        return SettingsCard(lines.ToArray());
    }

    private FrameworkElement ProviderBadge(string text, Brush color, int column, int row)
    {
        var tag = new Border
        {
            Background = Tint, CornerRadius = new(4), Padding = new(6, 1, 6, 1),
            Child = Label(text, 11, color),
        };
        Grid.SetColumn(tag, column);
        Grid.SetRow(tag, row);
        return tag;
    }

    private void RenderKeys()
    {
        var keys = new StackPanel { Spacing = 8 };
        foreach (var credential in _credentials) keys.Children.Add(KeyCard(credential));
        var panel = new Expander
        {
            Header = "API 密钥", IsExpanded = _keysExpanded || _filter.Text.Trim().Length > 0,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = keys,
        };
        panel.Expanding += (_, _) => _keysExpanded = true;
        panel.Collapsed += (_, _) => _keysExpanded = false;
        _content.Children.Add(panel);
    }

    private FrameworkElement KeyCard(CredentialInfo credential)
    {
        var key = new PasswordBox
        {
            PlaceholderText = credential.Configured ? "已配置，输入新密钥可替换" : "输入 API 密钥",
            PasswordRevealMode = PasswordRevealMode.Hidden, IsEnabled = credential.Writable,
            HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 0,
        };
        AutomationProperties.SetName(key, $"{credential.Reference} 密钥");
        var save = NativeStyles.ApplyPrimary(new Button { Content = "保存", IsEnabled = false, Width = 68, CornerRadius = new(8) });
        key.PasswordChanged += (_, _) => save.IsEnabled = credential.Writable && key.Password.Length > 0;
        save.Click += async (_, _) => await RunAsync(async () =>
        {
            await _client.SetCredentialAsync(credential.Reference, key.Password.Trim(), Token);
            Token.ThrowIfCancellationRequested();
            key.Password = "";
            await ReloadCredentialsAsync();
            Notice($"已保存 {credential.Reference}");
            Render();
        });
        var remove = NativeStyles.ApplyDangerOutline(new Button
        {
            Content = "移除", IsEnabled = credential.Configured && credential.Writable, Width = 68,
            CornerRadius = new(8),
        });
        remove.Click += async (_, _) => await RunAsync(async () =>
        {
            var confirm = new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = ActualTheme,
                Title = "移除密钥", Content = $"移除 {credential.Reference}？使用它的供应商可能无法连接。",
                PrimaryButtonText = "移除", CloseButtonText = "取消" };
            if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
            key.Password = "";
            await _client.UnsetCredentialAsync(credential.Reference, Token);
            Token.ThrowIfCancellationRequested();
            await ReloadCredentialsAsync();
            Notice($"已移除 {credential.Reference}");
            Render();
        });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        actions.Children.Add(save);
        actions.Children.Add(remove);
        var source = credential.Source is { Length: > 0 } origin ? $"（来源 {origin}）" : "";
        return SettingsCard(
            Label(credential.Reference, 14),
            Label(credential.Configured ? $"已配置{source}" : "未配置", 12, credential.Configured ? Success : Secondary),
            credential.Writable ? key : Label("当前密钥为只读", 12, AccentText),
            actions,
            MaskedLine(credential));
    }

    private FrameworkElement MaskedLine(CredentialInfo credential) =>
        credential.Masked is { Length: > 0 } masked ? Label($"掩码 {masked}", 12, Secondary) : new Border();

    private async Task ReloadCredentialsAsync()
    {
        if (_document is null) return;
        _credentials = [await ReadDeepSeekKeyAsync()];
        Token.ThrowIfCancellationRequested();
    }
}
