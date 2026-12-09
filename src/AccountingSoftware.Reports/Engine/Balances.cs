using AccountingSoftware.Core;

namespace AccountingSoftware.Reports;

/// <summary>Balance primitives shared by all reports. Dates are inclusive calendar days; voided splits never count.</summary>
public static class Balances
{
    /// <summary>Native-commodity balances of the accounts (own splits only) on or before <paramref name="asOf"/>.</summary>
    public static CommodityCollector BalanceAt(IEnumerable<Account> accounts, DateOnly asOf, bool includeClosing = true)
    {
        var c = new CommodityCollector();
        foreach (var a in accounts)
            if (a.Commodity is { } com) c.Add(com, a.GetBalanceAsOf(asOf, includeClosing ? BalanceKind.Total : BalanceKind.NoClosing));
        return c;
    }

    /// <summary>Balance of one account alone as a collector.</summary>
    public static CommodityCollector BalanceAt(Account account, DateOnly asOf, bool includeClosing = true) => BalanceAt(new[] { account }, asOf, includeClosing);

    /// <summary>Book cost: sum of split values, keyed by transaction currency, on or before <paramref name="asOf"/>.</summary>
    public static CommodityCollector CostValueAt(IEnumerable<Account> accounts, DateOnly asOf) => ValueChange(accounts, null, asOf);

    /// <summary>Sum of split values (transaction-currency side) in the period, keyed by transaction currency.</summary>
    public static CommodityCollector ValueChange(IEnumerable<Account> accounts, DateOnly? from, DateOnly to, Func<Split, bool>? filter = null)
    {
        var c = new CommodityCollector();
        foreach (var a in accounts)
            foreach (var s in a.Splits)
            {
                var d = s.Transaction.PostedDate;
                if (d > to) break;
                if (from is { } f && d < f) continue;
                if (filter is not null && !filter(s)) continue;
                c.Add(s.Transaction.Currency, s.Value);
            }
        return c;
    }

    /// <summary>
    /// Sum of split amounts in the account commodity for splits posted in [<paramref name="from"/>, <paramref name="to"/>]
    /// (<paramref name="from"/> null = since inception). With <paramref name="onlyMatching"/> only splits of matching
    /// transactions count (closing flag ignored); otherwise transactions flagged as closing are left out unless
    /// <paramref name="includeClosing"/> is set.
    /// </summary>
    public static CommodityCollector PeriodChange(IEnumerable<Account> accounts, DateOnly? from, DateOnly to, bool includeClosing = false, TransactionPattern? onlyMatching = null)
    {
        var c = new CommodityCollector();
        foreach (var a in accounts)
        {
            if (a.Commodity is not { } com) continue;
            if (onlyMatching is null)
            {
                var kind = includeClosing ? BalanceKind.Total : BalanceKind.NoClosing;
                var end = a.GetBalanceAsOf(to, kind);
                c.Add(com, from is { } f && f > DateOnly.MinValue ? end - a.GetBalanceAsOf(f.AddDays(-1), kind) : end);
                continue;
            }
            var sum = Rational.Zero;
            foreach (var s in a.Splits)
            {
                var d = s.Transaction.PostedDate;
                if (d > to) break;
                if (from is { } f2 && d < f2) continue;
                if (onlyMatching.Matches(s.Transaction)) sum += s.Amount;
            }
            c.Add(com, sum);
        }
        return c;
    }

    /// <summary>Period change of one account.</summary>
    public static CommodityCollector PeriodChange(Account account, DateOnly? from, DateOnly to, bool includeClosing = false, TransactionPattern? onlyMatching = null) =>
        PeriodChange(new[] { account }, from, to, includeClosing, onlyMatching);

    /// <summary>All non-root accounts of the book in tree order (children sorted by code, type, name).</summary>
    public static List<Account> TreeOrder(Book book)
    {
        var list = new List<Account>();
        void Walk(Account a) { foreach (var c in a.SortedChildren()) { list.Add(c); Walk(c); } }
        Walk(book.Root);
        return list;
    }

    /// <summary>All accounts whose type is one of <paramref name="types"/>, in tree order.</summary>
    public static List<Account> OfTypes(Book book, params AccountType[] types) => TreeOrder(book).Where(a => Array.IndexOf(types, a.Type) >= 0).ToList();

    /// <summary>All accounts of the given classes, in tree order.</summary>
    public static List<Account> OfClasses(Book book, params AccountClass[] classes) => AccountClasses.Select(TreeOrder(book), classes);

    /// <summary>The distinct non-report-currency commodities used by the accounts, sorted by namespace then mnemonic.</summary>
    public static List<Commodity> ForeignCommodities(IEnumerable<Account> accounts, Commodity reportCurrency) => accounts
        .Select(a => a.Commodity).Where(c => c is not null && !c.Equiv(reportCurrency)).Select(c => c!).Distinct()
        .OrderBy(c => c.Namespace, StringComparer.Ordinal).ThenBy(c => c.Mnemonic, StringComparer.Ordinal).ToList();
}

/// <summary>Inputs of the hierarchical account table.</summary>
public sealed record AccountTableOptions
{
    /// <summary>First day of the balance window; null = since inception.</summary>
    public DateOnly? Start { get; init; }
    /// <summary>Last day of the balance window.</summary>
    public DateOnly End { get; init; }
    /// <summary>Number of levels shown; null = all.</summary>
    public int? DepthLimit { get; init; }
    /// <summary>What happens below the limit.</summary>
    public DepthLimitBehavior LimitBehavior { get; init; } = DepthLimitBehavior.Summarize;
    /// <summary>Emit "Total X" rows after a parent's children.</summary>
    public bool ParentSubtotals { get; init; }
    /// <summary>Keep accounts whose recursive balance is zero.</summary>
    public bool ShowZeroBalanceAccounts { get; init; } = true;
    /// <summary>Whether closing entries count.</summary>
    public BalanceMode BalanceMode { get; init; } = BalanceMode.PostClosing;
    /// <summary>Closing-entry pattern for <see cref="BalanceMode.PreClosing"/>.</summary>
    public TransactionPattern ClosingPattern { get; init; } = TransactionPattern.DefaultClosing;
    /// <summary>Replaces the balance computation entirely.</summary>
    public Func<Account, CommodityCollector>? CustomBalance { get; init; }
    /// <summary>Keeps an otherwise zero row (budget reports: the account has a budget).</summary>
    public Func<Account, bool>? KeepZeroRow { get; init; }
    /// <summary>Order of siblings; default by account code, type, name.</summary>
    public Comparison<Account>? Sort { get; init; }
}

/// <summary>One row of the account table: an account or the subtotal that closes a parent.</summary>
public sealed record AccountTableRow(Account Account, bool IsSubtotal, int DisplayDepth, int LogicalDepth,
    CommodityCollector OwnBalance, CommodityCollector RecursiveBalance, bool ChildrenDisplayed, bool AtDepthLimit)
{
    /// <summary>Row label: the account name, prefixed "Total " on subtotal rows.</summary>
    public string Label => IsSubtotal ? "Total " + Account.Name : Account.Name;

    /// <summary>The balance this row displays under the given modes; null = blank.</summary>
    public CommodityCollector? DisplayBalance(ParentBalanceMode parentMode, DepthLimitBehavior behavior)
    {
        if (IsSubtotal) return RecursiveBalance;
        bool leaf = Account.Children.Count == 0;
        if (AtDepthLimit && behavior == DepthLimitBehavior.Summarize) return RecursiveBalance;
        if (leaf) return OwnBalance;
        return parentMode switch
        {
            ParentBalanceMode.Recursive => RecursiveBalance,
            ParentBalanceMode.Omit => null,
            _ => OwnBalance,
        };
    }
}

/// <summary>Builds the hierarchical account table every statement report shares.</summary>
public static class AccountTable
{
    /// <summary>Builds the rows for the selected accounts.</summary>
    public static IReadOnlyList<AccountTableRow> Build(Book book, IReadOnlyCollection<Account> selected, AccountTableOptions o)
    {
        var set = new HashSet<Account>(selected);
        var own = new Dictionary<Account, CommodityCollector>();
        foreach (var a in set)
        {
            if (o.CustomBalance is not null) { own[a] = o.CustomBalance(a); continue; }
            var bal = Balances.PeriodChange(a, o.Start, o.End, includeClosing: true);
            if (o.BalanceMode == BalanceMode.PreClosing) bal.Merge(Balances.PeriodChange(a, o.Start, o.End, onlyMatching: o.ClosingPattern), negate: true);
            own[a] = bal;
        }
        var recursive = new Dictionary<Account, CommodityCollector>();
        CommodityCollector Recursive(Account a)
        {
            if (recursive.TryGetValue(a, out var r)) return r;
            r = own.TryGetValue(a, out var mine) ? mine.Clone() : new CommodityCollector();
            foreach (var c in a.Children) r.Merge(Recursive(c));
            return recursive[a] = r;
        }

        var rows = new List<AccountTableRow>();
        int limit = o.DepthLimit ?? int.MaxValue;
        Comparison<Account> sort = o.Sort ?? Ordering.CompareAccounts;

        bool Suppressed(Account a) => !o.ShowZeroBalanceAccounts && Recursive(a).IsAllZero && !(o.KeepZeroRow?.Invoke(a) ?? false);

        // returns the number of rows emitted for the subtree
        int Walk(Account parent, int logicalDepth)
        {
            int emitted = 0;
            var children = parent.Children.ToList();
            children.Sort(sort);
            foreach (var a in children)
            {
                bool isSelected = set.Contains(a);
                bool used = isSelected && (o.LimitBehavior == DepthLimitBehavior.Flatten || logicalDepth < limit);
                if (!used)
                {
                    emitted += Walk(a, isSelected ? logicalDepth + 1 : logicalDepth);
                    continue;
                }
                bool show = !Suppressed(a);
                int display = Math.Min(limit - 1, logicalDepth);
                int index = rows.Count;
                if (show) { rows.Add(null!); emitted++; }
                int childRows = Walk(a, logicalDepth + 1);
                emitted += childRows;
                if (show)
                {
                    bool atLimit = o.DepthLimit is not null && logicalDepth >= limit - 1;
                    rows[index] = new AccountTableRow(a, false, display, logicalDepth, own[a], Recursive(a), childRows > 0, atLimit);
                    if (o.ParentSubtotals && childRows > 0)
                    {
                        rows.Add(new AccountTableRow(a, true, display, logicalDepth, own[a], Recursive(a), true, atLimit));
                        emitted++;
                    }
                }
            }
            return emitted;
        }
        Walk(book.Root, 0);
        return rows;
    }
}
