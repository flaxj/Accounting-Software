namespace AccountingSoftware.Core;

/// <summary>Kinds of integrity findings.</summary>
public enum ScrubFindingKind
{
    /// <summary>A split has no account (fix: move to "Orphan-CUR").</summary>
    OrphanSplit,
    /// <summary>A transaction does not balance (fix: add an "Imbalance-CUR" split / rebuild trading splits).</summary>
    UnbalancedTransaction,
    /// <summary>Account commodity equals the transaction currency but amount ≠ value (fix: amount = value).</summary>
    AmountValueMismatch,
    /// <summary>A zero, unannotated split in an Imbalance account (fix: delete it).</summary>
    EmptyImbalanceSplit,
    /// <summary>The transaction currency is not a currency (fix: pick the most common currency of its splits).</summary>
    NonCurrencyTransactionCurrency,
    /// <summary>An account name contains the account separator (not auto-fixed).</summary>
    AccountNameContainsSeparator,
    /// <summary>An account's type is not allowed under its parent's type (not auto-fixed).</summary>
    IncompatibleParentType,
    /// <summary>Two siblings share a name (not auto-fixed; see <see cref="Account.MergeDuplicateChildren"/>).</summary>
    DuplicateSiblingName,
    /// <summary>A placeholder account has postings (informational).</summary>
    PostingToPlaceholder,
    /// <summary>A non-root account has no commodity (not auto-fixed).</summary>
    AccountWithoutCommodity,
    /// <summary>ReversedBy / ReversalOf points to a transaction that no longer exists (fix: clear the dead link).</summary>
    DanglingReversalLink,
}

/// <summary>Severity of a finding.</summary>
public enum ScrubSeverity
{
    /// <summary>Informational.</summary>
    Info,
    /// <summary>Should be reviewed.</summary>
    Warning,
    /// <summary>Violates a ledger invariant.</summary>
    Error,
}

/// <summary>One integrity finding.</summary>
public sealed record ScrubFinding(ScrubFindingKind Kind, ScrubSeverity Severity, string Message, bool Fixable,
    Guid? AccountId = null, Guid? TransactionId = null, Guid? SplitId = null)
{
    /// <summary>True when the run repaired this finding.</summary>
    public bool Fixed { get; init; }
}

/// <summary>Result of <see cref="Scrubber.Run"/>.</summary>
public sealed class ScrubReport
{
    internal ScrubReport(IReadOnlyList<ScrubFinding> findings, bool dryRun, bool aborted) { Findings = findings; DryRun = dryRun; Aborted = aborted; }
    /// <summary>All findings.</summary>
    public IReadOnlyList<ScrubFinding> Findings { get; }
    /// <summary>True when nothing was changed.</summary>
    public bool DryRun { get; }
    /// <summary>True when cancelled before completion.</summary>
    public bool Aborted { get; }
    /// <summary>Number of findings repaired.</summary>
    public int FixedCount => Findings.Count(f => f.Fixed);
    /// <summary>True when there are no warnings or errors.</summary>
    public bool IsClean => Findings.All(f => f.Severity == ScrubSeverity.Info);
}

/// <summary>Integrity checks and repairs ("check and repair") for transactions, splits and the account tree.</summary>
public static class Scrubber
{
    /// <summary>Name of the top-level balancing account for a currency, e.g. "Imbalance-USD".</summary>
    public static string ImbalanceAccountName(Commodity currency) => "Imbalance-" + currency.Mnemonic;
    /// <summary>Name of the top-level account receiving orphan splits, e.g. "Orphan-USD".</summary>
    public static string OrphanAccountName(Commodity currency) => "Orphan-" + currency.Mnemonic;

    /// <summary>
    /// Checks the whole book (or the sub-tree under <paramref name="scope"/>). With <paramref name="dryRun"/> false,
    /// fixable findings are repaired; repairs are journaled as system commits by the current user.
    /// </summary>
    public static ScrubReport Run(Book book, bool dryRun = true, Account? scope = null, IProgress<double>? progress = null, CancellationToken cancellation = default)
    {
        if (!dryRun) book.EnsureWritable();
        var findings = new List<ScrubFinding>();
        var accounts = (scope ?? book.Root).SelfAndDescendants().Where(a => !a.IsRoot).ToList();
        var accountSet = scope is null ? null : new HashSet<Account>(accounts);

        foreach (var a in accounts)
        {
            if (a.Name.Contains(book.AccountSeparator, StringComparison.Ordinal))
                findings.Add(new(ScrubFindingKind.AccountNameContainsSeparator, ScrubSeverity.Warning, $"Account name '{a.Name}' contains the separator '{book.AccountSeparator}'.", false, a.Id));
            if (a.Parent is { } p && !AccountTypeRules.CanBeChildOf(a.Type, p.Type))
                findings.Add(new(ScrubFindingKind.IncompatibleParentType, ScrubSeverity.Warning, $"{a.Type} account '{a.FullName}' is under a {p.Type} parent.", false, a.Id));
            if (a.Commodity is null)
                findings.Add(new(ScrubFindingKind.AccountWithoutCommodity, ScrubSeverity.Error, $"Account '{a.FullName}' has no commodity.", false, a.Id));
            if (a.Placeholder && a.HasSplits)
                findings.Add(new(ScrubFindingKind.PostingToPlaceholder, ScrubSeverity.Info, $"Placeholder account '{a.FullName}' has postings.", false, a.Id));
            if (a.Parent is { } parent && parent.Children.Any(o => !ReferenceEquals(o, a) && o.Name == a.Name && o.Id.CompareTo(a.Id) < 0))
                findings.Add(new(ScrubFindingKind.DuplicateSiblingName, ScrubSeverity.Warning, $"More than one account is named '{a.FullName}'.", false, a.Id));
        }

        var txns = book.Transactions.Where(t => accountSet is null || t.Splits.Any(s => s.Account is not null && accountSet.Contains(s.Account))).ToList();
        bool aborted = false;
        for (int i = 0; i < txns.Count; i++)
        {
            if (cancellation.IsCancellationRequested) { aborted = true; break; }
            var t = txns[i];
            var found = CheckTransaction(t);
            if (!dryRun && found.Any(f => f.Fixable))
            {
                t.BeginEditInternal(overrideReadOnly: true, preserveApproval: true, system: true, note: "scrub", forceScrub: true, operation: TransactionOperation.Scrub);
                try
                {
                    if (found.Any(f => f.Kind == ScrubFindingKind.NonCurrencyTransactionCurrency)) ScrubCurrency(t);
                    if (found.Any(f => f.Kind == ScrubFindingKind.DanglingReversalLink)) t.ClearDanglingReversalLinks();
                    t.Commit();
                    found = found.Select(f => f.Fixable ? f with { Fixed = true } : f).ToList();
                }
                catch { if (t.IsEditing) t.Rollback(); throw; }
            }
            findings.AddRange(found);
            progress?.Report((i + 1) / (double)txns.Count);
        }
        return new ScrubReport(findings, dryRun, aborted);
    }

    /// <summary>Dry-run analysis of one transaction: reports what a repair would change, without changing anything.</summary>
    public static IReadOnlyList<ScrubFinding> CheckTransaction(Transaction t)
    {
        var list = new List<ScrubFinding>();
        string label = $"{Transaction.Iso(t.PostedDate)} '{t.Description}'";
        if (!t.Currency.IsCurrency)
            list.Add(new(ScrubFindingKind.NonCurrencyTransactionCurrency, ScrubSeverity.Error, $"Transaction {label} is denominated in non-currency {t.Currency.UniqueName}.", true, null, t.Id));
        foreach (var s in t.Splits)
        {
            if (s.Account is null)
            {
                list.Add(new(ScrubFindingKind.OrphanSplit, ScrubSeverity.Error, $"A split of transaction {label} has no account.", true, null, t.Id, s.Id));
                continue;
            }
            if (IsEmptyImbalanceSplit(s))
                list.Add(new(ScrubFindingKind.EmptyImbalanceSplit, ScrubSeverity.Info, $"Empty balancing split in transaction {label}.", true, s.Account.Id, t.Id, s.Id));
            else if (HasAmountValueMismatch(s))
                list.Add(new(ScrubFindingKind.AmountValueMismatch, ScrubSeverity.Error, $"Amount {s.Amount} differs from value {s.Value} in '{s.Account.FullName}' ({label}).", true, s.Account.Id, t.Id, s.Id));
        }
        if (!t.IsBalanced)
            list.Add(new(ScrubFindingKind.UnbalancedTransaction, ScrubSeverity.Error, $"Transaction {label} is out of balance by {t.ImbalanceValue()} {t.Currency.Mnemonic}.", true, null, t.Id));
        if (t.ReversedBy is { } rb && t.Book.FindTransaction(rb) is null)
            list.Add(new(ScrubFindingKind.DanglingReversalLink, ScrubSeverity.Info, $"Transaction {label} refers to a missing reversing transaction.", true, null, t.Id));
        if (t.ReversalOf is { } ro && t.Book.FindTransaction(ro) is null)
            list.Add(new(ScrubFindingKind.DanglingReversalLink, ScrubSeverity.Info, $"Transaction {label} reverses a missing transaction.", true, null, t.Id));
        return list;
    }

    private static bool SameCommodityAsCurrency(Split s) => s.Account?.Commodity is { } c && c.Equiv(s.Transaction.Currency);

    private static bool IsEmptyImbalanceSplit(Split s) =>
        SameCommodityAsCurrency(s) && s.Amount.IsZero && s.Value.IsZero && s.Memo.Length == 0 && s.Action.Length == 0
        && s.ReconcileState != ReconcileState.Voided
        && s.Account!.Type == AccountType.Bank && s.Account.Name == ImbalanceAccountName(s.Transaction.Currency);

    private static bool HasAmountValueMismatch(Split s)
    {
        if (!SameCommodityAsCurrency(s)) return false;
        long den = Math.Min(s.Account!.Scu, s.Transaction.Currency.Fraction);
        return !Rational.Same(s.Amount, s.Value, den);
    }

    /// <summary>
    /// Scrubs one split (orphan fix, empty balancing split removal, amount = value when commodities match).
    /// Returns true when something changed (or, with <paramref name="dryRun"/>, would change).
    /// The transaction must be in an edit unless <paramref name="dryRun"/> is true.
    /// </summary>
    public static bool ScrubSplit(Split split, bool dryRun = false)
    {
        if (dryRun) return split.Account is null || IsEmptyImbalanceSplit(split) || HasAmountValueMismatch(split);
        split.Transaction.RequireEditing();
        return ScrubSplitCore(split);
    }

    private static bool ScrubSplitCore(Split s)
    {
        var t = s.Transaction;
        bool changed = false;
        if (s.Account is null)
        {
            s.Account = GetOrMakeTopLevel(t.Book, OrphanAccountName(t.Currency), AccountType.Bank, t.Currency);
            changed = true;
        }
        if (!SameCommodityAsCurrency(s)) return changed;
        if (IsEmptyImbalanceSplit(s)) { t.RemoveSplitInternal(s); return true; }
        if (HasAmountValueMismatch(s)) { s.SetAmountLenient(s.Value); changed = true; }
        return changed;
    }

    /// <summary>Assigns every account-less split to the "Orphan-CUR" account. Requires an open edit.</summary>
    public static void ScrubOrphans(Transaction t)
    {
        t.RequireEditing();
        foreach (var s in t.Splits.Where(s => s.Account is null).ToList())
            s.Account = GetOrMakeTopLevel(t.Book, OrphanAccountName(t.Currency), AccountType.Bank, t.Currency);
    }

    /// <summary>
    /// Balances the transaction: adds/adjusts a balancing split in <paramref name="preferredBalancingAccount"/> (when it is in
    /// the transaction currency) or in "Imbalance-CUR"; with trading accounts enabled also rebuilds the trading splits.
    /// Requires an open edit.
    /// </summary>
    public static void ScrubImbalance(Transaction t, Account? preferredBalancingAccount = null)
    {
        t.RequireEditing();
        foreach (var s in t.Splits.ToList()) ScrubSplitCore(s);
        if (!t.IsBalanced) BalanceCore(t, preferredBalancingAccount);
    }

    internal static void ScrubForCommit(Transaction t) => ScrubImbalance(t);

    private static void BalanceCore(Transaction t, Account? preferred)
    {
        var book = t.Book;
        if (!book.UseTradingAccounts) { AddImbalanceSplit(t, preferred); return; }

        foreach (var s in t.Splits.Where(s => s.Account?.Type == AccountType.Trading).ToList()) t.RemoveSplitInternal(s);
        AddImbalanceSplit(t, preferred);

        var imbalances = t.Imbalances();
        var cur = t.Currency;
        // value posted per foreign commodity by the ordinary splits
        var valueByCommodity = new Dictionary<Commodity, Rational>();
        foreach (var s in t.Splits)
            if (s.Account?.Commodity is { } c && !c.Equiv(cur))
                valueByCommodity[c] = (valueByCommodity.TryGetValue(c, out var v) ? v : Rational.Zero) + s.Value;

        var commodities = imbalances.Keys.Concat(valueByCommodity.Where(kv => !kv.Value.IsZero).Select(kv => kv.Key)).Distinct().ToList();
        foreach (var c in commodities)
        {
            var amount = imbalances.TryGetValue(c, out var imb) ? imb.Negate().ConvertTo(c.Fraction, RoundingMode.HalfUp) : new Rational(0, c.Fraction);
            var value = c.Equiv(cur) ? amount : (valueByCommodity.TryGetValue(c, out var v) ? v.Negate() : Rational.Zero);
            if (amount.IsZero && value.IsZero) continue;
            var account = GetTradingAccount(book, c);
            var split = t.AddSplit(account, amount, Rational.Zero);
            split.SetValueLenient(value);
        }
    }

    private static void AddImbalanceSplit(Transaction t, Account? preferred)
    {
        var imbalance = t.ImbalanceValue();
        if (imbalance.IsZero) return;
        var cur = t.Currency;
        var account = preferred?.Commodity is { } pc && pc.Equiv(cur) ? preferred : GetOrMakeTopLevel(t.Book, ImbalanceAccountName(cur), AccountType.Bank, cur);
        var split = t.FindSplit(account) ?? t.AddSplit(account, Rational.Zero, Rational.Zero);
        var newValue = split.Value - imbalance;
        split.SetValueLenient(newValue);
        split.SetAmountLenient(split.Value);
        if (split.Value.IsZero && split.Memo.Length == 0 && split.Action.Length == 0) t.RemoveSplitInternal(split);
    }

    /// <summary>
    /// If the transaction currency is not a currency, replaces it by the most common currency among its ordinary
    /// splits (weight 3 for accounts in a currency, 1 for the nearest currency-denominated ancestor), then makes
    /// amount = value for splits in that currency. Requires an open edit.
    /// </summary>
    public static void ScrubCurrency(Transaction t)
    {
        t.RequireEditing();
        if (!t.Currency.IsCurrency)
        {
            var weights = new Dictionary<Commodity, int>();
            foreach (var s in t.Splits)
            {
                if (s.Account is null || s.Account.Type == AccountType.Trading) continue;
                if (s.Account.Commodity is { IsCurrency: true } c) weights[c] = weights.GetValueOrDefault(c) + 3;
                else if (s.Account.Ancestors().Select(a => a.Commodity).FirstOrDefault(ac => ac is { IsCurrency: true }) is { } anc) weights[anc] = weights.GetValueOrDefault(anc) + 1;
            }
            var chosen = weights.Count > 0 ? weights.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key.UniqueName, StringComparer.Ordinal).First().Key
                : t.Splits.FirstOrDefault()?.Account?.Commodity;
            if (chosen is null || chosen.Equiv(t.Currency)) return;
            t.SetCurrencyRaw(chosen);
            foreach (var s in t.Splits) s.RerollValueFraction();
        }
        foreach (var s in t.Splits)
            if (SameCommodityAsCurrency(s) && s.Amount != s.Value) s.SetAmountLenient(s.Value);
    }

    /// <summary>Finds (anywhere in the tree) or creates (at top level) an account by name, type and commodity.</summary>
    public static Account GetOrMakeTopLevel(Book book, string name, AccountType type, Commodity commodity)
    {
        var matches = book.Root.Descendants().Where(a => a.Type == type && a.Name == name && a.Commodity is { } c && c.Equiv(commodity)).ToList();
        if (matches.Count > 0) return matches.FirstOrDefault(a => a.Parent!.IsRoot) ?? matches[0];
        return book.CreateAccount(name, type, commodity);
    }

    /// <summary>Finds or creates the trading account "Trading:NAMESPACE:MNEMONIC" for a commodity.</summary>
    public static Account GetTradingAccount(Book book, Commodity commodity)
    {
        Account Child(Account parent, string name, Commodity c, bool placeholder)
        {
            var a = parent.Children.FirstOrDefault(x => x.Type == AccountType.Trading && x.Name == name);
            if (a is null)
            {
                a = book.CreateAccount(name, AccountType.Trading, c, parent);
                if (placeholder) a.Placeholder = true;
            }
            return a;
        }
        var top = Child(book.Root, "Trading", book.DefaultCurrency, true);
        var ns = Child(top, commodity.Namespace, book.DefaultCurrency, true);
        return Child(ns, commodity.Mnemonic, commodity, false);
    }
}

/// <summary>Period-closing entries: zeroes income and expense accounts into equity.</summary>
public static class BookCloser
{
    /// <summary>
    /// Closes the books as of <paramref name="closingDate"/>: for income accounts, then for expense accounts, creates
    /// one closing transaction per commodity that zeroes every account's balance at the end of that day and posts the
    /// total to the given equity account (or, when several commodities are involved or the commodity differs from the
    /// equity account's, to a child equity account named after the commodity). Returns the created transactions.
    /// </summary>
    /// <exception cref="AccountingException">An equity account is missing or not of type Equity.</exception>
    public static IReadOnlyList<Transaction> Close(Book book, DateOnly closingDate, string description, Account incomeEquity, Account expenseEquity)
    {
        ArgumentNullException.ThrowIfNull(book);
        book.EnsureWritable();
        foreach (var e in new[] { incomeEquity, expenseEquity })
            if (e is null || e.Type != AccountType.Equity || !ReferenceEquals(e.Book, book))
                throw new AccountingException(ErrorCode.InvalidArgument, "Both closing targets must be Equity accounts of this book.");
        var created = new List<Transaction>();
        created.AddRange(CloseType(book, closingDate, description, AccountType.Income, incomeEquity));
        created.AddRange(CloseType(book, closingDate, description, AccountType.Expense, expenseEquity));
        book.Journal.RecordEvent("book.closed", $"Books closed as of {Transaction.Iso(closingDate)}: {created.Count} closing transaction(s).");
        return created;
    }

    private static IEnumerable<Transaction> CloseType(Book book, DateOnly date, string description, AccountType type, Account equity)
    {
        var groups = book.Root.Descendants()
            .Where(a => a.Type == type && a.Commodity is not null)
            .Select(a => (Account: a, Balance: a.GetBalanceAsOf(date)))
            .Where(x => !x.Balance.IsZero)
            .GroupBy(x => x.Account.Commodity!)
            .ToList();
        var result = new List<Transaction>();
        foreach (var g in groups)
        {
            var commodity = g.Key;
            var t = book.NewTransaction(commodity, date, description, overrideReadOnly: true);
            t.IsClosing = true;
            var total = new Rational(0, commodity.Fraction);
            foreach (var (account, balance) in g)
            {
                t.AddSplit(account, balance.Negate(), balance.Negate());
                total += balance;
            }
            Account target = groups.Count == 1 && equity.Commodity is { } ec && ec.Equiv(commodity)
                ? equity
                : equity.Children.FirstOrDefault(c => c.Type == AccountType.Equity && c.Name == commodity.Mnemonic && c.Commodity is { } cc && cc.Equiv(commodity))
                  ?? book.CreateAccount(commodity.Mnemonic, AccountType.Equity, commodity, equity);
            t.AddSplit(target, total, total);
            t.Commit();
            result.Add(t);
        }
        return result;
    }
}
