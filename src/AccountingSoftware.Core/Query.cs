namespace AccountingSoftware.Core;

/// <summary>Comparison operators for query terms.</summary>
public enum CompareOp
{
    /// <summary>&lt;</summary>
    LessThan,
    /// <summary>&lt;=</summary>
    LessOrEqual,
    /// <summary>==</summary>
    Equal,
    /// <summary>&gt;</summary>
    GreaterThan,
    /// <summary>&gt;=</summary>
    GreaterOrEqual,
    /// <summary>!=</summary>
    NotEqual,
}

/// <summary>How a set of accounts is matched against a split's transaction.</summary>
public enum AccountMatch
{
    /// <summary>The split itself is in one of the accounts.</summary>
    Any,
    /// <summary>The split's transaction has a split in every one of the accounts.</summary>
    All,
    /// <summary>The split's transaction has no split in any of the accounts.</summary>
    None,
}

/// <summary>Sign filter for numeric query terms.</summary>
public enum SignMatch
{
    /// <summary>Either sign.</summary>
    Any,
    /// <summary>Positive (debit) only.</summary>
    Debit,
    /// <summary>Negative (credit) only.</summary>
    Credit,
}

/// <summary>
/// An immutable, composable predicate over splits. Build with the fluent methods (each returns a new query that
/// ANDs the term), combine with <see cref="Or"/>/<see cref="Not"/>/<see cref="Xor"/>, then <see cref="Run"/> it
/// against a book. For anything not covered, use <see cref="Where"/> or plain LINQ over <see cref="Book.Splits"/>.
/// </summary>
public sealed class SplitQuery
{
    private readonly Func<Split, bool> _predicate;
    private readonly Comparison<Split>? _order;
    private readonly int _max;

    private SplitQuery(Func<Split, bool> predicate, Comparison<Split>? order = null, int max = 0) { _predicate = predicate; _order = order; _max = max; }

    /// <summary>Matches every split.</summary>
    public static SplitQuery All { get; } = new(_ => true);

    private SplitQuery AndTerm(Func<Split, bool> term) { var p = _predicate; return new SplitQuery(s => p(s) && term(s), _order, _max); }

    /// <summary>True when the split satisfies the query.</summary>
    public bool Matches(Split split) => _predicate(split);

    /// <summary>ANDs an arbitrary predicate.</summary>
    public SplitQuery Where(Func<Split, bool> predicate) => AndTerm(predicate);
    /// <summary>Both queries must match.</summary>
    public SplitQuery And(SplitQuery other) => AndTerm(other._predicate);
    /// <summary>Either query matches.</summary>
    public SplitQuery Or(SplitQuery other) { var p = _predicate; var o = other._predicate; return new SplitQuery(s => p(s) || o(s), _order, _max); }
    /// <summary>Exactly one of the queries matches.</summary>
    public SplitQuery Xor(SplitQuery other) { var p = _predicate; var o = other._predicate; return new SplitQuery(s => p(s) ^ o(s), _order, _max); }
    /// <summary>Not both match.</summary>
    public SplitQuery Nand(SplitQuery other) => And(other).Not();
    /// <summary>Neither matches.</summary>
    public SplitQuery Nor(SplitQuery other) => Or(other).Not();
    /// <summary>Negation.</summary>
    public SplitQuery Not() { var p = _predicate; return new SplitQuery(s => !p(s), _order, _max); }

    /// <summary>Restricts by account set.</summary>
    /// <param name="accounts">The accounts.</param>
    /// <param name="match">Any: split is in one of them; All: its transaction touches all; None: its transaction touches none.</param>
    /// <param name="includeDescendants">Also include all sub-accounts of the given accounts.</param>
    public SplitQuery InAccounts(IEnumerable<Account> accounts, AccountMatch match = AccountMatch.Any, bool includeDescendants = false)
    {
        var set = new HashSet<Account>(includeDescendants ? accounts.SelectMany(a => a.SelfAndDescendants()) : accounts);
        return match switch
        {
            AccountMatch.Any => AndTerm(s => s.Account is not null && set.Contains(s.Account)),
            AccountMatch.All => AndTerm(s => set.All(a => s.Transaction.Splits.Any(x => ReferenceEquals(x.Account, a)))),
            _ => AndTerm(s => !s.Transaction.Splits.Any(x => x.Account is not null && set.Contains(x.Account))),
        };
    }

    /// <summary>Restricts to one account (optionally with its sub-accounts).</summary>
    public SplitQuery InAccount(Account account, bool includeDescendants = false) => InAccounts(new[] { account }, AccountMatch.Any, includeDescendants);

    /// <summary>Posted date within the inclusive range; a null bound is open.</summary>
    public SplitQuery PostedBetween(DateOnly? from, DateOnly? to) =>
        AndTerm(s => (from is null || s.Transaction.PostedDate >= from) && (to is null || s.Transaction.PostedDate <= to));
    /// <summary>Posted on exactly this day.</summary>
    public SplitQuery PostedOn(DateOnly date) => PostedBetween(date, date);

    private static bool Has(string? text, string needle, bool ignoreCase) =>
        (text ?? "").Contains(needle, ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>Transaction description contains the text.</summary>
    public SplitQuery DescriptionContains(string text, bool ignoreCase = true) => AndTerm(s => Has(s.Transaction.Description, text, ignoreCase));
    /// <summary>Transaction notes contain the text.</summary>
    public SplitQuery NotesContain(string text, bool ignoreCase = true) => AndTerm(s => Has(s.Transaction.Notes, text, ignoreCase));
    /// <summary>Split memo contains the text.</summary>
    public SplitQuery MemoContains(string text, bool ignoreCase = true) => AndTerm(s => Has(s.Memo, text, ignoreCase));
    /// <summary>Transaction number contains the text.</summary>
    public SplitQuery NumContains(string text, bool ignoreCase = true) => AndTerm(s => Has(s.Transaction.Num, text, ignoreCase));
    /// <summary>Split action contains the text.</summary>
    public SplitQuery ActionContains(string text, bool ignoreCase = true) => AndTerm(s => Has(s.Action, text, ignoreCase));

    private static bool Compare(Rational actual, CompareOp op, Rational operand, SignMatch sign)
    {
        if (sign == SignMatch.Debit && !actual.IsPositive) return false;
        if (sign == SignMatch.Credit && !actual.IsNegative) return false;
        int c = (sign == SignMatch.Any ? actual : actual.Abs()).CompareTo(sign == SignMatch.Any ? operand : operand.Abs());
        return op switch
        {
            CompareOp.LessThan => c < 0,
            CompareOp.LessOrEqual => c <= 0,
            CompareOp.Equal => c == 0,
            CompareOp.GreaterThan => c > 0,
            CompareOp.GreaterOrEqual => c >= 0,
            _ => c != 0,
        };
    }

    /// <summary>Compares the split amount. With a sign filter the comparison uses absolute values.</summary>
    public SplitQuery Amount(CompareOp op, Rational operand, SignMatch sign = SignMatch.Any) => AndTerm(s => Compare(s.Amount, op, operand, sign));
    /// <summary>Compares the split value. With a sign filter the comparison uses absolute values.</summary>
    public SplitQuery Value(CompareOp op, Rational operand, SignMatch sign = SignMatch.Any) => AndTerm(s => Compare(s.Value, op, operand, sign));
    /// <summary>Reconcile state is one of the flagged states.</summary>
    public SplitQuery State(ReconcileFlags flags) => AndTerm(s => flags.Matches(s.ReconcileState));
    /// <summary>Transaction is (not) balanced.</summary>
    public SplitQuery Balanced(bool balanced = true) => AndTerm(s => s.Transaction.IsBalanced == balanced);
    /// <summary>Transaction is (not) a closing entry.</summary>
    public SplitQuery Closing(bool closing = true) => AndTerm(s => s.Transaction.IsClosing == closing);
    /// <summary>Transaction is (not) voided.</summary>
    public SplitQuery Voided(bool voided = true) => AndTerm(s => s.Transaction.IsVoided == voided);
    /// <summary>Transaction was entered by the given user.</summary>
    public SplitQuery EnteredBy(string user) => AndTerm(s => string.Equals(s.Transaction.EnteredBy, user, StringComparison.Ordinal));

    /// <summary>Sets the result order (default: standard split order).</summary>
    public SplitQuery OrderBy(Comparison<Split> comparison) => new(_predicate, comparison, _max);
    /// <summary>Limits the number of results (0 = unlimited).</summary>
    public SplitQuery Take(int maxResults) => new(_predicate, _order, Math.Max(0, maxResults));

    /// <summary>Runs the query over all committed splits of the book.</summary>
    public IReadOnlyList<Split> Run(Book book)
    {
        var list = book.Splits.Where(_predicate).ToList();
        list.Sort(_order ?? Ordering.CompareSplits);
        return _max > 0 && list.Count > _max ? list.GetRange(0, _max) : list;
    }

    /// <summary>Runs the query and returns the distinct transactions of the matching splits, in result order.</summary>
    public IReadOnlyList<Transaction> RunTransactions(Book book) => Run(book).Select(s => s.Transaction).Distinct().ToList();
}
