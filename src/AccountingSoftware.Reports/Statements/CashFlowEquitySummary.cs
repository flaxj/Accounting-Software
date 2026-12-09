using AccountingSoftware.Core;
using AccountingSoftware.Scheduling;

namespace AccountingSoftware.Reports;

/// <summary>Money flowing between the selected accounts and one counter-account.</summary>
public sealed record CashFlowLine(Account Account, Rational Amount);

/// <summary>Cash flow of a set of accounts over a period (direct method, grouped by counter-account), in the report currency.</summary>
public sealed record CashFlowData(DateOnly From, DateOnly To, Commodity Currency, IReadOnlyList<Account> Accounts,
    IReadOnlyList<CashFlowLine> MoneyIn, IReadOnlyList<CashFlowLine> MoneyOut, Rational TotalIn, Rational TotalOut)
{
    /// <summary>Money in minus money out.</summary>
    public Rational Difference => TotalIn - TotalOut;
}

/// <summary>Cash Flow (report id <c>cash-flow</c>).</summary>
public static class CashFlowReport
{
    /// <summary>Report id.</summary>
    public const string Id = "cash-flow";

    internal static readonly AccountType[] DefaultTypes = { AccountType.Bank, AccountType.Cash, AccountType.Asset, AccountType.Stock, AccountType.Mutual };

    internal static ReportDefinition Definition => new()
    {
        Id = Id, Name = "Cash Flow", Category = ReportCategories.IncomeAndExpense,
        Description = "Where money entering the selected accounts came from and where money leaving them went.",
        Options = b =>
        {
            b.Date("from", "Start Date", "General", RelativeDate.StartAccountingPeriod);
            b.Date("to", "End Date", "General", RelativeDate.Today);
            b.CurrencyOptions(ExchangeSource.PriceDbNearest, foreignOption: false);
            b.Flag("fullNames", "Show Full Account Names", "General", true);
            b.Flag("showSelected", "Show selected accounts", "General", true);
            b.Accounts("accounts", "Accounts", "Accounts", false, DefaultTypes);
            b.Integer("depth", "Account Display Depth (0 = all)", "Accounts", 2, 0, 20);
            b.Flag("includeSubaccounts", "Always show sub-accounts", "Accounts", false);
            b.Flag("excludeTrading", "Leave out trading accounts as counter-accounts", "Accounts", false);
        },
        Run = Run,
    };

    /// <summary>
    /// Computes the cash flow. Every split of a transaction that touches <paramref name="accounts"/> in the period and
    /// lies outside them is a counter-entry: a credit (negative value) is money in from that account, a debit money
    /// out to it. Values are converted from the transaction currency at the transaction date.
    /// </summary>
    public static CashFlowData Compute(Book book, IReadOnlyCollection<Account> accounts, DateOnly from, DateOnly to, ExchangeRates exchange, bool excludeTrading = false)
    {
        var set = new HashSet<Account>(accounts);
        var seen = new HashSet<Guid>();
        var moneyIn = new Dictionary<Account, Rational>();
        var moneyOut = new Dictionary<Account, Rational>();
        var rc = exchange.ReportCurrency;
        foreach (var a in set)
            foreach (var s in a.Splits)
            {
                var t = s.Transaction;
                if (t.PostedDate > to) break;
                if (t.PostedDate < from || t.IsVoided) continue;
                foreach (var other in t.Splits)
                {
                    if (other.Account is not { } oa || set.Contains(oa) || !seen.Add(other.Id)) continue;
                    if (excludeTrading && oa.Type == AccountType.Trading) continue;
                    if (other.Value.IsZero) continue;
                    var amount = exchange.Convert(other.Value.Abs(), t.Currency, rc, t.PostedDate);
                    var map = other.Value.IsNegative ? moneyIn : moneyOut;
                    map[oa] = map.TryGetValue(oa, out var v) ? v + amount : amount;
                }
            }
        static List<CashFlowLine> Lines(Dictionary<Account, Rational> m) =>
            m.OrderBy(kv => kv.Key.FullName, StringComparer.CurrentCulture).Select(kv => new CashFlowLine(kv.Key, kv.Value)).ToList();
        var zero = new Rational(0, rc.Fraction);
        return new CashFlowData(from, to, rc, set.OrderBy(a => a.FullName, StringComparer.CurrentCulture).ToList(), Lines(moneyIn), Lines(moneyOut),
            moneyIn.Values.Aggregate(zero, (x, y) => x + y), moneyOut.Values.Aggregate(zero, (x, y) => x + y));
    }

    internal static List<Account> Selection(ReportContext ctx)
    {
        var (book, o) = (ctx.Book, ctx.Options);
        var accounts = o.Accounts(book, "accounts") ?? Balances.OfTypes(book, DefaultTypes);
        if (o.Flag("includeSubaccounts")) accounts = accounts.SelectMany(a => a.SelfAndDescendants()).Distinct().ToList();
        return accounts;
    }

    private static ReportResult Run(ReportContext ctx)
    {
        var (book, o) = (ctx.Book, ctx.Options);
        var accounts = Selection(ctx);
        if (accounts.Count == 0) return ctx.Notice(Stmt.NoAccounts);
        DateOnly from = o.Date(book, "from"), to = o.Date(book, "to");
        var ex = Stmt.Exchange(ctx, to);
        var data = Compute(book, accounts, from, to, ex, o.Flag("excludeTrading"));
        var rc = data.Currency;
        var result = ctx.NewResult();
        result.Title = $"{result.Title} - {Stmt.Iso(from)} to {Stmt.Iso(to)}";
        result.Currency = rc;
        result.Data = data;
        string NameOf(Account a) => o.Flag("fullNames") ? a.FullName : a.Name;
        if (o.Flag("showSelected"))
        {
            var sel = result.AddSection("selected", "Selected Accounts");
            int limit = o.Integer("depth") <= 0 ? int.MaxValue : o.Integer("depth");
            var set = new HashSet<Account>(accounts);
            foreach (var a in Balances.TreeOrder(book).Where(set.Contains))
            {
                int depth = a.Depth;   // top-level accounts have depth 1
                if (depth > limit) continue;
                string label = NameOf(a);
                if (depth == limit && a.Children.Count > 0)
                    label += a.Descendants().All(set.Contains) ? " and subaccounts" : a.Descendants().Any(set.Contains) ? " and selected subaccounts" : "";
                sel.Add(RowKind.Data, 0, a, ReportCell.Label(label, a.Id));
            }
        }
        void Block(string id, string title, IReadOnlyList<CashFlowLine> lines, string totalLabel, Rational total)
        {
            var s = result.AddSection(id, title, new ReportColumn("account", ""), new ReportColumn("amount", "", true));
            foreach (var l in lines) s.Add(RowKind.Data, 0, l.Account, ReportCell.Label(NameOf(l.Account), l.Account.Id), ReportCell.Amount(l.Amount, rc));
            Stmt.AmountRow(s, RowKind.Total, totalLabel, rc, total);
        }
        Block("money-in", "Money into selected accounts comes from", data.MoneyIn, "Money In", data.TotalIn);
        Block("money-out", "Money out of selected accounts goes to", data.MoneyOut, "Money Out", data.TotalOut);
        var diff = result.AddSection("difference", null, new ReportColumn("label", ""), new ReportColumn("amount", "", true));
        Stmt.AmountRow(diff, RowKind.Total, "Difference", rc, data.Difference);
        if (o.Flag("showRates")) Stmt.AddRates(result, accounts.Concat(data.MoneyIn.Select(l => l.Account)).Concat(data.MoneyOut.Select(l => l.Account)), new[] { ex }, new[] { to });
        return result;
    }
}

/// <summary>Statement of changes in equity, in the report currency.</summary>
public sealed record EquityStatementData(DateOnly From, DateOnly To, Commodity Currency, Rational StartCapital, Rational NetIncome,
    Rational Investments, Rational Withdrawals, Rational UnrealizedGains, Rational CapitalIncrease, Rational EndCapital);

/// <summary>Equity Statement (report id <c>equity-statement</c>).</summary>
public static class EquityStatementReport
{
    /// <summary>Report id.</summary>
    public const string Id = "equity-statement";

    internal static ReportDefinition Definition => new()
    {
        Id = Id, Name = "Equity Statement", Category = ReportCategories.AssetsAndLiabilities,
        Description = "Opening capital, net income, investments, withdrawals and closing capital for a period.",
        Options = b =>
        {
            b.Date("from", "Start Date", "General", RelativeDate.StartAccountingPeriod);
            b.Date("to", "End Date", "General", RelativeDate.Today);
            b.Accounts("accounts", "Accounts", "Accounts");
            b.CurrencyOptions(ExchangeSource.PriceDbNearest);
            b.ClosingPatternOptions();
        },
        Run = Run,
    };

    /// <summary>
    /// Computes the statement. The opening position is the end of the day before <paramref name="from"/>; opening
    /// capital is converted at that day's rates, everything else at the rates of <paramref name="to"/>.
    /// </summary>
    public static EquityStatementData Compute(Book book, IReadOnlyCollection<Account> accounts, DateOnly from, DateOnly to,
        ExchangeSource source, Commodity reportCurrency, TransactionPattern? closing = null)
    {
        closing ??= TransactionPattern.DefaultClosing;
        var cls = AccountClasses.Classify(accounts);
        var incExp = cls[AccountClass.Income].Concat(cls[AccountClass.Expense]).Concat(cls[AccountClass.Trading]).ToList();
        var equity = cls[AccountClass.Equity];
        var all = cls[AccountClass.Asset].Concat(cls[AccountClass.Liability]).Concat(equity).Concat(incExp).ToList();
        var start = from.AddDays(-1);
        var exStart = new ExchangeRates(book, source, reportCurrency, start);
        var exEnd = new ExchangeRates(book, source, reportCurrency, to);

        Rational Unrealized(DateOnly d, ExchangeRates ex)
        {
            var bal = Balances.BalanceAt(all, d);
            return ex.Sum(bal) - ex.With(ExchangeSource.AverageCost).Sum(bal);
        }
        Rational netIncome = exEnd.Sum(Balances.PeriodChange(incExp, from, to, onlyMatching: closing) - Balances.PeriodChange(incExp, from, to, includeClosing: true));
        Rational unrealStart = Unrealized(start, exStart), unrealEnd = Unrealized(to, exEnd);
        Rational netUnrealized = unrealEnd - unrealStart;
        var rawEquityStart = Balances.BalanceAt(equity, start);
        var preClosingEquityEnd = Balances.BalanceAt(equity, to) - Balances.PeriodChange(equity, from, to, onlyMatching: closing);
        Rational netInvestment = exEnd.Sum(rawEquityStart - preClosingEquityEnd);
        Rational withdrawals = exEnd.Sum(Balances.ValueChange(equity, from, to, s => s.Value.IsPositive));
        Rational investments = netInvestment + withdrawals;
        Rational increase = netIncome + investments + netUnrealized - withdrawals;
        Rational startCapital = unrealStart - exStart.Sum(rawEquityStart) - exStart.Sum(Balances.BalanceAt(incExp, start));
        return new EquityStatementData(from, to, reportCurrency, startCapital, netIncome, investments, withdrawals, netUnrealized, increase, startCapital + increase);
    }

    private static ReportResult Run(ReportContext ctx)
    {
        var (book, o) = (ctx.Book, ctx.Options);
        var accounts = o.Accounts(book, "accounts") ?? Balances.TreeOrder(book);
        if (accounts.Count == 0) return ctx.Notice(Stmt.NoAccounts);
        DateOnly from = o.Date(book, "from"), to = o.Date(book, "to");
        var rc = o.Commodity(book, "currency");
        var data = Compute(book, accounts, from, to, o.Choice<ExchangeSource>("priceSource"), rc, IncomeStatementReport.ClosingPattern(o));
        var result = ctx.NewResult();
        result.Subtitle = Stmt.Period(from, to);
        result.Title = Stmt.Title(ctx, result, "").TrimEnd();
        result.Currency = rc;
        result.Data = data;
        var s = result.AddSection("equity", null, new ReportColumn("label", ""), new ReportColumn("amount", "", true));
        Stmt.AmountRow(s, RowKind.Data, $"Capital, {Stmt.Iso(from)}", rc, data.StartCapital);
        Stmt.SwitchRow(s, RowKind.Data, "Net income for Period", "Net loss for Period", rc, new[] { data.NetIncome }, false);
        Stmt.AmountRow(s, RowKind.Data, "Investments for Period", rc, data.Investments);
        Stmt.AmountRow(s, RowKind.Data, "Withdrawals for Period", rc, data.Withdrawals);
        Stmt.SwitchRow(s, RowKind.Data, "Unrealized Gains for Period", "Unrealized Losses for Period", rc, new[] { data.UnrealizedGains }, true);
        Stmt.SwitchRow(s, RowKind.Subtotal, "Increase in capital", "Decrease in capital", rc, new[] { data.CapitalIncrease }, false);
        Stmt.AmountRow(s, RowKind.Total, $"Capital, {Stmt.Iso(to)}", rc, data.EndCapital);
        if (o.Flag("showRates"))
        {
            var start = from.AddDays(-1);
            var src = o.Choice<ExchangeSource>("priceSource");
            Stmt.AddRates(result, accounts, new[] { new ExchangeRates(book, src, rc, start), new ExchangeRates(book, src, rc, to) }, new[] { start, to });
        }
        return result;
    }
}

/// <summary>One line of the account summary.</summary>
public sealed record AccountSummaryLine(AccountTableRow Row, Rational? Balance);

/// <summary>Account summary data: the account table with report-currency balances (display sign).</summary>
public sealed record AccountSummaryData(DateOnly Date, Commodity Currency, IReadOnlyList<AccountSummaryLine> Lines);

/// <summary>
/// Account Summary (<c>account-summary</c>) and Future Scheduled Transactions Summary (<c>sx-summary</c>): a chart of
/// accounts listing with balances.
/// </summary>
public static class AccountSummaryReport
{
    /// <summary>Report id of the Account Summary.</summary>
    public const string Id = "account-summary";
    /// <summary>Report id of the Future Scheduled Transactions Summary.</summary>
    public const string ScheduledId = "sx-summary";

    internal static ReportDefinition Definition(bool scheduled) => new()
    {
        Id = scheduled ? ScheduledId : Id,
        Name = scheduled ? "Future Scheduled Transactions Summary" : "Account Summary",
        Category = ReportCategories.AssetsAndLiabilities,
        Description = scheduled ? "Net amount scheduled transactions will post to each account in a period." : "Chart of accounts with balances at a date.",
        Options = b =>
        {
            if (scheduled) b.Date("from", "Start Date", "General", RelativeDate.Today);
            b.Date("date", scheduled ? "End Date" : "Date", "General", scheduled ? RelativeDate.OneMonthAhead : RelativeDate.Today);
            b.Accounts("accounts", "Accounts", "Accounts");
            b.TreeOptions(3).Remove("flatten");
            b.Choice("depthBehavior", "Depth limit behavior", "Accounts", DepthLimitBehavior.Summarize);
            b.CurrencyOptions(ExchangeSource.PriceDbNearest);
            b.Flag("showBalance", "Account Balance", "Display", true);
            b.Flag("showCode", "Account Code", "Display", true);
            b.Flag("showDescription", "Account Description", "Display", false);
            b.Flag("showType", "Account Type", "Display", false);
            b.Flag("showNotes", "Account Notes", "Display", false);
        },
        Run = ctx => Run(ctx, scheduled),
    };

    private static ReportResult Run(ReportContext ctx, bool scheduled)
    {
        var (book, o) = (ctx.Book, ctx.Options);
        var accounts = o.Accounts(book, "accounts") ?? Balances.TreeOrder(book).Where(a => a.Type != AccountType.Trading).ToList();
        if (accounts.Count == 0) return ctx.Notice(Stmt.NoAccounts);
        var date = o.Date(book, "date");
        var ex = Stmt.Exchange(ctx, date);
        var rc = ex.ReportCurrency;
        var behavior = Stmt.Behavior(o);
        var table = new AccountTableOptions
        {
            End = date, DepthLimit = Stmt.Depth(o), LimitBehavior = behavior, ParentSubtotals = o.Flag("parentSubtotals"),
            ShowZeroBalanceAccounts = o.Flag("showZeroAccounts"),
        };
        var result = ctx.NewResult();
        if (scheduled)
        {
            var from = o.Date(book, "from");
            var projection = new ScheduledTransactionService(book).ProjectCashFlow(from, date);
            table = table with { CustomBalance = a => new CommodityCollector(a.Commodity ?? rc, projection.For(a)) };
            result.Subtitle = $"{Stmt.Iso(from)} to {Stmt.Iso(date)}";
            foreach (var e in projection.Errors) result.Notices.Add(e);
        }
        else result.Subtitle = Stmt.Iso(date);
        result.Title = Stmt.Title(ctx, result, "").TrimEnd();
        result.Currency = rc;
        var rows = AccountTable.Build(book, accounts, table);
        var cols = new List<ReportColumn>();
        if (o.Flag("showCode")) cols.Add(new("code", "Code"));
        if (o.Flag("showType")) cols.Add(new("type", "Type"));
        if (o.Flag("showDescription")) cols.Add(new("description", "Description"));
        cols.Add(new("account", "Account title"));
        if (o.Flag("showBalance")) cols.Add(new("balance", "Balance", true));
        if (o.Flag("showNotes")) cols.Add(new("notes", "Notes"));
        var s = result.AddSection("accounts", null, cols.ToArray());
        var lines = new List<AccountSummaryLine>();
        foreach (var row in rows)
        {
            var a = row.Account;
            var cell = Stmt.AmountCell(row, o, ex, date, behavior, Stmt.Reversed(a));
            lines.Add(new AccountSummaryLine(row, cell.Value));
            var cells = new List<ReportCell>();
            if (o.Flag("showCode")) cells.Add(ReportCell.Label(row.IsSubtotal ? "" : a.Code));
            if (o.Flag("showType")) cells.Add(ReportCell.Label(row.IsSubtotal ? "" : a.Type.ToString()));
            if (o.Flag("showDescription")) cells.Add(ReportCell.Label(row.IsSubtotal ? "" : a.Description));
            int nameColumn = cells.Count;
            cells.Add(ReportCell.Label(row.Label, a.Id));
            if (o.Flag("showBalance")) cells.Add(cell);
            if (o.Flag("showNotes")) cells.Add(ReportCell.Label(row.IsSubtotal ? "" : a.Notes));
            s.Rows.Add(new ReportRow { Kind = row.IsSubtotal ? RowKind.Subtotal : RowKind.Data, Indent = row.DisplayDepth, IndentColumn = nameColumn, Cells = cells, AccountId = a.Id });
        }
        result.Data = new AccountSummaryData(date, rc, lines);
        if (o.Flag("showRates")) Stmt.AddRates(result, accounts, new[] { ex }, new[] { date });
        return result;
    }
}
