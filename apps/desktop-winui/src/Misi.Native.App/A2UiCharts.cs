using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Misi.Native.Core.Rendering;
using Windows.Foundation;

namespace Misi.Native.App;

internal sealed partial class A2UiView
{
    private const double ChartLeft = 12;
    private const double ChartRight = 328;
    private const double ChartTop = 10;
    private const double ChartBottom = 138;
    private const double ChartWidth = 340;
    private const double ChartHeight = 150;

    /// <summary>Theme-driven series colors, reusing the brand color past the fourth series.</summary>
    private Brush SeriesBrush(int index) => index switch
    {
        1 => colors.Success,
        2 => colors.Warning,
        3 => colors.Danger,
        _ => colors.Accent,
    };

    private FrameworkElement Chart(string title, string? kind, JsonArray? series, JsonArray? data, double? limit)
    {
        var model = A2UiChartModel.Read(title, kind, series, data, limit);
        if (model.Points.Length == 0) return Label("暂无图表数据", 12, colors.Secondary);
        var panel = new StackPanel { Spacing = 6 };
        if (model.Title.Length > 0)
        {
            var heading = Label(model.Title, 14);
            heading.FontWeight = FontWeights.Medium;
            panel.Children.Add(heading);
        }
        var canvas = new Canvas { Width = ChartWidth, Height = ChartHeight };
        DrawChart(canvas, model);
        panel.Children.Add(canvas);
        if (model.Kind != A2UiChartKinds.Donut) panel.Children.Add(ChartLabels(model));
        if (model.Kind == A2UiChartKinds.Donut && HasNegative(model))
            panel.Children.Add(Label("环图不显示负值：亏损项已按 0 处理，请看下方数值", 12, colors.Warning));
        panel.Children.Add(ChartLegend(model));
        return panel;
    }

    private static bool HasNegative(A2UiChartModel model)
    {
        foreach (var point in model.Points)
            foreach (var value in point.Values)
                if (value < 0) return true;
        return false;
    }

    /// <summary>Maps one value to canvas height inside the signed domain, so a loss draws below zero.</summary>
    private static double MapY(A2UiChartModel model, double value)
    {
        var span = Math.Max(0.0001, model.Scale - model.Floor);
        return ChartBottom - (value - model.Floor) / span * (ChartBottom - ChartTop);
    }

    private void DrawChart(Canvas canvas, A2UiChartModel model)
    {
        AddCell(canvas, ChartLeft, MapY(model, 0), ChartRight - ChartLeft, 1, colors.Line, 0);
        switch (model.Kind)
        {
            case A2UiChartKinds.StackedBar:
                DrawStackedBars(canvas, model);
                break;
            case A2UiChartKinds.Line:
                DrawLines(canvas, model);
                break;
            case A2UiChartKinds.Donut:
                DrawDonut(canvas, model);
                break;
            default:
                DrawBars(canvas, model);
                break;
        }
    }

    private void DrawBars(Canvas canvas, A2UiChartModel model)
    {
        var count = model.Points.Length;
        var seriesCount = model.Series.Length;
        var slot = (ChartRight - ChartLeft) / count;
        var group = slot * 0.74;
        var cell = group / Math.Max(1, seriesCount);
        var barWidth = Math.Max(3, cell - 3);
        var zero = MapY(model, 0);
        for (var i = 0; i < count; i++)
        {
            var left = ChartLeft + slot * i + (slot - group) / 2;
            for (var s = 0; s < seriesCount; s++)
            {
                var y = MapY(model, model.Points[i].Values[s]);
                var height = Math.Abs(y - zero);
                if (height < 0.5) continue;
                var x = left + cell * s + (cell - barWidth) / 2;
                AddCell(canvas, x, Math.Min(zero, y), barWidth, height, SeriesBrush(s), 2);
            }
        }
    }

    private void DrawStackedBars(Canvas canvas, A2UiChartModel model)
    {
        var count = model.Points.Length;
        var slot = (ChartRight - ChartLeft) / count;
        var barWidth = Math.Max(6, slot * 0.62);
        for (var i = 0; i < count; i++)
        {
            var x = ChartLeft + slot * i + (slot - barWidth) / 2;
            var running = 0.0;
            for (var s = 0; s < model.Series.Length; s++)
            {
                var next = running + model.Points[i].Values[s];
                var from = MapY(model, running);
                var to = MapY(model, next);
                running = next;
                var height = Math.Abs(to - from);
                if (height < 0.5) continue;
                AddCell(canvas, x, Math.Min(from, to), barWidth, height, SeriesBrush(s), 2);
            }
        }
    }

    private void DrawLines(Canvas canvas, A2UiChartModel model)
    {
        var count = model.Points.Length;
        var width = ChartRight - ChartLeft;
        for (var s = 0; s < model.Series.Length; s++)
        {
            var brush = SeriesBrush(s);
            if (count == 1)
            {
                AddCell(canvas, (ChartLeft + ChartRight) / 2 - 4, MapY(model, model.Points[0].Values[s]) - 4,
                    8, 8, brush, 3);
                continue;
            }
            var polyline = new Polyline
            {
                Stroke = brush,
                StrokeThickness = 2.5,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
            };
            for (var i = 0; i < count; i++)
            {
                var x = ChartLeft + width * i / (count - 1);
                var y = MapY(model, model.Points[i].Values[s]);
                polyline.Points.Add(new Point(x, y));
            }
            canvas.Children.Add(polyline);
            for (var i = 0; i < count; i++)
            {
                var x = ChartLeft + width * i / (count - 1);
                var y = MapY(model, model.Points[i].Values[s]);
                AddCell(canvas, x - 4, y - 4, 8, 8, brush, 3);
            }
        }
    }

    /// <summary>Unit circle positions starting at the top; a fixed table avoids host trig dependencies.</summary>
    private static readonly (double X, double Y)[] CirclePoints =
    [
        (0,-1), (0.1564,-0.9877), (0.309,-0.9511), (0.454,-0.891), (0.5878,-0.809),
        (0.7071,-0.7071), (0.809,-0.5878), (0.891,-0.454), (0.9511,-0.309), (0.9877,-0.1564),
        (1,0), (0.9877,0.1564), (0.9511,0.309), (0.891,0.454), (0.809,0.5878),
        (0.7071,0.7071), (0.5878,0.809), (0.454,0.891), (0.309,0.9511), (0.1564,0.9877),
        (0,1), (-0.1564,0.9877), (-0.309,0.9511), (-0.454,0.891), (-0.5878,0.809),
        (-0.7071,0.7071), (-0.809,0.5878), (-0.891,0.454), (-0.9511,0.309), (-0.9877,0.1564),
        (-1,0), (-0.9877,-0.1564), (-0.9511,-0.309), (-0.891,-0.454), (-0.809,-0.5878),
        (-0.7071,-0.7071), (-0.5878,-0.809), (-0.454,-0.891), (-0.309,-0.9511), (-0.1564,-0.9877),
    ];

    private void DrawDonut(Canvas canvas, A2UiChartModel model)
    {
        var centerX = ChartWidth / 2;
        var centerY = ChartHeight / 2;
        var total = 0.0;
        foreach (var point in model.Points)
            foreach (var value in point.Values) total += Math.Max(0, value);
        if (total <= 0) total = 1;
        var cumulative = new double[model.Points.Length];
        var sum = 0.0;
        for (var i = 0; i < model.Points.Length; i++)
        {
            var point = model.Points[i];
            var own = 0.0;
            foreach (var value in point.Values) own += Math.Max(0, value);
            sum += own;
            cumulative[i] = sum / total;
        }
        var count = CirclePoints.Length;
        for (var k = 0; k < count; k++)
        {
            var fraction = (k + 0.5) / count;
            var index = -1;
            for (var i = 0; i < cumulative.Length; i++)
            {
                if (fraction > cumulative[i]) continue;
                index = i;
                break;
            }
            if (index < 0) index = cumulative.Length - 1;
            var (x, y) = CirclePoints[k];
            var brush = SeriesBrush(index);
            AddCell(canvas, centerX + x * 56 - 6, centerY + y * 56 - 6, 12, 12, brush, 5);
            AddCell(canvas, centerX + x * 42 - 6, centerY + y * 42 - 6, 12, 12, brush, 5);
        }
    }

    private FrameworkElement ChartLabels(A2UiChartModel model)
    {
        var labels = new Grid();
        var count = model.Points.Length;
        for (var i = 0; i < count; i++) labels.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < count; i++)
        {
            var cell = Label(model.Points[i].Label, 11, colors.Secondary);
            cell.TextAlignment = TextAlignment.Center;
            Grid.SetColumn(cell, i);
            labels.Children.Add(cell);
        }
        return labels;
    }

    private FrameworkElement ChartLegend(A2UiChartModel model)
    {
        var legend = new StackPanel { Spacing = 4 };
        for (var i = 0; i < model.Legend.Length; i++)
        {
            var item = model.Legend[i];
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            row.Children.Add(new Border
            {
                Width = 10, Height = 10, Background = SeriesBrush(i), CornerRadius = new CornerRadius(2),
            });
            row.Children.Add(Label(item.Label, 12, colors.Ink));
            row.Children.Add(Label(NumberText(item.Value), 12, colors.Secondary));
            legend.Children.Add(row);
        }
        return legend;
    }

    private static string NumberText(double value) =>
        value == Math.Floor(value) ? $"{value:F0}" : $"{value:F2}";

    private static void AddCell(Canvas canvas, double left, double top, double width, double height,
        Brush brush, double radius)
    {
        var cell = new Border
        {
            Width = width, Height = height, Background = brush, CornerRadius = new CornerRadius(radius),
        };
        canvas.Children.Add(cell);
        Canvas.SetLeft(cell, left);
        Canvas.SetTop(cell, top);
        Canvas.SetZIndex(cell, 0);
    }
}
