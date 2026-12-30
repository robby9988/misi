using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using System.Text.Json;
using Windows.Foundation;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private void Metrics(JsonElement series, CalendarDatePicker date, params (string Name, string Value)[] values)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        foreach (var (name, value) in values)
        {
            grid.ColumnDefinitions.Add(new());
            grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            var panel = new StackPanel { Spacing = 8 };
            var heading = new Grid { MinHeight = 24 };
            var glyph = grid.Children.Count switch { 0 => "\uE9D2", 1 => "\uE8A9", _ => "\uE73E" };
            var caption = Label(name, 13, MutedText);
            caption.Margin = new(0, 0, 32, 0);
            heading.Children.Add(caption);
            var badge = IconTile(glyph, 24, 12, 8);
            badge.HorizontalAlignment = HorizontalAlignment.Right;
            heading.Children.Add(badge);
            panel.Children.Add(heading);
            var display = value == "—" ? "暂无数据" : value;
            if (double.TryParse(value, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var amount) && double.IsFinite(amount))
                display = amount.ToString(amount == Math.Truncate(amount) ? "N0" : "G8");
            var number = NativeMotion.CreateOpticalNumeral(display, value == "—" ? 20 : 36, Primary, MutedText, lightCore: true);
            if (display != value && value != "—") ToolTipService.SetToolTip(number, value);
            var valueBox = new Grid { Height = 48 };
            valueBox.Children.Add(new Viewbox
            {
                StretchDirection = StretchDirection.DownOnly,
                HorizontalAlignment = HorizontalAlignment.Left,
                Child = number,
            });
            panel.Children.Add(valueBox);
            Add(grid, SurfaceCard(panel), grid.Children.Count);
        }
        grid.SizeChanged += (_, e) =>
        {
            var vertical = e.NewSize.Width < 568;
            grid.RowSpacing = vertical ? 8 : 0;
            for (int i = 0; i < grid.Children.Count; i++)
            {
                var child = (FrameworkElement)grid.Children[i];
                Grid.SetColumn(child, vertical ? 0 : i);
                Grid.SetColumnSpan(child, vertical ? values.Length : 1);
                Grid.SetRow(child, vertical ? i : 0);
            }
        };
        Body.Children.Add(grid);
        Body.Children.Add(SurfaceCard(UsageTrend(series, date)));
    }

    private void Distribution(string title, params (string Label, double Count)[] parts)
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(Label(title, 15, heading: true));
        double total = parts.Sum(p => p.Count);
        foreach (var (name, count) in parts)
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new() { Width = new(68) });
            row.ColumnDefinitions.Add(new());
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.Children.Add(Label(name, 13, Secondary));
            Add(row, new ProgressBar { Value = total == 0 ? 0 : 100 * count / total,
                Foreground = PrimaryAction, Background = Stroke, VerticalAlignment = VerticalAlignment.Center }, 1);
            Add(row, Label(count.ToString("N0"), 13, heading: true), 2);
            panel.Children.Add(row);
        }
        Body.Children.Add(SurfaceCard(panel));
    }

    private FrameworkElement UsageTrend(JsonElement series, CalendarDatePicker date)
    {
        var points = series.EnumerateArray().TakeLast(14).ToArray();
        if (points.Length == 0)
        {
            return Label("完成模型请求后可查看每日用量", 13, MutedText);
        }
        var peak = Math.Max(1, points.Max(p => p.GetProperty("totalTokens").GetDouble()));
        var panel = new StackPanel { Spacing = 12 };
        var readoutText = Label("", 12, Secondary);
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(readoutText, Microsoft.UI.Xaml.FontNumeralAlignment.Tabular);
        var readoutPill = new Border
        {
            Background = AmberTint,
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(12, 4, 12, 4),
            HorizontalAlignment = HorizontalAlignment.Right,
            Child = readoutText,
        };
        var chartHeader = new Grid { ColumnSpacing = 8 };
        chartHeader.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        chartHeader.ColumnDefinitions.Add(new());
        chartHeader.Children.Add(Label("每日用量", 15, heading: true));
        Add(chartHeader, readoutPill, 1);
        panel.Children.Add(chartHeader);
        var chartHost = new Grid { Height = 96 };
        var vectorCanvas = new Canvas { IsHitTestVisible = false };
        var baseline = new Line { Stroke = Stroke, StrokeThickness = 1 };
        var trendLine = new Polyline
        {
            Stroke = Amber,
            StrokeThickness = 2.5,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
        };
        vectorCanvas.Children.Add(baseline);
        vectorCanvas.Children.Add(trendLine);
        var counts = new double[points.Length];
        var markers = new Ellipse[points.Length];
        for (int i = 0; i < points.Length; i++)
        {
            counts[i] = points[i].GetProperty("totalTokens").GetDouble();
            var dot = new Ellipse { Width = 7, Height = 7, Fill = Amber };
            markers[i] = dot;
            vectorCanvas.Children.Add(dot);
        }

        void UpdateVectorGeometry(double width, double height)
        {
            if (width <= 0 || height <= 0) return;
            const double topPad = 10;
            const double bottomPad = 12;
            var usableHeight = Math.Max(1, height - topPad - bottomPad);
            baseline.X1 = 0;
            baseline.X2 = width;
            baseline.Y1 = baseline.Y2 = height - bottomPad;
            trendLine.Points.Clear();
            var slot = width / points.Length;
            for (int i = 0; i < points.Length; i++)
            {
                var x = slot * (i + 0.5);
                var ratio = Math.Clamp(counts[i] / peak, 0, 1);
                var y = topPad + usableHeight * (1 - ratio);
                trendLine.Points.Add(new Point(x, y));
                Canvas.SetLeft(markers[i], x - 3.5);
                Canvas.SetTop(markers[i], y - 3.5);
            }
        }

        var hitGrid = new Grid { Height = 96 };
        double? previous = null;
        for (int i = 0; i < points.Length; i++)
        {
            var point = points[i];
            var day = Field(point, "day");
            var count = counts[i];
            var bar = new Button
            {
                Background = null, Padding = new(0), BorderThickness = new(0), MinWidth = 0,
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
            };
            var caption = $"{day} · {count:N0} tokens";
            if (previous is > 0 && count != previous.Value)
            {
                var change = (count - previous.Value) / previous.Value;
                var arrow = change > 0 ? "↑" : "↓";
                var percent = Math.Abs(change) < 0.0005 ? "<0.1" : Math.Abs(change * 100).ToString("0.#");
                caption += $" · 较前日 {arrow} {percent}%";
            }
            previous = count;
            if (i == points.Length - 1) readoutText.Text = caption;
            ToolTipService.SetToolTip(bar, caption);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(bar, caption);
            var marker = markers[i];
            void FocusDay() => readoutText.Text = caption;
            bar.PointerEntered += (_, _) =>
            {
                FocusDay();
                marker.Width = marker.Height = 9;
            };
            bar.PointerExited += (_, _) =>
            {
                marker.Width = marker.Height = 7;
            };
            bar.GotFocus += (_, _) => FocusDay();
            bar.Click += (_, _) =>
            {
                FocusDay();
                date.Date = DateTimeOffset.ParseExact(day, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            };
            hitGrid.ColumnDefinitions.Add(new());
            Add(hitGrid, bar, i);
        }
        chartHost.Children.Add(vectorCanvas);
        chartHost.Children.Add(hitGrid);
        chartHost.SizeChanged += (_, e) => UpdateVectorGeometry(e.NewSize.Width, e.NewSize.Height);
        panel.Children.Add(chartHost);
        var axis = new Grid();
        axis.ColumnDefinitions.Add(new());
        axis.ColumnDefinitions.Add(new());
        axis.Children.Add(Label(Field(points[0], "day"), 12, MutedText));
        if (points.Length > 1)
        {
            var end = Label(Field(points[^1], "day"), 12, MutedText);
            end.HorizontalAlignment = HorizontalAlignment.Right;
            Add(axis, end, 1);
        }
        panel.Children.Add(axis);
        return panel;
    }
}
