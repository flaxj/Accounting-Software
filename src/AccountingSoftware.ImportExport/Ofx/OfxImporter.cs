using System.Globalization;
using System.Text;
using AccountingSoftware.Core;

namespace AccountingSoftware.ImportExport;

/// <summary>A statement of an OFX file together with the book account it is imported into.</summary>
public sealed class OfxStatementImport
{
    internal OfxStatementImport(OfxStatement statement) { Statement = statement; }

    /// <summary>The parsed statement.</summary>
    public OfxStatement Statement { get; }
    /// <summary>The book account; null until resolved (see <see cref="OfxImporter.AssignAccount"/>).</summary>
    public Account? Account { get; internal set; }
    /// <summary>True when the account was found automatically by its remembered online id.</summary>
    public bool AccountMatchedAutomatically { get; internal set; }
    /// <summary>Suggested name for a new account.</summary>
    public string DefaultAccountName { get; internal set; } = "";
    /// <summary>Suggested type for a new account; null when the statement type has no default (CMA).</summary>
    public AccountType? DefaultAccountType { get; internal set; }
    /// <summary>Suggested commodity for a new account (the statement currency).</summary>
    public Commodity? DefaultCommodity { get; internal set; }
    /// <summary>
    /// Statement ending balance in the book's sign convention (positive = debit) for the reconcile workflow; null
    /// when the file has none.
    /// </summary>
    public Rational? EndingBalance => Statement.LedgerBalance;
    /// <summary>Date of the ending balance.</summary>
    public DateOnly? EndingBalanceDate => Statement.LedgerBalanceDate is { } d ? DateOnly.FromDateTime(d.DateTime) : null;
}

/// <summary>The drafts produced from one or more OFX files.</summary>
public sealed class OfxImportBatch
{
    /// <summary>The statements with their account resolution.</summary>
    public List<OfxStatementImport> Statements { get; } = new();
    /// <summary>Drafts for the first review pass.</summary>
    public List<ImportDraft> Drafts { get; } = new();
    /// <summary>
    /// Drafts held back for a second review pass: the other leg of a transfer between two accounts of the same
    /// file (same amount and date, different account). Review them after the first pass has been applied so the
    /// matcher can pair them with the transaction just added.
    /// </summary>
    public List<ImportDraft> HeldBackDrafts { get; } = new();
    /// <summary>Transactions skipped because the amount, the account or the date could not be determined.</summary>
    public int SkippedTransactions { get; internal set; }
    /// <summary>Messages about skipped records and unsupported content.</summary>
    public List<string> Warnings { get; } = new();
}

/// <summary>
/// OFX/QFX import for bank and credit-card statements: resolves the book account of every statement by its
/// remembered online id and turns statement transactions into <see cref="ImportDraft"/>s (FITID as online id)
/// for the <see cref="ImportSession"/>.
/// </summary>
public sealed class OfxImporter
{
    /// <summary>Creates an importer for a book.</summary>
    public OfxImporter(Book book) => Book = book ?? throw new ArgumentNullException(nameof(book));

    /// <summary>The target book.</summary>
    public Book Book { get; }

    /// <summary>
    /// Lists the statements of the documents and resolves each one's account by online id
    /// (<see cref="AccountImportMap.FindByOnlineId"/>). Unresolved statements carry defaults for a new account.
    /// A remembered account whose commodity differs from the statement currency is not used (a warning is added
    /// and the statement stays unresolved).
    /// </summary>
    public OfxImportBatch Prepare(IEnumerable<OfxDocument> documents)
    {
        ArgumentNullException.ThrowIfNull(documents);
        var batch = new OfxImportBatch();
        foreach (var doc in documents)
        {
            if (doc.HasInvestmentStatements) batch.Warnings.Add("The file contains investment statements, which are not imported.");
            foreach (var st in doc.Statements)
            {
                var import = new OfxStatementImport(st);
                var (label, type) = st.AccountType switch
                {
                    "CHECKING" => ("checking", (AccountType?)AccountType.Bank),
                    "SAVINGS" => ("savings", AccountType.Bank),
                    "MONEYMRKT" => ("money market", AccountType.Bank),
                    "CREDITLINE" => ("line of credit", AccountType.Credit),
                    "CREDITCARD" => ("credit card", AccountType.Credit),
                    "CMA" => ("CMA", null),
                    _ => ("bank", AccountType.Bank),
                };
                import.DefaultAccountName = $"Unknown OFX {label} account \"{st.AccountNumber}\"";
                import.DefaultAccountType = type;
                import.DefaultCommodity = st.Currency is { Length: > 0 } cur ? Book.Commodities.Lookup(Commodity.CurrencyNamespace, cur) : null;
                var found = AccountImportMap.FindByOnlineId(Book, st.OnlineAccountId);
                // same rule as AssignAccount: never post a statement into an account of another commodity
                if (found is not null && import.DefaultCommodity is { } stc && found.Commodity is { } fc && !fc.Equiv(stc))
                {
                    batch.Warnings.Add($"Account '{found.FullName}' is remembered for statement '{st.AccountNumber}' but is in {fc.Mnemonic} while the statement is in {stc.Mnemonic}; choose another account.");
                    found = null;
                }
                import.Account = found;
                import.AccountMatchedAutomatically = found is not null;
                batch.Statements.Add(import);
            }
        }
        return batch;
    }

    /// <summary>Convenience: <see cref="Prepare(IEnumerable{OfxDocument})"/> for one document.</summary>
    public OfxImportBatch Prepare(OfxDocument document) => Prepare(new[] { document });

    /// <summary>
    /// Chooses the book account of a statement and remembers the statement's online id on it for the next import.
    /// </summary>
    /// <exception cref="AccountingException">The account's commodity differs from the statement currency.</exception>
    public void AssignAccount(OfxStatementImport statement, Account account)
    {
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(account);
        if (account.IsRoot || account.IsDeleted || !ReferenceEquals(account.Book, Book))
            throw new AccountingException(ErrorCode.InvalidArgument, "The account must be a live account of this book.");
        if (statement.DefaultCommodity is { } c && account.Commodity is { } ac && !ac.Equiv(c))
            throw new AccountingException(ErrorCode.InvalidArgument, $"Account '{account.FullName}' is in {ac.Mnemonic} but the statement is in {c.Mnemonic}.");
        statement.Account = account;
        statement.AccountMatchedAutomatically = false;
        if (statement.Statement.OnlineAccountId is { } id) AccountImportMap.SetOnlineId(account, id);
    }

    /// <summary>
    /// Creates a new account for a statement from its defaults (name, type, statement currency) and assigns it.
    /// </summary>
    /// <exception cref="AccountingException">The statement type has no default account type and none is given.</exception>
    public Account CreateAccount(OfxStatementImport statement, Account? parent = null, string? name = null, AccountType? type = null)
    {
        ArgumentNullException.ThrowIfNull(statement);
        var t = type ?? statement.DefaultAccountType
            ?? throw new AccountingException(ErrorCode.InvalidArgument, "Choose an account type for this statement.");
        var account = Book.CreateAccount(string.IsNullOrWhiteSpace(name) ? statement.DefaultAccountName : name!, t, statement.DefaultCommodity, parent);
        AssignAccount(statement, account);
        return account;
    }

    /// <summary>
    /// Builds the drafts of every statement whose account is resolved. Transactions without an amount are skipped;
    /// the second leg of a transfer between two accounts of the batch goes to
    /// <see cref="OfxImportBatch.HeldBackDrafts"/>.
    /// </summary>
    public void CreateDrafts(OfxImportBatch batch)
    {
        ArgumentNullException.ThrowIfNull(batch);
        batch.Drafts.Clear(); batch.HeldBackDrafts.Clear(); batch.SkippedTransactions = 0;
        var seen = new Dictionary<string, Account>(StringComparer.Ordinal);
        int line = 0;
        foreach (var st in batch.Statements)
        {
            if (st.Account is null)
            {
                if (st.Statement.Transactions.Count > 0)
                {
                    batch.SkippedTransactions += st.Statement.Transactions.Count;
                    batch.Warnings.Add($"No account chosen for statement '{st.Statement.AccountNumber}'; {st.Statement.Transactions.Count} transaction(s) skipped.");
                }
                continue;
            }
            foreach (var t in st.Statement.Transactions)
            {
                line++;
                if (t.Amount is null)
                {
                    batch.SkippedTransactions++;
                    batch.Warnings.Add($"Transaction '{t.FitId ?? t.Name ?? "?"}' has no amount and was skipped.");
                    continue;
                }
                var draft = MakeDraft(st, t);
                draft.SourceLine = line;
                string key = draft.FirstSplit!.Amount.Abs().Reduce() + " " + draft.PostedDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
                if (seen.TryGetValue(key, out var other) && !ReferenceEquals(other, st.Account)) batch.HeldBackDrafts.Add(draft);
                else { seen.TryAdd(key, st.Account); batch.Drafts.Add(draft); }
            }
        }
    }

    /// <summary>Parses, prepares and (for automatically resolved accounts) creates drafts in one call.</summary>
    public OfxImportBatch Read(string ofxText)
    {
        var batch = Prepare(OfxParser.Parse(ofxText));
        CreateDrafts(batch);
        return batch;
    }

    private ImportDraft MakeDraft(OfxStatementImport st, OfxTransaction t)
    {
        var account = st.Account!;
        var when = t.DatePosted ?? t.DateInitiated;
        var posted = when is { } w ? DateOnly.FromDateTime(w.DateTime) : Book.Clock.Today();
        var currency = st.DefaultCommodity ?? (account.Commodity is { IsCurrency: true } ac ? ac : Book.DefaultCurrency);

        var amount = t.Amount!.Value;
        if (t.CurrencyRate is { } rate && rate.IsPositive) amount *= rate;
        amount = amount.ConvertTo(currency.Fraction, RoundingMode.HalfUp);

        string num = t.CheckNumber ?? t.ReferenceNumber ?? "";
        if (string.Equals(num, "null", StringComparison.OrdinalIgnoreCase)) num = "";

        var notes = new StringBuilder("OFX ext. info: ");
        if (t.Type.Length > 0) notes.Append("|Trans type:").Append(DescribeType(t.Type));
        if (!string.IsNullOrEmpty(t.Name) && !string.IsNullOrEmpty(t.Memo)) notes.Append("|Memo:").Append(t.Memo);
        if (t.DateAvailable is { } avail) notes.Append("|Date funds available:").Append(avail.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        if (!string.IsNullOrEmpty(t.ServerTransactionId)) notes.Append("|Server trans ID (conf. number):").Append(t.ServerTransactionId);
        if (!string.IsNullOrEmpty(t.Sic)) notes.Append("|Standard Industrial Code:").Append(t.Sic);
        if (!string.IsNullOrEmpty(t.PayeeId)) notes.Append("|Payee ID:").Append(t.PayeeId);
        if (!string.IsNullOrEmpty(t.CorrectsFitId)) notes.Append("|This corrects transaction #").Append(t.CorrectsFitId).Append(" but the correction was not processed!");

        var draft = new ImportDraft
        {
            PostedDate = posted,
            Num = num,
            Description = !string.IsNullOrEmpty(t.Name) ? t.Name! : t.Memo ?? "",
            Notes = notes.ToString(),
            Currency = currency,
            Source = "ofx",
            OriginalEnteredAt = when,
            OriginalEnteredBy = "ofx:" + (st.Statement.BankId ?? st.Statement.AccountNumber ?? "bank"),
        };
        var split = draft.AddSplit(account, amount, amount, t.Memo ?? "");
        split.OnlineId = string.IsNullOrWhiteSpace(t.FitId) ? null : t.FitId!.Trim();
        return draft;
    }

    /// <summary>A readable description of an OFX transaction type (TRNTYPE).</summary>
    public static string DescribeType(string trnType) => (trnType ?? "").ToUpperInvariant() switch
    {
        "CREDIT" => "Generic credit",
        "DEBIT" => "Generic debit",
        "INT" => "Interest earned or paid",
        "DIV" => "Dividend",
        "FEE" => "Bank fee",
        "SRVCHG" => "Service charge",
        "DEP" => "Deposit",
        "ATM" => "ATM debit or credit",
        "POS" => "Point of sale debit or credit",
        "XFER" => "Transfer",
        "CHECK" => "Check",
        "PAYMENT" => "Electronic payment",
        "CASH" => "Cash withdrawal",
        "DIRECTDEP" => "Direct deposit",
        "DIRECTDEBIT" => "Merchant-initiated debit",
        "REPEATPMT" => "Repeating payment / standing order",
        "OTHER" => "Other",
        var other => other,
    };
}
