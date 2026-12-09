using System.Globalization;
using AccountingSoftware.Core;

namespace AccountingSoftware.Reconciliation;

/// <summary>Which interest helper an account type offers when a reconciliation starts.</summary>
public enum InterestEntryKind
{
    /// <summary>No interest step for this account type.</summary>
    None,
    /// <summary>"Enter Interest Payment": income account -> reconciled account (Bank, Asset, Mutual, Receivable).</summary>
    Payment,
    /// <summary>"Enter Interest Charge": reconciled account -> expense account (Credit, Liability, Payable).</summary>
    Charge,
}

/// <summary>Suggested values for the "start reconciliation" dialog.</summary>
/// <param name="StatementDate">Suggested statement date.</param>
/// <param name="EndingBalance">Suggested ending balance, raw sign.</param>
/// <param name="EndingBalanceDisplay">The same balance in display sign (flipped for reverse-balance accounts).</param>
/// <param name="IncludeChildren">Stored include-sub-accounts flag (false when it cannot be honoured).</param>
/// <param name="CanIncludeChildren">False when a sub-account uses a different commodity.</param>
/// <param name="FromPostponed">The values come from a postponed session.</param>
/// <param name="InterestKind">Interest helper offered for this account type.</param>
/// <param name="AutoInterest">The account asks for the interest entry to be opened automatically.</param>
public sealed record ReconcileDefaults(DateOnly StatementDate, Rational EndingBalance, Rational EndingBalanceDisplay,
    bool IncludeChildren, bool CanIncludeChildren, bool FromPostponed, InterestEntryKind InterestKind, bool AutoInterest);

/// <summary>Totals of a reconcile session. Raw sign unless noted.</summary>
/// <param name="Starting">Reconciled balance of the account (with sub-accounts when included).</param>
/// <param name="Ending">Statement ending balance.</param>
/// <param name="Debits">Sum of the marked "funds in" rows (absolute).</param>
/// <param name="Credits">Sum of the marked "funds out" rows (absolute).</param>
/// <param name="Reconciled">Starting + debits - credits.</param>
/// <param name="Difference">Ending - reconciled; the session can be finished when this is zero.</param>
/// <param name="Reversed">True when the account displays balances sign-flipped.</param>
public sealed record ReconcileTotals(Rational Starting, Rational Ending, Rational Debits, Rational Credits,
    Rational Reconciled, Rational Difference, bool Reversed)
{
    /// <summary>Starting balance in display sign.</summary>
    public Rational StartingDisplay => Reversed ? Starting.Negate() : Starting;
    /// <summary>Ending balance in display sign.</summary>
    public Rational EndingDisplay => Reversed ? Ending.Negate() : Ending;
    /// <summary>Reconciled balance in display sign.</summary>
    public Rational ReconciledDisplay => Reversed ? Reconciled.Negate() : Reconciled;
    /// <summary>Difference in display sign.</summary>
    public Rational DifferenceDisplay => Reversed ? Difference.Negate() : Difference;
    /// <summary>True when the difference is zero.</summary>
    public bool IsBalanced => Difference.IsZero;
}

/// <summary>One candidate split in a reconcile session.</summary>
public sealed class ReconcileRow
{
    internal ReconcileRow(Split split) => Split = split;
    /// <summary>The split.</summary>
    public Split Split { get; }
    /// <summary>Whether the row is ticked.</summary>
    public bool Marked { get; internal set; }
    /// <summary>Posted date.</summary>
    public DateOnly Date => Split.Transaction.PostedDate;
    /// <summary>Number column (split action when the book uses the split action for Num).</summary>
    public string Num => Split.Transaction.Book.UseSplitActionForNum ? Split.Action : Split.Transaction.Num;
    /// <summary>Transaction description.</summary>
    public string Description => Split.Transaction.Description;
    /// <summary>Absolute amount.</summary>
    public Rational Amount => Split.Amount.Abs();
    /// <summary>True for the "funds in" list (amount &gt;= 0).</summary>
    public bool IsDebit => !Split.Amount.IsNegative;
    /// <summary>True when the row is dated after the statement date.</summary>
    public bool AfterStatementDate { get; internal set; }
}

/// <summary>Follow-up suggested after finishing a credit-card reconciliation with money owed.</summary>
/// <param name="CreditCard">The reconciled card account (transfer target).</param>
/// <param name="Amount">Amount to pay (positive).</param>
/// <param name="FromAccount">The account the last payment came from; null when none was found.</param>
public sealed record CreditCardPaymentSuggestion(Account CreditCard, Rational Amount, Account? FromAccount);

/// <summary>Outcome of <see cref="ReconciliationService.Finish"/>.</summary>
/// <param name="History">The history entry written.</param>
/// <param name="ReconciledCount">Number of splits set to reconciled.</param>
/// <param name="PaymentSuggestion">Credit-card payment to offer, if any.</param>
public sealed record ReconcileFinishResult(ReconcileHistoryEntry History, int ReconciledCount, CreditCardPaymentSuggestion? PaymentSuggestion);

/// <summary>
/// An in-memory reconcile session: the statement, the candidate rows and their marks. Nothing is written to the
/// book until <see cref="ReconciliationService.Finish"/> or <see cref="ReconciliationService.Postpone"/>;
/// dropping the session is "Cancel".
/// </summary>
public sealed class ReconcileSession
{
    private readonly List<ReconcileRow> _rows = new();
    private readonly HashSet<Guid> _initiallyMarked = new();

    internal ReconcileSession(Account account, DateOnly statementDate, Rational ending, bool includeChildren, ReconcilePreferences preferences)
    {
        Account = account; StatementDate = statementDate; EndingBalance = ending; IncludeChildren = includeChildren; Preferences = preferences;
    }

    /// <summary>The reconciled account.</summary>
    public Account Account { get; }
    /// <summary>Statement date (inclusive, end of day).</summary>
    public DateOnly StatementDate { get; internal set; }
    /// <summary>Statement ending balance, raw sign.</summary>
    public Rational EndingBalance { get; internal set; }
    /// <summary>Whether sub-accounts take part.</summary>
    public bool IncludeChildren { get; internal set; }
    /// <summary>The preferences the session was started with.</summary>
    public ReconcilePreferences Preferences { get; }
    /// <summary>The account's statement interval (months) as stored before this session was started.</summary>
    internal int PriorIntervalMonths { get; init; } = 1;
    /// <summary>The account's statement interval (days) as stored before this session was started.</summary>
    internal int PriorIntervalDays { get; init; }
    /// <summary>
    /// Rows that were marked when a session for the same statement date was postponed. A resumed session marks them
    /// again even when they are dated after the statement date (other cleared rows after that date start unmarked).
    /// </summary>
    internal IReadOnlySet<Guid> PostponedMarks { get; init; } = new HashSet<Guid>();
    /// <summary>True once the session has been finished or postponed.</summary>
    public bool IsClosed { get; internal set; }
    /// <summary>All candidate rows (not cleared or cleared), in register order.</summary>
    public IReadOnlyList<ReconcileRow> Rows => _rows;
    /// <summary>"Funds in": rows with amount &gt;= 0.</summary>
    public IReadOnlyList<ReconcileRow> Debits => _rows.Where(r => r.IsDebit).ToList();
    /// <summary>"Funds out": rows with amount &lt; 0.</summary>
    public IReadOnlyList<ReconcileRow> Credits => _rows.Where(r => !r.IsDebit).ToList();
    /// <summary>True when the marks differ from the initial ones (Cancel should then ask for confirmation).</summary>
    public bool HasChanges => !_rows.Where(r => r.Marked).Select(r => r.Split.Id).ToHashSet().SetEquals(_initiallyMarked);
    /// <summary>The accounts taking part.</summary>
    public IEnumerable<Account> Accounts => IncludeChildren ? Account.SelfAndDescendants() : new[] { Account };

    /// <summary>Finds a row by split id.</summary>
    public ReconcileRow? FindRow(Guid splitId) => _rows.FirstOrDefault(r => r.Split.Id == splitId);

    /// <summary>
    /// Re-reads the candidate list from the book, keeping the marks of rows that are still candidates. Call after
    /// transactions were added, edited or deleted while the session is open (the service does it before it computes
    /// totals or writes anything).
    /// </summary>
    public void Refresh() => Load(initial: false);

    internal void Load(bool initial)
    {
        var marked = _rows.Where(r => r.Marked).Select(r => r.Split.Id).ToHashSet();
        _rows.Clear();
        var candidates = Accounts.SelectMany(a => a.Splits)
            .Where(s => s.ReconcileState is ReconcileState.NotReconciled or ReconcileState.Cleared)
            .ToList();
        candidates.Sort(Ordering.CompareSplits);
        foreach (var s in candidates)
        {
            var row = new ReconcileRow(s) { AfterStatementDate = s.Transaction.PostedDate > StatementDate };
            row.Marked = initial
                ? Preferences.CheckCleared && s.ReconcileState == ReconcileState.Cleared && (!row.AfterStatementDate || PostponedMarks.Contains(s.Id))
                : marked.Contains(s.Id);
            _rows.Add(row);
        }
        if (initial)
        {
            _initiallyMarked.Clear();
            foreach (var r in _rows.Where(r => r.Marked)) _initiallyMarked.Add(r.Split.Id);
        }
    }

    internal void RequireOpen()
    {
        if (IsClosed) throw new AccountingException(ErrorCode.InvalidState, "The reconcile session has already been finished or postponed.");
    }
}

/// <summary>
/// The account reconciliation workflow: defaults for the start dialog, the session with its marks and totals,
/// interest/charge and balancing helper transactions, auto-clear, finish, postpone, undo and history.
/// The acting user is taken from <see cref="Book.CurrentUser"/>; run calls through <c>book.Execute</c> on a shared book.
/// </summary>
public sealed class ReconciliationService
{
    private readonly Book _book;

    /// <summary>Creates the service for a book.</summary>
    public ReconciliationService(Book book)
    {
        _book = book ?? throw new ArgumentNullException(nameof(book));
        ReconciliationModule.Register();
    }

    /// <summary>The book's reconcile preferences.</summary>
    public ReconcilePreferences Preferences
    {
        get => ReconcilePreferences.Load(_book);
        set => (value ?? new ReconcilePreferences()).Save(_book);
    }

    // ------------------------------------------------------------------ start

    /// <summary>True when the account may be reconciled together with its sub-accounts (all share its commodity).</summary>
    public static bool CanIncludeChildren(Account account) =>
        account.Descendants().All(d => d.Commodity is { } c && account.Commodity is { } ac && c.Equiv(ac));

    /// <summary>The interest helper offered for an account type.</summary>
    public static InterestEntryKind GetInterestKind(AccountType type) => type switch
    {
        AccountType.Bank or AccountType.Asset or AccountType.Mutual or AccountType.Receivable => InterestEntryKind.Payment,
        AccountType.Credit or AccountType.Liability or AccountType.Payable => InterestEntryKind.Charge,
        _ => InterestEntryKind.None,
    };

    /// <summary>
    /// Suggested statement date and ending balance. Date: a postponed date if there is one; else the last statement
    /// date plus the stored interval (month-end dates stay month-end), never after today; else today.
    /// Balance: the postponed balance, else the account balance as of the statement date.
    /// </summary>
    public ReconcileDefaults GetDefaults(Account account)
    {
        Require(account);
        var info = StatementInfoStore.Read(account);
        var prefs = Preferences;
        var today = _book.Clock.Today();
        DateOnly date = today;
        if (!prefs.AlwaysReconcileToToday && info.LastDate is { } last)
        {
            date = NextStatementDate(last, info.IntervalMonths, info.IntervalDays);
            if (date > today) date = today;
        }
        bool canChildren = CanIncludeChildren(account);
        bool children = info.IncludeChildren && canChildren;
        Rational ending;
        bool postponed = false;
        if (info.PostponeDate is { } pd)
        {
            date = pd;
            postponed = true;
            ending = info.PostponeBalance ?? BalanceAsOf(account, date, children);
        }
        else ending = BalanceAsOf(account, date, children);
        return new ReconcileDefaults(date, ending, account.ToDisplaySign(ending), children, canChildren, postponed,
            GetInterestKind(account.Type), info.AutoInterest);
    }

    /// <summary>Last statement date plus the interval; a month-end date snaps to the end of the target month.</summary>
    public static DateOnly NextStatementDate(DateOnly last, int months, int days)
    {
        if (months != 0)
        {
            bool wasMonthEnd = last.Day == DateTime.DaysInMonth(last.Year, last.Month);
            var next = last.AddMonths(months);
            return wasMonthEnd ? new DateOnly(next.Year, next.Month, DateTime.DaysInMonth(next.Year, next.Month)) : next;
        }
        return last.AddDays(days);
    }

    /// <summary>
    /// The balance to suggest as ending balance for a statement date (account balance as of that date, with
    /// sub-accounts when included), <b>raw sign</b> - pass it to <see cref="Begin"/> with
    /// <c>balanceIsDisplaySign: false</c>, or use <see cref="SuggestedEndingBalanceDisplay"/> for the value to show
    /// in the ending-balance box. The start dialog re-reads it whenever the date changes, unless the
    /// user typed a different value.
    /// </summary>
    public Rational SuggestedEndingBalance(Account account, DateOnly statementDate, bool includeChildren) =>
        BalanceAsOf(Require(account), statementDate, includeChildren && CanIncludeChildren(account));

    /// <summary>
    /// <see cref="SuggestedEndingBalance"/> in display sign (flipped for reverse-balance accounts such as credit
    /// cards and liabilities): the value to put into the ending-balance box and to pass back to
    /// <see cref="Begin"/> with its default <c>balanceIsDisplaySign: true</c>.
    /// </summary>
    public Rational SuggestedEndingBalanceDisplay(Account account, DateOnly statementDate, bool includeChildren) =>
        account.ToDisplaySign(SuggestedEndingBalance(account, statementDate, includeChildren));

    /// <summary>The rows marked by the latest postponed session of an account for a statement date.</summary>
    private HashSet<Guid> PostponedMarksOf(Account account, DateOnly statementDate)
    {
        var last = GetHistory(account).LastOrDefault(h => h.Kind == ReconcileHistoryKind.Postponed && h.StatementDate == statementDate);
        return last is null ? new HashSet<Guid>() : last.SplitIds.ToHashSet();
    }

    /// <summary>Days the statement date lies after today (0 when not in the future); a warning, not an error.</summary>
    public int DaysAfterToday(DateOnly statementDate) => Math.Max(0, statementDate.DayNumber - _book.Clock.Today().DayNumber);

    /// <summary>
    /// Starts a session ("OK" of the start dialog): stores the include-sub-accounts flag and the statement interval,
    /// builds the candidate lists and pre-marks cleared splits (preference <see cref="ReconcilePreferences.CheckCleared"/>):
    /// those dated on or before the statement date and, when a postponed session for the same statement date is
    /// resumed, every row that was marked when it was postponed (also rows dated after the statement date).
    /// </summary>
    /// <param name="account">Account to reconcile.</param>
    /// <param name="statementDate">Statement date.</param>
    /// <param name="endingBalance">Statement ending balance.</param>
    /// <param name="includeChildren">Reconcile sub-accounts too (ignored when a sub-account has another commodity).</param>
    /// <param name="balanceIsDisplaySign">
    /// True (default) when <paramref name="endingBalance"/> is as typed by the user, i.e. sign-flipped for
    /// reverse-balance accounts; false when it is already raw.
    /// </param>
    public ReconcileSession Begin(Account account, DateOnly statementDate, Rational endingBalance, bool includeChildren = false,
        bool balanceIsDisplaySign = true)
    {
        Require(account);
        _book.EnsureWritable();
        bool children = includeChildren && CanIncludeChildren(account);
        var raw = (balanceIsDisplaySign ? account.ToDisplaySign(endingBalance) : endingBalance).ConvertTo(account.Scu, RoundingMode.HalfUp);
        var before = StatementInfoStore.Read(account);
        StatementInfoStore.SetIncludeChildren(account, children);
        SaveInterval(account, statementDate);
        var session = new ReconcileSession(account, statementDate, raw, children, Preferences)
        {
            // the interval as it was before this session overwrote it; Finish records it for UndoLast
            PriorIntervalMonths = before.IntervalMonths,
            PriorIntervalDays = before.IntervalDays,
            PostponedMarks = before.PostponeDate == statementDate ? PostponedMarksOf(account, statementDate) : new HashSet<Guid>(),
        };
        session.Load(initial: true);
        return session;
    }

    /// <summary>
    /// "Reconcile information...": changes statement date, ending balance and the sub-account flag of an open
    /// session. Marks are kept for rows that remain candidates.
    /// </summary>
    public void ChangeStatement(ReconcileSession session, DateOnly statementDate, Rational endingBalance, bool includeChildren,
        bool balanceIsDisplaySign = true)
    {
        ArgumentNullException.ThrowIfNull(session);
        session.RequireOpen();
        var account = session.Account;
        session.IncludeChildren = includeChildren && CanIncludeChildren(account);
        session.StatementDate = statementDate;
        session.EndingBalance = (balanceIsDisplaySign ? account.ToDisplaySign(endingBalance) : endingBalance).ConvertTo(account.Scu, RoundingMode.HalfUp);
        StatementInfoStore.SetIncludeChildren(account, session.IncludeChildren);
        SaveInterval(account, statementDate);
        session.Refresh();
    }

    private static void SaveInterval(Account account, DateOnly statementDate)
    {
        var info = StatementInfoStore.Read(account);
        if (info.LastDate is not { } previous) return;
        int days = statementDate.DayNumber - previous.DayNumber;
        int months = 0;
        if (days == 28)
        {
            if (info.IntervalMonths == 1 && info.IntervalDays == 0) { months = 1; days = 0; }
        }
        else if (days > 28)
        {
            months = (statementDate.Year * 12 + statementDate.Month) - (previous.Year * 12 + previous.Month);
            days = 0;
        }
        if (months >= 0 && days >= 0) StatementInfoStore.SetInterval(account, months, days);
    }

    // ------------------------------------------------------------------ marks and totals

    /// <summary>Toggles the mark of a row. Returns the new state.</summary>
    public bool Toggle(ReconcileSession session, Guid splitId)
    {
        var row = Row(session, splitId);
        row.Marked = !row.Marked;
        return row.Marked;
    }

    /// <summary>Sets the mark of the given rows.</summary>
    public void SetMarked(ReconcileSession session, IEnumerable<Guid> splitIds, bool marked)
    {
        foreach (var id in splitIds.ToList()) Row(session, id).Marked = marked;
    }

    /// <summary>Marks or unmarks every row; with <paramref name="upToStatementDateOnly"/> only rows dated on or before the statement date.</summary>
    public void SetAllMarked(ReconcileSession session, bool marked, bool upToStatementDateOnly = false)
    {
        ArgumentNullException.ThrowIfNull(session);
        session.RequireOpen();
        foreach (var r in session.Rows)
            if (!upToStatementDateOnly || !r.AfterStatementDate) r.Marked = marked;
    }

    /// <summary>Recomputes the totals from the current marks (re-reading the candidates from the book first).</summary>
    public ReconcileTotals GetTotals(ReconcileSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!session.IsClosed) session.Refresh();
        return Totals(session);
    }

    private static ReconcileTotals Totals(ReconcileSession session)
    {
        var account = session.Account;
        int scu = account.Scu;
        var starting = account.GetBalance(new BalanceQuery { Kind = BalanceKind.Reconciled, IncludeDescendants = session.IncludeChildren });
        Rational debits = new(0, scu), credits = new(0, scu);
        foreach (var r in session.Rows)
        {
            if (!r.Marked) continue;
            if (r.IsDebit) debits += r.Amount; else credits += r.Amount;
        }
        var reconciled = starting + debits - credits;
        var difference = session.EndingBalance - reconciled;
        return new ReconcileTotals(starting, session.EndingBalance, debits, credits, reconciled, difference,
            AccountTypeRules.IsReversed(account.Type, account.Book.SignReversal));
    }

    // ------------------------------------------------------------------ helper transactions

    /// <summary>
    /// Posts the interest payment (income account -> <paramref name="account"/>) or interest charge
    /// (<paramref name="account"/> -> expense account), depending on the account type. Both accounts must share a commodity.
    /// </summary>
    /// <param name="account">The reconciled account (its side of the transfer is fixed).</param>
    /// <param name="otherAccount">Income account for a payment, expense account for a charge.</param>
    /// <param name="amount">Positive amount.</param>
    /// <param name="date">Posting date (usually the statement date).</param>
    /// <param name="description">Description; null = "Interest Payment" / "Interest Charge".</param>
    /// <param name="num">Optional number.</param>
    /// <exception cref="AccountingException">The account type has no interest step, a non-positive amount, or mismatched commodities.</exception>
    public Transaction EnterInterest(Account account, Account otherAccount, Rational amount, DateOnly date, string? description = null, string num = "")
    {
        Require(account); Require(otherAccount);
        var kind = GetInterestKind(account.Type);
        if (kind == InterestEntryKind.None)
            throw new AccountingException(ErrorCode.InvalidState, $"Accounts of type {account.Type} have no interest entry.");
        if (!amount.IsPositive) throw new AccountingException(ErrorCode.InvalidArgument, "The interest amount must be positive.");
        if (ReferenceEquals(account, otherAccount)) throw new AccountingException(ErrorCode.InvalidArgument, "The transfer needs two different accounts.");
        if (account.Commodity is null || otherAccount.Commodity is null || !account.Commodity.Equiv(otherAccount.Commodity))
            throw new AccountingException(ErrorCode.InvalidArgument, "Both accounts of an interest entry must use the same commodity.");
        var signed = kind == InterestEntryKind.Payment ? amount : amount.Negate();
        var txn = _book.NewTransaction(account.Commodity, date, description ?? (kind == InterestEntryKind.Payment ? "Interest Payment" : "Interest Charge"));
        try
        {
            txn.Num = num;
            txn.AddSplit(account, signed);
            txn.AddSplit(otherAccount, signed.Negate());
            foreach (var s in txn.Splits) s.Action = "Interest";
            txn.Commit();
        }
        catch { if (txn.IsEditing) txn.Rollback(); throw; }
        return txn;
    }

    /// <summary>
    /// Interest entry from within a session: posts it (dated at the statement date unless given), refreshes the
    /// session and, when <paramref name="adjustEndingBalance"/> is set, moves the ending balance by the same amount
    /// (the start dialog does this when the user had not typed an ending balance of their own).
    /// </summary>
    public Transaction EnterInterest(ReconcileSession session, Account otherAccount, Rational amount, DateOnly? date = null,
        bool adjustEndingBalance = false, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        session.RequireOpen();
        var txn = EnterInterest(session.Account, otherAccount, amount, date ?? session.StatementDate, description);
        if (adjustEndingBalance && txn.PostedDate <= session.StatementDate)
            session.EndingBalance += txn.GetAccountAmount(session.Account);
        session.Refresh();
        return txn;
    }

    /// <summary>
    /// "Balance": posts an entry for the current difference, dated at the statement date, and marks it. The other
    /// side goes to <paramref name="counterAccount"/>, or to the book's imbalance account when null.
    /// </summary>
    /// <exception cref="AccountingException">The session is already balanced.</exception>
    public Transaction CreateBalancingEntry(ReconcileSession session, Account? counterAccount = null, string description = "Balancing entry from reconciliation")
    {
        ArgumentNullException.ThrowIfNull(session);
        session.RequireOpen();
        session.Refresh();
        var difference = Totals(session).Difference;
        if (difference.IsZero) throw new AccountingException(ErrorCode.InvalidState, "The account is already balanced.");
        var account = session.Account;
        var txn = _book.NewTransaction(account.Commodity, session.StatementDate, description);
        Split own;
        try
        {
            own = txn.AddSplit(account, difference);
            if (counterAccount is not null) txn.AddSplit(counterAccount, difference.Negate());
            txn.Commit();
        }
        catch { if (txn.IsEditing) txn.Rollback(); throw; }
        session.Refresh();
        if (session.FindRow(own.Id) is { } row) row.Marked = true;
        return txn;
    }

    // ------------------------------------------------------------------ auto-clear

    /// <summary>
    /// The auto-clear suggestion for a session: the unique set of uncleared rows up to the statement date that
    /// brings the cleared balance to the ending balance (default budget: 1 second).
    /// </summary>
    public AutoClearResult SuggestAutoClear(ReconcileSession session, AutoClearOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        session.RequireOpen();
        session.Refresh();
        options ??= new AutoClearOptions { TimeLimit = TimeSpan.FromSeconds(1) };
        return AutoClear.FindSplits(session.Accounts.SelectMany(a => a.Splits), session.EndingBalance, session.Account.Scu, session.StatementDate, options);
    }

    /// <summary>Label for the auto-clear button: the error message, or what pressing it will select.</summary>
    public string DescribeAutoClear(ReconcileSession session, AutoClearResult result)
    {
        if (!result.Success) return result.Message;
        var shown = session.Account.ToDisplaySign(session.EndingBalance);
        return string.Format(CultureInfo.InvariantCulture, "Automatically select {0} transactions up to {1:yyyy-MM-dd} that clear to {2}",
            result.Splits.Count, session.StatementDate, shown.ToDecimalString(DecimalPlaces(session.Account.Scu)));
    }

    /// <summary>
    /// Applies an auto-clear suggestion to the marks: unmarks everything, then marks the already-cleared rows up
    /// to the statement date and the suggested rows. Nothing is written to the book.
    /// </summary>
    public void ApplyAutoClear(ReconcileSession session, AutoClearResult result)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(result);
        session.RequireOpen();
        if (!result.Success) throw new AccountingException(ErrorCode.InvalidState, result.Message);
        var found = result.Splits.Select(s => s.Id).ToHashSet();
        foreach (var r in session.Rows)
            r.Marked = found.Contains(r.Split.Id) || (r.Split.ReconcileState == ReconcileState.Cleared && !r.AfterStatementDate);
    }

    // ------------------------------------------------------------------ finish / postpone / undo

    /// <summary>
    /// Finishes the reconciliation: every marked split becomes reconciled with the statement date, the postponed
    /// values are cleared, the account's last statement date and balance are stored and a history entry is written.
    /// </summary>
    /// <param name="session">The session.</param>
    /// <param name="allowUnbalanced">Finish although the difference is not zero (the UI asks "The account is not balanced. Are you sure you want to finish?").</param>
    /// <exception cref="AccountingException"><see cref="ErrorCode.InvalidState"/> when the difference is not zero and <paramref name="allowUnbalanced"/> is false.</exception>
    public ReconcileFinishResult Finish(ReconcileSession session, bool allowUnbalanced = false)
    {
        ArgumentNullException.ThrowIfNull(session);
        session.RequireOpen();
        _book.EnsureWritable();
        session.Refresh();
        var totals = Totals(session);
        if (!totals.IsBalanced && !allowUnbalanced)
            throw new AccountingException(ErrorCode.InvalidState, "The account is not balanced.");
        var account = session.Account;
        var info = StatementInfoStore.Read(account);
        var entry = NewHistory(session, totals, ReconcileHistoryKind.Finished, info);
        foreach (var row in session.Rows.Where(r => r.Marked))
        {
            entry.SplitIds.Add(row.Split.Id);
            entry.PreviousStates.Add(row.Split.ReconcileState);
            row.Split.SetReconcileState(ReconcileState.Reconciled, session.StatementDate);
        }
        StatementInfoStore.SetPostponed(account, null, null);
        StatementInfoStore.SetLast(account, session.StatementDate, session.EndingBalance);
        _book.Collection<ReconcileHistoryEntry>().Add(entry);
        _book.Journal.RecordEvent("reconciliation.finished",
            $"Reconciled '{account.FullName}' to {Iso(session.StatementDate)}: {entry.SplitIds.Count} split(s), ending balance {session.EndingBalance}.", account.Id);
        session.IsClosed = true;

        CreditCardPaymentSuggestion? suggestion = null;
        if (session.Preferences.AutoCreditCardPayment && account.Type == AccountType.Credit && session.EndingBalance.IsNegative)
            suggestion = new CreditCardPaymentSuggestion(account, session.EndingBalance.Negate(), FindLastPaymentAccount(account));
        return new ReconcileFinishResult(entry, entry.SplitIds.Count, suggestion);
    }

    /// <summary>
    /// Postpones the session: every listed row that is marked or dated on or before the statement date becomes
    /// cleared when marked and not-cleared otherwise (unmarked rows after the statement date are left alone); the
    /// statement date and ending balance are stored for the next start.
    /// </summary>
    public ReconcileHistoryEntry Postpone(ReconcileSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        session.RequireOpen();
        _book.EnsureWritable();
        session.Refresh();
        var account = session.Account;
        var entry = NewHistory(session, Totals(session), ReconcileHistoryKind.Postponed, StatementInfoStore.Read(account));
        foreach (var row in session.Rows)
        {
            if (!row.Marked && row.AfterStatementDate) continue;
            var target = row.Marked ? ReconcileState.Cleared : ReconcileState.NotReconciled;
            if (row.Marked) { entry.SplitIds.Add(row.Split.Id); entry.PreviousStates.Add(row.Split.ReconcileState); }
            if (row.Split.ReconcileState != target) row.Split.SetReconcileState(target);
        }
        StatementInfoStore.SetPostponed(account, session.StatementDate, session.EndingBalance);
        _book.Collection<ReconcileHistoryEntry>().Add(entry);
        _book.Journal.RecordEvent("reconciliation.postponed", $"Postponed reconciliation of '{account.FullName}' to {Iso(session.StatementDate)}.", account.Id);
        session.IsClosed = true;
        return entry;
    }

    /// <summary>Discards a stored postponed statement without touching any split.</summary>
    public void ClearPostponed(Account account) => StatementInfoStore.SetPostponed(Require(account), null, null);

    /// <summary>
    /// Undoes the most recent finished reconciliation of an account: its splits that are still reconciled go back
    /// to the state they had before, and the previous last statement date, balance and interval are restored.
    /// </summary>
    /// <returns>The undone history entry, or null when there is nothing to undo.</returns>
    public ReconcileHistoryEntry? UndoLast(Account account)
    {
        Require(account);
        _book.EnsureWritable();
        var history = _book.Collection<ReconcileHistoryEntry>();
        var entry = GetHistory(account).LastOrDefault(h => h.Kind == ReconcileHistoryKind.Finished);
        if (entry is null) return null;
        for (int i = 0; i < entry.SplitIds.Count; i++)
        {
            var split = _book.FindSplit(entry.SplitIds[i]);
            if (split is null || split.ReconcileState != ReconcileState.Reconciled) continue;
            var previous = i < entry.PreviousStates.Count ? entry.PreviousStates[i] : ReconcileState.Cleared;
            split.SetReconcileState(previous);
        }
        StatementInfoStore.SetLast(account, entry.PreviousLastDate, entry.PreviousLastBalance);
        StatementInfoStore.SetInterval(account, entry.PreviousIntervalMonths, entry.PreviousIntervalDays);
        entry.Kind = ReconcileHistoryKind.Undone;
        history.Update(entry);
        _book.Journal.RecordEvent("reconciliation.undone", $"Undid reconciliation of '{account.FullName}' to {Iso(entry.StatementDate)}.", account.Id);
        return entry;
    }

    /// <summary>The reconcile history of an account, oldest first.</summary>
    public IReadOnlyList<ReconcileHistoryEntry> GetHistory(Account account)
    {
        Require(account);
        return _book.Collection<ReconcileHistoryEntry>().Where(h => h.AccountId == account.Id)
            .OrderBy(h => h.EnteredAt).ThenBy(h => h.StatementDate).ToList();
    }

    /// <summary>The splits recorded by a history entry that still exist.</summary>
    public IReadOnlyList<Split> GetHistorySplits(ReconcileHistoryEntry entry) =>
        entry.SplitIds.Select(id => _book.FindSplit(id)).Where(s => s is not null).Select(s => s!).ToList();

    /// <summary>
    /// For a credit-card payment suggestion: the other account of the most recent payment into the card, i.e. the
    /// latest positive split whose transaction also has a split in a Bank, Cash or Asset account.
    /// </summary>
    public Account? FindLastPaymentAccount(Account creditCard)
    {
        Require(creditCard);
        var splits = creditCard.Splits;
        for (int i = splits.Count - 1; i >= 0; i--)
        {
            var s = splits[i];
            if (!s.Amount.IsPositive) continue;
            var other = s.Transaction.Splits.FirstOrDefault(o => !ReferenceEquals(o, s)
                && o.Account is { Type: AccountType.Bank or AccountType.Cash or AccountType.Asset });
            if (other?.Account is not null) return other.Account;
        }
        return null;
    }

    // ------------------------------------------------------------------ helpers

    private static ReconcileHistoryEntry NewHistory(ReconcileSession session, ReconcileTotals totals, ReconcileHistoryKind kind, StatementInfo info) => new()
    {
        AccountId = session.Account.Id,
        Kind = kind,
        StatementDate = session.StatementDate,
        StartingBalance = totals.Starting,
        EndingBalance = totals.Ending,
        Difference = totals.Difference,
        IncludedChildren = session.IncludeChildren,
        PreviousLastDate = info.LastDate,
        PreviousLastBalance = info.LastBalance,
        PreviousIntervalMonths = session.PriorIntervalMonths,
        PreviousIntervalDays = session.PriorIntervalDays,
    };

    private static Rational BalanceAsOf(Account account, DateOnly date, bool children) =>
        account.GetBalance(new BalanceQuery { AsOf = date, IncludeDescendants = children });

    private static ReconcileRow Row(ReconcileSession session, Guid splitId)
    {
        ArgumentNullException.ThrowIfNull(session);
        session.RequireOpen();
        return session.FindRow(splitId) ?? throw new AccountingException(ErrorCode.NotFound, $"Split {splitId} is not a candidate of this reconcile session.");
    }

    private Account Require(Account account)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (!ReferenceEquals(account.Book, _book) || account.IsDeleted)
            throw new AccountingException(ErrorCode.InvalidArgument, "The account does not belong to this book.");
        return account;
    }

    internal static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    internal static int DecimalPlaces(int scu)
    {
        int places = 0;
        for (long p = 1; p < scu; p *= 10) places++;
        return places;
    }
}
