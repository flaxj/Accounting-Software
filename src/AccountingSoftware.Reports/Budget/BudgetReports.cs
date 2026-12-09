using AccountingSoftware.Core;
using AccountingSoftware.Scheduling;

namespace AccountingSoftware.Reports;

/// <summary>Budgeted income statement figures in the report currency.</summary>
public sealed record BudgetIncomeStatementData(Budget Budget, int FromPeriod, int ToPeriod, Commodity Currency,
    Rational TotalRevenue, Rational TotalExpenses, Rational NetIncome);

/// <summary>Budgeted balance sheet figures in the report currency ("existing" = at the budget start, "new" = budgeted change).</summary>
public sealed record BudgetBalanceSheetData(Budget Budget, Commodity Currency, Rational TotalAssets, Rational TotalLiabilities, Rational Equity,
    Rational ExistingRetainedEarnings, Rational NewRetainedEarnings, Rational TotalEquity, Rational TotalLiabilitiesAndEquity);

/// <summary>One line of the budget flow.</summary>
public sealed record BudgetFlowLine(Account Account, Rational Budgeted, Rational Actual);

/// <summary>Budget flow of one period (display sign, report currency).</summary>
public sealed record BudgetFlowData(Budget Budget, int Period, Commodity Currency, IReadOnlyList<BudgetFlowLine> Income, IReadOnlyList<BudgetFlowLine> Expenses,
    IReadOnlyList<BudgetFlowLine> Transfers)
{
    /// <summary>Budgeted income minus expenses minus transfers.</summary>
    public Rational RemainingBudgeted => Sum(Income, true) - Sum(Expenses, true) - Sum(Transfers, true);
    /// <summary>Actual income minus expenses minus transfers.</summary>
    public Rational RemainingActual => Sum(Income, false) - Sum(Expenses, false) - Sum(Transfers, false);
    internal static Rational Sum(IEnumerable<BudgetFlowLine> lines, bool budget) => lines.Aggregate(Rational.Zero, (x, l) => x + (budget ? l.Budgeted : l.Actual));
}

/// <summary>
/// Budget reports: Budget Report (<c>budget-report</c>), Budget Income Statement (<c>budget-income-statement</c>),
/// Budget Balance Sheet (<c>budget-balance-sheet</c>), Budget Flow (<c>budget-flow</c>) and Budget Chart
/// (<c>budget-barchart</c>).
/// </summary>
public static class BudgetReports
{
#pragma warning disable CS1591
    public const string BudgetReportId = "budget-report", IncomeStatementId = "budget-income-statement", BalanceSheetId = "budget-balance-sheet",
        FlowId = "budget-flow", ChartId = "budget-barchart";
#pragma warning restore CS1591
    /// <summary>Entity kind of the budget option.</summary>
    public const string BudgetEntityKind = SchedulingModule.BudgetDiscriminator;

    internal const string NoBudget = "No budget found. Create a budget first, or choose one in the report options.";

    private static Budget? ResolveBudget(ReportContext ctx)
    {
        var svc = new BudgetService(ctx.Book);
        return ctx.Options.Entity("budget") is { } id ? svc.Find(id) : svc.GetDefault();
    }

    private static void BudgetOption(OptionSetBuilder b) => b.Entity("budget", "Budget", "General", BudgetEntityKind);

    private static void RangeOptions(OptionSetBuilder b)
    {
        b.Choice("rangeStart", "Range start", "General", BudgetPeriodSelector.First);
        b.Integer("rangeStartManual", "Exact start period", "General", 1, 1, Budget.MaxPeriods);
        b.Choice("rangeEnd", "Range end", "General", BudgetPeriodSelector.Last);
        b.Integer("rangeEndManual", "Exact end period", "General", 1, 1, Budget.MaxPeriods);
    }

    private static (int From, int To) Range(ReportContext ctx, Budget budget)
    {
        var svc = new BudgetService(ctx.Book);
        var o = ctx.Options;
        int from = svc.ResolvePeriod(budget, o.Choice<BudgetPeriodSelector>("rangeStart"), o.Integer("rangeStartManual"));
        int to = svc.ResolvePeriod(budget, o.Choice<BudgetPeriodSelector>("rangeEnd"), o.Integer("rangeEndManual"));
        return (from, Math.Max(from, to));
    }

    /// <summary>
    /// The budget amount that belongs to the account alone over the periods (natural sign, account commodity): an
    /// explicit amount less the children's roll-ups, so that summing an account with its descendants gives the roll-up.
    /// </summary>
    public static Rational OwnBudget(BudgetService budgets, Budget budget, Account account, int fromPeriod, int toPeriod)
    {
        var sum = Rational.Zero;
        for (int p = fromPeriod; p <= toPeriod; p++)
        {
            if (budget.GetValueOrNull(account.Id, p) is not { } own) continue;
            sum += own;
            foreach (var c in account.Children) sum -= budgets.GetRolledUpValue(budget, c, p);
        }
        return sum;
    }

    // ------------------------------------------------------------------ budget report

    internal static ReportDefinition BudgetReport => new()
    {
        Id = BudgetReportId, Name = "Budget Report", Category = ReportCategories.Budget,
        Description = "Budget, actual and difference per account and budget period.",
        Options = b =>
        {
            BudgetOption(b);
            RangeOptions(b);
            b.Flag("accumulate", "Use accumulated amounts", "General", false);
            b.Accounts("accounts", "Accounts", "Accounts");
            b.Integer("depth", "Account Display Depth (0 = all)", "Accounts", 0, 0, 20);
            b.Flag("showBudget", "Show Budget", "Display", true);
            b.Flag("showActual", "Show Actual", "Display", true);
            b.Flag("showDifference", "Show Difference", "Display", false);
            b.Flag("showNotes", "Show Budget Notes", "Display", false);
            b.Flag("showTotal", "Show Column with Totals", "Display", true);
            b.Flag("showZeroRows", "Include accounts with zero total balances and budget values", "Display", false);
        },
        Run = ctx =>
        {
            var (book, o) = (ctx.Book, ctx.Options);
            if (ResolveBudget(ctx) is not { } budget) return ctx.Notice(NoBudget);
            var accounts = o.Accounts(book, "accounts") is { } sel ? Balances.TreeOrder(book).Where(sel.Contains).ToList() : Balances.TreeOrder(book);
            if (o.Integer("depth") > 0) accounts = accounts.Where(a => a.Depth <= o.Integer("depth")).ToList();
            if (accounts.Count == 0) return ctx.Notice(Stmt.NoAccounts);
            var (from, to) = Range(ctx, budget);
            var report = new BudgetService(book).BuildReport(budget, new BudgetReportOptions
            {
                Accounts = accounts, FromPeriod = from, ToPeriod = to, Accumulate = o.Flag("accumulate"), OmitZeroRows = !o.Flag("showZeroRows"),
            });
            var result = ctx.NewResult(budget.Name);
            result.Data = report;
            var kinds = new List<(string Key, string Label, Func<BudgetReportCell, Rational> Get)>();
            if (o.Flag("showBudget")) kinds.Add(("budget", "Bgt", c => c.Budget));
            if (o.Flag("showActual")) kinds.Add(("actual", "Act", c => c.Actual));
            if (o.Flag("showDifference")) kinds.Add(("difference", "Diff", c => c.Difference));
            var cols = new List<ReportColumn> { new("account", "Account") };
            foreach (var p in report.Periods)
            {
                foreach (var k in kinds) cols.Add(new($"{k.Key}:{p.Period}", $"{Stmt.Iso(p.Start)} {k.Label}", true));
                if (o.Flag("showNotes")) cols.Add(new($"note:{p.Period}", "Notes"));
            }
            if (o.Flag("showTotal")) foreach (var k in kinds) cols.Add(new($"{k.Key}:total", $"Total {k.Label}", true));
            var s = result.AddSection("budget", null, cols.ToArray());
            foreach (var row in report.Rows)
            {
                var com = row.Account.Commodity ?? book.DefaultCurrency;
                var cells = new List<ReportCell> { ReportCell.Label(row.Account.Name, row.Account.Id) };
                foreach (var c in row.Cells)
                {
                    foreach (var k in kinds) cells.Add(ReportCell.Amount(com.Round(k.Get(c)), com));
                    if (o.Flag("showNotes")) cells.Add(ReportCell.Label(c.Note));
                }
                if (o.Flag("showTotal")) foreach (var k in kinds) cells.Add(ReportCell.Amount(com.Round(k.Get(row.Total)), com));
                s.Rows.Add(new ReportRow { Indent = row.Account.Depth - 1, Cells = cells, AccountId = row.Account.Id });
            }
            return result;
        },
    };

    // ------------------------------------------------------------------ budget income statement

    internal static ReportDefinition IncomeStatement => new()
    {
        Id = IncomeStatementId, Name = "Budget Income Statement", Category = ReportCategories.Budget,
        Description = "Budgeted revenue, expenses and net income over a range of budget periods.",
        Options = b =>
        {
            BudgetOption(b);
            b.Flag("usePeriodRange", "Report for range of budget periods", "General", false);
            RangeOptions(b);
            b.Accounts("accounts", "Accounts", "Accounts", false, AccountType.Income, AccountType.Expense);
            b.TreeOptions(3).CurrencyOptions(ExchangeSource.PriceDbNearest);
            b.Flag("standardOrder", "Display in standard, income first, order", "Display", true);
        },
        Run = ctx =>
        {
            var (book, o) = (ctx.Book, ctx.Options);
            if (ResolveBudget(ctx) is not { } budget) return ctx.Notice(NoBudget);
            var accounts = o.Accounts(book, "accounts") ?? Balances.OfClasses(book, AccountClass.Income, AccountClass.Expense);
            if (accounts.Count == 0) return ctx.Notice(Stmt.NoAccounts);
            var (from, to) = o.Flag("usePeriodRange") ? Range(ctx, budget) : (0, budget.NumPeriods - 1);
            var svc = new BudgetService(book);
            var end = budget.GetPeriodEnd(to);
            var ex = Stmt.Exchange(ctx, end);
            var rc = ex.ReportCurrency;
            var behavior = Stmt.Behavior(o);
            CommodityCollector Own(Account a) => new(a.Commodity ?? rc, OwnBudget(svc, budget, a, from, to));
            var table = new AccountTableOptions
            {
                End = end, DepthLimit = Stmt.Depth(o), LimitBehavior = behavior, ParentSubtotals = o.Flag("parentSubtotals"),
                ShowZeroBalanceAccounts = o.Flag("showZeroAccounts"), CustomBalance = Own,
            };
            var cls = AccountClasses.Classify(accounts);
            Rational Total(AccountClass c) => ex.Sum(cls[c].Aggregate(new CommodityCollector(), (col, a) => col.Merge(Own(a))));
            Rational revenue = -Total(AccountClass.Income), expenses = Total(AccountClass.Expense);
            var result = ctx.NewResult($"{budget.Name}: {Stmt.Period(budget.GetPeriodStart(from), end)}");
            result.Currency = rc;
            result.Data = new BudgetIncomeStatementData(budget, from, to, rc, revenue, expenses, revenue - expenses);
            var cols = new[] { new ReportColumn("account", ""), new ReportColumn("amount", "", true) };
            ReportSection Block(string id, string title, AccountClass c, string totalLabel, Rational total)
            {
                var s = new ReportSection { Id = id, Title = title, Columns = cols.ToList() };
                Stmt.AddAccountRows(s, AccountTable.Build(book, cls[c].ToList(), table).Select(r => new[] { r }).ToList(), o, new[] { ex }, new[] { end }, behavior);
                Stmt.AmountRow(s, RowKind.Total, totalLabel, rc, total);
                return s;
            }
            var blocks = new List<ReportSection>
            {
                Block("revenue", "Revenues", AccountClass.Income, "Total Revenue", revenue),
                Block("expenses", "Expenses", AccountClass.Expense, "Total Expenses", expenses),
            };
            if (!o.Flag("standardOrder")) blocks.Reverse();
            result.Sections.AddRange(blocks);
            var net = result.AddSection("net", null, cols);
            Stmt.SwitchRow(net, RowKind.Total, "Net income for Period", "Net loss for Period", rc, new[] { revenue - expenses }, false);
            if (o.Flag("showRates")) Stmt.AddRates(result, accounts, new[] { ex }, new[] { end });
            return result;
        },
    };

    // ------------------------------------------------------------------ budget balance sheet

    internal static ReportDefinition BalanceSheet => new()
    {
        Id = BalanceSheetId, Name = "Budget Balance Sheet", Category = ReportCategories.Budget,
        Description = "Projected balance sheet: balances at the budget start plus the budgeted changes.",
        Options = b =>
        {
            BudgetOption(b);
            b.Accounts("accounts", "Accounts", "Accounts");
            b.TreeOptions(3).CurrencyOptions(ExchangeSource.PriceDbNearest);
            b.Flag("splitRetained", "Show existing and new retained earnings separately", "Display", true);
            b.Flag("standardOrder", "Standard order (liabilities before equity)", "General", true);
        },
        Run = ctx =>
        {
            var (book, o) = (ctx.Book, ctx.Options);
            if (ResolveBudget(ctx) is not { } budget) return ctx.Notice(NoBudget);
            var accounts = o.Accounts(book, "accounts") ?? Balances.OfClasses(book, Enum.GetValues<AccountClass>());
            if (accounts.Count == 0) return ctx.Notice(Stmt.NoAccounts);
            var svc = new BudgetService(book);
            int last = budget.NumPeriods - 1;
            var start = budget.GetPeriodStart(0).AddDays(-1);
            var end = budget.GetPeriodEnd(last);
            var ex = Stmt.Exchange(ctx, start);
            var rc = ex.ReportCurrency;
            var behavior = Stmt.Behavior(o);
            CommodityCollector New(Account a) => new(a.Commodity ?? rc, OwnBudget(svc, budget, a, 0, last));
            CommodityCollector Projected(Account a) => Balances.BalanceAt(a, start) + New(a);
            var cls = AccountClasses.Classify(accounts);
            CommodityCollector Sum(IEnumerable<Account> list, Func<Account, CommodityCollector> f) => list.Aggregate(new CommodityCollector(), (col, a) => col.Merge(f(a)));
            Rational assets = ex.Sum(Sum(cls[AccountClass.Asset], Projected));
            Rational liabilities = -ex.Sum(Sum(cls[AccountClass.Liability], Projected));
            Rational equity = -ex.Sum(Sum(cls[AccountClass.Equity], Projected));
            var incExp = cls[AccountClass.Income].Concat(cls[AccountClass.Expense]).ToList();
            Rational existing = -ex.Sum(Balances.BalanceAt(incExp, start));
            Rational fresh = -ex.Sum(Sum(incExp, New));
            Rational totalEquity = equity + existing + fresh;
            var result = ctx.NewResult($"{budget.Name}: {Stmt.Iso(end)}");
            result.Currency = rc;
            result.Data = new BudgetBalanceSheetData(budget, rc, assets, liabilities, equity, existing, fresh, totalEquity, liabilities + totalEquity);
            var table = new AccountTableOptions
            {
                End = end, DepthLimit = Stmt.Depth(o), LimitBehavior = behavior, ParentSubtotals = o.Flag("parentSubtotals"),
                ShowZeroBalanceAccounts = o.Flag("showZeroAccounts"), CustomBalance = Projected,
            };
            var cols = new[] { new ReportColumn("account", ""), new ReportColumn("amount", "", true) };
            ReportSection Block(string id, string title, AccountClass c)
            {
                var s = new ReportSection { Id = id, Title = title, Columns = cols.ToList() };
                Stmt.AddAccountRows(s, AccountTable.Build(book, cls[c].ToList(), table).Select(r => new[] { r }).ToList(), o, new[] { ex }, new[] { start }, behavior);
                return s;
            }
            var a = Block("assets", "Assets", AccountClass.Asset);
            Stmt.AmountRow(a, RowKind.Total, "Total Assets", rc, assets);
            var l = Block("liabilities", "Liabilities", AccountClass.Liability);
            Stmt.AmountRow(l, RowKind.Total, "Total Liabilities", rc, liabilities);
            var e = Block("equity", "Equity", AccountClass.Equity);
            if (o.Flag("splitRetained"))
            {
                Stmt.SwitchRow(e, RowKind.Data, "Existing Retained Earnings", "Existing Retained Losses", rc, new[] { existing }, true);
                Stmt.SwitchRow(e, RowKind.Data, "New Retained Earnings", "New Retained Losses", rc, new[] { fresh }, true);
            }
            else Stmt.SwitchRow(e, RowKind.Data, "Retained Earnings", "Retained Losses", rc, new[] { existing + fresh }, true);
            Stmt.AmountRow(e, RowKind.Total, "Total Equity", rc, totalEquity);
            var right = o.Flag("standardOrder") ? new[] { l, e } : new[] { e, l };
            Stmt.AmountRow(right[1], RowKind.Total, "Total Liabilities & Equity", rc, liabilities + totalEquity);
            result.Sections.Add(a);
            result.Sections.AddRange(right);
            if (o.Flag("showRates")) Stmt.AddRates(result, accounts, new[] { ex }, new[] { start });
            return result;
        },
    };

    // ------------------------------------------------------------------ budget flow

    internal static ReportDefinition Flow => new()
    {
        Id = FlowId, Name = "Budget Flow", Category = ReportCategories.Budget,
        Description = "Budgeted and actual amounts of one budget period, with what remains to budget.",
        Options = b =>
        {
            BudgetOption(b);
            b.Choice("period", "Period", "General", BudgetPeriodSelector.Current);
            b.Integer("periodManual", "Exact period", "General", 1, 1, 60);
            b.Accounts("accounts", "Accounts", "Accounts");
            b.Commodity("currency", "Report's currency", "General");
            b.Choice("priceSource", "Price Source", "General", ExchangeSource.PriceDbNearest);
        },
        Run = ctx =>
        {
            var (book, o) = (ctx.Book, ctx.Options);
            if (ResolveBudget(ctx) is not { } budget) return ctx.Notice(NoBudget);
            var svc = new BudgetService(book);
            int period = svc.ResolvePeriod(budget, o.Choice<BudgetPeriodSelector>("period"), o.Integer("periodManual"));
            var (start, end) = budget.GetPeriodBounds(period);
            var ex = Stmt.Exchange(ctx, end);
            var rc = ex.ReportCurrency;
            var selected = o.Accounts(book, "accounts") is { } sel ? new HashSet<Account>(sel) : null;
            // leaves and explicitly budgeted accounts carry their own amounts; parents without an amount are covered by their children
            var lines = new Dictionary<AccountClass, List<BudgetFlowLine>>();
            foreach (var a in Balances.TreeOrder(book))
            {
                if (selected is not null && !selected.Contains(a)) continue;
                if (AccountClasses.Of(a) is not { } c || c == AccountClass.Trading) continue;
                var com = a.Commodity ?? rc;
                Rational budgeted = OwnBudget(svc, budget, a, period, period);
                Rational actual = a.GetBalanceChange(start, end, BalanceKind.NoClosing);
                bool transfer = c is not (AccountClass.Income or AccountClass.Expense);
                // income and expenses: every account with a budget or activity; transfers: only budgeted accounts
                if (transfer ? !budget.AccountIds.Contains(a.Id) || (budgeted.IsZero && actual.IsZero) : budgeted.IsZero && actual.IsZero) continue;
                var key = transfer ? AccountClass.Asset : c;
                if (!lines.TryGetValue(key, out var list)) lines[key] = list = new List<BudgetFlowLine>();
                // income is shown positive; expenses and transfers debit-positive, so remaining = income - expenses - transfers
                int sign = c == AccountClass.Income ? -1 : 1;
                list.Add(new BudgetFlowLine(a, ex.Convert(budgeted * sign, com), ex.Convert(actual * sign, com)));
            }
            List<BudgetFlowLine> Get(AccountClass c) => lines.TryGetValue(c, out var l) ? l : new List<BudgetFlowLine>();
            var data = new BudgetFlowData(budget, period, rc, Get(AccountClass.Income), Get(AccountClass.Expense), Get(AccountClass.Asset));
            var result = ctx.NewResult($"{budget.Name}: {Stmt.Iso(start)} to {Stmt.Iso(end)}");
            result.Currency = rc;
            result.Data = data;
            var cols = new[] { new ReportColumn("account", "Account"), new ReportColumn("budgeted", "Budgeted", true), new ReportColumn("actual", "Actual", true) };
            void Block(string id, string title, IReadOnlyList<BudgetFlowLine> list)
            {
                var s = result.AddSection(id, title, cols);
                foreach (var line in list) s.Add(RowKind.Data, 0, line.Account, ReportCell.Label(line.Account.FullName, line.Account.Id), ReportCell.Amount(line.Budgeted, rc), ReportCell.Amount(line.Actual, rc));
                Stmt.AmountRow(s, RowKind.Total, "Total " + title, rc, BudgetFlowData.Sum(list, true), BudgetFlowData.Sum(list, false));
            }
            Block("income", "Income", data.Income);
            Block("expenses", "Expenses", data.Expenses);
            Block("transfers", "Transfers", data.Transfers);
            var rem = result.AddSection("remaining", null, cols);
            Stmt.AmountRow(rem, RowKind.Total, "Remaining", rc, data.RemainingBudgeted, data.RemainingActual);
            return result;
        },
    };

    // ------------------------------------------------------------------ budget chart

    internal static ReportDefinition Chart => new()
    {
        Id = ChartId, Name = "Budget Chart", Category = ReportCategories.Budget,
        Description = "Budget versus actual per period for one account, optionally as a running sum.",
        Options = b =>
        {
            BudgetOption(b);
            RangeOptions(b);
            b.Account("account", "Account", "Accounts");
            b.Flag("runningSum", "Running Sum", "Display", true);
            b.Choice("chartKind", "Chart Type", "Display", ChartKind.Bar);
        },
        Run = ctx =>
        {
            var (book, o) = (ctx.Book, ctx.Options);
            if (ResolveBudget(ctx) is not { } budget) return ctx.Notice(NoBudget);
            if (o.Account(book, "account") is not { } account) return ctx.Notice(Stmt.NoAccounts);
            var (from, to) = Range(ctx, budget);
            var report = new BudgetService(book).BuildReport(budget, new BudgetReportOptions { Accounts = new[] { account }, FromPeriod = from, ToPeriod = to, Accumulate = o.Flag("runningSum") });
            var row = report.Rows[0];
            var dates = report.Periods.Select(p => budget.GetPeriodStart(p.Period)).ToList();
            var com = account.Commodity ?? book.DefaultCurrency;
            var data = new TimeSeriesData(dates, new[]
            {
                new ChartSeries("Budget", row.Cells.Select(c => com.Round(c.Budget)).ToList(), account.Id),
                new ChartSeries("Actual", row.Cells.Select(c => com.Round(c.Actual)).ToList(), account.Id),
            }, com);
            var result = ctx.NewResult($"{budget.Name}: {account.FullName}");
            result.Currency = com;
            result.Data = data;
            var s = result.AddSection("chart");
            var kind = o.Choice<ChartKind>("chartKind");
            s.Chart = new ChartData { Kind = kind is ChartKind.Line ? ChartKind.Line : ChartKind.Bar, Title = result.Subtitle, Dates = dates, Categories = dates.Select(Stmt.Iso).ToList(), Series = data.Series, Currency = com };
            return result;
        },
    };
}
