using System.Globalization;
using System.Runtime.CompilerServices;

namespace AccountingSoftware.Core;

/// <summary>
/// Describes a balance request for <see cref="Account.GetBalance(BalanceQuery)"/>. Dates are calendar dates and inclusive.
/// </summary>
public sealed record BalanceQuery
{
    /// <summary>Which running balance (total, cleared, reconciled, excluding closing entries).</summary>
    public BalanceKind Kind { get; init; } = BalanceKind.Total;
    /// <summary>Include only splits posted on or before this date; null = everything (including future-dated).</summary>
    public DateOnly? AsOf { get; init; }
    /// <summary>When set, the result is the change over the period From..AsOf (both inclusive) instead of a balance.</summary>
    public DateOnly? From { get; init; }
    /// <summary>Add the balances of all descendant accounts.</summary>
    public bool IncludeDescendants { get; init; }
    /// <summary>Convert to this commodity via the price database; null = the account's own commodity.</summary>
    public Commodity? ReportCurrency { get; init; }
    /// <summary>Price selection when converting. With <see cref="AsOf"/> set the reference time is the end of that day.</summary>
    public PriceLookup PriceLookup { get; init; } = PriceLookup.NearestInTime;
    /// <summary>Throw <see cref="ErrorCode.NoPrice"/> instead of counting an unconvertible balance as zero.</summary>
    public bool ThrowOnMissingPrice { get; init; }
}

/// <summary>A node of the chart of accounts. Create with <see cref="Book.CreateAccount"/>.</summary>
public sealed class Account : IEntity
{
    private readonly List<Account> _children = new();
    private readonly List<Split> _splits = new();
    private bool _sorted = true, _balancesValid = true;
    private string _name = "", _code = "", _description = "", _notes = "", _color = "", _lastNum = "";
    private AccountType _type;
    private Commodity? _commodity;
    private int _nonStandardScu;
    private bool _placeholder, _hidden, _openingBalance, _taxRelated;

    internal Account(Book book, Guid id, AccountType type)
    {
        Book = book; Id = id; _type = type;
        Book.HookSlots(Slots, this);
    }

    /// <summary>The owning book.</summary>
    public Book Book { get; }
    /// <inheritdoc/>
    public Guid Id { get; }
    /// <summary>
    /// Module data attached to this account (see <see cref="WellKnownSlots"/>). Writes are journaled ("slots.changed"),
    /// stamp <see cref="ModifiedBy"/> and raise <see cref="Book.SlotChanged"/>.
    /// </summary>
    public SlotBag Slots { get; } = new();
    /// <summary>User who created the account.</summary>
    public string EnteredBy { get; internal set; } = "";
    /// <summary>When the account was created.</summary>
    public DateTimeOffset EnteredAt { get; internal set; }
    /// <summary>User who last changed the account.</summary>
    public string ModifiedBy { get; internal set; } = "";
    /// <summary>When the account was last changed.</summary>
    public DateTimeOffset ModifiedAt { get; internal set; }
    /// <summary>True once the account has been deleted from its book.</summary>
    public bool IsDeleted { get; internal set; }

    private void Set<T>(ref T field, T value, [CallerMemberName] string property = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        Book.EnsureWritable();
        var old = field;
        field = value;
        Touch(property, Text(old), Text(value));
    }

    private static string? Text(object? v) => v switch
    {
        null => null,
        string str => str,
        bool b => b ? "true" : "false",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => v.ToString(),
    };

    /// <summary>Stamps the modification, journals "account.changed" with the property and its old/new value, raises AccountChanged.</summary>
    internal void Touch(string property, string? oldValue, string? newValue)
    {
        if (Book.IsLoading) return;
        ModifiedBy = Book.CurrentUser; ModifiedAt = Book.Clock.Now;
        Book.Journal.RecordKernelEvent("account.changed", FullName, Id, property, oldValue, newValue);
        Book.RaiseAccountChanged(this, ChangeKind.Modified, property, oldValue, newValue);
    }

    internal void StampModified()
    {
        if (Book.IsLoading) return;
        ModifiedBy = Book.CurrentUser; ModifiedAt = Book.Clock.Now;
    }

    /// <summary>Account name (one path segment). Must be non-empty and must not contain the book's account separator.</summary>
    public string Name
    {
        get => _name;
        set
        {
            Book.ValidateAccountName(value);
            Set(ref _name, value);
        }
    }
    /// <summary>Free-form account code; the primary sort key.</summary>
    public string Code { get => _code; set => Set(ref _code, value ?? ""); }
    /// <summary>Description.</summary>
    public string Description { get => _description; set => Set(ref _description, value ?? ""); }
    /// <summary>Notes.</summary>
    public string Notes { get => _notes; set => Set(ref _notes, value ?? ""); }
    /// <summary>Display colour (free-form).</summary>
    public string Color { get => _color; set => Set(ref _color, value ?? ""); }
    /// <summary>Last cheque/reference number used, for auto-increment helpers.</summary>
    public string LastNum { get => _lastNum; set => Set(ref _lastNum, value ?? ""); }
    /// <summary>The account should not receive postings (advisory; reported by scrub, enforced by UIs).</summary>
    public bool Placeholder { get => _placeholder; set => Set(ref _placeholder, value); }
    /// <summary>Hidden flag of this account alone; see <see cref="IsEffectivelyHidden"/>.</summary>
    public bool Hidden { get => _hidden; set => Set(ref _hidden, value); }
    /// <summary>Tax-related flag.</summary>
    public bool TaxRelated { get => _taxRelated; set => Set(ref _taxRelated, value); }
    /// <summary>Marks the opening-balances equity account. Silently ignored on non-Equity accounts.</summary>
    public bool IsOpeningBalance
    {
        get => _openingBalance && _type == AccountType.Equity;
        set { if (_type == AccountType.Equity) Set(ref _openingBalance, value); }
    }

    /// <summary>Account type. Change with <see cref="SetType"/>.</summary>
    public AccountType Type => _type;

    /// <summary>
    /// Changes the type. Allowed only within the type's conversion group, and the new type must be valid under
    /// the parent and for every child.
    /// </summary>
    /// <exception cref="AccountingException"><see cref="ErrorCode.IncompatibleAccountType"/>.</exception>
    public void SetType(AccountType newType)
    {
        if (newType == _type) return;
        if (_type == AccountType.Root || !AccountTypeRules.CanConvert(_type, newType))
            throw new AccountingException(ErrorCode.IncompatibleAccountType, $"An account of type {_type} cannot become {newType}.");
        if (Parent is not null && !AccountTypeRules.CanBeChildOf(newType, Parent.Type))
            throw new AccountingException(ErrorCode.IncompatibleAccountType, $"Type {newType} is not allowed under parent type {Parent.Type}.");
        foreach (var c in _children)
            if (!AccountTypeRules.CanBeChildOf(c.Type, newType))
                throw new AccountingException(ErrorCode.IncompatibleAccountType, $"Child '{c.Name}' ({c.Type}) is not allowed under type {newType}.");
        Set(ref _type, newType, "Type");
    }

    /// <summary>
    /// The commodity in which split amounts of this account are denominated. It cannot be changed once the
    /// account has splits.
    /// </summary>
    public Commodity? Commodity
    {
        get => _commodity;
        set
        {
            if (ReferenceEquals(_commodity, value)) return;
            Book.EnsureWritable();
            if (value is not null) Book.RequireRegistered(value, "account commodity");
            if (_splits.Count > 0) throw new AccountingException(ErrorCode.InvalidState, $"Account '{FullName}' contains transactions; its commodity cannot be changed.");
            var old = _commodity;
            if (_commodity is not null) Book.Commodities.DecrementUsage(_commodity);
            _commodity = value;
            if (value is not null) Book.Commodities.IncrementUsage(value);
            _balancesValid = false;
            Touch("Commodity", old?.UniqueName, value?.UniqueName);
        }
    }

    internal void SetCommodityLoaded(Commodity? c) { _commodity = c; if (c is not null) Book.Commodities.IncrementUsage(c); }

    /// <summary>Smallest unit of this account as a denominator: the non-standard SCU if set, else the commodity fraction.</summary>
    public int Scu => _nonStandardScu > 0 ? _nonStandardScu : _commodity?.Fraction ?? 1;
    /// <summary>True when the account keeps its own SCU regardless of the commodity fraction.</summary>
    public bool HasNonStandardScu => _nonStandardScu > 0;
    /// <summary>Sets (or with null clears) a non-standard SCU. Not allowed once the account has splits.</summary>
    public void SetNonStandardScu(int? scu)
    {
        if (scu is <= 0) throw new AccountingException(ErrorCode.InvalidArgument, "SCU must be positive.");
        if (_splits.Count > 0 && (scu ?? 0) != _nonStandardScu) throw new AccountingException(ErrorCode.InvalidState, "SCU cannot be changed once the account has transactions.");
        Set(ref _nonStandardScu, scu ?? 0, "NonStandardScu");
    }
    internal int NonStandardScuRaw { get => _nonStandardScu; set => _nonStandardScu = value; }

    internal void LoadFields(string name, string code, string description, string notes, string color, string lastNum, bool placeholder, bool hidden, bool opening, bool tax)
    { _name = name; _code = code; _description = description; _notes = notes; _color = color; _lastNum = lastNum; _placeholder = placeholder; _hidden = hidden; _openingBalance = opening; _taxRelated = tax; }

    // ---------------------------------------------------------------- tree

    /// <summary>Parent account; null only for the root (and deleted accounts).</summary>
    public Account? Parent { get; private set; }
    /// <summary>Direct children in insertion order.</summary>
    public IReadOnlyList<Account> Children => _children;
    /// <summary>Direct children in standard account order (code, type, name).</summary>
    public IReadOnlyList<Account> SortedChildren() { var l = _children.ToList(); l.Sort(Ordering.CompareAccounts); return l; }
    /// <summary>True for the book's root account.</summary>
    public bool IsRoot => _type == AccountType.Root;
    /// <summary>Number of ancestors below the root (top-level accounts have depth 1; root 0).</summary>
    public int Depth { get { int d = 0; for (var a = Parent; a is not null; a = a.Parent) d++; return d; } }

    /// <summary>All descendants, depth-first, each parent before its children.</summary>
    public IEnumerable<Account> Descendants()
    {
        foreach (var c in _children.ToList())
        {
            yield return c;
            foreach (var d in c.Descendants()) yield return d;
        }
    }

    /// <summary>This account followed by all descendants.</summary>
    public IEnumerable<Account> SelfAndDescendants() => new[] { this }.Concat(Descendants());

    /// <summary>Ancestors from the parent upward, excluding the root.</summary>
    public IEnumerable<Account> Ancestors()
    {
        for (var a = Parent; a is not null && !a.IsRoot; a = a.Parent) yield return a;
    }

    /// <summary>True when this account is an ancestor of <paramref name="other"/>.</summary>
    public bool IsAncestorOf(Account other)
    {
        for (var a = other.Parent; a is not null; a = a.Parent) if (ReferenceEquals(a, this)) return true;
        return false;
    }

    /// <summary>Names from the top-level ancestor down to this account joined by the book's separator (root excluded).</summary>
    public string FullName
    {
        get
        {
            if (IsRoot) return "";
            var parts = new List<string> { _name };
            foreach (var a in Ancestors()) parts.Add(a._name);
            parts.Reverse();
            return string.Join(Book.AccountSeparator, parts);
        }
    }

    /// <summary>Hidden if this account or any ancestor is hidden.</summary>
    public bool IsEffectivelyHidden => _hidden || Ancestors().Any(a => a._hidden);

    /// <summary>Whether this account (This) or some descendant (Child) is a placeholder.</summary>
    public PlaceholderStatus GetPlaceholderStatus() =>
        _placeholder ? PlaceholderStatus.This : Descendants().Any(d => d._placeholder) ? PlaceholderStatus.Child : PlaceholderStatus.None;

    /// <summary>Direct child by exact name; null when absent.</summary>
    public Account? FindChild(string name) => _children.FirstOrDefault(c => c._name == name);

    /// <summary>Descendant by path relative to this account, e.g. "Assets:Bank".</summary>
    public Account? FindByPath(string path)
    {
        var current = this;
        foreach (var seg in path.Split(Book.AccountSeparator))
        {
            current = current.FindChild(seg);
            if (current is null) return null;
        }
        return current;
    }

    /// <summary>First descendant (breadth-first) with the given code.</summary>
    public Account? FindByCode(string code)
    {
        var queue = new Queue<Account>(_children);
        while (queue.Count > 0)
        {
            var a = queue.Dequeue();
            if (a._code == code) return a;
            foreach (var c in a._children) queue.Enqueue(c);
        }
        return null;
    }

    internal void AttachChild(Account child) { _children.Add(child); child.Parent = this; }
    internal void DetachFromParent() { Parent?._children.Remove(this); Parent = null; }

    /// <summary>Re-parents this account. The new parent's type must accept this account's type.</summary>
    /// <exception cref="AccountingException">Root, cycle, different book or incompatible type.</exception>
    public void MoveTo(Account newParent)
    {
        ArgumentNullException.ThrowIfNull(newParent);
        Book.EnsureWritable();
        if (IsRoot) throw new AccountingException(ErrorCode.InvalidState, "The root account cannot be moved.");
        if (!ReferenceEquals(newParent.Book, Book) || newParent.IsDeleted) throw new AccountingException(ErrorCode.InvalidArgument, "New parent is not in this book.");
        if (ReferenceEquals(newParent, this) || IsAncestorOf(newParent)) throw new AccountingException(ErrorCode.InvalidArgument, "An account cannot be moved under itself.");
        if (!AccountTypeRules.CanBeChildOf(_type, newParent.Type))
            throw new AccountingException(ErrorCode.IncompatibleAccountType, $"{_type} account '{_name}' cannot be placed under a {newParent.Type} account.");
        if (ReferenceEquals(Parent, newParent)) return;
        var oldParent = Parent;
        DetachFromParent();
        newParent.AttachChild(this);
        Touch("Parent", oldParent?.Id.ToString(), newParent.Id.ToString());
    }

    // ---------------------------------------------------------------- splits & balances

    /// <summary>Committed splits of this account in standard order, with running balances computed.</summary>
    public IReadOnlyList<Split> Splits { get { EnsureBalances(); return _splits; } }
    /// <summary>True when the account has at least one committed split.</summary>
    public bool HasSplits => _splits.Count > 0;
    /// <summary>True when at least one split of the account is a stock split.</summary>
    public bool HasStockSplit { get { EnsureBalances(); return _hasStockSplit; } private set => _hasStockSplit = value; }
    private bool _hasStockSplit;

    internal void AddSplitInternal(Split s) { _splits.Add(s); MarkUnsorted(); }
    internal void RemoveSplitInternal(Split s) { _splits.Remove(s); _balancesValid = false; _byLot = null; _byOnlineId = null; }
    internal void MarkUnsorted() { _sorted = false; _balancesValid = false; _byLot = null; _byOnlineId = null; }
    internal void MarkBalancesDirty() => _balancesValid = false;

    private Dictionary<Guid, List<Split>>? _byLot;
    private Dictionary<string, Split>? _byOnlineId;

    /// <summary>
    /// The committed splits of this account that belong to the given lot (<see cref="Split.LotId"/>), in standard
    /// order. Indexed: the first call after a change in the account is O(n), later calls O(1).
    /// </summary>
    public IReadOnlyList<Split> SplitsInLot(Guid lotId)
    {
        if (_byLot is null)
        {
            EnsureBalances();
            var map = new Dictionary<Guid, List<Split>>();
            foreach (var s in _splits)
                if (s.CommittedLotId is { } id)
                {
                    if (!map.TryGetValue(id, out var l)) map[id] = l = new List<Split>();
                    l.Add(s);
                }
            _byLot = map;
        }
        return _byLot.TryGetValue(lotId, out var list) ? list.ToList() : Array.Empty<Split>();
    }

    /// <summary>Ids of all lots that have at least one committed split in this account.</summary>
    public IReadOnlyCollection<Guid> LotIds() { SplitsInLot(Guid.Empty); return _byLot!.Keys.ToList(); }

    /// <summary>The first committed split (standard order) of this account with the given online id; null when none. Indexed like <see cref="SplitsInLot"/>.</summary>
    public Split? FindSplitByOnlineId(string onlineId)
    {
        if (string.IsNullOrEmpty(onlineId)) return null;
        if (_byOnlineId is null)
        {
            EnsureBalances();
            var map = new Dictionary<string, Split>(StringComparer.Ordinal);
            foreach (var s in _splits)
                if (s.CommittedOnlineId is { Length: > 0 } id) map.TryAdd(id, s);
            _byOnlineId = map;
        }
        return _byOnlineId.TryGetValue(onlineId, out var found) ? found : null;
    }

    /// <summary>Forces re-sorting and recomputation of the running balances (normally automatic).</summary>
    public void RecomputeBalances() { MarkUnsorted(); EnsureBalances(); }

    private void EnsureBalances()
    {
        if (!_sorted) { _splits.Sort(Ordering.CompareSplits); _sorted = true; _balancesValid = false; }
        if (_balancesValid) return;
        int scu = Scu;
        Rational bal = new(0, scu), cleared = bal, reconciled = bal, noClosing = bal;
        HasStockSplit = false;
        for (int i = 0; i < _splits.Count; i++)
        {
            var s = _splits[i];
            // a split whose transaction has an open edit counts with its committed (pre-edit) state
            var amt = s.CommittedAmount;
            var state = s.CommittedReconcile;
            s.AdjustedAmount = amt;
            if (s.CommittedStockSplit)
            {
                HasStockSplit = true;
                var after = bal + amt;
                if (!bal.IsZero && !after.IsZero)
                {
                    var ratio = after / bal;
                    for (int k = 0; k < i; k++) _splits[k].AdjustedAmount = (_splits[k].AdjustedAmount * ratio).ConvertTo(scu, RoundingMode.HalfUp);
                }
            }
            bal += amt;
            if (state != ReconcileState.NotReconciled) cleared += amt;
            if (state is ReconcileState.Reconciled or ReconcileState.Frozen) reconciled += amt;
            if (!s.Transaction.CommittedIsClosing) noClosing += amt;
            s.RunningBalance = bal; s.RunningClearedBalance = cleared; s.RunningReconciledBalance = reconciled; s.RunningNoClosingBalance = noClosing;
        }
        _balancesValid = true;
    }

    private Rational ZeroBalance => new(0, Scu);

    private static Rational Pick(Split s, BalanceKind kind) => kind switch
    {
        BalanceKind.Cleared => s.RunningClearedBalance,
        BalanceKind.Reconciled => s.RunningReconciledBalance,
        BalanceKind.NoClosing => s.RunningNoClosingBalance,
        _ => s.RunningBalance,
    };

    /// <summary>Index of the last split posted on or before <paramref name="date"/>, or -1.</summary>
    private int LastIndexOnOrBefore(DateOnly date)
    {
        int lo = 0, hi = _splits.Count - 1, found = -1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            if (_splits[mid].Transaction.CommittedPostedDate <= date) { found = mid; lo = mid + 1; } else hi = mid - 1;
        }
        return found;
    }

    /// <summary>Balance of this account alone in its own commodity, over all splits (includes future-dated ones).</summary>
    public Rational GetBalance(BalanceKind kind = BalanceKind.Total)
    {
        EnsureBalances();
        return _splits.Count == 0 ? ZeroBalance : Pick(_splits[^1], kind);
    }

    /// <summary>Balance of all splits posted on or before <paramref name="date"/> (end-of-day semantics).</summary>
    public Rational GetBalanceAsOf(DateOnly date, BalanceKind kind = BalanceKind.Total)
    {
        EnsureBalances();
        int i = LastIndexOnOrBefore(date);
        return i < 0 ? ZeroBalance : Pick(_splits[i], kind);
    }

    /// <summary>Change in balance over the period <paramref name="from"/>..<paramref name="to"/>, both days inclusive.</summary>
    public Rational GetBalanceChange(DateOnly from, DateOnly to, BalanceKind kind = BalanceKind.Total) =>
        GetBalanceAsOf(to, kind) - (from == DateOnly.MinValue ? ZeroBalance : GetBalanceAsOf(from.AddDays(-1), kind));

    /// <summary>Total balance (all splits).</summary>
    public Rational Balance => GetBalance();
    /// <summary>Balance of cleared, reconciled, frozen and voided splits.</summary>
    public Rational ClearedBalance => GetBalance(BalanceKind.Cleared);
    /// <summary>Balance of reconciled and frozen splits.</summary>
    public Rational ReconciledBalance => GetBalance(BalanceKind.Reconciled);
    /// <summary>Balance excluding book-closing transactions.</summary>
    public Rational NoClosingBalance => GetBalance(BalanceKind.NoClosing);
    /// <summary>Balance as of today (book clock): excludes future-dated transactions.</summary>
    public Rational PresentBalance => GetBalanceAsOf(Book.Clock.Today());
    /// <summary>Balance including future-dated transactions (same as <see cref="Balance"/>).</summary>
    public Rational FutureBalance => GetBalance();

    /// <summary>
    /// The lowest running balance from today onward: the minimum over the present balance point and every
    /// later split. Zero when the account has no splits.
    /// </summary>
    public Rational ProjectedMinimumBalance
    {
        get
        {
            EnsureBalances();
            if (_splits.Count == 0) return ZeroBalance;
            int start = Math.Max(0, LastIndexOnOrBefore(Book.Clock.Today()));
            var min = _splits[start].RunningBalance;
            for (int i = start + 1; i < _splits.Count; i++) if (_splits[i].RunningBalance < min) min = _splits[i].RunningBalance;
            return min;
        }
    }

    /// <summary>
    /// General balance query: kind, as-of date or period change, optional recursion into descendants and
    /// conversion to a report currency through the price database. Each account's balance is converted
    /// separately, rounded to the report currency fraction, then summed.
    /// </summary>
    public Rational GetBalance(BalanceQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var target = query.ReportCurrency ?? _commodity;
        DateTimeOffset? priceTime = query.AsOf is { } d ? Book.Clock.EndOfDay(d) : null;
        Rational total = new(0, target?.Fraction ?? Scu);
        foreach (var a in query.IncludeDescendants ? SelfAndDescendants() : new[] { this })
        {
            Rational own = query.AsOf is { } asOf ? a.GetBalanceAsOf(asOf, query.Kind) : a.GetBalance(query.Kind);
            if (query.From is { } from && from != DateOnly.MinValue) own -= a.GetBalanceAsOf(from.AddDays(-1), query.Kind);
            if (own.IsZero) continue;
            if (target is null || a._commodity is null || a._commodity.Equiv(target)) { total += own; continue; }
            if (!Book.Prices.TryConvert(own, a._commodity, target, out var converted, priceTime is null ? PriceLookup.Latest : query.PriceLookup, priceTime))
            {
                if (query.ThrowOnMissingPrice)
                    throw new AccountingException(ErrorCode.NoPrice, $"No price to convert {a._commodity.Mnemonic} to {target.Mnemonic} for account '{a.FullName}'.");
                continue;
            }
            total += converted.ConvertTo(target.Fraction, RoundingMode.HalfUp);
        }
        return total;
    }

    /// <summary>Applies the sign-reversal display policy to a balance of this account.</summary>
    public Rational ToDisplaySign(Rational balance, SignReversalPolicy? policy = null) =>
        AccountTypeRules.IsReversed(_type, policy ?? Book.SignReversal) ? balance.Negate() : balance;

    /// <summary>Distinct transactions with at least one split in this account, in standard order.</summary>
    public IEnumerable<Transaction> Transactions() => Splits.Select(s => s.Transaction).Distinct();

    // ---------------------------------------------------------------- maintenance

    /// <summary>
    /// Moves every split of this account to <paramref name="target"/>. Each affected transaction is re-committed
    /// (operation <see cref="TransactionOperation.AccountMaintenance"/>, approval kept, lot ids of the moved splits cleared).
    /// </summary>
    /// <param name="target">The receiving account.</param>
    /// <param name="overrideReadOnly">
    /// Also move splits of read-only transactions (explicit reason, voided, or posted before the auto-read-only
    /// threshold); the commits are journaled as overrides. When false and any affected transaction is read-only,
    /// nothing is moved and <see cref="ErrorCode.ReadOnly"/> is thrown.
    /// </param>
    public void MoveAllSplitsTo(Account target, bool overrideReadOnly = false)
    {
        ArgumentNullException.ThrowIfNull(target);
        Book.EnsureWritable();
        if (ReferenceEquals(target, this)) return;
        if (!ReferenceEquals(target.Book, Book) || target.IsDeleted || target.IsRoot) throw new AccountingException(ErrorCode.InvalidArgument, "Target account is not in this book.");
        var txns = _splits.Select(s => s.Transaction).Distinct().ToList();
        if (txns.Count == 0) return;
        foreach (var t in txns)
        {
            if (t.IsEditing) throw new AccountingException(ErrorCode.InvalidState, $"Transaction '{t}' is being edited; commit or roll back first.");
            if (!overrideReadOnly && t.IsReadOnly)
                throw new AccountingException(ErrorCode.ReadOnly, $"Account '{FullName}' has read-only transactions ({t.EffectiveReadOnlyReason}); moving them needs an explicit override.");
        }
        foreach (var t in txns)
        {
            t.BeginEditInternal(overrideReadOnly: overrideReadOnly, preserveApproval: true, note: "splits moved", operation: TransactionOperation.AccountMaintenance);
            try
            {
                foreach (var s in t.Splits.Where(s => ReferenceEquals(s.Account, this)).ToList()) s.Account = target;
                t.Commit();
            }
            catch { if (t.IsEditing) t.Rollback(); throw; }
        }
        Book.Journal.RecordKernelEvent("account.splits-moved", $"All splits moved from '{FullName}' to '{target.FullName}'.", Id, "Account", Id.ToString(), target.Id.ToString());
    }

    /// <summary>
    /// Merges duplicate siblings below this account, recursively: children with identical name, code, description,
    /// colour, notes, type and equivalent commodity are merged into the first (children and splits move; the
    /// duplicate is deleted). <see cref="Book.AccountDeleting"/> is raised for each duplicate with
    /// <see cref="AccountDeletingEventArgs.MergedInto"/> set (a veto skips nothing: it aborts with
    /// <see cref="ErrorCode.Vetoed"/>), and the Removed event carries <see cref="AccountEventArgs.MergedInto"/> so
    /// modules can re-point their references. Returns the number of accounts removed.
    /// </summary>
    /// <param name="overrideReadOnly">Also move splits of read-only transactions (journaled as overrides); see <see cref="MoveAllSplitsTo"/>.</param>
    public int MergeDuplicateChildren(bool overrideReadOnly = false)
    {
        Book.EnsureWritable();
        int removed = 0;
        for (int i = 0; i < _children.Count; i++)
        {
            var first = _children[i];
            for (int k = _children.Count - 1; k > i; k--)
            {
                var dup = _children[k];
                bool same = dup._name == first._name && dup._code == first._code && dup._description == first._description
                    && dup._color == first._color && dup._notes == first._notes && dup._type == first._type
                    && (dup._commodity is null ? first._commodity is null : dup._commodity.Equiv(first._commodity));
                if (!same) continue;
                Book.RaiseAccountDeleting(dup, first);
                dup.MoveAllSplitsTo(first, overrideReadOnly);          // throws before anything changed when read-only
                foreach (var c in dup._children.ToList())
                {
                    c.DetachFromParent(); first.AttachChild(c);
                    c.Touch("Parent", dup.Id.ToString(), first.Id.ToString());
                }
                Book.RemoveAccountCore(dup, first);
                Book.Journal.RecordKernelEvent("account.merged", $"Duplicate account '{first.FullName}' merged.", first.Id, "MergedFrom", dup.Id.ToString(), first.Id.ToString());
                removed++;
            }
        }
        foreach (var c in _children.ToList()) removed += c.MergeDuplicateChildren(overrideReadOnly);
        return removed;
    }

    /// <inheritdoc/>
    public override string ToString() => IsRoot ? "(root)" : FullName;
}
