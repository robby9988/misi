using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Misi.Native.Core.Rendering;
using static Misi.Native.Core.Rendering.A2UiExpressions;

namespace Misi.Native.App;

internal sealed partial class A2UiView
{
    private Brush Tone(string tone) => tone switch
    {
        "success" => colors.Success, "warning" => colors.Warning, "error" => colors.Danger,
        "brand" => colors.Accent, "secondary" or "muted" => colors.Secondary, _ => colors.Ink,
    };

    private FrameworkElement Node(string id, string? scope)
    {
        if (--_remaining < 0 || _ancestors.Count >= 64 || !_ancestors.Add(id)
            || !_surface.Components.TryGetValue(id, out var component))
            throw new InvalidDataException("组件树无效");
        try
        {
            var expressions = new A2UiExpressions(_model, scope);
            if (component.ContainsKey("visible"))
            {
                var visible = Truth(expressions.Evaluate(component["visible"]));
                var visiblePaths = A2UiExpressions.CollectReferencedPaths(component["visible"], scope);
                _structure.Add(new StructuralBinding(visiblePaths, CapturesModelNode: false,
                    () => visible == Truth(new A2UiExpressions(_model, scope).Evaluate(component["visible"]))));
                if (!visible) return new Border { Visibility = Visibility.Collapsed };
            }
            var content = Component(id, scope, component, expressions);
            if (component["checks"] is not JsonArray checks) return content;
            var panel = new StackPanel { Spacing = 4, Children = { content } };
            foreach (var check in checks.OfType<JsonObject>())
            {
                var warning = Text(check["severity"]) == "warning";
                var message = Label(Text(check["message"]), 12, warning ? colors.Warning : colors.Danger);
                panel.Children.Add(message);
                _bindings.Add(() =>
                {
                    var failed = !Truth(new A2UiExpressions(_model, scope).Evaluate(check["condition"]));
                    if (failed && !warning) _invalid = true;
                    message.Visibility = failed ? Visibility.Visible : Visibility.Collapsed;
                });
            }
            return panel;
        }
        finally { _ancestors.Remove(id); }
    }

    private FrameworkElement Component(string id, string? scope, JsonObject component, A2UiExpressions expressions)
    {
        var type = Text(component["type"]);
        var props = component["props"] as JsonObject ?? new JsonObject();
        JsonNode? Prop(string key) => expressions.ResolveProp(props[key]);
        string Get(string key) => Text(Prop(key));
        var children = (component["children"] as JsonArray)?.Select(Text).ToArray() ?? [];
        var gap = Math.Clamp(Number(Prop("gap")) ?? 8, 0, 64);
        var label = Get("label");
        var title = Get("title");
        var tone = Tone(Get("tone"));
        var stateKey = (id, scope);
        var stack = new StackPanel { Spacing = gap };
        void AddChildren(StackPanel parent, string? prefix)
        {
            foreach (var child in children) parent.Children.Add(Node(child, prefix));
        }
        void AddTitle()
        {
            if (title.Length == 0) return;
            var heading = Label(title, 14);
            heading.FontWeight = FontWeights.Medium;
            stack.Children.Add(heading);
        }

        switch (type)
        {
            case "Column":
                AddChildren(stack, scope);
                return stack;
            case "Row":
            case "Grid":
                var items = children.Select(child => Node(child, scope)).Where(child => child.Visibility == Visibility.Visible).ToArray();
                var columns = type == "Row" ? items.Length : (int)Math.Clamp(Number(Prop("columns")) ?? 2, 1, 12);
                return ResponsiveGrid(items, columns, gap);
            case "Card":
                AddTitle();
                if (Get("subtitle") is { Length: > 0 } subtitle) stack.Children.Add(Label(subtitle, 12, colors.Secondary));
                AddChildren(stack, scope);
                return Box(stack);
            case "Section":
                AddChildren(stack, scope);
                var section = new Expander
                {
                    Header = Label(title), Content = stack, HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    IsExpanded = _expanded.GetValueOrDefault(stateKey, Prop("open") == null || Truth(Prop("open"))),
                };
                section.Expanding += (_, _) => _expanded[stateKey] = true;
                section.Collapsed += (_, _) => _expanded[stateKey] = false;
                return section;
            case "Divider":
                if (label.Length > 0) stack.Children.Add(Label(label, 12, colors.Secondary));
                stack.Children.Add(new Border { Height = 1, Background = colors.Line });
                return stack;
            case "Tabs":
                var tabs = (Prop("tabs") as JsonArray)?.OfType<JsonObject>().ToArray() ?? [];
                var selected = Math.Clamp(_tabs.GetValueOrDefault(stateKey), 0, Math.Max(0, tabs.Length - 1));
                var selector = new ComboBox { Header = title, HorizontalAlignment = HorizontalAlignment.Stretch };
                foreach (var tab in tabs) selector.Items.Add(Text(tab["label"] ?? tab["key"]));
                if (tabs.Length > 0)
                {
                    selector.SelectedIndex = selected;
                    selector.SelectionChanged += (_, _) =>
                    {
                        if (selector.SelectedIndex < 0 || selector.SelectedIndex == selected) return;
                        _tabs[stateKey] = selector.SelectedIndex;
                        Rebuild();
                    };
                    stack.Children.Add(selector);
                }
                if (selected >= 0 && selected < children.Length)
                {
                    stack.Children.Add(Node(children[selected], scope));
                }
                return stack;
            case "Modal":
                var modalPath = expressions.Bind((string?)props["bind"]);
                if (_surface.Status == "closed"
                    || !_expanded.GetValueOrDefault(stateKey, true)
                    || !Truth(Prop("open") ?? A2UiData.Read(_model, modalPath)))
                    return new Border { Visibility = Visibility.Collapsed };
                AddChildren(stack, scope);
                var dismissPath = modalPath;
                void DismissModal()
                {
                    if (dismissPath is not null and not "" and not "/")
                        Change([new JsonObject { ["path"] = dismissPath, ["value"] = false }]);
                    else
                    {
                        _expanded[stateKey] = false;
                        Rebuild();
                    }
                }
                RegisterModal(stateKey, title, Box(stack, true), DismissModal);
                return new Border { Visibility = Visibility.Collapsed };
            case "List":
            {
                var pointer = expressions.Bind(Get("itemsPath"));
                if (pointer is null || A2UiData.Read(_model, pointer) is not JsonArray itemsList)
                    return Label("暂无数据", 12, colors.Secondary);
                var limit = (int)Math.Clamp(Number(Prop("maxItems")) ?? 200, 1, 200);
                var listGeneration = _generation;
                var removable = Prop("removable")?.GetValueKind() == System.Text.Json.JsonValueKind.True;
                Button EditRow(string caption, int? removeIndex)
                {
                    var control = new Button { Content = caption, IsEnabled = !_busy && _surface.Status != "closed"
                        && (removeIndex.HasValue || itemsList.Count < limit) };
                    control.Click += (_, _) =>
                    {
                        if (listGeneration != _generation || A2UiData.Read(_model, pointer) is not JsonArray current) return;
                        if (removeIndex is int row ? row >= current.Count : current.Count >= limit) return;
                        var next = current.DeepClone().AsArray();
                        if (removeIndex is int index) next.RemoveAt(index);
                        else next.Add(new A2UiExpressions(_model, scope).ResolveProp(props["newItem"])?.DeepClone());
                        Change([new JsonObject { ["path"] = pointer, ["value"] = next }]);
                    };
                    return control;
                }
                stack.Spacing = 0;
                if (itemsList.Count == 0) stack.Children.Add(Label("暂无数据", 12, colors.Secondary));
                for (var i = 0; i < Math.Min(limit, itemsList.Count); i++)
                {
                    var row = new StackPanel { Spacing = gap, Padding = new Thickness(0, 4, 0, 4), MinHeight = 40,
                        BorderThickness = new Thickness(0, 0, 0, 1), BorderBrush = colors.Line };
                    AddChildren(row, $"{pointer}/{i}");
                    if (removable) row.Children.Add(EditRow($"删除第 {i + 1} 行", i));
                    stack.Children.Add(row);
                }
                if (props.ContainsKey("newItem")) stack.Children.Add(EditRow("添加一行", null));
                return stack;
            }
            case "Text":
            case "Badge":
            case "Status":
                var variant = Get("variant");
                var size = variant switch { "h1" => 20, "h2" => 17, "h3" => 15, "caption" => 12, _ => type == "Text" ? 14 : 12 };
                var text = Label("", size, type == "Status" ? Tone(Get("state")) : tone);
                if (variant is "h1" or "h2" or "h3" or "h4") text.FontWeight = FontWeights.Medium;
                if (variant == "mono") text.FontFamily = new FontFamily("Cascadia Mono, Consolas");
                _bindings.Add(() => text.Text = Text(new A2UiExpressions(_model, scope).Evaluate(props[type == "Text" ? "text" : "label"])));
                if (type != "Badge") return text;
                return new Border { CornerRadius = new CornerRadius(6), Background = colors.Tint, Child = text,
                    Padding = new Thickness(8, 2, 8, 2), HorizontalAlignment = HorizontalAlignment.Left };
            case "Metric":
                stack.Children.Add(Label(label, 12, colors.Secondary));
                var metric = Label("", 20);
                _bindings.Add(() => metric.Text = Text(new A2UiExpressions(_model, scope).Evaluate(props["value"])));
                stack.Children.Add(metric);
                if (Get("delta") is { Length: > 0 } delta) stack.Children.Add(Label(delta, 12, tone));
                return stack;
            case "Progress":
                if (label.Length > 0) stack.Children.Add(Label(label));
                var bar = new ProgressBar { Maximum = Math.Max(1, Number(Prop("max")) ?? 100), Foreground = colors.Accent };
                _bindings.Add(() => bar.Value = Math.Clamp(Number(new A2UiExpressions(_model, scope).Evaluate(props["value"])) ?? 0, 0, bar.Maximum));
                stack.Children.Add(bar);
                return stack;
            case "Table":
                var inlineRows = Prop("rows") as JsonArray;
                var rowsPath = inlineRows == null ? expressions.Bind(Get("rowsPath")) : null;
                var records = inlineRows ?? A2UiData.Read(_model, rowsPath) as JsonArray;
                if (rowsPath != null)
                    _structure.Add(new StructuralBinding([rowsPath], CapturesModelNode: true,
                        () => JsonNode.DeepEquals(records, A2UiData.Read(_model, rowsPath))));
                return Table(Prop("columns") as JsonArray, records, Truth(Prop("searchable")), stateKey, rowsPath);
            case "Chart": return Chart(title, Get("chartType"), Prop("series") as JsonArray,
                Prop("data") as JsonArray, Number(Prop("limit")));
            case "Markdown":
                foreach (var block in TranscriptParser.ParseMarkdown(Get("content"))) stack.Children.Add(renderer.RenderBlock(block, 14));
                return stack;
            case "Code": return (FrameworkElement)renderer.RenderBlock(new CodeBlock(Get("language"), Get("code")), 14);
            case "Json":
                var data = Prop("value") ?? expressions.Read(Get("dataPath"));
                return (FrameworkElement)renderer.RenderBlock(new CodeBlock("json", data?.ToJsonString(new() { WriteIndented = true }) ?? "null"), 14);
            case "Diff":
                var diff = "-" + Get("oldText").Replace("\n", "\n-") + "\n+" + Get("newText").Replace("\n", "\n+");
                stack.Children.Add(renderer.RenderBlock(TranscriptParser.ParseUnifiedDiff(Get("path"), diff), 14));
                var compare = NativeStyles.ApplySecondary(new Button { Content = "在文档中审阅", CornerRadius = new CornerRadius(8) });
                compare.Click += (_, _) => review(Get("oldText"), Get("newText"));
                stack.Children.Add(compare);
                return stack;
            case "Callout":
                AddTitle();
                stack.Children.Add(Label(Get("message"), 12, tone));
                return Box(stack, true);
            case "Button":
                if (component["action"] is not JsonObject action) return Label(label);
                var caption = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap };
                var button = new Button { Content = caption, CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(12, 5, 12, 5), MinHeight = 32 };
                if (Get("variant") == "primary")
                {
                    NativeStyles.ApplyPrimary(button);
                    button.HorizontalAlignment = HorizontalAlignment.Right;
                }
                else
                {
                    NativeStyles.ApplySecondary(button);
                }
                var generation = _generation;
                _actions.Add(() =>
                {
                    var current = new A2UiExpressions(_model, scope);
                    caption.Text = Text(current.Evaluate(props["label"]));
                    button.IsEnabled = !_busy && _surface.Status != "closed" && !Truth(current.Evaluate(props["disabled"]))
                        && (!_invalid || Text(action["kind"]) == "setData");
                });
                button.Click += async (_, _) => await ActivateAsync(id, scope, action, generation);
                return button;
            case "TextField" or "NumberField" or "Slider" or "CheckBox" or "Switch" or "ChoicePicker" or "DateTimeInput":
                return Field(type, label, Prop, expressions.Bind(Get("bind")), scope);
            default:
                if (children.Length == 0) return Label($"暂不支持组件 {type}", 12, colors.Secondary);
                AddChildren(stack, scope);
                return stack;
        }
    }

    private static Grid ResponsiveGrid(FrameworkElement[] items, int columns, double gap)
    {
        var grid = new Grid { ColumnSpacing = gap, RowSpacing = gap };
        void Arrange(int count)
        {
            if (grid.ColumnDefinitions.Count == count) return;
            grid.ColumnDefinitions.Clear();
            grid.RowDefinitions.Clear();
            for (var i = 0; i < count; i++) grid.ColumnDefinitions.Add(new ColumnDefinition());
            for (var i = 0; i < items.Length; i++)
            {
                if (i % count == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetColumn(items[i], i % count);
                Grid.SetRow(items[i], i / count);
            }
        }
        foreach (var child in items) grid.Children.Add(child);
        Arrange(Math.Max(1, columns));
        grid.SizeChanged += (_, e) => Arrange(Math.Max(1, Math.Min(columns, (int)(e.NewSize.Width / 120))));
        return grid;
    }
}
