using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Misi.Native.Core.Rendering.A2UiExpressions;

namespace Misi.Native.App;

internal sealed partial class A2UiView
{
    internal sealed class TableState
    {
        public string Search = "";
        public string? Sort;
        public bool Descending;
        public string? Metric;
        public int ChartType;
    }

    private Dictionary<(string, string?), TableState> _tables => state.Tables;

    private FrameworkElement Table(JsonArray? columns, JsonArray? data, bool searchable, (string, string?) key,
        string? rowsPath)
    {
        var fields = columns?.OfType<JsonObject>().Where(c => Text(c["key"]).Length > 0).ToArray() ?? [];
        if (fields.Length == 0 || data == null) return Label("暂无表格数据", 12, colors.Secondary);
        if (!_tables.TryGetValue(key, out var state)) _tables[key] = state = new TableState();
        var panel = new StackPanel { Spacing = 8 };
        var grid = new Grid { RowSpacing = 1 };
        foreach (var field in fields) grid.ColumnDefinitions.Add(new ColumnDefinition { MinWidth = 110 });
        var editable = !string.IsNullOrEmpty(rowsPath) && !_busy && _surface.Status == "awaiting_action";
        if (editable) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var viewport = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Enabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 460, Content = grid,
        };
        viewport.SizeChanged += (_, e) => grid.MinWidth = Math.Max(0, e.NewSize.Width - 2);
        var empty = Label("暂无匹配数据", 12, colors.Secondary);
        var summary = Label("", 12, colors.Secondary);
        var plot = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var metric = new ComboBox { PlaceholderText = "选择数值列", MaxWidth = 140 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(metric, "选择数值列");
        var kind = new ComboBox { ItemsSource = new[] { "柱状图", "折线图" }, SelectedIndex = state.ChartType };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(kind, "图表类型");
        var numeric = fields.Where(field => data.OfType<JsonObject>().Any(row =>
            Number(row[Text(field["key"])]) is double n && double.IsFinite(n))).ToArray();
        foreach (var field in numeric) metric.Items.Add(Text(field["label"] ?? field["key"]));
        metric.SelectedIndex = Array.FindIndex(numeric, field => Text(field["key"]) == state.Metric);
        JsonObject[] visibleRows = [];
        void Plot()
        {
            plot.Content = null;
            summary.Text = $"{visibleRows.Length} 行";
            if (metric.SelectedIndex < 0) return;
            var column = Text(numeric[metric.SelectedIndex]["key"]);
            var category = fields.Select(field => Text(field["key"])).FirstOrDefault(key => key != column);
            var points = new JsonArray();
            var total = 0d;
            var count = 0;
            var minimum = double.PositiveInfinity;
            var maximum = double.NegativeInfinity;
            foreach (var row in visibleRows)
            {
                if (Number(row[column]) is not double value || !double.IsFinite(value)) continue;
                total += value;
                minimum = Math.Min(minimum, value);
                maximum = Math.Max(maximum, value);
                count++;
                if (count <= 20) points.Add(new JsonObject
                {
                    ["label"] = category == null ? count.ToString() : Text(row[category]), ["value"] = value
                });
            }
            summary.Text += $" · {count} 个数值";
            if (count == 0) return;
            if (double.IsFinite(total)) summary.Text += $" · 合计 {total:G8} · 平均 {total / count:G8}";
            summary.Text += $" · 最低 {minimum:G8} · 最高 {maximum:G8}";
            if (count > 20) summary.Text += " · 图示前 20 项";
            plot.Content = Chart(metric.SelectedItem.ToString()!, kind.SelectedIndex == 1 ? "line" : "bar", null, points, null);
        }
        void Cell(FrameworkElement content, int column, int row)
        {
            var cell = new Border
            {
                BorderBrush = colors.Line, BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(8, 4, 8, 4), MinHeight = 40, MaxWidth = 360,
                Background = row == 0 ? colors.Tint : row % 2 == 0 ? colors.Card : colors.Surface, Child = content,
            };
            Grid.SetColumn(cell, column);
            Grid.SetRow(cell, row);
            grid.Children.Add(cell);
        }
        void Draw()
        {
            grid.Children.Clear();
            grid.RowDefinitions.Clear();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var i = 0; i < fields.Length; i++)
            {
                var field = fields[i];
                var name = Text(field["key"]);
                var caption = Text(field["label"] ?? field["key"]);
                var heading = Label(caption);
                heading.FontWeight = FontWeights.SemiBold;
                if (Truth(field["sortable"]))
                {
                    if (state.Sort == name) heading.Text += state.Descending ? " ↓" : " ↑";
                    var sort = new Button { Content = heading, Padding = new Thickness(4, 2, 4, 2) };
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(sort, $"按{caption}排序");
                    sort.Click += (_, _) =>
                    {
                        state.Descending = state.Sort == name && !state.Descending;
                        state.Sort = name;
                        Draw();
                    };
                    Cell(sort, i, 0);
                }
                else Cell(heading, i, 0);
            }
            var rows = data.OfType<JsonObject>().Where(row => !searchable || fields.Any(field =>
                Text(row[Text(field["key"])]).Contains(state.Search.Trim(), StringComparison.CurrentCultureIgnoreCase)));
            if (state.Sort is string sortKey)
            {
                var comparer = Comparer<JsonNode?>.Create((a, b) => Number(a) is double x && Number(b) is double y
                    ? x.CompareTo(y) : string.Compare(Text(a), Text(b), StringComparison.CurrentCulture));
                rows = state.Descending ? rows.OrderByDescending(row => row[sortKey], comparer) :
                    rows.OrderBy(row => row[sortKey], comparer);
            }
            var index = 0;
            visibleRows = rows.ToArray();
            Plot();
            foreach (var row in visibleRows)
            {
                index++;
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                if (editable && fields.Any(field => row[Text(field["key"])] is JsonValue))
                {
                    var edit = new Button { Content = new FontIcon { Glyph = "\uE70F", FontSize = 14, Foreground = colors.Accent },
                        Padding = new Thickness(8), Background = null, BorderThickness = new Thickness(0) };
                    var name = Text(row[Text(fields[0]["key"])]);
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(edit, $"编辑第 {index} 行 {name}");
                    ToolTipService.SetToolTip(edit, "编辑此行");
                    edit.Click += async (_, _) => await EditRecordAsync(fields, row, rowsPath!, data.IndexOf(row));
                    Cell(edit, fields.Length, index);
                }
                for (var i = 0; i < fields.Length; i++)
                {
                    var field = fields[i];
                    var cell = Label(Text(row[Text(field["key"])]));
                    cell.IsTextSelectionEnabled = true;
                    cell.TextAlignment = Text(field["align"]) switch
                    {
                        "right" => TextAlignment.Right, "center" => TextAlignment.Center, _ => TextAlignment.Left,
                    };
                    Cell(cell, i, index);
                }
            }
            empty.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        if (searchable)
        {
            var search = new TextBox { PlaceholderText = "搜索表格", Text = state.Search };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(search, "搜索表格");
            var tableGeneration = _generation;
            var debounceTimer = Root.DispatcherQueue?.CreateTimer();
            if (debounceTimer is not null)
            {
                debounceTimer.Interval = TimeSpan.FromMilliseconds(150);
                debounceTimer.IsRepeating = false;
                debounceTimer.Tick += (_, _) =>
                {
                    if (_disposed || tableGeneration != _generation) return;
                    Draw();
                };
                search.Unloaded += (_, _) => debounceTimer.Stop();
            }
            search.TextChanged += (_, _) =>
            {
                state.Search = search.Text;
                if (debounceTimer is not null)
                {
                    debounceTimer.Stop();
                    debounceTimer.Start();
                }
                else
                {
                    Draw();
                }
            };
            panel.Children.Add(search);
        }
        panel.Children.Add(viewport);
        panel.Children.Add(empty);
        if (numeric.Length > 0)
        {
            metric.SelectionChanged += (_, _) =>
            {
                state.Metric = metric.SelectedIndex < 0 ? null : Text(numeric[metric.SelectedIndex]["key"]);
                Plot();
            };
            kind.SelectionChanged += (_, _) => { state.ChartType = kind.SelectedIndex; Plot(); };
            panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { metric, kind } });
            panel.Children.Add(summary);
            panel.Children.Add(plot);
        }
        Draw();
        return panel;
    }
}
