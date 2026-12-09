using System.Text.RegularExpressions;
using AccountingSoftware.Core;

namespace AccountingSoftware.Reconciliation;

/// <summary>Fields the find-transactions dialog can search.</summary>
public enum FindField
{
    /// <summary>Transaction description.</summary>
    Description,
    /// <summary>Transaction notes.</summary>
    Notes,
    /// <summary>Split memo.</summary>
    Memo,
    /// <summary>Any of description, notes or memo.</summary>
    DescriptionNotesOrMemo,
    /// <summary>Transaction number ("Transaction Number" when the book uses the split action for Num).</summary>
    Number,
    /// <summary>Split action ("Number/Action" when the book uses the split action for Num).</summary>
    Action,
    /// <summary>Date the split was reconciled.</summary>
    DateReconciled,
    /// <summary>Posted date.</summary>
    DatePosted,
    /// <summary>Split value (transaction currency).</summary>
    Value,
    /// <summary>Split amount (shares, account commodity).</summary>
    Shares,
    /// <summary>Share price (value / amount).</summary>
    SharePrice,
    /// <summary>Reconcile state is one of a set.</summary>
    Reconcile,
    /// <summary>The transaction is (not) a closing entry.</summary>
    ClosingEntries,
    /// <summary>The transaction is (not) balanced.</summary>
    Balanced,
    /// <summary>The split's account matches any / none of a set.</summary>
    Account,
    /// <summary>The transaction has splits in all accounts of a set.</summary>
    AllAccounts,
}

/// <summary>How text is compared.</summary>
public enum TextMatch
{
    /// <summary>Contains the text.</summary>
    Contains,
    /// <summary>Does not contain the text.</summary>
    DoesNotContain,
    /// <summary>Equals the text.</summary>
    Equals,
    /// <summary>Matches the regular expression.</summary>
    MatchesRegex,
    /// <summary>Does not match the regular expression.</summary>
    DoesNotMatchRegex,
}

/// <summary>How a new search combines with the current results.</summary>
public enum SearchMode
{
    /// <summary>Start over.</summary>
    NewSearch,
    /// <summary>Keep only current results that also match.</summary>
    RefineCurrent,
    /// <summary>Add the matches to the current results.</summary>
    AddToCurrent,
    /// <summary>Remove the matches from the current results.</summary>
    DeleteFromCurrent,
}

/// <summary>One criterion of a find. Create with the static factories.</summary>
public sealed class FindCriterion
{
    private FindCriterion(FindField field, Func<Split, bool> predicate, string description) { Field = field; Predicate = predicate; Description = description; }

    /// <summary>The field searched.</summary>
    public FindField Field { get; }
    /// <summary>Human-readable form, e.g. "Description contains 'rent'".</summary>
    public string Description { get; }
    internal Func<Split, bool> Predicate { get; }

    /// <summary>
    /// A text criterion for Description, Notes, Memo, DescriptionNotesOrMemo, Number or Action.
    /// </summary>
    /// <exception cref="AccountingException">A non-text field or an invalid regular expression.</exception>
    public static FindCriterion Text(FindField field, string text, TextMatch match = TextMatch.Contains, bool caseSensitive = false)
    {
        text ??= "";
        Func<Split, IEnumerable<string?>> values = field switch
        {
            FindField.Description => s => new[] { s.Transaction.Description },
            FindField.Notes => s => new[] { s.Transaction.Notes },
            FindField.Memo => s => new[] { s.Memo },
            FindField.DescriptionNotesOrMemo => s => new[] { s.Transaction.Description, s.Transaction.Notes, s.Memo },
            FindField.Number => s => new[] { s.Transaction.Num },
            FindField.Action => s => new[] { s.Action },
            _ => throw new AccountingException(ErrorCode.InvalidArgument, $"{field} is not a text field."),
        };
        var comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        Func<string, bool> test;
        switch (match)
        {
            case TextMatch.Contains: test = v => v.Contains(text, comparison); break;
            case TextMatch.DoesNotContain: test = v => !v.Contains(text, comparison); break;
            case TextMatch.Equals: test = v => string.Equals(v, text, comparison); break;
            default:
                Regex regex;
                try { regex = new Regex(text, (caseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase) | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)); }
                catch (ArgumentException e) { throw new AccountingException(ErrorCode.InvalidArgument, $"'{text}' is not a valid regular expression.", e); }
                bool Safe(string v) { try { return regex.IsMatch(v); } catch (RegexMatchTimeoutException) { return false; } }
                test = match == TextMatch.MatchesRegex ? Safe : v => !Safe(v);
                break;
        }
        bool negative = match is TextMatch.DoesNotContain or TextMatch.DoesNotMatchRegex;
        return new FindCriterion(field,
            negative ? s => values(s).All(v => test(v ?? "")) : s => values(s).Any(v => test(v ?? "")),
            $"{field} {match} '{text}'");
    }

    /// <summary>A date criterion for DatePosted or DateReconciled (splits never reconciled do not match the latter).</summary>
    public static FindCriterion Date(FindField field, CompareOp op, DateOnly date)
    {
        if (field is not (FindField.DatePosted or FindField.DateReconciled))
            throw new AccountingException(ErrorCode.InvalidArgument, $"{field} is not a date field.");
        return new FindCriterion(field, s =>
        {
            DateOnly? actual = field == FindField.DatePosted ? s.Transaction.PostedDate : s.ReconciledDate;
            return actual is { } a && Compare(a.CompareTo(date), op);
        }, $"{field} {op} {ReconciliationService.Iso(date)}");
    }

    /// <summary>An inclusive date range on DatePosted or DateReconciled; a null bound is open.</summary>
    public static FindCriterion DateBetween(FindField field, DateOnly? from, DateOnly? to)
    {
        if (field is not (FindField.DatePosted or FindField.DateReconciled))
            throw new AccountingException(ErrorCode.InvalidArgument, $"{field} is not a date field.");
        return new FindCriterion(field, s =>
        {
            DateOnly? actual = field == FindField.DatePosted ? s.Transaction.PostedDate : s.ReconciledDate;
            return actual is { } a && (from is null || a >= from) && (to is null || a <= to);
        }, $"{field} between {from?.ToString("yyyy-MM-dd")} and {to?.ToString("yyyy-MM-dd")}");
    }

    /// <summary>
    /// A numeric criterion for Value, Shares or SharePrice. With a sign filter (debit / credit) the comparison
    /// uses absolute values, as in the kernel query.
    /// </summary>
    public static FindCriterion Number(FindField field, CompareOp op, Rational operand, SignMatch sign = SignMatch.Any)
    {
        Func<Split, Rational> value = field switch
        {
            FindField.Value => s => s.Value,
            FindField.Shares => s => s.Amount,
            FindField.SharePrice => s => s.SharePrice,
            _ => throw new AccountingException(ErrorCode.InvalidArgument, $"{field} is not a numeric field."),
        };
        return new FindCriterion(field, s =>
        {
            var actual = value(s);
            if (sign == SignMatch.Debit && !actual.IsPositive) return false;
            if (sign == SignMatch.Credit && !actual.IsNegative) return false;
            int c = sign == SignMatch.Any ? actual.CompareTo(operand) : actual.Abs().CompareTo(operand.Abs());
            return Compare(c, op);
        }, $"{field} {op} {operand}");
    }

    /// <summary>Reconcile state is one of the flagged states.</summary>
    public static FindCriterion Reconcile(ReconcileFlags states) =>
        new(FindField.Reconcile, s => states.Matches(s.ReconcileState), $"Reconcile in {states}");

    /// <summary>The transaction is (or is not) a closing entry.</summary>
    public static FindCriterion ClosingEntries(bool isClosing = true) =>
        new(FindField.ClosingEntries, s => s.Transaction.IsClosing == isClosing, $"Closing entries is {isClosing}");

    /// <summary>The transaction is (or is not) balanced.</summary>
    public static FindCriterion Balanced(bool isBalanced = true) =>
        new(FindField.Balanced, s => s.Transaction.IsBalanced == isBalanced, $"Balanced is {isBalanced}");

    /// <summary>The split's account is one of the accounts (<paramref name="matchesAny"/>) or none of them.</summary>
    public static FindCriterion Account(IEnumerable<Core.Account> accounts, bool matchesAny = true, bool includeDescendants = false)
    {
        var set = new HashSet<Core.Account>(includeDescendants ? accounts.SelectMany(a => a.SelfAndDescendants()) : accounts);
        return new FindCriterion(FindField.Account, s => (s.Account is not null && set.Contains(s.Account)) == matchesAny,
            $"Account {(matchesAny ? "matches any of" : "matches none of")} {set.Count} account(s)");
    }

    /// <summary>The split's transaction has splits in every one of the accounts.</summary>
    public static FindCriterion AllAccounts(IEnumerable<Core.Account> accounts)
    {
        var set = accounts.Distinct().ToList();
        return new FindCriterion(FindField.AllAccounts, s => set.All(a => s.Transaction.Splits.Any(x => ReferenceEquals(x.Account, a))),
            $"All accounts match all of {set.Count} account(s)");
    }

    private static bool Compare(int c, CompareOp op) => op switch
    {
        CompareOp.LessThan => c < 0,
        CompareOp.LessOrEqual => c <= 0,
        CompareOp.Equal => c == 0,
        CompareOp.GreaterThan => c > 0,
        CompareOp.GreaterOrEqual => c >= 0,
        _ => c != 0,
    };
}

/// <summary>A find request: criteria combined with "all" or "any".</summary>
public sealed record FindRequest
{
    /// <summary>The criteria.</summary>
    public IReadOnlyList<FindCriterion> Criteria { get; init; } = Array.Empty<FindCriterion>();
    /// <summary>True (default): every criterion must match; false: any criterion.</summary>
    public bool MatchAll { get; init; } = true;
    /// <summary>How to combine with the current results.</summary>
    public SearchMode Mode { get; init; } = SearchMode.NewSearch;
    /// <summary>Include splits of voided transactions (default true).</summary>
    public bool IncludeVoided { get; init; } = true;
    /// <summary>Maximum number of splits returned; 0 = no limit.</summary>
    public int MaxResults { get; init; }

    /// <summary>A request with the given criteria (match all).</summary>
    public static FindRequest All(params FindCriterion[] criteria) => new() { Criteria = criteria };
    /// <summary>A request with the given criteria (match any).</summary>
    public static FindRequest Any(params FindCriterion[] criteria) => new() { Criteria = criteria, MatchAll = false };
}

/// <summary>Results of a find: the matching splits and the query that produced them (for refining).</summary>
/// <param name="Splits">Matching splits in standard order.</param>
/// <param name="Query">The combined query; pass it back as base query to refine, add to or delete from the results.</param>
public sealed record FindResult(IReadOnlyList<Split> Splits, SplitQuery Query)
{
    /// <summary>The distinct transactions of the matching splits, in order.</summary>
    public IReadOnlyList<Transaction> Transactions => Splits.Select(s => s.Transaction).Distinct().ToList();
}

/// <summary>
/// The find-transactions facade over the kernel query: searches splits by the dialog's criteria, globally or
/// starting from a register's query, with the new / refine / add / delete combination modes.
/// </summary>
public sealed class TransactionSearch
{
    private readonly Book _book;

    /// <summary>Creates the search for a book.</summary>
    public TransactionSearch(Book book) => _book = book ?? throw new ArgumentNullException(nameof(book));

    /// <summary>Labels of the Number and Action criteria, which depend on the book's num-source option.</summary>
    public (string Number, string Action) NumberLabels => _book.UseSplitActionForNum ? ("Transaction Number", "Number/Action") : ("Number", "Action");

    /// <summary>The query of an account's register (the starting point when Find is opened from a register).</summary>
    public SplitQuery RegisterQuery(Account account, bool includeSubAccounts = false) => _book.Query().InAccount(account, includeSubAccounts);

    /// <summary>Turns a request into a kernel query (without the combination mode).</summary>
    public SplitQuery BuildQuery(FindRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var predicates = request.Criteria.Select(c => c.Predicate).ToList();
        bool all = request.MatchAll;
        var query = predicates.Count == 0
            ? SplitQuery.All
            : SplitQuery.All.Where(s => all ? predicates.All(p => p(s)) : predicates.Any(p => p(s)));
        if (!request.IncludeVoided) query = query.Voided(false);
        return query;
    }

    /// <summary>
    /// Runs a find.
    /// </summary>
    /// <param name="request">Criteria and combination mode.</param>
    /// <param name="current">
    /// The query of the current results (or of the originating register). Required for every mode except
    /// <see cref="SearchMode.NewSearch"/>; with NewSearch it limits the search to that register when given via
    /// <paramref name="scope"/> instead.
    /// </param>
    /// <param name="scope">Optional permanent restriction (e.g. the register the dialog was opened from).</param>
    public FindResult Find(FindRequest request, SplitQuery? current = null, SplitQuery? scope = null)
    {
        var criteria = BuildQuery(request);
        SplitQuery combined = request.Mode switch
        {
            SearchMode.NewSearch => criteria,
            SearchMode.RefineCurrent => Need(current).And(criteria),
            SearchMode.AddToCurrent => Need(current).Or(criteria),
            _ => Need(current).And(criteria.Not()),
        };
        if (scope is not null) combined = scope.And(combined);
        var run = request.MaxResults > 0 ? combined.Take(request.MaxResults) : combined;
        return new FindResult(run.Run(_book), combined);

        static SplitQuery Need(SplitQuery? q) => q ?? throw new AccountingException(ErrorCode.InvalidArgument, "This search mode needs the current results.");
    }

    /// <summary>Shortcut: all splits matching every criterion in the whole book.</summary>
    public IReadOnlyList<Split> Find(params FindCriterion[] criteria) => Find(FindRequest.All(criteria)).Splits;
}
