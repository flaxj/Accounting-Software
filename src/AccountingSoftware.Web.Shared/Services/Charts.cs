using System.Globalization;
using AccountingSoftware.Core;
using AccountingSoftware.Reports;

namespace AccountingSoftware.Web.Shared.Services;

/// <summary>One series of a bar or line chart: a name and one value per category.</summary>
public sealed record ChartSeriesModel(string Name, IReadOnlyList<double> Values);

/// <summary>One slice of a pie chart.</summary>
public sealed record PieSlice(string Label, double Value);

/// <summary>Geometry helpers shared by the SVG chart components.</summary>
public static class ChartMath
{
    /// <summary>Number of categorical colours (<c>--series-1</c> .. <c>--series-8</c>); further series fold into "Other".</summary>
    public const int MaxSeries = 8;

    public static string Color(int index) => $"var(--series-{index % MaxSeries + 1})";

    /// <summary>Invariant number for SVG attributes.</summary>
    public static string F(double v) => Math.Round(v, 2).ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// An SVG text element as markup. (Razor reserves the tag name "text" inside code blocks, so chart components
    /// cannot write it literally.)
    /// </summary>
    public static Microsoft.AspNetCore.Components.MarkupString Text(double x, double y, string anchor, string content, string cssClass = "chart-tick") =>
        new($"<text class=\"{cssClass}\" x=\"{F(x)}\" y=\"{F(y)}\" text-anchor=\"{anchor}\">{System.Net.WebUtility.HtmlEncode(content)}</text>");

    /// <summary>A "nice" axis: lower bound, upper bound and step covering [min, max] and always including zero.</summary>
    public static (double Min, double Max, double Step) Axis(double min, double max, int targetTicks = 5)
    {
        if (double.IsNaN(min) || double.IsInfinity(min)) min = 0;
        if (double.IsNaN(max) || double.IsInfinity(max)) max = 0;
        min = Math.Min(0, min); max = Math.Max(0, max);
        if (max - min < 1e-9) max = min + 1;
        double raw = (max - min) / Math.Max(1, targetTicks);
        double mag = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        double norm = raw / mag;
        double step = (norm <= 1 ? 1 : norm <= 2 ? 2 : norm <= 2.5 ? 2.5 : norm <= 5 ? 5 : 10) * mag;
        return (Math.Floor(min / step) * step, Math.Ceiling(max / step) * step, step);
    }

    public static IEnumerable<double> Ticks((double Min, double Max, double Step) axis)
    {
        for (double v = axis.Min; v <= axis.Max + axis.Step / 1000; v += axis.Step) yield return Math.Abs(v) < axis.Step / 1000 ? 0 : v;
    }

    /// <summary>Compact axis label: 1,200 / 12.5k / 3.4M.</summary>
    public static string AxisLabel(double v)
    {
        double a = Math.Abs(v);
        if (a >= 1_000_000) return (v / 1_000_000).ToString("0.#", CultureInfo.InvariantCulture) + "M";
        if (a >= 10_000) return (v / 1000).ToString("0.#", CultureInfo.InvariantCulture) + "k";
        return v.ToString(a < 10 && a != Math.Floor(a) ? "0.##" : "#,0", CultureInfo.InvariantCulture);
    }

    /// <summary>Tooltip value with two decimals and digit grouping.</summary>
    public static string ValueLabel(double v) => v.ToString("#,0.00", CultureInfo.InvariantCulture);

    /// <summary>Keeps the first <see cref="MaxSeries"/> - 1 series and sums the rest into "Other".</summary>
    public static IReadOnlyList<ChartSeriesModel> Fold(IReadOnlyList<ChartSeriesModel> series)
    {
        if (series.Count <= MaxSeries) return series;
        var kept = series.Take(MaxSeries - 1).ToList();
        int n = series.Max(s => s.Values.Count);
        var other = new double[n];
        foreach (var s in series.Skip(MaxSeries - 1))
            for (int i = 0; i < s.Values.Count; i++) other[i] += s.Values[i];
        kept.Add(new ChartSeriesModel("Other", other));
        return kept;
    }

    /// <summary>Category labels of a Reports chart: its categories, or its dates in ISO form.</summary>
    public static IReadOnlyList<string> Categories(ChartData chart) =>
        chart.Categories.Count > 0 ? chart.Categories : chart.Dates.Select(d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).ToList();

    /// <summary>Series of a Reports chart as plain doubles (geometry only; exact figures stay in the report's tables).</summary>
    public static IReadOnlyList<ChartSeriesModel> Series(ChartData chart) =>
        chart.Series.Select(s => new ChartSeriesModel(s.Name, s.Values.Select(v => v.ToDouble()).ToList())).ToList();
}
