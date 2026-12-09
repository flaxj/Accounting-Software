using System.Reflection;
using AccountingSoftware.Core;

namespace AccountingSoftware.Reconciliation;

/// <summary>An account inside a chart-of-accounts template.</summary>
public sealed class TemplateAccount
{
    internal TemplateAccount(string name, AccountType type, bool placeholder, string description)
    { Name = name; Type = type; Placeholder = placeholder; Description = description; }

    /// <summary>Account name.</summary>
    public string Name { get; }
    /// <summary>Account type.</summary>
    public AccountType Type { get; }
    /// <summary>Placeholder accounts group other accounts and take no transactions.</summary>
    public bool Placeholder { get; }
    /// <summary>Description (may be empty).</summary>
    public string Description { get; }
    /// <summary>Child accounts.</summary>
    public IReadOnlyList<TemplateAccount> Children => ChildList;
    internal List<TemplateAccount> ChildList { get; } = new();

    /// <summary>This account and all accounts below it.</summary>
    public IEnumerable<TemplateAccount> SelfAndDescendants() => new[] { this }.Concat(ChildList.SelectMany(c => c.SelfAndDescendants()));
}

/// <summary>A chart-of-accounts template ("example account" set) the new-hierarchy assistant offers.</summary>
public sealed class AccountTemplate
{
    internal AccountTemplate(string id, string title) { Id = id; Title = title; }

    /// <summary>Stable id, e.g. "common", "business".</summary>
    public string Id { get; }
    /// <summary>Title shown in the category list.</summary>
    public string Title { get; }
    /// <summary>One-line description.</summary>
    public string ShortDescription { get; internal set; } = "";
    /// <summary>Longer description.</summary>
    public string LongDescription { get; internal set; } = "";
    /// <summary>Ticked by default.</summary>
    public bool StartSelected { get; internal set; }
    /// <summary>Skipped by "Select All".</summary>
    public bool ExcludeFromSelectAll { get; internal set; }
    /// <summary>Top-level accounts.</summary>
    public IReadOnlyList<TemplateAccount> Roots => RootList;
    internal List<TemplateAccount> RootList { get; } = new();

    /// <summary>Number of accounts in the template.</summary>
    public int AccountCount => RootList.Sum(r => r.SelfAndDescendants().Count());
}

/// <summary>What happens to a planned account when the hierarchy is applied.</summary>
public enum AccountDisposition
{
    /// <summary>The account does not exist yet and will be created.</summary>
    CreateNew,
    /// <summary>An account with this full path already exists and is used as it is.</summary>
    UseExisting,
}

/// <summary>One account of a merged hierarchy plan.</summary>
public sealed class HierarchyNode
{
    private bool _placeholder;
    private Rational _openingBalance = Rational.Zero;

    internal HierarchyNode(HierarchyPlan plan, HierarchyNode? parent, string name, AccountType type, bool placeholder, string description)
    { Plan = plan; Parent = parent; Name = name; Type = type; _placeholder = placeholder; Description = description; }

    internal HierarchyPlan Plan { get; }
    /// <summary>Parent node; null for a top-level account.</summary>
    public HierarchyNode? Parent { get; }
    /// <summary>Account name.</summary>
    public string Name { get; }
    /// <summary>Account type (of the existing account when it exists).</summary>
    public AccountType Type { get; internal set; }
    /// <summary>Description.</summary>
    public string Description { get; }
    /// <summary>Children.</summary>
    public IReadOnlyList<HierarchyNode> Children => ChildList;
    internal List<HierarchyNode> ChildList { get; } = new();
    /// <summary>Create or use existing.</summary>
    public AccountDisposition Disposition { get; internal set; }
    /// <summary>The existing account for <see cref="AccountDisposition.UseExisting"/>.</summary>
    public Account? ExistingAccount { get; internal set; }
    /// <summary>Full path using the plan's separator.</summary>
    public string FullPath => Parent is null ? Name : Parent.FullPath + Plan.Separator + Name;

    /// <summary>
    /// True when an opening balance may be entered: a new, non-placeholder account that is not Equity or Trading
    /// and is denominated in a currency.
    /// </summary>
    public bool CanHaveOpeningBalance => Disposition == AccountDisposition.CreateNew && !_placeholder
        && Type is not (AccountType.Equity or AccountType.Trading) && Plan.Currency.IsCurrency;

    /// <summary>Placeholder flag of the account to create. Turning it on zeroes the opening balance.</summary>
    public bool Placeholder
    {
        get => _placeholder;
        set
        {
            if (Disposition == AccountDisposition.UseExisting) throw new AccountingException(ErrorCode.InvalidState, $"'{FullPath}' already exists; its placeholder flag is not changed by the assistant.");
            _placeholder = value;
            if (value) _openingBalance = Rational.Zero;
        }
    }

    /// <summary>
    /// Opening balance as the user types it (display sign: positive for a normal balance of the account type),
    /// rounded half-up to the currency fraction. Zero = none.
    /// </summary>
    /// <exception cref="AccountingException">The account cannot have an opening balance (<see cref="CanHaveOpeningBalance"/>).</exception>
    public Rational OpeningBalance
    {
        get => _openingBalance;
        set
        {
            if (!value.IsZero && !CanHaveOpeningBalance)
                throw new AccountingException(ErrorCode.InvalidState, $"'{FullPath}' cannot have an opening balance.");
            _openingBalance = value.ConvertTo(Plan.Currency.Fraction, RoundingMode.HalfUp);
        }
    }

    /// <summary>Sets the opening balance from text through the expression parser; invalid text gives zero.</summary>
    public void SetOpeningBalance(string? text, ExpressionParser? parser = null) =>
        OpeningBalance = (parser ?? new ExpressionParser()).EvaluateAmount(text, Plan.Currency.Fraction);

    /// <summary>What the opening-balance column shows: "existing account", "zero" or the amount.</summary>
    public string OpeningBalanceDisplay => Disposition == AccountDisposition.UseExisting ? "existing account"
        : !CanHaveOpeningBalance ? "zero"
        : _openingBalance.ToDecimalString(ReconciliationService.DecimalPlaces(Plan.Currency.Fraction));

    /// <summary>This node and everything below it, depth first.</summary>
    public IEnumerable<HierarchyNode> SelfAndDescendants() => new[] { this }.Concat(ChildList.SelectMany(c => c.SelfAndDescendants()));
}

/// <summary>The merged tree of the selected templates, matched against a book, ready for review and <see cref="AccountTemplateService.Apply"/>.</summary>
public sealed class HierarchyPlan
{
    internal HierarchyPlan(Book book, Commodity currency) { Book = book; Currency = currency; Separator = book.AccountSeparator; }

    /// <summary>The target book.</summary>
    public Book Book { get; }
    /// <summary>Commodity given to every new account.</summary>
    public Commodity Currency { get; }
    /// <summary>Path separator (the book's account separator).</summary>
    public string Separator { get; }
    /// <summary>Top-level nodes.</summary>
    public IReadOnlyList<HierarchyNode> Roots => RootList;
    internal List<HierarchyNode> RootList { get; } = new();

    /// <summary>All nodes, depth first.</summary>
    public IEnumerable<HierarchyNode> AllNodes => RootList.SelectMany(r => r.SelfAndDescendants());

    /// <summary>Finds a node by full path; null when absent.</summary>
    public HierarchyNode? Find(string fullPath) => AllNodes.FirstOrDefault(n => n.FullPath == fullPath);

    /// <summary>Gets a node by full path.</summary>
    /// <exception cref="AccountingException">No such node.</exception>
    public HierarchyNode Get(string fullPath) => Find(fullPath) ?? throw new AccountingException(ErrorCode.NotFound, $"The plan has no account '{fullPath}'.");
}

/// <summary>Result of applying a hierarchy plan.</summary>
/// <param name="CreatedAccounts">Accounts created, parents before children.</param>
/// <param name="ExistingAccounts">Accounts that already existed and were reused.</param>
/// <param name="OpeningTransactions">The "Opening Balance" transactions posted.</param>
public sealed record HierarchyResult(IReadOnlyList<Account> CreatedAccounts, IReadOnlyList<Account> ExistingAccounts, IReadOnlyList<Transaction> OpeningTransactions);

/// <summary>
/// The new-account-hierarchy assistant: lists the embedded chart-of-accounts templates, merges a selection into
/// one tree matched against a book, and creates the accounts with their opening balances.
/// </summary>
public static class AccountTemplateService
{
    private static readonly Dictionary<string, IReadOnlyList<AccountTemplate>> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Locales for which templates are embedded.</summary>
    public static IReadOnlyList<string> AvailableLocales { get; } = new[] { "en" };

    /// <summary>
    /// The templates of a locale. Unknown locales (and regional variants such as "en-GB") fall back to "en".
    /// </summary>
    public static IReadOnlyList<AccountTemplate> List(string locale = "en")
    {
        string key = AvailableLocales.FirstOrDefault(l => string.Equals(l, locale, StringComparison.OrdinalIgnoreCase))
            ?? AvailableLocales.FirstOrDefault(l => (locale ?? "").StartsWith(l + "-", StringComparison.OrdinalIgnoreCase) || (locale ?? "").StartsWith(l + "_", StringComparison.OrdinalIgnoreCase))
            ?? "en";
        lock (Cache)
        {
            if (Cache.TryGetValue(key, out var cached)) return cached;
            var assembly = typeof(AccountTemplateService).Assembly;
            string resource = assembly.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith($"{key}.templates.txt", StringComparison.OrdinalIgnoreCase))
                ?? throw new AccountingException(ErrorCode.NotFound, $"No embedded account templates for locale '{key}'.");
            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream);
            var parsed = Parse(reader.ReadToEnd());
            Cache[key] = parsed;
            return parsed;
        }
    }

    /// <summary>Finds a template by id (case-insensitive); null when unknown.</summary>
    public static AccountTemplate? Find(string id, string locale = "en") =>
        List(locale).FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>The templates ticked by default.</summary>
    public static IReadOnlyList<AccountTemplate> DefaultSelection(string locale = "en") => List(locale).Where(t => t.StartSelected).ToList();

    /// <summary>What "Select All" ticks: every template not flagged exclude-from-select-all.</summary>
    public static IReadOnlyList<AccountTemplate> SelectAll(string locale = "en") => List(locale).Where(t => !t.ExcludeFromSelectAll).ToList();

    /// <summary>
    /// Parses template text (the format of the embedded files: <c>@template id | title | flags</c>, <c>@short</c>,
    /// <c>@long</c>, then one account per line indented two spaces per level, <c>Name [Type] (P) -- description</c>).
    /// Hosts can use this to offer their own templates.
    /// </summary>
    /// <exception cref="AccountingException"><see cref="ErrorCode.DataCorrupt"/> on malformed text.</exception>
    public static IReadOnlyList<AccountTemplate> Parse(string text)
    {
        var templates = new List<AccountTemplate>();
        AccountTemplate? current = null;
        var stack = new List<TemplateAccount>();
        int lineNo = 0;
        foreach (var rawLine in (text ?? "").Split('\n'))
        {
            lineNo++;
            string line = rawLine.TrimEnd('\r', ' ', '\t');
            if (line.Length == 0 || line.TrimStart().StartsWith('#')) continue;
            if (line.StartsWith("@template", StringComparison.Ordinal))
            {
                var parts = line["@template".Length..].Split('|');
                if (parts.Length < 2 || parts[0].Trim().Length == 0 || parts[1].Trim().Length == 0) throw Bad(lineNo, "expected '@template id | title | flags'");
                current = new AccountTemplate(parts[0].Trim(), parts[1].Trim());
                if (templates.Any(t => t.Id == current.Id)) throw Bad(lineNo, $"duplicate template id '{current.Id}'");
                foreach (var flag in (parts.Length > 2 ? parts[2] : "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (flag == "start-selected") current.StartSelected = true;
                    else if (flag == "exclude-from-select-all") current.ExcludeFromSelectAll = true;
                    else throw Bad(lineNo, $"unknown flag '{flag}'");
                }
                templates.Add(current);
                stack.Clear();
                continue;
            }
            if (current is null) throw Bad(lineNo, "account line before the first @template");
            if (line.StartsWith("@short", StringComparison.Ordinal)) { current.ShortDescription = line["@short".Length..].Trim(); continue; }
            if (line.StartsWith("@long", StringComparison.Ordinal)) { current.LongDescription = line["@long".Length..].Trim(); continue; }
            if (line.StartsWith('@')) throw Bad(lineNo, "unknown directive");

            int indent = 0;
            while (indent < line.Length && line[indent] == ' ') indent++;
            if (indent % 2 != 0) throw Bad(lineNo, "indentation must be a multiple of two spaces");
            int level = indent / 2;
            if (level > stack.Count) throw Bad(lineNo, "indentation skips a level");
            string body = line[indent..];
            string description = "";
            int dash = body.IndexOf(" -- ", StringComparison.Ordinal);
            if (dash >= 0) { description = body[(dash + 4)..].Trim(); body = body[..dash].TrimEnd(); }
            bool placeholder = false;
            if (body.EndsWith(" (P)", StringComparison.Ordinal)) { placeholder = true; body = body[..^4].TrimEnd(); }
            AccountType? type = null;
            if (body.EndsWith(']'))
            {
                int open = body.LastIndexOf(" [", StringComparison.Ordinal);
                if (open < 0) throw Bad(lineNo, "malformed [Type]");
                string typeName = body[(open + 2)..^1];
                if (!Enum.TryParse<AccountType>(typeName, ignoreCase: true, out var parsedType) || !AccountTypeRules.IsValidForCreation(parsedType))
                    throw Bad(lineNo, $"unknown account type '{typeName}'");
                type = parsedType;
                body = body[..open].TrimEnd();
            }
            if (body.Length == 0) throw Bad(lineNo, "account name missing");
            var parent = level == 0 ? null : stack[level - 1];
            if (type is null && parent is null) throw Bad(lineNo, "a top-level account needs a [Type]");
            var account = new TemplateAccount(body, type ?? parent!.Type, placeholder, description);
            if (parent is not null && !AccountTypeRules.CanBeChildOf(account.Type, parent.Type)) throw Bad(lineNo, $"a {account.Type} account cannot be placed under a {parent.Type} account");
            var siblings = parent is null ? current.RootList : parent.ChildList;
            if (siblings.Any(s => s.Name == account.Name)) throw Bad(lineNo, $"duplicate account '{account.Name}'");
            siblings.Add(account);
            stack.RemoveRange(level, stack.Count - level);
            stack.Add(account);
        }
        return templates;

        static AccountingException Bad(int lineNo, string message) =>
            new(ErrorCode.DataCorrupt, $"Account template line {lineNo}: {message}.");
    }

    /// <summary>
    /// Merges templates into one tree by full account path (the first definition of a path wins, including its
    /// type and placeholder flag) and matches it against the book: paths that already exist are "use existing".
    /// </summary>
    /// <param name="book">Target book.</param>
    /// <param name="selected">Templates in the order they were chosen.</param>
    /// <param name="currency">Commodity for the new accounts; null = the book's default currency.</param>
    public static HierarchyPlan Merge(Book book, IEnumerable<AccountTemplate> selected, Commodity? currency = null)
    {
        ArgumentNullException.ThrowIfNull(book);
        ArgumentNullException.ThrowIfNull(selected);
        var plan = new HierarchyPlan(book, currency ?? book.DefaultCurrency);
        foreach (var template in selected)
            foreach (var root in template.Roots)
                MergeInto(plan, null, plan.RootList, root, book.Root);
        return plan;
    }

    private static void MergeInto(HierarchyPlan plan, HierarchyNode? parent, List<HierarchyNode> siblings, TemplateAccount source, Account? existingParent)
    {
        var node = siblings.FirstOrDefault(n => n.Name == source.Name);
        if (node is null)
        {
            node = new HierarchyNode(plan, parent, source.Name, source.Type, source.Placeholder, source.Description);
            var existing = existingParent?.FindChild(source.Name);
            if (existing is not null)
            {
                node.Disposition = AccountDisposition.UseExisting;
                node.ExistingAccount = existing;
                node.Type = existing.Type;
            }
            siblings.Add(node);
        }
        foreach (var child in source.Children) MergeInto(plan, node, node.ChildList, child, node.ExistingAccount);
    }

    /// <summary>
    /// Creates the planned accounts and posts the opening balances: for every new account with a non-zero balance
    /// one transaction "Opening Balance" between the account and the equity opening-balances account of the
    /// plan's currency (found or created). Balances are negated for reverse-balance accounts first.
    /// </summary>
    /// <param name="plan">The reviewed plan.</param>
    /// <param name="openingDate">Date of the opening transactions; null = today.</param>
    /// <exception cref="AccountingException">A planned account does not fit under an existing parent (kernel type rules).</exception>
    public static HierarchyResult Apply(HierarchyPlan plan, DateOnly? openingDate = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var book = plan.Book;
        book.EnsureWritable();
        var created = new List<Account>();
        var reused = new List<Account>();
        var balances = new List<(Account Account, Rational Balance)>();
        // validate the whole tree first so nothing is created when a later account cannot be
        foreach (var node in plan.AllNodes)
        {
            var parentType = node.Parent?.Type ?? AccountType.Root;
            if (node.Disposition == AccountDisposition.CreateNew && !AccountTypeRules.CanBeChildOf(node.Type, parentType))
                throw new AccountingException(ErrorCode.IncompatibleAccountType, $"'{node.FullPath}' ({node.Type}) cannot be placed under a {parentType} account.");
        }
        // an opening date the kernel will refuse is reported before any account is created
        var date = openingDate ?? book.Clock.Today();
        if (book.AutoReadOnlyThreshold() is { } threshold && date < threshold
            && plan.AllNodes.Any(n => n.Disposition == AccountDisposition.CreateNew && !n.OpeningBalance.IsZero && n.CanHaveOpeningBalance))
            throw new AccountingException(ErrorCode.ReadOnly,
                $"The opening date {date:yyyy-MM-dd} is before the read-only threshold {threshold:yyyy-MM-dd}; no accounts were created.");
        void Walk(HierarchyNode node, Account parent)
        {
            Account account;
            // the book may have changed since the plan was built: re-check by name
            var existing = node.ExistingAccount is { IsDeleted: false } e ? e : parent.FindChild(node.Name);
            if (existing is not null) { account = existing; reused.Add(account); }
            else
            {
                account = book.CreateAccount(node.Name, node.Type, plan.Currency, parent, description: node.Description);
                if (node.Placeholder) account.Placeholder = true;
                created.Add(account);
                if (!node.OpeningBalance.IsZero && node.CanHaveOpeningBalance) balances.Add((account, node.OpeningBalance));
            }
            foreach (var child in node.Children) Walk(child, account);
        }
        foreach (var root in plan.Roots) Walk(root, book.Root);

        var transactions = new List<Transaction>();
        try
        {
            foreach (var (account, balance) in balances)
                transactions.Add(OpeningBalances.Post(account, balance, openingDate));
        }
        catch (AccountingException)
        {
            // a refused opening transaction (closed period, veto) leaves nothing behind: undo what was done so far
            try
            {
                foreach (var t in transactions) if (!t.IsDeleted) t.Delete(overrideReadOnly: true);
                for (int i = created.Count - 1; i >= 0; i--)
                    if (!created[i].IsDeleted) book.DeleteAccount(created[i], new AccountDeletion { DeleteWholeTransactions = true, OverrideReadOnly = true });
            }
            catch (AccountingException) { /* the original error is the one to report */ }
            throw;
        }
        book.Journal.RecordEvent("reconciliation.hierarchy.applied", $"Account hierarchy applied: {created.Count} account(s) created, {transactions.Count} opening balance(s).");
        return new HierarchyResult(created, reused, transactions);
    }
}

/// <summary>Opening balances: the equity "Opening Balances" account per currency and the opening transaction.</summary>
public static class OpeningBalances
{
    /// <summary>Name of the equity account.</summary>
    public const string AccountName = "Opening Balances";
    /// <summary>Description of opening transactions.</summary>
    public const string TransactionDescription = "Opening Balance";

    /// <summary>
    /// The equity opening-balances account for a currency: the account flagged as such, else
    /// "Equity:Opening Balances" in that currency (then flagged), else a new one (named
    /// "Opening Balances - CUR" when the plain name is taken by another currency).
    /// </summary>
    public static Account GetOrCreateAccount(Book book, Commodity currency)
    {
        ArgumentNullException.ThrowIfNull(book);
        ArgumentNullException.ThrowIfNull(currency);
        if (book.FindOpeningBalanceAccount(currency) is { } flagged) return flagged;
        var byName = book.Accounts.FirstOrDefault(a => a.Type == AccountType.Equity && !a.Placeholder
            && (a.Name == AccountName || a.Name == $"{AccountName} - {currency.Mnemonic}") && a.Commodity is { } c && c.Equiv(currency));
        if (byName is not null) { byName.IsOpeningBalance = true; return byName; }
        var equity = book.Root.Children.FirstOrDefault(a => a.Type == AccountType.Equity && a.Name == "Equity")
                     ?? book.Root.Children.FirstOrDefault(a => a.Type == AccountType.Equity)
                     ?? book.CreateAccount("Equity", AccountType.Equity, book.DefaultCurrency);
        string name = equity.FindChild(AccountName) is null ? AccountName : $"{AccountName} - {currency.Mnemonic}";
        var account = book.CreateAccount(name, AccountType.Equity, currency, equity);
        account.IsOpeningBalance = true;
        return account;
    }

    /// <summary>
    /// Posts the opening balance of an account.
    /// </summary>
    /// <param name="account">A currency-denominated account that is not Equity, Trading or a placeholder.</param>
    /// <param name="balance">The balance as the user states it (display sign); it is negated for reverse-balance accounts.</param>
    /// <param name="date">Posting date; null = today.</param>
    /// <param name="balanceIsDisplaySign">False when <paramref name="balance"/> is already raw (positive = debit).</param>
    /// <exception cref="AccountingException">The account cannot have an opening balance, or the balance is zero.</exception>
    public static Transaction Post(Account account, Rational balance, DateOnly? date = null, bool balanceIsDisplaySign = true)
    {
        ArgumentNullException.ThrowIfNull(account);
        var book = account.Book;
        if (account.Commodity is not { IsCurrency: true } currency)
            throw new AccountingException(ErrorCode.InvalidArgument, "Opening balances are only created for currency-denominated accounts.");
        if (account.Type is AccountType.Equity or AccountType.Trading || account.Placeholder)
            throw new AccountingException(ErrorCode.InvalidArgument, $"'{account.FullName}' cannot have an opening balance.");
        var raw = (balanceIsDisplaySign ? account.ToDisplaySign(balance) : balance).ConvertTo(currency.Fraction, RoundingMode.HalfUp);
        if (raw.IsZero) throw new AccountingException(ErrorCode.InvalidArgument, "The opening balance is zero.");
        var equity = GetOrCreateAccount(book, currency);
        return book.Post(date ?? book.Clock.Today(), TransactionDescription, currency, (account, raw), (equity, raw.Negate()));
    }
}

/// <summary>Renumbers the direct children of an account with evenly spaced codes.</summary>
public static class AccountRenumberer
{
    /// <summary>Minimum number of digits needed for <paramref name="childCount"/> children at the given interval.</summary>
    public static int MinimumDigits(int childCount, int interval)
    {
        if (interval <= 0) interval = 10;
        long max = Math.Max(1L, (long)childCount * interval);
        return max.ToString(System.Globalization.CultureInfo.InvariantCulture).Length;
    }

    /// <summary>
    /// Gives the direct children, in the tree's sorted order, the codes <c>prefix-NNN</c> (or <c>NNN</c> without a
    /// prefix) where the number is interval x position (from 1), zero-padded to <paramref name="digits"/>.
    /// </summary>
    /// <param name="parent">Account whose children are renumbered.</param>
    /// <param name="prefix">Code prefix; null = the parent's code.</param>
    /// <param name="interval">Spacing (values &lt;= 0 mean 10).</param>
    /// <param name="digits">Digits of the number; raised to the minimum needed.</param>
    /// <returns>The children in the order they were numbered.</returns>
    public static IReadOnlyList<Account> Renumber(Account parent, string? prefix = null, int interval = 10, int digits = 0)
    {
        ArgumentNullException.ThrowIfNull(parent);
        if (interval <= 0) interval = 10;
        prefix ??= parent.Code;
        var children = parent.SortedChildren();
        digits = Math.Max(digits, MinimumDigits(children.Count, interval));
        for (int i = 0; i < children.Count; i++)
        {
            string number = ((long)interval * (i + 1)).ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(digits, '0');
            children[i].Code = string.IsNullOrEmpty(prefix) ? number : $"{prefix}-{number}";
        }
        return children;
    }
}

/// <summary>Options of the new-book setup routine.</summary>
public sealed record NewBookOptions
{
    /// <summary>ISO code of the book's default currency (default "USD").</summary>
    public string Currency { get; init; } = "USD";
    /// <summary>Template locale (default "en").</summary>
    public string Locale { get; init; } = "en";
    /// <summary>Ids of the templates to merge, in order; null = the templates that start selected.</summary>
    public IReadOnlyList<string>? TemplateIds { get; init; }
    /// <summary>Opening balances by full account path, as the user states them (display sign).</summary>
    public IReadOnlyDictionary<string, Rational>? OpeningBalances { get; init; }
    /// <summary>Per-path placeholder overrides.</summary>
    public IReadOnlyDictionary<string, bool>? Placeholders { get; init; }
    /// <summary>Date of the opening transactions; null = today.</summary>
    public DateOnly? OpeningDate { get; init; }
    /// <summary>Book option: balance multi-commodity transactions through trading accounts.</summary>
    public bool UseTradingAccounts { get; init; }
    /// <summary>Book option: use the split action for the Num column.</summary>
    public bool UseSplitActionForNum { get; init; }
    /// <summary>Book option: transactions older than this many days are read-only (0 = off).</summary>
    public int AutoReadOnlyDays { get; init; }
    /// <summary>Fiscal-year end; null = not set.</summary>
    public FiscalYearEnd? FiscalYearEnd { get; init; }
    /// <summary>User the setup is attributed to; null = the book's current user.</summary>
    public string? User { get; init; }
}

/// <summary>Result of the new-book setup.</summary>
/// <param name="Book">The book.</param>
/// <param name="Hierarchy">Accounts created and opening transactions posted.</param>
public sealed record NewBookResult(Book Book, HierarchyResult Hierarchy);

/// <summary>The new-book setup routine: book options, currency, account hierarchy from templates, opening balances.</summary>
public static class NewBookSetup
{
    /// <summary>Creates a new book and sets it up.</summary>
    /// <param name="options">Setup options.</param>
    /// <param name="clock">Clock for the book; null = system clock.</param>
    public static NewBookResult Create(NewBookOptions options, IClock? clock = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ReconciliationModule.Register();
        var book = new Book(clock, options.Currency);
        return new NewBookResult(book, Apply(book, options));
    }

    /// <summary>Applies the setup to an existing book (also usable later to add more template accounts).</summary>
    public static HierarchyResult Apply(Book book, NewBookOptions options)
    {
        ArgumentNullException.ThrowIfNull(book);
        ArgumentNullException.ThrowIfNull(options);
        ReconciliationModule.Register();
        using var scope = options.User is { Length: > 0 } user ? book.ActAs(user) : null;
        var currency = book.Commodities.Currency(options.Currency);
        if (!book.DefaultCurrency.Equiv(currency) && !book.Accounts.Any()) book.DefaultCurrency = currency;
        if (book.UseTradingAccounts != options.UseTradingAccounts) book.UseTradingAccounts = options.UseTradingAccounts;
        if (book.UseSplitActionForNum != options.UseSplitActionForNum) book.UseSplitActionForNum = options.UseSplitActionForNum;
        if (book.AutoReadOnlyDays != options.AutoReadOnlyDays) book.AutoReadOnlyDays = options.AutoReadOnlyDays;
        if (options.FiscalYearEnd is not null) AccountingPeriods.SetFiscalYearEnd(book, options.FiscalYearEnd);

        var all = AccountTemplateService.List(options.Locale);
        var selected = options.TemplateIds is null
            ? all.Where(t => t.StartSelected).ToList()
            : options.TemplateIds.Select(id => all.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase))
                ?? throw new AccountingException(ErrorCode.NotFound, $"Unknown account template '{id}'.")).ToList();
        var plan = AccountTemplateService.Merge(book, selected, currency);
        if (options.Placeholders is not null)
            foreach (var kv in options.Placeholders) plan.Get(kv.Key).Placeholder = kv.Value;
        if (options.OpeningBalances is not null)
            foreach (var kv in options.OpeningBalances) plan.Get(kv.Key).OpeningBalance = kv.Value;
        return AccountTemplateService.Apply(plan, options.OpeningDate);
    }
}
