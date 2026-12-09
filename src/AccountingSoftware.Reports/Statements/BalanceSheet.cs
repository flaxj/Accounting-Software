using AccountingSoftware.Core;

namespace AccountingSoftware.Reports;

/// <summary>Figures of a balance sheet at one date, in the report currency. Liabilities and equity are positive when credit balances.</summary>
public sealed record BalanceSheetData(DateOnly Date, Commodity Currency,
    IReadOnlyList<AccountTableRow> Assets, IReadOnlyList<AccountTableRow> Liabilities, IReadOnlyList<AccountTableRow> EquityAccounts,
    Rational TotalAssets, Rational TotalLiabilities, Rational Equity, Rational RetainedEarnings, Rational TradingGains,
    Rational UnrealizedGains, Rational TotalEquity, Rational TotalLiabilitiesAndEquity)
{
    /// <summary>The same figures at the earlier comparison dates (most recent first); empty for a single-date report.</summary>
    public IReadOnlyList<BalanceSheetData> Comparatives { get; init; } = Array.Empty<BalanceSheetData>();
}

/// <summary>Balance Sheet (report id <c>balance-sheet</c>).</summary>
public static class BalanceSheetReport
{
    /// <summary>Report id.</summary>
    public const string Id = "balance-sheet";

    internal static ReportDefinition Definition => new()
    {
        Id = Id, Name = "Balance Sheet", Category = ReportCategories.AssetsAndLiabilities,
        Description = "Assets, liabilities and equity at a date, with retained earnings and unrealized gains.",
        Options = b =>
        {
            b.Date("date", "Balance Sheet Date", "General", RelativeDate.Today);
            b.Integer("compareColumns", "Comparison columns (earlier dates)", "General", 0, 0, 24);
            b.Choice("compareStep", "Comparison step", "General", StepSize.Year);
            b.Flag("singleColumn", "Single column Balance Sheet", "General", true);
            b.Flag("standardOrder", "Standard order (liabilities before equity)", "General", true);
            b.Accounts("accounts", "Accounts", "Accounts");
            b.TreeOptions(3).CurrencyOptions(ExchangeSource.PriceDbNearest);
            foreach (var (k, n) in new[] { ("Assets", "assets"), ("Liabilities", "liabilities"), ("Equity", "equity") })
            {
                b.Flag("label" + k, $"Label the {n} section", "Display", true);
                b.Flag("total" + k, $"Include {n} total", "Display", true);
            }
        },
        Run = Run,
    };

    /// <summary>Computes the balance-sheet figures for the given accounts at one date.</summary>
    public static BalanceSheetData Compute(Book book, IReadOnlyCollection<Account> accounts, DateOnly date, ExchangeRates exchange, AccountTableOptions? table = null)
    {
        var rc = exchange.ReportCurrency;
        var cls = AccountClasses.Classify(accounts);
        table = (table ?? new AccountTableOptions()) with { Start = null, End = date, BalanceMode = BalanceMode.PostClosing };
        var assetBal = Balances.BalanceAt(cls[AccountClass.Asset], date);
        var liabBal = Balances.BalanceAt(cls[AccountClass.Liability], date);
        Rational assets = exchange.Sum(assetBal);
        Rational liabilities = -exchange.Sum(liabBal);
        Rational equity = -exchange.Sum(Balances.BalanceAt(cls[AccountClass.Equity], date));
        Rational retained = -exchange.Sum(Balances.BalanceAt(cls[AccountClass.Income].Concat(cls[AccountClass.Expense]), date));
        Rational trading = Rational.Zero, unrealized = Rational.Zero;
        if (book.UseTradingAccounts) trading = -exchange.Sum(Balances.BalanceAt(cls[AccountClass.Trading], date));
        else
        {
            var cost = Balances.CostValueAt(cls[AccountClass.Asset].Concat(cls[AccountClass.Liability]), date);
            unrealized = exchange.Sum(assetBal + liabBal - cost);
        }
        Rational totalEquity = equity + retained + unrealized + trading;
        return new BalanceSheetData(date, rc,
            AccountTable.Build(book, cls[AccountClass.Asset].ToList(), table),
            AccountTable.Build(book, cls[AccountClass.Liability].ToList(), table),
            AccountTable.Build(book, cls[AccountClass.Equity].ToList(), table),
            assets, liabilities, equity, retained, trading, unrealized, totalEquity, liabilities + totalEquity);
    }

    private static ReportResult Run(ReportContext ctx)
    {
        var (book, o) = (ctx.Book, ctx.Options);
        var accounts = o.Accounts(book, "accounts") ?? Balances.OfClasses(book, Enum.GetValues<AccountClass>());
        if (accounts.Count == 0) return ctx.Notice(Stmt.NoAccounts);
        var date = o.Date(book, "date");
        var dates = new List<DateOnly> { date };
        for (int i = 1; i <= o.Integer("compareColumns"); i++) dates.Add(Stmt.StepBackEnd(date, o.Choice<StepSize>("compareStep"), i));
        var ex = dates.Select(d => Stmt.Exchange(ctx, d)).ToList();
        var rc = ex[0].ReportCurrency;
        var behavior = Stmt.Behavior(o);
        var tableOptions = dates.Select(d => new AccountTableOptions
        {
            End = d, DepthLimit = Stmt.Depth(o), LimitBehavior = behavior, ParentSubtotals = o.Flag("parentSubtotals"),
            ShowZeroBalanceAccounts = o.Flag("showZeroAccounts"),
        }).ToList();
        var data = dates.Select((d, i) => Compute(book, accounts, d, ex[i], tableOptions[i])).ToList();

        var result = ctx.NewResult();
        result.Subtitle = Stmt.Iso(date);
        result.Title = Stmt.Title(ctx, result, "").TrimEnd();
        result.Currency = rc;
        result.Data = data[0] with { Comparatives = data.Skip(1).ToList() };

        var cols = new List<ReportColumn> { new("account", "") };
        cols.AddRange(dates.Select(d => new ReportColumn("amount-" + Stmt.Iso(d), dates.Count > 1 ? Stmt.Iso(d) : "", true)));
        var cls = AccountClasses.Classify(accounts);
        ReportSection Block(string id, string label, AccountClass c, string flag, string totalLabel, Func<BalanceSheetData, Rational> total, bool withTotal)
        {
            var s = new ReportSection { Id = id, Title = o.Flag("label" + flag) ? label : null, Columns = cols.ToList() };
            var rows = Stmt.AlignedTables(book, cls[c].ToList(), tableOptions, o.Flag("showZeroAccounts"));
            Stmt.AddAccountRows(s, rows, o, ex, dates, behavior);
            if (withTotal && o.Flag("total" + flag)) Stmt.AmountRow(s, RowKind.Total, totalLabel, rc, data.Select(total).ToArray());
            return s;
        }
        var assets = Block("assets", "Assets", AccountClass.Asset, "Assets", "Total Assets", d => d.TotalAssets, true);
        var liabilities = Block("liabilities", "Liabilities", AccountClass.Liability, "Liabilities", "Total Liabilities", d => d.TotalLiabilities, true);
        var equity = Block("equity", "Equity", AccountClass.Equity, "Equity", "", d => d.TotalEquity, false);
        Stmt.SwitchRow(equity, RowKind.Data, "Retained Earnings", "Retained Losses", rc, data.Select(d => d.RetainedEarnings).ToList(), true);
        Stmt.SwitchRow(equity, RowKind.Data, "Trading Gains", "Trading Losses", rc, data.Select(d => d.TradingGains).ToList(), true);
        Stmt.SwitchRow(equity, RowKind.Data, "Unrealized Gains", "Unrealized Losses", rc, data.Select(d => d.UnrealizedGains).ToList(), true);
        if (o.Flag("totalEquity")) Stmt.AmountRow(equity, RowKind.Total, "Total Equity", rc, data.Select(d => d.TotalEquity).ToArray());
        var right = o.Flag("standardOrder") ? new[] { liabilities, equity } : new[] { equity, liabilities };
        Stmt.AmountRow(right[1], RowKind.Total, "Total Liabilities & Equity", rc, data.Select(d => d.TotalLiabilitiesAndEquity).ToArray());

        if (o.Flag("singleColumn")) { result.Sections.Add(assets); result.Sections.AddRange(right); }
        else
        {
            var grid = new ReportSection { Id = "columns", LayoutColumns = 2 };
            grid.Children.Add(assets);
            var rightBox = new ReportSection { Id = "right" };
            rightBox.Children.AddRange(right);
            grid.Children.Add(rightBox);
            result.Sections.Add(grid);
        }
        if (o.Flag("showRates")) Stmt.AddRates(result, accounts, ex, dates);
        return result;
    }
}

/// <summary>
/// Figures of an income statement for one period, in the report currency. Revenue, trading gains and expenses are
/// each positive in their normal direction; <c>NetIncome = TotalRevenue + TotalTrading - TotalExpenses</c>.
/// </summary>
public sealed record IncomeStatementData(DateOnly From, DateOnly To, Commodity Currency,
    IReadOnlyList<AccountTableRow> Revenue, IReadOnlyList<AccountTableRow> Trading, IReadOnlyList<AccountTableRow> Expenses,
    Rational TotalRevenue, Rational TotalTrading, Rational TotalExpenses, Rational NetIncome)
{
    /// <summary>The same figures for the earlier comparison periods (most recent first).</summary>
    public IReadOnlyList<IncomeStatementData> Comparatives { get; init; } = Array.Empty<IncomeStatementData>();
}

/// <summary>Income Statement and Profit &amp; Loss (report ids <c>income-statement</c>, <c>profit-and-loss</c>).</summary>
public static class IncomeStatementReport
{
    /// <summary>Report id of the Income Statement.</summary>
    public const string Id = "income-statement";
    /// <summary>Report id of the Profit &amp; Loss variant (same implementation, other title).</summary>
    public const string ProfitAndLossId = "profit-and-loss";

    internal static ReportDefinition Definition(string id, string name) => new()
    {
        Id = id, Name = name, Category = ReportCategories.IncomeAndExpense,
        Description = "Revenue, expenses and net income for a period; closing entries are backed out.",
        Options = b =>
        {
            b.Date("from", "Start Date", "General", RelativeDate.StartAccountingPeriod);
            b.Date("to", "End Date", "General", RelativeDate.Today);
            b.Integer("compareColumns", "Comparison columns (earlier periods)", "General", 0, 0, 24);
            b.Choice("compareStep", "Comparison step", "General", StepSize.Year);
            b.Accounts("accounts", "Accounts", "Accounts", false, AccountType.Income, AccountType.Expense, AccountType.Trading);
            b.TreeOptions(3).CurrencyOptions(ExchangeSource.PriceDbNearest);
            foreach (var (k, n) in new[] { ("Revenue", "revenue"), ("Trading", "trading"), ("Expenses", "expenses") })
            {
                b.Flag("label" + k, $"Label the {n} section", "Display", true);
                b.Flag("total" + k, $"Include {n} total", "Display", true);
            }
            b.Flag("twoColumn", "Display as a two column report", "Display", false);
            b.Flag("standardOrder", "Display in standard, income first, order", "Display", true);
            b.ClosingPatternOptions();
        },
        Run = Run,
    };

    internal static OptionSetBuilder ClosingPatternOptions(this OptionSetBuilder b, bool adjusting = false)
    {
        if (adjusting)
        {
            b.Text("adjustingPattern", "Adjusting Entries pattern", "Entries", "Adjusting Entries");
            b.Flag("adjustingCase", "Adjusting Entries pattern is case-sensitive", "Entries", false);
            b.Flag("adjustingRegex", "Adjusting Entries pattern is regular expression", "Entries", false);
        }
        b.Text("closingPattern", "Closing Entries pattern", "Entries", "Closing Entries");
        b.Flag("closingCase", "Closing Entries pattern is case-sensitive", "Entries", false);
        b.Flag("closingRegex", "Closing Entries Pattern is regular expression", "Entries", false);
        return b;
    }

    internal static TransactionPattern ClosingPattern(ReportOptions o) => new(o.Text("closingPattern"), o.Flag("closingCase"), o.Flag("closingRegex"), true);
    internal static TransactionPattern AdjustingPattern(ReportOptions o) => new(o.Text("adjustingPattern"), o.Flag("adjustingCase"), o.Flag("adjustingRegex"));

    /// <summary>Computes the income-statement figures for the given accounts and period (rates fixed at the end date).</summary>
    public static IncomeStatementData Compute(Book book, IReadOnlyCollection<Account> accounts, DateOnly from, DateOnly to, ExchangeRates exchange,
        TransactionPattern? closing = null, AccountTableOptions? table = null)
    {
        closing ??= TransactionPattern.DefaultClosing;
        var cls = AccountClasses.Classify(accounts);
        table = (table ?? new AccountTableOptions()) with { Start = from, End = to, BalanceMode = BalanceMode.PreClosing, ClosingPattern = closing };
        var expense = Balances.PeriodChange(cls[AccountClass.Expense], from, to, includeClosing: true) - Balances.PeriodChange(cls[AccountClass.Expense], from, to, onlyMatching: closing);
        var revenue = Balances.PeriodChange(cls[AccountClass.Income], from, to, onlyMatching: closing) - Balances.PeriodChange(cls[AccountClass.Income], from, to, includeClosing: true);
        // trading accounts are credit-normal for gains: negate so a gain is positive and adds to net income
        var trading = Balances.PeriodChange(cls[AccountClass.Trading], from, to, includeClosing: true);
        Rational e = exchange.Sum(expense), r = exchange.Sum(revenue), t = -exchange.Sum(trading);
        return new IncomeStatementData(from, to, exchange.ReportCurrency,
            AccountTable.Build(book, cls[AccountClass.Income].ToList(), table),
            AccountTable.Build(book, cls[AccountClass.Trading].ToList(), table),
            AccountTable.Build(book, cls[AccountClass.Expense].ToList(), table),
            r, t, e, r + t - e);
    }

    private static ReportResult Run(ReportContext ctx)
    {
        var (book, o) = (ctx.Book, ctx.Options);
        var accounts = o.Accounts(book, "accounts") ?? Balances.OfClasses(book, AccountClass.Income, AccountClass.Expense);
        if (accounts.Count == 0) return ctx.Notice(Stmt.NoAccounts);
        DateOnly from = o.Date(book, "from"), to = o.Date(book, "to");
        var step = o.Choice<StepSize>("compareStep");
        var periods = new List<(DateOnly From, DateOnly To)> { (from, to) };
        for (int i = 1; i <= o.Integer("compareColumns"); i++) periods.Add((Steps.Add(from, step, -i), Stmt.StepBackEnd(to, step, i)));
        var ex = periods.Select(p => Stmt.Exchange(ctx, p.To)).ToList();
        var ends = periods.Select(p => p.To).ToList();
        var rc = ex[0].ReportCurrency;
        var behavior = Stmt.Behavior(o);
        var closing = ClosingPattern(o);
        var tableOptions = periods.Select(p => new AccountTableOptions
        {
            Start = p.From, End = p.To, DepthLimit = Stmt.Depth(o), LimitBehavior = behavior, ParentSubtotals = o.Flag("parentSubtotals"),
            ShowZeroBalanceAccounts = o.Flag("showZeroAccounts"), BalanceMode = BalanceMode.PreClosing, ClosingPattern = closing,
        }).ToList();
        var data = periods.Select((p, i) => Compute(book, accounts, p.From, p.To, ex[i], closing, tableOptions[i])).ToList();

        var result = ctx.NewResult();
        result.Subtitle = Stmt.Period(from, to);
        result.Title = Stmt.Title(ctx, result, "").TrimEnd();
        result.Currency = rc;
        result.Data = data[0] with { Comparatives = data.Skip(1).ToList() };

        var cols = new List<ReportColumn> { new("account", "") };
        cols.AddRange(periods.Select(p => new ReportColumn("amount-" + Stmt.Iso(p.To), periods.Count > 1 ? $"{Stmt.Iso(p.From)} to {Stmt.Iso(p.To)}" : "", true)));
        var cls = AccountClasses.Classify(accounts);
        ReportSection Block(string id, string label, AccountClass c, string flag, string totalLabel, Func<IncomeStatementData, Rational> total)
        {
            var s = new ReportSection { Id = id, Title = o.Flag("label" + flag) ? label : null, Columns = cols.ToList() };
            Stmt.AddAccountRows(s, Stmt.AlignedTables(book, cls[c].ToList(), tableOptions, o.Flag("showZeroAccounts")), o, ex, ends, behavior);
            if (o.Flag("total" + flag)) Stmt.AmountRow(s, RowKind.Total, totalLabel, rc, data.Select(total).ToArray());
            return s;
        }
        var revenue = Block("revenue", "Revenues", AccountClass.Income, "Revenue", "Total Revenue", d => d.TotalRevenue);
        var expenses = Block("expenses", "Expenses", AccountClass.Expense, "Expenses", "Total Expenses", d => d.TotalExpenses);
        var blocks = new List<ReportSection> { revenue };
        if (cls[AccountClass.Trading].Count > 0) blocks.Add(Block("trading", "Trading", AccountClass.Trading, "Trading", "Total Trading", d => d.TotalTrading));
        blocks.Add(expenses);
        if (!o.Flag("standardOrder")) blocks.Reverse();
        var net = new ReportSection { Id = "net", Columns = cols.ToList() };
        Stmt.SwitchRow(net, RowKind.Total, "Net income for Period", "Net loss for Period", rc, data.Select(d => d.NetIncome).ToList(), false);
        if (o.Flag("twoColumn"))
        {
            var grid = new ReportSection { Id = "columns", LayoutColumns = 2 };
            var left = new ReportSection { Id = "left" };
            left.Children.AddRange(blocks.Take(blocks.Count - 1));
            grid.Children.Add(left);
            grid.Children.Add(blocks[^1]);
            result.Sections.Add(grid);
        }
        else result.Sections.AddRange(blocks);
        result.Sections.Add(net);
        if (o.Flag("showRates")) Stmt.AddRates(result, accounts, ex, ends);
        return result;
    }
}
