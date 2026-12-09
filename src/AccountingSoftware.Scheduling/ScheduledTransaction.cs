using System.Text.Json.Serialization;
using AccountingSoftware.Core;

namespace AccountingSoftware.Scheduling;

/// <summary>How a scheduled transaction ends.</summary>
public enum SxEndType
{
    /// <summary>Runs forever.</summary>
    Never,
    /// <summary>Last occurrence on or before an end date.</summary>
    OnDate,
    /// <summary>Stops after a number of occurrences.</summary>
    AfterOccurrences,
}

/// <summary>Quick frequency choices when making a scheduled transaction from an existing transaction.</summary>
public enum QuickFrequency
{
    /// <summary>Every day.</summary>
    Daily,
    /// <summary>Every week.</summary>
    Weekly,
    /// <summary>Every two weeks.</summary>
    BiWeekly,
    /// <summary>Every month.</summary>
    Monthly,
    /// <summary>Every three months.</summary>
    Quarterly,
    /// <summary>Every twelve months.</summary>
    Annually,
}

/// <summary>
/// Position of a scheduled transaction in its sequence: the date of the last processed occurrence, the
/// occurrences still remaining (only meaningful with an occurrence cap) and the running instance number.
/// Used to walk future occurrences without touching the scheduled transaction, and stored for each postponed
/// instance.
/// </summary>
public sealed record SxTemporalState(DateOnly? LastDate, int OccurrencesRemaining, int InstanceNumber);

/// <summary>One split of a template transaction.</summary>
public sealed class TemplateSplit
{
    /// <summary>Id of the real account the generated split posts to.</summary>
    public Guid AccountId { get; set; }

    /// <summary>Memo copied to the generated split.</summary>
    public string Memo { get; set; } = "";

    /// <summary>Action copied to the generated split.</summary>
    public string Action { get; set; } = "";

    /// <summary>Formula for the debit amount (may be empty).</summary>
    public string DebitFormula { get; set; } = "";

    /// <summary>Formula for the credit amount (may be empty).</summary>
    public string CreditFormula { get; set; } = "";

    /// <summary>True when both formulas are empty: such a split is ignored when finding commodities and variables.</summary>
    [JsonIgnore]
    public bool IsMarker => string.IsNullOrWhiteSpace(DebitFormula) && string.IsNullOrWhiteSpace(CreditFormula);

    /// <summary>Creates a debit template split.</summary>
    public static TemplateSplit Debit(Account account, string formula, string memo = "") =>
        new() { AccountId = account.Id, DebitFormula = formula, Memo = memo };

    /// <summary>Creates a credit template split.</summary>
    public static TemplateSplit Credit(Account account, string formula, string memo = "") =>
        new() { AccountId = account.Id, CreditFormula = formula, Memo = memo };
}

/// <summary>A template from which one real transaction is created per instance.</summary>
public sealed class TemplateTransaction
{
    /// <summary>Description of the generated transaction.</summary>
    public string Description { get; set; } = "";

    /// <summary>Number of the generated transaction.</summary>
    public string Num { get; set; } = "";

    /// <summary>Notes of the generated transaction.</summary>
    public string? Notes { get; set; }

    /// <summary>
    /// Unique name (<c>NAMESPACE::MNEMONIC</c>) of the preferred transaction currency; null or empty means the
    /// book's default currency. The currency actually used is decided when an instance is created.
    /// </summary>
    public string? Currency { get; set; }

    /// <summary>The template splits.</summary>
    public List<TemplateSplit> Splits { get; set; } = new();

    /// <summary>Adds a debit split and returns this template (fluent).</summary>
    public TemplateTransaction Debit(Account account, string formula, string memo = "")
    {
        Splits.Add(TemplateSplit.Debit(account, formula, memo));
        return this;
    }

    /// <summary>Adds a credit split and returns this template (fluent).</summary>
    public TemplateTransaction Credit(Account account, string formula, string memo = "")
    {
        Splits.Add(TemplateSplit.Credit(account, formula, memo));
        return this;
    }
}

/// <summary>
/// A scheduled transaction: a composite schedule, one or more template transactions and the bookkeeping of
/// which occurrences have been processed. Stored in <c>book.Collection&lt;ScheduledTransaction&gt;()</c>
/// (discriminator <c>sched.sx</c>); after changing properties call
/// <see cref="ScheduledTransactionService.Update"/> so the change is stamped and the book marked dirty.
/// </summary>
public sealed class ScheduledTransaction : ModuleEntity
{
    private DateOnly? _endDate;
    private int _total, _remaining;
    private int _advanceCreate, _advanceRemind;
    private List<SxTemporalState> _deferred = new();

    /// <summary>User-visible name.</summary>
    public string Name { get; set; } = "";

    /// <summary>Composite schedule; the next occurrence is the earliest next of all members. Empty = never fires.</summary>
    public List<Recurrence> Schedule { get; set; } = new();

    /// <summary>First date the scheduled transaction may fire (null = no lower bound).</summary>
    public DateOnly? StartDate { get; set; }

    /// <summary>
    /// Last date the scheduled transaction may fire; null = forever. The setter does not validate (start and end
    /// may be edited in any order, and the book file must always load): an end date before <see cref="StartDate"/>
    /// is rejected by <see cref="EndOnDate"/> and by <see cref="ScheduledTransactionService.Add"/> /
    /// <see cref="ScheduledTransactionService.Update"/>, and reported by <see cref="ScheduledTransactionService.Validate"/>.
    /// </summary>
    public DateOnly? EndDate
    {
        get => _endDate;
        set => _endDate = value;
    }

    /// <summary>Date of the last processed occurrence; null = never occurred.</summary>
    public DateOnly? LastOccurrence { get; set; }

    /// <summary>Total-occurrence cap; 0 = no limit. Setting it also resets <see cref="RemainingOccurrences"/> to the same number.</summary>
    public int TotalOccurrences
    {
        get => _total;
        set
        {
            if (value < 0) throw new AccountingException(ErrorCode.InvalidArgument, "The number of occurrences must not be negative.");
            _total = value;
            _remaining = value;
        }
    }

    /// <summary>Occurrences remaining as of <see cref="LastOccurrence"/>.</summary>
    /// <exception cref="AccountingException">More than <see cref="TotalOccurrences"/>, or negative.</exception>
    public int RemainingOccurrences
    {
        get => _remaining;
        set
        {
            if (value < 0 || value > _total)
                throw new AccountingException(ErrorCode.InvalidArgument, "Remaining occurrences must be between 0 and the total number of occurrences.");
            _remaining = value;
        }
    }

    /// <summary>Running instance counter; available to formulas as the variable <c>i</c>.</summary>
    public int InstanceCount { get; set; }

    /// <summary>Disabled scheduled transactions generate no instances in the normal run.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Create transactions without user confirmation.</summary>
    public bool AutoCreate { get; set; }

    /// <summary>Tell the user about automatically created transactions (only meaningful with <see cref="AutoCreate"/>).</summary>
    public bool AutoCreateNotify { get; set; }

    /// <summary>Create this many days before the due date.</summary>
    public int AdvanceCreateDays
    {
        get => _advanceCreate;
        set => _advanceCreate = value >= 0 ? value : throw new AccountingException(ErrorCode.InvalidArgument, "Advance-create days must not be negative.");
    }

    /// <summary>Show reminders this many further days ahead.</summary>
    public int AdvanceRemindDays
    {
        get => _advanceRemind;
        set => _advanceRemind = value >= 0 ? value : throw new AccountingException(ErrorCode.InvalidArgument, "Advance-remind days must not be negative.");
    }

    /// <summary>Template transactions; each instance creates one real transaction per template.</summary>
    public List<TemplateTransaction> Templates { get; set; } = new();

    /// <summary>Postponed instances (the state before each of them), sorted by date. Use <see cref="AddDeferred"/> / <see cref="RemoveDeferred"/>.</summary>
    public List<SxTemporalState> Deferred
    {
        get => _deferred;
        set => _deferred = (value ?? new()).OrderBy(s => s.LastDate ?? DateOnly.MinValue).ToList();
    }

    /// <summary>How the schedule ends, derived from <see cref="EndDate"/> and <see cref="TotalOccurrences"/> (the end date wins).</summary>
    [JsonIgnore]
    public SxEndType EndType => _endDate is not null ? SxEndType.OnDate : _total > 0 ? SxEndType.AfterOccurrences : SxEndType.Never;

    /// <summary>Makes the schedule run forever (clears the end date and the occurrence cap).</summary>
    public void EndNever() { _endDate = null; _total = 0; _remaining = 0; }

    /// <summary>Ends the schedule on a date (clears the occurrence cap).</summary>
    /// <exception cref="AccountingException">A date earlier than <see cref="StartDate"/>.</exception>
    public void EndOnDate(DateOnly date)
    {
        if (StartDate is { } s && date < s)
            throw new AccountingException(ErrorCode.InvalidArgument, "The end date must not be before the start date.");
        _endDate = date;
        _total = 0;
        _remaining = 0;
    }

    /// <summary>Ends the schedule after a number of occurrences (clears the end date).</summary>
    /// <param name="total">Total occurrences, greater than zero.</param>
    /// <param name="remaining">Occurrences still to come; defaults to <paramref name="total"/>.</param>
    public void EndAfter(int total, int? remaining = null)
    {
        if (total <= 0) throw new AccountingException(ErrorCode.InvalidArgument, "The number of occurrences must be greater than zero.");
        if (remaining is { } r && (r < 0 || r > total))
            throw new AccountingException(ErrorCode.InvalidArgument, "Remaining occurrences must be between 0 and the total number of occurrences.");
        _endDate = null;
        _total = total;
        _remaining = remaining ?? total;
    }

    /// <summary>Compact text of the schedule, e.g. "Monthly: 15".</summary>
    [JsonIgnore]
    public string ScheduleSummary => Recurrence.ToCompactString(Schedule);

    /// <summary>A snapshot of the current sequence position.</summary>
    public SxTemporalState CreateTemporalState() => new(LastOccurrence, _remaining, InstanceCount);

    /// <summary>
    /// The next occurrence after the given state (or after the current position when <paramref name="state"/> is
    /// null); null when the schedule is finished, empty or exhausted. A scheduled transaction starting today fires today.
    /// When the start date is a Saturday or Sunday and a recurrence moves weekend dates back, the first occurrence
    /// is the Friday before the start date.
    /// </summary>
    public DateOnly? GetNextInstance(SxTemporalState? state = null)
    {
        var next = NextUnbounded(state is not null ? state.LastDate : LastOccurrence);
        if (next is null) return null;
        if (_endDate is { } end)
        {
            if (next > end) return null;
        }
        else if (_total > 0 && (state?.OccurrencesRemaining ?? _remaining) == 0) return null;
        return next;
    }

    /// <summary>
    /// The occurrence following <paramref name="prev"/> (null = nothing processed yet), honouring the start date
    /// but neither the end date nor the occurrence cap.
    /// </summary>
    internal DateOnly? NextUnbounded(DateOnly? prev)
    {
        if (StartDate is { } start && (prev is null || prev < start))
        {
            var next = Recurrence.NextInstance(Schedule, start == DateOnly.MinValue ? start : start.AddDays(-1));
            // an occurrence on the weekend at the start date that is pulled back to the Friday before it
            foreach (var r in Schedule)
                if (r.BackAdjustedBefore(start) is { } early && (prev is null || early > prev) && (next is null || early < next))
                    next = early;
            return next;
        }
        return Recurrence.NextInstance(Schedule, prev ?? DateOnly.MinValue);
    }

    /// <summary>The state after the next occurrence following <paramref name="state"/>; unchanged date when there is none.</summary>
    public SxTemporalState Advance(SxTemporalState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var next = GetNextInstance(state);
        int remaining = _total > 0 && state.OccurrencesRemaining > 0 ? state.OccurrencesRemaining - 1 : state.OccurrencesRemaining;
        return new SxTemporalState(next ?? state.LastDate, remaining, state.InstanceNumber + 1);
    }

    /// <summary>Adds a postponed instance (kept sorted by date).</summary>
    public void AddDeferred(SxTemporalState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        _deferred.Add(state);
        _deferred = _deferred.OrderBy(s => s.LastDate ?? DateOnly.MinValue).ToList();
    }

    /// <summary>Removes a postponed instance, matching by date. Returns false when there was none.</summary>
    public bool RemoveDeferred(SxTemporalState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        int i = _deferred.FindIndex(s => s.LastDate == state.LastDate);
        if (i < 0) return false;
        _deferred.RemoveAt(i);
        return true;
    }

    /// <summary>
    /// Future occurrences (from the current position) dated within [<paramref name="from"/>, <paramref name="to"/>],
    /// respecting the end date and the remaining occurrences.
    /// </summary>
    public IReadOnlyList<DateOnly> GetOccurrences(DateOnly from, DateOnly to)
    {
        var result = new List<DateOnly>();
        var state = CreateTemporalState();
        while (GetNextInstance(state) is { } date && date <= to)
        {
            if (date >= from) result.Add(date);
            state = Advance(state);
        }
        return result;
    }

    /// <summary>Number of future occurrences within the date range (see <see cref="GetOccurrences"/>).</summary>
    public int CountOccurrences(DateOnly from, DateOnly to) => GetOccurrences(from, to).Count;

    /// <summary>True when a template split posts to the given account.</summary>
    public bool ReferencesAccount(Guid accountId) => Templates.Any(t => t.Splits.Any(s => s.AccountId == accountId));

    /// <inheritdoc/>
    public override string ToString() => $"{Name} ({ScheduleSummary})";
}
