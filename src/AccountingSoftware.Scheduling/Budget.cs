using System.Text.Json.Serialization;
using AccountingSoftware.Core;

namespace AccountingSoftware.Scheduling;

/// <summary>Persisted cell of a budget: the amount and/or note of one account in one period.</summary>
public sealed class BudgetEntry
{
    /// <summary>Account id.</summary>
    public Guid AccountId { get; set; }

    /// <summary>Zero-based period.</summary>
    public int Period { get; set; }

    /// <summary>Budgeted amount in the account's commodity, natural sign (income negative); null = not set.</summary>
    public Rational? Value { get; set; }

    /// <summary>Note; null = none.</summary>
    public string? Note { get; set; }
}

/// <summary>
/// A budget: a number of periods defined by one recurrence, and per account and period an optional amount and
/// an optional note. Amounts are in the account's commodity and in natural debit/credit sign (expenses positive,
/// income negative). An amount on a parent account includes its sub-accounts.
/// Stored in <c>book.Collection&lt;Budget&gt;()</c> (discriminator <c>sched.budget</c>). The mutators here only
/// change the object; go through <see cref="BudgetService"/> (or call <see cref="BudgetService.Update"/>
/// afterwards) so the change is stamped and the book marked dirty.
/// </summary>
public sealed class Budget : ModuleEntity
{
    /// <summary>Largest number of periods a budget may have.</summary>
    public const int MaxPeriods = 999;

    private readonly Dictionary<(Guid Account, int Period), BudgetEntry> _cells = new();
    private Recurrence _recurrence = Recurrence.Create(1, PeriodType.Month, new DateOnly(2000, 1, 1));
    private int _numPeriods = 12;
    private DateOnly[]? _starts;      // period start dates, one more than the number of periods

    /// <summary>Name.</summary>
    public string Name { get; set; } = "Unnamed Budget";

    /// <summary>Description.</summary>
    public string Description { get; set; } = "";

    /// <summary>
    /// The recurrence defining the periods: period n starts on the n-th instance and ends the day before the next.
    /// <see cref="BudgetService.Create"/> defaults it to monthly from the first day of the current month.
    /// </summary>
    /// <exception cref="AccountingException">A one-time recurrence.</exception>
    public Recurrence Recurrence
    {
        get => _recurrence;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value.Period == PeriodType.Once) throw new AccountingException(ErrorCode.InvalidArgument, "A budget needs a repeating period.");
            _recurrence = value.Normalize();
            _starts = null;
        }
    }

    /// <summary>Number of periods (1 to <see cref="MaxPeriods"/>). Shrinking drops the amounts and notes of the removed periods.</summary>
    public int NumPeriods
    {
        get => _numPeriods;
        set
        {
            if (value < 1 || value > MaxPeriods)
                throw new AccountingException(ErrorCode.InvalidArgument, $"The number of budget periods must be between 1 and {MaxPeriods}.");
            _numPeriods = value;
            _starts = null;
            foreach (var key in _cells.Keys.Where(k => k.Period >= value).ToList()) _cells.Remove(key);
        }
    }

    /// <summary>All set amounts and notes (the persisted form), ordered by account and period.</summary>
    public List<BudgetEntry> Entries
    {
        get => _cells.Values.OrderBy(e => e.AccountId).ThenBy(e => e.Period).ToList();
        set
        {
            _cells.Clear();
            foreach (var e in value ?? new())
                if (e.Period >= 0 && e.Period < _numPeriods && (e.Value is not null || !string.IsNullOrEmpty(e.Note)))
                    _cells[(e.AccountId, e.Period)] = new BudgetEntry { AccountId = e.AccountId, Period = e.Period, Value = e.Value, Note = string.IsNullOrEmpty(e.Note) ? null : e.Note };
        }
    }

    private void CheckPeriod(int period)
    {
        if (period < 0 || period >= _numPeriods)
            throw new AccountingException(ErrorCode.InvalidArgument, $"Period {period} is outside the budget (0 to {_numPeriods - 1}).");
    }

    private BudgetEntry Cell(Guid accountId, int period)
    {
        if (!_cells.TryGetValue((accountId, period), out var e))
            _cells[(accountId, period)] = e = new BudgetEntry { AccountId = accountId, Period = period };
        return e;
    }

    private void Prune(Guid accountId, int period)
    {
        if (_cells.TryGetValue((accountId, period), out var e) && e.Value is null && e.Note is null) _cells.Remove((accountId, period));
    }

    /// <summary>True when an amount is set for the account and period.</summary>
    public bool IsValueSet(Guid accountId, int period) => _cells.TryGetValue((accountId, period), out var e) && e.Value is not null;

    /// <summary>The amount, or null when not set.</summary>
    public Rational? GetValueOrNull(Guid accountId, int period) => _cells.TryGetValue((accountId, period), out var e) ? e.Value : null;

    /// <summary>The amount; zero when not set (use <see cref="IsValueSet"/> to tell the difference).</summary>
    public Rational GetValue(Guid accountId, int period) => GetValueOrNull(accountId, period) ?? Rational.Zero;

    /// <summary>Sets (or with null unsets) the amount of an account in a period.</summary>
    /// <exception cref="AccountingException">The period is outside the budget.</exception>
    public void SetValue(Guid accountId, int period, Rational? value)
    {
        CheckPeriod(period);
        if (value is null)
        {
            if (_cells.TryGetValue((accountId, period), out var e)) { e.Value = null; Prune(accountId, period); }
            return;
        }
        Cell(accountId, period).Value = value;
    }

    /// <summary>The note of an account in a period, or null.</summary>
    public string? GetNote(Guid accountId, int period) => _cells.TryGetValue((accountId, period), out var e) ? e.Note : null;

    /// <summary>Sets the note (null or empty clears it). Notes are independent of amounts.</summary>
    public void SetNote(Guid accountId, int period, string? note)
    {
        CheckPeriod(period);
        if (string.IsNullOrEmpty(note))
        {
            if (_cells.TryGetValue((accountId, period), out var e)) { e.Note = null; Prune(accountId, period); }
            return;
        }
        Cell(accountId, period).Note = note;
    }

    /// <summary>Ids of the accounts having at least one amount or note.</summary>
    [JsonIgnore]
    public IReadOnlyCollection<Guid> AccountIds => _cells.Keys.Select(k => k.Account).Distinct().ToList();

    /// <summary>Removes every amount and note of an account. Returns true when something was removed.</summary>
    public bool RemoveAccount(Guid accountId)
    {
        var keys = _cells.Keys.Where(k => k.Account == accountId).ToList();
        foreach (var k in keys) _cells.Remove(k);
        return keys.Count > 0;
    }

    /// <summary>
    /// Moves the amounts and notes of one account onto another (used when accounts are merged): amounts are added
    /// when both have one, a note is moved only when the target has none.
    /// </summary>
    public bool MoveAccount(Guid fromAccountId, Guid toAccountId)
    {
        var keys = _cells.Keys.Where(k => k.Account == fromAccountId).ToList();
        foreach (var k in keys)
        {
            var source = _cells[k];
            _cells.Remove(k);
            var target = Cell(toAccountId, k.Period);
            if (source.Value is { } v) target.Value = target.Value is { } t ? (t + v).Reduce() : v;
            target.Note ??= source.Note;
        }
        return keys.Count > 0;
    }

    private DateOnly[] Starts()
    {
        if (_starts is not null) return _starts;
        var starts = new DateOnly[_numPeriods + 1];
        starts[0] = _recurrence.Start;
        for (int i = 1; i <= _numPeriods; i++)
            starts[i] = _recurrence.NextInstance(starts[i - 1]) ?? throw new AccountingException(ErrorCode.InvalidState, "The budget recurrence does not repeat.");
        return _starts = starts;
    }

    /// <summary>First day of a period.</summary>
    public DateOnly GetPeriodStart(int period) { CheckPeriod(period); return Starts()[period]; }

    /// <summary>Last day of a period (inclusive): the day before the next period starts.</summary>
    public DateOnly GetPeriodEnd(int period) { CheckPeriod(period); return Starts()[period + 1].AddDays(-1); }

    /// <summary>First and last day (inclusive) of a period.</summary>
    public (DateOnly Start, DateOnly End) GetPeriodBounds(int period) => (GetPeriodStart(period), GetPeriodEnd(period));

    /// <summary>The zero-based period containing a date, or null when the date is outside the budget.</summary>
    public int? FindPeriod(DateOnly date)
    {
        var starts = Starts();
        if (date < starts[0] || date >= starts[_numPeriods]) return null;
        int lo = 0, hi = _numPeriods - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (starts[mid] <= date) lo = mid; else hi = mid - 1;
        }
        return lo;
    }

    /// <summary>
    /// A copy with a new id: name, description, recurrence, number of periods and every set amount. Notes are not
    /// copied. The copy is not added to any book.
    /// </summary>
    public Budget Clone()
    {
        var copy = new Budget { Name = Name, Description = Description, NumPeriods = _numPeriods, Recurrence = _recurrence };
        foreach (var e in _cells.Values)
            if (e.Value is not null) copy.SetValue(e.AccountId, e.Period, e.Value);
        return copy;
    }

    /// <inheritdoc/>
    public override string ToString() => Name;
}
