using System.Globalization;
using AccountingSoftware.Core;

namespace AccountingSoftware.Reports;

/// <summary>Role of a row in a report table.</summary>
public enum RowKind
{
    /// <summary>Group or section heading.</summary>
    Header,
    /// <summary>Ordinary data row.</summary>
    Data,
    /// <summary>Subtotal of a group.</summary>
    Subtotal,
    /// <summary>Section or grand total.</summary>
    Total,
    /// <summary>Free text spanning the table.</summary>
    Note,
    /// <summary>Empty separator row.</summary>
    Spacer,
}

/// <summary>What a cell holds.</summary>
public enum CellKind
{
    /// <summary>Plain text.</summary>
    Text,
    /// <summary>Money or quantity in a commodity.</summary>
    Amount,
    /// <summary>Plain number (price, units, rate).</summary>
    Number,
    /// <summary>Ratio shown as a percentage (0.25 = 25 %).</summary>
    Percent,
    /// <summary>Calendar date.</summary>
    Date,
    /// <summary>Empty cell.</summary>
    Blank,
}

/// <summary>One cell of a report table.</summary>
public sealed record ReportCell
{
    /// <summary>What the cell holds.</summary>
    public CellKind Kind { get; init; } = CellKind.Text;
    /// <summary>Text (text cells) or an optional suffix/marker for numeric cells.</summary>
    public string? Text { get; init; }
    /// <summary>Exact numeric value of amount, number and percent cells.</summary>
    public Rational? Value { get; init; }
    /// <summary>Commodity of an amount cell.</summary>
    public Commodity? Commodity { get; init; }
    /// <summary>Date of a date cell.</summary>
    public DateOnly? Date { get; init; }
    /// <summary>Per-commodity amounts shown beside the converted total (foreign-currency detail).</summary>
    public IReadOnlyList<Monetary>? Detail { get; init; }
    /// <summary>Number of table columns the cell spans.</summary>
    public int Span { get; init; } = 1;
    /// <summary>Id of the account, transaction or entity the cell links to.</summary>
    public Guid? LinkId { get; init; }
    /// <summary>Decimal places for number cells (default: as needed, at most 6).</summary>
    public int? Places { get; init; }

    /// <summary>An empty cell.</summary>
    public static ReportCell Blank { get; } = new() { Kind = CellKind.Blank };
    /// <summary>A text cell.</summary>
    public static ReportCell Label(string? text, Guid? link = null, int span = 1) => new() { Kind = CellKind.Text, Text = text ?? "", LinkId = link, Span = span };
    /// <summary>An amount cell.</summary>
    public static ReportCell Amount(Rational value, Commodity commodity, IReadOnlyList<Monetary>? detail = null) => new() { Kind = CellKind.Amount, Value = value, Commodity = commodity, Detail = detail };
    /// <summary>An amount cell.</summary>
    public static ReportCell Amount(Monetary m) => Amount(m.Amount, m.Commodity);
    /// <summary>An amount cell, or a blank one when the value is null.</summary>
    public static ReportCell AmountOrBlank(Rational? value, Commodity commodity) => value is { } v ? Amount(v, commodity) : Blank;
    /// <summary>A plain number cell.</summary>
    public static ReportCell Number(Rational value, int? places = null, string? marker = null) => new() { Kind = CellKind.Number, Value = value, Places = places, Text = marker };
    /// <summary>A percentage cell (ratio in, e.g. 0.25).</summary>
    public static ReportCell Percent(Rational? ratio) => ratio is { } r ? new() { Kind = CellKind.Percent, Value = r } : Blank;
    /// <summary>A date cell.</summary>
    public static ReportCell Day(DateOnly? date) => date is { } d ? new() { Kind = CellKind.Date, Date = d } : Blank;

    /// <summary>The cell as display text.</summary>
    public string Format(ReportFormat? format = null)
    {
        format ??= ReportFormat.Default;
        switch (Kind)
        {
            case CellKind.Amount:
                var s = format.Amount(Value ?? Rational.Zero, Commodity);
                if (Detail is { Count: > 0 }) s += " (" + string.Join(", ", Detail.Select(d => format.Amount(d.Amount, d.Commodity, alwaysCode: true))) + ")";
                return s;
            case CellKind.Number: return format.Number(Value ?? Rational.Zero, Places) + Text;
            case CellKind.Percent: return format.Number((Value ?? Rational.Zero) * 100, 2) + "%";
            case CellKind.Date: return Date is { } d ? format.Date(d) : "";
            case CellKind.Blank: return "";
            default: return Text ?? "";
        }
    }
}

/// <summary>One row of a report table.</summary>
public sealed class ReportRow
{
    /// <summary>Role of the row.</summary>
    public RowKind Kind { get; init; } = RowKind.Data;
    /// <summary>Indentation level of the first cell (account depth).</summary>
    public int Indent { get; init; }
    /// <summary>Index of the cell the indentation applies to (default: the first).</summary>
    public int IndentColumn { get; init; }
    /// <summary>Cells, left to right (spans count towards the column total).</summary>
    public List<ReportCell> Cells { get; init; } = new();
    /// <summary>The account the row is about, if any.</summary>
    public Guid? AccountId { get; init; }
    /// <summary>The transaction the row is about, if any.</summary>
    public Guid? TransactionId { get; init; }
    /// <summary>The split the row is about, if any.</summary>
    public Guid? SplitId { get; init; }

    /// <summary>The cell under the column with the given index, honouring spans; null when out of range.</summary>
    public ReportCell? CellAt(int column)
    {
        int i = 0;
        foreach (var c in Cells) { if (column < i + c.Span) return c; i += c.Span; }
        return null;
    }
}

/// <summary>A table column.</summary>
public sealed record ReportColumn(string Key, string Heading, bool Numeric = false);

/// <summary>Kind of chart.</summary>
public enum ChartKind
{
    /// <summary>Grouped bars.</summary>
    Bar,
    /// <summary>Stacked bars.</summary>
    StackedBar,
    /// <summary>Lines.</summary>
    Line,
    /// <summary>Pie: one series, one slice per category.</summary>
    Pie,
}

/// <summary>One series of a chart.</summary>
public sealed record ChartSeries(string Name, IReadOnlyList<Rational> Values, Guid? AccountId = null);

/// <summary>Chart data: categories on the x axis (or pie slices) and one or more series of exact values.</summary>
public sealed class ChartData
{
    /// <summary>Kind of chart.</summary>
    public ChartKind Kind { get; init; }
    /// <summary>Title.</summary>
    public string Title { get; init; } = "";
    /// <summary>Category labels (dates as ISO text, or slice names).</summary>
    public IReadOnlyList<string> Categories { get; init; } = Array.Empty<string>();
    /// <summary>The dates behind the categories of a time series (empty otherwise).</summary>
    public IReadOnlyList<DateOnly> Dates { get; init; } = Array.Empty<DateOnly>();
    /// <summary>Series.</summary>
    public IReadOnlyList<ChartSeries> Series { get; init; } = Array.Empty<ChartSeries>();
    /// <summary>Commodity of the values.</summary>
    public Commodity? Currency { get; init; }
}

/// <summary>A block of a report: a table, text, a chart, or a container of child sections laid out in columns.</summary>
public sealed class ReportSection
{
    /// <summary>Stable identifier within the report (e.g. "assets").</summary>
    public string Id { get; init; } = "";
    /// <summary>Heading; null for none.</summary>
    public string? Title { get; set; }
    /// <summary>Table columns (empty for text-only sections).</summary>
    public List<ReportColumn> Columns { get; init; } = new();
    /// <summary>Table rows.</summary>
    public List<ReportRow> Rows { get; init; } = new();
    /// <summary>Paragraphs shown before the table.</summary>
    public List<string> Text { get; init; } = new();
    /// <summary>Chart, if the section has one.</summary>
    public ChartData? Chart { get; set; }
    /// <summary>Child sections (two-column statements, dashboards).</summary>
    public List<ReportSection> Children { get; init; } = new();
    /// <summary>Number of grid columns the children are laid out in (1 = stacked).</summary>
    public int LayoutColumns { get; set; } = 1;
    /// <summary>Grid columns this section spans inside its parent.</summary>
    public int ColumnSpan { get; set; } = 1;

    /// <summary>Adds a row.</summary>
    public ReportRow Add(RowKind kind, int indent, params ReportCell[] cells)
    {
        var row = new ReportRow { Kind = kind, Indent = indent, Cells = cells.ToList() };
        Rows.Add(row);
        return row;
    }

    /// <summary>Adds a row tied to an account.</summary>
    public ReportRow Add(RowKind kind, int indent, Account account, params ReportCell[] cells)
    {
        var row = new ReportRow { Kind = kind, Indent = indent, Cells = cells.ToList(), AccountId = account.Id };
        Rows.Add(row);
        return row;
    }

    /// <summary>First row whose first cell has the given text; null when none.</summary>
    public ReportRow? FindRow(string label) => Rows.FirstOrDefault(r => r.Cells.Count > 0 && r.Cells[0].Text == label);
}

/// <summary>Header details shown with a report (who prepared it, for whom).</summary>
public sealed record ReportHeader(string Company, string Preparer, string PreparedFor, string Comments);

/// <summary>The structured output of a report run: render it with a UI component or one of the renderers.</summary>
public sealed class ReportResult
{
    /// <summary>Id of the report definition.</summary>
    public string ReportId { get; init; } = "";
    /// <summary>Title line.</summary>
    public string Title { get; set; } = "";
    /// <summary>Second title line (period, date).</summary>
    public string Subtitle { get; set; } = "";
    /// <summary>When the report was produced (book clock).</summary>
    public DateTimeOffset GeneratedAt { get; init; }
    /// <summary>Report currency, when the report has one.</summary>
    public Commodity? Currency { get; set; }
    /// <summary>Header details.</summary>
    public ReportHeader? Header { get; set; }
    /// <summary>Sections in display order.</summary>
    public List<ReportSection> Sections { get; init; } = new();
    /// <summary>Notices for the reader ("No accounts selected", missing prices, ...).</summary>
    public List<string> Notices { get; init; } = new();
    /// <summary>The report's typed data (e.g. <c>BalanceSheetData</c>); see the report's documentation.</summary>
    public object? Data { get; set; }
    /// <summary>The option values the report ran with, as stored text (for an options summary).</summary>
    public IReadOnlyDictionary<string, string> OptionSummary { get; set; } = new Dictionary<string, string>();

    /// <summary>The typed data, or an exception when it is of another type.</summary>
    public T GetData<T>() where T : class => Data as T ?? throw new AccountingException(ErrorCode.InvalidState, $"Report '{ReportId}' has no data of type {typeof(T).Name}.");

    /// <summary>Adds and returns a section.</summary>
    public ReportSection AddSection(string id, string? title = null, params ReportColumn[] columns)
    {
        var s = new ReportSection { Id = id, Title = title, Columns = columns.ToList() };
        Sections.Add(s);
        return s;
    }

    /// <summary>Finds a section by id at any depth; null when absent.</summary>
    public ReportSection? FindSection(string id)
    {
        static ReportSection? Find(IEnumerable<ReportSection> list, string id)
        {
            foreach (var s in list)
            {
                if (s.Id == id) return s;
                if (Find(s.Children, id) is { } hit) return hit;
            }
            return null;
        }
        return Find(Sections, id);
    }

    /// <summary>All charts of the report, in display order.</summary>
    public IEnumerable<ChartData> Charts
    {
        get
        {
            static IEnumerable<ChartData> Walk(IEnumerable<ReportSection> list)
            {
                foreach (var s in list)
                {
                    if (s.Chart is not null) yield return s.Chart;
                    foreach (var c in Walk(s.Children)) yield return c;
                }
            }
            return Walk(Sections);
        }
    }
}

/// <summary>Number and date formatting used by the renderers.</summary>
public sealed class ReportFormat
{
    /// <summary>Invariant formatting: ISO dates, "," thousands separator, "." decimal point.</summary>
    public static ReportFormat Default { get; } = new();

    /// <summary>Culture for digits, separators and dates.</summary>
    public CultureInfo Culture { get; init; } = CultureInfo.InvariantCulture;
    /// <summary>Date format string.</summary>
    public string DateFormat { get; init; } = "yyyy-MM-dd";
    /// <summary>Append the commodity mnemonic to every amount (default: only on detail amounts).</summary>
    public bool ShowCommodity { get; init; }
    /// <summary>Use a thousands separator.</summary>
    public bool GroupDigits { get; init; } = true;
    /// <summary>Show negative amounts in parentheses instead of with a minus sign.</summary>
    public bool NegativeInParentheses { get; init; }

    /// <summary>Formats a date.</summary>
    public string Date(DateOnly date) => date.ToString(DateFormat, Culture);

    /// <summary>
    /// The currency amounts are understood to be in: amounts in any other commodity get their mnemonic appended.
    /// The renderers set it to the result's <see cref="ReportResult.Currency"/> when it is not given.
    /// </summary>
    public Commodity? HomeCurrency { get; init; }

    /// <summary>This format with <see cref="HomeCurrency"/> defaulted to the result's currency.</summary>
    public ReportFormat ForResult(ReportResult result) => HomeCurrency is not null || result.Currency is null ? this : new ReportFormat
    {
        Culture = Culture, DateFormat = DateFormat, ShowCommodity = ShowCommodity, GroupDigits = GroupDigits,
        NegativeInParentheses = NegativeInParentheses, HomeCurrency = result.Currency,
    };

    /// <summary>Formats an amount with the commodity's decimal places.</summary>
    public string Amount(Rational value, Commodity? commodity, bool alwaysCode = false)
    {
        string s = Number(value, commodity is null ? 2 : Monetary.DecimalPlaces(commodity));
        return commodity is not null && (ShowCommodity || alwaysCode || (HomeCurrency is not null && !commodity.Equiv(HomeCurrency))) ? s + " " + commodity.Mnemonic : s;
    }

    /// <summary>Formats a number with a fixed number of places (null: as many as needed, at most six).</summary>
    public string Number(Rational value, int? places = null)
    {
        int p = places ?? NeededPlaces(value);
        string raw = value.Abs().ToDecimalString(p);
        bool negative = value.IsNegative && raw.Any(ch => ch is >= '1' and <= '9');
        int dot = raw.IndexOf('.');
        string whole = dot < 0 ? raw : raw[..dot], frac = dot < 0 ? "" : raw[(dot + 1)..];
        var nf = Culture.NumberFormat;
        if (GroupDigits && whole.Length > 3)
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < whole.Length; i++)
            {
                if (i > 0 && (whole.Length - i) % 3 == 0) sb.Append(nf.NumberGroupSeparator);
                sb.Append(whole[i]);
            }
            whole = sb.ToString();
        }
        string text = frac.Length == 0 ? whole : whole + nf.NumberDecimalSeparator + frac;
        return !negative ? text : NegativeInParentheses ? "(" + text + ")" : nf.NegativeSign + text;
    }

    private static int NeededPlaces(Rational value)
    {
        for (int p = 0; p < 6; p++) if (value.Round(p) == value) return p;
        return 6;
    }
}
