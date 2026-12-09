using AccountingSoftware.Core;

namespace AccountingSoftware.ImportExport;

/// <summary>Where a QIF account or category goes in the book.</summary>
public sealed class QifMapping
{
    /// <summary>Full account path in the book (created at commit when missing).</summary>
    public string Path { get; set; } = "";
    /// <summary>Account type used when the account has to be created.</summary>
    public AccountType Type { get; set; } = AccountType.Bank;
}

/// <summary>The mapping of QIF accounts and categories to book accounts; editable before conversion.</summary>
public sealed class QifMappings
{
    /// <summary>QIF account name to book account.</summary>
    public Dictionary<string, QifMapping> Accounts { get; } = new(StringComparer.Ordinal);
    /// <summary>QIF category name (without class) to book account. The empty name is the fallback for uncategorised amounts.</summary>
    public Dictionary<string, QifMapping> Categories { get; } = new(StringComparer.Ordinal);
}

/// <summary>Options of a QIF conversion.</summary>
public sealed class QifImportOptions
{
    /// <summary>
    /// Currency of the imported accounts and transactions. Null = the currency shared by the existing book accounts
    /// the QIF accounts are mapped to, else the book's default currency.
    /// </summary>
    public Commodity? Currency { get; set; }
    /// <summary>Reconcile state for transactions that are neither cleared nor reconciled in the file.</summary>
    public ReconcileState DefaultStatus { get; set; } = ReconcileState.NotReconciled;
    /// <summary>Equity account that receives opening balances.</summary>
    public string EquityAccount { get; set; } = "Equity:Retained Earnings";
    /// <summary>Account for amounts without a category.</summary>
    public string UnspecifiedAccount { get; set; } = "Unspecified";
    /// <summary>Mappings to use; null = <see cref="QifImporter.ProposeMappings"/>.</summary>
    public QifMappings? Mappings { get; set; }
    /// <summary>Remember the mappings in the book at commit so the next import proposes them again.</summary>
    public bool RememberMappings { get; set; } = true;
    /// <summary>Commodity namespace for securities that have to be created.</summary>
    public string SecurityNamespace { get; set; } = "STOCK";
    /// <summary>Smallest fraction of securities that have to be created.</summary>
    public int SecurityFraction { get; set; } = 1_000_000;
}

/// <summary>An account the import will create.</summary>
/// <param name="FullName">Full account path.</param>
/// <param name="Type">Account type.</param>
/// <param name="CommodityNamespace">Namespace of the account commodity.</param>
/// <param name="CommodityMnemonic">Mnemonic of the account commodity.</param>
public sealed record QifPlannedAccount(string FullName, AccountType Type, string CommodityNamespace, string CommodityMnemonic);

/// <summary>A security the import will create.</summary>
/// <param name="Namespace">Commodity namespace.</param>
/// <param name="Mnemonic">Ticker symbol (or the name when the file gives no symbol).</param>
/// <param name="FullName">Security name.</param>
/// <param name="Fraction">Smallest fraction.</param>
public sealed record QifPlannedCommodity(string Namespace, string Mnemonic, string FullName, int Fraction);

/// <summary>A price the import will add.</summary>
/// <param name="CommodityNamespace">Namespace of the priced commodity.</param>
/// <param name="CommodityMnemonic">Mnemonic of the priced commodity.</param>
/// <param name="Date">Price date.</param>
/// <param name="Value">Price in the import currency.</param>
public sealed record QifPlannedPrice(string CommodityNamespace, string CommodityMnemonic, DateOnly Date, Rational Value);

/// <summary>One split of a planned transaction, addressed by account path.</summary>
public sealed class QifPlannedSplit
{
    /// <summary>Full path of the account.</summary>
    public string AccountPath { get; set; } = "";
    /// <summary>Quantity in the account commodity.</summary>
    public Rational Amount { get; set; }
    /// <summary>Value in the import currency.</summary>
    public Rational Value { get; set; }
    /// <summary>Memo.</summary>
    public string Memo { get; set; } = "";
    /// <summary>Action (investment transactions).</summary>
    public string Action { get; set; } = "";
    /// <summary>Reconcile state.</summary>
    public ReconcileState ReconcileState { get; set; } = ReconcileState.NotReconciled;
    /// <summary>Stock-split leg.</summary>
    public bool IsStockSplit { get; set; }
    /// <summary>True when the split is the other end of a transfer written as <c>[Account]</c> in the file.</summary>
    public bool IsTransfer { get; set; }
}

/// <summary>A transaction the import will create.</summary>
public sealed class QifPlannedTransaction
{
    /// <summary>Posting date.</summary>
    public DateOnly Date { get; set; }
    /// <summary>Number.</summary>
    public string Num { get; set; } = "";
    /// <summary>Description (payee).</summary>
    public string Description { get; set; } = "";
    /// <summary>Notes.</summary>
    public string? Notes { get; set; }
    /// <summary>Splits; the first is the "near" split in the QIF account.</summary>
    public List<QifPlannedSplit> Splits { get; } = new();
    /// <summary>Void reason ("QIF" for payees starting with **VOID**).</summary>
    public string? VoidReason { get; set; }
    /// <summary>
    /// Path of the account of the first ("near") split: the QIF account for bank records, the security account for
    /// trades, the <c>L</c> account for the "...x" investment actions.
    /// </summary>
    public string NearAccountPath { get; set; } = "";
    /// <summary>
    /// Path of the QIF account the record was read from (the brokerage account for investment records). The other
    /// side of a transfer names this account, so it identifies the record when transfers are de-duplicated.
    /// </summary>
    public string QifAccountPath { get; set; } = "";
    /// <summary>True for investment records.</summary>
    public bool IsInvestment { get; set; }
    /// <summary>Line of the record in its file.</summary>
    public int Line { get; set; }
    /// <summary>Set to leave the transaction out of the commit.</summary>
    public bool Excluded { get; set; }
}

/// <summary>
/// An existing book account the import would post into although its commodity is not the one the import uses for
/// it (the import currency for cash and category accounts, the security for security accounts). Posting would
/// silently assume a 1:1 rate, so <see cref="QifImporter.Commit"/> refuses while such a conflict remains.
/// </summary>
/// <param name="AccountPath">Full path of the existing account.</param>
/// <param name="ExpectedCommodity">Unique name (<c>NAMESPACE::MNEMONIC</c>) of the commodity the import uses.</param>
/// <param name="ActualCommodity">Unique name of the account's commodity.</param>
public sealed record QifCommodityConflict(string AccountPath, string ExpectedCommodity, string ActualCommodity);

/// <summary>The result of converting QIF files: everything that <see cref="QifImporter.Commit"/> will create.</summary>
public sealed class QifImportPlan
{
    /// <summary>Import currency.</summary>
    public Commodity Currency { get; internal set; } = null!;
    /// <summary>Mappings that were used.</summary>
    public QifMappings Mappings { get; internal set; } = new();
    /// <summary>Securities to create.</summary>
    public List<QifPlannedCommodity> Commodities { get; } = new();
    /// <summary>Accounts to create (parents are created as needed).</summary>
    public List<QifPlannedAccount> Accounts { get; } = new();
    /// <summary>Transactions to create.</summary>
    public List<QifPlannedTransaction> Transactions { get; } = new();
    /// <summary>Prices to add.</summary>
    public List<QifPlannedPrice> Prices { get; } = new();
    /// <summary>Number of transfer halves dropped because the other account's side of the same transfer is in the import.</summary>
    public int TransferHalvesMerged { get; internal set; }
    /// <summary>Problems found during conversion (skipped records, assumptions).</summary>
    public List<string> Warnings { get; } = new();
    /// <summary>
    /// Existing accounts whose commodity does not fit the import (see <see cref="QifCommodityConflict"/>), as found
    /// by <see cref="QifImporter.Convert"/>. Resolve them by mapping to another account, by setting
    /// <see cref="QifImportOptions.Currency"/>, or by excluding the transactions concerned, then convert again;
    /// <see cref="QifImporter.Commit"/> re-checks and throws while a conflict remains.
    /// </summary>
    public List<QifCommodityConflict> CommodityConflicts { get; } = new();
    internal QifImportOptions Options { get; set; } = new();
    /// <summary>Commodity (namespace, mnemonic) each account path is used with by the conversion.</summary>
    internal Dictionary<string, (string Namespace, string Mnemonic)> ExpectedCommodities { get; } = new(StringComparer.Ordinal);
}

/// <summary>A planned transaction that looks like one already in the book (same account, same amount, within 7 days).</summary>
/// <param name="Planned">The planned transaction.</param>
/// <param name="Existing">The existing transaction.</param>
public sealed record QifDuplicateCandidate(QifPlannedTransaction Planned, Transaction Existing);

/// <summary>Summary of a QIF commit.</summary>
public sealed class QifImportResult
{
    /// <summary>Accounts created (including parents).</summary>
    public List<Account> CreatedAccounts { get; } = new();
    /// <summary>Securities created.</summary>
    public List<Commodity> CreatedCommodities { get; } = new();
    /// <summary>Transactions created.</summary>
    public List<Transaction> CreatedTransactions { get; } = new();
    /// <summary>Prices added.</summary>
    public int PricesAdded { get; internal set; }
    /// <summary>Planned transactions left out (confirmed duplicates and excluded ones).</summary>
    public int Skipped { get; internal set; }
    /// <summary>Warnings (records that could not be posted).</summary>
    public List<string> Warnings { get; } = new();
}

/// <summary>
/// QIF import: converts parsed <see cref="QifFile"/>s into a plan (accounts, securities, transactions, prices),
/// finds likely duplicates in the book and commits the plan. Nothing is written before <see cref="Commit"/>.
/// </summary>
public sealed class QifImporter
{
    /// <summary>Book slot remembering QIF account mappings (name to path).</summary>
    public const string AccountMapSlot = "import.qif.accountMap";
    /// <summary>Book slot remembering QIF category mappings (name to path).</summary>
    public const string CategoryMapSlot = "import.qif.categoryMap";
    /// <summary>Days either side of the posting date in which an equal existing split counts as a possible duplicate.</summary>
    public const int DuplicateWindowDays = 7;

    /// <summary>Creates an importer for a book.</summary>
    public QifImporter(Book book) => Book = book ?? throw new ArgumentNullException(nameof(book));

    /// <summary>The target book.</summary>
    public Book Book { get; }

    // ------------------------------------------------------------------ mappings

    /// <summary>
    /// Default mappings for every account and category used by the files: remembered mappings first, then existing
    /// accounts of the same name, then <c>Assets:</c>/<c>Liabilities:</c> for accounts and
    /// <c>Income:</c>/<c>Expenses:</c> for categories.
    /// </summary>
    public QifMappings ProposeMappings(IEnumerable<QifFile> files, QifImportOptions? options = null)
    {
        options ??= new QifImportOptions();
        var ctx = new Context(this, options, new QifMappings());
        foreach (var f in files) ctx.Scan(f);
        return ctx.Mappings;
    }

    // ------------------------------------------------------------------ convert

    /// <summary>Converts the files into a plan. Transfers recorded from both accounts are merged into one transaction.</summary>
    public QifImportPlan Convert(IEnumerable<QifFile> files, QifImportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(files);
        options ??= new QifImportOptions();
        var mappings = options.Mappings ?? new QifMappings();
        var ctx = new Context(this, options, mappings);
        var list = files.ToList();
        foreach (var f in list) ctx.Scan(f);
        ctx.ResolveCurrency(list);
        foreach (var f in list) ctx.ConvertFile(f);
        ctx.MergeTransfers();
        ctx.Plan.Mappings = mappings;
        var plan = ctx.Plan;
        foreach (var c in FindCommodityConflicts(plan, _ => true))
        {
            plan.CommodityConflicts.Add(c);
            plan.Warnings.Add($"Account '{c.AccountPath}' is in {c.ActualCommodity} but the import would post {c.ExpectedCommodity} into it; " +
                              "map to another account or set the import currency before committing.");
        }
        return plan;
    }

    /// <summary>
    /// Existing accounts used by the included transactions whose commodity differs from the one the plan posts.
    /// A path the conversion did not produce (edited by the caller) is expected to be in the import currency unless
    /// its split carries a quantity different from its value.
    /// </summary>
    private List<QifCommodityConflict> FindCommodityConflicts(QifImportPlan plan, Func<QifPlannedTransaction, bool> include)
    {
        var result = new List<QifCommodityConflict>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var t in plan.Transactions)
        {
            if (!include(t)) continue;
            foreach (var s in t.Splits)
            {
                if (seen.Contains(s.AccountPath)) continue;
                var actual = Book.FindAccountByFullName(s.AccountPath)?.Commodity;
                if (actual is null) continue;                       // created at commit with the planned commodity
                string expectedName;
                if (plan.ExpectedCommodities.TryGetValue(s.AccountPath, out var e))
                {
                    var expected = Book.Commodities.Lookup(e.Namespace, e.Mnemonic);
                    if (expected is not null && actual.Equiv(expected)) continue;
                    expectedName = expected?.UniqueName ?? e.Namespace + "::" + e.Mnemonic;
                }
                else
                {
                    if (actual.Equiv(plan.Currency) || s.Amount != s.Value) continue;
                    expectedName = plan.Currency.UniqueName;
                }
                seen.Add(s.AccountPath);
                result.Add(new QifCommodityConflict(s.AccountPath, expectedName, actual.UniqueName));
            }
        }
        return result;
    }

    /// <summary>
    /// Finds planned transactions that may already be in the book: an existing split in the same account with the
    /// same amount, posted within <see cref="DuplicateWindowDays"/> days. The user confirms which are duplicates.
    /// </summary>
    public IReadOnlyList<QifDuplicateCandidate> FindDuplicates(QifImportPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var result = new List<QifDuplicateCandidate>();
        foreach (var t in plan.Transactions.Where(t => !t.Excluded))
        {
            var seen = new HashSet<Guid>();
            foreach (var s in t.Splits)
            {
                var account = Book.FindAccountByFullName(s.AccountPath);
                if (account is null) continue;
                foreach (var existing in account.Splits)
                {
                    if (Math.Abs(existing.Transaction.PostedDate.DayNumber - t.Date.DayNumber) > DuplicateWindowDays) continue;
                    if (existing.Amount != s.Amount) continue;
                    if (seen.Add(existing.Transaction.Id)) result.Add(new QifDuplicateCandidate(t, existing.Transaction));
                }
            }
        }
        return result;
    }

    /// <summary>
    /// Creates the plan's securities, accounts, transactions and prices. Planned transactions named in
    /// <paramref name="confirmedDuplicates"/> (or flagged <see cref="QifPlannedTransaction.Excluded"/>) are left out.
    /// Created transactions carry original-entry attribution ("import:qif").
    /// </summary>
    /// <exception cref="AccountingException">
    /// <see cref="ErrorCode.InvalidState"/>: a transaction to be committed posts into an existing account of another
    /// commodity (see <see cref="QifImportPlan.CommodityConflicts"/>). Nothing has been written.
    /// </exception>
    public QifImportResult Commit(QifImportPlan plan, IEnumerable<QifDuplicateCandidate>? confirmedDuplicates = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        Book.EnsureWritable();
        var result = new QifImportResult();
        var skip = new HashSet<QifPlannedTransaction>(confirmedDuplicates?.Select(d => d.Planned) ?? Enumerable.Empty<QifPlannedTransaction>());
        var currency = plan.Currency;

        var conflicts = FindCommodityConflicts(plan, t => !t.Excluded && !skip.Contains(t));
        if (conflicts.Count > 0)
            throw new AccountingException(ErrorCode.InvalidState,
                "The import would post into accounts of another commodity at an assumed rate of 1: " +
                string.Join("; ", conflicts.Select(c => $"'{c.AccountPath}' is in {c.ActualCommodity}, the import uses {c.ExpectedCommodity}")) +
                ". Map these to other accounts or choose the import currency, then convert again.");

        foreach (var c in plan.Commodities)
        {
            if (Book.Commodities.Lookup(c.Namespace, c.Mnemonic) is not null) continue;
            result.CreatedCommodities.Add(Book.Commodities.Add(c.Namespace, c.Mnemonic, c.FullName, c.Fraction));
        }
        foreach (var a in plan.Accounts)
        {
            var commodity = Book.Commodities.Lookup(a.CommodityNamespace, a.CommodityMnemonic) ?? currency;
            EnsureAccount(a.FullName, a.Type, commodity, currency, result);
        }

        int seq = 0;
        foreach (var t in plan.Transactions)
        {
            if (t.Excluded || skip.Contains(t)) { result.Skipped++; continue; }
            try
            {
                var draft = new ImportDraft
                {
                    PostedDate = t.Date, Num = t.Num, Description = t.Description, Notes = t.Notes, Currency = currency,
                    Source = "qif", SourceLine = t.Line, VoidReason = t.VoidReason,
                };
                foreach (var s in t.Splits)
                {
                    var account = Book.FindAccountByFullName(s.AccountPath)
                        ?? EnsureAccount(s.AccountPath, AccountType.Bank, currency, currency, result);
                    var d = draft.AddSplit(account, s.Amount, s.Value, s.Memo, s.Action);
                    d.ReconcileState = s.ReconcileState; d.IsStockSplit = s.IsStockSplit;
                }
                var txn = DraftPoster.Post(Book, draft, Book.Clock.StartOfDay(t.Date).AddMilliseconds(seq++));
                result.CreatedTransactions.Add(txn);
            }
            catch (AccountingException ex)
            {
                result.Warnings.Add($"line {t.Line} ({t.Date:yyyy-MM-dd} {t.Description}): {ex.Message}");
            }
        }

        foreach (var p in plan.Prices)
        {
            var commodity = Book.Commodities.Lookup(p.CommodityNamespace, p.CommodityMnemonic);
            if (commodity is null || commodity.Equiv(currency)) continue;
            if (Book.Prices.LookupDay(commodity, currency, p.Date) is not null) continue;
            if (Book.Prices.Add(commodity, currency, p.Date, p.Value, PriceSource.UserPrice, "unknown") is not null) result.PricesAdded++;
        }

        if (plan.Options.RememberMappings)
        {
            var accounts = Book.Slots.Get<Dictionary<string, string>>(AccountMapSlot) ?? new();
            foreach (var (k, v) in plan.Mappings.Accounts) accounts[k] = v.Path;
            if (accounts.Count > 0) Book.Slots.Set(AccountMapSlot, accounts);
            var categories = Book.Slots.Get<Dictionary<string, string>>(CategoryMapSlot) ?? new();
            foreach (var (k, v) in plan.Mappings.Categories) if (k.Length > 0) categories[k] = v.Path;
            if (categories.Count > 0) Book.Slots.Set(CategoryMapSlot, categories);
        }
        return result;
    }

    private Account EnsureAccount(string path, AccountType leafType, Commodity leafCommodity, Commodity currency, QifImportResult result)
    {
        var existing = Book.FindAccountByFullName(path);
        if (existing is not null) return existing;
        var parts = path.Split(Book.AccountSeparator, StringSplitOptions.RemoveEmptyEntries);
        Account parent = Book.Root;
        for (int i = 0; i < parts.Length; i++)
        {
            bool leaf = i == parts.Length - 1;
            var child = parent.FindChild(parts[i]);
            if (child is null)
            {
                var type = leaf ? leafType : ParentType(leafType);
                if (!AccountTypeRules.CanBeChildOf(type, parent.Type))
                {
                    type = AccountTypeRules.IsValidForCreation(parent.Type) && !AccountTypeRules.IsPriced(parent.Type) ? parent.Type : AccountType.Asset;
                    if (leaf) result.Warnings.Add($"Account '{path}' could not be created as {leafType} under a {parent.Type} account; created as {type}.");
                }
                child = Book.CreateAccount(parts[i], type, leaf ? leafCommodity : currency, parent.IsRoot ? null : parent);
                result.CreatedAccounts.Add(child);
            }
            parent = child;
        }
        return parent;
    }

    private static AccountType ParentType(AccountType leaf) => leaf switch
    {
        AccountType.Credit or AccountType.Liability or AccountType.Payable => AccountType.Liability,
        AccountType.Income => AccountType.Income,
        AccountType.Expense => AccountType.Expense,
        AccountType.Equity => AccountType.Equity,
        AccountType.Trading => AccountType.Trading,
        _ => AccountType.Asset,
    };

    // ------------------------------------------------------------------ conversion context

    private sealed class Context
    {
        private readonly QifImporter _owner;
        private readonly Book _book;
        private readonly QifImportOptions _options;
        private readonly Dictionary<string, string> _rememberedAccounts, _rememberedCategories;
        private readonly Dictionary<string, QifAccount> _qifAccounts = new(StringComparer.Ordinal);
        private readonly Dictionary<string, QifCategory> _qifCategories = new(StringComparer.Ordinal);
        private readonly Dictionary<string, QifSecurity> _qifSecurities = new(StringComparer.Ordinal);
        private readonly Dictionary<string, QifPlannedAccount> _plannedAccounts = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Rational> _shares = new(StringComparer.Ordinal);
        private readonly Dictionary<QifFile, string?> _openingAccount = new();
        private readonly string _sep;

        public QifMappings Mappings { get; }
        public QifImportPlan Plan { get; } = new();

        public Context(QifImporter owner, QifImportOptions options, QifMappings mappings)
        {
            _owner = owner; _book = owner.Book; _options = options; Mappings = mappings;
            _sep = _book.AccountSeparator;
            _rememberedAccounts = _book.Slots.Get<Dictionary<string, string>>(AccountMapSlot) ?? new();
            _rememberedCategories = _book.Slots.Get<Dictionary<string, string>>(CategoryMapSlot) ?? new();
            Plan.Currency = options.Currency ?? _book.DefaultCurrency;
            Plan.Options = options;
        }

        /// <summary>
        /// Without an explicit currency, uses the currency shared by all existing accounts the QIF accounts of the
        /// files are mapped to (so a file for an existing EUR account imports in EUR into a USD book).
        /// </summary>
        public void ResolveCurrency(IEnumerable<QifFile> files)
        {
            if (_options.Currency is not null) return;
            Commodity? shared = null;
            foreach (var file in files)
                foreach (var name in file.Transactions.Select(t => AccountNameOf(file, t)).Distinct(StringComparer.Ordinal))
                {
                    if (!Mappings.Accounts.TryGetValue(name, out var m)) continue;
                    var c = _book.FindAccountByFullName(m.Path)?.Commodity;
                    if (c is null) continue;
                    if (!c.IsCurrency) return;                      // mapped to a security account: reported as a conflict
                    if (shared is null) shared = c;
                    else if (!shared.Equiv(c)) return;              // mixed currencies: keep the default, conflicts are reported
                }
            if (shared is null || shared.Equiv(Plan.Currency)) return;
            Plan.Currency = shared;
            Plan.Warnings.Add($"The import currency is {shared.Mnemonic}, the currency of the account(s) the file is imported into.");
        }

        // ---- scanning: collect declarations and default mappings

        public void Scan(QifFile file)
        {
            foreach (var a in file.Accounts) _qifAccounts.TryAdd(a.Name, a);
            foreach (var c in file.Categories) _qifCategories.TryAdd(c.Name, c);
            foreach (var s in file.Securities) _qifSecurities.TryAdd(s.Name, s);

            // opening balance: the first undated-account record may name the account
            string? opening = null;
            var first = file.Transactions.FirstOrDefault(t => t.AccountName is null);
            if (first is not null && string.Equals(first.Payee.Trim(), "Opening Balance", StringComparison.OrdinalIgnoreCase)
                && TryTransfer(StripClass(first.Category), out var named))
                opening = named;
            _openingAccount[file] = opening;

            foreach (var t in file.Transactions)
            {
                string account = AccountNameOf(file, t);
                AccountMapping(account, t.SectionType);
                if (t.IsInvestment) { ScanCategory(StripClass(t.Category), Rational.Zero); continue; }
                if (t.Splits.Count > 0)
                    foreach (var s in t.Splits) ScanCategory(StripClass(s.Category), Amount(file, s.AmountText));
                else ScanCategory(StripClass(t.Category), Amount(file, t.AmountText));
            }
        }

        private void ScanCategory(string category, Rational amount)
        {
            if (TryTransfer(category, out var target)) AccountMapping(target, "");
            else if (category.Length > 0) CategoryMapping(category, amount);
        }

        private string AccountNameOf(QifFile file, QifTransaction t) =>
            t.AccountName ?? _openingAccount.GetValueOrDefault(file) ?? file.DefaultAccountName;

        private static string StripClass(string category)
        {
            string c = category ?? "";
            int bar = c.IndexOf('|');
            if (bar >= 0) c = c[..bar];
            if (!c.StartsWith('['))
            {
                int slash = c.IndexOf('/');
                if (slash >= 0) c = c[..slash];
            }
            else
            {
                int close = c.IndexOf(']');
                if (close >= 0) c = c[..(close + 1)];
            }
            return c.Trim();
        }

        private static string SecondCategory(string category)
        {
            int bar = (category ?? "").IndexOf('|');
            return bar < 0 ? "" : StripClass(category![(bar + 1)..]);
        }

        private static bool TryTransfer(string category, out string account)
        {
            account = "";
            if (category.Length >= 2 && category[0] == '[' && category[^1] == ']') { account = category[1..^1].Trim(); return account.Length > 0; }
            return false;
        }

        private Rational Amount(QifFile file, string text) =>
            QifParse.TryParseAmount(text, file.NumberFormat, out var v) ? v : Rational.Zero;

        private QifMapping AccountMapping(string qifName, string sectionType)
        {
            if (Mappings.Accounts.TryGetValue(qifName, out var m)) return m;
            string typeText = _qifAccounts.TryGetValue(qifName, out var declared) && declared.Type.Length > 0 ? declared.Type.ToLowerInvariant() : sectionType;
            var (root, type) = typeText switch
            {
                "ccard" => ("Liabilities", AccountType.Credit),
                "oth l" => ("Liabilities", AccountType.Liability),
                "cash" => ("Assets", AccountType.Cash),
                "oth a" or "oth s" => ("Assets", AccountType.Asset),
                _ => ("Assets", AccountType.Bank),
            };
            string? path = null;
            if (_rememberedAccounts.TryGetValue(qifName, out var remembered)) path = remembered;
            else if (_book.FindAccountByFullName(qifName) is { IsRoot: false } exact) path = exact.FullName;
            else
            {
                var byName = _book.Accounts.Where(a => a.Name == qifName && AccountTypeRules.IsAssetOrLiability(a.Type) && !AccountTypeRules.IsPriced(a.Type)).Take(2).ToList();
                if (byName.Count == 1) path = byName[0].FullName;
            }
            path ??= root + _sep + qifName;
            m = new QifMapping { Path = path, Type = _book.FindAccountByFullName(path)?.Type ?? type };
            Mappings.Accounts[qifName] = m;
            return m;
        }

        private QifMapping CategoryMapping(string category, Rational amount)
        {
            if (Mappings.Categories.TryGetValue(category, out var m)) return m;
            if (category.Length == 0)
            {
                m = new QifMapping { Path = _options.UnspecifiedAccount, Type = _book.FindAccountByFullName(_options.UnspecifiedAccount)?.Type ?? (amount.IsPositive ? AccountType.Income : AccountType.Expense) };
                Mappings.Categories[category] = m;
                return m;
            }
            bool income = _qifCategories.TryGetValue(category, out var declared) ? declared.IsIncome : amount.IsPositive;
            string? path = null;
            if (_rememberedCategories.TryGetValue(category, out var remembered)) path = remembered;
            else if (_book.FindAccountByFullName(category) is { IsRoot: false } exact && AccountTypeRules.IsIncomeOrExpense(exact.Type)) path = exact.FullName;
            else if (_book.FindAccountByFullName("Income" + _sep + category) is not null && (income || _book.FindAccountByFullName("Expenses" + _sep + category) is null)) path = "Income" + _sep + category;
            else if (_book.FindAccountByFullName("Expenses" + _sep + category) is not null) path = "Expenses" + _sep + category;
            path ??= (income ? "Income" : "Expenses") + _sep + category;
            m = new QifMapping { Path = path, Type = _book.FindAccountByFullName(path)?.Type ?? (income ? AccountType.Income : AccountType.Expense) };
            Mappings.Categories[category] = m;
            return m;
        }

        // ---- planned accounts

        private string Use(string path, AccountType type, Commodity? commodity = null, QifPlannedCommodity? plannedCommodity = null)
        {
            string ns = plannedCommodity?.Namespace ?? (commodity ?? Plan.Currency).Namespace;
            string mn = plannedCommodity?.Mnemonic ?? (commodity ?? Plan.Currency).Mnemonic;
            Plan.ExpectedCommodities.TryAdd(path, (ns, mn));
            if (_book.FindAccountByFullName(path) is not null || _plannedAccounts.ContainsKey(path)) return path;
            var planned = new QifPlannedAccount(path, type, ns, mn);
            _plannedAccounts[path] = planned;
            Plan.Accounts.Add(planned);
            return path;
        }

        private string UseMapping(QifMapping m) => Use(m.Path, m.Type);

        private string FarPath(string category, Rational farValue, out bool isTransfer)
        {
            isTransfer = TryTransfer(category, out var target);
            if (isTransfer) return UseMapping(AccountMapping(target, ""));
            return UseMapping(CategoryMapping(category, farValue.Negate()));
        }

        // ---- conversion

        public void ConvertFile(QifFile file)
        {
            foreach (var t in file.Transactions)
            {
                if (!QifParse.TryParseDate(t.DateText, file.DateFormat, out var date))
                {
                    Plan.Warnings.Add($"line {t.Line}: date '{t.DateText}' not understood; transaction skipped.");
                    continue;
                }
                string qifAccount = AccountNameOf(file, t);
                var near = AccountMapping(qifAccount, t.SectionType);
                if (t.IsInvestment) ConvertInvestment(file, t, date, qifAccount, near);
                else ConvertBank(file, t, date, qifAccount, near);
            }
            foreach (var p in file.Prices)
            {
                if (!QifParse.TryParseDate(p.DateText, file.DateFormat, out var date) || !QifParse.TryParseAmount(p.PriceText, file.NumberFormat, out var value) || !value.IsPositive)
                {
                    Plan.Warnings.Add($"price for '{p.Symbol}' on '{p.DateText}' not understood; skipped.");
                    continue;
                }
                var sec = _qifSecurities.Values.FirstOrDefault(s => s.Symbol == p.Symbol) ?? new QifSecurity { Name = p.Symbol, Symbol = p.Symbol };
                var (ns, mn, _) = SecurityCommodity(sec.Name);
                Plan.Prices.Add(new QifPlannedPrice(ns, mn, date, value));
            }
        }

        private void ConvertBank(QifFile file, QifTransaction t, DateOnly date, string qifAccount, QifMapping near)
        {
            string nearPath = UseMapping(near);
            var planned = new QifPlannedTransaction { Date = date, Num = t.Number, NearAccountPath = nearPath, QifAccountPath = nearPath, Line = t.Line };
            string payee = t.Payee;
            if (payee.StartsWith("**VOID**", StringComparison.OrdinalIgnoreCase))
            {
                payee = payee[8..].Trim();
                planned.VoidReason = "QIF";
            }
            if (payee.Length > 0) { planned.Description = payee; planned.Notes = t.Memo.Length > 0 ? t.Memo : null; }
            else planned.Description = t.Memo;

            bool isOpening = string.Equals(t.Payee.Trim(), "Opening Balance", StringComparison.OrdinalIgnoreCase);
            var parts = t.Splits.Count > 0
                ? t.Splits.Select(s => (Category: StripClass(s.Category), Memo: s.Memo.Length > 0 ? s.Memo : t.Memo, Amount: Amount(file, s.AmountText))).ToList()
                : new() { (StripClass(t.Category), t.Memo, Amount(file, t.AmountText)) };

            var nearSplit = new QifPlannedSplit
            {
                AccountPath = nearPath, Memo = t.Memo,
                ReconcileState = QifParse.ClearedStatus(t.Cleared, _options.DefaultStatus),
            };
            planned.Splits.Add(nearSplit);
            Rational total = Rational.Zero;
            foreach (var (category, memo, amount) in parts)
            {
                total += amount;
                string farPath; bool transfer;
                if (TryTransfer(category, out var target) && (target == qifAccount || (isOpening && AccountMapping(target, "").Path == nearPath)))
                {
                    farPath = Use(_options.EquityAccount, AccountType.Equity); transfer = false;
                }
                else farPath = FarPath(category, amount.Negate(), out transfer);
                planned.Splits.Add(new QifPlannedSplit { AccountPath = farPath, Amount = Round(amount.Negate()), Value = Round(amount.Negate()), Memo = memo, IsTransfer = transfer });
            }
            nearSplit.Amount = nearSplit.Value = Round(total);
            Plan.Transactions.Add(planned);
        }

        private Rational Round(Rational v) => v.ConvertTo(Plan.Currency.Fraction, RoundingMode.HalfUp);

        private (string Namespace, string Mnemonic, QifPlannedCommodity? Planned) SecurityCommodity(string securityName)
        {
            _qifSecurities.TryGetValue(securityName, out var sec);
            string symbol = sec is not null && sec.Symbol.Length > 0 ? sec.Symbol : securityName;
            var existing = _book.Commodities.NonCurrency.FirstOrDefault(c => c.Mnemonic == symbol)
                           ?? _book.Commodities.NonCurrency.FirstOrDefault(c => c.FullName == securityName);
            if (existing is not null) return (existing.Namespace, existing.Mnemonic, null);
            string ns = sec is not null && sec.Type.Contains("Mutual", StringComparison.OrdinalIgnoreCase) ? "FUND" : _options.SecurityNamespace;
            var planned = Plan.Commodities.FirstOrDefault(c => c.Mnemonic == symbol);
            if (planned is null)
            {
                planned = new QifPlannedCommodity(ns, symbol, securityName, _options.SecurityFraction);
                Plan.Commodities.Add(planned);
            }
            return (planned.Namespace, planned.Mnemonic, planned);
        }

        private void ConvertInvestment(QifFile file, QifTransaction t, DateOnly date, string brokerageName, QifMapping brokerage)
        {
            string? action = QifParse.CanonicalAction(t.Action);
            if (action is null)
            {
                Plan.Warnings.Add($"line {t.Line}: investment transaction with missing or unknown action '{t.Action}' skipped.");
                return;
            }
            if (action == "reminder") { Plan.Warnings.Add($"line {t.Line}: reminder ignored."); return; }

            string brokeragePath = UseMapping(brokerage);
            bool hasT = t.AmountText.Length > 0;
            // The action gives the direction and the numbers are used as written, so a negative dividend or
            // interest record (a reversal) keeps its sign. Only for trades and share movements, where the action
            // alone decides the direction and some exporters write a redundant sign, are T, Q and I read unsigned.
            Rational xtn = Amount(file, t.AmountText);
            Rational shares = Amount(file, t.QuantityText);
            Rational price = Amount(file, t.PriceText).Abs();
            Rational commission = Amount(file, t.CommissionText);
            bool selling = action is "sell" or "sellx" or "shrsout";
            bool trade = selling || action is "buy" or "buyx" or "shrsin" || action.StartsWith("reinv", StringComparison.Ordinal);
            if (trade)
            {
                if (xtn.IsNegative || shares.IsNegative)
                    Plan.Warnings.Add($"line {t.Line}: negative amount or quantity of '{t.Action}' read as positive; the action decides the direction.");
                xtn = xtn.Abs(); shares = shares.Abs();
            }
            Rational splitAmt;
            if (hasT) splitAmt = selling ? xtn + commission : xtn - commission;
            else
            {
                splitAmt = shares * price;
                xtn = selling ? splitAmt - commission : splitAmt + commission;
            }
            splitAmt = Round(splitAmt); xtn = Round(xtn); commission = Round(commission);

            string category = StripClass(t.Category);
            string security = t.Security;
            bool needsSecurity = action is "buy" or "buyx" or "sell" or "sellx" or "shrsin" or "shrsout" or "stksplit" || action.StartsWith("reinv", StringComparison.Ordinal);
            if (needsSecurity && security.Length == 0)
            {
                Plan.Warnings.Add($"line {t.Line}: '{t.Action}' without a security skipped.");
                return;
            }

            string SecurityAccount()
            {
                var (ns, mn, plannedCommodity) = SecurityCommodity(security);
                _qifSecurities.TryGetValue(security, out var sec);
                var type = sec is not null && sec.Type.Contains("Mutual", StringComparison.OrdinalIgnoreCase) ? AccountType.Mutual : AccountType.Stock;
                var commodity = _book.Commodities.Lookup(ns, mn);
                return Use(brokeragePath + _sep + security, type, commodity, plannedCommodity ?? (commodity is null ? new QifPlannedCommodity(ns, mn, security, _options.SecurityFraction) : null));
            }
            string Income(string kind, bool withSecurity = true) =>
                Use("Income" + _sep + kind + _sep + brokerageName + (withSecurity && security.Length > 0 ? _sep + security : ""), AccountType.Income);
            string TransferOrBrokerage(out bool transfer)
            {
                transfer = false;
                if (category.Length == 0) return brokeragePath;
                string path = FarPath(category, Rational.Zero, out transfer);
                if (path == brokeragePath) transfer = false;
                return path;
            }
            string DefaultIncome() => action switch
            {
                "div" or "divx" or "reinvdiv" => Income("Dividends"),
                "intinc" or "intincx" or "reinvint" => Income("Interest"),
                "cglong" or "cglongx" or "reinvlg" => Income("Cap. gain (long)"),
                "cgmid" or "cgmidx" or "reinvmd" => Income("Cap. gain (mid)"),
                "cgshort" or "cgshortx" or "reinvsg" or "reinvsh" => Income("Cap. gain (short)"),
                "rtrncap" or "rtrncapx" => Income("Cap Return"),
                _ => Use(_options.UnspecifiedAccount, AccountType.Income),
            };

            var planned = new QifPlannedTransaction
            {
                Date = date, Description = t.Payee.Length > 0 ? t.Payee : security.Length > 0 ? security : t.Memo,
                Notes = t.Memo.Length > 0 && (t.Payee.Length > 0 || security.Length > 0) ? t.Memo : null,
                IsInvestment = true, Line = t.Line, QifAccountPath = brokeragePath,
            };
            var state = QifParse.ClearedStatus(t.Cleared, _options.DefaultStatus);
            QifPlannedSplit Add(string path, Rational amount, Rational value, bool transfer = false, bool stockSplit = false)
            {
                var s = new QifPlannedSplit { AccountPath = path, Amount = amount, Value = value, Action = t.Action, Memo = t.Memo, IsTransfer = transfer, IsStockSplit = stockSplit };
                planned.Splits.Add(s);
                return s;
            }
            void Track(string path, Rational delta)
            {
                if (!_shares.TryGetValue(path, out var bal)) bal = _book.FindAccountByFullName(path)?.Balance ?? Rational.Zero;
                _shares[path] = bal + delta;
            }

            switch (action)
            {
                case "buy": case "buyx": case "shrsin":
                case "reinvdiv": case "reinvint": case "reinvlg": case "reinvmd": case "reinvsg": case "reinvsh":
                {
                    string nearPath = SecurityAccount();
                    planned.NearAccountPath = nearPath;
                    Add(nearPath, shares, splitAmt).ReconcileState = state;
                    Track(nearPath, shares);
                    bool transfer = false;
                    string far = action switch
                    {
                        "buy" => brokeragePath,
                        "buyx" => TransferOrBrokerage(out transfer),
                        "shrsin" => Use(_options.EquityAccount, AccountType.Equity),
                        _ => DefaultIncome(),
                    };
                    if (!xtn.IsZero) Add(far, xtn.Negate(), xtn.Negate(), transfer);
                    break;
                }
                case "sell": case "sellx": case "shrsout":
                {
                    string nearPath = SecurityAccount();
                    planned.NearAccountPath = nearPath;
                    Add(nearPath, shares.Negate(), splitAmt.Negate()).ReconcileState = state;
                    Track(nearPath, shares.Negate());
                    bool transfer = false;
                    string far = action switch
                    {
                        "sell" => brokeragePath,
                        "sellx" => TransferOrBrokerage(out transfer),
                        _ => Use(_options.EquityAccount, AccountType.Equity),
                    };
                    if (!xtn.IsZero) Add(far, xtn, xtn, transfer);
                    break;
                }
                case "stksplit":
                {
                    string nearPath = SecurityAccount();
                    planned.NearAccountPath = nearPath;
                    if (!_shares.TryGetValue(nearPath, out var balance)) balance = _book.FindAccountByFullName(nearPath)?.Balance ?? Rational.Zero;
                    var ratio = Amount(file, t.QuantityText).Abs() / new Rational(10);
                    var delta = (balance * ratio - balance).Reduce();
                    if (delta.IsZero) { Plan.Warnings.Add($"line {t.Line}: stock split of '{security}' changes nothing (no shares held); skipped."); return; }
                    Add(nearPath, delta, Rational.Zero, stockSplit: true).ReconcileState = state;
                    Track(nearPath, delta);
                    commission = Rational.Zero;
                    break;
                }
                case "xin": case "xout": case "miscinc": case "miscexp":
                case "div": case "intinc": case "cglong": case "cgmid": case "cgshort": case "rtrncap": case "margint":
                case "divx": case "intincx": case "cglongx": case "cgmidx": case "cgshortx": case "rtrncapx": case "margintx":
                case "miscincx": case "miscexpx":
                {
                    bool outflow = action is "xout" or "miscexp" or "miscexpx" or "margint" or "margintx";
                    bool xVariant = action.EndsWith('x') && action is not ("xin" or "xout");
                    bool farTransfer = false, nearTransfer = false;
                    // "...x" actions book the cash directly in the L account; when that is a transfer ([Account]) the
                    // near split is the transfer leg the other account's record of the same movement pairs with
                    string nearPath = xVariant && category.Length > 0 ? FarPath(category, Rational.Zero, out nearTransfer) : brokeragePath;
                    if (nearPath == brokeragePath) nearTransfer = false;
                    string far;
                    if (action is "xin" or "xout") far = category.Length > 0 ? FarPath(category, outflow ? xtn : xtn.Negate(), out farTransfer) : Use(_options.UnspecifiedAccount, AccountType.Expense);
                    else if (action is "miscinc" or "miscexp")
                        far = FarPath(category, outflow ? xtn : xtn.Negate(), out farTransfer);
                    else if (action is "miscincx" or "miscexpx")
                        far = FarPath(SecondCategory(t.Category), outflow ? xtn : xtn.Negate(), out farTransfer);
                    else if (action is "margint" or "margintx") far = Use("Expenses" + _sep + "Margin Interest" + _sep + brokerageName, AccountType.Expense);
                    else far = DefaultIncome();
                    planned.NearAccountPath = nearPath;
                    var signed = outflow ? xtn.Negate() : xtn;
                    Add(nearPath, signed, signed, nearTransfer).ReconcileState = state;
                    Add(far, signed.Negate(), signed.Negate(), farTransfer && far != brokeragePath);
                    commission = Rational.Zero;
                    break;
                }
            }
            if (!commission.IsZero)
                Add(Use("Expenses" + _sep + "Commissions" + _sep + brokerageName, AccountType.Expense), commission, commission);
            if (planned.Splits.Count == 0) return;
            Plan.Transactions.Add(planned);
        }

        // ---- transfer de-duplication inside the import

        public void MergeTransfers()
        {
            var matched = new HashSet<QifPlannedSplit>();
            var dropped = new HashSet<QifPlannedTransaction>();
            var txns = Plan.Transactions;
            foreach (var t1 in txns)
            {
                if (dropped.Contains(t1)) continue;
                foreach (var s1 in t1.Splits.ToList())
                {
                    if (dropped.Contains(t1)) break;
                    if (!s1.IsTransfer || matched.Contains(s1)) continue;
                    foreach (var t2 in txns)
                    {
                        // t2 must be a record of the account s1 transfers to, and must itself transfer the opposite
                        // amount to the account t1 was recorded in (the brokerage account for investment records,
                        // whose transfer leg may be any split, including the first one of an "...x" action)
                        if (ReferenceEquals(t1, t2) || dropped.Contains(t2) || t2.Date != t1.Date || t2.QifAccountPath != s1.AccountPath) continue;
                        var s2 = t2.Splits.FirstOrDefault(s => s.IsTransfer && !matched.Contains(s) && s.AccountPath == t1.QifAccountPath && s.Value == s1.Value.Negate());
                        if (s2 is null) continue;
                        if (!t2.IsInvestment) { RemoveHalf(t2, s2, t1, dropped); matched.Add(s1); }
                        else if (!t1.IsInvestment) { RemoveHalf(t1, s1, t2, dropped); matched.Add(s2); }
                        else if (IsPureTransfer(t2, s2)) { Merge(t1, t2); dropped.Add(t2); matched.Add(s1); }
                        else if (IsPureTransfer(t1, s1)) { Merge(t2, t1); dropped.Add(t1); matched.Add(s2); }
                        else continue;
                        Plan.TransferHalvesMerged++;
                        break;
                    }
                }
            }
            txns.RemoveAll(dropped.Contains);
        }

        /// <summary>True when the transaction is nothing but the transfer: its own account against the transfer split.</summary>
        private static bool IsPureTransfer(QifPlannedTransaction t, QifPlannedSplit transfer) =>
            t.Splits.Count == 2 && t.Splits.Any(s => !ReferenceEquals(s, transfer) && s.AccountPath == t.QifAccountPath);

        private static void RemoveHalf(QifPlannedTransaction victim, QifPlannedSplit half, QifPlannedTransaction survivor, HashSet<QifPlannedTransaction> dropped)
        {
            victim.Splits.Remove(half);
            var near = victim.Splits[0];
            near.Value = near.Value + half.Value;
            near.Amount = near.Amount + half.Amount;
            if (victim.Splits.Count == 1)
            {
                Merge(survivor, victim);
                dropped.Add(victim);
            }
        }

        private static void Merge(QifPlannedTransaction survivor, QifPlannedTransaction other)
        {
            if (survivor.Description.Length == 0) survivor.Description = other.Description;
            if (survivor.Num.Length == 0) survivor.Num = other.Num;
            if (string.IsNullOrEmpty(survivor.Notes)) survivor.Notes = other.Notes;
        }
    }
}
