using AccountingSoftware.Core;

namespace AccountingSoftware.Reports;

/// <summary>Variant of the trial balance.</summary>
public enum TrialBalanceVariant
{
    /// <summary>Current trial balance: general-journal exact balances.</summary>
    Current,
    /// <summary>Pre-adjustment trial balance: no adjusting or closing entries.</summary>
    PreAdjusting,
    /// <summary>Full end-of-period work sheet with five debit/credit pairs.</summary>
    WorkSheet,
}

/// <summary>A debit/credit pair; both null means blank.</summary>
public sealed record DebitCredit(Rational? Debit, Rational? Credit)
{
    /// <summary>The blank pair.</summary>
    public static DebitCredit Empty { get; } = new(null, null);

    /// <summary>Places a signed amount: negative on the credit side, otherwise debit; zero is blank.</summary>
    public static DebitCredit Place(Rational signed) => signed.IsZero ? Empty : signed.IsNegative ? new(null, -signed) : new(signed, null);
}

/// <summary>One line of a trial balance; <see cref="Columns"/> has one pair per column group of the report.</summary>
public sealed record TrialBalanceRow(Account? Account, string Label, IReadOnlyList<DebitCredit> Columns);

/// <summary>The trial balance figures in the report currency.</summary>
public sealed record TrialBalanceData(TrialBalanceVariant Variant, DateOnly From, DateOnly To, Commodity Currency,
    IReadOnlyList<string> ColumnGroups, IReadOnlyList<TrialBalanceRow> Rows, TrialBalanceRow Totals,
    TrialBalanceRow? NetIncome, TrialBalanceRow? BalancedTotals);

/// <summary>Trial Balance (report id <c>trial-balance</c>): current, pre-adjusting and work-sheet variants.</summary>
public static class TrialBalanceReport
{
    /// <summary>Report id.</summary>
    public const string Id = "trial-balance";

    internal static ReportDefinition Definition => new()
    {
        Id = Id, Name = "Trial Balance", Category = ReportCategories.IncomeAndExpense,
        Description = "Debit and credit balances of every account; optionally the full end-of-period work sheet.",
        Options = b =>
        {
            b.Date("from", "Start of Adjusting/Closing", "General", RelativeDate.StartAccountingPeriod);
            b.Date("to", "Date of Report", "General", RelativeDate.Today);
            b.Choice("variant", "Report variation", "General", TrialBalanceVariant.Current);
            b.Accounts("accounts", "Accounts", "Accounts");
            b.Accounts("grossAccounts", "Gross adjustment accounts", "Merchandising", true);
            b.Accounts("incomeSummaryAccounts", "Income summary accounts", "Merchandising", true);
            b.CurrencyOptions(ExchangeSource.AverageCost, showForeign: false);
            b.ClosingPatternOptions(adjusting: true);
        },
        Run = Run,
    };

    /// <summary>Computes the trial balance.</summary>
    public static TrialBalanceData Compute(Book book, IReadOnlyCollection<Account> accounts, DateOnly from, DateOnly to, TrialBalanceVariant variant,
        ExchangeRates exchange, TransactionPattern? closing = null, TransactionPattern? adjusting = null,
        IReadOnlyCollection<Account>? grossAccounts = null, IReadOnlyCollection<Account>? incomeSummaryAccounts = null)
    {
        closing ??= TransactionPattern.DefaultClosing;
        adjusting ??= TransactionPattern.DefaultAdjusting;
        var gross = new HashSet<Account>(grossAccounts ?? Array.Empty<Account>());
        var summary = new HashSet<Account>(incomeSummaryAccounts ?? Array.Empty<Account>());
        var rc = exchange.ReportCurrency;
        var selected = new HashSet<Account>(accounts);
        var rowAccounts = Balances.TreeOrder(book).Where(a => selected.Contains(a) && AccountClasses.Of(a) is { } c && c != AccountClass.Trading).ToList();
        bool sheet = variant == TrialBalanceVariant.WorkSheet;
        var groups = sheet ? new[] { "Trial Balance", "Adjustments", "Adjusted Trial Balance", "Income Statement", "Balance Sheet" } : new[] { "Trial Balance" };
        int n = groups.Length;
        var debit = new Rational[n];
        var credit = new Rational[n];
        var rows = new List<TrialBalanceRow>();
        var averageCost = exchange.With(ExchangeSource.AverageCost);
        Rational gainTb = Rational.Zero, gainAtb = Rational.Zero;
        bool withGain = exchange.Source != ExchangeSource.AverageCost;

        void Tally(int column, DebitCredit dc)
        {
            if (dc.Debit is { } d) debit[column] += d;
            if (dc.Credit is { } c) credit[column] += c;
        }

        foreach (var a in rowAccounts)
        {
            var com = a.Commodity!;
            Rational curr = a.GetBalanceAsOf(to);
            Rational clos = Balances.PeriodChange(a, from, to, onlyMatching: closing).Get(com);
            Rational adj = Rational.Zero, adjPos = Rational.Zero;
            foreach (var s in a.Splits)
            {
                var d = s.Transaction.PostedDate;
                if (d > to) break;
                if (d < from || !adjusting.Matches(s.Transaction)) continue;
                adj += s.Amount;
                if (s.Amount.IsPositive) adjPos += s.Amount;
            }
            Rational preClosing = curr - clos, preAdjust = preClosing - adj;
            Rational Rc(Rational v) => exchange.Convert(v, com);
            Rational tb = variant == TrialBalanceVariant.Current ? curr : preAdjust;
            var cols = new List<DebitCredit> { DebitCredit.Place(Rc(tb)) };
            if (withGain) { gainTb += Rc(tb) - averageCost.Convert(tb, com); gainAtb += Rc(preClosing) - averageCost.Convert(preClosing, com); }
            if (sheet)
            {
                Rational pos = Rc(adjPos), neg = Rc(adj - adjPos);   // neg <= 0
                DebitCredit Gross(Rational dr, Rational cr) => new(dr.IsZero ? null : dr, cr.IsZero ? null : cr);
                cols.Add(gross.Contains(a) || summary.Contains(a) ? Gross(pos, -neg) : DebitCredit.Place(Rc(adj)));
                DebitCredit atb;
                if (summary.Contains(a))
                {
                    Rational pre = Rc(preAdjust);
                    atb = pre.IsNegative ? Gross(pos, -(neg + pre)) : Gross(pos + pre, -neg);
                }
                else atb = DebitCredit.Place(Rc(preClosing));
                cols.Add(atb);
                bool income = AccountTypeRules.IsIncomeOrExpense(a.Type) || summary.Contains(a);
                cols.Add(income ? atb : DebitCredit.Empty);
                cols.Add(income ? DebitCredit.Empty : atb);
            }
            for (int i = 0; i < n; i++) Tally(i, cols[i]);
            rows.Add(new TrialBalanceRow(a, a.FullName, cols));
        }

        if (withGain && (!gainTb.IsZero || !gainAtb.IsZero))
        {
            // the negated gain keeps the columns in balance: a gain goes to the credit side
            DebitCredit Line(Rational gain) => gain.IsZero ? DebitCredit.Empty : gain.IsPositive ? new(null, gain) : new(-gain, null);
            var cols = new List<DebitCredit> { Line(gainTb) };
            if (sheet) cols.AddRange(new[] { DebitCredit.Empty, Line(gainAtb), DebitCredit.Empty, Line(gainAtb) });
            for (int i = 0; i < n; i++) Tally(i, cols[i]);
            rows.Add(new TrialBalanceRow(null, (sheet ? gainAtb : gainTb).IsNegative ? "Unrealized Losses" : "Unrealized Gains", cols));
        }

        var totals = new TrialBalanceRow(null, "Total", Enumerable.Range(0, n).Select(i => new DebitCredit(debit[i], credit[i])).ToList());
        TrialBalanceRow? net = null, balanced = null;
        if (sheet)
        {
            Rational isDiff = credit[3] - debit[3];       // > 0: net income
            Rational bsDiff = debit[4] - credit[4];
            bool income = isDiff.IsPositive;
            var cols = Enumerable.Repeat(DebitCredit.Empty, 3).ToList();
            cols.Add(income ? new DebitCredit(isDiff, null) : new DebitCredit(null, -isDiff));
            cols.Add(bsDiff.IsNegative ? new DebitCredit(-bsDiff, null) : new DebitCredit(null, bsDiff));
            net = new TrialBalanceRow(null, income ? "Net Income" : "Net Loss", cols);
            var fin = Enumerable.Repeat(DebitCredit.Empty, 3).ToList();
            for (int i = 3; i <= 4; i++) fin.Add(new DebitCredit(debit[i] + (cols[i].Debit ?? Rational.Zero), credit[i] + (cols[i].Credit ?? Rational.Zero)));
            balanced = new TrialBalanceRow(null, "", fin);
        }
        return new TrialBalanceData(variant, from, to, rc, groups, rows, totals, net, balanced);
    }

    private static ReportResult Run(ReportContext ctx)
    {
        var (book, o) = (ctx.Book, ctx.Options);
        var accounts = o.Accounts(book, "accounts") ?? Balances.TreeOrder(book);
        if (accounts.Count == 0) return ctx.Notice(Stmt.NoAccounts);
        DateOnly from = o.Date(book, "from"), to = o.Date(book, "to");
        var variant = o.Choice<TrialBalanceVariant>("variant");
        var ex = Stmt.Exchange(ctx, to);
        var data = Compute(book, accounts, from, to, variant, ex, IncomeStatementReport.ClosingPattern(o), IncomeStatementReport.AdjustingPattern(o),
            o.Accounts(book, "grossAccounts"), o.Accounts(book, "incomeSummaryAccounts"));
        var rc = data.Currency;
        var result = ctx.NewResult();
        result.Subtitle = variant == TrialBalanceVariant.Current ? Stmt.Iso(to) : Stmt.Period(from, to);
        result.Title = Stmt.Title(ctx, result, "").TrimEnd();
        result.Currency = rc;
        result.Data = data;
        var cols = new List<ReportColumn> { new("account", "Account Name") };
        foreach (var g in data.ColumnGroups)
        {
            string prefix = data.ColumnGroups.Count > 1 ? g + " " : "";
            cols.Add(new ReportColumn(g + ":debit", prefix + "Debit", true));
            cols.Add(new ReportColumn(g + ":credit", prefix + "Credit", true));
        }
        var s = result.AddSection("trial-balance", null, cols.ToArray());
        void Add(TrialBalanceRow row, RowKind kind)
        {
            var cells = new List<ReportCell> { ReportCell.Label(row.Label, row.Account?.Id) };
            foreach (var dc in row.Columns) { cells.Add(ReportCell.AmountOrBlank(dc.Debit, rc)); cells.Add(ReportCell.AmountOrBlank(dc.Credit, rc)); }
            s.Rows.Add(new ReportRow { Kind = kind, Cells = cells, AccountId = row.Account?.Id });
        }
        foreach (var row in data.Rows) Add(row, RowKind.Data);
        Add(data.Totals, RowKind.Total);
        if (data.NetIncome is not null) Add(data.NetIncome, RowKind.Data);
        if (data.BalancedTotals is not null) Add(data.BalancedTotals, RowKind.Total);
        if (o.Flag("showRates")) Stmt.AddRates(result, accounts, new[] { ex }, new[] { to });
        return result;
    }
}
