using AccountingSoftware.Core;

namespace AccountingSoftware.Reconciliation;

/// <summary>
/// The reconcile bookkeeping stored per account (in the account's slot bag under the keys of
/// <see cref="WellKnownSlots"/>, so other modules can read it without referencing this module).
/// All balances are in raw sign (positive = debit).
/// </summary>
/// <param name="LastDate">Statement date of the last finished reconciliation.</param>
/// <param name="LastBalance">Ending balance of the last finished reconciliation.</param>
/// <param name="PostponeDate">Statement date of a postponed session.</param>
/// <param name="PostponeBalance">Ending balance of a postponed session.</param>
/// <param name="IncludeChildren">Reconcile the account together with its sub-accounts.</param>
/// <param name="IntervalMonths">Months between the last two statements (default 1).</param>
/// <param name="IntervalDays">Days between the last two statements (used when months is 0).</param>
/// <param name="AutoInterest">Offer the interest/charge entry automatically when a reconciliation starts.</param>
public sealed record StatementInfo(DateOnly? LastDate, Rational? LastBalance, DateOnly? PostponeDate, Rational? PostponeBalance,
    bool IncludeChildren, int IntervalMonths, int IntervalDays, bool AutoInterest)
{
    /// <summary>True when a postponed session is pending.</summary>
    public bool HasPostponed => PostponeDate is not null;
}

/// <summary>Reads and writes <see cref="StatementInfo"/> on accounts.</summary>
public static class StatementInfoStore
{
    /// <summary>Reads the statement info of an account (defaults: interval 1 month, everything else unset).</summary>
    public static StatementInfo Read(Account account)
    {
        ArgumentNullException.ThrowIfNull(account);
        var s = account.Slots;
        bool hasInterval = s.Contains(WellKnownSlots.ReconcileIntervalMonths) || s.Contains(WellKnownSlots.ReconcileIntervalDays);
        return new StatementInfo(
            s.Get<DateOnly?>(WellKnownSlots.ReconcileLastDate),
            s.Get<Rational?>(WellKnownSlots.ReconcileLastBalance),
            s.Get<DateOnly?>(WellKnownSlots.ReconcilePostponeDate),
            s.Get<Rational?>(WellKnownSlots.ReconcilePostponeBalance),
            s.Get<bool>(WellKnownSlots.ReconcileIncludeChildren),
            hasInterval ? s.Get<int>(WellKnownSlots.ReconcileIntervalMonths) : 1,
            hasInterval ? s.Get<int>(WellKnownSlots.ReconcileIntervalDays) : 0,
            s.Get<bool>(ReconciliationModule.Slots.AutoInterest));
    }

    /// <summary>Sets the statement date and ending balance of the last finished reconciliation.</summary>
    public static void SetLast(Account account, DateOnly? date, Rational? balance)
    {
        SetOrRemove(account, WellKnownSlots.ReconcileLastDate, date);
        SetOrRemove(account, WellKnownSlots.ReconcileLastBalance, balance);
    }

    /// <summary>Stores (or with nulls clears) the postponed statement date and ending balance.</summary>
    public static void SetPostponed(Account account, DateOnly? date, Rational? balance)
    {
        SetOrRemove(account, WellKnownSlots.ReconcilePostponeDate, date);
        SetOrRemove(account, WellKnownSlots.ReconcilePostponeBalance, balance);
    }

    /// <summary>Sets the include-sub-accounts flag.</summary>
    public static void SetIncludeChildren(Account account, bool include)
    {
        if (include) account.Slots.Set(WellKnownSlots.ReconcileIncludeChildren, true);
        else account.Slots.Remove(WellKnownSlots.ReconcileIncludeChildren);
    }

    /// <summary>Sets the statement interval. Both parts must be non-negative.</summary>
    /// <exception cref="AccountingException">A negative part.</exception>
    public static void SetInterval(Account account, int months, int days)
    {
        if (months < 0 || days < 0) throw new AccountingException(ErrorCode.InvalidArgument, "The statement interval must not be negative.");
        account.Slots.Set(WellKnownSlots.ReconcileIntervalMonths, months);
        account.Slots.Set(WellKnownSlots.ReconcileIntervalDays, days);
    }

    /// <summary>Sets the auto-interest flag.</summary>
    public static void SetAutoInterest(Account account, bool auto)
    {
        if (auto) account.Slots.Set(ReconciliationModule.Slots.AutoInterest, true);
        else account.Slots.Remove(ReconciliationModule.Slots.AutoInterest);
    }

    private static void SetOrRemove<T>(Account account, string key, T? value) where T : struct
    {
        if (value is { } v) account.Slots.Set(key, v); else account.Slots.Remove(key);
    }
}

/// <summary>Reconcile preferences. Stored in the book (slot <see cref="ReconciliationModule.Slots.Preferences"/>).</summary>
public sealed record ReconcilePreferences
{
    /// <summary>Always propose today as the statement date instead of last date + interval.</summary>
    public bool AlwaysReconcileToToday { get; init; }
    /// <summary>Pre-mark splits that are already cleared and dated on or before the statement date (default on).</summary>
    public bool CheckCleared { get; init; } = true;
    /// <summary>After finishing a credit-card reconciliation with money owed, suggest a payment transfer.</summary>
    public bool AutoCreditCardPayment { get; init; } = true;
    /// <summary>Compute the auto-clear suggestion inside reconcile sessions.</summary>
    public bool EnableAutoClear { get; init; } = true;

    /// <summary>Loads the preferences of a book (defaults when never saved).</summary>
    public static ReconcilePreferences Load(Book book) =>
        book.Slots.Get<ReconcilePreferences>(ReconciliationModule.Slots.Preferences) ?? new ReconcilePreferences();

    /// <summary>Saves the preferences into the book.</summary>
    public void Save(Book book) => book.Slots.Set(ReconciliationModule.Slots.Preferences, this);
}

/// <summary>What a history entry records.</summary>
public enum ReconcileHistoryKind
{
    /// <summary>A finished reconciliation.</summary>
    Finished,
    /// <summary>A postponed session.</summary>
    Postponed,
    /// <summary>A finished reconciliation that was undone later.</summary>
    Undone,
}

/// <summary>
/// One line of an account's reconcile history: who finished (or postponed) which statement, with which balances
/// and which splits. Persisted with the book (discriminator <c>reconciliation.history</c>).
/// <see cref="ModuleEntity.EnteredBy"/>/<see cref="ModuleEntity.EnteredAt"/> say who did it and when.
/// </summary>
public sealed class ReconcileHistoryEntry : ModuleEntity
{
    /// <summary>The reconciled account.</summary>
    public Guid AccountId { get; set; }
    /// <summary>Finished, postponed or undone.</summary>
    public ReconcileHistoryKind Kind { get; set; }
    /// <summary>Statement date.</summary>
    public DateOnly StatementDate { get; set; }
    /// <summary>Reconciled balance before the session (raw sign).</summary>
    public Rational StartingBalance { get; set; }
    /// <summary>Statement ending balance (raw sign).</summary>
    public Rational EndingBalance { get; set; }
    /// <summary>Ending minus reconciled at the time of the action (zero for a balanced finish).</summary>
    public Rational Difference { get; set; }
    /// <summary>Sub-accounts were included.</summary>
    public bool IncludedChildren { get; set; }
    /// <summary>Ids of the splits that were marked (set to reconciled on finish, to cleared on postpone).</summary>
    public List<Guid> SplitIds { get; set; } = new();
    /// <summary>For each marked split, the reconcile state it had before a finish (parallel to <see cref="SplitIds"/>).</summary>
    public List<ReconcileState> PreviousStates { get; set; } = new();
    /// <summary>The account's last statement date before this entry (restored by an undo).</summary>
    public DateOnly? PreviousLastDate { get; set; }
    /// <summary>The account's last statement balance before this entry (restored by an undo).</summary>
    public Rational? PreviousLastBalance { get; set; }
    /// <summary>Statement interval (months) before this entry.</summary>
    public int PreviousIntervalMonths { get; set; } = 1;
    /// <summary>Statement interval (days) before this entry.</summary>
    public int PreviousIntervalDays { get; set; }
}
