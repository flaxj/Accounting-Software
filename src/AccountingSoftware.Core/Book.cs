using System.Globalization;
using System.Text.RegularExpressions;

namespace AccountingSoftware.Core;

/// <summary>Options for <see cref="Book.DeleteAccount"/>: what happens to the account's contents.</summary>
public sealed record AccountDeletion
{
    /// <summary>Move this account's splits here; null = remove them according to <see cref="DeleteWholeTransactions"/>.</summary>
    public Account? MoveSplitsTo { get; init; }
    /// <summary>Re-parent the direct children here; null = delete the whole sub-tree.</summary>
    public Account? MoveChildrenTo { get; init; }
    /// <summary>When the sub-tree is deleted: move the descendants' splits here; null = remove them.</summary>
    public Account? MoveChildSplitsTo { get; init; }
    /// <summary>
    /// When splits are removed: true (default) deletes the whole transactions including their legs in other
    /// accounts; false removes only the splits, leaving the transactions to be re-balanced through "Imbalance-CUR".
    /// </summary>
    public bool DeleteWholeTransactions { get; init; } = true;
    /// <summary>
    /// Bypass transaction-level read-only rules for the affected transactions (journaled as overrides). When false,
    /// the deletion is refused with <see cref="ErrorCode.ReadOnly"/> if any transaction that would be deleted,
    /// re-balanced <em>or moved to another account</em> is read-only.
    /// </summary>
    public bool OverrideReadOnly { get; init; }
}

/// <summary>
/// One set of books: the chart of accounts, transactions, commodities, prices, journal, options and module
/// entity collections. All mutations are attributed to <see cref="CurrentUser"/> at <see cref="Clock"/> time.
/// <para><b>Threading.</b> A book is not thread-safe, and even reads update lazy caches. A host that shares one
/// book between threads (e.g. Blazor Server circuits) must route <em>every</em> access through
/// <see cref="Execute(string, Action{Book})"/> / <see cref="Read{T}"/>, which serialise access on
/// <see cref="SyncRoot"/> and set the acting user for the duration.</para>
/// </summary>
public sealed class Book
{
    private readonly Dictionary<Guid, Account> _accounts = new();
    private readonly Dictionary<Guid, Transaction> _transactions = new();
    private readonly Dictionary<Guid, Split> _splitIndex = new();
    private readonly HashSet<Transaction> _openEdits = new();
    private readonly HashSet<string> _attachedModules = new(StringComparer.Ordinal);
    private int _attachedVersion = -1;
    private readonly AsyncLocal<string?> _scopedUser = new();
    private List<Transaction>? _sortedTransactions;
    private readonly Dictionary<Type, IEntityCollection> _collections = new();
    private readonly Dictionary<string, long> _counters = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _counterFormats = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _features = new(StringComparer.Ordinal);
    private string _currentUser = "system";
    private bool _useTrading, _useActionForNum;
    private int _autoReadOnlyDays;
    private string _separator = ":";
    private Commodity _defaultCurrency;
    private SignReversalPolicy _signReversal = SignReversalPolicy.CreditAccounts;

    /// <summary>Creates an empty book with a root account and the built-in commodity table.</summary>
    /// <param name="clock">Time source (default: system clock).</param>
    /// <param name="defaultCurrency">ISO code of the book's default currency.</param>
    public Book(IClock? clock = null, string defaultCurrency = "USD") : this(clock, defaultCurrency, Guid.NewGuid(), Guid.NewGuid()) => AttachModules();

    internal Book(IClock? clock, string defaultCurrency, Guid id, Guid rootId)
    {
        Clock = clock ?? SystemClock.Instance;
        Id = id;
        IsLoading = true;
        Commodities = new CommodityTable(this);
        Prices = new PriceDb(this);
        Journal = new TransactionJournal(this);
        _defaultCurrency = Commodities.Currency(defaultCurrency);
        Root = new Account(this, rootId, AccountType.Root);
        Root.LoadFields("Root Account", "", "", "", "", "", false, false, false, false);
        _accounts[Root.Id] = Root;
        HookSlots(Slots, this);
        IsLoading = false;
    }

    /// <summary>Book identity.</summary>
    public Guid Id { get; }
    /// <summary>Time source for every timestamp and for "today".</summary>
    public IClock Clock { get; set; }
    /// <summary>The hidden root of the account tree.</summary>
    public Account Root { get; }
    /// <summary>Commodity registry.</summary>
    public CommodityTable Commodities { get; }
    /// <summary>Price database.</summary>
    public PriceDb Prices { get; }
    /// <summary>Append-only audit journal.</summary>
    public TransactionJournal Journal { get; }
    /// <summary>Book-level module data and settings (company name etc.). Writes are journaled ("slots.changed").</summary>
    public SlotBag Slots { get; } = new();

    internal bool IsLoading { get; set; }

    // ---------------------------------------------------------------- user / dirty / read-only

    /// <summary>
    /// The user to whom mutations are attributed (EnteredBy/ModifiedBy, journal records, events): the innermost
    /// <see cref="ActAs"/> / <see cref="Execute(string, Action{Book})"/> scope of the current execution context,
    /// else the book-wide default. Setting it changes only that default (single-user hosts, tests); a multi-user
    /// host never sets it and passes the user to <see cref="Execute(string, Action{Book})"/> instead.
    /// </summary>
    public string CurrentUser
    {
        get => _scopedUser.Value ?? _currentUser;
        set => _currentUser = string.IsNullOrWhiteSpace(value) ? throw new AccountingException(ErrorCode.InvalidArgument, "CurrentUser must not be empty.") : value;
    }

    /// <summary>
    /// Makes <paramref name="user"/> the acting user until the returned scope is disposed. The scope is bound to the
    /// current execution context (it flows into awaited calls but is invisible to other threads / circuits), nests,
    /// and must be disposed in the method that created it (<c>using (book.ActAs("alice")) { ... }</c>).
    /// </summary>
    public IDisposable ActAs(string user)
    {
        if (string.IsNullOrWhiteSpace(user)) throw new AccountingException(ErrorCode.InvalidArgument, "The acting user must not be empty.");
        var scope = new UserScope(this, _scopedUser.Value);
        _scopedUser.Value = user;
        return scope;
    }

    private sealed class UserScope : IDisposable
    {
        private readonly Book _book; private readonly string? _previous; private bool _disposed;
        public UserScope(Book book, string? previous) { _book = book; _previous = previous; }
        public void Dispose() { if (_disposed) return; _disposed = true; _book._scopedUser.Value = _previous; }
    }

    /// <summary>
    /// The lock object behind <see cref="Execute(string, Action{Book})"/> and <see cref="Read{T}"/>. Persistence takes
    /// it while serialising. Re-entrant on the same thread.
    /// </summary>
    public object SyncRoot { get; } = new();

    /// <summary>
    /// The single-writer gate: runs <paramref name="work"/> with exclusive access to the book and with
    /// <paramref name="user"/> as the acting user. Open and finish (commit or roll back) transaction edits inside
    /// one call; <see cref="OpenEdits"/> shows edits left open. The delegate must be synchronous.
    /// </summary>
    public void Execute(string user, Action<Book> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        lock (SyncRoot)
        {
            AttachModules();
            using (ActAs(user)) work(this);
        }
    }

    /// <summary>Like <see cref="Execute(string, Action{Book})"/>, returning a result.</summary>
    public T Execute<T>(string user, Func<Book, T> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        lock (SyncRoot)
        {
            AttachModules();
            using (ActAs(user)) return work(this);
        }
    }

    /// <summary>
    /// Runs a read-only query with exclusive access (reads maintain lazy caches, so they need the gate too).
    /// Materialise results inside the delegate; do not return lazy enumerables over book state.
    /// </summary>
    public T Read<T>(Func<Book, T> query)
    {
        ArgumentNullException.ThrowIfNull(query);
        lock (SyncRoot) return query(this);
    }

    /// <summary>Committed transactions that currently have an open edit (e.g. to roll back edits abandoned by a UI).</summary>
    public IReadOnlyCollection<Transaction> OpenEdits => _openEdits.ToList();

    internal void TrackOpenEdit(Transaction t, bool open) { if (open) _openEdits.Add(t); else _openEdits.Remove(t); }

    /// <summary>
    /// Runs the attach action of every module registered through
    /// <see cref="BookSerializer.RegisterModuleInitializer"/> that has not been attached to this book yet. Called
    /// automatically when a book is created or loaded, by <see cref="Execute(string, Action{Book})"/> and by
    /// <see cref="Collection{T}"/>, so a module registered late still gets its handlers on existing books.
    /// </summary>
    public void AttachModules()
    {
        if (_attachedVersion == BookSerializer.InitializerVersion) return;
        foreach (var (name, attach) in BookSerializer.Initializers())
            if (_attachedModules.Add(name)) attach(this);
        _attachedVersion = BookSerializer.InitializerVersion;
    }

    /// <summary>Names of the modules whose initializer has run on this book.</summary>
    public IReadOnlyCollection<string> AttachedModules => _attachedModules.ToList();

    /// <summary>When true every mutation throws <see cref="ErrorCode.ReadOnly"/>.</summary>
    public bool IsReadOnly { get; set; }
    /// <summary>True when there are unsaved changes.</summary>
    public bool IsDirty { get; private set; }
    /// <summary>When the book first became dirty since the last save.</summary>
    public DateTimeOffset? DirtySince { get; private set; }
    /// <summary>Raised when <see cref="IsDirty"/> changes.</summary>
    public event Action<bool>? DirtyChanged;

    /// <summary>Incremented on every change notification; lets a saver detect changes made while it was writing.</summary>
    public long ChangeVersion { get; private set; }

    /// <summary>Marks the book as having unsaved changes. Modules call this after changing their own state in place.</summary>
    public void MarkDirty()
    {
        if (IsLoading) return;
        ChangeVersion++;
        if (IsDirty) return;
        IsDirty = true; DirtySince = Clock.Now;
        DirtyChanged?.Invoke(true);
    }

    /// <summary>Marks the book as saved.</summary>
    public void MarkClean()
    {
        if (!IsDirty) return;
        IsDirty = false; DirtySince = null;
        DirtyChanged?.Invoke(false);
    }

    /// <summary>Throws when the book is read-only. Modules call this before mutating their own entities.</summary>
    /// <exception cref="AccountingException"><see cref="ErrorCode.ReadOnly"/>.</exception>
    public void EnsureWritable()
    {
        if (IsReadOnly && !IsLoading) throw new AccountingException(ErrorCode.ReadOnly, "The book is read-only.");
    }

    // ---------------------------------------------------------------- options

    private void SetOption<T>(ref T field, T value, string name)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        EnsureWritable();
        var old = field;
        field = value;
        MarkDirty();
        Journal.RecordKernelEvent("option.changed", string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{name}: {old} -> {value}"), null, name,
            Convert.ToString(old, System.Globalization.CultureInfo.InvariantCulture), Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>Balance multi-commodity transactions per commodity through Trading accounts.</summary>
    public bool UseTradingAccounts { get => _useTrading; set => SetOption(ref _useTrading, value, nameof(UseTradingAccounts)); }

    /// <summary>Use the split action instead of the transaction number for ordering/number columns.</summary>
    public bool UseSplitActionForNum
    {
        get => _useActionForNum;
        set
        {
            SetOption(ref _useActionForNum, value, nameof(UseSplitActionForNum));
            if (value) SetFeature(Features.NumberFieldSource);
            foreach (var a in _accounts.Values) a.MarkUnsorted();
        }
    }

    /// <summary>Transactions posted more than this many days ago are read-only; 0 disables. Range 0..3650.</summary>
    public int AutoReadOnlyDays
    {
        get => _autoReadOnlyDays;
        set
        {
            if (value is < 0 or > 3650) throw new AccountingException(ErrorCode.InvalidArgument, "AutoReadOnlyDays must be between 0 and 3650.");
            SetOption(ref _autoReadOnlyDays, value, nameof(AutoReadOnlyDays));
        }
    }

    /// <summary>The date before which transactions are read-only (today − <see cref="AutoReadOnlyDays"/>), or null when disabled.</summary>
    public DateOnly? AutoReadOnlyThreshold() => _autoReadOnlyDays > 0 ? Clock.Today().AddDays(-_autoReadOnlyDays) : null;

    /// <summary>Separator used in account full names (default ":").</summary>
    public string AccountSeparator
    {
        get => _separator;
        set
        {
            if (string.IsNullOrEmpty(value)) throw new AccountingException(ErrorCode.InvalidArgument, "Separator must not be empty.");
            SetOption(ref _separator, value, nameof(AccountSeparator));
        }
    }

    /// <summary>The book's default (home) currency.</summary>
    public Commodity DefaultCurrency
    {
        get => _defaultCurrency;
        set
        {
            if (value is null || !value.IsCurrency) throw new AccountingException(ErrorCode.InvalidArgument, "The default currency must be a currency.");
            RequireRegistered(value, "default currency");
            SetOption(ref _defaultCurrency, value, nameof(DefaultCurrency));
        }
    }

    /// <summary>Display sign-reversal preference (default: credit accounts).</summary>
    public SignReversalPolicy SignReversal { get => _signReversal; set => SetOption(ref _signReversal, value, nameof(SignReversal)); }

    /// <summary>
    /// When true (default) every commit scrubs splits and auto-balances the transaction. Turn off only for bulk
    /// loading of already-balanced data; not persisted.
    /// </summary>
    public bool AutoScrub { get; set; } = true;

    /// <summary>Accounts whose name contains the current separator (a violation to show to the user).</summary>
    public IReadOnlyList<Account> AccountsWithSeparatorInName() =>
        Root.Descendants().Where(a => a.Name.Contains(_separator, StringComparison.Ordinal)).ToList();

    // ---------------------------------------------------------------- counters & features

    /// <summary>Default counter format: six zero-padded digits.</summary>
    public const string DefaultCounterFormat = "%.6li";

    /// <summary>Current value of a named counter (0 when never used).</summary>
    public long GetCounter(string name) => _counters.TryGetValue(name, out var v) ? v : 0;

    /// <summary>Sets a named counter.</summary>
    public void SetCounter(string name, long value)
    {
        EnsureWritable();
        if (string.IsNullOrEmpty(name) || value < 0) throw new AccountingException(ErrorCode.InvalidArgument, "Invalid counter name or value.");
        _counters[name] = value;
        MarkDirty();
    }

    /// <summary>The printf-style format of a counter (exactly one integer conversion); default "%.6li".</summary>
    public string GetCounterFormat(string name) => _counterFormats.TryGetValue(name, out var f) ? f : DefaultCounterFormat;

    /// <summary>Sets a counter's format. An invalid format is rejected.</summary>
    public void SetCounterFormat(string name, string format)
    {
        EnsureWritable();
        if (!TryFormatCounter(format, 1, out _)) throw new AccountingException(ErrorCode.InvalidArgument, $"'{format}' is not a valid counter format (one integer conversion, e.g. \"INV-%05d\").");
        _counterFormats[name] = format;
        MarkDirty();
    }

    /// <summary>Increments a named counter and returns it formatted (e.g. "000042").</summary>
    public string NextCounter(string name)
    {
        EnsureWritable();
        if (string.IsNullOrEmpty(name)) throw new AccountingException(ErrorCode.InvalidArgument, "Counter name is required.");
        long next = GetCounter(name) + 1;
        _counters[name] = next;
        MarkDirty();
        return TryFormatCounter(GetCounterFormat(name), next, out var s) ? s : next.ToString("D6", CultureInfo.InvariantCulture);
    }

    internal IReadOnlyDictionary<string, long> Counters => _counters;
    internal IReadOnlyDictionary<string, string> CounterFormats => _counterFormats;
    internal void LoadCounter(string name, long value) => _counters[name] = value;
    internal void LoadCounterFormat(string name, string format) => _counterFormats[name] = format;

    private static readonly Regex CounterConversion = new(@"%(?<flags>[-+ 0#']*)(?<width>\d+)?(?:\.(?<prec>\d+))?(?:lli|lld|li|ld|I64i|I64d|i|d)", RegexOptions.Compiled);

    private static bool TryFormatCounter(string format, long value, out string result)
    {
        result = "";
        if (string.IsNullOrEmpty(format)) return false;
        const string Marker = "\u0001";
        var work = format.Replace("%%", Marker);
        var matches = CounterConversion.Matches(work);
        if (matches.Count != 1) return false;
        var m = matches[0];
        if (work.Remove(m.Index, m.Length).Contains('%')) return false;
        string digits = value.ToString(CultureInfo.InvariantCulture);
        string flags = m.Groups["flags"].Value;
        if (m.Groups["prec"].Success) digits = digits.PadLeft(int.Parse(m.Groups["prec"].Value, CultureInfo.InvariantCulture), '0');
        if (flags.Contains('+')) digits = "+" + digits;
        if (m.Groups["width"].Success)
        {
            int width = int.Parse(m.Groups["width"].Value, CultureInfo.InvariantCulture);
            digits = flags.Contains('-') ? digits.PadRight(width) : digits.PadLeft(width, flags.Contains('0') && !m.Groups["prec"].Success ? '0' : ' ');
        }
        result = (work[..m.Index] + digits + work[(m.Index + m.Length)..]).Replace(Marker, "%");
        return true;
    }

    /// <summary>Well-known feature flag names.</summary>
    public static class Features
    {
        /// <summary>The split-action-as-number option is or was in use.</summary>
        public const string NumberFieldSource = "Number Field Source";
    }

    /// <summary>Records that the book uses a feature; files with features unknown to the running software are refused on load.</summary>
    public void SetFeature(string name, string description = "")
    {
        if (_features.ContainsKey(name)) return;
        EnsureWritable();
        _features[name] = description;
        MarkDirty();
    }
    /// <summary>Removes a feature flag.</summary>
    public void ClearFeature(string name) { EnsureWritable(); if (_features.Remove(name)) MarkDirty(); }
    /// <summary>True when the feature flag is set.</summary>
    public bool HasFeature(string name) => _features.ContainsKey(name);
    /// <summary>All feature flags (name → description).</summary>
    public IReadOnlyDictionary<string, string> FeatureFlags => _features;
    internal void LoadFeature(string name, string description) => _features[name] = description;

    // ---------------------------------------------------------------- commodities & slots plumbing

    /// <summary>Throws unless <paramref name="commodity"/> is the instance registered in <see cref="Commodities"/>.</summary>
    internal void RequireRegistered(Commodity commodity, string what)
    {
        if (IsLoading || Commodities.IsRegistered(commodity)) return;
        throw new AccountingException(ErrorCode.InvalidArgument,
            $"The {what} {commodity.UniqueName} is not the instance registered in this book's commodity table. Insert it with book.Commodities.Insert(...) and use the returned instance.");
    }

    /// <summary>Describes the first thing that still references the commodity; null when unused.</summary>
    internal string? DescribeCommodityUse(Commodity c)
    {
        if (ReferenceEquals(_defaultCurrency, c)) return "the book's default currency";
        if (_accounts.Values.FirstOrDefault(a => ReferenceEquals(a.Commodity, c)) is { } acc) return $"account '{acc.FullName}'";
        if (_transactions.Values.FirstOrDefault(t => ReferenceEquals(t.Currency, c)) is { } txn) return $"transaction '{txn}'";
        if (Prices.All.Any(p => ReferenceEquals(p.Commodity, c) || ReferenceEquals(p.Currency, c))) return "a price";
        return null;
    }

    internal void HookSlots(SlotBag bag, object owner)
    {
        bag.BeforeChange = EnsureWritable;
        bag.Changed = (key, oldJson, newJson) => OnSlotChanged(owner, key, oldJson, newJson);
    }

    private void OnSlotChanged(object owner, string key, string? oldJson, string? newJson)
    {
        MarkDirty();
        if (IsLoading) return;
        string kind; Guid id;
        switch (owner)
        {
            case Account a: kind = "account"; id = a.Id; a.StampModified(); break;
            case Transaction t: if (t.IsNew) return; kind = "transaction"; id = t.Id; break;
            case Split sp: if (sp.Transaction.IsNew) return; kind = "split"; id = sp.Id; break;
            default: kind = "book"; id = Id; break;
        }
        Journal.RecordKernelEvent("slots.changed", kind, id, key, oldJson, newJson);
        SlotChanged?.Invoke(this, new SlotChangedEventArgs(owner, key, oldJson, newJson, CurrentUser, Clock.Now));
    }

    // ---------------------------------------------------------------- accounts

    internal void ValidateAccountName(string? name)
    {
        if (IsLoading) return;
        if (string.IsNullOrWhiteSpace(name)) throw new AccountingException(ErrorCode.InvalidArgument, "Account name is required.");
        if (name.Contains(_separator, StringComparison.Ordinal))
            throw new AccountingException(ErrorCode.InvalidArgument, $"Account name '{name}' must not contain the separator '{_separator}'.");
    }

    /// <summary>
    /// Creates an account. The type must be creatable and compatible with the parent's type
    /// (see <see cref="AccountTypeRules.CanBeChildOf"/>).
    /// </summary>
    /// <param name="name">Name (one path segment).</param>
    /// <param name="type">Account type.</param>
    /// <param name="commodity">Commodity of the account's amounts; null = the book's default currency.</param>
    /// <param name="parent">Parent; null = top level (under the root).</param>
    /// <param name="code">Optional account code.</param>
    /// <param name="description">Optional description.</param>
    /// <exception cref="AccountingException">Invalid name, type or parent.</exception>
    public Account CreateAccount(string name, AccountType type, Commodity? commodity = null, Account? parent = null, string code = "", string description = "")
    {
        EnsureWritable();
        ValidateAccountName(name);
        parent ??= Root;
        if (!ReferenceEquals(parent.Book, this) || parent.IsDeleted) throw new AccountingException(ErrorCode.InvalidArgument, "Parent account is not in this book.");
        if (!AccountTypeRules.IsValidForCreation(type)) throw new AccountingException(ErrorCode.IncompatibleAccountType, $"Accounts of type {type} cannot be created.");
        if (!AccountTypeRules.CanBeChildOf(type, parent.Type))
            throw new AccountingException(ErrorCode.IncompatibleAccountType, $"A {type} account cannot be placed under a {parent.Type} account.");
        commodity ??= _defaultCurrency;
        RequireRegistered(commodity, "account commodity");
        var a = new Account(this, Guid.NewGuid(), type);
        a.LoadFields(name, code ?? "", description ?? "", "", "", "", false, false, false, false);
        a.SetCommodityLoaded(commodity);
        a.EnteredBy = a.ModifiedBy = CurrentUser;
        a.EnteredAt = a.ModifiedAt = Clock.Now;
        parent.AttachChild(a);
        _accounts[a.Id] = a;
        Journal.RecordKernelEvent("account.added", a.FullName, a.Id, "Type", null, type.ToString());
        RaiseAccountChanged(a, ChangeKind.Added);
        return a;
    }

    internal Account LoadAccount(Guid id, AccountType type, Account parent)
    {
        if (_accounts.ContainsKey(id)) throw new AccountingException(ErrorCode.DataCorrupt, $"Duplicate account id {id}.");
        var a = new Account(this, id, type);
        parent.AttachChild(a);
        _accounts[id] = a;
        return a;
    }

    /// <summary>All accounts except the root, depth-first.</summary>
    public IEnumerable<Account> Accounts => Root.Descendants();
    /// <summary>Finds an account by id (the root included); null when absent.</summary>
    public Account? FindAccount(Guid id) => _accounts.TryGetValue(id, out var a) ? a : null;
    /// <summary>Gets an account by id.</summary>
    /// <exception cref="AccountingException">Not found.</exception>
    public Account GetAccount(Guid id) => FindAccount(id) ?? throw new AccountingException(ErrorCode.NotFound, $"Account {id} not found.");
    /// <summary>Finds an account by full name, e.g. "Assets:Bank".</summary>
    public Account? FindAccountByFullName(string fullName) => Root.FindByPath(fullName);
    /// <summary>Finds the first account (breadth-first) with the given code.</summary>
    public Account? FindAccountByCode(string code) => Root.FindByCode(code);

    /// <summary>The opening-balance equity account for a commodity, if any.</summary>
    public Account? FindOpeningBalanceAccount(Commodity commodity) =>
        Root.Descendants().FirstOrDefault(a => a.IsOpeningBalance && a.Commodity is { } c && c.Equiv(commodity));

    /// <summary>
    /// Deletes an account. By default (no <paramref name="plan"/>) the whole sub-tree is deleted together with every
    /// transaction touching it. Modules can veto through <see cref="AccountDeleting"/>. The deletion is journaled.
    /// </summary>
    /// <exception cref="AccountingException">Vetoed, read-only transactions affected, or invalid plan.</exception>
    public void DeleteAccount(Account account, AccountDeletion? plan = null)
    {
        ArgumentNullException.ThrowIfNull(account);
        EnsureWritable();
        plan ??= new AccountDeletion();
        if (account.IsRoot) throw new AccountingException(ErrorCode.InvalidState, "The root account cannot be deleted.");
        if (!ReferenceEquals(account.Book, this) || account.IsDeleted) throw new AccountingException(ErrorCode.NotFound, "Account is not in this book.");

        var doomed = plan.MoveChildrenTo is null ? account.SelfAndDescendants().ToList() : new List<Account> { account };
        foreach (var target in new[] { plan.MoveSplitsTo, plan.MoveChildrenTo, plan.MoveChildSplitsTo })
            if (target is not null && (doomed.Contains(target) || target.IsDeleted || !ReferenceEquals(target.Book, this)))
                throw new AccountingException(ErrorCode.InvalidArgument, "A move target must be a live account outside the deleted accounts.");
        if (plan.MoveChildrenTo is { } np)
            foreach (var c in account.Children)
                if (!AccountTypeRules.CanBeChildOf(c.Type, np.Type))
                    throw new AccountingException(ErrorCode.IncompatibleAccountType, $"Child '{c.Name}' ({c.Type}) cannot be moved under a {np.Type} account.");

        foreach (var d in doomed) RaiseAccountDeleting(d, null);

        // pre-check before changing anything: open edits, read-only rules (also for splits that will be moved),
        // and the vetoable TransactionDeleting event for every transaction that will be deleted
        var toDelete = new List<Transaction>();
        foreach (var d in doomed)
        {
            bool moving = (ReferenceEquals(d, account) ? plan.MoveSplitsTo : plan.MoveChildSplitsTo) is not null;
            foreach (var t in d.Splits.Select(s => s.Transaction).Distinct())
            {
                if (t.IsEditing) throw new AccountingException(ErrorCode.InvalidState, $"Transaction '{t}' is being edited; commit or roll back first.");
                if (!plan.OverrideReadOnly && t.IsReadOnly)
                    throw new AccountingException(ErrorCode.ReadOnly, $"Account '{d.FullName}' has read-only transactions ({t.EffectiveReadOnlyReason}).");
                if (!moving && plan.DeleteWholeTransactions && !toDelete.Contains(t)) toDelete.Add(t);
            }
        }
        foreach (var t in toDelete) RaiseTransactionDeleting(t);

        string fullName = account.FullName;
        int txnCount = 0;
        if (plan.MoveChildrenTo is { } newParent)
            foreach (var c in account.Children.ToList()) c.MoveTo(newParent);

        foreach (var d in doomed.AsEnumerable().Reverse())
        {
            var moveTo = ReferenceEquals(d, account) ? plan.MoveSplitsTo : plan.MoveChildSplitsTo;
            if (moveTo is not null) d.MoveAllSplitsTo(moveTo, plan.OverrideReadOnly);
            else
                foreach (var t in d.Splits.Select(s => s.Transaction).Distinct().ToList())
                {
                    if (t.IsDeleted) continue;
                    txnCount++;
                    if (plan.DeleteWholeTransactions) t.DeleteInternal(overrideReadOnly: true, raiseDeleting: false, note: "account deleted");
                    else
                    {
                        t.BeginEditInternal(overrideReadOnly: true, preserveApproval: false, note: "account deleted", operation: TransactionOperation.AccountMaintenance);
                        try
                        {
                            foreach (var s in t.Splits.Where(s => ReferenceEquals(s.Account, d)).ToList()) t.RemoveSplit(s);
                            t.Commit();
                        }
                        catch { if (t.IsEditing) t.Rollback(); throw; }
                    }
                }
            RemoveAccountCore(d, null);
        }
        Journal.RecordKernelEvent("account.deleted", $"Account '{fullName}' deleted ({doomed.Count} account(s), {txnCount} transaction(s) removed or re-balanced).", account.Id);
    }

    internal void RaiseAccountDeleting(Account a, Account? mergedInto)
    {
        var args = new AccountDeletingEventArgs(a, mergedInto);
        AccountDeleting?.Invoke(this, args);
        if (args.Vetoes.Count > 0)
            throw new AccountingException(ErrorCode.Vetoed, $"Account '{a.FullName}' cannot be deleted: {string.Join("; ", args.Vetoes)}");
    }

    internal void RemoveAccountCore(Account a, Account? mergedInto)
    {
        foreach (var c in a.Children.ToList()) RemoveAccountCore(c, mergedInto);
        string name = a.FullName;
        if (a.Commodity is not null) Commodities.DecrementUsage(a.Commodity);
        a.DetachFromParent();
        _accounts.Remove(a.Id);
        a.IsDeleted = true;
        // lots of a removed account have no members any more (moved splits lose their lot id)
        if (_collections.TryGetValue(typeof(Lot), out var lc))
            foreach (var lot in ((EntityCollection<Lot>)lc).Where(l => l.AccountId == a.Id).ToList()) ((EntityCollection<Lot>)lc).Remove(lot.Id);
        Journal.RecordKernelEvent("account.removed", name, a.Id, mergedInto is null ? null : "MergedInto", null, mergedInto?.Id.ToString());
        RaiseAccountChanged(a, ChangeKind.Removed, null, null, null, mergedInto);
    }

    // ---------------------------------------------------------------- transactions

    /// <summary>
    /// Creates a transaction in an open edit; add splits and call <see cref="Transaction.Commit"/>.
    /// It is not part of the book until committed.
    /// </summary>
    /// <param name="currency">Transaction currency; null = the book's default currency.</param>
    /// <param name="postedDate">Posting date; null = today.</param>
    /// <param name="description">Description.</param>
    /// <param name="overrideReadOnly">Allow a posting date before the auto-read-only threshold (journaled as an override).</param>
    public Transaction NewTransaction(Commodity? currency = null, DateOnly? postedDate = null, string description = "", bool overrideReadOnly = false)
    {
        EnsureWritable();
        if (currency is not null) RequireRegistered(currency, "transaction currency");
        var t = new Transaction(this, Guid.NewGuid(), currency ?? _defaultCurrency);
        t.StartNew(overrideReadOnly);
        t.PostedDate = postedDate ?? Clock.Today();
        t.Description = description;
        return t;
    }

    /// <summary>Creates and commits a transaction in the default currency from (account, value) pairs; positive = debit.</summary>
    public Transaction Post(DateOnly postedDate, string description, params (Account Account, Rational Value)[] splits) =>
        Post(postedDate, description, _defaultCurrency, splits);

    /// <summary>Creates and commits a transaction in the given currency from (account, value) pairs; positive = debit.</summary>
    public Transaction Post(DateOnly postedDate, string description, Commodity currency, params (Account Account, Rational Value)[] splits)
    {
        var t = NewTransaction(currency, postedDate, description);
        try
        {
            foreach (var (account, value) in splits) t.AddSplit(account, value);
            t.Commit();
        }
        catch { if (t.IsEditing) t.Rollback(); throw; }
        return t;
    }

    /// <summary>Creates and commits a two-split transfer: credits <paramref name="from"/>, debits <paramref name="to"/> (both in the same commodity).</summary>
    public Transaction Transfer(DateOnly postedDate, string description, Account from, Account to, Rational amount) =>
        Post(postedDate, description, from.Commodity ?? _defaultCurrency, (to, amount), (from, amount.Negate()));

    internal void RegisterCommitted(Transaction t, bool isNew)
    {
        if (isNew) _transactions[t.Id] = t;
        _sortedTransactions = null;
        MarkDirty();
    }

    internal void UnregisterDeleted(Transaction t)
    {
        _transactions.Remove(t.Id);
        _sortedTransactions = null;
        MarkDirty();
    }

    internal void InvalidateTransactionOrder() => _sortedTransactions = null;
    internal void IndexSplit(Split s)
    {
        if (!_splitIndex.TryAdd(s.Id, s) && IsLoading) throw new AccountingException(ErrorCode.DataCorrupt, $"Duplicate split id {s.Id}.");
    }
    internal void UnindexSplit(Split s) { if (_splitIndex.TryGetValue(s.Id, out var x) && ReferenceEquals(x, s)) _splitIndex.Remove(s.Id); }

    internal Transaction LoadTransaction(Guid id, Commodity currency)
    {
        if (_transactions.ContainsKey(id)) throw new AccountingException(ErrorCode.DataCorrupt, $"Duplicate transaction id {id}.");
        var t = new Transaction(this, id, currency);
        _transactions[id] = t;
        _sortedTransactions = null;
        return t;
    }

    /// <summary>All committed transactions in standard order (date, closing flag, number, entered, description, id).</summary>
    public IReadOnlyList<Transaction> Transactions
    {
        get
        {
            if (_sortedTransactions is null)
            {
                var l = _transactions.Values.ToList();
                l.Sort((a, b) => Ordering.CompareTransactions(a, b));
                _sortedTransactions = l;
            }
            return _sortedTransactions;
        }
    }

    /// <summary>
    /// All committed splits, transaction by transaction in standard order. The LINQ entry point for reports.
    /// (For a transaction with an open edit this yields its working splits; balances and ordering use the committed state.)
    /// </summary>
    public IEnumerable<Split> Splits => Transactions.SelectMany(t => t.Splits);

    /// <summary>Finds a committed transaction by id; null when absent.</summary>
    public Transaction? FindTransaction(Guid id) => _transactions.TryGetValue(id, out var t) ? t : null;
    /// <summary>Finds a committed split by id; null when absent.</summary>
    public Split? FindSplit(Guid id) => _splitIndex.TryGetValue(id, out var s) ? s : null;

    // ---------------------------------------------------------------- lots

    /// <summary>The book's lots (kernel entity collection, persisted as "core.lot"). See <see cref="Lot"/>.</summary>
    public EntityCollection<Lot> Lots => Collection<Lot>();

    /// <summary>Creates a lot in <paramref name="account"/> and adds it to <see cref="Lots"/>.</summary>
    public Lot CreateLot(Account account, string title = "", string ownerKind = "", Guid? ownerId = null)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (!ReferenceEquals(account.Book, this) || account.IsDeleted || account.IsRoot) throw new AccountingException(ErrorCode.InvalidArgument, "The lot account must be a live account of this book.");
        return Lots.Add(new Lot { AccountId = account.Id, Title = title ?? "", OwnerKind = ownerKind ?? "", OwnerId = ownerId });
    }

    /// <summary>
    /// The committed splits whose <see cref="Split.LotId"/> is <paramref name="lotId"/>, in standard order. Uses the
    /// per-account lot index (the lot's own account when a <see cref="Lot"/> entity exists, else all accounts).
    /// </summary>
    public IReadOnlyList<Split> SplitsInLot(Guid lotId)
    {
        if (_collections.TryGetValue(typeof(Lot), out var lc) && ((EntityCollection<Lot>)lc).Find(lotId) is { } lot)
            return FindAccount(lot.AccountId)?.SplitsInLot(lotId) ?? Array.Empty<Split>();
        var result = new List<Split>();
        foreach (var a in _accounts.Values) if (a.HasSplits) result.AddRange(a.SplitsInLot(lotId));
        result.Sort(Ordering.CompareSplits);
        return result;
    }
    /// <summary>Starts a split query (same as <see cref="SplitQuery.All"/>).</summary>
    public SplitQuery Query() => SplitQuery.All;

    // ---------------------------------------------------------------- module collections

    /// <summary>
    /// The typed collection of module entities of type <typeparamref name="T"/> (created on first use). Register the
    /// type with <see cref="BookSerializer.RegisterModule(string, Type)"/> to have it saved and loaded with the book.
    /// Data of a type that was registered only after the book had been loaded is hydrated here on first access.
    /// </summary>
    public EntityCollection<T> Collection<T>() where T : class, IEntity
    {
        AttachModules();
        return (EntityCollection<T>)CollectionFor(typeof(T));
    }

    internal IEnumerable<IEntityCollection> Collections => _collections.Values;

    internal IEntityCollection CollectionFor(Type entityType)
    {
        if (!_collections.TryGetValue(entityType, out var c))
            _collections[entityType] = c = (IEntityCollection)Activator.CreateInstance(typeof(EntityCollection<>).MakeGenericType(entityType),
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null, new object[] { this }, null)!;
        if (UnknownModuleData.Count > 0) BookSerializer.HydrateParked(this, entityType, c);
        return c;
    }

    /// <summary>Hydrates every parked module section whose type has been registered since the book was loaded.</summary>
    internal void HydrateAllParked()
    {
        if (UnknownModuleData.Count == 0) return;
        foreach (var name in UnknownModuleData.Keys.ToList())
            if (BookSerializer.GetModuleType(name) is { } type) CollectionFor(type);
    }

    /// <summary>Module data that was present in a loaded file but whose module is not registered; preserved on save.</summary>
    internal Dictionary<string, string> UnknownModuleData { get; } = new(StringComparer.Ordinal);

    /// <summary>Discriminators of module data present in the file for which no entity type is registered (kept untouched on save).</summary>
    public IReadOnlyCollection<string> UnloadedModuleData => UnknownModuleData.Keys.ToList();

    /// <summary>
    /// A read-only, untyped view of every module entity collection of this book, so that a module that references
    /// only the kernel (Audit, Reconciliation, ImportExport...) can enumerate other modules' entities through
    /// <see cref="IEntity"/> / <see cref="IAuditedEntity"/> without knowing their CLR types.
    /// </summary>
    public IReadOnlyList<EntityCollectionInfo> EntityCollections
    {
        get
        {
            HydrateAllParked();
            return _collections.Values.Select(c => new EntityCollectionInfo(c, BookSerializer.GetDiscriminator(c.EntityType)))
                .OrderBy(i => i.Discriminator ?? i.EntityType.FullName, StringComparer.Ordinal).ToList();
        }
    }

    /// <summary>The untyped view of one collection by discriminator (e.g. "business.invoice"); null when there is none.</summary>
    public EntityCollectionInfo? FindEntityCollection(string discriminator)
    {
        if (BookSerializer.GetModuleType(discriminator) is not { } type) return null;
        return new EntityCollectionInfo(CollectionFor(type), discriminator);
    }

    /// <summary>Finds a module entity of any collection by id; null when absent.</summary>
    public IEntity? FindEntity(Guid id)
    {
        HydrateAllParked();
        foreach (var c in _collections.Values) if (c.FindUntyped(id) is { } e) return e;
        return null;
    }

    /// <summary>
    /// Resolves any id to the object it identifies in this book: an <see cref="Account"/>, <see cref="Transaction"/>,
    /// <see cref="Split"/> or module entity; null when unknown. Lets modules validate stored cross-references.
    /// </summary>
    public object? FindAny(Guid id) => (object?)FindAccount(id) ?? (object?)FindTransaction(id) ?? (object?)FindSplit(id) ?? FindEntity(id);

    // ---------------------------------------------------------------- events

    /// <summary>
    /// Raised before a commit is applied (after scrubbing, with the transaction in the state about to be committed).
    /// Handlers may veto, which fails the commit with <see cref="ErrorCode.Vetoed"/> and leaves the edit open.
    /// Raised for every kind of commit - check <see cref="TransactionChangingEventArgs.Operation"/>.
    /// </summary>
    public event EventHandler<TransactionChangingEventArgs>? TransactionCommitting;
    /// <summary>
    /// Raised before a transaction is deleted (explicitly, by being emptied, or with a deleted account - in that case
    /// during the account deletion's pre-check, before anything changed). Handlers may veto.
    /// </summary>
    public event EventHandler<TransactionChangingEventArgs>? TransactionDeleting;
    /// <summary>Raised before <see cref="Transaction.Approve"/> records an approval. Handlers may veto.</summary>
    public event EventHandler<TransactionApprovingEventArgs>? TransactionApproving;
    /// <summary>Raised after a transaction commit (Added on first commit, Modified afterwards).</summary>
    public event EventHandler<TransactionEventArgs>? TransactionCommitted;
    /// <summary>Raised after a transaction is deleted.</summary>
    public event EventHandler<TransactionEventArgs>? TransactionDeleted;
    /// <summary>Raised after an account is added, modified (including re-parenting) or removed.</summary>
    public event EventHandler<AccountEventArgs>? AccountChanged;
    /// <summary>
    /// Raised before an account is deleted or merged away; handlers may veto (e.g. the account is referenced by an
    /// invoice). For a merge <see cref="AccountDeletingEventArgs.MergedInto"/> names the surviving account.
    /// </summary>
    public event EventHandler<AccountDeletingEventArgs>? AccountDeleting;
    /// <summary>Raised after a module entity is added, updated or removed through an <see cref="EntityCollection{T}"/>.</summary>
    public event EventHandler<EntityChangedEventArgs>? EntityChanged;
    /// <summary>Raised after a slot of the book, an account, a committed transaction or one of its splits changed.</summary>
    public event EventHandler<SlotChangedEventArgs>? SlotChanged;

    private static readonly IReadOnlyList<Guid> NoIds = Array.Empty<Guid>();

    internal void RaiseTransactionCommitting(Transaction t, ChangeKind kind, TransactionOperation operation, JournalEntry? before)
    {
        if (IsLoading || TransactionCommitting is null) return;
        var args = new TransactionChangingEventArgs(t, kind, operation, CurrentUser, before);
        TransactionCommitting.Invoke(this, args);
        if (args.Vetoes.Count > 0)
            throw new AccountingException(ErrorCode.Vetoed, $"Transaction '{t}' cannot be committed: {string.Join("; ", args.Vetoes)}");
    }
    internal void RaiseTransactionDeleting(Transaction t)
    {
        if (IsLoading || TransactionDeleting is null) return;
        var args = new TransactionChangingEventArgs(t, ChangeKind.Removed, TransactionOperation.Delete, CurrentUser, null);
        TransactionDeleting.Invoke(this, args);
        if (args.Vetoes.Count > 0)
            throw new AccountingException(ErrorCode.Vetoed, $"Transaction '{t}' cannot be deleted: {string.Join("; ", args.Vetoes)}");
    }
    /// <summary>
    /// Asks the <see cref="TransactionDeleting"/> handlers whether deleting <paramref name="t"/> would be vetoed,
    /// without deleting anything. Returns the reasons (empty when no handler objects). Lets a multi-step operation
    /// refuse before its first change instead of failing half-way (e.g. a module's period lock).
    /// </summary>
    public IReadOnlyList<string> GetDeleteVetoes(Transaction t)
    {
        ArgumentNullException.ThrowIfNull(t);
        if (IsLoading || TransactionDeleting is null || t.IsDeleted) return Array.Empty<string>();
        var args = new TransactionChangingEventArgs(t, ChangeKind.Removed, TransactionOperation.Delete, CurrentUser, null);
        TransactionDeleting.Invoke(this, args);
        return args.Vetoes.ToList();
    }
    internal void RaiseTransactionApproving(Transaction t, string approver)
    {
        if (IsLoading || TransactionApproving is null) return;
        var args = new TransactionApprovingEventArgs(t, approver, CurrentUser);
        TransactionApproving.Invoke(this, args);
        if (args.Vetoes.Count > 0)
            throw new AccountingException(ErrorCode.Vetoed, $"Transaction '{t}' cannot be approved by {approver}: {string.Join("; ", args.Vetoes)}");
    }
    internal void RaiseTransactionCommitted(Transaction t, ChangeKind kind, IReadOnlyCollection<Account> accounts, TransactionOperation operation,
        JournalEntry? before, IReadOnlyList<Guid> removed, IReadOnlyList<Guid> added, IReadOnlyCollection<Guid> lots)
    {
        if (!IsLoading) TransactionCommitted?.Invoke(this, new TransactionEventArgs(t, kind, CurrentUser, Clock.Now, accounts, operation, before, removed, added, lots));
    }
    internal void RaiseTransactionDeleted(Transaction t, IReadOnlyCollection<Account> accounts, JournalEntry? last, IReadOnlyList<Guid> removed, IReadOnlyCollection<Guid> lots)
    {
        if (!IsLoading) TransactionDeleted?.Invoke(this, new TransactionEventArgs(t, ChangeKind.Removed, CurrentUser, Clock.Now, accounts, TransactionOperation.Delete, last, removed, NoIds, lots));
    }
    internal void RaiseAccountChanged(Account a, ChangeKind kind, string? property = null, string? oldValue = null, string? newValue = null, Account? mergedInto = null)
    {
        if (IsLoading) return;
        MarkDirty();
        AccountChanged?.Invoke(this, new AccountEventArgs(a, kind, CurrentUser, Clock.Now, property, oldValue, newValue, mergedInto));
    }
    internal void RaiseEntityChanged(IEntity entity, Type type, ChangeKind kind)
    {
        if (IsLoading) return;
        MarkDirty();
        string? discriminator = BookSerializer.GetDiscriminator(type);
        Journal.RecordKernelEvent(kind switch { ChangeKind.Added => "entity.added", ChangeKind.Removed => "entity.removed", _ => "entity.changed" },
            discriminator ?? type.FullName ?? type.Name, entity.Id);
        EntityChanged?.Invoke(this, new EntityChangedEventArgs(entity, type, kind, CurrentUser, Clock.Now, discriminator));
    }
}
