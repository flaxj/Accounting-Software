using System.Globalization;
using AccountingSoftware.Core;

namespace AccountingSoftware.Reconciliation;

/// <summary>Kinds of register (single account) and ledger (several accounts).</summary>
public enum RegisterType
{
#pragma warning disable CS1591
    Bank, Cash, Asset, Credit, Liability, Income, Expense, Equity, Stock, Currency, Receivable, Payable, Trading,
    GeneralJournal, IncomeLedger, PortfolioLedger, SearchLedger,
#pragma warning restore CS1591
}

/// <summary>How transactions are laid out.</summary>
public enum RegisterStyle
{
    /// <summary>One line per transaction.</summary>
    Ledger,
    /// <summary>Like <see cref="Ledger"/>, but the transaction under the cursor shows its splits.</summary>
    AutoLedger,
    /// <summary>Every transaction shows all its splits.</summary>
    Journal,
}

/// <summary>Sort orders of a register.</summary>
public enum RegisterSort
{
    /// <summary>The kernel's standard order (date, number, entry time, ...).</summary>
    Standard,
    /// <summary>Posted date.</summary>
    Date,
    /// <summary>Date of entry.</summary>
    DateEntered,
    /// <summary>Statement (reconcile) date.</summary>
    DateReconciled,
    /// <summary>Number.</summary>
    Num,
    /// <summary>Amount.</summary>
    Amount,
    /// <summary>Memo.</summary>
    Memo,
    /// <summary>Description.</summary>
    Description,
    /// <summary>Action.</summary>
    Action,
    /// <summary>Notes.</summary>
    Notes,
}

/// <summary>Editable register fields (used by completion and edit guards).</summary>
public enum RegisterField
{
#pragma warning disable CS1591
    Date, Num, Description, Notes, Memo, Action, Account, Transfer, Debit, Credit, Reconcile, Price, Shares,
#pragma warning restore CS1591
}

/// <summary>View options of a register. Can be saved with the account (<see cref="RegisterService.SaveOptions"/>).</summary>
public sealed record RegisterOptions
{
    /// <summary>Show the account together with all its sub-accounts.</summary>
    public bool IncludeSubAccounts { get; init; }
    /// <summary>Layout style (passed through to the UI).</summary>
    public RegisterStyle Style { get; init; } = RegisterStyle.Ledger;
    /// <summary>Double-line mode (passed through to the UI).</summary>
    public bool DoubleLine { get; init; }
    /// <summary>Filter: reconcile states shown (default all).</summary>
    public ReconcileFlags Status { get; init; } = ReconcileFlags.All;
    /// <summary>Filter: earliest posted date shown.</summary>
    public DateOnly? From { get; init; }
    /// <summary>Filter: latest posted date shown.</summary>
    public DateOnly? To { get; init; }
    /// <summary>Sort order.</summary>
    public RegisterSort Sort { get; init; } = RegisterSort.Standard;
    /// <summary>Reverse the sort order.</summary>
    public bool ReverseOrder { get; init; }
}

/// <summary>One split line of a register row.</summary>
/// <param name="Split">The split.</param>
/// <param name="Account">Its account.</param>
/// <param name="Debit">Amount when it is a debit (positive), else null.</param>
/// <param name="Credit">Absolute amount when it is a credit, else null.</param>
public sealed record RegisterLine(Split Split, Account? Account, Rational? Debit, Rational? Credit)
{
    /// <summary>Memo.</summary>
    public string Memo => Split.Memo;
    /// <summary>Action.</summary>
    public string Action => Split.Action;
}

/// <summary>One row of a register or ledger view.</summary>
public sealed class RegisterRow
{
    internal RegisterRow(Transaction transaction, Split? split) { Transaction = transaction; Split = split; }

    /// <summary>The transaction.</summary>
    public Transaction Transaction { get; }
    /// <summary>The split anchoring the row (the one in the register's account); null in journal views.</summary>
    public Split? Split { get; }
    /// <summary>Posted date.</summary>
    public DateOnly Date => Transaction.PostedDate;
    /// <summary>Num column: the split action when the book uses it for Num, else the transaction number.</summary>
    public string Num { get; internal set; } = "";
    /// <summary>Description.</summary>
    public string Description => Transaction.Description;
    /// <summary>Transfer column: the other account's full name, "-- Split Transaction --" for several, or empty.</summary>
    public string Transfer { get; internal set; } = "";
    /// <summary>The single other account, when there is exactly one.</summary>
    public Account? TransferAccount { get; internal set; }
    /// <summary>Debit column (amount in the account commodity) or null.</summary>
    public Rational? Debit { get; internal set; }
    /// <summary>Credit column (absolute amount) or null.</summary>
    public Rational? Credit { get; internal set; }
    /// <summary>Signed amount of the anchoring split (zero in journal views).</summary>
    public Rational Amount { get; internal set; }
    /// <summary>
    /// The account's balance after this split in standard order (independent of filter and sort), raw sign. For a
    /// sub-account view: the combined balance of the account family. Null in journal views or when the family
    /// mixes commodities.
    /// </summary>
    public Rational? Balance { get; internal set; }
    /// <summary><see cref="Balance"/> in display sign.</summary>
    public Rational? BalanceDisplay { get; internal set; }
    /// <summary>Running total of the rows as displayed (after filter, in the chosen order), raw sign.</summary>
    public Rational? RunningBalance { get; internal set; }
    /// <summary>Reconcile state of the anchoring split.</summary>
    public ReconcileState ReconcileState => Split?.ReconcileState ?? ReconcileState.NotReconciled;
    /// <summary>Share price of the anchoring split (priced accounts).</summary>
    public Rational? Price { get; internal set; }
    /// <summary>Posted after today.</summary>
    public bool IsFuture { get; internal set; }
    /// <summary>The transaction cannot be edited without an override.</summary>
    public bool IsReadOnly { get; internal set; }
    /// <summary>Why it is read-only.</summary>
    public string? ReadOnlyReason { get; internal set; }
    /// <summary>All splits of the transaction, for expanded and journal layouts.</summary>
    public IReadOnlyList<RegisterLine> Lines { get; internal set; } = Array.Empty<RegisterLine>();
}

/// <summary>A loaded register or ledger.</summary>
public sealed class RegisterView
{
    internal RegisterView() { }
    /// <summary>Register type.</summary>
    public RegisterType Type { get; internal set; }
    /// <summary>The account of a single-account register; null for ledgers.</summary>
    public Account? Account { get; internal set; }
    /// <summary>Options the view was loaded with.</summary>
    public RegisterOptions Options { get; internal set; } = new();
    /// <summary>Rows in display order.</summary>
    public IReadOnlyList<RegisterRow> Rows { get; internal set; } = Array.Empty<RegisterRow>();
    /// <summary>Debit column heading.</summary>
    public string DebitLabel { get; internal set; } = "Debit";
    /// <summary>Credit column heading.</summary>
    public string CreditLabel { get; internal set; } = "Credit";
    /// <summary>Suggested values for the action field.</summary>
    public IReadOnlyList<string> Actions { get; internal set; } = Array.Empty<string>();
    /// <summary>Index of the first future-dated row (the "present" divider goes before it); -1 when none or not in date order.</summary>
    public int FirstFutureRowIndex { get; internal set; } = -1;
    /// <summary>Date the blank transaction at the end of the register defaults to.</summary>
    public DateOnly BlankTransactionDate { get; internal set; }
    /// <summary>Currency of the blank transaction.</summary>
    public Commodity BlankTransactionCurrency { get; internal set; } = null!;
    /// <summary>Balance of the account (family) over all splits, raw sign; null for ledgers.</summary>
    public Rational? EndingBalance { get; internal set; }
    /// <summary>Balance as of today, raw sign; null for ledgers.</summary>
    public Rational? PresentBalance { get; internal set; }
    /// <summary>Cleared balance, raw sign; null for ledgers.</summary>
    public Rational? ClearedBalance { get; internal set; }
    /// <summary>Reconciled balance, raw sign; null for ledgers.</summary>
    public Rational? ReconciledBalance { get; internal set; }
    /// <summary>The book's num-source option: the Num column shows the split action and a separate T-Num column the transaction number.</summary>
    public bool UseSplitActionForNum { get; internal set; }
}

/// <summary>A transaction offered by quick-fill.</summary>
/// <param name="Source">The historic transaction.</param>
/// <param name="AnchorSplit">The split in the register's account, else the first split.</param>
public sealed record QuickFillTransaction(Transaction Source, Split? AnchorSplit)
{
    /// <summary>True when the cursor should go to the credit column (anchor amount is negative).</summary>
    public bool FocusCredit => AnchorSplit is { } s && s.Amount.IsNegative;
}

/// <summary>Which of shares, price and value the register recomputes.</summary>
public enum StockField
{
    /// <summary>Nothing.</summary>
    None,
    /// <summary>Number of shares.</summary>
    Shares,
    /// <summary>Price per share.</summary>
    Price,
    /// <summary>Total value.</summary>
    Value,
}

/// <summary>Result of the shares/price/value consistency rule.</summary>
/// <param name="Shares">Shares after the rule.</param>
/// <param name="Price">Price after the rule.</param>
/// <param name="Value">Value after the rule.</param>
/// <param name="Recalculated">Which field was recomputed.</param>
/// <param name="NeedsChoice">The three disagree and the user must pick the field to recalculate (call again with a choice).</param>
/// <param name="DefaultChoice">Suggested pick when <paramref name="NeedsChoice"/> is set.</param>
public sealed record StockRecalc(Rational Shares, Rational Price, Rational Value, StockField Recalculated, bool NeedsChoice, StockField DefaultChoice);

/// <summary>How to fix an unbalanced transaction.</summary>
public enum RebalanceChoice
{
    /// <summary>Go back to editing.</summary>
    Manual,
    /// <summary>Let the program add an adjusting split to the imbalance account.</summary>
    AddAdjustingSplit,
    /// <summary>Adjust the split of the register's account.</summary>
    AdjustCurrentAccount,
    /// <summary>Adjust the other account's split (two-split transactions).</summary>
    AdjustOtherAccount,
}

/// <summary>Confirmation a register edit needs.</summary>
public enum EditConfirmation
{
    /// <summary>None.</summary>
    None,
    /// <summary>"Change transaction containing a reconciled split?"</summary>
    ReconciledTransaction,
    /// <summary>"Change reconciled split?" - on accept the split becomes unreconciled when the edit is saved.</summary>
    ReconciledSplit,
    /// <summary>"Mark split as unreconciled?"</summary>
    Unreconcile,
}

/// <summary>Answer of <see cref="RegisterService.CheckEdit"/>.</summary>
/// <param name="Allowed">False when the transaction is read-only (see <paramref name="Message"/>).</param>
/// <param name="Confirmation">Confirmation to ask for before the edit.</param>
/// <param name="Message">Read-only message or confirmation question.</param>
/// <param name="AffectedAccounts">Accounts holding reconciled splits of the transaction.</param>
/// <param name="SplitToUnreconcile">The split to set back to not-reconciled when the user accepts.</param>
public sealed record EditGuard(bool Allowed, EditConfirmation Confirmation, string? Message, IReadOnlyList<Account> AffectedAccounts, Split? SplitToUnreconcile);

/// <summary>Input of the transfer dialog.</summary>
public sealed record TransferRequest
{
    /// <summary>Posting date; null = today.</summary>
    public DateOnly? Date { get; init; }
    /// <summary>Number.</summary>
    public string Num { get; init; } = "";
    /// <summary>Description.</summary>
    public string Description { get; init; } = "";
    /// <summary>Notes.</summary>
    public string? Notes { get; init; }
    /// <summary>Memo put on both splits.</summary>
    public string Memo { get; init; } = "";
    /// <summary>Account the money leaves.</summary>
    public Account From { get; init; } = null!;
    /// <summary>Account the money enters.</summary>
    public Account To { get; init; } = null!;
    /// <summary>Amount in the from-account's commodity (positive).</summary>
    public Rational Amount { get; init; }
    /// <summary>Amount arriving, in the to-account's commodity; needed (or <see cref="ExchangeRate"/>) when the commodities differ.</summary>
    public Rational? ToAmount { get; init; }
    /// <summary>To-commodity units per from-commodity unit; alternative to <see cref="ToAmount"/>.</summary>
    public Rational? ExchangeRate { get; init; }
}

/// <summary>
/// Register helpers: loading ledger views with running balances (single account, account with sub-accounts,
/// general journal, search results), column labels and action suggestions, quick-fill and type-ahead from
/// history, cheque numbering, the shares/price/value rule, rebalancing choices, edit guards, duplicate and transfer.
/// </summary>
public sealed class RegisterService
{
    /// <summary>Transfer column text for a transaction with more than two splits.</summary>
    public const string SplitTransactionLabel = "-- Split Transaction --";

    private readonly Book _book;

    /// <summary>Creates the service for a book.</summary>
    public RegisterService(Book book)
    {
        _book = book ?? throw new ArgumentNullException(nameof(book));
        ReconciliationModule.Register();
    }

    // ------------------------------------------------------------------ static tables

    /// <summary>The register type used for an account type.</summary>
    public static RegisterType RegisterTypeFor(AccountType type) => type switch
    {
        AccountType.Bank => RegisterType.Bank,
        AccountType.Cash => RegisterType.Cash,
        AccountType.Asset => RegisterType.Asset,
        AccountType.Credit => RegisterType.Credit,
        AccountType.Liability => RegisterType.Liability,
        AccountType.Income => RegisterType.Income,
        AccountType.Expense => RegisterType.Expense,
        AccountType.Equity => RegisterType.Equity,
        AccountType.Stock or AccountType.Mutual => RegisterType.Stock,
        AccountType.Currency => RegisterType.Currency,
        AccountType.Receivable => RegisterType.Receivable,
        AccountType.Payable => RegisterType.Payable,
        AccountType.Trading => RegisterType.Trading,
        _ => RegisterType.GeneralJournal,
    };

    /// <summary>
    /// The ledger type for an account shown with its sub-accounts: the plain register type when all share one
    /// type family, else income ledger, portfolio ledger or general journal.
    /// </summary>
    public static RegisterType LedgerTypeFor(Account account)
    {
        var types = account.SelfAndDescendants().Select(a => a.Type).Distinct().ToList();
        if (types.Count == 1) return RegisterTypeFor(types[0]);
        if (types.All(t => t is AccountType.Income or AccountType.Expense)) return RegisterType.IncomeLedger;
        if (types.Any(AccountTypeRules.IsPriced)) return RegisterType.PortfolioLedger;
        return RegisterType.GeneralJournal;
    }

    /// <summary>Suggested values of the (free-text) action field.</summary>
    public static IReadOnlyList<string> ActionsFor(RegisterType type) => type switch
    {
        RegisterType.Bank or RegisterType.SearchLedger => new[] { "Deposit", "Withdraw", "Check", "Interest", "ATM Deposit", "ATM Draw", "Teller", "Charge", "Payment", "Receipt", "Increase", "Decrease", "POS", "Phone", "Online", "AutoDep", "Wire", "Credit", "Direct Debit", "Transfer" },
        RegisterType.Cash => new[] { "Increase", "Decrease", "Buy", "Sell" },
        RegisterType.Asset => new[] { "Buy", "Sell", "Fee" },
        RegisterType.Credit => new[] { "ATM Deposit", "ATM Draw", "Buy", "Credit", "Fee", "Interest", "Online", "Sell" },
        RegisterType.Liability => new[] { "Buy", "Sell", "Loan", "Interest", "Payment" },
        RegisterType.Receivable or RegisterType.Payable => new[] { "Invoice", "Payment", "Interest", "Credit" },
        RegisterType.Income or RegisterType.IncomeLedger => new[] { "Increase", "Decrease", "Buy", "Sell", "Interest", "Payment", "Rebate", "Paycheck" },
        RegisterType.Expense or RegisterType.Trading => new[] { "Increase", "Decrease", "Buy", "Sell" },
        RegisterType.GeneralJournal or RegisterType.Equity => new[] { "Buy", "Sell", "Equity" },
        RegisterType.Stock or RegisterType.PortfolioLedger or RegisterType.Currency => new[] { "Buy", "Sell", "Price", "Fee", "Dividend", "Interest", "LTCG", "STCG", "Income", "Dist", "Split" },
        _ => new[] { "Increase", "Decrease", "Buy", "Sell" },
    };

    /// <summary>Debit / credit column headings for an account type (null = general ledger: "Funds In" / "Funds Out").</summary>
    public static (string Debit, string Credit) ColumnLabels(AccountType? type) => AccountTypeRules.ColumnLabels(type ?? AccountType.None);

    /// <summary>Headings of the transaction-total columns: "Tot &lt;label&gt;".</summary>
    public static (string Debit, string Credit) TotalColumnLabels(AccountType? type)
    {
        var (d, c) = ColumnLabels(type);
        return ("Tot " + d, "Tot " + c);
    }

    // ------------------------------------------------------------------ views

    /// <summary>Loads the register of an account (optionally with its sub-accounts), filtered and sorted per <paramref name="options"/>.</summary>
    public RegisterView Load(Account account, RegisterOptions? options = null)
    {
        Require(account);
        options ??= new RegisterOptions();
        var family = options.IncludeSubAccounts ? account.SelfAndDescendants().ToList() : new List<Account> { account };
        bool oneCommodity = family.All(a => a.Commodity is { } c && account.Commodity is { } ac && c.Equiv(ac));
        var all = family.SelectMany(a => a.Splits).ToList();
        if (family.Count > 1) all.Sort(Ordering.CompareSplits);

        // balances in standard order over the unfiltered family
        var balances = new Dictionary<Split, Rational>(ReferenceEqualityComparer.Instance);
        if (family.Count == 1) foreach (var s in all) balances[s] = s.RunningBalance;
        else if (oneCommodity)
        {
            var sum = new Rational(0, account.Scu);
            foreach (var s in all) { sum += s.Amount; balances[s] = sum; }
        }

        var today = _book.Clock.Today();
        var shown = all.Where(s => options.Status.Matches(s.ReconcileState)
            && (options.From is null || s.Transaction.PostedDate >= options.From)
            && (options.To is null || s.Transaction.PostedDate <= options.To)).ToList();
        Sort(shown, options);

        var rows = new List<RegisterRow>(shown.Count);
        Rational? running = oneCommodity ? new Rational(0, account.Scu) : null;
        foreach (var s in shown)
        {
            var row = NewRow(s.Transaction, s, today);
            row.Amount = s.Amount;
            if (s.Amount.IsPositive) row.Debit = s.Amount; else if (s.Amount.IsNegative) row.Credit = s.Amount.Abs();
            var other = s.OtherSplit();
            int others = s.Transaction.Splits.Count(x => !ReferenceEquals(x, s) && x.Account?.Type != AccountType.Trading);
            row.TransferAccount = other?.Account;
            row.Transfer = other?.Account is { } oa ? oa.FullName : others > 1 ? SplitTransactionLabel : "";
            if (s.Account is { } own && AccountTypeRules.IsPriced(own.Type)) row.Price = s.SharePrice;
            if (balances.TryGetValue(s, out var b)) { row.Balance = b; row.BalanceDisplay = account.ToDisplaySign(b); }
            if (running is { } r) { running = r + s.Amount; row.RunningBalance = running; }
            rows.Add(row);
        }

        var view = new RegisterView
        {
            Type = family.Count > 1 ? LedgerTypeFor(account) : RegisterTypeFor(account.Type),
            Account = account,
            Options = options,
            Rows = rows,
            UseSplitActionForNum = _book.UseSplitActionForNum,
            BlankTransactionDate = DefaultEntryDate(account),
            BlankTransactionCurrency = account.Commodity is { IsCurrency: true } cur ? cur : _book.DefaultCurrency,
        };
        (view.DebitLabel, view.CreditLabel) = ColumnLabels(account.Type);
        view.Actions = ActionsFor(view.Type);
        view.FirstFutureRowIndex = FirstFuture(rows, options);
        if (oneCommodity)
        {
            bool kids = family.Count > 1;
            view.EndingBalance = account.GetBalance(new BalanceQuery { IncludeDescendants = kids });
            view.PresentBalance = account.GetBalance(new BalanceQuery { AsOf = today, IncludeDescendants = kids });
            view.ClearedBalance = account.GetBalance(new BalanceQuery { Kind = BalanceKind.Cleared, IncludeDescendants = kids });
            view.ReconciledBalance = account.GetBalance(new BalanceQuery { Kind = BalanceKind.Reconciled, IncludeDescendants = kids });
        }
        return view;
    }

    /// <summary>
    /// Loads the general journal: one row per transaction with all its splits as lines, optionally limited to a
    /// date range. Only <see cref="RegisterOptions.From"/>, <see cref="RegisterOptions.To"/>,
    /// <see cref="RegisterOptions.Status"/> and the sort apply.
    /// </summary>
    public RegisterView LoadGeneralJournal(RegisterOptions? options = null)
    {
        options ??= new RegisterOptions { Style = RegisterStyle.Journal };
        var transactions = _book.Transactions.Where(t => (options.From is null || t.PostedDate >= options.From)
            && (options.To is null || t.PostedDate <= options.To)
            && (options.Status == ReconcileFlags.All || t.Splits.Any(s => options.Status.Matches(s.ReconcileState))));
        return JournalView(transactions, RegisterType.GeneralJournal, options);
    }

    /// <summary>Loads a search ledger (journal style) for the transactions of the given splits.</summary>
    public RegisterView LoadSearchLedger(IEnumerable<Split> splits, RegisterOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(splits);
        options ??= new RegisterOptions { Style = RegisterStyle.Journal };
        var transactions = splits.Select(s => s.Transaction).Distinct().ToList();
        transactions.Sort((a, b) => Ordering.CompareTransactions(a, b));
        return JournalView(transactions, RegisterType.SearchLedger, options);
    }

    private RegisterView JournalView(IEnumerable<Transaction> transactions, RegisterType type, RegisterOptions options)
    {
        var today = _book.Clock.Today();
        var list = transactions.ToList();
        Comparison<Transaction>? cmp = options.Sort switch
        {
            RegisterSort.DateEntered => (a, b) => a.EnteredAt.CompareTo(b.EnteredAt),
            RegisterSort.Num => (a, b) => Ordering.CompareNum(a.Num, b.Num),
            RegisterSort.Description => (a, b) => string.Compare(a.Description, b.Description, StringComparison.OrdinalIgnoreCase),
            RegisterSort.Notes => (a, b) => string.Compare(a.Notes ?? "", b.Notes ?? "", StringComparison.OrdinalIgnoreCase),
            _ => null,
        };
        if (cmp is not null)
        {
            var indexed = list.Select((t, i) => (t, i)).ToList();
            indexed.Sort((x, y) => cmp(x.t, y.t) is var c && c != 0 ? c : x.i.CompareTo(y.i));
            list = indexed.Select(x => x.t).ToList();
        }
        if (options.ReverseOrder) list.Reverse();
        var rows = list.Select(t => { var r = NewRow(t, null, today); r.Num = t.Num; return r; }).ToList();
        var view = new RegisterView
        {
            Type = type, Options = options, Rows = rows, UseSplitActionForNum = _book.UseSplitActionForNum,
            BlankTransactionDate = today, BlankTransactionCurrency = _book.DefaultCurrency, Actions = ActionsFor(type),
        };
        (view.DebitLabel, view.CreditLabel) = ColumnLabels(null);
        view.FirstFutureRowIndex = FirstFuture(rows, options);
        return view;
    }

    private RegisterRow NewRow(Transaction t, Split? anchor, DateOnly today)
    {
        var locked = PeriodLock.IsLocked(_book, t.PostedDate);
        return new RegisterRow(t, anchor)
        {
            Num = anchor is not null && _book.UseSplitActionForNum ? anchor.Action : t.Num,
            IsFuture = t.PostedDate > today,
            IsReadOnly = t.IsReadOnly || locked,
            ReadOnlyReason = t.EffectiveReadOnlyReason ?? (locked ? "The accounting period is closed." : null),
            Lines = t.Splits.Select(s => new RegisterLine(s, s.Account, s.Amount.IsPositive ? s.Amount : null, s.Amount.IsNegative ? s.Amount.Abs() : null)).ToList(),
        };
    }

    private static int FirstFuture(List<RegisterRow> rows, RegisterOptions options)
    {
        if (options.Sort is not (RegisterSort.Standard or RegisterSort.Date) || options.ReverseOrder) return -1;
        return rows.FindIndex(r => r.IsFuture);
    }

    private void Sort(List<Split> splits, RegisterOptions options)
    {
        bool useAction = _book.UseSplitActionForNum;
        static int Text(string? a, string? b) => string.Compare(a ?? "", b ?? "", StringComparison.OrdinalIgnoreCase);
        Comparison<Split>? primary = options.Sort switch
        {
            RegisterSort.Date => (a, b) => a.Transaction.PostedDate.CompareTo(b.Transaction.PostedDate),
            RegisterSort.DateEntered => (a, b) => a.Transaction.EnteredAt.CompareTo(b.Transaction.EnteredAt),
            RegisterSort.DateReconciled => (a, b) => Nullable.Compare(a.ReconciledDate, b.ReconciledDate),
            RegisterSort.Num => (a, b) => Ordering.CompareNum(useAction ? a.Action : a.Transaction.Num, useAction ? b.Action : b.Transaction.Num),
            RegisterSort.Amount => (a, b) => a.Amount.CompareTo(b.Amount),
            RegisterSort.Memo => (a, b) => Text(a.Memo, b.Memo),
            RegisterSort.Description => (a, b) => Text(a.Transaction.Description, b.Transaction.Description),
            RegisterSort.Action => (a, b) => Text(a.Action, b.Action),
            RegisterSort.Notes => (a, b) => Text(a.Transaction.Notes, b.Transaction.Notes),
            _ => null,
        };
        if (primary is not null)
            splits.Sort((a, b) => primary(a, b) is var c && c != 0 ? c : Ordering.CompareSplits(a, b));
        if (options.ReverseOrder) splits.Reverse();
    }

    /// <summary>
    /// Date the blank transaction of an account's register defaults to: the posted date of the transaction entered
    /// last in that account, or today when it has none.
    /// </summary>
    public DateOnly DefaultEntryDate(Account account)
    {
        Transaction? last = null;
        foreach (var s in Require(account).Splits)
            if (last is null || s.Transaction.EnteredAt > last.EnteredAt) last = s.Transaction;
        return last?.PostedDate ?? _book.Clock.Today();
    }

    /// <summary>Saves view options (filter, sort, style) with the account.</summary>
    public void SaveOptions(Account account, RegisterOptions? options)
    {
        if (options is null) Require(account).Slots.Remove(ReconciliationModule.Slots.RegisterOptions);
        else Require(account).Slots.Set(ReconciliationModule.Slots.RegisterOptions, options);
    }

    /// <summary>The view options saved with the account (defaults when none).</summary>
    public RegisterOptions LoadOptions(Account account) =>
        Require(account).Slots.Get<RegisterOptions>(ReconciliationModule.Slots.RegisterOptions) ?? new RegisterOptions();

    // ------------------------------------------------------------------ quick-fill and completion

    /// <summary>
    /// Transaction-level quick-fill: the most recent non-voided transaction with exactly this description
    /// (case-insensitive) in <paramref name="account"/>, or in the whole book when the account is null.
    /// </summary>
    public QuickFillTransaction? FindAutoCompleteTransaction(Account? account, string description)
    {
        if (string.IsNullOrWhiteSpace(description)) return null;
        if (account is not null)
        {
            var splits = Require(account).Splits;
            for (int i = splits.Count - 1; i >= 0; i--)
            {
                var t = splits[i].Transaction;
                if (!t.IsVoided && string.Equals(t.Description, description, StringComparison.OrdinalIgnoreCase))
                    return new QuickFillTransaction(t, splits[i]);
            }
            return null;
        }
        var all = _book.Transactions;
        for (int i = all.Count - 1; i >= 0; i--)
            if (!all[i].IsVoided && string.Equals(all[i].Description, description, StringComparison.OrdinalIgnoreCase))
                return new QuickFillTransaction(all[i], all[i].Splits.FirstOrDefault());
        return null;
    }

    /// <summary>
    /// Builds the blank transaction from a quick-fill match: a new transaction, still open for editing, with the
    /// description, notes and splits of the source (reconcile state reset, document links not copied). When
    /// <paramref name="registerAccount"/> is denominated in a currency other than the source's, the new
    /// transaction is re-expressed in the account's currency. The caller adjusts it and calls <c>Commit()</c>
    /// (or <c>Rollback()</c>).
    /// </summary>
    public Transaction CreateFromQuickFill(QuickFillTransaction match, DateOnly date, string num = "", Account? registerAccount = null)
    {
        ArgumentNullException.ThrowIfNull(match);
        var source = match.Source;
        var txn = _book.NewTransaction(source.Currency, date, source.Description);
        try
        {
            txn.Num = num ?? "";
            txn.Notes = source.Notes;
            foreach (var s in source.Splits)
            {
                if (s.Account?.Type == AccountType.Trading) continue;        // regenerated by the kernel on commit
                var copy = txn.AddSplit(s.Account, s.VoidFormerAmount ?? s.Amount, s.VoidFormerValue ?? s.Value, s.Memo, s.Action);
                if (s.IsStockSplit) copy.IsStockSplit = true;
            }
            if (registerAccount?.Commodity is { IsCurrency: true } target && !target.Equiv(source.Currency)) txn.SetCurrency(target);
        }
        catch { txn.Rollback(); throw; }
        return txn;
    }

    /// <summary>
    /// Split-level quick-fill: the most recent split with exactly this memo (case-insensitive) among the
    /// transactions of <paramref name="account"/> (whole book when null).
    /// </summary>
    /// <param name="account">Register account, or null.</param>
    /// <param name="memo">Memo typed.</param>
    /// <param name="unitPriceOnly">Only consider splits whose amount equals their value (registers without a price column).</param>
    public Split? FindAutoCompleteSplit(Account? account, string memo, bool unitPriceOnly = false)
    {
        if (string.IsNullOrWhiteSpace(memo)) return null;
        IEnumerable<Transaction> transactions = account is null
            ? _book.Transactions.Reverse()
            : Require(account).Splits.Reverse().Select(s => s.Transaction).Distinct();
        foreach (var t in transactions)
        {
            if (t.IsVoided) continue;
            foreach (var s in t.Splits)
                if (string.Equals(s.Memo, memo, StringComparison.OrdinalIgnoreCase) && (!unitPriceOnly || s.Amount == s.Value))
                    return s;
        }
        return null;
    }

    /// <summary>
    /// Type-ahead: existing values of a field that start with <paramref name="prefix"/> (case-insensitive), most
    /// recently used first. Supported fields: Description, Notes, Memo, Action, Num, and Account / Transfer
    /// (full names of accounts that accept transactions).
    /// </summary>
    /// <param name="field">Field being typed.</param>
    /// <param name="prefix">Text typed so far (empty = everything).</param>
    /// <param name="account">Limit history to this account's transactions; null = whole book.</param>
    /// <param name="max">Maximum number of suggestions.</param>
    public IReadOnlyList<string> Complete(RegisterField field, string prefix, Account? account = null, int max = 20)
    {
        prefix ??= "";
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        bool Offer(string? value)
        {
            if (string.IsNullOrEmpty(value) || !value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !seen.Add(value)) return false;
            result.Add(value);
            return result.Count >= max;
        }
        if (field is RegisterField.Account or RegisterField.Transfer)
        {
            foreach (var a in _book.Accounts.Where(a => !a.Placeholder && !a.IsEffectivelyHidden).OrderBy(a => a.FullName, StringComparer.OrdinalIgnoreCase))
                if (Offer(a.FullName)) break;
            return result;
        }
        IEnumerable<Transaction> transactions = account is null
            ? _book.Transactions.Reverse()
            : Require(account).Splits.Reverse().Select(s => s.Transaction).Distinct();
        foreach (var t in transactions)
        {
            bool full = field switch
            {
                RegisterField.Description => Offer(t.Description),
                RegisterField.Notes => Offer(t.Notes),
                RegisterField.Num => Offer(t.Num),
                RegisterField.Memo => t.Splits.Any(s => Offer(s.Memo)),
                RegisterField.Action => t.Splits.Any(s => Offer(s.Action)),
                _ => true,
            };
            if (full) break;
        }
        if (field == RegisterField.Action && result.Count < max)
            foreach (var a in ActionsFor(account is null ? RegisterType.GeneralJournal : RegisterTypeFor(account.Type)))
                if (Offer(a)) break;
        return result;
    }

    // ------------------------------------------------------------------ numbering

    /// <summary>The account's next number: last number + 1; null when the last number is not a non-negative integer.</summary>
    public string? NextNumber(Account account)
    {
        string last = Require(account).LastNum;
        return TryParseNum(last, out var n) ? Format(n + 1, last) : null;
    }

    /// <summary>True for the Num accelerator keys: + = - _ ] } [ {.</summary>
    public static bool IsNumAccelerator(char key) => "+=-_]}[{".IndexOf(key) >= 0;

    /// <summary>
    /// Applies a Num accelerator key. When the field is empty the account's next number is inserted (or the key's
    /// step applied to 0 when there is none); when it holds a non-negative integer, + / = add 1, - / _ subtract 1,
    /// ] / } add 10, [ / { subtract 10, never below 0.
    /// </summary>
    /// <returns>The new field text; null when the key is not an accelerator here and should be typed literally.</returns>
    public static string? ApplyNumAccelerator(string? current, char key, string? nextNumber)
    {
        if (!IsNumAccelerator(key)) return null;
        current = (current ?? "").Trim();
        long delta = key switch { '+' or '=' => 1, '-' or '_' => -1, ']' or '}' => 10, _ => -10 };
        if (current.Length == 0)
        {
            if (!string.IsNullOrEmpty(nextNumber)) return nextNumber;
            return Math.Max(0, delta).ToString(CultureInfo.InvariantCulture);
        }
        if (!TryParseNum(current, out var n)) return null;
        return Format(Math.Max(0, n + delta), current);
    }

    /// <summary>
    /// Remembers a number as the account's last number when it is numeric (called when a transaction is saved
    /// from that account's register). Returns true when the account was updated.
    /// </summary>
    public bool RecordNumber(Account account, string? num)
    {
        Require(account);
        num = (num ?? "").Trim();
        if (!TryParseNum(num, out _)) return false;
        if (account.LastNum != num) account.LastNum = num;
        return true;
    }

    private static bool TryParseNum(string? text, out long value)
    {
        value = 0;
        return !string.IsNullOrEmpty(text) && text.Length <= 18 && text.All(c => c is >= '0' and <= '9')
            && long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static string Format(long value, string like)
    {
        string s = value.ToString(CultureInfo.InvariantCulture);
        return like.Length > 1 && like[0] == '0' ? s.PadLeft(like.Length, '0') : s;
    }

    // ------------------------------------------------------------------ shares / price / value

    /// <summary>
    /// The shares/price/value consistency rule of priced registers. Pass which of the three the user changed;
    /// when the result has <see cref="StockRecalc.NeedsChoice"/> set, ask the user and call again with
    /// <paramref name="choice"/>.
    /// </summary>
    /// <param name="shares">Number of shares.</param>
    /// <param name="price">Price per share.</param>
    /// <param name="value">Total value.</param>
    /// <param name="sharesChanged">The user edited shares.</param>
    /// <param name="priceChanged">The user edited the price.</param>
    /// <param name="valueChanged">The user edited the value.</param>
    /// <param name="shareFraction">Smallest fraction of the security (e.g. 10000).</param>
    /// <param name="valueFraction">Smallest fraction of the transaction currency (e.g. 100).</param>
    /// <param name="choice">The user's pick when asked.</param>
    public static StockRecalc ResolveSharesPriceValue(Rational shares, Rational price, Rational value,
        bool sharesChanged, bool priceChanged, bool valueChanged, int shareFraction, int valueFraction, StockField choice = StockField.None)
    {
        StockRecalc Done(StockField f)
        {
            switch (f)
            {
                case StockField.Shares:
                    if (price.IsZero) return new StockRecalc(shares, price, value, StockField.None, false, StockField.None);
                    shares = (value / price).ConvertTo(shareFraction, RoundingMode.HalfUp);
                    break;
                case StockField.Price:
                    if (shares.IsZero) return new StockRecalc(shares, price, value, StockField.None, false, StockField.None);
                    price = (value / shares).Reduce();
                    if (price.IsNegative) { price = price.Negate(); value = value.Negate(); }
                    break;
                case StockField.Value:
                    value = (price * shares).ConvertTo(valueFraction, RoundingMode.HalfUp);
                    break;
            }
            return new StockRecalc(shares, price, value, f, false, StockField.None);
        }

        if (choice != StockField.None) return Done(choice);
        if (!sharesChanged && !priceChanged && !valueChanged) return Done(StockField.None);
        if (shares.IsZero && price.IsZero && !value.IsZero) return Done(StockField.None);        // income-only split
        int zeros = (shares.IsZero ? 1 : 0) + (price.IsZero ? 1 : 0) + (value.IsZero ? 1 : 0);
        if (zeros == 1) return Done(shares.IsZero ? StockField.Shares : price.IsZero ? StockField.Price : StockField.Value);
        int changed = (sharesChanged ? 1 : 0) + (priceChanged ? 1 : 0) + (valueChanged ? 1 : 0);
        if (changed == 2) return Done(!sharesChanged ? StockField.Shares : !priceChanged ? StockField.Price : StockField.Value);
        if (!Rational.Same(value, price * shares, valueFraction))
            return new StockRecalc(shares, price, value, StockField.None, true, priceChanged ? StockField.Value : StockField.Price);
        return Done(StockField.None);
    }

    // ------------------------------------------------------------------ rebalancing

    /// <summary>
    /// The choices to offer for an unbalanced transaction (empty when it balances). The last element of the
    /// tuple is the default.
    /// </summary>
    /// <param name="transaction">The transaction being saved (usually still open for editing).</param>
    /// <param name="registerAccount">The register's account; null in a multi-account ledger.</param>
    public (IReadOnlyList<RebalanceChoice> Choices, RebalanceChoice Default) RebalanceOptions(Transaction transaction, Account? registerAccount)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        if (transaction.IsBalanced) return (Array.Empty<RebalanceChoice>(), RebalanceChoice.Manual);
        var choices = new List<RebalanceChoice> { RebalanceChoice.Manual, RebalanceChoice.AddAdjustingSplit };
        var commodities = transaction.Splits.Select(s => s.Account?.Commodity).Where(c => c is not null).Select(c => c!.UniqueName)
            .Append(transaction.Currency.UniqueName).Distinct().Count();
        bool multiCurrency = commodities > 1;
        if (_book.UseTradingAccounts && multiCurrency) return (choices, RebalanceChoice.AddAdjustingSplit);
        var def = RebalanceChoice.AddAdjustingSplit;
        if (registerAccount is not null && !multiCurrency && transaction.FindSplit(registerAccount) is not null)
        {
            choices.Add(RebalanceChoice.AdjustCurrentAccount);
            def = RebalanceChoice.AdjustCurrentAccount;
        }
        if (!multiCurrency && transaction.Splits.Count == 2 && (registerAccount is null || transaction.FindSplit(registerAccount) is not null))
        {
            choices.Add(RebalanceChoice.AdjustOtherAccount);
            def = RebalanceChoice.AdjustOtherAccount;
        }
        return (choices, def);
    }

    /// <summary>
    /// Applies a rebalance choice to a transaction that is open for editing (the caller commits afterwards).
    /// Returns false for <see cref="RebalanceChoice.Manual"/> (nothing done, keep editing).
    /// </summary>
    /// <exception cref="AccountingException">The choice does not apply to this transaction.</exception>
    public bool ApplyRebalance(Transaction transaction, RebalanceChoice choice, Account? registerAccount)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        if (choice == RebalanceChoice.Manual) return false;
        if (!transaction.IsEditing) throw new AccountingException(ErrorCode.NotEditing, "The transaction must be open for editing.");
        if (choice == RebalanceChoice.AddAdjustingSplit) { Scrubber.ScrubImbalance(transaction); return true; }
        var imbalance = transaction.ImbalanceValue();
        if (imbalance.IsZero) return true;
        // the adjust choices write the split amount in the transaction currency, so they are only valid where
        // RebalanceOptions offers them (single-currency transactions)
        if (!RebalanceOptions(transaction, registerAccount).Choices.Contains(choice))
            throw new AccountingException(ErrorCode.InvalidState, "This rebalancing choice does not apply to the transaction.");
        Split? own = registerAccount is null ? transaction.Splits.FirstOrDefault() : transaction.FindSplit(registerAccount);
        Split? target = choice == RebalanceChoice.AdjustCurrentAccount ? own
            : transaction.Splits.Count == 2 ? transaction.Splits.FirstOrDefault(s => !ReferenceEquals(s, own)) : null;
        if (target is null) throw new AccountingException(ErrorCode.InvalidState, "This rebalancing choice does not apply to the transaction.");
        var value = target.Value - imbalance;
        target.Value = value;
        target.Amount = value;
        return true;
    }

    // ------------------------------------------------------------------ edit guards

    /// <summary>
    /// Checks an intended register edit: read-only transactions are refused; edits that touch reconciled data need
    /// a confirmation. Ask once per cursor visit.
    /// </summary>
    /// <param name="transaction">Transaction under the cursor.</param>
    /// <param name="split">Split under the cursor (the register's split for transaction-level rows); may be null.</param>
    /// <param name="field">Field about to change.</param>
    /// <param name="newReconcileState">For <see cref="RegisterField.Reconcile"/>: the state being set.</param>
    public EditGuard CheckEdit(Transaction transaction, Split? split, RegisterField field, ReconcileState? newReconcileState = null)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        var none = Array.Empty<Account>();
        if (field != RegisterField.Reconcile)
        {
            if (transaction.EffectiveReadOnlyReason is { } reason)
                return new EditGuard(false, EditConfirmation.None,
                    "Cannot modify or delete this transaction. This transaction is marked read-only because:\n\n" + reason, none, null);
            if (!transaction.IsNew && PeriodLock.IsLocked(_book, transaction.PostedDate))
                return new EditGuard(false, EditConfirmation.None,
                    $"Cannot modify or delete this transaction. The accounting period is closed through {ReconciliationService.Iso(PeriodLock.GetLockDate(_book)!.Value)}.", none, null);
        }
        static bool Rec(Split s) => s.ReconcileState == ReconcileState.Reconciled;
        switch (field)
        {
            case RegisterField.Date or RegisterField.Num or RegisterField.Description:
            {
                var accounts = transaction.Splits.Where(Rec).Select(s => s.Account).Where(a => a is not null).Select(a => a!).Distinct().ToList();
                if (accounts.Count == 0) break;
                string message = "Change transaction containing a reconciled split?\n\nThe transaction you are about to change contains reconciled splits in the following accounts:\n"
                    + string.Join("\n", accounts.Select(a => a.FullName));
                return new EditGuard(true, EditConfirmation.ReconciledTransaction, message, accounts, null);
            }
            case RegisterField.Account or RegisterField.Debit or RegisterField.Credit or RegisterField.Transfer:
            {
                var checkedSplit = field == RegisterField.Transfer ? split?.OtherSplit() : split;
                if (checkedSplit is null || !Rec(checkedSplit)) break;
                return new EditGuard(true, EditConfirmation.ReconciledSplit,
                    "Change reconciled split?\n\nYou are about to change a protected field of a reconciled split. If you continue editing this split it will be unreconciled. This might make future reconciliation difficult!",
                    checkedSplit.Account is { } a ? new[] { a } : none, checkedSplit);
            }
            case RegisterField.Reconcile:
                if (split is not null && Rec(split) && newReconcileState is not (null or ReconcileState.Reconciled))
                    return new EditGuard(true, EditConfirmation.Unreconcile,
                        "Mark split as unreconciled?\n\nYou are about to mark a reconciled split as unreconciled. Doing so might make future reconciliation difficult!",
                        split.Account is { } sa ? new[] { sa } : none, split);
                break;
        }
        return new EditGuard(true, EditConfirmation.None, null, none, null);
    }

    /// <summary>
    /// Edits a transaction and, in the same commit, sets the splits the user agreed to unreconcile
    /// (<see cref="EditGuard.SplitToUnreconcile"/>) back to not-reconciled.
    /// </summary>
    public void EditAndUnreconcile(Transaction transaction, Action<Transaction> change, IEnumerable<Split> unreconcile, bool overrideReadOnly = false)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(change);
        var splits = (unreconcile ?? Array.Empty<Split>()).ToList();
        transaction.Edit(t =>
        {
            change(t);
            foreach (var s in splits)
                if (t.Splits.Contains(s)) s.SetReconcileState(ReconcileState.NotReconciled);
        }, overrideReadOnly);
    }

    /// <summary>
    /// Validates an account typed into a transfer cell. Returns the account, or null with a message: an unknown
    /// name (the UI offers to create it) or a placeholder ("does not allow transactions").
    /// </summary>
    public (Account? Account, bool Exists, string? Message) ValidateTransferAccount(string fullName)
    {
        var account = string.IsNullOrWhiteSpace(fullName) ? null : _book.FindAccountByFullName(fullName.Trim());
        if (account is null) return (null, false, $"The account {fullName} does not exist. Would you like to create it?");
        if (account.Placeholder) return (null, true, $"The account {account.FullName} does not allow transactions.");
        return (account, true, null);
    }

    // ------------------------------------------------------------------ duplicate and transfer

    /// <summary>Number to suggest when duplicating: the account's next number when the original's number is numeric, else the original's.</summary>
    public string SuggestDuplicateNumber(Transaction source, Account? registerAccount)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (registerAccount is not null && TryParseNum(source.Num, out _) && NextNumber(registerAccount) is { } next) return next;
        return source.Num;
    }

    /// <summary>
    /// Duplicates a transaction to a new date: description, notes and splits are copied; reconcile states, lots and
    /// online ids are not. A numeric number updates the register account's last number.
    /// </summary>
    /// <exception cref="AccountingException"><see cref="ErrorCode.ReadOnly"/> when the date falls in the read-only or locked period.</exception>
    public Transaction Duplicate(Transaction source, DateOnly date, string? num = null, Account? registerAccount = null, bool copyDocumentReferences = false)
    {
        ArgumentNullException.ThrowIfNull(source);
        if ((_book.AutoReadOnlyThreshold() is { } threshold && date < threshold) || PeriodLock.IsLocked(_book, date))
            throw new AccountingException(ErrorCode.ReadOnly, "Cannot store a transaction at this date.");
        var txn = _book.NewTransaction(source.Currency, date, source.Description);
        try
        {
            txn.Num = num ?? source.Num;
            txn.Notes = source.IsVoided ? source.VoidFormerNotes : source.Notes;
            foreach (var s in source.Splits)
            {
                var copy = txn.AddSplit(s.Account, s.VoidFormerAmount ?? s.Amount, s.VoidFormerValue ?? s.Value, s.Memo, s.Action);
                if (s.IsStockSplit) copy.IsStockSplit = true;
            }
            if (copyDocumentReferences) foreach (var d in source.DocumentReferences) txn.AddDocumentReference(d);
            txn.Commit();
        }
        catch { if (txn.IsEditing) txn.Rollback(); throw; }
        if (registerAccount is not null) RecordNumber(registerAccount, txn.Num);
        return txn;
    }

    /// <summary>
    /// The transfer dialog: moves <see cref="TransferRequest.Amount"/> from one account to another. The transaction
    /// is in the from-account's commodity, which must be a currency; when the commodities differ, the arriving
    /// amount comes from <see cref="TransferRequest.ToAmount"/> or <see cref="TransferRequest.ExchangeRate"/> and
    /// the rate is recorded in the price database for the transaction date (source
    /// <see cref="PriceSource.TransferDialog"/>): a same-day price of the pair from a more preferred source, or one
    /// equal to the new rate to six decimals, is kept; otherwise it is replaced. A new price is stored against the
    /// non-currency commodity, or for two currencies as the foreign currency priced in the book's default currency.
    /// </summary>
    /// <exception cref="AccountingException">Same account, placeholder account, non-currency from-account, non-positive amount or missing rate.</exception>
    public Transaction Transfer(TransferRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var from = Require(request.From); var to = Require(request.To);
        if (ReferenceEquals(from, to)) throw new AccountingException(ErrorCode.InvalidArgument, "You can't transfer from and to the same account!");
        foreach (var a in new[] { from, to })
            if (a.Placeholder) throw new AccountingException(ErrorCode.InvalidArgument, $"The account {a.FullName} does not allow transactions.");
        if (!request.Amount.IsPositive) throw new AccountingException(ErrorCode.InvalidArgument, "You must enter an amount to transfer.");
        var fromCommodity = from.Commodity ?? _book.DefaultCurrency;
        var toCommodity = to.Commodity ?? _book.DefaultCurrency;
        if (!fromCommodity.IsCurrency)
            throw new AccountingException(ErrorCode.InvalidArgument,
                "You can't transfer from a non-currency account. Try reversing the \"from\" and \"to\" accounts and making the \"amount\" negative.");
        var amount = request.Amount.ConvertTo(from.Scu, RoundingMode.HalfUp);
        Rational toAmount;
        if (fromCommodity.Equiv(toCommodity)) toAmount = amount;
        else if (request.ToAmount is { } ta) toAmount = ta.ConvertTo(to.Scu, RoundingMode.HalfUp);
        else if (request.ExchangeRate is { } rate && rate.IsPositive) toAmount = (amount * rate).ConvertTo(to.Scu, RoundingMode.HalfUp);
        else throw new AccountingException(ErrorCode.InvalidArgument, "You must enter a valid price or a valid converted amount.");
        if (!toAmount.IsPositive) throw new AccountingException(ErrorCode.InvalidArgument, "You must enter a valid price or a valid converted amount.");

        var txn = _book.NewTransaction(fromCommodity, request.Date, request.Description);
        try
        {
            txn.Notes = string.IsNullOrEmpty(request.Notes) ? null : request.Notes;
            bool useAction = _book.UseSplitActionForNum;
            if (!useAction) txn.Num = request.Num ?? "";
            txn.AddSplit(from, amount.Negate(), amount.Negate(), request.Memo, useAction ? request.Num ?? "" : "");
            txn.AddSplit(to, toAmount, amount, request.Memo, useAction ? request.Num ?? "" : "");
            txn.Commit();
        }
        catch { if (txn.IsEditing) txn.Rollback(); throw; }
        RecordNumber(from, request.Num);
        if (!fromCommodity.Equiv(toCommodity)) RecordTransferPrice(fromCommodity, toCommodity, amount, toAmount, txn.PostedDate);
        return txn;
    }

    /// <summary>Price side effect of a transfer between different commodities (from is always a currency).</summary>
    private void RecordTransferPrice(Commodity from, Commodity to, Rational amount, Rational toAmount, DateOnly date)
    {
        // direction: the non-currency commodity is the priced one; for two currencies the foreign one is priced
        // in the book default currency (the from currency when neither is the default)
        bool toIsPriced = !to.IsCurrency || !to.Equiv(_book.DefaultCurrency);
        var commodity = toIsPriced ? to : from;
        var currency = toIsPriced ? from : to;
        var value = (toIsPriced ? amount / toAmount : toAmount / amount).Reduce();
        var prices = _book.Prices;
        var time = _book.Clock.StartOfDay(date).AddHours(12);
        if (prices.LookupDay(commodity, currency, time) is { } existing)
        {
            if (existing.Source < PriceSource.TransferDialog) return;
            const int precision = 1_000_000;
            if (existing.RateFrom(commodity).ConvertTo(precision, RoundingMode.HalfUp) == value.ConvertTo(precision, RoundingMode.HalfUp)) return;
        }
        prices.Add(commodity, currency, date, value, PriceSource.TransferDialog, "transaction");
    }

    private Account Require(Account account)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (!ReferenceEquals(account.Book, _book)) throw new AccountingException(ErrorCode.InvalidArgument, "The account does not belong to this book.");
        return account;
    }
}
