namespace AccountingSoftware.Core;

/// <summary>Account types. Positive split amounts are debits for every type.</summary>
public enum AccountType
{
    /// <summary>Invalid / not set.</summary>
    None = -1,
    /// <summary>Bank account.</summary>
    Bank = 0,
    /// <summary>Cash.</summary>
    Cash = 1,
    /// <summary>Generic asset.</summary>
    Asset = 2,
    /// <summary>Credit card.</summary>
    Credit = 3,
    /// <summary>Generic liability.</summary>
    Liability = 4,
    /// <summary>Stock (priced).</summary>
    Stock = 5,
    /// <summary>Mutual fund (priced).</summary>
    Mutual = 6,
    /// <summary>Deprecated currency-trading account (priced); cannot be created.</summary>
    Currency = 7,
    /// <summary>Income.</summary>
    Income = 8,
    /// <summary>Expense.</summary>
    Expense = 9,
    /// <summary>Equity.</summary>
    Equity = 10,
    /// <summary>Accounts receivable.</summary>
    Receivable = 11,
    /// <summary>Accounts payable.</summary>
    Payable = 12,
    /// <summary>The hidden root of the tree; exactly one per book.</summary>
    Root = 13,
    /// <summary>Trading account used to balance multi-commodity transactions.</summary>
    Trading = 14,
}

/// <summary>Reconciliation state of a split; the numeric value is the persisted character.</summary>
public enum ReconcileState
{
    /// <summary>'n' - not reconciled.</summary>
    NotReconciled = 'n',
    /// <summary>'c' - cleared.</summary>
    Cleared = 'c',
    /// <summary>'y' - reconciled against a statement.</summary>
    Reconciled = 'y',
    /// <summary>'f' - frozen into a closed period.</summary>
    Frozen = 'f',
    /// <summary>'v' - voided.</summary>
    Voided = 'v',
}

/// <summary>Bit flags selecting reconcile states in queries.</summary>
[Flags]
public enum ReconcileFlags
{
    /// <summary>Not reconciled.</summary>
    NotReconciled = 1,
    /// <summary>Cleared.</summary>
    Cleared = 2,
    /// <summary>Reconciled.</summary>
    Reconciled = 4,
    /// <summary>Frozen.</summary>
    Frozen = 8,
    /// <summary>Voided.</summary>
    Voided = 16,
    /// <summary>Every state.</summary>
    All = 31,
}

/// <summary>Whether an account or one of its descendants is a placeholder.</summary>
public enum PlaceholderStatus
{
    /// <summary>Neither the account nor any descendant.</summary>
    None,
    /// <summary>The account itself.</summary>
    This,
    /// <summary>Some descendant.</summary>
    Child,
}

/// <summary>Display preference: which account types show balances with the sign flipped.</summary>
public enum SignReversalPolicy
{
    /// <summary>Nothing reversed.</summary>
    None,
    /// <summary>Reverse Liability, Payable, Equity, Income, Credit (the default).</summary>
    CreditAccounts,
    /// <summary>Reverse Income and Expense.</summary>
    IncomeExpense,
}

/// <summary>Which running balance to read.</summary>
public enum BalanceKind
{
    /// <summary>All splits.</summary>
    Total,
    /// <summary>Splits that are cleared, reconciled, frozen or voided.</summary>
    Cleared,
    /// <summary>Splits that are reconciled or frozen.</summary>
    Reconciled,
    /// <summary>All splits except those of book-closing transactions.</summary>
    NoClosing,
}

/// <summary>Static rules about account types.</summary>
public static class AccountTypeRules
{
    private static readonly AccountType[] AssetLiabilityGroup =
    {
        AccountType.Bank, AccountType.Cash, AccountType.Asset, AccountType.Stock, AccountType.Mutual, AccountType.Currency,
        AccountType.Credit, AccountType.Liability, AccountType.Receivable, AccountType.Payable,
    };

    /// <summary>Types in report/sort order.</summary>
    public static IReadOnlyList<AccountType> SortOrder { get; } = new[]
    {
        AccountType.Bank, AccountType.Stock, AccountType.Mutual, AccountType.Currency, AccountType.Cash, AccountType.Asset,
        AccountType.Receivable, AccountType.Credit, AccountType.Liability, AccountType.Payable, AccountType.Income,
        AccountType.Expense, AccountType.Equity, AccountType.Trading,
    };

    /// <summary>All types a user may create (everything except None, Root and Currency).</summary>
    public static IReadOnlyList<AccountType> CreatableTypes { get; } = Enum.GetValues<AccountType>()
        .Where(IsValidForCreation).ToArray();

    /// <summary>True when accounts of this type may be created by users.</summary>
    public static bool IsValidForCreation(AccountType t) => t is >= AccountType.Bank and <= AccountType.Trading and not (AccountType.Currency or AccountType.Root);

    /// <summary>True when a child of type <paramref name="child"/> may be placed under a parent of type <paramref name="parent"/>.</summary>
    public static bool CanBeChildOf(AccountType child, AccountType parent)
    {
        if (child is AccountType.None or AccountType.Root) return false;
        if (parent == AccountType.Root) return true;
        return child switch
        {
            AccountType.Income or AccountType.Expense => parent is AccountType.Income or AccountType.Expense,
            AccountType.Equity => parent == AccountType.Equity,
            AccountType.Trading => parent == AccountType.Trading,
            _ => Array.IndexOf(AssetLiabilityGroup, child) >= 0 && Array.IndexOf(AssetLiabilityGroup, parent) >= 0,
        };
    }

    private static int ConvertGroup(AccountType t) => t switch
    {
        AccountType.Bank or AccountType.Cash or AccountType.Asset or AccountType.Credit or AccountType.Liability
            or AccountType.Income or AccountType.Expense or AccountType.Equity => 1,
        AccountType.Stock or AccountType.Mutual or AccountType.Currency => 2,
        AccountType.Receivable => 3,
        AccountType.Payable => 4,
        AccountType.Trading => 5,
        _ => 0,
    };

    /// <summary>True when an existing account of type <paramref name="from"/> may be changed to <paramref name="to"/>.</summary>
    public static bool CanConvert(AccountType from, AccountType to) => ConvertGroup(from) != 0 && ConvertGroup(from) == ConvertGroup(to);

    /// <summary>Collapses a type to Asset, Liability, Income, Expense, Equity or None.</summary>
    public static AccountType Fundamental(AccountType t) => t switch
    {
        AccountType.Bank or AccountType.Cash or AccountType.Asset or AccountType.Stock or AccountType.Mutual
            or AccountType.Currency or AccountType.Receivable => AccountType.Asset,
        AccountType.Credit or AccountType.Liability or AccountType.Payable => AccountType.Liability,
        AccountType.Income => AccountType.Income,
        AccountType.Expense => AccountType.Expense,
        AccountType.Equity => AccountType.Equity,
        _ => AccountType.None,
    };

    /// <summary>Stock, Mutual or Currency.</summary>
    public static bool IsPriced(AccountType t) => t is AccountType.Stock or AccountType.Mutual or AccountType.Currency;
    /// <summary>Receivable or Payable.</summary>
    public static bool IsApAr(AccountType t) => t is AccountType.Receivable or AccountType.Payable;
    /// <summary>An asset/liability-group type other than A/R and A/P.</summary>
    public static bool IsAssetOrLiability(AccountType t) => Array.IndexOf(AssetLiabilityGroup, t) >= 0 && !IsApAr(t);
    /// <summary>Income or Expense.</summary>
    public static bool IsIncomeOrExpense(AccountType t) => t is AccountType.Income or AccountType.Expense;

    /// <summary>Register column labels for the debit and credit side.</summary>
    public static (string Debit, string Credit) ColumnLabels(AccountType t) => t switch
    {
        AccountType.Bank => ("Deposit", "Withdrawal"),
        AccountType.Cash => ("Receive", "Spend"),
        AccountType.Credit => ("Payment", "Charge"),
        AccountType.Asset => ("Increase", "Decrease"),
        AccountType.Liability => ("Decrease", "Increase"),
        AccountType.Stock or AccountType.Mutual or AccountType.Currency => ("Buy", "Sell"),
        AccountType.Income => ("Charge", "Income"),
        AccountType.Expense => ("Expense", "Rebate"),
        AccountType.Payable => ("Payment", "Bill"),
        AccountType.Receivable => ("Invoice", "Payment"),
        AccountType.Trading => ("Decrease", "Increase"),
        AccountType.Equity => ("Decrease", "Increase"),
        AccountType.None => ("Funds In", "Funds Out"),
        _ => ("Debit", "Credit"),
    };

    /// <summary>True when balances of this type are shown sign-flipped under the given policy.</summary>
    public static bool IsReversed(AccountType t, SignReversalPolicy policy) => policy switch
    {
        SignReversalPolicy.CreditAccounts => t is AccountType.Liability or AccountType.Payable or AccountType.Equity or AccountType.Income or AccountType.Credit,
        SignReversalPolicy.IncomeExpense => t is AccountType.Income or AccountType.Expense,
        _ => false,
    };

    /// <summary>Position of a type in <see cref="SortOrder"/> (unknown types sort last).</summary>
    public static int SortIndex(AccountType t)
    {
        int i = -1;
        for (int k = 0; k < SortOrder.Count; k++) if (SortOrder[k] == t) { i = k; break; }
        return i < 0 ? int.MaxValue : i;
    }

    /// <summary>True when the character-coded state is selected by the flags.</summary>
    public static bool Matches(this ReconcileFlags flags, ReconcileState state) => state switch
    {
        ReconcileState.NotReconciled => flags.HasFlag(ReconcileFlags.NotReconciled),
        ReconcileState.Cleared => flags.HasFlag(ReconcileFlags.Cleared),
        ReconcileState.Reconciled => flags.HasFlag(ReconcileFlags.Reconciled),
        ReconcileState.Frozen => flags.HasFlag(ReconcileFlags.Frozen),
        ReconcileState.Voided => flags.HasFlag(ReconcileFlags.Voided),
        _ => false,
    };
}

/// <summary>Deterministic orderings for transactions, splits and accounts.</summary>
public static class Ordering
{
    private static int Text(string? a, string? b) => string.Compare(a ?? "", b ?? "", StringComparison.InvariantCulture) is var c && c != 0 ? c : string.CompareOrdinal(a ?? "", b ?? "");

    private static bool LeadingNumber(string s, out ulong n, out string rest)
    {
        n = 0; rest = s;
        int i = 0;
        while (i < s.Length && s[i] is >= '0' and <= '9') i++;
        if (i == 0 || s[0] == '0' || i > 18) return false;
        n = ulong.Parse(s.AsSpan(0, i), System.Globalization.CultureInfo.InvariantCulture);
        rest = s[i..];
        return true;
    }

    /// <summary>Compares number fields: numerically when both start with a non-zero integer, else as text.</summary>
    public static int CompareNum(string? a, string? b)
    {
        a ??= ""; b ??= "";
        if (LeadingNumber(a, out var na, out var ra) && LeadingNumber(b, out var nb, out var rb))
        {
            int c = na.CompareTo(nb);
            return c != 0 ? c : Text(ra, rb);
        }
        return Text(a, b);
    }

    /// <summary>
    /// Transaction order: posted date; non-closing before closing; number; entered time (the original entry time of
    /// imported transactions, see <see cref="Transaction.EffectiveEnteredAt"/>); description; id.
    /// <paramref name="numA"/>/<paramref name="numB"/> override the number field (split action when the book option is on).
    /// A committed transaction with an open edit is ordered by its committed (pre-edit) state.
    /// </summary>
    public static int CompareTransactions(Transaction a, Transaction b, string? numA = null, string? numB = null)
    {
        if (ReferenceEquals(a, b)) return 0;
        int c = a.CommittedPostedDate.CompareTo(b.CommittedPostedDate);
        if (c != 0) return c;
        c = a.CommittedIsClosing.CompareTo(b.CommittedIsClosing);
        if (c != 0) return c;
        c = CompareNum(numA ?? a.CommittedNum, numB ?? b.CommittedNum);
        if (c != 0) return c;
        c = a.EffectiveEnteredAt.CompareTo(b.EffectiveEnteredAt);
        if (c != 0) return c;
        c = Text(a.CommittedDescription, b.CommittedDescription);
        return c != 0 ? c : a.Id.CompareTo(b.Id);
    }

    /// <summary>
    /// Split order: transaction order; memo; action; reconcile state; amount; value; reconcile date; id.
    /// Splits of a committed transaction with an open edit are ordered by their committed (pre-edit) state.
    /// </summary>
    public static int CompareSplits(Split a, Split b)
    {
        if (ReferenceEquals(a, b)) return 0;
        bool useAction = a.Transaction.Book.UseSplitActionForNum;
        if (a.Transaction.HasCommittedView || b.Transaction.HasCommittedView)
        {
            var sa = a.CommittedOrLiveState(); var sb = b.CommittedOrLiveState();
            int d = ReferenceEquals(a.Transaction, b.Transaction) ? 0
                : CompareTransactions(a.Transaction, b.Transaction, useAction ? sa.Action : null, useAction ? sb.Action : null);
            if (d != 0) return d;
            d = Text(sa.Memo, sb.Memo);
            if (d != 0) return d;
            d = Text(sa.Action, sb.Action);
            if (d != 0) return d;
            d = ((char)sa.Reconcile).CompareTo((char)sb.Reconcile);
            if (d != 0) return d;
            d = sa.Amount.CompareTo(sb.Amount);
            if (d != 0) return d;
            d = sa.Value.CompareTo(sb.Value);
            if (d != 0) return d;
            d = Nullable.Compare(sa.ReconciledDate, sb.ReconciledDate);
            return d != 0 ? d : a.Id.CompareTo(b.Id);
        }
        int c = ReferenceEquals(a.Transaction, b.Transaction) ? 0
            : CompareTransactions(a.Transaction, b.Transaction, useAction ? a.Action : null, useAction ? b.Action : null);
        if (c != 0) return c;
        c = Text(a.Memo, b.Memo);
        if (c != 0) return c;
        c = Text(a.Action, b.Action);
        if (c != 0) return c;
        c = ((char)a.ReconcileState).CompareTo((char)b.ReconcileState);
        if (c != 0) return c;
        c = a.Amount.CompareTo(b.Amount);
        if (c != 0) return c;
        c = a.Value.CompareTo(b.Value);
        if (c != 0) return c;
        c = Nullable.Compare(a.ReconciledDate, b.ReconciledDate);
        return c != 0 ? c : a.Id.CompareTo(b.Id);
    }

    /// <summary>Account order: code (ordinal); type order; name; id.</summary>
    public static int CompareAccounts(Account a, Account b)
    {
        if (ReferenceEquals(a, b)) return 0;
        int c = string.CompareOrdinal(a.Code, b.Code);
        if (c != 0) return c;
        c = AccountTypeRules.SortIndex(a.Type).CompareTo(AccountTypeRules.SortIndex(b.Type));
        if (c != 0) return c;
        c = Text(a.Name, b.Name);
        return c != 0 ? c : a.Id.CompareTo(b.Id);
    }
}
