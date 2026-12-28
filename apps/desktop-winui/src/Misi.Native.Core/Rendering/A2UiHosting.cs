using System.Text.Json.Nodes;

namespace Misi.Native.Core.Rendering;

/// <summary>Where one A2UI surface is currently shown inside the desktop client.</summary>
public enum A2UiDockLocation
{
    Inline,
    Sidebar,
    Float,
}

/// <summary>Local docking rules reconciling the declared protocol placement with a local dock choice.</summary>
public static class A2UiDocking
{
    /// <summary>Reads a protocol placement, defaulting unknown values to inline.</summary>
    public static A2UiDockLocation Parse(string? placement) => placement switch
    {
        "sidebar" => A2UiDockLocation.Sidebar,
        "float" => A2UiDockLocation.Float,
        _ => A2UiDockLocation.Inline,
    };

    /// <summary>Protocol spelling of one dock location.</summary>
    public static string Text(A2UiDockLocation location) => location switch
    {
        A2UiDockLocation.Sidebar => "sidebar",
        A2UiDockLocation.Float => "float",
        _ => "inline",
    };

    /// <summary>Initial dock of a created surface from its declared placement.</summary>
    public static A2UiDockLocation Initial(string? placement) => Parse(placement);

    /// <summary>
    /// A server placement change moves the surface; an update that repeats the previous
    /// placement keeps the user's local dock choice.
    /// </summary>
    public static A2UiDockLocation Merge(A2UiDockLocation local, string? previousPlacement, string? nextPlacement)
        => previousPlacement == nextPlacement ? local : Parse(nextPlacement);
}

/// <summary>One declared chart series and its display label.</summary>
public sealed record A2UiChartSeries(string Key, string Label);

/// <summary>One chart datum with values aligned to the declared series order.</summary>
public sealed record A2UiChartPoint(string Label, double[] Values);

/// <summary>One legend row with its accumulated value.</summary>
public sealed record A2UiChartLegend(string Label, double Value);

/// <summary>Rendered chart kinds of the built-in A2UI catalog.</summary>
public static class A2UiChartKinds
{
    public const string Bar = "bar";
    public const string StackedBar = "stackedBar";
    public const string Line = "line";
    public const string Donut = "donut";
}

/// <summary>Pure normalized chart model shared by the desktop chart renderer and its tests.</summary>
public sealed record A2UiChartModel(string Title, string Kind, A2UiChartSeries[] Series,
    A2UiChartPoint[] Points, double Scale, double Floor, A2UiChartLegend[] Legend)
{
    /// <summary>Reads and normalizes chart props the same way the A2UI protocol catalog declares them.</summary>
    public static A2UiChartModel Read(string title, string? kindText, JsonArray? series, JsonArray? data, double? limit)
    {
        var kind = kindText == A2UiChartKinds.StackedBar || kindText == A2UiChartKinds.Line
            || kindText == A2UiChartKinds.Donut ? kindText! : A2UiChartKinds.Bar;
        var declared = new List<A2UiChartSeries>();
        if (series is not null)
        {
            foreach (var item in series.OfType<JsonObject>())
            {
                var key = A2UiExpressions.Text(item["key"]);
                if (key.Length == 0) continue;
                var label = A2UiExpressions.Text(item["label"]);
                declared.Add(new A2UiChartSeries(key, label.Length > 0 ? label : key));
            }
        }
        if (declared.Count == 0) declared.Add(new A2UiChartSeries("value", "数值"));
        var seriesList = declared.ToArray();
        var points = new List<A2UiChartPoint>();
        if (data is not null)
        {
            foreach (var item in data.OfType<JsonObject>())
            {
                var values = new double[seriesList.Length];
                for (var i = 0; i < seriesList.Length; i++)
                {
                    var number = A2UiExpressions.Number(item[seriesList[i].Key]);
                    values[i] = number is double value && double.IsFinite(value) ? value : 0;
                }
                points.Add(new A2UiChartPoint(A2UiExpressions.Text(item["label"]), values));
            }
        }
        var pointList = points.ToArray();
        var (top, bottom) = DomainOf(kind, pointList);
        var scale = limit is double limitValue && double.IsFinite(limitValue) && limitValue > top
            ? limitValue : top;
        scale = Math.Max(1, scale);
        var legend = new List<A2UiChartLegend>();
        if (kind == A2UiChartKinds.Donut)
        {
            foreach (var point in pointList)
                legend.Add(new A2UiChartLegend(point.Label, Sum(point.Values)));
        }
        else
        {
            for (var i = 0; i < seriesList.Length; i++)
            {
                var total = 0.0;
                foreach (var point in pointList) total += point.Values[i];
                legend.Add(new A2UiChartLegend(seriesList[i].Label, total));
            }
        }
        return new A2UiChartModel(title, kind, seriesList, pointList, scale, Math.Min(0, bottom), legend.ToArray());
    }

    /// <summary>
    /// Plotted value domain. Grouped bars and lines reach the largest single datum, stacked bars the
    /// largest running total, so a loss keeps its own magnitude instead of being folded into growth.
    /// </summary>
    private static (double Top, double Bottom) DomainOf(string kind, A2UiChartPoint[] points)
    {
        var top = 0.0;
        var bottom = 0.0;
        foreach (var point in points)
        {
            if (kind == A2UiChartKinds.StackedBar)
            {
                var running = 0.0;
                foreach (var value in point.Values)
                {
                    running += value;
                    top = Math.Max(top, running);
                    bottom = Math.Min(bottom, running);
                }
                continue;
            }
            foreach (var value in point.Values)
            {
                if (kind == A2UiChartKinds.Donut)
                {
                    // A ring only shows non-negative shares, so a loss never moves its domain.
                    top = Math.Max(top, value);
                    continue;
                }
                top = Math.Max(top, value);
                bottom = Math.Min(bottom, value);
            }
        }
        return (top, bottom);
    }

    private static double Sum(double[] values)
    {
        var total = 0.0;
        foreach (var value in values) total += value;
        return total;
    }
}
