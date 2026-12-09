using AccountingSoftware.Core;

namespace AccountingSoftware.ImportExport;

/// <summary>Outcome of importing one price line.</summary>
public enum PriceImportResult
{
    /// <summary>The line was invalid or the price was rejected.</summary>
    Failed,
    /// <summary>A new price was added.</summary>
    Added,
    /// <summary>A price already existed on that day and was kept.</summary>
    Duplicated,
    /// <summary>A price already existed on that day and was replaced.</summary>
    Replaced,
}

/// <summary>Counts and messages of a CSV price import.</summary>
public sealed class PriceImportSummary
{
    /// <summary>Prices added.</summary>
    public int Added { get; internal set; }
    /// <summary>Lines whose price already existed and was kept.</summary>
    public int Duplicated { get; internal set; }
    /// <summary>Prices replaced.</summary>
    public int Replaced { get; internal set; }
    /// <summary>Lines that failed.</summary>
    public int Failed { get; internal set; }
    /// <summary>One message per failed line ("line N: reason").</summary>
    public List<string> Errors { get; } = new();
}

/// <summary>CSV price import: Date, Amount, From Symbol, From Namespace and Currency To columns (commodity and currency may be fixed in the settings).</summary>
public sealed class CsvPriceImporter
{
    private string _text = "";

    /// <summary>Creates an importer for a book.</summary>
    public CsvPriceImporter(Book book, CsvPriceImportSettings? settings = null)
    {
        Book = book ?? throw new ArgumentNullException(nameof(book));
        Settings = settings ?? new CsvPriceImportSettings();
    }

    /// <summary>The target book.</summary>
    public Book Book { get; }
    /// <summary>The settings.</summary>
    public CsvPriceImportSettings Settings { get; set; }

    /// <summary>Loads file content given as text.</summary>
    public void Load(string text) => _text = text ?? "";

    /// <summary>Loads a file using the settings' encoding.</summary>
    public void LoadFile(string path) => Load(ImportText.Decode(File.ReadAllBytes(path), Settings.Encoding));

    /// <summary>Checks the column assignment; an empty list means the import can run.</summary>
    public IReadOnlyList<string> Verify()
    {
        var e = new List<string>();
        var t = Settings.ColumnTypes;
        if (!t.Contains(PricePropType.Date)) e.Add("Please select a date column.");
        if (!t.Contains(PricePropType.Amount)) e.Add("Please select an amount column.");
        if (!t.Contains(PricePropType.ToCurrency) && ImportText.FindCommodity(Book, Settings.ToCurrency) is not { IsCurrency: true })
            e.Add("Please select a 'Currency To' column or set a currency.");
        if (!t.Contains(PricePropType.FromSymbol) && ImportText.FindCommodity(Book, Settings.FromCommodity) is null)
            e.Add("Please select a 'From Symbol' column or set a commodity.");
        return e;
    }

    /// <summary>
    /// Imports the prices. An existing price for the same pair on the same day is replaced when
    /// <paramref name="overwrite"/> is set, otherwise kept. New prices have source user-price and type "last"; the
    /// value is rounded half-up to the currency fraction times 10000.
    /// </summary>
    /// <exception cref="AccountingException"><see cref="ErrorCode.InvalidState"/> when <see cref="Verify"/> reports problems.</exception>
    public PriceImportSummary Import(bool overwrite = false)
    {
        var problems = Verify();
        if (problems.Count > 0) throw new AccountingException(ErrorCode.InvalidState, string.Join(" ", problems));
        var summary = new PriceImportSummary();
        var rows = CsvTokenizer.Tokenize(_text, Settings);
        var today = Book.Clock.Today();
        var types = Settings.ColumnTypes;
        for (int i = 0; i < rows.Count; i++)
        {
            if (Settings.IsSkipped(i, rows.Count)) continue;
            var row = rows[i];
            string Text(PricePropType t) { int c = types.IndexOf(t); return c >= 0 && c < row.Count ? row[c].Trim() : ""; }
            string? error = null;
            var result = ImportLine(Text(PricePropType.Date), Text(PricePropType.Amount), Text(PricePropType.FromSymbol),
                Text(PricePropType.FromNamespace), Text(PricePropType.ToCurrency), today, overwrite, ref error);
            switch (result)
            {
                case PriceImportResult.Added: summary.Added++; break;
                case PriceImportResult.Duplicated: summary.Duplicated++; break;
                case PriceImportResult.Replaced: summary.Replaced++; break;
                default: summary.Failed++; summary.Errors.Add($"line {i + 1}: {error}"); break;
            }
        }
        return summary;
    }

    private PriceImportResult ImportLine(string dateText, string amountText, string symbol, string ns, string toText, DateOnly today, bool overwrite, ref string? error)
    {
        if (!ImportText.TryParseDate(dateText, Settings.DateFormat, today, out var date)) { error = $"'{dateText}' is not a valid date."; return PriceImportResult.Failed; }
        if (!ImportText.TryParseAmount(amountText, Settings.NumberFormat, out var amount)) { error = $"'{amountText}' is not a valid amount."; return PriceImportResult.Failed; }

        Commodity? to = Settings.ColumnTypes.Contains(PricePropType.ToCurrency) && toText.Length > 0
            ? ImportText.FindCommodity(Book, toText) : ImportText.FindCommodity(Book, Settings.ToCurrency);
        if (to is null) { error = "the 'Currency To' is missing or unknown."; return PriceImportResult.Failed; }
        if (!to.IsCurrency) { error = $"'{to.UniqueName}' is not a currency."; return PriceImportResult.Failed; }

        Commodity? from;
        if (Settings.ColumnTypes.Contains(PricePropType.FromSymbol) && symbol.Length > 0)
        {
            if (ns.Length > 0)
            {
                if (!Book.Commodities.Namespaces.Contains(ns)) { error = $"namespace '{ns}' does not exist."; return PriceImportResult.Failed; }
                from = Book.Commodities.Lookup(ns, symbol);
            }
            else from = ImportText.FindCommodity(Book, symbol);
        }
        else from = ImportText.FindCommodity(Book, Settings.FromCommodity);
        if (from is null) { error = "the commodity is missing or unknown."; return PriceImportResult.Failed; }
        if (from.Equiv(to)) { error = "the commodity and the currency are the same."; return PriceImportResult.Failed; }
        if (!amount.IsPositive) { error = "the price must be positive."; return PriceImportResult.Failed; }

        var existing = Book.Prices.LookupDay(from, to, date);
        if (existing is not null && !overwrite) return PriceImportResult.Duplicated;
        if (existing is not null) Book.Prices.Remove(existing);
        var value = amount.ConvertTo((System.Numerics.BigInteger)to.Fraction * 10000, RoundingMode.HalfUp);
        if (Book.Prices.Add(from, to, date, value, PriceSource.UserPrice, "last") is null) { error = "the price was rejected."; return PriceImportResult.Failed; }
        return existing is null ? PriceImportResult.Added : PriceImportResult.Replaced;
    }
}

/// <summary>Counts and messages of a CSV account-tree import.</summary>
public sealed class AccountImportSummary
{
    /// <summary>Accounts created.</summary>
    public int Added { get; internal set; }
    /// <summary>Existing accounts whose code, description, notes or colour were updated.</summary>
    public int Updated { get; internal set; }
    /// <summary>Rows rejected.</summary>
    public int Failed { get; internal set; }
    /// <summary>Warnings and rejection reasons.</summary>
    public List<string> Messages { get; } = new();
}

/// <summary>
/// Imports an account tree from the layout written by <see cref="CsvExporter.ExportAccountTree"/>:
/// Type, Full Account Name, Account Name, Account Code, Description, Account Color, Notes, Symbol, Namespace,
/// Hidden, Tax Info, Placeholder. Rows must list parents before children.
/// </summary>
public static class CsvAccountImporter
{
    /// <summary>
    /// Imports the rows. An existing account (by full name) only gets non-empty code, description, notes and colour;
    /// a new account is created under the parent named by its full name (top level, with a warning, when the parent
    /// is missing). A header row (first field "Type") is skipped automatically.
    /// </summary>
    public static AccountImportSummary Import(Book book, string text, string separators = ",")
    {
        ArgumentNullException.ThrowIfNull(book);
        var summary = new AccountImportSummary();
        var rows = CsvTokenizer.SplitDelimited(text ?? "", separators);
        string sep = book.AccountSeparator;
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            string F(int c) => c < r.Count ? r[c].Trim() : "";
            if (i == 0 && string.Equals(F(0), "Type", StringComparison.OrdinalIgnoreCase)) continue;
            string typeText = F(0), fullName = F(1), name = F(2), code = F(3), description = F(4), color = F(5), notes = F(6), symbol = F(7), ns = F(8);
            bool hidden = F(9) == "T", placeholder = F(11) == "T";
            if (fullName.Length == 0 || name.Length == 0) { Fail($"row {i + 1}: account name missing."); continue; }

            var existing = book.FindAccountByFullName(fullName);
            if (existing is not null)
            {
                if (color.Length > 0) existing.Color = color;
                if (notes.Length > 0) existing.Notes = notes;
                if (description.Length > 0) existing.Description = description;
                if (code.Length > 0) existing.Code = code;
                summary.Updated++;
                continue;
            }
            if (!Enum.TryParse<AccountType>(typeText, ignoreCase: true, out var type) || !AccountTypeRules.IsValidForCreation(type))
            { Fail($"row {i + 1}: unknown account type '{typeText}'."); continue; }
            if (!fullName.EndsWith(name, StringComparison.Ordinal)) { Fail($"row {i + 1}: '{name}' is not the last part of '{fullName}'."); continue; }
            var commodity = ns.Length > 0 ? book.Commodities.Lookup(ns, symbol) : ImportText.FindCommodity(book, symbol);
            if (commodity is null) { Fail($"row {i + 1}: commodity '{ns}::{symbol}' does not exist."); continue; }

            Account? parent = null;
            if (fullName.Length > name.Length)
            {
                string parentName = fullName[..^name.Length];
                if (parentName.EndsWith(sep, StringComparison.Ordinal)) parentName = parentName[..^sep.Length];
                parent = book.FindAccountByFullName(parentName);
                if (parent is null) summary.Messages.Add($"row {i + 1}: parent '{parentName}' not found; '{name}' was added at the top level.");
            }
            try
            {
                var a = book.CreateAccount(name, type, commodity, parent, code, description);
                if (notes.Length > 0) a.Notes = notes;
                if (color.Length > 0) a.Color = color;
                if (hidden) a.Hidden = true;
                if (placeholder) a.Placeholder = true;
                summary.Added++;
            }
            catch (AccountingException ex) { Fail($"row {i + 1}: {ex.Message}"); }
        }
        return summary;

        void Fail(string message) { summary.Failed++; summary.Messages.Add(message); }
    }
}
