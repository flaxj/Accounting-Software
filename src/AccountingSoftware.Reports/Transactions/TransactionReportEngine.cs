using System.Globalization;
using System.Text.RegularExpressions;
using AccountingSoftware.Core;

namespace AccountingSoftware.Reports;

#pragma warning disable CS1591 // enum members mirror the option labels documented in docs/modules/reports.md
/// <summary>Which date the period filter of the transaction report tests.</summary>
public enum TrepDateSource { Posted, Reconciled, Entered }
/// <summary>Sort and grouping keys of the transaction report.</summary>
public enum TrepSortKey
{
    None, AccountName, AccountCode, Date, ReconciledDate, ReconciledStatus, RegisterOrder, CorrespondingAccountName,
    CorrespondingAccountCode, Amount, Description, Number, TransactionNumber, Memo, Notes,
}
/// <summary>Bucket of a date key when it forms groups.</summary>
public enum DateSubtotal { None, Daily, Weekly, Monthly, Quarterly, Yearly }
/// <summary>Sort direction.</summary>
public enum SortDirection { Ascending, Descending }
/// <summary>How the "filter accounts" restrict the report.</summary>
public enum AccountFilterType { None, Include, Exclude }
/// <summary>Void filter.</summary>
public enum VoidFilter { NonVoidOnly, VoidOnly, Both }
/// <summary>Closing-entry filter.</summary>
public enum ClosingFilter { ExcludeClosing, IncludeBoth, ClosingOnly }
/// <summary>Reconcile-state filter.</summary>
public enum ReconcileFilter { All, Unreconciled, Cleared, Reconciled }
/// <summary>Which account types have their amounts negated in single-column mode and in running balances.</summary>
public enum SignReverse { Global, None, IncomeExpense, CreditAccounts }
/// <summary>One line per transaction, or one line per split.</summary>
public enum DetailLevel { Single, MultiLine }
/// <summary>Amount columns.</summary>
public enum AmountDisplay { None, Single, Double }
/// <summary>Running total columns.</summary>
public enum RunningTotals { None, All, Grand, Sub }
#pragma warning restore CS1591

/// <summary>
/// A calculated (amount) column of the transaction report. <see cref="Calc"/> gets the split and whether the row is
/// the transaction's main row and returns the amount, or null for a blank cell.
/// </summary>
/// <param name="Key">Stable column key.</param>
/// <param name="Heading">Column heading.</param>
/// <param name="Calc">Value function.</param>
/// <param name="Reversible">The sign-reversal rule applies to this column.</param>
/// <param name="Subtotal">The column is accumulated in subtotals and totals.</param>
/// <param name="StartsDualColumn">The debit half of a debit/credit pair.</param>
/// <param name="MergeDualColumn">The credit half: netted with the previous column in subtotals.</param>
public sealed record TransactionReportColumn(string Key, string Heading, Func<Split, bool, Monetary?> Calc,
    bool Reversible = false, bool Subtotal = true, bool StartsDualColumn = false, bool MergeDualColumn = false);

/// <summary>A subtotal or total of the transaction report: one collector per calculated column.</summary>
/// <param name="Label">Group label (the grand total has "Grand Total").</param>
/// <param name="Level">0 = grand total, 1 = primary group, 2 = secondary group.</param>
/// <param name="Columns">Totals per calculated column, per commodity.</param>
public sealed record TransactionReportTotal(string Label, int Level, IReadOnlyList<CommodityCollector> Columns);

/// <summary>Typed output of the transaction report engine.</summary>
public sealed class TransactionReportData
{
    /// <summary>The selected splits in display order (one per row; in multi-line mode the main rows only).</summary>
    public required IReadOnlyList<Split> Splits { get; init; }
    /// <summary>The calculated columns.</summary>
    public required IReadOnlyList<TransactionReportColumn> Columns { get; init; }
    /// <summary>Group subtotals in display order.</summary>
    public required IReadOnlyList<TransactionReportTotal> Subtotals { get; init; }
    /// <summary>The grand total.</summary>
    public required TransactionReportTotal GrandTotal { get; init; }
    /// <summary>First day of the period.</summary>
    public DateOnly From { get; init; }
    /// <summary>Last day of the period.</summary>
    public DateOnly To { get; init; }
    /// <summary>True when the report has the shape of a ledger (running balance with "Balance b/f" headings).</summary>
    public bool LedgerShape { get; init; }

    /// <summary>Grand total of a column in one commodity.</summary>
    public Rational Total(string columnKey, Commodity commodity)
    {
        int i = Columns.ToList().FindIndex(c => c.Key == columnKey);
        return i < 0 ? Rational.Zero : GrandTotal.Columns[i].Get(commodity);
    }
}

/// <summary>The settings of one transaction-report run (typed mirror of the report options).</summary>
public sealed class TransactionReportSettings
{
#pragma warning disable CS1591 // each property mirrors the option of the same name
    public IReadOnlyList<Account> Accounts { get; set; } = Array.Empty<Account>();
    public string AccountNameFilter { get; set; } = "";
    public bool AccountNameFilterRegex { get; set; }
    public bool AccountNameFilterExclude { get; set; }
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
    public TrepDateSource DateSource { get; set; } = TrepDateSource.Posted;
    public ReconcileFilter ReconcileFilter { get; set; } = ReconcileFilter.All;
    public VoidFilter VoidFilter { get; set; } = VoidFilter.NonVoidOnly;
    public ClosingFilter ClosingFilter { get; set; } = ClosingFilter.ExcludeClosing;
    public IReadOnlyList<Account> FilterAccounts { get; set; } = Array.Empty<Account>();
    public AccountFilterType FilterType { get; set; } = AccountFilterType.None;
    public string TransactionFilter { get; set; } = "";
    public bool TransactionFilterRegex { get; set; }
    public bool TransactionFilterCaseInsensitive { get; set; }
    public bool TransactionFilterExclude { get; set; }
    public bool UniqueTransactions { get; set; }
    public TrepSortKey PrimaryKey { get; set; } = TrepSortKey.AccountName;
    public bool PrimarySubtotal { get; set; } = true;
    public DateSubtotal PrimaryDateSubtotal { get; set; } = DateSubtotal.Monthly;
    public SortDirection PrimaryOrder { get; set; } = SortDirection.Ascending;
    public TrepSortKey SecondaryKey { get; set; } = TrepSortKey.RegisterOrder;
    public bool SecondarySubtotal { get; set; }
    public DateSubtotal SecondaryDateSubtotal { get; set; } = DateSubtotal.Monthly;
    public SortDirection SecondaryOrder { get; set; } = SortDirection.Ascending;
    public bool ShowDate { get; set; } = true;
    public bool ShowReconciledDate { get; set; }
    public bool ShowEnteredDate { get; set; }
    public bool ShowNum { get; set; } = true;
    public bool ShowDescription { get; set; } = true;
    public bool ShowMemo { get; set; } = true;
    public bool ShowNotes { get; set; }
    public bool ShowAccountName { get; set; }
    public bool FullAccountName { get; set; } = true;
    public bool ShowAccountCode { get; set; }
    public bool ShowOtherAccountName { get; set; } = true;
    public bool FullOtherAccountName { get; set; }
    public bool ShowOtherAccountCode { get; set; }
    public bool ShowShares { get; set; }
    public bool ShowPrice { get; set; }
    public AmountDisplay Amount { get; set; } = AmountDisplay.Double;
    public bool ShowAccountBalance { get; set; }
    public bool ShowSubtotalTable { get; set; }
    public bool SubtotalsOnly { get; set; }
    public bool ShowGrandTotal { get; set; } = true;
    public RunningTotals RunningTotals { get; set; } = RunningTotals.None;
    public SignReverse SignReverse { get; set; } = SignReverse.Global;
    public DetailLevel Detail { get; set; } = DetailLevel.Single;
    public bool CommonCurrency { get; set; }
    public bool ShowOriginalCurrency { get; set; }
    public Commodity? Currency { get; set; }
    public ExchangeSource PriceSource { get; set; } = ExchangeSource.PriceDbNearest;
    /// <summary>Headings of the debit/credit pair ("Debit"/"Credit"; the reconciliation report uses "Funds In"/"Funds Out").</summary>
    public (string Debit, string Credit) DualHeadings { get; set; } = ("Debit", "Credit");
#pragma warning restore CS1591

    internal static void Define(OptionSetBuilder b)
    {
        b.Date("from", "Start Date", "General", RelativeDate.StartAccountingPeriod);
        b.Date("to", "End Date", "General", RelativeDate.Today);
        b.Choice("detail", "Style", "General", DetailLevel.Single);
        b.Flag("commonCurrency", "Common Currency", "Currency", false);
        b.Flag("showOriginalCurrency", "Show original currency amount", "Currency", false);
        b.Commodity("currency", "Report's currency", "Currency");
        b.Choice("priceSource", "Price Source", "Currency", ExchangeSource.PriceDbNearest);
        b.Accounts("accounts", "Accounts", "Accounts", true);
        b.Text("accountNameFilter", "Account Name Filter", "Filter");
        b.Flag("accountNameFilterRegex", "Use regular expressions for account name filter", "Filter", false);
        b.Flag("accountNameFilterExclude", "Account Name Filter excludes matched strings", "Filter", false);
        b.Accounts("filterAccounts", "Filter By...", "Accounts", true);
        b.Choice("filterType", "Filter Type", "Accounts", AccountFilterType.None);
        b.Text("transactionFilter", "Transaction Filter", "Filter");
        b.Flag("transactionFilterRegex", "Use regular expressions for transaction filter", "Filter", false);
        b.Flag("transactionFilterCaseInsensitive", "Transaction Filter is case insensitive", "Filter", false);
        b.Flag("transactionFilterExclude", "Transaction Filter excludes matched strings", "Filter", false);
        b.Choice("dateSource", "Date Filter", "Filter", TrepDateSource.Posted);
        b.Choice("reconcileFilter", "Reconciled Status", "Filter", ReconcileFilter.All);
        b.Choice("voidFilter", "Void Transactions", "Filter", VoidFilter.NonVoidOnly);
        b.Choice("closingFilter", "Closing transactions", "Filter", ClosingFilter.ExcludeClosing);
        b.Choice("primaryKey", "Primary Key", "Sorting", TrepSortKey.AccountName);
        b.Flag("primarySubtotal", "Primary Subtotal", "Sorting", true);
        b.Choice("primaryDateSubtotal", "Primary Subtotal for Date Key", "Sorting", DateSubtotal.Monthly);
        b.Choice("primaryOrder", "Primary Sort Order", "Sorting", SortDirection.Ascending);
        b.Choice("secondaryKey", "Secondary Key", "Sorting", TrepSortKey.RegisterOrder);
        b.Flag("secondarySubtotal", "Secondary Subtotal", "Sorting", false);
        b.Choice("secondaryDateSubtotal", "Secondary Subtotal for Date Key", "Sorting", DateSubtotal.Monthly);
        b.Choice("secondaryOrder", "Secondary Sort Order", "Sorting", SortDirection.Ascending);
        b.Flag("showDate", "Date", "Display", true);
        b.Flag("showReconciledDate", "Reconciled Date", "Display", false);
        b.Flag("showEnteredDate", "Date Entered", "Display", false);
        b.Flag("showNum", "Num", "Display", true);
        b.Flag("showDescription", "Description", "Display", true);
        b.Flag("showMemo", "Memo", "Display", true);
        b.Flag("showNotes", "Notes", "Display", false);
        b.Flag("showAccountName", "Account Name", "Display", false);
        b.Flag("fullAccountName", "Use Full Account Name", "Display", true);
        b.Flag("showAccountCode", "Account Code", "Display", false);
        b.Flag("showOtherAccountName", "Other Account Name", "Display", true);
        b.Flag("fullOtherAccountName", "Use Full Other Account Name", "Display", false);
        b.Flag("showOtherAccountCode", "Other Account Code", "Display", false);
        b.Flag("showShares", "Shares", "Display", false);
        b.Flag("showPrice", "Price", "Display", false);
        b.Choice("amount", "Amount", "Display", AmountDisplay.Double);
        b.Flag("showAccountBalance", "Account Balance", "Display", false);
        b.Flag("showSubtotalTable", "Subtotal Table", "Display", false);
        b.Flag("subtotalsOnly", "Show subtotals only (hide transactional data)", "Display", false);
        b.Flag("showGrandTotal", "Grand Total", "Display", true);
        b.Choice("runningTotals", "Running Totals", "Display", RunningTotals.None);
        b.Choice("signReverse", "Sign Reverses", "Display", SignReverse.Global);
    }

    internal static TransactionReportSettings FromOptions(ReportContext ctx)
    {
        var (book, o) = (ctx.Book, ctx.Options);
        return new TransactionReportSettings
        {
            Accounts = o.Has("accounts") ? o.Accounts(book, "accounts") ?? new List<Account>() : new List<Account>(),
            AccountNameFilter = o.Text("accountNameFilter"), AccountNameFilterRegex = o.Flag("accountNameFilterRegex"), AccountNameFilterExclude = o.Flag("accountNameFilterExclude"),
            From = o.Date(book, "from"), To = o.Date(book, "to"), DateSource = o.Choice<TrepDateSource>("dateSource"),
            ReconcileFilter = o.Choice<ReconcileFilter>("reconcileFilter"), VoidFilter = o.Choice<VoidFilter>("voidFilter"), ClosingFilter = o.Choice<ClosingFilter>("closingFilter"),
            FilterAccounts = o.Accounts(book, "filterAccounts") ?? new List<Account>(), FilterType = o.Choice<AccountFilterType>("filterType"),
            TransactionFilter = o.Text("transactionFilter"), TransactionFilterRegex = o.Flag("transactionFilterRegex"),
            TransactionFilterCaseInsensitive = o.Flag("transactionFilterCaseInsensitive"), TransactionFilterExclude = o.Flag("transactionFilterExclude"),
            PrimaryKey = o.Choice<TrepSortKey>("primaryKey"), PrimarySubtotal = o.Flag("primarySubtotal"), PrimaryDateSubtotal = o.Choice<DateSubtotal>("primaryDateSubtotal"), PrimaryOrder = o.Choice<SortDirection>("primaryOrder"),
            SecondaryKey = o.Choice<TrepSortKey>("secondaryKey"), SecondarySubtotal = o.Flag("secondarySubtotal"), SecondaryDateSubtotal = o.Choice<DateSubtotal>("secondaryDateSubtotal"), SecondaryOrder = o.Choice<SortDirection>("secondaryOrder"),
            ShowDate = o.Flag("showDate"), ShowReconciledDate = o.Flag("showReconciledDate"), ShowEnteredDate = o.Flag("showEnteredDate"), ShowNum = o.Flag("showNum"),
            ShowDescription = o.Flag("showDescription"), ShowMemo = o.Flag("showMemo"), ShowNotes = o.Flag("showNotes"), ShowAccountName = o.Flag("showAccountName"),
            FullAccountName = o.Flag("fullAccountName"), ShowAccountCode = o.Flag("showAccountCode"), ShowOtherAccountName = o.Flag("showOtherAccountName"),
            FullOtherAccountName = o.Flag("fullOtherAccountName"), ShowOtherAccountCode = o.Flag("showOtherAccountCode"), ShowShares = o.Flag("showShares"), ShowPrice = o.Flag("showPrice"),
            Amount = o.Choice<AmountDisplay>("amount"), ShowAccountBalance = o.Flag("showAccountBalance"), ShowSubtotalTable = o.Flag("showSubtotalTable"),
            SubtotalsOnly = o.Flag("subtotalsOnly"), ShowGrandTotal = o.Flag("showGrandTotal"), RunningTotals = o.Choice<RunningTotals>("runningTotals"),
            SignReverse = o.Choice<SignReverse>("signReverse"), Detail = o.Choice<DetailLevel>("detail"), CommonCurrency = o.Flag("commonCurrency"),
            ShowOriginalCurrency = o.Flag("showOriginalCurrency"), Currency = o.Commodity(book, "currency"), PriceSource = o.Choice<ExchangeSource>("priceSource"),
        };
    }
}

/// <summary>
/// The transaction report engine: selects splits, sorts and groups them, computes amount columns, subtotals,
/// running balances and totals. Base of the Transaction Report, General Ledger, Reconciliation Report and Income
/// &amp; GST Statement.
/// </summary>
public static class TransactionReportEngine
{
    /// <summary>Notice shown when nothing matches.</summary>
    public const string NoMatches = "No matching transactions found";

    /// <summary>The split's amount for reporting: the quantity in the account commodity; a voided split uses its pre-void amount.</summary>
    public static Rational AmountOf(Split s) => s.Transaction.IsVoided && s.VoidFormerAmount is { } former ? former : s.Amount;

    /// <summary>True when the sign-reversal rule negates amounts of the account.</summary>
    public static bool IsReversed(Account account, SignReverse rule) => rule switch
    {
        SignReverse.None => false,
        SignReverse.IncomeExpense => AccountTypeRules.IsReversed(account.Type, SignReversalPolicy.IncomeExpense),
        SignReverse.CreditAccounts => AccountTypeRules.IsReversed(account.Type, SignReversalPolicy.CreditAccounts),
        _ => AccountTypeRules.IsReversed(account.Type, account.Book.SignReversal),
    };

    /// <summary>The accounts the report reads after applying the account-name filter. Throws <see cref="ErrorCode.InvalidArgument"/> for an invalid regular expression.</summary>
    public static List<Account> EffectiveAccounts(TransactionReportSettings q)
    {
        if (q.AccountNameFilter.Length == 0) return q.Accounts.ToList();
        var match = Matcher(q.AccountNameFilter, q.AccountNameFilterRegex, false);
        return q.Accounts.Where(a => match(a.FullName) != q.AccountNameFilterExclude).ToList();
    }

    private static Func<string, bool> Matcher(string pattern, bool regex, bool ignoreCase)
    {
        if (!regex) return text => text.Contains(pattern, ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        Regex r;
        try { r = new Regex(pattern, ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None, TimeSpan.FromSeconds(2)); }
        catch (ArgumentException e) { throw new AccountingException(ErrorCode.InvalidArgument, $"Invalid regular expression '{pattern}': {e.Message}", e); }
        return text => { try { return r.IsMatch(text); } catch (RegexMatchTimeoutException) { return false; } };
    }

    /// <summary>The splits selected by the settings, sorted by primary key, secondary key and register order.</summary>
    public static List<Split> Select(Book book, TransactionReportSettings q, Func<Split, bool>? customFilter = null)
    {
        var accounts = EffectiveAccounts(q);
        var filterSet = new HashSet<Account>(q.FilterAccounts);
        Func<string, bool>? text = q.TransactionFilter.Length == 0 ? null : Matcher(q.TransactionFilter, q.TransactionFilterRegex, q.TransactionFilterCaseInsensitive);
        var result = new List<Split>();
        var seenTxn = new HashSet<Guid>();
        foreach (var a in accounts.Distinct())
            foreach (var s in a.Splits)
            {
                var t = s.Transaction;
                bool stateOk = q.ReconcileFilter switch
                {
                    ReconcileFilter.Unreconciled => s.ReconcileState == ReconcileState.NotReconciled,
                    ReconcileFilter.Cleared => s.ReconcileState == ReconcileState.Cleared,
                    ReconcileFilter.Reconciled => s.ReconcileState == ReconcileState.Reconciled,
                    _ => true,
                };
                if (!stateOk) continue;
                if (q.VoidFilter == VoidFilter.NonVoidOnly && t.IsVoided) continue;
                if (q.VoidFilter == VoidFilter.VoidOnly && !t.IsVoided) continue;
                if (q.ClosingFilter == ClosingFilter.ExcludeClosing && t.IsClosing) continue;
                if (q.ClosingFilter == ClosingFilter.ClosingOnly && !t.IsClosing) continue;
                bool InRange(DateOnly d) => d >= q.From && d <= q.To;
                switch (q.DateSource)
                {
                    case TrepDateSource.Posted: if (!InRange(t.PostedDate)) continue; break;
                    case TrepDateSource.Reconciled:
                        // reconciled splits must be reconciled in range; every non-reconciled split is kept
                        if (s.ReconcileState == ReconcileState.Reconciled && !(s.ReconciledDate is { } rd && InRange(rd))) continue;
                        break;
                    default: if (!InRange(book.Clock.ToLocalDate(t.EnteredAt))) continue; break;
                }
                if (q.FilterType != AccountFilterType.None)
                {
                    bool touches = t.Splits.Any(o => !ReferenceEquals(o, s) && o.Account is { } oa && filterSet.Contains(oa));
                    if (touches != (q.FilterType == AccountFilterType.Include)) continue;
                }
                if (text is not null)
                {
                    bool hit = text(t.Description) || text(t.Notes ?? "") || text(s.Memo);
                    if (hit == q.TransactionFilterExclude) continue;
                }
                if (customFilter is not null && !customFilter(s)) continue;
                result.Add(s);
            }
        var primary = Comparer(book, q.PrimaryKey, q.PrimaryOrder);
        var secondary = Comparer(book, q.SecondaryKey, q.SecondaryOrder);
        result.Sort((x, y) =>
        {
            int c = primary(x, y);
            if (c == 0) c = secondary(x, y);
            return c != 0 ? c : Ordering.CompareSplits(x, y);
        });
        if (q.UniqueTransactions) result = result.Where(s => seenTxn.Add(s.Transaction.Id)).ToList();
        return result;
    }

    private static string OtherName(Split s, bool full)
    {
        var others = s.Transaction.Splits.Where(o => !ReferenceEquals(o, s)).ToList();
        return others.Count switch
        {
            0 => "",
            1 => others[0].Account is { } a ? (full ? a.FullName : a.Name) : "",
            _ => "-- Split Transaction --",
        };
    }

    private static string OtherCode(Split s)
    {
        var others = s.Transaction.Splits.Where(o => !ReferenceEquals(o, s)).ToList();
        return others.Count == 1 ? others[0].Account?.Code ?? "" : "";
    }

    private static int StateRank(ReconcileState st) => st switch
    {
        // ascending order: reconciled first, then cleared, then unreconciled (frozen and voided ahead of them)
        ReconcileState.Frozen => 2, ReconcileState.Reconciled => 3, ReconcileState.Cleared => 4, ReconcileState.NotReconciled => 5, _ => 1,
    };

    private static string NumOf(Book book, Split s) => book.UseSplitActionForNum ? s.Action : s.Transaction.Num;

    private static Comparison<Split> Comparer(Book book, TrepSortKey key, SortDirection dir)
    {
        static int Str(string? a, string? b) => string.Compare(a ?? "", b ?? "", StringComparison.CurrentCulture);
        Comparison<Split> c = key switch
        {
            TrepSortKey.AccountName => (x, y) => Str(x.Account?.FullName, y.Account?.FullName),
            TrepSortKey.AccountCode => (x, y) => string.CompareOrdinal(x.Account?.Code ?? "", y.Account?.Code ?? "") is var r && r != 0 ? r : Str(x.Account?.FullName, y.Account?.FullName),
            TrepSortKey.Date => (x, y) => x.Transaction.PostedDate.CompareTo(y.Transaction.PostedDate),
            TrepSortKey.ReconciledDate => (x, y) => Nullable.Compare(x.ReconciledDate, y.ReconciledDate),
            TrepSortKey.ReconciledStatus => (x, y) => StateRank(x.ReconcileState).CompareTo(StateRank(y.ReconcileState)),
            TrepSortKey.RegisterOrder => Ordering.CompareSplits,
            TrepSortKey.CorrespondingAccountName => (x, y) => Str(OtherName(x, true), OtherName(y, true)),
            TrepSortKey.CorrespondingAccountCode => (x, y) => string.CompareOrdinal(OtherCode(x), OtherCode(y)),
            TrepSortKey.Amount => (x, y) => AmountOf(x).CompareTo(AmountOf(y)),
            TrepSortKey.Description => (x, y) => Str(x.Transaction.Description, y.Transaction.Description),
            TrepSortKey.Number => (x, y) => Ordering.CompareNum(NumOf(book, x), NumOf(book, y)),
            TrepSortKey.TransactionNumber => (x, y) => Ordering.CompareNum(x.Transaction.Num, y.Transaction.Num),
            TrepSortKey.Memo => (x, y) => Str(x.Memo, y.Memo),
            TrepSortKey.Notes => (x, y) => Str(x.Transaction.Notes, y.Transaction.Notes),
            _ => (_, _) => 0,
        };
        return dir == SortDirection.Descending ? (x, y) => c(y, x) : c;
    }

    /// <summary>True when the key (with its date bucket) can form groups with a heading and a subtotal.</summary>
    public static bool CanGroup(TrepSortKey key, DateSubtotal bucket) => key switch
    {
        TrepSortKey.None or TrepSortKey.Amount or TrepSortKey.RegisterOrder => false,
        TrepSortKey.Date or TrepSortKey.ReconciledDate => bucket != DateSubtotal.None,
        _ => true,
    };

    private static string Bucket(DateOnly? date, DateSubtotal bucket)
    {
        if (date is not { } d) return "(none)";
        return bucket switch
        {
            DateSubtotal.Daily => Stmt.Iso(d),
            DateSubtotal.Weekly => "Week of " + Stmt.Iso(d.AddDays(-(((int)d.DayOfWeek + 6) % 7))),
            DateSubtotal.Monthly => d.ToString("MMMM yyyy", CultureInfo.InvariantCulture),
            DateSubtotal.Quarterly => $"{d.Year} Q{(d.Month - 1) / 3 + 1}",
            DateSubtotal.Yearly => d.Year.ToString(CultureInfo.InvariantCulture),
            _ => Stmt.Iso(d),
        };
    }

    private static string GroupLabel(Book book, Split s, TrepSortKey key, DateSubtotal bucket, TransactionReportSettings q)
    {
        string AccountLabel(Account? a) => a is null ? "" : (q.ShowAccountCode && a.Code.Length > 0 ? a.Code + " " : "") + (q.FullAccountName ? a.FullName : a.Name);
        return key switch
        {
            TrepSortKey.AccountName or TrepSortKey.AccountCode => AccountLabel(s.Account),
            TrepSortKey.Date => Bucket(s.Transaction.PostedDate, bucket),
            TrepSortKey.ReconciledDate => Bucket(s.ReconciledDate, bucket),
            TrepSortKey.ReconciledStatus => s.ReconcileState switch
            {
                ReconcileState.NotReconciled => "Unreconciled", ReconcileState.Cleared => "Cleared", ReconcileState.Reconciled => "Reconciled",
                ReconcileState.Frozen => "Frozen", _ => "Voided",
            },
            TrepSortKey.CorrespondingAccountName => OtherName(s, true),
            TrepSortKey.CorrespondingAccountCode => OtherCode(s),
            TrepSortKey.Description => s.Transaction.Description,
            TrepSortKey.Number => NumOf(book, s),
            TrepSortKey.TransactionNumber => s.Transaction.Num,
            TrepSortKey.Memo => s.Memo,
            TrepSortKey.Notes => s.Transaction.Notes ?? "",
            _ => "",
        };
    }

    /// <summary>True when the settings describe a ledger: the balance column becomes "Running Balance" with "Balance b/f" headings.</summary>
    public static bool IsLedgerShape(TransactionReportSettings q) =>
        q.Detail == DetailLevel.Single && q.DateSource == TrepDateSource.Posted && q.TransactionFilter.Length == 0
        && q.ReconcileFilter == ReconcileFilter.All && q.VoidFilter == VoidFilter.NonVoidOnly
        && q.PrimaryKey is TrepSortKey.AccountName or TrepSortKey.AccountCode && q.PrimarySubtotal
        && q.SecondaryKey is TrepSortKey.RegisterOrder or TrepSortKey.Date && q.SecondaryOrder == SortDirection.Ascending;

    /// <summary>The standard amount columns for the settings (none, single, or the debit/credit pair; optionally original-currency columns).</summary>
    public static List<TransactionReportColumn> StandardColumns(Book book, TransactionReportSettings q)
    {
        var cols = new List<TransactionReportColumn>();
        if (q.Amount == AmountDisplay.None) return cols;
        ExchangeRates? ex = q.CommonCurrency ? new ExchangeRates(book, q.PriceSource, q.Currency ?? book.DefaultCurrency, q.To) : null;
        Monetary Native(Split s) => new(s.Account!.Commodity!, AmountOf(s));
        Monetary Shown(Split s) => ex is null ? Native(s) : ex.Convert(Native(s), ex.ReportCurrency, s.Transaction.PostedDate);
        if (q.Amount == AmountDisplay.Single)
        {
            cols.Add(new("amount", "Amount", (s, _) => Shown(s), Reversible: true));
            if (ex is not null && q.ShowOriginalCurrency) cols.Add(new("amount-original", "Amount (original)", (s, _) => Native(s), Reversible: true));
            return cols;
        }
        Monetary? Debit(Monetary m) => m.Amount.IsPositive ? m : null;
        Monetary? Credit(Monetary m) => m.Amount.IsPositive ? null : m.Negate();
        cols.Add(new("debit", q.DualHeadings.Debit, (s, _) => Debit(Shown(s)), StartsDualColumn: true));
        cols.Add(new("credit", q.DualHeadings.Credit, (s, _) => Credit(Shown(s)), MergeDualColumn: true));
        if (ex is not null && q.ShowOriginalCurrency)
        {
            cols.Add(new("debit-original", q.DualHeadings.Debit + " (original)", (s, _) => Debit(Native(s)), StartsDualColumn: true));
            cols.Add(new("credit-original", q.DualHeadings.Credit + " (original)", (s, _) => Credit(Native(s)), MergeDualColumn: true));
        }
        return cols;
    }

    /// <summary>
    /// Runs the engine and fills <paramref name="result"/> with the detail table (and the subtotal table when asked).
    /// Returns the typed data, which is also stored in <see cref="ReportResult.Data"/>.
    /// </summary>
    /// <param name="book">The book.</param>
    /// <param name="q">Settings.</param>
    /// <param name="result">The result to fill.</param>
    /// <param name="customColumns">Replaces the standard amount columns.</param>
    /// <param name="customFilter">Additional split filter.</param>
    public static TransactionReportData Run(Book book, TransactionReportSettings q, ReportResult result,
        IReadOnlyList<TransactionReportColumn>? customColumns = null, Func<Split, bool>? customFilter = null)
    {
        var splits = Select(book, q, customFilter);
        var calc = customColumns?.ToList() ?? StandardColumns(book, q);
        bool ledger = IsLedgerShape(q) && q.ShowAccountBalance;
        bool groupPrimary = q.PrimarySubtotal && CanGroup(q.PrimaryKey, q.PrimaryDateSubtotal);
        bool groupSecondary = q.SecondarySubtotal && CanGroup(q.SecondaryKey, q.SecondaryDateSubtotal);

        // ---- column layout
        var left = new List<(ReportColumn Column, Func<Split, bool, ReportCell> Cell)>();
        void Left(bool on, string key, string heading, Func<Split, bool, ReportCell> cell, bool numeric = false) { if (on) left.Add((new ReportColumn(key, heading, numeric), cell)); }
        Left(q.ShowDate, "date", "Date", (s, main) => main ? ReportCell.Day(s.Transaction.PostedDate) : ReportCell.Blank);
        Left(q.ShowReconciledDate, "reconciled-date", "Reconciled Date", (s, _) => ReportCell.Day(s.ReconciledDate));
        Left(q.ShowEnteredDate, "entered-date", "Date Entered", (s, main) => main ? ReportCell.Day(book.Clock.ToLocalDate(s.Transaction.EnteredAt)) : ReportCell.Blank);
        Left(q.ShowNum, "num", "Num", (s, main) => ReportCell.Label(main ? NumOf(book, s) : s.Action));
        Left(q.ShowDescription, "description", "Description", (s, main) => main ? ReportCell.Label(s.Transaction.Description, s.Transaction.Id) : ReportCell.Blank);
        Left(q.ShowMemo || q.ShowNotes, "memo", q.ShowMemo ? "Memo" : "Notes", (s, _) =>
            ReportCell.Label(q.ShowMemo && s.Memo.Length > 0 ? s.Memo : q.ShowNotes ? s.Transaction.Notes ?? "" : q.ShowMemo ? s.Memo : ""));
        Left(q.ShowAccountName || q.ShowAccountCode, "account", "Account", (s, _) => s.Account is { } a
            ? ReportCell.Label((q.ShowAccountCode && a.Code.Length > 0 ? a.Code + " " : "") + (q.ShowAccountName ? (q.FullAccountName ? a.FullName : a.Name) : ""), a.Id) : ReportCell.Blank);
        Left((q.ShowOtherAccountName || q.ShowOtherAccountCode) && q.Detail == DetailLevel.Single, "other-account", "Transfer from/to", (s, _) =>
            ReportCell.Label(((q.ShowOtherAccountCode ? OtherCode(s) + " " : "") + (q.ShowOtherAccountName ? OtherName(s, q.FullOtherAccountName) : "")).Trim()));
        Left(q.ShowShares, "shares", "Shares", (s, _) => ReportCell.Number(AmountOf(s)), true);
        Left(q.ShowPrice, "price", "Price", (s, _) => ReportCell.Number(s.SharePrice.Reduce()), true);

        var columns = left.Select(l => l.Column).ToList();
        columns.AddRange(calc.Select(c => new ReportColumn(c.Key, c.Heading, true)));
        if (q.ShowAccountBalance) columns.Add(new ReportColumn("balance", ledger ? "Running Balance" : "Account Balance", true));
        bool runSub = q.RunningTotals is RunningTotals.All or RunningTotals.Sub, runGrand = q.RunningTotals is RunningTotals.All or RunningTotals.Grand;
        if (runSub && groupSecondary) columns.Add(new ReportColumn("running-secondary", "Running Secondary Subtotal", true));
        if (runSub && groupPrimary) columns.Add(new ReportColumn("running-primary", "Running Primary Subtotal", true));
        if (runGrand) columns.Add(new ReportColumn("running-grand", "Running Grand Total", true));
        int labelSpan = Math.Max(1, left.Count);
        if (left.Count == 0) columns.Insert(0, new ReportColumn("label", ""));

        var section = new ReportSection { Id = "transactions", Columns = columns };
        CommodityCollector[] NewTotals() => calc.Select(_ => new CommodityCollector()).ToArray();
        var grand = NewTotals(); var prim = NewTotals(); var sec = NewTotals();
        var runGrandC = new CommodityCollector(); var runPrimC = new CommodityCollector(); var runSecC = new CommodityCollector();
        var subtotals = new List<TransactionReportTotal>();
        var grid = new Dictionary<(string, string), CommodityCollector>();
        var gridRows = new List<string>(); var gridCols = new List<string>();

        void TotalRows(string label, CommodityCollector[] totals, RowKind kind, int indent)
        {
            var commodities = totals.SelectMany(t => t.Commodities).Distinct().OrderBy(c => c.Namespace, StringComparer.Ordinal).ThenBy(c => c.Mnemonic, StringComparer.Ordinal).ToList();
            if (commodities.Count == 0) commodities.Add(q.Currency ?? book.DefaultCurrency);
            foreach (var com in commodities)
            {
                var cells = new List<ReportCell> { ReportCell.Label(label, null, labelSpan) };
                for (int i = 0; i < calc.Count; i++)
                {
                    if (!calc[i].Subtotal) { cells.Add(ReportCell.Blank); continue; }
                    if (calc[i].StartsDualColumn && i + 1 < calc.Count && calc[i + 1].MergeDualColumn)
                    {
                        var net = totals[i].Get(com) - totals[i + 1].Get(com);
                        cells.Add(net.IsNegative ? ReportCell.Blank : ReportCell.Amount(net, com));
                        cells.Add(net.IsNegative ? ReportCell.Amount(-net, com) : ReportCell.Blank);
                        i++;
                        continue;
                    }
                    cells.Add(ReportCell.Amount(totals[i].Get(com), com));
                }
                section.Rows.Add(new ReportRow { Kind = kind, Indent = indent, Cells = cells });
            }
        }

        string? primLabel = null, secLabel = null;
        void CloseSecondary()
        {
            if (!groupSecondary || secLabel is null) return;
            subtotals.Add(new TransactionReportTotal(secLabel, 2, sec));
            TotalRows("Total For " + secLabel, sec, RowKind.Subtotal, 1);
            sec = NewTotals(); runSecC = new CommodityCollector(); secLabel = null;
        }
        void ClosePrimary()
        {
            CloseSecondary();
            if (!groupPrimary || primLabel is null) return;
            subtotals.Add(new TransactionReportTotal(primLabel, 1, prim));
            TotalRows("Total For " + primLabel, prim, RowKind.Subtotal, 0);
            prim = NewTotals(); runPrimC = new CommodityCollector(); primLabel = null;
        }

        foreach (var s in splits)
        {
            string pl = groupPrimary ? GroupLabel(book, s, q.PrimaryKey, q.PrimaryDateSubtotal, q) : "";
            string sl = groupSecondary ? GroupLabel(book, s, q.SecondaryKey, q.SecondaryDateSubtotal, q) : "";
            if (groupPrimary && pl != primLabel)
            {
                ClosePrimary();
                primLabel = pl;
                if (!gridRows.Contains(pl)) gridRows.Add(pl);
                var head = new List<ReportCell> { ReportCell.Label(ledger ? pl + ": Balance b/f" : pl, s.Account is { } ha && q.PrimaryKey is TrepSortKey.AccountName or TrepSortKey.AccountCode ? ha.Id : null, labelSpan) };
                if (ledger && s.Account is { } la)
                {
                    for (int i = 0; i < calc.Count; i++) head.Add(ReportCell.Blank);
                    var bf = la.GetBalanceAsOf(q.From.AddDays(-1));
                    head.Add(ReportCell.Amount(IsReversed(la, q.SignReverse) ? -bf : bf, la.Commodity!));
                }
                section.Rows.Add(new ReportRow { Kind = RowKind.Header, Cells = head, AccountId = q.PrimaryKey is TrepSortKey.AccountName or TrepSortKey.AccountCode ? s.Account?.Id : null });
            }
            if (groupSecondary && sl != secLabel)
            {
                CloseSecondary();
                secLabel = sl;
                section.Rows.Add(new ReportRow { Kind = RowKind.Header, Indent = 1, Cells = { ReportCell.Label(sl, null, labelSpan) } });
            }
            if (groupSecondary && !gridCols.Contains(sl)) gridCols.Add(sl);

            // main row
            var cells = left.Select(l => l.Cell(s, true)).ToList();
            if (left.Count == 0) cells.Add(ReportCell.Blank);
            bool reversed = s.Account is { } acct && IsReversed(acct, q.SignReverse);
            Monetary? net = null;
            for (int i = 0; i < calc.Count; i++)
            {
                var m = calc[i].Calc(s, true);
                if (m is { } v && calc[i].Reversible && reversed) m = v.Negate();
                cells.Add(m is { } mv ? ReportCell.Amount(mv) : ReportCell.Blank);
                if (m is not { } val) continue;
                if (calc[i].Subtotal) { grand[i].Add(val); prim[i].Add(val); sec[i].Add(val); }
                if (net is null || net.Value.Commodity.Equiv(val.Commodity))
                    net = new Monetary(val.Commodity, (net?.Amount ?? Rational.Zero) + (calc[i].MergeDualColumn ? -val.Amount : val.Amount));
            }
            if (q.ShowAccountBalance)
                cells.Add(s.Account is { } ba ? ReportCell.Amount(IsReversed(ba, q.SignReverse) ? -s.RunningBalance : s.RunningBalance, ba.Commodity!) : ReportCell.Blank);
            if (net is { } n)
            {
                runGrandC.Add(n); runPrimC.Add(n); runSecC.Add(n);
                var key = (pl, sl);
                if (!grid.TryGetValue(key, out var g)) grid[key] = g = new CommodityCollector();
                g.Add(n);
            }
            var com = net?.Commodity ?? s.Account?.Commodity ?? book.DefaultCurrency;
            if (runSub && groupSecondary) cells.Add(ReportCell.Amount(runSecC.Get(com), com));
            if (runSub && groupPrimary) cells.Add(ReportCell.Amount(runPrimC.Get(com), com));
            if (runGrand) cells.Add(ReportCell.Amount(runGrandC.Get(com), com));
            if (!q.SubtotalsOnly)
            {
                section.Rows.Add(new ReportRow { Kind = RowKind.Data, Indent = 0, Cells = cells, TransactionId = s.Transaction.Id, SplitId = s.Id, AccountId = s.Account?.Id });
                if (q.Detail == DetailLevel.MultiLine)
                    foreach (var other in s.Transaction.Splits.Where(o => !ReferenceEquals(o, s) && o.Account is not null))
                    {
                        var oc = left.Select(l => l.Cell(other, false)).ToList();
                        if (left.Count == 0) oc.Add(ReportCell.Blank);
                        bool orev = IsReversed(other.Account!, q.SignReverse);
                        foreach (var c in calc)
                        {
                            var m = customColumns is null ? c.Calc(other, false) : null;
                            if (m is { } v && c.Reversible && orev) m = v.Negate();
                            oc.Add(m is { } mv ? ReportCell.Amount(mv) : ReportCell.Blank);
                        }
                        section.Rows.Add(new ReportRow { Kind = RowKind.Data, Indent = 1, Cells = oc, TransactionId = s.Transaction.Id, SplitId = other.Id, AccountId = other.Account!.Id });
                    }
            }
        }
        var grandCopy = grand.Select(c => c.Clone()).ToArray();
        ClosePrimary();
        if (q.ShowGrandTotal && calc.Count > 0 && splits.Count > 0) TotalRows("Grand Total", grandCopy, RowKind.Total, 0);

        if (splits.Count == 0) result.Notices.Add(NoMatches);
        else
        {
            if (q.ShowSubtotalTable && groupPrimary) result.Sections.Add(SubtotalTable(grid, gridRows, groupSecondary ? gridCols : new List<string> { "" }));
            result.Sections.Add(section);
        }
        var data = new TransactionReportData
        {
            Splits = splits, Columns = calc, Subtotals = subtotals, GrandTotal = new TransactionReportTotal("Grand Total", 0, grandCopy),
            From = q.From, To = q.To, LedgerShape = ledger,
        };
        result.Data = data;
        return data;
    }

    private static ReportSection SubtotalTable(Dictionary<(string, string), CommodityCollector> grid, List<string> rows, List<string> cols)
    {
        var columns = new List<ReportColumn> { new("group", "") };
        bool single = cols.Count == 1 && cols[0].Length == 0;
        if (!single) columns.AddRange(cols.Select(c => new ReportColumn("col:" + c, c, true)));
        columns.Add(new ReportColumn("total", "Total", true));
        var s = new ReportSection { Id = "subtotal-table", Title = "Subtotal Table", Columns = columns };
        static ReportCell Cell(CommodityCollector c)
        {
            var list = c.ToMonetaries().Where(m => !m.Amount.IsZero).ToList();
            return list.Count switch
            {
                0 => ReportCell.Blank,
                1 => ReportCell.Amount(list[0]),
                _ => ReportCell.Label(string.Join("; ", list.Select(m => m.ToString()))),
            };
        }
        var colTotals = cols.ToDictionary(c => c, _ => new CommodityCollector());
        var all = new CommodityCollector();
        foreach (var r in rows)
        {
            var cells = new List<ReportCell> { ReportCell.Label(r) };
            var rowTotal = new CommodityCollector();
            foreach (var c in cols)
            {
                var v = grid.TryGetValue((r, c), out var g) ? g : new CommodityCollector();
                if (!single) cells.Add(Cell(v));
                rowTotal.Merge(v); colTotals[c].Merge(v); all.Merge(v);
            }
            cells.Add(Cell(rowTotal));
            s.Rows.Add(new ReportRow { Cells = cells });
        }
        var total = new List<ReportCell> { ReportCell.Label("Total") };
        if (!single) total.AddRange(cols.Select(c => Cell(colTotals[c])));
        total.Add(Cell(all));
        s.Rows.Add(new ReportRow { Kind = RowKind.Total, Cells = total });
        return s;
    }

    /// <summary>
    /// The totals export of the transaction report: rows "from", "to", then one row per column total. Not available
    /// when debit/credit dual columns are active (throws <see cref="ErrorCode.InvalidState"/>).
    /// </summary>
    public static string TotalsCsv(TransactionReportData data)
    {
        if (data.Columns.Any(c => c.StartsDualColumn || c.MergeDualColumn))
            throw new AccountingException(ErrorCode.InvalidState, "The totals CSV export is not available with debit/credit columns.");
        var sb = new System.Text.StringBuilder();
        sb.Append("from,").Append(Stmt.Iso(data.From)).Append("\r\n").Append("to,").Append(Stmt.Iso(data.To)).Append("\r\n");
        for (int i = 0; i < data.Columns.Count; i++)
        {
            if (!data.Columns[i].Subtotal) continue;
            foreach (var m in data.GrandTotal.Columns[i].ToMonetaries())
                sb.Append(CsvReportRenderer.Quote(data.Columns[i].Heading)).Append(',').Append(m.Amount.ToDecimalString(Monetary.DecimalPlaces(m.Commodity)))
                  .Append(',').Append(m.Commodity.Mnemonic).Append("\r\n");
        }
        return sb.ToString();
    }
}
