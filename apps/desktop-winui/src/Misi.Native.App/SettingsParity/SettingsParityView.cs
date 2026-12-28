using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Misi.Native.Core.SettingsParity;
using Misi.Native.Core.Protocol;

namespace Misi.Native.App;

/// <summary>
/// Workspace page for the settings parity module: provider directory, keys,
/// editable host settings fields, permission defaults, and backend gaps.
/// Every row writes through the real wire methods; a field the mounted host
/// does not expose renders as an explicit gap, never a placeholder value.
/// </summary>
internal sealed partial class SettingsParityView : PreferenceSurface
{
    private const string DirectorySection = "providers", KeysSection = "keys", FieldsSection = "fields";

    private readonly SettingsParityClient _client;
    private readonly Action<Appearance>? _applyAppearance;
    private readonly StackPanel _groups = new() { Spacing = 2 };
    private readonly StackPanel _content = new() { Spacing = 12 };
    private SettingsDocumentView? _document;
    private LlmProviderInfo[] _providers = [];
    private LlmConfigurableProviderInfo[] _configurable = [];
    private PermissionCatalogView? _permissions;
    private CredentialInfo[] _credentials = [];
    private string _selected = FieldsSection;
    private bool _selecting;

    public SettingsParityView(DshApiClient api, Action close, Action<Appearance>? applyAppearance)
        : base(api, 226, "搜索设置项、供应商或密钥")
    {
        _applyAppearance = applyAppearance;
        _client = new SettingsParityClient(api.Rpc);

        Sidebar.Children.Add(Nav("返回工作区", "\uE72B", close));
        var searchRow = new Grid { Margin = new(0, 11, 0, 0) };
        Search.Padding = new(32, 5, 8, 5);
        searchRow.Children.Add(Search);
        searchRow.Children.Add(new FontIcon
        {
            Glyph = "\uE721", FontSize = 14, Foreground = Secondary, HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new(12, 0, 0, 0), IsHitTestVisible = false,
        });
        Sidebar.Children.Add(searchRow);
        Sidebar.Children.Add(_groups);
        var picker = new ComboBox
        {
            ItemsSource = new[] { "设置字段", "模型供应商", "API 密钥" }, SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch, Visibility = Visibility.Collapsed,
        };
        AutomationProperties.SetName(picker, "设置分组");
        Sidebar.Children.Add(picker);
        picker.SelectionChanged += (_, _) =>
        {
            if (_selecting || picker.SelectedIndex < 0) return;
            Select(picker.SelectedIndex == 1 ? DirectorySection : picker.SelectedIndex == 2 ? KeysSection : FieldsSection);
        };
        SizeChanged += (_, _) =>
        {
            picker.Visibility = Compact ? Visibility.Visible : Visibility.Collapsed;
            _groups.Visibility = Compact ? Visibility.Collapsed : Visibility.Visible;
            if (Compact) picker.SelectedIndex = _selected switch
            {
                DirectorySection => 1, KeysSection => 2, _ => 0,
            };
        };
        Search.TextChanged += (_, _) => { if (!_selecting) Render(); };
        _content.MaxWidth = 860;
        Body.Children.Add(_content);
        Loaded += (_, _) => Api.Mux.BroadcastEventReceived += OnSettingsChanged;
        Unloaded += (_, _) => Api.Mux.BroadcastEventReceived -= OnSettingsChanged;
        Render();
    }

    /// <summary>Re-read writable document state when the host broadcasts a settings revision.</summary>
    private void OnSettingsChanged(string name, JsonElement args)
    {
        if (name != "settings/document-updated") return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (Busy || Token.IsCancellationRequested) return;
            _ = RunAsync(LoadAsync);
        });
    }

    protected override void ArrangeContent(double width)
    {
        var padding = width < 580 ? 12 : 40;
        Scroller.Padding = new(padding, width < 580 ? 20 : 48, padding, 24);
    }

    protected override async Task LoadAsync()
    {
        _document = await _client.DescribeAsync(Token);
        Token.ThrowIfCancellationRequested();
        if (_applyAppearance is not null && _document.Namespace("ui-theme") is { } theme
            && theme.Field("preference").ValueKind == JsonValueKind.String)
        {
            _applyAppearance(new(theme.Field("preference").GetString()!,
                theme.Field("fontSize").ValueKind == JsonValueKind.Number ? theme.Field("fontSize").GetInt32() : 14,
                theme.Revision, _document.Writable));
        }
        _providers = await _client.ListProvidersAsync(Token);
        Token.ThrowIfCancellationRequested();
        _configurable = await _client.ListConfigurableProvidersAsync(Token);
        Token.ThrowIfCancellationRequested();
        _credentials = [await ReadDeepSeekKeyAsync()];
        try
        {
            _permissions = await _client.PermissionCatalogAsync(Token);
        }
        catch (RemoteError)
        {
            _permissions = null;
        }
        if (!_document.Writable) Notice("当前配置为只读");
        if (!_document.HasDocument) Notice("后端未提供设置文档");
        Render();
    }

    private async Task<CredentialInfo> ReadDeepSeekKeyAsync()
    {
        var reference = SettingsParityCatalog.DeepSeekKeyRef;
        if (_document?.Namespace(SettingsParityCatalog.DeepSeekNs)?.Field("apiKeyEnv") is { ValueKind: JsonValueKind.String } env
            && env.GetString() is { Length: > 0 } named)
        {
            reference = named;
        }
        var described = await _client.CredentialsAsync([reference], Token);
        Token.ThrowIfCancellationRequested();
        return described.TryGetValue(reference, out var info)
            ? info : new(reference, false, false, null, null);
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
        _groups.Children.Clear();
        _content.Children.Clear();
        void Item(string label, string glyph, string target, bool active) =>
            _groups.Children.Add(Nav(label, glyph, () => Select(target), active));
        Item("设置字段", "\uE713", FieldsSection, _selected == FieldsSection);
        Item("模型供应商", "\uE7F1", DirectorySection, _selected == DirectorySection);
        Item("API 密钥", "\uE72E", KeysSection, _selected == KeysSection);

        var query = Search.Text.Trim();
        bool Match(string text) => text.Contains(query, StringComparison.OrdinalIgnoreCase);
        if (_selected == FieldsSection) RenderFields(query, Match);
        if (_selected == DirectorySection) RenderProviders(query, Match);
        if (_selected == KeysSection) RenderKeys(query, Match);
    }

    private FrameworkElement Heading(string text)
    {
        var title = Label(text, 18, heading: true);
        title.Margin = new(0, 4, 0, 0);
        return title;
    }

    private FrameworkElement SettingsCard(params FrameworkElement[] children)
    {
        var panel = new StackPanel { Spacing = 8, Padding = new(16) };
        foreach (var child in children) panel.Children.Add(child);
        return new Border
        {
            Background = Card, BorderBrush = Stroke, BorderThickness = new(1), CornerRadius = new(12), Child = panel,
        };
    }

    private FrameworkElement Row(string title, string description, FrameworkElement control)
    {
        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 4 };
        grid.ColumnDefinitions.Add(new());
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(Label(title, 14));
        text.Children.Add(Label(description, 12, Secondary));
        Add(grid, text, 0, 0);
        void Position(double width)
        {
            var stacked = width < 540;
            Grid.SetRow(control, stacked ? 1 : 0);
            Grid.SetColumn(control, stacked ? 0 : 1);
            Grid.SetColumnSpan(text, stacked ? 2 : 1);
            Grid.SetColumnSpan(control, stacked ? 2 : 1);
        }
        Position(ActualWidth);
        grid.SizeChanged += (_, args) => Position(args.NewSize.Width);
        grid.Children.Add(control);
        return grid;
    }
}
