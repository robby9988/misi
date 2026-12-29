using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Text.Json;

namespace Misi.Native.App;

internal sealed partial class ManagementPage
{
    private void Metrics(JsonElement series, CalendarDatePicker date, params (string Name, string Value)[] values)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        foreach (var (name, value) in values)
        {
            grid.ColumnDefinitions.Add(new());
            grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            var panel = new StackPanel { Spacing = 8 };
            var heading = new Grid();
            var glyph = grid.Children.Count switch { 0 => "\uE9D2", 1 => "\uE8F1", _ => "\uE73E" };
            var caption = Label(name, 13, Secondary);
            caption.Margin = new(0, 0, 24, 0);
            heading.Children.Add(caption);
            heading.Children.Add(new FontIcon { Glyph = glyph, FontSize = 16, Foreground = IconTone(glyph),
                HorizontalAlignment = HorizontalAlignment.Right });
            panel.Children.Add(heading);
            var display = value == "—" ? "暂无数据" : value;
            if (double.TryParse(value, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var amount) && double.IsFinite(amount))
                display = amount.ToString(amount == Math.Truncate(amount) ? "N0" : "G8");
            var number = Label(display, value == "—" ? 20 : 32, Primary);
            if (display != value && value != "—") ToolTipService.SetToolTip(number, value);
            number.LineHeight = 40;
            number.CharacterSpacing = -24;
            Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(number, Microsoft.UI.Xaml.FontNumeralAlignment.Tabular);
            panel.Children.Add(new Viewbox { StretchDirection = Microsoft.UI.Xaml.Controls.StretchDirection.DownOnly,
                HorizontalAlignment = HorizontalAlignment.Left, Child = number });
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
        var overview = new StackPanel { Spacing = 8 };
        overview.Children.Add(grid);
        overview.Children.Add(UsageTrend(series, date));
        Body.Children.Add(Tray(overview));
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
                Foreground = Accent, Background = Stroke, VerticalAlignment = VerticalAlignment.Center }, 1);
            Add(row, Label(count.ToString("N0"), 13, heading: true), 2);
            panel.Children.Add(row);
        }
        Body.Children.Add(SurfaceCard(panel));
    }

    private Border UsageTrend(JsonElement series, CalendarDatePicker date)
    {
        var points = series.EnumerateArray().TakeLast(14).ToArray();
        if (points.Length == 0)
        {
            return Feature("\uE9D2", "暂无用量趋势", "完成模型请求后可查看每日用量");
        }
        var peak = Math.Max(1, points.Max(p => p.GetProperty("totalTokens").GetDouble()));
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(Label("每日用量 · 点选日期", 15, heading: true));
        var chart = new Grid { ColumnSpacing = 4, Height = 120 };
        foreach (var point in points)
        {
            var day = Field(point, "day");
            var count = point.GetProperty("totalTokens").GetDouble();
            var dots = new Grid { RowSpacing = 4, ColumnSpacing = 4, HorizontalAlignment = HorizontalAlignment.Center };
            for (int column = 0; column < 2; column++) dots.ColumnDefinitions.Add(new() { Width = new(4) });
            for (int row = 0; row < 14; row++)
            {
                dots.RowDefinitions.Add(new() { Height = new(4) });
                var fill = 13 - row < Math.Ceiling(14 * count / peak) ? Amber : Stroke;
                for (int column = 0; column < 2; column++)
                    Add(dots, new Border { Background = fill, CornerRadius = new(2) }, column, row);
            }
            var bar = new Button
            {
                Background = null, Padding = new(0), BorderThickness = new(0), MinWidth = 0,
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center,
                Content = dots,
            };
            var caption = $"{day} · {count:N0} tokens";
            ToolTipService.SetToolTip(bar, caption);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(bar, caption);
            bar.Click += (_, _) => date.Date = DateTimeOffset.ParseExact(day, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            chart.ColumnDefinitions.Add(new());
            Add(chart, bar, chart.Children.Count);
        }
        panel.Children.Add(chart);
        panel.Children.Add(Label($"{Field(points[0], "day")} 至 {Field(points[^1], "day")}", 12, Secondary));
        return SurfaceCard(panel);
    }
}
