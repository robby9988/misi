using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Misi.Native.Core.Protocol;
using Misi.Native.Core.Rendering;
using static Misi.Native.Core.Rendering.A2UiExpressions;

namespace Misi.Native.App;

/// <summary>One Session-owned view. Draft edits never enter the committed event projection.</summary>
internal sealed partial class A2UiView(TranscriptColors colors, NativeMessageRenderer renderer,
    DshRpcClient rpc, string sessionId, A2UiState state, Action<string, string> review) : IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly List<Action> _bindings = [];
    private readonly List<Func<bool>> _structure = [];
    private readonly List<Action> _actions = [];
    private readonly TextBlock _notice = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly Dictionary<string, TextBox> _editors = [];
    private readonly List<(string Scope, CheckBox Check, string Label)> _reviewChecks = [];
    private readonly List<(string Scope, ComboBox Picker)> _reviewChoices = [];
    private JsonArray _patches => state.Patches;
    private Dictionary<(string, string?), int> _tabs => state.Tabs;
    private Dictionary<(string, string?), bool> _expanded => state.Expanded;
    private A2UiSurface _surface = null!;
    private JsonObject _model = new();
    private ContentDialog? _dialog;
    private bool _busy;
    private bool _invalid;
    private bool _disposed;
    private int _generation;
    private int _remaining;
    private readonly HashSet<string> _ancestors = [];
    public Border Root { get; } = new() { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(16) };
    // WinUI can clear Parent before the disconnected panel releases its children.
    internal Panel? InlinePanel { get; set; }
    public A2UiSurface Surface => _surface;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _dialog?.Hide();
        CloseModals();
        _lifetime.Cancel();
        _lifetime.Dispose();
        _structure.Clear();
        _bindings.Clear();
        _actions.Clear();
        _editors.Clear();
        _reviewChecks.Clear();
        _reviewChoices.Clear();
        Root.Child = null;
    }

    public void Update(A2UiSurface surface)
    {
        if (ReferenceEquals(surface, _surface)) return;
        _dialog?.Hide();
        if (surface.Status == "closed") _patches.Clear();
        _surface = surface;
        Rebuild();
    }

    private TextBlock Label(string text, double size = 13, Brush? ink = null) => new()
    {
        Text = text, FontSize = size, LineHeight = size + 6, TextWrapping = TextWrapping.Wrap,
        Foreground = ink ?? colors.Ink, VerticalAlignment = VerticalAlignment.Center,
    };

    private Border Box(UIElement content, bool elevated = false) => new()
    {
        Child = content, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
        Padding = new Thickness(12, 8, 12, 8), BorderBrush = colors.Line,
        Background = elevated ? colors.Card : colors.Surface,
    };

    private void Notice(string message, bool error = false)
    {
        _notice.Text = message;
        _notice.Foreground = error ? colors.Danger : colors.Secondary;
        _notice.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Rebuild()
    {
        if (_disposed) return;
        var focused = Root.XamlRoot is { } xamlRoot ? FocusManager.GetFocusedElement(xamlRoot) as TextBox : null;
        var path = focused == null ? null : _editors.FirstOrDefault(pair => pair.Value == focused).Key;
        var start = focused?.SelectionStart ?? 0;
        var length = focused?.SelectionLength ?? 0;
        _editors.Clear();
        _reviewChecks.Clear();
        _reviewChoices.Clear();
        _modals.Clear();
        _generation++;
        _structure.Clear();
        _bindings.Clear();
        _actions.Clear();
        _ancestors.Clear();
        _remaining = 4096;
        Root.Background = colors.Surface;
        Root.BorderBrush = colors.Line;
        var title = Label(_surface.Title, 14);
        title.FontWeight = FontWeights.Medium;
        var header = new Grid { Padding = new Thickness(16, 8, 16, 8), Background = colors.Card,
            ColumnSpacing = 8, MinHeight = 40, BorderBrush = colors.Line, BorderThickness = new Thickness(0) };
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(title);
        var state = _surface.Status switch
        {
            "closed" => "已关闭",
            "awaiting_action" => "等待操作",
            _ => _surface.LastAction == null ? "" : "已提交",
        };
        var status = Label(_busy ? "正在提交…" : state, 12, colors.Secondary);
        Grid.SetColumn(status, 1);
        header.Children.Add(status);
        var body = new StackPanel { Padding = new Thickness(16, 12, 16, 12), Spacing = 12 };
        var layout = new StackPanel { Children = { header, body } };
        if (_notice.Parent is Panel old) old.Children.Remove(_notice);
        _notice.Margin = new Thickness(16, 0, 16, 10);
        layout.Children.Add(_notice);
        Root.Child = layout;
        Notice("");
        if (_surface.CatalogId != "dsh.a2ui.v1")
        {
            body.Children.Add(Label("当前客户端不支持此组件目录"));
            SyncModals();
            return;
        }
        try
        {
            _model = _patches.Count == 0 ? _surface.Data : A2UiData.Patch(_surface.Data, _patches.OfType<JsonObject>());
            body.Children.Add(Node(_surface.Root, null));
            RefreshBindings();
            if (path != null && _editors.TryGetValue(path, out var editor) && editor.IsEnabled)
            {
                editor.Focus(FocusState.Programmatic);
                start = Math.Min(start, editor.Text.Length);
                editor.Select(start, Math.Min(length, editor.Text.Length - start));
            }
            SyncModals();
        }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException or ArgumentException or FormatException)
        {
            body.Children.Clear();
            _modals.Clear();
            SyncModals();
            Notice("界面数据无效，请重新打开会话", true);
            if (_patches.Count == 0) return;
            var discard = new Button { Content = "放弃本地更改" };
            discard.Click += (_, _) => { _patches.Clear(); Rebuild(); };
            body.Children.Add(discard);
        }
    }

    private void RefreshBindings()
    {
        _invalid = false;
        foreach (var refresh in _bindings) refresh();
        foreach (var refresh in _actions) refresh();
    }

    private void Change(IEnumerable<JsonObject> changes, bool rebuild = true)
    {
        if (_disposed || _busy || _surface.Status == "closed") return;
        try
        {
            var writes = changes.ToArray();
            _model = A2UiData.Patch(_model, writes);
            foreach (var write in writes)
            {
                var path = Text(write["path"]);
                for (var i = _patches.Count - 1; i >= 0; i--)
                {
                    var previous = Text(_patches[i]!["path"]);
                    if (previous == path || previous.StartsWith(path + "/", StringComparison.Ordinal)) _patches.RemoveAt(i);
                }
                _patches.Add(write);
            }
            Notice("");
            if (rebuild || _structure.Any(unchanged => !unchanged())) Rebuild();
            else RefreshBindings();
        }
        catch (InvalidDataException) { Notice("字段已变化，请重新打开会话后再编辑", true); }
    }

    private async Task ActivateAsync(string id, string? scope, JsonObject action, int generation)
    {
        if (_disposed || _busy || generation != _generation || _surface.Status == "closed") return;
        var expressions = new A2UiExpressions(_model, scope);
        if (Text(action["kind"]) == "setData")
        {
            Change(expressions.LocalChanges(action));
            return;
        }
        if (_invalid || _dialog != null) return;
        var token = _lifetime.Token;
        try
        {
            if (action["confirm"] is JsonObject confirm)
            {
                _dialog = new ContentDialog
                {
                    XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = Text(confirm["title"]),
                    Content = ActionReview(Text(confirm["message"]), action, expressions), PrimaryButtonText = "确认", CloseButtonText = "取消",
                    DefaultButton = ContentDialogButton.Close,
                };
                var result = await _dialog.ShowAsync();
                if (result != ContentDialogResult.Primary || generation != _generation || token.IsCancellationRequested) return;
            }
            _busy = true;
            var input = expressions.DispatchInput(_surface.Id, id, action, _patches);
            Rebuild();
            var delivery = await A2UiActions.SendAsync(rpc, sessionId, input, token);
            if (token.IsCancellationRequested) return;
            _busy = false;
            var accepted = delivery is A2UiDelivery.ResolvedWait or A2UiDelivery.Steered;
            if (accepted) _patches.Clear();
            Rebuild();
            Notice(delivery switch
            {
                A2UiDelivery.NotFound => "界面已失效，请重新打开会话",
                A2UiDelivery.Closed => "界面已关闭，无法提交",
                A2UiDelivery.ResolvedWait => "已提交，任务继续执行",
                _ => "已发送操作",
            }, !accepted);
        }
        catch (Exception error)
        {
            if (token.IsCancellationRequested) return;
            _busy = false;
            Rebuild();
            Notice(error switch
            {
                RemoteError { Code: "gateway/bad-request" or "gateway/arguments-invalid" } => "请检查输入后重试",
                RemoteError { Code: "gateway/forbidden" or "gateway/unauthorized" } => "当前会话无权提交操作",
                _ => "无法确认提交结果，请检查会话状态后再试",
            }, true);
        }
        finally { _dialog = null; }
    }
}
