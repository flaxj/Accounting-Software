namespace AccountingSoftware.Core;

/// <summary>
/// One leg of a transaction. <see cref="Amount"/> is in the account's commodity, <see cref="Value"/> in the
/// transaction currency. Positive = debit, negative = credit, for every account type.
/// Mutations require the parent transaction to be in an edit (see <see cref="Transaction.BeginEdit"/>).
/// </summary>
public sealed class Split : IEntity
{
    private Account? _account;
    private string _memo = "", _action = "";
    private Rational _amount, _value;
    private bool _stockSplit;
    private string? _onlineId;
    private Guid? _lotId;

    internal Split(Transaction transaction, Guid id)
    {
        Transaction = transaction; Id = id;
        Transaction.Book.HookSlots(Slots, this);
    }

    /// <inheritdoc/>
    public Guid Id { get; }
    /// <summary>The owning transaction.</summary>
    public Transaction Transaction { get; }
    /// <summary>
    /// Module data attached to this split. May be changed without an edit; every change on a committed transaction is
    /// journaled ("slots.changed") and raises <see cref="Book.SlotChanged"/>. Not copied by <see cref="Transaction.Reverse"/>.
    /// </summary>
    public SlotBag Slots { get; } = new();

    /// <summary>The account posted to; null for an orphan (assigned to "Orphan-CUR" at commit). Setting it re-rounds the amount to the account SCU.</summary>
    public Account? Account
    {
        get => _account;
        set
        {
            Transaction.RequireEditing();
            if (value is not null && (!ReferenceEquals(value.Book, Transaction.Book) || value.IsDeleted || value.IsRoot))
                throw new AccountingException(ErrorCode.InvalidArgument, "Split account must be a live, non-root account of the same book.");
            _account = value;
            _lotId = null;
            if (value is not null) _amount = _amount.ConvertTo(value.Scu, RoundingMode.HalfUp);
        }
    }

    /// <summary>Memo.</summary>
    public string Memo { get => _memo; set { Transaction.RequireEditing(); _memo = value ?? ""; } }
    /// <summary>Action, e.g. Buy / Sell / Div.</summary>
    public string Action { get => _action; set { Transaction.RequireEditing(); _action = value ?? ""; } }

    /// <summary>Quantity in the account commodity; stored rounded half-up to the account SCU (unrounded while no account is set).</summary>
    public Rational Amount
    {
        get => _amount;
        set { Transaction.RequireEditing(); _amount = _account is null ? value : value.ConvertTo(_account.Scu, RoundingMode.HalfUp); }
    }

    /// <summary>Value in the transaction currency; stored rounded half-up to the currency fraction.</summary>
    /// <exception cref="AccountingException">A non-zero value would round to zero.</exception>
    public Rational Value
    {
        get => _value;
        set
        {
            Transaction.RequireEditing();
            var rounded = value.ConvertTo(Transaction.Currency.Fraction, RoundingMode.HalfUp);
            if (rounded.IsZero && !value.IsZero)
                throw new AccountingException(ErrorCode.InvalidArgument, $"Value {value} rounds to zero in {Transaction.Currency.Mnemonic}.");
            _value = _stockSplit ? new Rational(0, Transaction.Currency.Fraction) : rounded;
        }
    }

    /// <summary>Reconcile state. Change with <see cref="SetReconcileState"/>.</summary>
    public ReconcileState ReconcileState { get; private set; } = ReconcileState.NotReconciled;
    /// <summary>Statement date at which the split was reconciled.</summary>
    public DateOnly? ReconciledDate { get; private set; }

    /// <summary>
    /// Sets the reconcile state (any transition is accepted). May be called outside an edit - the kernel then
    /// wraps it in its own attributed, journaled commit, and read-only rules do not block it.
    /// </summary>
    public void SetReconcileState(ReconcileState state, DateOnly? reconciledDate = null)
    {
        if (!Enum.IsDefined(state)) throw new AccountingException(ErrorCode.InvalidArgument, "Unknown reconcile state.");
        if (Transaction.IsEditing) { ReconcileState = state; ReconciledDate = reconciledDate ?? (state is ReconcileState.Reconciled or ReconcileState.Frozen ? ReconciledDate : null); return; }
        Transaction.SystemEdit("reconcile", () => { ReconcileState = state; ReconciledDate = reconciledDate ?? (state is ReconcileState.Reconciled or ReconcileState.Frozen ? ReconciledDate : null); }, TransactionOperation.Reconcile);
    }

    /// <summary>Marks a stock-split leg: its value is forced to zero and it rescales earlier adjusted amounts.</summary>
    public bool IsStockSplit
    {
        get => _stockSplit;
        set { Transaction.RequireEditing(); _stockSplit = value; if (value) _value = new Rational(0, Transaction.Currency.Fraction); }
    }

    /// <summary>
    /// Online-banking id used for import duplicate detection (see <see cref="Core.Account.FindSplitByOnlineId"/>).
    /// The setter needs an open edit; outside an edit use <see cref="SetOnlineId"/>.
    /// </summary>
    public string? OnlineId { get => _onlineId; set { Transaction.RequireEditing(); _onlineId = string.IsNullOrEmpty(value) ? null : value; } }
    /// <summary>
    /// Id of the <see cref="Lot"/> this split belongs to (see <see cref="Book.Lots"/>, <see cref="Book.SplitsInLot"/>).
    /// The kernel clears it when the split's account changes and does not copy it to reversals; affected lots are
    /// reported in <see cref="TransactionEventArgs.AffectedLotIds"/>. The setter needs an open edit; outside an edit
    /// use <see cref="SetLot"/>.
    /// </summary>
    public Guid? LotId { get => _lotId; set { Transaction.RequireEditing(); _lotId = value; } }

    /// <summary>
    /// Assigns the split to a lot (null = none). Outside an edit this is a metadata edit
    /// (<see cref="Transaction.EditMetadata"/>): journaled and attributed, allowed on read-only transactions,
    /// keeps the approval.
    /// </summary>
    public void SetLot(Guid? lotId)
    {
        if (_lotId == lotId) return;
        Transaction.EditMetadata("lot", _ => _lotId = lotId);
    }

    /// <summary>Sets the online-banking id. Outside an edit this is a metadata edit like <see cref="SetLot"/>.</summary>
    public void SetOnlineId(string? onlineId)
    {
        onlineId = string.IsNullOrEmpty(onlineId) ? null : onlineId;
        if (_onlineId == onlineId) return;
        Transaction.EditMetadata("online-id", _ => _onlineId = onlineId);
    }
    /// <summary>Amount before the transaction was voided.</summary>
    public Rational? VoidFormerAmount { get; private set; }
    /// <summary>Value before the transaction was voided.</summary>
    public Rational? VoidFormerValue { get; private set; }

    /// <summary>Value ÷ amount; zero when the amount is zero.</summary>
    public Rational SharePrice => _amount.IsZero ? Rational.Zero : (_value / _amount);

    /// <summary>Sets the amount, then value = amount × price (both rounded).</summary>
    public void SetSharePriceAndAmount(Rational price, Rational amount)
    {
        Amount = amount;
        SetValueLenient(_amount * price);
    }

    /// <summary>Sets value = amount × price. Ignored when price is zero.</summary>
    public void SetSharePrice(Rational price)
    {
        Transaction.RequireEditing();
        if (price.IsZero) return;
        SetValueLenient(_amount * price);
    }

    /// <summary>
    /// Sets the value expressed in <paramref name="commodity"/>: if it is the transaction currency the value is set
    /// (and the amount too when the account uses the same commodity); if it is the account commodity only the amount.
    /// </summary>
    public void SetBaseValue(Rational value, Commodity commodity)
    {
        Transaction.RequireEditing();
        if (commodity.Equiv(Transaction.Currency))
        {
            SetValueLenient(value);
            if (_account?.Commodity is { } ac && ac.Equiv(commodity)) Amount = value;
        }
        else if (_account?.Commodity is { } ac2 && ac2.Equiv(commodity)) Amount = value;
        else throw new AccountingException(ErrorCode.InvalidArgument, $"{commodity.Mnemonic} is neither the transaction currency nor the account commodity.");
    }

    internal void SetValueLenient(Rational v) => _value = _stockSplit ? new Rational(0, Transaction.Currency.Fraction) : v.ConvertTo(Transaction.Currency.Fraction, RoundingMode.HalfUp);
    internal void SetAmountLenient(Rational a) => _amount = _account is null ? a : a.ConvertTo(_account.Scu, RoundingMode.HalfUp);
    internal void RerollValueFraction() => _value = _value.ConvertTo(Transaction.Currency.Fraction, RoundingMode.HalfUp);

    /// <summary>
    /// The single other split of the transaction, ignoring trading-account splits; null when there is not exactly one.
    /// </summary>
    public Split? OtherSplit()
    {
        Split? other = null;
        foreach (var s in Transaction.Splits)
        {
            if (ReferenceEquals(s, this) || s.Account?.Type == AccountType.Trading) continue;
            if (other is not null) return null;
            other = s;
        }
        return other;
    }

    /// <summary>
    /// This split's amount expressed in <paramref name="target"/>'s commodity: the amount itself when the commodities
    /// match; the negated other amount in a balanced two-split transaction; else value × conversion rate.
    /// </summary>
    public Rational ConvertAmountTo(Account target)
    {
        if (_account?.Commodity is { } ac && target.Commodity is { } tc && ac.Equiv(tc)) return _amount;
        if (Transaction.Splits.Count == 2 && Transaction.IsBalanced && OtherSplit() is { } o && ReferenceEquals(o.Account, target)) return o.Amount.Negate();
        var rate = Transaction.GetConversionRate(target);
        return (_value * rate).ConvertTo(target.Scu, RoundingMode.HalfUp);
    }

    /// <summary>Account balance up to and including this split (valid after reading <see cref="Core.Account.Splits"/> or a balance).</summary>
    public Rational RunningBalance { get; internal set; }
    /// <summary>Running cleared balance.</summary>
    public Rational RunningClearedBalance { get; internal set; }
    /// <summary>Running reconciled balance.</summary>
    public Rational RunningReconciledBalance { get; internal set; }
    /// <summary>Running balance excluding closing transactions.</summary>
    public Rational RunningNoClosingBalance { get; internal set; }
    /// <summary>Amount rescaled by all later stock splits in the account.</summary>
    public Rational AdjustedAmount { get; internal set; }

    // ---- internal state plumbing -----------------------------------------------------------

    internal readonly record struct State(Account? Account, string Memo, string Action, ReconcileState Reconcile, DateOnly? ReconciledDate,
        Rational Amount, Rational Value, bool StockSplit, string? OnlineId, Guid? LotId, Rational? FormerAmount, Rational? FormerValue, Dictionary<string, string> Slots);

    internal State Capture() => new(_account, _memo, _action, ReconcileState, ReconciledDate, _amount, _value, _stockSplit, _onlineId, _lotId, VoidFormerAmount, VoidFormerValue, Slots.CopyRaw());

    internal void Restore(State s, bool restoreSlots = true)
    {
        _account = s.Account; _memo = s.Memo; _action = s.Action; ReconcileState = s.Reconcile; ReconciledDate = s.ReconciledDate;
        _amount = s.Amount; _value = s.Value; _stockSplit = s.StockSplit; _onlineId = s.OnlineId; _lotId = s.LotId;
        VoidFormerAmount = s.FormerAmount; VoidFormerValue = s.FormerValue;
        if (restoreSlots) Slots.RestoreRaw(s.Slots);
    }

    internal void SetAccountRaw(Account? a) => _account = a;

    // ---- committed view: the state at BeginEdit while the transaction has an open edit, else the live state ----

    internal Rational CommittedAmount => Transaction.TryGetCommittedState(this, out var st) ? st.Amount : _amount;
    internal ReconcileState CommittedReconcile => Transaction.TryGetCommittedState(this, out var st) ? st.Reconcile : ReconcileState;
    internal bool CommittedStockSplit => Transaction.TryGetCommittedState(this, out var st) ? st.StockSplit : _stockSplit;
    internal Guid? CommittedLotId => Transaction.TryGetCommittedState(this, out var st) ? st.LotId : _lotId;
    internal string? CommittedOnlineId => Transaction.TryGetCommittedState(this, out var st) ? st.OnlineId : _onlineId;

    private static readonly Dictionary<string, string> NoSlots = new();
    /// <summary>Committed (or, without an open edit, live) state for ordering; the slot dictionary is not meaningful.</summary>
    internal State CommittedOrLiveState() => Transaction.TryGetCommittedState(this, out var st) ? st
        : new State(_account, _memo, _action, ReconcileState, ReconciledDate, _amount, _value, _stockSplit, _onlineId, _lotId, VoidFormerAmount, VoidFormerValue, NoSlots);

    internal void VoidInternal()
    {
        VoidFormerAmount = _amount; VoidFormerValue = _value;
        _amount = new Rational(0, _amount.Denominator); _value = new Rational(0, _value.Denominator);
        ReconcileState = ReconcileState.Voided;
    }

    internal void UnvoidInternal()
    {
        if (VoidFormerAmount is { } a) _amount = a;
        if (VoidFormerValue is { } v) _value = v;
        VoidFormerAmount = null; VoidFormerValue = null;
        ReconcileState = ReconcileState.NotReconciled; ReconciledDate = null;
    }

    /// <inheritdoc/>
    public override string ToString() => $"{_account?.FullName ?? "(orphan)"} {_amount} / {_value}";
}
