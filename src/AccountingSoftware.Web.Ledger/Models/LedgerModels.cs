using System.Globalization;
using AccountingSoftware.Core;
using AccountingSoftware.Reconciliation;
using AccountingSoftware.Web.Shared.Services;

namespace AccountingSoftware.Web.Ledger;

/// <summary>One split line of a register row (view model, safe to keep outside the book gate).</summary>
public sealed record LineVm(Guid SplitId, Guid? AccountId, string Account, string Memo, string Action,
    Rational? Debit, Rational? Credit, Commodity? Commodity, ReconcileState State, Rational Value);

/// <summary>One register / journal row (view model).</summary>
public sealed class RowVm
{
    public Guid TxnId { get; init; }
    public Guid? SplitId { get; init; }
    public DateOnly Date { get; init; }
    public string Num { get; init; } = "";
    public string Description { get; init; } = "";
    public string Notes { get; init; } = "";
    public string Transfer { get; init; } = "";
    public Guid? TransferId { get; init; }
    public ReconcileState State { get; init; }
    public Rational? Debit { get; init; }
    public Rational? Credit { get; init; }
    public Rational? Balance { get; init; }
    public Commodity? Commodity { get; init; }
    public bool IsFuture { get; init; }
    public bool IsReadOnly { get; init; }
    public string? ReadOnlyReason { get; init; }
    public bool Voided { get; init; }
    public bool Closing { get; init; }
    public string? ApprovedBy { get; init; }
    public string EnteredBy { get; init; } = "";
    public int Documents { get; init; }
    public IReadOnlyList<LineVm> Lines { get; init; } = Array.Empty<LineVm>();
}

/// <summary>Editable split of a <see cref="TxnDraft"/>.</summary>
public sealed class SplitDraft
{
    public Guid Key { get; } = Guid.NewGuid();
    public Guid? SplitId { get; set; }
    public Guid? AccountId { get; set; }
    public string Memo { get; set; } = "";
    public string Action { get; set; } = "";
    /// <summary>Debit value in the transaction currency.</summary>
    public Rational? Debit { get; set; }
    /// <summary>Credit value in the transaction currency.</summary>
    public Rational? Credit { get; set; }
    /// <summary>Quantity in the account's commodity when it differs from the transaction currency.</summary>
    public Rational? Quantity { get; set; }
    /// <summary>The quantity is negative. Only used when the value is zero (stock-split and zero-cost legs); otherwise the sign follows the value.</summary>
    public bool QuantityNegative { get; set; }
    /// <summary>Transaction-currency units per one unit of the account's commodity.</summary>
    public Rational? Price { get; set; }
    public Commodity? Commodity { get; set; }
    public bool Foreign { get; set; }
    public ReconcileState State { get; set; } = ReconcileState.NotReconciled;

    public bool IsEmpty => AccountId is null && (Debit is null || Debit.Value.IsZero) && (Credit is null || Credit.Value.IsZero)
        && string.IsNullOrWhiteSpace(Memo);
    public Rational Value => (Debit ?? Rational.Zero) - (Credit ?? Rational.Zero);
}

/// <summary>Editable transaction (view model of the transaction editor).</summary>
public sealed class TxnDraft
{
    public Guid? Id { get; set; }
    public DateOnly? Date { get; set; }
    public string Num { get; set; } = "";
    public string Description { get; set; } = "";
    public string Notes { get; set; } = "";
    public string CurrencyName { get; set; } = "";
    public Commodity? Currency { get; set; }
    public List<SplitDraft> Splits { get; } = new();
    public List<string> Documents { get; } = new();
    public bool WasReadOnly { get; set; }
    public string? ReadOnlyReason { get; set; }

    public Rational Imbalance => Splits.Aggregate(Rational.Zero, (sum, s) => sum + s.Value);
    public Rational TotalDebit => Splits.Aggregate(Rational.Zero, (sum, s) => sum + (s.Debit ?? Rational.Zero));
    public Rational TotalCredit => Splits.Aggregate(Rational.Zero, (sum, s) => sum + (s.Credit ?? Rational.Zero));
}

/// <summary>
/// Amount boxes that currently hold invalid text. The shared AmountInput keeps its previous value while the text
/// is invalid, so a form must refuse to save as long as one of its boxes is listed here.
/// </summary>
public sealed class InvalidInputs
{
    private readonly HashSet<string> _keys = new(StringComparer.Ordinal);

    public const string Message = "Correct the highlighted amount first.";

    public bool Any => _keys.Count > 0;
    public void Set(string key, string? error) { if (error is null) _keys.Remove(key); else _keys.Add(key); }
    public void Clear() => _keys.Clear();
    public void RemovePrefix(string prefix) => _keys.RemoveWhere(k => k.StartsWith(prefix, StringComparison.Ordinal));
}

public sealed record SaveOptions(Guid? RegisterAccountId = null, bool Override = false, string OverrideReason = "",
    bool ConfirmReconciled = false, RebalanceChoice? Rebalance = null);

public enum SaveStatus { Saved, NeedsRebalance, NeedsReconcileConfirmation }

public sealed record SaveOutcome(SaveStatus Status, Guid? TransactionId = null, IReadOnlyList<RebalanceChoice>? Choices = null,
    RebalanceChoice Default = RebalanceChoice.AddAdjustingSplit, string? Message = null);

/// <summary>Mapping between engine objects and view models. Every method must be called inside the book gate.</summary>
public static class LedgerMaps
{
    public static string StateText(ReconcileState s) => s switch
    {
        ReconcileState.NotReconciled => "n", ReconcileState.Cleared => "c", ReconcileState.Reconciled => "y",
        ReconcileState.Frozen => "f", ReconcileState.Voided => "v", _ => "?",
    };

    public static string StateTitle(ReconcileState s) => s switch
    {
        ReconcileState.NotReconciled => "Not reconciled", ReconcileState.Cleared => "Cleared", ReconcileState.Reconciled => "Reconciled",
        ReconcileState.Frozen => "Frozen", ReconcileState.Voided => "Voided", _ => "",
    };

    public static string TypeName(AccountType t) => t switch
    {
        AccountType.Credit => "Credit card", AccountType.Mutual => "Mutual fund", AccountType.Receivable => "A/Receivable",
        AccountType.Payable => "A/Payable", _ => t.ToString(),
    };

    public static string Rate(Rational value, int maxPlaces = 6)
    {
        if (!value.TryToDecimal(maxPlaces, out var d)) d = Math.Round((decimal)value.ToDouble(), maxPlaces);
        return d.ToString("0.######", CultureInfo.InvariantCulture);
    }

    public static string Time(DateTimeOffset t) => t.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    public static LineVm Line(Split s) => new(s.Id, s.Account?.Id, s.Account?.FullName ?? "(no account)", s.Memo, s.Action,
        s.Amount.IsPositive ? s.Amount : null, s.Amount.IsNegative ? s.Amount.Abs() : null, s.Account?.Commodity, s.ReconcileState, s.Value);

    public static RowVm Row(RegisterRow r, Account? registerAccount, bool useRunning)
    {
        var t = r.Transaction;
        Rational? balance = null;
        if (registerAccount is not null)
            balance = useRunning ? (r.RunningBalance is { } rb ? registerAccount.ToDisplaySign(rb) : null) : r.BalanceDisplay;
        Rational? debit = r.Debit, credit = r.Credit;
        string transfer = r.Transfer;
        if (r.Split is null)
        {
            // journal and search rows have no anchoring split: show the transaction totals (in the transaction
            // currency) and the accounts, so that a collapsed row can be scanned
            var debits = t.Splits.Aggregate(Rational.Zero, (sum, s) => s.Value.IsPositive ? sum + s.Value : sum);
            var credits = t.Splits.Aggregate(Rational.Zero, (sum, s) => s.Value.IsNegative ? sum + s.Value.Abs() : sum);
            debit = debits.IsZero ? null : debits;
            credit = credits.IsZero ? null : credits;
            var accounts = t.Splits.Select(s => s.Account).Where(a => a is not null).Distinct().Select(a => a!.FullName).ToList();
            transfer = accounts.Count switch
            {
                0 => "",
                1 => accounts[0],
                2 => accounts[0] + " / " + accounts[1],
                _ => $"-- Split Transaction -- ({accounts.Count.ToString(CultureInfo.InvariantCulture)} accounts)",
            };
        }
        return new RowVm
        {
            TxnId = t.Id, SplitId = r.Split?.Id, Date = r.Date, Num = r.Num, Description = r.Description, Notes = t.Notes ?? "",
            Transfer = transfer, TransferId = r.TransferAccount?.Id, State = r.ReconcileState, Debit = debit, Credit = credit,
            Balance = balance, Commodity = registerAccount?.Commodity ?? t.Currency, IsFuture = r.IsFuture, IsReadOnly = r.IsReadOnly,
            ReadOnlyReason = r.ReadOnlyReason, Voided = t.IsVoided, Closing = t.IsClosing, ApprovedBy = t.ApprovedBy,
            EnteredBy = t.EnteredBy, Documents = t.DocumentReferences.Count, Lines = r.Lines.Select(l => Line(l.Split)).ToList(),
        };
    }

    public static IReadOnlyList<RowVm> Rows(RegisterView view, bool useRunning = false) =>
        view.Rows.Select(r => Row(r, view.Account, useRunning)).ToList();

    public static void Describe(Book book, TxnDraft draft, SplitDraft s)
    {
        var account = s.AccountId is { } id ? book.FindAccount(id) : null;
        s.Commodity = account?.Commodity;
        var currency = book.Commodities.LookupUnique(draft.CurrencyName) ?? book.DefaultCurrency;
        s.Foreign = account?.Commodity is { } c && !c.Equiv(currency);
        if (!s.Foreign) { s.Quantity = null; s.Price = null; s.QuantityNegative = false; }
        else if (s.Price is null && s.Quantity is null && account?.Commodity is { } ac && draft.Date is { } date)
        {
            var rate = book.Prices.GetRate(ac, currency, PriceLookup.NearestInTime, book.Clock.EndOfDay(date));
            if (rate.IsPositive) s.Price = rate.Round(6);
        }
    }

    public static TxnDraft NewDraft(Book book, Account? registerAccount, DateOnly? date = null)
    {
        var reg = new RegisterService(book);
        var currency = registerAccount?.Commodity is { IsCurrency: true } c ? c : book.DefaultCurrency;
        var draft = new TxnDraft
        {
            Date = date ?? (registerAccount is not null ? reg.DefaultEntryDate(registerAccount) : book.Clock.Today()),
            CurrencyName = currency.UniqueName, Currency = currency,
        };
        if (registerAccount is not null) draft.Splits.Add(new SplitDraft { AccountId = registerAccount.Id });
        draft.Splits.Add(new SplitDraft());
        if (registerAccount is null) draft.Splits.Add(new SplitDraft());
        foreach (var s in draft.Splits) Describe(book, draft, s);
        return draft;
    }

    private static SplitDraft FromSplit(Split s, bool keepId)
    {
        var amount = s.VoidFormerAmount ?? s.Amount;
        var value = s.VoidFormerValue ?? s.Value;
        bool foreign = s.Account?.Commodity is { } c && !c.Equiv(s.Transaction.Currency);
        return new SplitDraft
        {
            SplitId = keepId ? s.Id : null, AccountId = s.Account?.Id, Memo = s.Memo, Action = s.Action,
            Debit = value.IsPositive ? value : null, Credit = value.IsNegative ? value.Abs() : null,
            Commodity = s.Account?.Commodity, Foreign = foreign,
            Quantity = foreign ? amount.Abs() : null,
            QuantityNegative = foreign && amount.IsNegative,
            Price = foreign && !amount.IsZero ? (value / amount).Abs().Round(8) : null,
            State = keepId ? s.ReconcileState : ReconcileState.NotReconciled,
        };
    }

    private static IEnumerable<Split> EditableSplits(Transaction t) =>
        t.Splits.Where(s => !(t.Book.UseTradingAccounts && s.Account?.Type == AccountType.Trading));

    public static TxnDraft FromTransaction(Book book, Transaction t)
    {
        var draft = new TxnDraft
        {
            Id = t.Id, Date = t.PostedDate, Num = t.Num, Description = t.Description, Notes = t.Notes ?? "",
            CurrencyName = t.Currency.UniqueName, Currency = t.Currency,
            WasReadOnly = t.IsReadOnly || PeriodLock.IsLocked(book, t.PostedDate),
            ReadOnlyReason = t.EffectiveReadOnlyReason ?? (PeriodLock.IsLocked(book, t.PostedDate) ? "The accounting period is closed." : null),
        };
        foreach (var s in EditableSplits(t)) draft.Splits.Add(FromSplit(s, keepId: true));
        draft.Documents.AddRange(t.DocumentReferences);
        return draft;
    }

    /// <summary>Quick-fill: copies the splits of the most recent transaction with the same description into the draft.</summary>
    public static bool QuickFill(Book book, TxnDraft draft, Account? registerAccount)
    {
        var reg = new RegisterService(book);
        var match = reg.FindAutoCompleteTransaction(registerAccount, draft.Description.Trim());
        if (match is null) return false;
        var source = match.Source;
        var currency = registerAccount?.Commodity is { IsCurrency: true } c ? c : source.Currency;
        if (!currency.Equiv(source.Currency)) return false;            // would need a conversion: leave it to the user
        draft.Description = source.Description;
        if (string.IsNullOrWhiteSpace(draft.Notes)) draft.Notes = source.Notes ?? "";
        draft.CurrencyName = source.Currency.UniqueName; draft.Currency = source.Currency;
        draft.Splits.Clear();
        var copies = EditableSplits(source).Select(s => FromSplit(s, keepId: false)).ToList();
        if (registerAccount is not null)
            copies = copies.OrderBy(s => s.AccountId == registerAccount.Id ? 0 : 1).ToList();   // the register's own split first
        draft.Splits.AddRange(copies);
        return true;
    }

    /// <summary>
    /// Writes the draft to the book (new transaction or edit). Must run inside <c>Execute</c>. Returns what the
    /// user still has to decide (rebalancing, changing reconciled splits) or the saved transaction id.
    /// </summary>
    public static SaveOutcome Save(Book book, TxnDraft d, SaveOptions o)
    {
        if (d.Date is not { } date) throw new AccountingException(ErrorCode.InvalidArgument, "Enter the posting date.");
        var reg = new RegisterService(book);
        var currency = book.Commodities.LookupUnique(d.CurrencyName) ?? book.DefaultCurrency;
        var registerAccount = o.RegisterAccountId is { } ra ? book.FindAccount(ra) : null;
        var lines = d.Splits.Where(s => !s.IsEmpty).ToList();
        if (lines.Count == 0) throw new AccountingException(ErrorCode.InvalidArgument, "Enter at least one split with an account or an amount.");

        Transaction? t = null;
        IDisposable? lockScope = null;
        try
        {
            var unreconcile = new List<Split>();
            if (d.Id is null)
            {
                if (PeriodLock.IsLocked(book, date))
                {
                    if (!o.Override) throw new AccountingException(ErrorCode.ReadOnly,
                        $"The accounting period is closed through {Money.Date(PeriodLock.GetLockDate(book))}. Use the override to post on {Money.Date(date)}.");
                    lockScope = PeriodLock.Override(book, Reason(o, "new transaction in a closed period"));
                }
                t = book.NewTransaction(currency, date, d.Description.Trim(), overrideReadOnly: o.Override);
            }
            else
            {
                t = book.FindTransaction(d.Id.Value) ?? throw new AccountingException(ErrorCode.NotFound, "The transaction no longer exists.");
                bool locked = PeriodLock.IsLocked(book, t.PostedDate) || PeriodLock.IsLocked(book, date);
                if ((t.IsReadOnly || locked) && !o.Override)
                    throw new AccountingException(ErrorCode.ReadOnly, reg.CheckEdit(t, null, RegisterField.Description).Message
                        ?? $"The accounting period is closed through {Money.Date(PeriodLock.GetLockDate(book))}.");

                // reconciled splits: changing them un-reconciles them, after a confirmation
                var byId = lines.Where(l => l.SplitId is not null).ToDictionary(l => l.SplitId!.Value);
                foreach (var s in EditableSplits(t).Where(s => s.ReconcileState == ReconcileState.Reconciled))
                {
                    if (!byId.TryGetValue(s.Id, out var l)) { unreconcile.Add(s); continue; }
                    if (l.AccountId != s.Account?.Id || l.Value != s.Value || (l.Foreign && l.Quantity is { } q && SignedQuantity(l, q) != s.Amount))
                        unreconcile.Add(s);
                }
                bool headerChanged = t.PostedDate != date || t.Num != d.Num.Trim() || t.Description != d.Description.Trim();
                bool hasReconciled = t.Splits.Any(s => s.ReconcileState == ReconcileState.Reconciled);
                if (!o.ConfirmReconciled && (unreconcile.Count > 0 || (headerChanged && hasReconciled)))
                {
                    var guard = unreconcile.Count > 0
                        ? reg.CheckEdit(t, unreconcile[0], RegisterField.Debit)
                        : reg.CheckEdit(t, null, RegisterField.Date);
                    return new SaveOutcome(SaveStatus.NeedsReconcileConfirmation, t.Id, Message: guard.Message ?? "This transaction contains reconciled splits.");
                }
                if (locked) lockScope = PeriodLock.Override(book, Reason(o, "edit in a closed period"));
                // the user's choice is passed as it is: the date may move into the read-only window, where the commit
                // needs the override although the transaction is not read-only yet. The kernel journals an override
                // only when the transaction was read-only or its posted date is inside the window.
                t.BeginEdit(o.Override);
                if (!t.Currency.Equiv(currency)) t.SetCurrency(currency);
                t.PostedDate = date;
                t.Description = d.Description.Trim();
            }

            t.Num = d.Num.Trim();
            t.Notes = string.IsNullOrWhiteSpace(d.Notes) ? null : d.Notes.Trim();

            var keep = new HashSet<Guid>();
            foreach (var l in lines)
            {
                var account = l.AccountId is { } id ? book.GetAccount(id) : null;
                var value = l.Value;
                Rational amount = value;
                var ac = account?.Commodity;
                if (ac is not null && !ac.Equiv(currency))
                {
                    if (l.Quantity is { } q && !q.IsZero) amount = SignedQuantity(l, q);
                    else if (l.Price is { } p && p.IsPositive) amount = value / p;
                    else if (book.Prices.TryConvert(value, currency, ac, out var converted, PriceLookup.NearestInTime, book.Clock.EndOfDay(date))) amount = converted;
                    else throw new AccountingException(ErrorCode.InvalidArgument,
                        $"Enter the quantity or the rate for {account!.FullName} ({ac.Mnemonic}); no price is known for {Money.Date(date)}.");
                }
                var existing = l.SplitId is { } sid ? t.Splits.FirstOrDefault(x => x.Id == sid) : null;
                if (existing is null) keep.Add(t.AddSplit(account, amount, value, l.Memo.Trim(), l.Action.Trim()).Id);
                else
                {
                    if (!ReferenceEquals(existing.Account, account)) existing.Account = account;
                    if (existing.Memo != l.Memo.Trim()) existing.Memo = l.Memo.Trim();
                    if (existing.Action != l.Action.Trim()) existing.Action = l.Action.Trim();
                    if (existing.Value != value) existing.Value = value;
                    if (existing.Amount != amount.ConvertTo(account?.Scu ?? currency.Fraction, RoundingMode.HalfUp)) existing.Amount = amount;
                    if (unreconcile.Contains(existing)) existing.SetReconcileState(ReconcileState.NotReconciled);
                    keep.Add(existing.Id);
                }
            }
            foreach (var s in t.Splits.ToList())
                if (!keep.Contains(s.Id)) t.RemoveSplit(s);

            foreach (var doc in t.DocumentReferences.ToList())
                if (!d.Documents.Contains(doc)) t.RemoveDocumentReference(doc);
            foreach (var doc in d.Documents)
                if (!t.DocumentReferences.Contains(doc)) t.AddDocumentReference(doc);

            if (!t.IsBalanced)
            {
                var (choices, def) = reg.RebalanceOptions(t, registerAccount);
                if (choices.Count > 0)
                {
                    if (o.Rebalance is not { } choice || choice == RebalanceChoice.Manual || !choices.Contains(choice))
                    {
                        var imbalance = t.ImbalanceValue();
                        t.Rollback();
                        return new SaveOutcome(SaveStatus.NeedsRebalance, d.Id, choices, def,
                            $"The transaction is out of balance by {Money.Format(imbalance.Abs(), currency, showCommodity: true)}.");
                    }
                    reg.ApplyRebalance(t, choice, registerAccount);
                }
            }
            t.Commit();
            if (registerAccount is not null) reg.RecordNumber(registerAccount, t.Num);
            return new SaveOutcome(SaveStatus.Saved, t.Id);
        }
        catch
        {
            if (t is { IsEditing: true }) t.Rollback();
            throw;
        }
        finally { lockScope?.Dispose(); }
    }

    /// <summary>The split amount of a draft line in another commodity: the sign follows the value, or the kept sign when the value is zero.</summary>
    private static Rational SignedQuantity(SplitDraft l, Rational quantity)
    {
        var value = l.Value;
        bool negative = value.IsZero ? l.QuantityNegative : value.IsNegative;
        return negative ? quantity.Abs().Negate() : quantity.Abs();
    }

    private static string Reason(SaveOptions o, string fallback) =>
        string.IsNullOrWhiteSpace(o.OverrideReason) ? fallback : o.OverrideReason.Trim();

    /// <summary>Runs <paramref name="work"/>, lifting the period lock (journaled) when asked and needed.</summary>
    public static void WithOverride(Book book, DateOnly date, bool overrideLock, string reason, Action work)
    {
        if (overrideLock && PeriodLock.IsLocked(book, date))
        {
            using (PeriodLock.Override(book, string.IsNullOrWhiteSpace(reason) ? "override" : reason.Trim())) work();
        }
        else work();
    }

    /// <summary>
    /// Approves a transaction as the acting user. The four-eyes rule (the user who entered a transaction cannot
    /// approve it) is enforced for every caller by <c>BookHost</c> through the kernel's approval veto; the check here
    /// only gives the Ledger pages the plain sentence instead of the kernel's wrapped veto message. Must run inside
    /// <c>Execute</c>.
    /// </summary>
    public static void Approve(Book book, Transaction t)
    {
        if (EnteredBy(t, book.CurrentUser)) throw new AccountingException(ErrorCode.Vetoed, BookHost.SelfApprovalMessage(t.EnteredBy));
        t.Approve();
    }

    /// <summary>True when <paramref name="user"/> is the user who entered the transaction.</summary>
    public static bool EnteredBy(Transaction t, string user) => string.Equals(t.EnteredBy, user, StringComparison.OrdinalIgnoreCase);

    public static string RebalanceText(RebalanceChoice c, string registerAccountName) => c switch
    {
        RebalanceChoice.Manual => "Balance it manually (go back to the transaction)",
        RebalanceChoice.AddAdjustingSplit => "Let the program add an adjusting split (Imbalance account)",
        RebalanceChoice.AdjustCurrentAccount => $"Adjust the split total of this account{(registerAccountName.Length > 0 ? " (" + registerAccountName + ")" : "")}",
        RebalanceChoice.AdjustOtherAccount => "Adjust the split total of the other account",
        _ => c.ToString(),
    };
}
