using System.Globalization;
using System.Net;
using System.Text;
using AccountingSoftware.Core;

namespace AccountingSoftware.Reports;

/// <summary>Renders a <see cref="ReportResult"/> as one self-contained HTML document (inline CSS, SVG charts, no scripts).</summary>
public static class HtmlReportRenderer
{
    private const string Css = """
        body{font-family:system-ui,-apple-system,"Segoe UI",sans-serif;font-size:14px;color:#1c1c1c;margin:1.5em}
        h1{font-size:1.5em;margin:0}h2{font-size:1.1em;margin:1.2em 0 .4em}.sub{color:#555;margin:.2em 0 1em}
        .hdr{color:#555;font-size:.9em;margin-bottom:.8em}.notice{background:#fff6d6;border:1px solid #e3c96a;padding:.5em .8em;margin:.5em 0}
        table{border-collapse:collapse;margin:.3em 0 1em}th,td{padding:.2em .7em;text-align:left;vertical-align:top}
        th{border-bottom:2px solid #444}td.n,th.n{text-align:right;white-space:nowrap;font-variant-numeric:tabular-nums}
        tr.header td{font-weight:600;padding-top:.6em}tr.subtotal td{font-weight:600;border-top:1px solid #999}
        tr.total td{font-weight:700;border-top:2px solid #444}tr.note td{font-style:italic;color:#555}tr.spacer td{height:.6em}
        .neg{color:#b00020}.grid{display:grid;gap:1.5em;align-items:start}.detail{color:#666;font-size:.85em}
        .legend span{display:inline-block;margin-right:1em}.legend i{display:inline-block;width:.8em;height:.8em;margin-right:.3em}
        .opts{font-size:.85em;color:#555}
        """;

    private static readonly string[] Palette = { "#3366cc", "#dc3912", "#ff9900", "#109618", "#990099", "#0099c6", "#dd4477", "#66aa00", "#b82e2e", "#316395", "#994499", "#22aa99" };

    /// <summary>Renders the result.</summary>
    public static string Render(ReportResult result, ReportFormat? format = null)
    {
        format = (format ?? ReportFormat.Default).ForResult(result);
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html>\n<html lang=\"en\"><head><meta charset=\"utf-8\"><title>").Append(E(result.Title)).Append("</title><style>").Append(Css).Append("</style></head><body>\n");
        if (result.Header is { } h && (h.Company.Length > 0 || h.Preparer.Length > 0 || h.PreparedFor.Length > 0))
        {
            sb.Append("<div class=\"hdr\">");
            if (h.Company.Length > 0) sb.Append(E(h.Company)).Append(' ');
            if (h.Preparer.Length > 0) sb.Append("&middot; Prepared by ").Append(E(h.Preparer)).Append(' ');
            if (h.PreparedFor.Length > 0) sb.Append("&middot; Prepared for ").Append(E(h.PreparedFor));
            sb.Append("</div>\n");
        }
        sb.Append("<h1>").Append(E(result.Title)).Append("</h1>\n");
        if (result.Subtitle.Length > 0) sb.Append("<div class=\"sub\">").Append(E(result.Subtitle)).Append("</div>\n");
        foreach (var n in result.Notices) sb.Append("<div class=\"notice\">").Append(E(n)).Append("</div>\n");
        foreach (var s in result.Sections) Section(sb, s, format, 2);
        if (result.Header is { Comments.Length: > 0 } hc) sb.Append("<p>").Append(E(hc.Comments)).Append("</p>\n");
        if (result.OptionSummary.Count > 0)
        {
            sb.Append("<h2>Report options</h2><table class=\"opts\">");
            foreach (var (k, v) in result.OptionSummary) sb.Append("<tr><td>").Append(E(k)).Append("</td><td>").Append(E(v)).Append("</td></tr>");
            sb.Append("</table>\n");
        }
        sb.Append("<div class=\"hdr\">Generated ").Append(result.GeneratedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)).Append("</div>\n</body></html>\n");
        return sb.ToString();
    }

    private static string E(string? s) => WebUtility.HtmlEncode(s ?? "");

    private static void Section(StringBuilder sb, ReportSection s, ReportFormat f, int level)
    {
        sb.Append("<section id=\"").Append(E(s.Id)).Append('"');
        if (s.ColumnSpan > 1) sb.Append(" style=\"grid-column:span ").Append(s.ColumnSpan).Append('"');
        sb.Append(">\n");
        if (!string.IsNullOrEmpty(s.Title)) sb.Append("<h").Append(Math.Min(level, 6)).Append('>').Append(E(s.Title)).Append("</h").Append(Math.Min(level, 6)).Append(">\n");
        foreach (var p in s.Text) sb.Append("<p>").Append(E(p)).Append("</p>\n");
        if (s.Chart is not null) Chart(sb, s.Chart, f);
        if (s.Rows.Count > 0 || s.Columns.Count > 0)
        {
            sb.Append("<table>");
            if (s.Columns.Any(c => c.Heading.Length > 0))
            {
                sb.Append("<thead><tr>");
                foreach (var c in s.Columns) sb.Append(c.Numeric ? "<th class=\"n\">" : "<th>").Append(E(c.Heading)).Append("</th>");
                sb.Append("</tr></thead>");
            }
            sb.Append("<tbody>\n");
            foreach (var r in s.Rows)
            {
                sb.Append("<tr class=\"").Append(r.Kind.ToString().ToLowerInvariant()).Append("\">");
                int cellIndex = 0;
                foreach (var c in r.Cells)
                {
                    bool first = cellIndex++ == r.IndentColumn;
                    bool numeric = c.Kind is CellKind.Amount or CellKind.Number or CellKind.Percent;
                    sb.Append("<td");
                    string cls = (numeric ? "n" : "") + (numeric && c.Value is { IsNegative: true } ? " neg" : "");
                    if (cls.Length > 0) sb.Append(" class=\"").Append(cls.Trim()).Append('"');
                    if (c.Span > 1) sb.Append(" colspan=\"").Append(c.Span).Append('"');
                    if (first && r.Indent > 0) sb.Append(" style=\"padding-left:").Append((0.7 + 1.2 * r.Indent).ToString("0.0", CultureInfo.InvariantCulture)).Append("em\"");
                    sb.Append('>');
                    if (c.Kind == CellKind.Amount && c.Detail is { Count: > 0 })
                    {
                        sb.Append(E(f.Amount(c.Value ?? Rational.Zero, c.Commodity))).Append(" <span class=\"detail\">(")
                          .Append(E(string.Join(", ", c.Detail.Select(d => f.Amount(d.Amount, d.Commodity, true))))).Append(")</span>");
                    }
                    else sb.Append(E(c.Format(f)));
                    sb.Append("</td>");
                }
                sb.Append("</tr>\n");
            }
            sb.Append("</tbody></table>\n");
        }
        if (s.Children.Count > 0)
        {
            sb.Append("<div class=\"grid\" style=\"grid-template-columns:repeat(").Append(Math.Max(1, s.LayoutColumns)).Append(",minmax(0,1fr))\">\n");
            foreach (var c in s.Children) Section(sb, c, f, level + 1);
            sb.Append("</div>\n");
        }
        sb.Append("</section>\n");
    }

    private static string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    private static void Chart(StringBuilder sb, ChartData c, ReportFormat f)
    {
        const double W = 720, H = 320, L = 70, R = 10, T = 10, B = 40;
        if (c.Series.Count == 0 || c.Categories.Count == 0) return;
        sb.Append("<figure>");
        if (c.Title.Length > 0) sb.Append("<figcaption>").Append(E(c.Title)).Append("</figcaption>");
        sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 ").Append(N(W)).Append(' ').Append(N(H)).Append("\" width=\"").Append(N(W)).Append("\" role=\"img\">");
        int n = c.Categories.Count;
        if (c.Kind == ChartKind.Pie)
        {
            var values = c.Series[0].Values.Select(v => Math.Max(0, v.ToDouble())).ToList();
            double total = values.Sum(), angle = -Math.PI / 2, cx = W / 2, cy = H / 2, rad = H / 2 - 15;
            for (int i = 0; i < values.Count && total > 0; i++)
            {
                double sweep = values[i] / total * 2 * Math.PI;
                if (sweep <= 0) continue;
                string color = Palette[i % Palette.Length];
                if (sweep >= 2 * Math.PI - 1e-9) sb.Append("<circle cx=\"").Append(N(cx)).Append("\" cy=\"").Append(N(cy)).Append("\" r=\"").Append(N(rad)).Append("\" fill=\"").Append(color).Append("\"/>");
                else
                {
                    double x1 = cx + rad * Math.Cos(angle), y1 = cy + rad * Math.Sin(angle), x2 = cx + rad * Math.Cos(angle + sweep), y2 = cy + rad * Math.Sin(angle + sweep);
                    sb.Append("<path d=\"M").Append(N(cx)).Append(' ').Append(N(cy)).Append(" L").Append(N(x1)).Append(' ').Append(N(y1)).Append(" A").Append(N(rad)).Append(' ').Append(N(rad))
                      .Append(" 0 ").Append(sweep > Math.PI ? 1 : 0).Append(" 1 ").Append(N(x2)).Append(' ').Append(N(y2)).Append(" Z\" fill=\"").Append(color).Append("\"/>");
                }
                angle += sweep;
            }
            sb.Append("</svg><div class=\"legend\">");
            for (int i = 0; i < n; i++)
                sb.Append("<span><i style=\"background:").Append(Palette[i % Palette.Length]).Append("\"></i>").Append(E(c.Categories[i])).Append(": ")
                  .Append(E(f.Amount(i < c.Series[0].Values.Count ? c.Series[0].Values[i] : Rational.Zero, c.Currency))).Append("</span>");
            sb.Append("</div></figure>\n");
            return;
        }
        var data = c.Series.Select(s => Enumerable.Range(0, n).Select(i => i < s.Values.Count ? s.Values[i].ToDouble() : 0).ToArray()).ToList();
        double max = 0, min = 0;
        for (int i = 0; i < n; i++)
        {
            if (c.Kind == ChartKind.StackedBar)
            {
                max = Math.Max(max, data.Sum(d => Math.Max(0, d[i])));
                min = Math.Min(min, data.Sum(d => Math.Min(0, d[i])));
            }
            else foreach (var d in data) { max = Math.Max(max, d[i]); min = Math.Min(min, d[i]); }
        }
        if (max - min <= 0) max = min + 1;
        double pw = W - L - R, ph = H - T - B;
        double Y(double v) => T + ph * (max - v) / (max - min);
        for (int g = 0; g <= 4; g++)
        {
            double v = min + (max - min) * g / 4, y = Y(v);
            sb.Append("<line x1=\"").Append(N(L)).Append("\" x2=\"").Append(N(W - R)).Append("\" y1=\"").Append(N(y)).Append("\" y2=\"").Append(N(y)).Append("\" stroke=\"#ddd\"/>");
            sb.Append("<text x=\"").Append(N(L - 5)).Append("\" y=\"").Append(N(y + 4)).Append("\" font-size=\"10\" text-anchor=\"end\">").Append(E(v.ToString("#,0.##", CultureInfo.InvariantCulture))).Append("</text>");
        }
        double slot = pw / n;
        int labelEvery = Math.Max(1, (int)Math.Ceiling(n / 12.0));
        for (int i = 0; i < n; i += labelEvery)
            sb.Append("<text x=\"").Append(N(L + slot * (i + 0.5))).Append("\" y=\"").Append(N(H - B + 15)).Append("\" font-size=\"10\" text-anchor=\"middle\">").Append(E(c.Categories[i])).Append("</text>");
        if (c.Kind == ChartKind.Line)
        {
            for (int s = 0; s < data.Count; s++)
            {
                sb.Append("<polyline fill=\"none\" stroke-width=\"1.5\" stroke=\"").Append(Palette[s % Palette.Length]).Append("\" points=\"");
                for (int i = 0; i < n; i++) sb.Append(N(L + slot * (i + 0.5))).Append(',').Append(N(Y(data[s][i]))).Append(' ');
                sb.Append("\"/>");
            }
        }
        else
        {
            for (int i = 0; i < n; i++)
            {
                double pos = 0, neg = 0;
                for (int s = 0; s < data.Count; s++)
                {
                    double v = data[s][i];
                    if (v == 0) continue;
                    double x, w, y0, y1;
                    if (c.Kind == ChartKind.StackedBar)
                    {
                        x = L + slot * i + slot * 0.15; w = slot * 0.7;
                        if (v > 0) { y0 = Y(pos); pos += v; y1 = Y(pos); } else { y0 = Y(neg); neg += v; y1 = Y(neg); }
                    }
                    else
                    {
                        w = slot * 0.8 / data.Count; x = L + slot * i + slot * 0.1 + w * s;
                        y0 = Y(0); y1 = Y(v);
                    }
                    sb.Append("<rect x=\"").Append(N(x)).Append("\" y=\"").Append(N(Math.Min(y0, y1))).Append("\" width=\"").Append(N(w)).Append("\" height=\"").Append(N(Math.Abs(y1 - y0)))
                      .Append("\" fill=\"").Append(Palette[s % Palette.Length]).Append("\"/>");
                }
            }
        }
        sb.Append("<line x1=\"").Append(N(L)).Append("\" x2=\"").Append(N(W - R)).Append("\" y1=\"").Append(N(Y(0))).Append("\" y2=\"").Append(N(Y(0))).Append("\" stroke=\"#444\"/>");
        sb.Append("</svg><div class=\"legend\">");
        for (int s = 0; s < c.Series.Count; s++)
            sb.Append("<span><i style=\"background:").Append(Palette[s % Palette.Length]).Append("\"></i>").Append(E(c.Series[s].Name)).Append("</span>");
        sb.Append("</div></figure>\n");
    }
}

/// <summary>Renders a <see cref="ReportResult"/> as CSV (RFC 4180 quoting, CRLF line ends, invariant plain numbers).</summary>
public static class CsvReportRenderer
{
    private static readonly ReportFormat Plain = new() { GroupDigits = false };

    /// <summary>Renders the result: title lines, then every section as a block (title, header row, rows) separated by blank lines.</summary>
    public static string Render(ReportResult result, ReportFormat? format = null)
    {
        format ??= Plain;   // numbers stay plain in CSV: no commodity suffix
        var sb = new StringBuilder();
        Line(sb, new[] { result.Title });
        if (result.Subtitle.Length > 0) Line(sb, new[] { result.Subtitle });
        foreach (var n in result.Notices) Line(sb, new[] { n });
        foreach (var s in result.Sections) Section(sb, s, format);
        return sb.ToString();
    }

    private static void Section(StringBuilder sb, ReportSection s, ReportFormat f)
    {
        bool any = !string.IsNullOrEmpty(s.Title) || s.Rows.Count > 0 || s.Text.Count > 0 || s.Chart is not null;
        if (any) sb.Append("\r\n");
        if (!string.IsNullOrEmpty(s.Title)) Line(sb, new[] { s.Title! });
        foreach (var t in s.Text) Line(sb, new[] { t });
        if (s.Chart is { } c && s.Rows.Count == 0)
        {
            Line(sb, new[] { "" }.Concat(c.Series.Select(x => x.Name)));
            for (int i = 0; i < c.Categories.Count; i++)
                Line(sb, new[] { c.Categories[i] }.Concat(c.Series.Select(x => i < x.Values.Count ? f.Amount(x.Values[i], c.Currency) : "")));
        }
        if (s.Columns.Any(col => col.Heading.Length > 0)) Line(sb, s.Columns.Select(col => col.Heading));
        foreach (var r in s.Rows)
        {
            if (r.Kind == RowKind.Spacer) continue;
            var cells = new List<string>();
            foreach (var cell in r.Cells)
            {
                cells.Add(cell.Kind == CellKind.Amount ? f.Amount(cell.Value ?? Rational.Zero, cell.Commodity) : cell.Format(f));
                for (int i = 1; i < cell.Span; i++) cells.Add("");
            }
            Line(sb, cells);
        }
        foreach (var child in s.Children) Section(sb, child, f);
    }

    private static void Line(StringBuilder sb, IEnumerable<string> fields) =>
        sb.Append(string.Join(",", fields.Select(Quote))).Append("\r\n");

    /// <summary>Quotes one CSV field when needed.</summary>
    public static string Quote(string? field)
    {
        field ??= "";
        return field.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0 || (field.Length > 0 && (field[0] == ' ' || field[^1] == ' '))
            ? "\"" + field.Replace("\"", "\"\"") + "\"" : field;
    }
}

/// <summary>Renders a <see cref="ReportResult"/> as plain text with aligned columns.</summary>
public static class TextReportRenderer
{
    /// <summary>Renders the result.</summary>
    public static string Render(ReportResult result, ReportFormat? format = null)
    {
        format = (format ?? ReportFormat.Default).ForResult(result);
        var sb = new StringBuilder();
        sb.AppendLine(result.Title);
        if (result.Subtitle.Length > 0) sb.AppendLine(result.Subtitle);
        sb.AppendLine(new string('=', Math.Max(result.Title.Length, result.Subtitle.Length)));
        foreach (var n in result.Notices) sb.AppendLine("* " + n);
        foreach (var s in result.Sections) Section(sb, s, format);
        return sb.ToString();
    }

    private static void Section(StringBuilder sb, ReportSection s, ReportFormat f)
    {
        if (!string.IsNullOrEmpty(s.Title)) { sb.AppendLine(); sb.AppendLine(s.Title); sb.AppendLine(new string('-', s.Title!.Length)); }
        foreach (var t in s.Text) sb.AppendLine(t);
        if (s.Chart is { } c && s.Rows.Count == 0)
        {
            foreach (var series in c.Series)
                for (int i = 0; i < c.Categories.Count && i < series.Values.Count; i++)
                    sb.AppendLine($"{c.Categories[i]}  {series.Name}: {f.Amount(series.Values[i], c.Currency)}");
        }
        if (s.Rows.Count > 0)
        {
            // expand rows to a grid of strings, one entry per column
            int cols = Math.Max(s.Columns.Count, s.Rows.Max(r => r.Cells.Sum(x => x.Span)));
            var numeric = new bool[cols];
            for (int i = 0; i < s.Columns.Count; i++) numeric[i] = s.Columns[i].Numeric;
            var grid = new List<(ReportRow? Row, string[] Cells)>();
            if (s.Columns.Any(col => col.Heading.Length > 0))
                grid.Add((null, Enumerable.Range(0, cols).Select(i => i < s.Columns.Count ? s.Columns[i].Heading : "").ToArray()));
            foreach (var r in s.Rows)
            {
                var line = new string[cols];
                Array.Fill(line, "");
                int at = 0;
                foreach (var cell in r.Cells)
                {
                    if (at >= cols) break;
                    string text = cell.Format(f);
                    if (at == r.IndentColumn) text = new string(' ', 2 * r.Indent) + text;
                    line[at] = text;
                    if (cell.Kind is CellKind.Amount or CellKind.Number or CellKind.Percent) numeric[at] = true;
                    at += cell.Span;
                }
                grid.Add((r, line));
            }
            var width = new int[cols];
            foreach (var (row, line) in grid)
                for (int i = 0; i < cols; i++)
                    if (row?.Kind != RowKind.Note && !(row is not null && row.Cells.Count == 1 && row.Cells[0].Span > 1)) width[i] = Math.Max(width[i], line[i].Length);
            foreach (var (row, line) in grid)
            {
                if (row?.Kind is RowKind.Total or RowKind.Subtotal) sb.AppendLine(string.Join("  ", width.Select(w => new string('-', w))).TrimEnd());
                var parts = new List<string>();
                for (int i = 0; i < cols; i++) parts.Add(numeric[i] && row is not null ? line[i].PadLeft(width[i]) : line[i].PadRight(width[i]));
                sb.AppendLine(string.Join("  ", parts).TrimEnd());
                if (row is null) sb.AppendLine(string.Join("  ", width.Select(w => new string('-', w))).TrimEnd());
            }
        }
        foreach (var child in s.Children) Section(sb, child, f);
    }
}
