using AccountingSoftware.Core;

namespace AccountingSoftware.Reconciliation;

/// <summary>Relative accounting periods.</summary>
public enum AccountingPeriodKind
{
    /// <summary>Today.</summary>
    Today,
    /// <summary>The current month.</summary>
    Month,
    /// <summary>The previous month.</summary>
    MonthPrev,
    /// <summary>The current calendar quarter.</summary>
    Quarter,
    /// <summary>The previous calendar quarter.</summary>
    QuarterPrev,
    /// <summary>The current calendar year.</summary>
    CalendarYear,
    /// <summary>The previous calendar year.</summary>
    CalendarYearPrev,
    /// <summary>The current fiscal year (needs the book's fiscal-year end).</summary>
    FiscalYear,
    /// <summary>The previous fiscal year (needs the book's fiscal-year end).</summary>
    FiscalYearPrev,
}

/// <summary>The last day of the fiscal year, as month and day (29 February falls back to 28 in common years).</summary>
/// <param name="Month">Month 1..12.</param>
/// <param name="Day">Day of the month.</param>
public sealed record FiscalYearEnd(int Month, int Day)
{
    /// <summary>The fiscal-year end date falling in calendar year <paramref name="year"/>.</summary>
    public DateOnly InYear(int year) => new(year, Month, Math.Min(Day, DateTime.DaysInMonth(year, Month)));
}

/// <summary>An inclusive date range.</summary>
/// <param name="Start">First day.</param>
/// <param name="End">Last day.</param>
public readonly record struct DateRange(DateOnly Start, DateOnly End)
{
    /// <summary>True when the date lies in the range.</summary>
    public bool Contains(DateOnly date) => date >= Start && date <= End;
}

/// <summary>One bound of the accounting-period window: an absolute date or the start/end of a relative period.</summary>
/// <param name="Absolute">Absolute date; when set, <paramref name="Relative"/> is ignored.</param>
/// <param name="Relative">Relative period whose start (for a start bound) or end (for an end bound) is used.</param>
public sealed record PeriodBound(DateOnly? Absolute = null, AccountingPeriodKind? Relative = null);

/// <summary>
/// The "accounting period" window preference used by summaries: a start and an end bound; an unset end means no limit.
/// </summary>
/// <param name="Start">Start bound; null = no lower limit.</param>
/// <param name="End">End bound; null = no upper limit.</param>
public sealed record AccountingPeriodWindow(PeriodBound? Start = null, PeriodBound? End = null);

/// <summary>A simple recurrence used for period closes and loan repayments: every <c>Multiplier</c> units.</summary>
public enum PeriodUnit
{
    /// <summary>Days.</summary>
    Day,
    /// <summary>Weeks.</summary>
    Week,
    /// <summary>Months (the day of month of the start date is kept, clamped to the month length).</summary>
    Month,
    /// <summary>Years.</summary>
    Year,
}

/// <summary>"Every N days/weeks/months/years", anchored at a start date.</summary>
/// <param name="Unit">Unit.</param>
/// <param name="Multiplier">Number of units between occurrences (at least 1).</param>
public sealed record PeriodRecurrence(PeriodUnit Unit = PeriodUnit.Month, int Multiplier = 1)
{
    /// <summary>Monthly.</summary>
    public static PeriodRecurrence Monthly { get; } = new(PeriodUnit.Month, 1);
    /// <summary>Every three months.</summary>
    public static PeriodRecurrence Quarterly { get; } = new(PeriodUnit.Month, 3);
    /// <summary>Yearly.</summary>
    public static PeriodRecurrence Yearly { get; } = new(PeriodUnit.Year, 1);

    private int Step => Math.Max(1, Multiplier);

    /// <summary>
    /// Like <see cref="Occurrence"/>, but for month and year units a <paramref name="start"/> on the last day of its
    /// month yields the last day of the target month (02-28 -> 03-31, 04-30 -> 05-31). Used for period-close dates.
    /// </summary>
    public DateOnly OccurrenceKeepingMonthEnd(DateOnly start, int index)
    {
        var next = Occurrence(start, index);
        if (Unit is PeriodUnit.Month or PeriodUnit.Year && start.Day == DateTime.DaysInMonth(start.Year, start.Month))
            next = new DateOnly(next.Year, next.Month, DateTime.DaysInMonth(next.Year, next.Month));
        return next;
    }

    /// <summary>The <paramref name="index"/>-th occurrence counted from <paramref name="start"/> (index 0 = start; negative allowed).</summary>
    public DateOnly Occurrence(DateOnly start, int index) => Unit switch
    {
        PeriodUnit.Day => start.AddDays(index * Step),
        PeriodUnit.Week => start.AddDays(7 * index * Step),
        PeriodUnit.Month => start.AddMonths(index * Step),
        _ => start.AddYears(index * Step),
    };

    /// <summary>Occurrences per year: 1/n for years, 12/n for months, 52/n for weeks, 365/n for days.</summary>
    public double PeriodsPerYear => Unit switch
    {
        PeriodUnit.Day => 365.0 / Step,
        PeriodUnit.Week => 52.0 / Step,
        PeriodUnit.Month => 12.0 / Step,
        _ => 1.0 / Step,
    };
}

/// <summary>Resolves relative accounting periods and stores the book's fiscal-year end and period window.</summary>
public static class AccountingPeriods
{
    private const string WindowSlot = "reconciliation.period.window";

    /// <summary>The book's fiscal-year end, or null when not set.</summary>
    public static FiscalYearEnd? GetFiscalYearEnd(Book book) => book.Slots.Get<FiscalYearEnd>(ReconciliationModule.Slots.FiscalYearEnd);

    /// <summary>Sets (or with null clears) the book's fiscal-year end.</summary>
    /// <exception cref="AccountingException">Not a valid month/day.</exception>
    public static void SetFiscalYearEnd(Book book, FiscalYearEnd? end)
    {
        if (end is null) { book.Slots.Remove(ReconciliationModule.Slots.FiscalYearEnd); return; }
        if (end.Month is < 1 or > 12 || end.Day < 1 || end.Day > DateTime.DaysInMonth(2024, end.Month))
            throw new AccountingException(ErrorCode.InvalidArgument, "The fiscal year end is not a valid month and day.");
        book.Slots.Set(ReconciliationModule.Slots.FiscalYearEnd, end);
    }

    /// <summary>
    /// Start and end of a period. Null for the fiscal-year kinds when <paramref name="fiscalYearEnd"/> is null.
    /// </summary>
    /// <param name="kind">Which period.</param>
    /// <param name="fiscalYearEnd">Fiscal-year end (needed for the fiscal kinds only).</param>
    /// <param name="reference">The day the period is relative to ("today").</param>
    public static DateRange? Resolve(AccountingPeriodKind kind, FiscalYearEnd? fiscalYearEnd, DateOnly reference)
    {
        switch (kind)
        {
            case AccountingPeriodKind.Today:
                return new DateRange(reference, reference);
            case AccountingPeriodKind.Month:
            case AccountingPeriodKind.MonthPrev:
            {
                var first = new DateOnly(reference.Year, reference.Month, 1);
                if (kind == AccountingPeriodKind.MonthPrev) first = first.AddMonths(-1);
                return new DateRange(first, first.AddMonths(1).AddDays(-1));
            }
            case AccountingPeriodKind.Quarter:
            case AccountingPeriodKind.QuarterPrev:
            {
                var first = new DateOnly(reference.Year, (reference.Month - 1) / 3 * 3 + 1, 1);
                if (kind == AccountingPeriodKind.QuarterPrev) first = first.AddMonths(-3);
                return new DateRange(first, first.AddMonths(3).AddDays(-1));
            }
            case AccountingPeriodKind.CalendarYear:
            case AccountingPeriodKind.CalendarYearPrev:
            {
                int year = kind == AccountingPeriodKind.CalendarYearPrev ? reference.Year - 1 : reference.Year;
                return new DateRange(new DateOnly(year, 1, 1), new DateOnly(year, 12, 31));
            }
            default:
            {
                if (fiscalYearEnd is null) return null;
                var end = fiscalYearEnd.InYear(reference.Year);
                if (reference > end) end = fiscalYearEnd.InYear(reference.Year + 1);
                if (kind == AccountingPeriodKind.FiscalYearPrev) end = fiscalYearEnd.InYear(end.Year - 1);
                var start = fiscalYearEnd.InYear(end.Year - 1).AddDays(1);
                return new DateRange(start, end);
            }
        }
    }

    /// <summary>Resolves a period against a book: its fiscal-year end and, unless given, today's date from the book clock.</summary>
    public static DateRange? Resolve(Book book, AccountingPeriodKind kind, DateOnly? reference = null) =>
        Resolve(kind, GetFiscalYearEnd(book), reference ?? book.Clock.Today());

    /// <summary>The stored accounting-period window (both bounds unset when never saved).</summary>
    public static AccountingPeriodWindow GetWindow(Book book) => book.Slots.Get<AccountingPeriodWindow>(WindowSlot) ?? new AccountingPeriodWindow();

    /// <summary>Stores the accounting-period window.</summary>
    public static void SetWindow(Book book, AccountingPeriodWindow? window)
    {
        if (window is null || (window.Start is null && window.End is null)) book.Slots.Remove(WindowSlot);
        else book.Slots.Set(WindowSlot, window);
    }

    /// <summary>
    /// The concrete dates of the stored window: start (null = unlimited) and end (null = unlimited).
    /// </summary>
    public static (DateOnly? Start, DateOnly? End) ResolveWindow(Book book, DateOnly? reference = null)
    {
        var window = GetWindow(book);
        var today = reference ?? book.Clock.Today();
        var fye = GetFiscalYearEnd(book);
        DateOnly? Bound(PeriodBound? b, bool start)
        {
            if (b is null) return null;
            if (b.Absolute is { } abs) return abs;
            if (b.Relative is not { } kind) return null;
            var range = Resolve(kind, fye, today);
            return range is null ? null : start ? range.Value.Start : range.Value.End;
        }
        return (Bound(window.Start, true), Bound(window.End, false));
    }
}

/// <summary>
/// The period lock: transactions posted on or before the lock date cannot be created, edited, voided or deleted.
/// Reconcile-state, approval, read-only and metadata changes stay possible. The lock is set by the period-close
/// assistant and enforced through the kernel's vetoable commit and delete events.
/// </summary>
public static class PeriodLock
{
    // books whose lock is suspended in the current execution flow (one entry per open scope; immutable so that
    // child flows never mutate the parent's list)
    private static readonly AsyncLocal<System.Collections.Immutable.ImmutableList<Book>?> Overrides = new();

    private static bool IsOverridden(Book book)
    {
        var list = Overrides.Value;
        if (list is null) return false;
        foreach (var b in list) if (ReferenceEquals(b, book)) return true;
        return false;
    }

    /// <summary>The lock date of a book; null when nothing is locked.</summary>
    public static DateOnly? GetLockDate(Book book) => book.Slots.Get<DateOnly?>(ReconciliationModule.Slots.PeriodLockDate);

    /// <summary>Sets (or with null lifts) the lock date. The change is journaled by the kernel as a slot change.</summary>
    public static void SetLockDate(Book book, DateOnly? date)
    {
        ReconciliationModule.Register();
        book.AttachModules();
        if (date is { } d) book.Slots.Set(ReconciliationModule.Slots.PeriodLockDate, d);
        else book.Slots.Remove(ReconciliationModule.Slots.PeriodLockDate);
    }

    /// <summary>True when a transaction posted on <paramref name="date"/> falls into the locked period.</summary>
    public static bool IsLocked(Book book, DateOnly date) => GetLockDate(book) is { } l && date <= l;

    /// <summary>
    /// Suspends the lock of <paramref name="book"/> (and of no other book) for the current execution flow until the
    /// returned scope is disposed. Meant for deliberate corrections in a closed period; the use is journaled.
    /// </summary>
    public static IDisposable Override(Book book, string reason = "")
    {
        ArgumentNullException.ThrowIfNull(book);
        book.Journal.RecordEvent("reconciliation.period.lock-override", string.IsNullOrWhiteSpace(reason) ? "Period lock overridden." : reason);
        return Suspend(book);
    }

    private static IDisposable Suspend(Book book)
    {
        Overrides.Value = (Overrides.Value ?? System.Collections.Immutable.ImmutableList<Book>.Empty).Add(book);
        return new Scope(book);
    }

    internal static IDisposable SuspendInternal(Book book) => Suspend(book);

    private sealed class Scope(Book book) : IDisposable
    {
        private bool _disposed;
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            var list = Overrides.Value;
            if (list is null) return;
            int i = list.FindLastIndex(b => ReferenceEquals(b, book));
            if (i >= 0) Overrides.Value = list.RemoveAt(i);
        }
    }

    private static bool Exempt(TransactionOperation op) => op is TransactionOperation.Reconcile or TransactionOperation.Approve
        or TransactionOperation.ClearApproval or TransactionOperation.SetReadOnly or TransactionOperation.ClearReadOnly
        or TransactionOperation.Metadata or TransactionOperation.ReversalLink;

    internal static void OnCommitting(Book book, TransactionChangingEventArgs e)
    {
        if (IsOverridden(book) || Exempt(e.Operation)) return;
        if (GetLockDate(book) is not { } locked) return;
        bool now = e.Transaction.PostedDate <= locked;
        bool before = e.Before?.PostedDate is { } old && old <= locked;
        if (now || before)
            e.Veto($"The accounting period is closed through {ReconciliationService.Iso(locked)}; transactions on or before that date cannot be changed.");
    }

    internal static void OnDeleting(Book book, TransactionChangingEventArgs e)
    {
        if (IsOverridden(book)) return;
        if (GetLockDate(book) is { } locked && e.Transaction.PostedDate <= locked)
            e.Veto($"The accounting period is closed through {ReconciliationService.Iso(locked)}; transactions on or before that date cannot be deleted.");
    }
}

/// <summary>A performed period close. Persisted with the book (discriminator <c>reconciliation.periodclose</c>).</summary>
public sealed class PeriodCloseRecord : ModuleEntity
{
    /// <summary>Last day of the closed period.</summary>
    public DateOnly ClosingDate { get; set; }
    /// <summary>The closing date of the close before this one, if any.</summary>
    public DateOnly? PreviousClosingDate { get; set; }
    /// <summary>Title, default "Period &lt;previous&gt; - &lt;closing&gt;".</summary>
    public string Title { get; set; } = "";
    /// <summary>Free-form notes.</summary>
    public string Notes { get; set; } = "";
    /// <summary>The closing transactions posted by the kernel book closer.</summary>
    public List<Guid> ClosingTransactionIds { get; set; } = new();
    /// <summary>Equity account that received the income.</summary>
    public Guid IncomeEquityAccountId { get; set; }
    /// <summary>Equity account that received the expenses.</summary>
    public Guid ExpenseEquityAccountId { get; set; }
    /// <summary>Whether the period was locked by this close.</summary>
    public bool Locked { get; set; }
    /// <summary>The book's lock date before this close (restored when the close is reopened).</summary>
    public DateOnly? PreviousLockDate { get; set; }
    /// <summary>Number of transactions dated in the closed period at the time of the close.</summary>
    public int TransactionCount { get; set; }
}

/// <summary>What the period-close assistant shows before closing.</summary>
/// <param name="ClosingDate">The proposed closing date.</param>
/// <param name="PreviousClosingDate">Closing date of the last close, or null.</param>
/// <param name="EarliestTransactionDate">Earliest transaction date in the book (today when it is empty).</param>
/// <param name="TransactionCount">Transactions dated on or before the closing date.</param>
/// <param name="TransactionsInPeriod">Transactions dated after the previous close and on or before the closing date.</param>
/// <param name="AccountCount">Number of accounts in the book.</param>
/// <param name="DefaultTitle">Suggested title.</param>
/// <param name="Errors">Why the date cannot be closed (empty when it can).</param>
public sealed record PeriodClosePreview(DateOnly ClosingDate, DateOnly? PreviousClosingDate, DateOnly EarliestTransactionDate,
    int TransactionCount, int TransactionsInPeriod, int AccountCount, string DefaultTitle, IReadOnlyList<string> Errors)
{
    /// <summary>True when the close can be performed.</summary>
    public bool CanClose => Errors.Count == 0;
}

/// <summary>Input of a period close.</summary>
public sealed record PeriodCloseRequest
{
    /// <summary>Last day of the period to close.</summary>
    public DateOnly ClosingDate { get; init; }
    /// <summary>Title; null = the default title.</summary>
    public string? Title { get; init; }
    /// <summary>Notes.</summary>
    public string Notes { get; init; } = "";
    /// <summary>Equity account for income; null = "Equity:Retained Earnings" (found or created).</summary>
    public Account? IncomeEquity { get; init; }
    /// <summary>Equity account for expenses; null = the income equity account.</summary>
    public Account? ExpenseEquity { get; init; }
    /// <summary>Lock the period afterwards (default true).</summary>
    public bool LockPeriod { get; init; } = true;
    /// <summary>Description of the closing transactions; null = the title.</summary>
    public string? Description { get; init; }
}

/// <summary>
/// The period-close assistant on top of the kernel's <see cref="BookCloser"/>: proposes closing dates, validates
/// them, posts closing entries from income and expense accounts to equity, records the close and optionally
/// locks the period. A close can be reopened (latest first).
/// </summary>
public sealed class PeriodCloseAssistant
{
    private readonly Book _book;

    /// <summary>Creates the assistant for a book.</summary>
    public PeriodCloseAssistant(Book book)
    {
        _book = book ?? throw new ArgumentNullException(nameof(book));
        ReconciliationModule.Register();
        _book.AttachModules();
    }

    /// <summary>All closes, oldest closing date first.</summary>
    public IReadOnlyList<PeriodCloseRecord> Records => _book.Collection<PeriodCloseRecord>().OrderBy(r => r.ClosingDate).ToList();

    /// <summary>Closing date of the most recent close; null when the book was never closed.</summary>
    public DateOnly? LastClosingDate => Records.LastOrDefault()?.ClosingDate;

    /// <summary>Earliest transaction date in the book; today when there are no transactions.</summary>
    public DateOnly EarliestTransactionDate() => _book.Transactions.Count > 0 ? _book.Transactions[0].PostedDate : _book.Clock.Today();

    /// <summary>
    /// The closing date to propose: one recurrence step after the last close, or - for a book never closed - one
    /// year after the earliest transaction. For month and year steps a last close on a month end proposes the end
    /// of the target month (02-28 -> 03-31), so month-end closes do not drift.
    /// </summary>
    public DateOnly SuggestClosingDate(PeriodRecurrence? recurrence = null) =>
        LastClosingDate is { } last ? (recurrence ?? PeriodRecurrence.Monthly).OccurrenceKeepingMonthEnd(last, 1) : EarliestTransactionDate().AddYears(1);

    /// <summary>
    /// Number of periods that stepping <paramref name="recurrence"/> from <paramref name="closingDate"/> up to today produces.
    /// </summary>
    public int CountPeriods(DateOnly closingDate, PeriodRecurrence recurrence)
    {
        var today = _book.Clock.Today();
        int count = 0;
        while (count < 100_000 && recurrence.Occurrence(closingDate, count) <= today) count++;
        return count;
    }

    /// <summary>Validates a closing date and gathers what the "book" page shows.</summary>
    public PeriodClosePreview Preview(DateOnly closingDate)
    {
        var previous = LastClosingDate;
        var errors = new List<string>();
        if (previous is { } p && closingDate <= p) errors.Add($"The closing date must be after the previous closing date ({ReconciliationService.Iso(p)}).");
        if (closingDate > _book.Clock.Today()) errors.Add("The closing date must not be in the future.");
        var transactions = _book.Transactions;
        int upTo = transactions.Count(t => t.PostedDate <= closingDate);
        int inPeriod = transactions.Count(t => t.PostedDate <= closingDate && (previous is null || t.PostedDate > previous));
        var earliest = EarliestTransactionDate();
        string title = $"Period {ReconciliationService.Iso(previous?.AddDays(1) ?? earliest)} - {ReconciliationService.Iso(closingDate)}";
        return new PeriodClosePreview(closingDate, previous, earliest, upTo, inPeriod, _book.Accounts.Count(), title, errors);
    }

    /// <summary>
    /// Closes the period ending at <see cref="PeriodCloseRequest.ClosingDate"/>: posts the closing entries (flagged
    /// as closing transactions), records the close and, when requested, locks everything up to the closing date.
    /// </summary>
    /// <exception cref="AccountingException"><see cref="ErrorCode.InvalidArgument"/> when the date is not valid for closing.</exception>
    public PeriodCloseRecord Close(PeriodCloseRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        _book.EnsureWritable();
        var preview = Preview(request.ClosingDate);
        if (!preview.CanClose) throw new AccountingException(ErrorCode.InvalidArgument, preview.Errors[0]);
        var income = request.IncomeEquity ?? GetOrCreateRetainedEarnings();
        var expense = request.ExpenseEquity ?? income;
        string title = string.IsNullOrWhiteSpace(request.Title) ? preview.DefaultTitle : request.Title!;
        IReadOnlyList<Transaction> closing;
        using (PeriodLock.SuspendInternal(_book))
            closing = BookCloser.Close(_book, request.ClosingDate, request.Description ?? title, income, expense);
        var record = new PeriodCloseRecord
        {
            ClosingDate = request.ClosingDate,
            PreviousClosingDate = preview.PreviousClosingDate,
            Title = title,
            Notes = request.Notes ?? "",
            ClosingTransactionIds = closing.Select(t => t.Id).ToList(),
            IncomeEquityAccountId = income.Id,
            ExpenseEquityAccountId = expense.Id,
            Locked = request.LockPeriod,
            PreviousLockDate = PeriodLock.GetLockDate(_book),
            TransactionCount = preview.TransactionsInPeriod,
        };
        _book.Collection<PeriodCloseRecord>().Add(record);
        if (request.LockPeriod && !(record.PreviousLockDate is { } existing && existing >= request.ClosingDate))
            PeriodLock.SetLockDate(_book, request.ClosingDate);
        _book.Journal.RecordEvent("reconciliation.period.closed", $"Closed period '{title}' as of {ReconciliationService.Iso(request.ClosingDate)}.", record.Id);
        return record;
    }

    /// <summary>
    /// Closes every period from <paramref name="firstClosingDate"/> on, stepping by <paramref name="recurrence"/>,
    /// while the closing date is not in the future ("Apply" repeated until the books are up to date).
    /// </summary>
    /// <param name="firstClosingDate">First closing date.</param>
    /// <param name="recurrence">Period length.</param>
    /// <param name="template">Equity accounts, notes and lock flag to use for every close; date and title are set per period.</param>
    public IReadOnlyList<PeriodCloseRecord> CloseAll(DateOnly firstClosingDate, PeriodRecurrence recurrence, PeriodCloseRequest? template = null)
    {
        ArgumentNullException.ThrowIfNull(recurrence);
        template ??= new PeriodCloseRequest();
        var today = _book.Clock.Today();
        var done = new List<PeriodCloseRecord>();
        for (int i = 0; i < 100_000; i++)
        {
            var date = recurrence.Occurrence(firstClosingDate, i);
            if (date > today) break;
            done.Add(Close(template with { ClosingDate = date, Title = null, Description = null }));
        }
        return done;
    }

    /// <summary>
    /// Reopens the most recent close: deletes its closing transactions, restores the previous lock date and
    /// removes the record.
    /// </summary>
    /// <exception cref="AccountingException"><see cref="ErrorCode.InvalidState"/> when <paramref name="record"/> is not the latest close.</exception>
    public void Reopen(PeriodCloseRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        _book.EnsureWritable();
        var latest = Records.LastOrDefault();
        if (latest is null || latest.Id != record.Id)
            throw new AccountingException(ErrorCode.InvalidState, "Only the most recent period close can be reopened.");
        using (PeriodLock.SuspendInternal(_book))
        {
            foreach (var id in record.ClosingTransactionIds)
                _book.FindTransaction(id)?.Delete(overrideReadOnly: true);
        }
        if (record.Locked) PeriodLock.SetLockDate(_book, record.PreviousLockDate);
        _book.Collection<PeriodCloseRecord>().Remove(record.Id);
        _book.Journal.RecordEvent("reconciliation.period.reopened", $"Reopened period '{record.Title}' ({ReconciliationService.Iso(record.ClosingDate)}).", record.Id);
    }

    /// <summary>The default closing target "Equity:Retained Earnings", created (with its parent) when missing.</summary>
    public Account GetOrCreateRetainedEarnings()
    {
        var currency = _book.DefaultCurrency;
        var equity = _book.Root.Children.FirstOrDefault(a => a.Type == AccountType.Equity && a.Name == "Equity")
                     ?? _book.Root.Children.FirstOrDefault(a => a.Type == AccountType.Equity)
                     ?? _book.CreateAccount("Equity", AccountType.Equity, currency);
        return equity.SelfAndDescendants().FirstOrDefault(a => a.Type == AccountType.Equity && a.Name == "Retained Earnings")
               ?? _book.CreateAccount("Retained Earnings", AccountType.Equity, currency, equity);
    }
}
