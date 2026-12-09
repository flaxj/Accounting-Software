using AccountingSoftware.Core;
using AccountingSoftware.Scheduling;

namespace AccountingSoftware.Reports;

/// <summary>Order of chart series.</summary>
public enum ChartSortMethod
{
    /// <summary>By account code.</summary>
    AccountCode,
    /// <summary>By name.</summary>
    Alphabetical,
    /// <summary>By total amount, largest first.</summary>
    Amount,
}

/// <summary>Averaging unit of interval charts.</summary>
public enum Averaging
{
    /// <summary>No averaging.</summary>
    None,
    /// <summary>Average per year.</summary>
    Yearly,
    /// <summary>Average per month.</summary>
    Monthly,
    /// <summary>Average per week.</summary>
    Weekly,
    /// <summary>Average per day.</summary>
    Daily,
}

/// <summary>
/// A time series: <see cref="Dates"/> are distinct and label the points (balance series: the position at the end of
/// that day; interval series: the interval that starts that day) and every series has one exact value per point, in
/// the report currency.
/// </summary>
public sealed record TimeSeriesData(IReadOnlyList<DateOnly> Dates, IReadOnlyList<ChartSeries> Series, Commodity Currency)
{
    /// <summary>The series with the given name.</summary>
    public ChartSeries this[string name] => Series.First(s => s.Name == name);
}

/// <summary>
/// Chart reports: net worth and income/expense over time, category charts over time, pie charts, balance forecast
/// and the cash-flow bar chart. Each returns a <see cref="ChartData"/> in its first section and a
/// <see cref="TimeSeriesData"/> as typed data.
/// </summary>
public static class ChartReports
{
#pragma warning disable CS1591
    public const string NetWorthBarId = "net-worth-barchart", NetWorthLineId = "net-worth-linechart";
    public const string IncomeExpenseBarId = "income-expense-barchart", IncomeExpenseLineId = "income-expense-linechart";
    public const string IncomeOverTimeId = "income-over-time", ExpenseOverTimeId = "expense-over-time", AssetsOverTimeId = "assets-over-time", LiabilitiesOverTimeId = "liabilities-over-time";
    public const string IncomePieId = "income-piechart", ExpensePieId = "expense-piechart", AssetsPieId = "assets-piechart", SecuritiesPieId = "securities-piechart", LiabilitiesPieId = "liabilities-piechart";
    public const string BalanceForecastId = "balance-forecast", CashFlowBarId = "cash-flow-barchart";
#pragma warning restore CS1591

    internal const string NoData = "No data: all values are zero for the selected accounts and period.";
    internal const string BadDates = "Start date must be earlier than End date";

    /// <summary>
    /// Dates of a balance series from <paramref name="from"/> to <paramref name="to"/>: the stepped dates, plus the
    /// end date when the last step falls before it. Every date is distinct and its value is the position at the end
    /// of that day.
    /// </summary>
    public static List<DateOnly> Points(DateOnly from, DateOnly to, StepSize step) => Steps.DateList(from, to, step);

    /// <summary>
    /// Intervals of a flow series: one per stepped date not after <paramref name="to"/>, each running (inclusive) to
    /// the day before the next step and the last one to <paramref name="to"/>. Intervals are labelled by their start.
    /// </summary>
    public static List<(DateOnly Start, DateOnly End)> Intervals(DateOnly from, DateOnly to, StepSize step)
    {
        var starts = new List<DateOnly>();
        for (int i = 0; i < 100_000; i++)
        {
            var d = Steps.Add(from, step, i);
            if (d > to) break;
            starts.Add(d);
        }
        return starts.Select((d, i) => (d, i + 1 < starts.Count ? starts[i + 1].AddDays(-1) : to)).ToList();
    }

    private static ReportSection ChartSection(ReportResult result, ChartData chart, bool table)
    {
        var s = result.AddSection("chart");
        s.Chart = chart;
        if (table)
        {
            var t = result.AddSection("table", null, new[] { new ReportColumn("date", chart.Dates.Count > 0 ? "Date" : "") }.Concat(chart.Series.Select(x => new ReportColumn(x.Name, x.Name, true))).ToArray());
            for (int i = 0; i < chart.Categories.Count; i++)
            {
                var cells = new List<ReportCell> { chart.Dates.Count > i ? ReportCell.Day(chart.Dates[i]) : ReportCell.Label(chart.Categories[i]) };
                cells.AddRange(chart.Series.Select(x => i < x.Values.Count && chart.Currency is not null ? ReportCell.Amount(x.Values[i], chart.Currency) : ReportCell.Blank));
                t.Rows.Add(new ReportRow { Cells = cells });
            }
        }
        return s;
    }

    private static void SeriesOptions(OptionSetBuilder b, ExchangeSource source, StepSize step)
    {
        b.Date("from", "Start Date", "General", RelativeDate.StartThisYear);
        b.Date("to", "End Date", "General", RelativeDate.Today);
        b.Choice("step", "Step Size", "General", step);
        b.Commodity("currency", "Report's currency", "General");
        b.Choice("priceSource", "Price Source", "General", source);
        b.Flag("showTable", "Show table", "Display", false);
    }

    // ------------------------------------------------------------------ net worth / income-expense

    internal static ReportDefinition NetChart(string id, string name, bool incomeExpense, ChartKind kind) => new()
    {
        Id = id, Name = name, Category = incomeExpense ? ReportCategories.IncomeAndExpense : ReportCategories.AssetsAndLiabilities,
        Description = incomeExpense ? "Income, expense and net profit per interval." : "Assets, liabilities and net worth over time.",
        Options = b =>
        {
            SeriesOptions(b, ExchangeSource.WeightedAverage, StepSize.Month);
            b.Accounts("accounts", "Accounts", "Accounts");
            b.Flag("showComponents", incomeExpense ? "Show Income & Expense" : "Show Assets & Liabilities", "Display", true);
            b.Flag("showNet", incomeExpense ? "Show Net Profit" : "Show Net Worth", "Display", true);
        },
        Run = ctx => RunNet(ctx, incomeExpense, kind),
    };

    /// <summary>
    /// Net worth over time: series "Assets", "Liabilities" (plotted positive) and "Net Worth", one value per date of
    /// <see cref="Points"/>, each the position at the end of that day.
    /// </summary>
    public static TimeSeriesData NetWorth(Book book, IReadOnlyCollection<Account> accounts, DateOnly from, DateOnly to, StepSize step, ExchangeRates exchange)
    {
        var pts = Points(from, to, step);
        var assets = AccountClasses.Select(accounts, AccountClass.Asset);
        var liabs = AccountClasses.Select(accounts, AccountClass.Liability);
        var a = pts.Select(p => exchange.Sum(Balances.BalanceAt(assets, p, includeClosing: false), null, p)).ToList();
        var l = pts.Select(p => exchange.Sum(Balances.BalanceAt(liabs, p, includeClosing: false), null, p)).ToList();
        return new TimeSeriesData(pts, new[]
        {
            new ChartSeries("Assets", a), new ChartSeries("Liabilities", l.Select(v => -v).ToList()),
            new ChartSeries("Net Worth", a.Zip(l, (x, y) => x + y).ToList()),
        }, exchange.ReportCurrency);
    }

    /// <summary>
    /// Income and expense per interval of <see cref="Intervals"/>, labelled by the interval start; series "Income",
    /// "Expense" (both positive) and "Net Profit". Closing entries are excluded; each interval is converted at its end.
    /// </summary>
    public static TimeSeriesData IncomeExpense(Book book, IReadOnlyCollection<Account> accounts, DateOnly from, DateOnly to, StepSize step, ExchangeRates exchange)
    {
        var pts = Intervals(from, to, step);
        var income = AccountClasses.Select(accounts, AccountClass.Income);
        var expense = AccountClasses.Select(accounts, AccountClass.Expense);
        var inc = new List<Rational>(); var exp = new List<Rational>(); var dates = new List<DateOnly>();
        foreach (var (start, next) in pts)
        {
            DateOnly prev = start.AddDays(-1);
            dates.Add(start);
            inc.Add(exchange.Sum(Balances.BalanceAt(income, prev, false) - Balances.BalanceAt(income, next, false), null, next));
            exp.Add(exchange.Sum(Balances.BalanceAt(expense, next, false) - Balances.BalanceAt(expense, prev, false), null, next));
        }
        return new TimeSeriesData(dates, new[]
        {
            new ChartSeries("Income", inc), new ChartSeries("Expense", exp), new ChartSeries("Net Profit", inc.Zip(exp, (x, y) => x - y).ToList()),
        }, exchange.ReportCurrency);
    }

    private static ReportResult RunNet(ReportContext ctx, bool incomeExpense, ChartKind kind)
    {
        var (book, o) = (ctx.Book, ctx.Options);
        var accounts = o.Accounts(book, "accounts") ?? (incomeExpense ? Balances.OfClasses(book, AccountClass.Income, AccountClass.Expense)
            : Balances.OfClasses(book, AccountClass.Asset, AccountClass.Liability));
        if (accounts.Count == 0) return ctx.Notice(Stmt.NoAccounts);
        DateOnly from = o.Date(book, "from"), to = o.Date(book, "to");
        if (from > to) return ctx.Notice(BadDates);
        var ex = Stmt.Exchange(ctx, to);
        var data = incomeExpense ? IncomeExpense(book, accounts, from, to, o.Choice<StepSize>("step"), ex) : NetWorth(book, accounts, from, to, o.Choice<StepSize>("step"), ex);
        var result = ctx.NewResult($"{Stmt.Iso(from)} to {Stmt.Iso(to)}");
        result.Currency = ex.ReportCurrency;
        result.Data = data;
        if (data.Series.All(s => s.Values.All(v => v.IsZero))) { result.Notices.Add(NoData); return result; }
        var series = new List<ChartSeries>();
        if (o.Flag("showComponents")) series.AddRange(data.Series.Take(2));
        if (o.Flag("showNet")) series.Add(data.Series[2]);
        ChartSection(result, new ChartData
        {
            Kind = kind, Title = result.Title, Dates = data.Dates, Categories = data.Dates.Select(Stmt.Iso).ToList(), Series = series, Currency = ex.ReportCurrency,
        }, o.Flag("showTable"));
        return result;
    }

    // ------------------------------------------------------------------ category charts

    private static readonly (string Id, string Name, AccountClass Class, bool Interval, bool Reverse)[] CategoryKinds =
    {
        (IncomeOverTimeId, "Income Over Time", AccountClass.Income, true, true),
        (ExpenseOverTimeId, "Expense Over Time", AccountClass.Expense, true, false),
        (AssetsOverTimeId, "Assets Over Time", AccountClass.Asset, false, false),
        (LiabilitiesOverTimeId, "Liabilities Over Time", AccountClass.Liability, false, true),
    };

    internal static IEnumerable<ReportDefinition> CategoryCharts() => CategoryKinds.Select(k => new ReportDefinition
    {
        Id = k.Id, Name = k.Name, Category = k.Interval ? ReportCategories.IncomeAndExpense : ReportCategories.AssetsAndLiabilities,
        Description = "One series per account over time, largest first, the rest combined as \"Other\".",
        Options = b =>
        {
            SeriesOptions(b, ExchangeSource.WeightedAverage, StepSize.Month);
            if (k.Interval) b.Choice("averaging", "Show Average", "General", Averaging.None);
            b.Accounts("accounts", "Accounts", "Accounts");
            b.Integer("levels", "Show Accounts until level", "Accounts", 2, 1, 20);
            b.Flag("longNames", "Show long account names", "Display", false);
            b.Choice("chartKind", "Chart Type", "Display", ChartKind.Bar);
            b.Flag("stacked", "Use Stacked Charts", "Display", true);
            b.Integer("maxSeries", "Maximum Bars", "Display", 8, 2, 24);
            b.Flag("percentage", "Percentage chart", "Display", false);
            b.Choice("sort", "Sort Method", "Display", ChartSortMethod.Amount);
        },
        Run = ctx => RunCategory(ctx, k.Class, k.Interval, k.Reverse),
    });

    /// <summary>
    /// The series accounts for a level limit: every selected account down to the limit. Returns, per series account,
    /// the accounts whose balances it sums (an account at the limit includes its selected descendants). A selected
    /// account below the limit whose ancestor at the limit is not selected (e.g. a security account deep below an
    /// asset account, in a chart of securities only) is a series of its own: no selected account is ever left out.
    /// </summary>
    public static List<(Account Account, List<Account> Members)> SeriesAccounts(Book book, IReadOnlyCollection<Account> accounts, int levels)
    {
        var set = new HashSet<Account>(accounts);
        var list = new List<(Account, List<Account>)>();
        foreach (var a in Balances.TreeOrder(book).Where(set.Contains))
        {
            int depth = a.Depth;
            if (depth > levels)
            {
                // rolled up into its selected ancestor at the limit, when there is one
                if (!a.Ancestors().Any(x => !x.IsRoot && x.Depth == levels && set.Contains(x))) list.Add((a, new List<Account> { a }));
                continue;
            }
            list.Add((a, depth == levels ? a.SelfAndDescendants().Where(set.Contains).ToList() : new List<Account> { a }));
        }
        return list;
    }

    private static List<ChartSeries> SortAndLimit(List<(Account Account, string Name, List<Rational> Values)> series, ChartSortMethod sort, int max)
    {
        series = series.Where(s => !s.Values.Aggregate(Rational.Zero, (x, y) => x + y).IsZero).ToList();
        series = (sort switch
        {
            ChartSortMethod.AccountCode => series.OrderBy(s => s.Account.Code, StringComparer.Ordinal).ThenBy(s => s.Name, StringComparer.CurrentCulture),
            ChartSortMethod.Alphabetical => series.OrderBy(s => s.Name, StringComparer.CurrentCulture),
            _ => series.OrderByDescending(s => s.Values.Aggregate(Rational.Zero, (x, y) => x + y)).ThenBy(s => s.Name, StringComparer.CurrentCulture),
        }).ToList();
        var result = series.Take(max).Select(s => new ChartSeries(s.Name, s.Values, s.Account.Id)).ToList();
        if (series.Count > max)
        {
            int n = series[0].Values.Count;
            var other = Enumerable.Range(0, n).Select(i => series.Skip(max - 1).Aggregate(Rational.Zero, (x, s) => x + s.Values[i])).ToList();
            result = series.Take(max - 1).Select(s => new ChartSeries(s.Name, s.Values, s.Account.Id)).ToList();
            result.Add(new ChartSeries("Other", other));
        }
        return result;
    }

    private static Rational AveragingFactor(Averaging averaging, Rational periodDays)
    {
        Rational unit = averaging switch
        {
            Averaging.Yearly => Steps.Days(StepSize.Year), Averaging.Monthly => Steps.Days(StepSize.Month),
            Averaging.Weekly => 7, Averaging.Daily => 1, _ => Rational.Zero,
        };
        return unit.IsZero || unit >= periodDays ? Rational.One : (unit / periodDays).Reduce();
    }

    private static string AveragingSuffix(Averaging a) => a switch
    {
        Averaging.Yearly => " Yearly Average", Averaging.Monthly => " Monthly Average", Averaging.Weekly => " Weekly Average", Averaging.Daily => " Daily Average", _ => "",
    };

    /// <summary>
    /// Per-account series over time. Interval mode gives the balance change within each interval of
    /// <see cref="Intervals"/> (labelled by its start, converted at its end); balance mode the balance at the end of
    /// each date of <see cref="Points"/>. Closing entries are excluded; <paramref name="reverse"/> flips the sign
    /// (income, liabilities).
    /// </summary>
    public static TimeSeriesData CategorySeries(Book book, IReadOnlyCollection<Account> accounts, DateOnly from, DateOnly to, StepSize step,
        ExchangeRates exchange, int levels, bool interval, bool reverse, ChartSortMethod sort = ChartSortMethod.Amount, int maxSeries = 8,
        bool longNames = false, Averaging averaging = Averaging.None)
    {
        var pts = Points(from, to, step);
        var spans = Intervals(from, to, step);
        var factor = interval ? AveragingFactor(averaging, Steps.Days(step)) : Rational.One;
        var raw = new List<(Account, string, List<Rational>)>();
        foreach (var (account, members) in SeriesAccounts(book, accounts, levels))
        {
            var values = new List<Rational>();
            if (interval)
                foreach (var (start, end) in spans)
                {
                    var v = exchange.Sum(Balances.BalanceAt(members, end, false) - Balances.BalanceAt(members, start.AddDays(-1), false), null, end);
                    values.Add((reverse ? -v : v) * factor);
                }
            else
                foreach (var p in pts)
                {
                    var v = exchange.Sum(Balances.BalanceAt(members, p, false), null, p);
                    values.Add(reverse ? -v : v);
                }
            raw.Add((account, longNames ? account.FullName : account.Name, values));
        }
        var dates = interval ? spans.Select(p => p.Start).ToList() : pts;
        return new TimeSeriesData(dates, SortAndLimit(raw, sort, maxSeries), exchange.ReportCurrency);
    }

    private static ReportResult RunCategory(ReportContext ctx, AccountClass cls, bool interval, bool reverse)
    {
        var (book, o) = (ctx.Book, ctx.Options);
        var accounts = AccountClasses.Select(o.Accounts(book, "accounts") ?? Balances.OfClasses(book, cls), cls);
        if (accounts.Count == 0) return ctx.Notice(Stmt.NoAccounts);
        DateOnly from = o.Date(book, "from"), to = o.Date(book, "to");
        if (from >= to) return ctx.Notice(BadDates);
        var ex = Stmt.Exchange(ctx, to);
        var averaging = interval ? o.Choice<Averaging>("averaging") : Averaging.None;
        var data = CategorySeries(book, accounts, from, to, o.Choice<StepSize>("step"), ex, o.Integer("levels"), interval, reverse,
            o.Choice<ChartSortMethod>("sort"), o.Integer("maxSeries"), o.Flag("longNames"), averaging);
        var result = ctx.NewResult($"{Stmt.Iso(from)} to {Stmt.Iso(to)}");
        result.Title += AveragingSuffix(averaging);
        result.Currency = ex.ReportCurrency;
        result.Data = data;
        if (data.Series.Count == 0) { result.Notices.Add(NoData); return result; }
        var series = data.Series;
        if (o.Flag("percentage"))
        {
            var negative = series.Where(s => s.Values.Any(v => v.IsNegative)).Select(s => s.Name).ToList();
            if (negative.Count > 0)
            {
                result.Notices.Add("Percentage chart cannot be drawn: these accounts have negative values: " + string.Join(", ", negative));
                return result;
            }
            int n = data.Dates.Count;
            var totals = Enumerable.Range(0, n).Select(i => series.Aggregate(Rational.Zero, (x, s) => x + s.Values[i])).ToList();
            series = series.Select(s => new ChartSeries(s.Name, s.Values.Select((v, i) => totals[i].IsZero ? Rational.Zero : (v * 100 / totals[i]).Round(2)).ToList(), s.AccountId)).ToList();
        }
        var kind = o.Choice<ChartKind>("chartKind");
        if (kind == ChartKind.Bar && (o.Flag("stacked") || o.Flag("percentage"))) kind = ChartKind.StackedBar;
        if (kind == ChartKind.Pie) kind = ChartKind.Bar;
        ChartSection(result, new ChartData
        {
            Kind = kind, Title = result.Title, Dates = data.Dates, Categories = data.Dates.Select(Stmt.Iso).ToList(), Series = series,
            Currency = o.Flag("percentage") ? null : ex.ReportCurrency,
        }, o.Flag("showTable") && !o.Flag("percentage"));
        return result;
    }

    // ------------------------------------------------------------------ pie charts

    /// <summary>One slice of a pie chart.</summary>
    public sealed record PieSlice(string Name, Rational Amount, Guid? AccountId);
    /// <summary>Category breakdown: slices in display order and their total, in the report currency.</summary>
    public sealed record PieData(IReadOnlyList<PieSlice> Slices, Rational Total, Commodity Currency);

    private static readonly (string Id, string Name, AccountType[] Types, bool Period, bool Reverse)[] PieKinds =
    {
        (IncomePieId, "Income Piechart", new[] { AccountType.Income }, true, true),
        (ExpensePieId, "Expense Piechart", new[] { AccountType.Expense }, true, false),
        (AssetsPieId, "Asset Piechart", new[] { AccountType.Asset, AccountType.Bank, AccountType.Cash, AccountType.Receivable, AccountType.Stock, AccountType.Mutual, AccountType.Currency }, false, false),
        (SecuritiesPieId, "Security Piechart", new[] { AccountType.Stock, AccountType.Mutual }, false, false),
        (LiabilitiesPieId, "Liability Piechart", new[] { AccountType.Liability, AccountType.Payable, AccountType.Credit }, false, true),
    };

    internal static IEnumerable<ReportDefinition> PieCharts() => PieKinds.Select(k => new ReportDefinition
    {
        Id = k.Id, Name = k.Name, Category = k.Period ? ReportCategories.IncomeAndExpense : ReportCategories.AssetsAndLiabilities,
        Description = "Breakdown by account as pie slices; small accounts are combined as \"Other\".",
        Options = b =>
        {
            if (k.Period) b.Date("from", "Start Date", "General", RelativeDate.StartThisYear);
            b.Date("to", k.Period ? "End Date" : "Date", "General", RelativeDate.Today);
            if (k.Period) b.Choice("averaging", "Show Average", "General", Averaging.None);
            b.Commodity("currency", "Report's currency", "General");
            b.Choice("priceSource", "Price Source", "General", ExchangeSource.PriceDbNearest);
            b.Accounts("accounts", "Accounts", "Accounts", false, k.Types);
            b.Integer("levels", "Show Accounts until level", "Accounts", 2, 1, 20);
            b.Flag("longNames", "Show long names", "Display", false);
            b.Flag("showTotal", "Show Totals", "Display", true);
            b.Flag("showPercent", "Show Percents", "Display", true);
            b.Integer("maxSlices", "Maximum Slices", "Display", 7, 2, 24);
            b.Choice("sort", "Sort Method", "Display", ChartSortMethod.Amount);
        },
        Run = ctx => RunPie(ctx, k.Types, k.Period, k.Reverse),
    });

    /// <summary>
    /// Category breakdown: per series account the period change (<paramref name="from"/> given; closing entries
    /// excluded) or the balance at <paramref name="to"/>, converted at <paramref name="to"/>.
    /// </summary>
    public static PieData Breakdown(Book book, IReadOnlyCollection<Account> accounts, DateOnly? from, DateOnly to, ExchangeRates exchange, int levels,
        bool reverse, ChartSortMethod sort = ChartSortMethod.Amount, int maxSlices = 7, bool longNames = false, Averaging averaging = Averaging.None)
    {
        var factor = from is { } f ? AveragingFactor(averaging, to.DayNumber - f.DayNumber + 1) : Rational.One;
        var raw = new List<(Account, string, List<Rational>)>();
        foreach (var (account, members) in SeriesAccounts(book, accounts, levels))
        {
            var col = from is { } start ? Balances.PeriodChange(members, start, to) : Balances.BalanceAt(members, to);
            var v = exchange.Sum(col);
            raw.Add((account, longNames ? account.FullName : account.Name, new List<Rational> { (reverse ? -v : v) * factor }));
        }
        var slices = SortAndLimit(raw, sort, maxSlices).Select(s => new PieSlice(s.Name, exchange.ReportCurrency.Round(s.Values[0]), s.AccountId)).ToList();
        return new PieData(slices, slices.Aggregate(new Rational(0, exchange.ReportCurrency.Fraction), (x, s) => x + s.Amount), exchange.ReportCurrency);
    }

    private static ReportResult RunPie(ReportContext ctx, AccountType[] types, bool period, bool reverse)
    {
        var (book, o) = (ctx.Book, ctx.Options);
        var accounts = (o.Accounts(book, "accounts") ?? Balances.OfTypes(book, types)).Where(a => Array.IndexOf(types, a.Type) >= 0).ToList();
        if (accounts.Count == 0) return ctx.Notice(Stmt.NoAccounts);
        DateOnly to = o.Date(book, "to");
        DateOnly? from = period ? o.Date(book, "from") : null;
        if (from > to) return ctx.Notice(BadDates);
        var ex = Stmt.Exchange(ctx, to);
        var averaging = period ? o.Choice<Averaging>("averaging") : Averaging.None;
        var data = Breakdown(book, accounts, from, to, ex, o.Integer("levels"), reverse, o.Choice<ChartSortMethod>("sort"), o.Integer("maxSlices"), o.Flag("longNames"), averaging);
        var result = ctx.NewResult(period ? $"{Stmt.Iso(from!.Value)} to {Stmt.Iso(to)}" : Stmt.Iso(to));
        result.Title += AveragingSuffix(averaging);
        result.Currency = ex.ReportCurrency;
        result.Data = data;
        if (data.Slices.Count == 0) { result.Notices.Add(NoData); return result; }
        var s = result.AddSection("chart", null, new ReportColumn("account", "Account"), new ReportColumn("amount", "Amount", true), new ReportColumn("percent", "%", true));
        s.Chart = new ChartData
        {
            Kind = ChartKind.Pie, Title = result.Title, Categories = data.Slices.Select(x => x.Name).ToList(),
            Series = new[] { new ChartSeries(result.Title, data.Slices.Select(x => x.Amount).ToList()) }, Currency = ex.ReportCurrency,
        };
        foreach (var slice in data.Slices)
            s.Rows.Add(new ReportRow
            {
                AccountId = slice.AccountId,
                Cells = { ReportCell.Label(slice.Name, slice.AccountId), ReportCell.Amount(slice.Amount, ex.ReportCurrency),
                    o.Flag("showPercent") && !data.Total.IsZero ? ReportCell.Percent(slice.Amount / data.Total) : ReportCell.Blank },
            });
        if (o.Flag("showTotal")) s.Rows.Add(new ReportRow { Kind = RowKind.Total, Cells = { ReportCell.Label("Total"), ReportCell.Amount(data.Total, ex.ReportCurrency), ReportCell.Blank } });
        return result;
    }

    // ------------------------------------------------------------------ balance forecast

    internal static ReportDefinition BalanceForecast => new()
    {
        Id = BalanceForecastId, Name = "Balance Forecast", Category = ReportCategories.AssetsAndLiabilities,
        Description = "Future balance of the selected accounts including scheduled transactions.",
        Options = b =>
        {
            b.Accounts("accounts", "Accounts", "Accounts", false, AccountType.Bank, AccountType.Cash);
            b.Date("from", "Start Date", "General", RelativeDate.Today);
            b.Date("to", "End Date", "General", RelativeDate.SixMonthsAhead);
            b.Choice("step", "Interval", "General", StepSize.Day);
            b.Commodity("currency", "Report's currency", "General");
            b.Choice("priceSource", "Price Source", "General", ExchangeSource.PriceDbNearest);
            b.Flag("showReserve", "Show reserve line", "Display", false);
            b.Number("reserve", "Reserve amount", "Display", 0);
            b.Flag("showTarget", "Show target line", "Display", false);
            b.Number("target", "Target amount above reserve", "Display", 0);
            b.Flag("showMinimum", "Show future minimum", "Display", false);
            b.Flag("showTable", "Show table", "Display", false);
        },
        Run = RunForecast,
    };

    /// <summary>
    /// Balance forecast: per date the actual balance of the accounts plus the cumulative postings scheduled
    /// transactions are projected to make up to that date. Series "Balance" and "Minimum" (lowest balance from each
    /// point onward).
    /// </summary>
    public static TimeSeriesData Forecast(Book book, IReadOnlyCollection<Account> accounts, DateOnly from, DateOnly to, StepSize step, ExchangeRates exchange)
    {
        var dates = Steps.DateList(from, to, step);
        var sx = new ScheduledTransactionService(book);
        var earliest = accounts.Where(a => a.Splits.Count > 0).Select(a => a.Splits[0].Transaction.PostedDate).DefaultIfEmpty(from).Min();
        if (earliest > from) earliest = from;
        var balance = new List<Rational>();
        var projected = new CommodityCollector();
        DateOnly cursor = earliest;
        foreach (var d in dates)
        {
            if (d >= cursor)
            {
                var p = sx.ProjectCashFlow(cursor, d);
                foreach (var a in accounts) if (a.Commodity is { } c) projected.Add(c, p.For(a));
                cursor = d.AddDays(1);
            }
            balance.Add(exchange.Sum(Balances.BalanceAt(accounts, d) + projected, null, d));
        }
        var minimum = new Rational[balance.Count];
        for (int i = balance.Count - 1; i >= 0; i--) minimum[i] = i == balance.Count - 1 || balance[i] < minimum[i + 1] ? balance[i] : minimum[i + 1];
        return new TimeSeriesData(dates, new[] { new ChartSeries("Balance", balance), new ChartSeries("Minimum", minimum) }, exchange.ReportCurrency);
    }

    private static ReportResult RunForecast(ReportContext ctx)
    {
        var (book, o) = (ctx.Book, ctx.Options);
        var accounts = o.Accounts(book, "accounts") ?? Balances.OfTypes(book, AccountType.Bank, AccountType.Cash);
        if (accounts.Count == 0) return ctx.Notice(Stmt.NoAccounts);
        DateOnly from = o.Date(book, "from"), to = o.Date(book, "to");
        if (from > to) return ctx.Notice(BadDates);
        var ex = Stmt.Exchange(ctx, to);
        var data = Forecast(book, accounts, from, to, o.Choice<StepSize>("step"), ex);
        var result = ctx.NewResult($"{Stmt.Iso(from)} to {Stmt.Iso(to)}");
        result.Currency = ex.ReportCurrency;
        var series = new List<ChartSeries> { data["Balance"] };
        int n = data.Dates.Count;
        if (o.Flag("showReserve")) series.Add(new ChartSeries("Reserve", Enumerable.Repeat(o.Number("reserve"), n).ToList()));
        if (o.Flag("showTarget")) series.Add(new ChartSeries("Target", Enumerable.Repeat(o.Number("reserve") + o.Number("target"), n).ToList()));
        if (o.Flag("showMinimum")) series.Add(data["Minimum"]);
        result.Data = data with { Series = series.Count == 1 ? data.Series : series.Concat(data.Series.Where(s => series.All(x => x.Name != s.Name))).ToList() };
        if (data["Balance"].Values.All(v => v.IsZero)) { result.Notices.Add(NoData); return result; }
        ChartSection(result, new ChartData
        {
            Kind = ChartKind.Line, Title = result.Title, Dates = data.Dates, Categories = data.Dates.Select(Stmt.Iso).ToList(), Series = series, Currency = ex.ReportCurrency,
        }, o.Flag("showTable"));
        return result;
    }

    // ------------------------------------------------------------------ cash flow bar chart

    internal static ReportDefinition CashFlowBar => new()
    {
        Id = CashFlowBarId, Name = "Cash Flow Barchart", Category = ReportCategories.IncomeAndExpense,
        Description = "Money in, money out and net flow of the selected accounts per interval.",
        Options = b =>
        {
            SeriesOptions(b, ExchangeSource.PriceDbNearest, StepSize.Month);
            b.Accounts("accounts", "Accounts", "Accounts", false, CashFlowReport.DefaultTypes);
            b.Flag("includeSubaccounts", "Always show sub-accounts", "Accounts", false);
            b.Flag("excludeTrading", "Leave out trading accounts as counter-accounts", "Accounts", false);
        },
        Run = ctx =>
        {
            var (book, o) = (ctx.Book, ctx.Options);
            var accounts = CashFlowReport.Selection(ctx);
            if (accounts.Count == 0) return ctx.Notice(Stmt.NoAccounts);
            DateOnly from = o.Date(book, "from"), to = o.Date(book, "to");
            if (from > to) return ctx.Notice(BadDates);
            var ex = Stmt.Exchange(ctx, to);
            var spans = Intervals(from, to, o.Choice<StepSize>("step"));
            var starts = spans.Select(p => p.Start).ToList();
            var flows = spans.Select(p => CashFlowReport.Compute(book, accounts, p.Start, p.End, ex, o.Flag("excludeTrading"))).ToList();
            var data = new TimeSeriesData(starts, new[]
            {
                new ChartSeries("Money In", flows.Select(f => f.TotalIn).ToList()), new ChartSeries("Money Out", flows.Select(f => f.TotalOut).ToList()),
                new ChartSeries("Net Flow", flows.Select(f => f.Difference).ToList()),
            }, ex.ReportCurrency);
            var result = ctx.NewResult($"{Stmt.Iso(from)} to {Stmt.Iso(to)}");
            result.Currency = ex.ReportCurrency;
            result.Data = data;
            if (data.Series.All(s => s.Values.All(v => v.IsZero))) { result.Notices.Add(NoData); return result; }
            ChartSection(result, new ChartData { Kind = ChartKind.Bar, Title = result.Title, Dates = starts, Categories = starts.Select(Stmt.Iso).ToList(), Series = data.Series, Currency = ex.ReportCurrency }, o.Flag("showTable"));
            return result;
        },
    };
}
