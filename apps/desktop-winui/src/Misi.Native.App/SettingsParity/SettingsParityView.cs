using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Misi.Native.Core.SettingsParity;
using Misi.Native.Core.Protocol;

namespace Misi.Native.App;

/// <summary>Model and advanced controls embedded in the shared settings surface.</summary>
internal sealed partial class SettingsParityView : PreferenceSurface
{
    private readonly SettingsParityClient _client;
    private readonly Action<Appearance> _applyAppearance;
    private readonly StackPanel _content = new() { Spacing = 12 };
    private SettingsDocumentView? _document;
    private LlmProviderInfo[] _providers = [];
    private LlmConfigurableProviderInfo[] _configurable = [];
    private PermissionCatalogView? _permissions;
    private CredentialInfo[] _credentials = [];
    private readonly bool _advanced;
    private readonly TextBox _filter;
    private bool _keysExpanded;

    internal SettingsParityView(DshApiClient api, Action<Appearance> applyAppearance,
        ScrollViewer scroller, TextBox filter, bool advanced, bool expandKeys)
        : base(api, 0, "", scroller)
    {
        _applyAppearance = applyAppearance;
        _client = new SettingsParityClient(api.Rpc);
        _filter = filter;
        _advanced = advanced;
        _keysExpanded = expandKeys;
        Body.Children.Add(_content);
        Loaded += async (_, _) =>
        {
            Api.Mux.BroadcastEventReceived += OnSettingsChanged;
            _filter.TextChanged += FilterChanged;
            await RefreshAsync();
        };
        Unloaded += (_, _) =>
        {
            Api.Mux.BroadcastEventReceived -= OnSettingsChanged;
            _filter.TextChanged -= FilterChanged;
        };
    }

    private void FilterChanged(object sender, TextChangedEventArgs args)
    {
        Render();
        Scroller.ChangeView(null, 0, null, true);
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

    protected override async Task LoadAsync()
    {
        _document = await _client.DescribeAsync(Token);
        Token.ThrowIfCancellationRequested();
        if (_document.Namespace("ui-theme") is { } theme
            && theme.Field("preference").ValueKind == JsonValueKind.String)
        {
            _applyAppearance(new(theme.Field("preference").GetString()!,
                theme.Field("fontSize").ValueKind == JsonValueKind.Number ? theme.Field("fontSize").GetInt32() : 14,
                theme.Revision, _document.Writable));
        }
        if (_advanced)
        {
            try
            {
                _permissions = await _client.PermissionCatalogAsync(Token);
            }
            catch (RemoteError)
            {
                _permissions = null;
            }
        }
        else
        {
            _providers = await _client.ListProvidersAsync(Token);
            Token.ThrowIfCancellationRequested();
            _configurable = await _client.ListConfigurableProvidersAsync(Token);
            Token.ThrowIfCancellationRequested();
            _credentials = [await ReadDeepSeekKeyAsync()];
        }
        Token.ThrowIfCancellationRequested();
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

    private void Render()
    {
        _content.Children.Clear();
        var query = _filter.Text.Trim();
        bool Match(string text) => text.Contains(query, StringComparison.OrdinalIgnoreCase);
        if (_advanced) RenderFields(query, Match);
        else RenderProviders(query, Match);
        NativeMotion.AnimateEnter(_content, 6f);
    }

    private FrameworkElement Heading(string text)
    {
        var title = Label(text, 20, heading: true);
        title.Margin = new(0, 4, 0, 0);
        return title;
    }

    private FrameworkElement SettingsCard(params FrameworkElement[] children)
    {
        var panel = new StackPanel { Spacing = 12, Padding = new(16) };
        foreach (var child in children) panel.Children.Add(child);
        return new Border
        {
            Background = Card, BorderBrush = Stroke, BorderThickness = new(1), CornerRadius = new(14), Child = panel,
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
