using AccountingSoftware.Core;

namespace AccountingSoftware.Reports;

/// <summary>Option groups and rendering helpers shared by the statement reports.</summary>
internal static class Stmt
{
    public const string NoAccounts = "No accounts selected. Choose accounts in the report options.";

    public static OptionSetBuilder CurrencyOptions(this OptionSetBuilder b, ExchangeSource source, bool showForeign = true, bool foreignOption = true)
    {
        b.Commodity("currency", "Report's currency", "Commodities");
        b.Choice("priceSource", "Price Source", "Commodities", source);
        if (foreignOption) b.Flag("showForeign", "Show Foreign Currencies", "Commodities", showForeign);
        b.Flag("showRates", "Show Exchange Rates", "Commodities", false);
        return b;
    }

    public static OptionSetBuilder TreeOptions(this OptionSetBuilder b, int depth)
    {
        b.Integer("depth", "Levels of Subaccounts (0 = all)", "Accounts", depth, 0, 20);
        b.Flag("flatten", "Flatten list to depth limit", "Accounts", false);
        b.Flag("showZeroAccounts", "Include accounts with zero total balances", "Display", true);
        b.Flag("omitZeroFigures", "Omit zero balance figures", "Display", false);
        b.Choice("parentBalance", "Parent account balances", "Display", ParentBalanceMode.Immediate);
        b.Flag("parentSubtotals", "Parent account subtotals", "Display", false);
        return b;
    }

    public static ExchangeRates Exchange(ReportContext ctx, DateOnly date) =>
        new(ctx.Book, ctx.Options.Choice<ExchangeSource>("priceSource"), ctx.Options.Commodity(ctx.Book, "currency"), date);

    public static int? Depth(ReportOptions o) => o.Integer("depth") <= 0 ? null : o.Integer("depth");

    public static string Title(ReportContext ctx, ReportResult r, string suffix)
    {
        string company = r.Header?.Company ?? "";
        return (company.Length > 0 ? company + " " : "") + r.Title + " " + suffix;
    }

    /// <summary>
    /// The inclusive period end (or balance date) <paramref name="count"/> steps earlier. The exclusive end is stepped
    /// so month ends stay month ends: 30 June less a quarter is 31 March, 28 Feb 2025 less a year is 29 Feb 2024.
    /// </summary>
    public static DateOnly StepBackEnd(DateOnly end, StepSize step, int count) => Steps.Add(end.AddDays(1), step, -count).AddDays(-1);

    public static string Period(DateOnly from, DateOnly to) => $"For Period Covering {Iso(from)} to {Iso(to)}";

    public static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Builds one account table per column with identical row structure, then drops zero rows (zero in every column)
    /// when zero accounts are hidden. Returns, per surviving row, the row of each column.
    /// </summary>
    public static List<AccountTableRow[]> AlignedTables(Book book, IReadOnlyCollection<Account> accounts, IReadOnlyList<AccountTableOptions> columns, bool showZero)
    {
        var tables = columns.Select(c => AccountTable.Build(book, accounts, c with { ShowZeroBalanceAccounts = true })).ToList();
        int n = tables.Count == 0 ? 0 : tables[0].Count;
        var keep = new bool[n];
        var rowIndex = new Dictionary<Account, int>();
        for (int i = 0; i < n; i++)
        {
            var row = tables[0][i];
            bool nonZero = showZero || tables.Any(t => !t[i].RecursiveBalance.IsAllZero);
            if (!row.IsSubtotal) { rowIndex[row.Account] = i; keep[i] = nonZero; continue; }
            int k = rowIndex[row.Account];
            keep[i] = keep[k] && Enumerable.Range(k + 1, i - k - 1).Any(m => keep[m]);
        }
        var result = new List<AccountTableRow[]>();
        for (int i = 0; i < n; i++) if (keep[i]) result.Add(tables.Select(t => t[i]).ToArray());
        return result;
    }

    /// <summary>The amount cell of an account-table row.</summary>
    public static ReportCell AmountCell(AccountTableRow row, ReportOptions o, ExchangeRates ex, DateOnly date, DepthLimitBehavior behavior, bool reverse)
    {
        var col = row.DisplayBalance(o.Choice<ParentBalanceMode>("parentBalance"), behavior);
        if (col is null) return ReportCell.Blank;
        return CollectorCell(col, o, ex, date, reverse, !row.IsSubtotal);
    }

    public static ReportCell CollectorCell(CommodityCollector col, ReportOptions o, ExchangeRates ex, DateOnly date, bool reverse, bool allowDetail = true)
    {
        var rc = ex.ReportCurrency;
        if (o.Has("omitZeroFigures") && o.Flag("omitZeroFigures") && col.IsAllZero) return ReportCell.Blank;
        var sum = ex.Sum(col, rc); // static form: the rate at the converter's report date
        if (reverse) sum = -sum;
        List<Monetary>? detail = null;
        if (allowDetail && o.Has("showForeign") && o.Flag("showForeign") && !col.IsOnly(rc))
            detail = col.ToMonetaries().Where(m => !m.Amount.IsZero).Select(m => reverse ? m.Negate() : m).ToList();
        return ReportCell.Amount(sum, rc, detail);
    }

    public static bool Reversed(Account a) => AccountTypeRules.IsReversed(a.Type, a.Book.SignReversal);

    /// <summary>Adds the rows of aligned account tables to a section (label column plus one amount column per table).</summary>
    public static void AddAccountRows(ReportSection section, List<AccountTableRow[]> rows, ReportOptions o, IReadOnlyList<ExchangeRates> ex, IReadOnlyList<DateOnly> dates, DepthLimitBehavior behavior)
    {
        foreach (var cols in rows)
        {
            var first = cols[0];
            var cells = new List<ReportCell> { ReportCell.Label(first.Label, first.Account.Id) };
            for (int i = 0; i < cols.Length; i++) cells.Add(AmountCell(cols[i], o, ex[i], dates[i], behavior, Reversed(first.Account)));
            section.Rows.Add(new ReportRow { Kind = first.IsSubtotal ? RowKind.Subtotal : RowKind.Data, Indent = first.DisplayDepth, Cells = cells, AccountId = first.Account.Id });
        }
    }

    public static DepthLimitBehavior Behavior(ReportOptions o) =>
        o.Has("depthBehavior") ? o.Choice<DepthLimitBehavior>("depthBehavior") : o.Flag("flatten") ? DepthLimitBehavior.Flatten : DepthLimitBehavior.Summarize;

    /// <summary>Adds a label + amounts row.</summary>
    public static ReportRow AmountRow(ReportSection s, RowKind kind, string label, Commodity rc, params Rational[] amounts)
    {
        var cells = new List<ReportCell> { ReportCell.Label(label) };
        cells.AddRange(amounts.Select(a => ReportCell.Amount(a, rc)));
        var row = new ReportRow { Kind = kind, Cells = cells };
        s.Rows.Add(row);
        return row;
    }

    /// <summary>Adds a row whose label switches when the amount is negative and whose figure is always positive.</summary>
    public static void SwitchRow(ReportSection s, RowKind kind, string positive, string negative, Commodity rc, IReadOnlyList<Rational> amounts, bool onlyWhenNonZero)
    {
        if (onlyWhenNonZero && amounts.All(a => a.IsZero)) return;
        if (amounts.Count == 1) { AmountRow(s, kind, amounts[0].IsNegative ? negative : positive, rc, amounts[0].Abs()); return; }
        // several columns: one label (by the first column), signed figures
        AmountRow(s, kind, amounts[0].IsNegative ? negative : positive, rc, amounts.Select(a => amounts[0].IsNegative ? -a : a).ToArray());
    }

    /// <summary>The exchange-rate table ("1 XXX" = price in the report currency) for the foreign commodities of the accounts.</summary>
    public static void AddRates(ReportResult result, IEnumerable<Account> accounts, IReadOnlyList<ExchangeRates> ex, IReadOnlyList<DateOnly> dates)
    {
        var rc = ex[0].ReportCurrency;
        var foreign = Balances.ForeignCommodities(accounts, rc);
        if (foreign.Count == 0) return;
        var cols = new List<ReportColumn> { new("commodity", "") };
        cols.AddRange(dates.Select(d => new ReportColumn("rate-" + Iso(d), dates.Count > 1 ? Iso(d) : rc.Mnemonic, true)));
        var s = result.AddSection("rates", foreign.Count == 1 ? "Exchange rate" : "Exchange rates", cols.ToArray());
        foreach (var c in foreign)
        {
            var cells = new List<ReportCell> { ReportCell.Label("1 " + c.Mnemonic) };
            for (int i = 0; i < dates.Count; i++) cells.Add(ReportCell.Number(ex[i].Rate(c, rc), null, " " + rc.Mnemonic));
            s.Rows.Add(new ReportRow { Cells = cells });
        }
    }
}
