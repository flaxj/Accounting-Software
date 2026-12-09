using System.Text;
using AccountingSoftware.Core;

namespace AccountingSoftware.ImportExport;

/// <summary>Layout of a tabular text file.</summary>
public enum CsvFileFormat
{
    /// <summary>Fields separated by one of a set of characters, optional double quotes.</summary>
    Delimited,
    /// <summary>Columns of fixed character widths.</summary>
    FixedWidth,
}

/// <summary>Column meanings for CSV transaction import. Order and numeric values are persisted in presets.</summary>
public enum TransPropType
{
    /// <summary>Ignore the column.</summary>
    None,
    /// <summary>Transaction ID: groups lines into transactions (multi-split only).</summary>
    UniqueId,
    /// <summary>Posting date.</summary>
    Date,
    /// <summary>Number.</summary>
    Num,
    /// <summary>Description.</summary>
    Description,
    /// <summary>Notes.</summary>
    Notes,
    /// <summary>Transaction commodity.</summary>
    Commodity,
    /// <summary>Void reason: the transaction is voided after import.</summary>
    VoidReason,
    /// <summary>Split action.</summary>
    Action,
    /// <summary>Account (full name or a mapped text).</summary>
    Account,
    /// <summary>Amount; several columns are summed.</summary>
    Amount,
    /// <summary>Amount (negated); several columns are summed and subtracted.</summary>
    AmountNeg,
    /// <summary>Value in the transaction currency; several columns are summed.</summary>
    Value,
    /// <summary>Value (negated).</summary>
    ValueNeg,
    /// <summary>Price / exchange rate.</summary>
    Price,
    /// <summary>Split memo.</summary>
    Memo,
    /// <summary>Reconciled state letter (n, c, y, f, v).</summary>
    RecState,
    /// <summary>Reconcile date.</summary>
    RecDate,
    /// <summary>Transfer action (two-split only).</summary>
    TAction,
    /// <summary>Transfer account (two-split only).</summary>
    TAccount,
    /// <summary>Transfer amount (two-split only).</summary>
    TAmount,
    /// <summary>Transfer amount (negated) (two-split only).</summary>
    TAmountNeg,
    /// <summary>Transfer memo (two-split only).</summary>
    TMemo,
    /// <summary>Transfer reconciled state (two-split only).</summary>
    TRecState,
    /// <summary>Transfer reconcile date (two-split only).</summary>
    TRecDate,
}

/// <summary>Column meanings for CSV price import.</summary>
public enum PricePropType
{
    /// <summary>Ignore the column.</summary>
    None,
    /// <summary>Price date.</summary>
    Date,
    /// <summary>Price value.</summary>
    Amount,
    /// <summary>Symbol (mnemonic) of the priced commodity.</summary>
    FromSymbol,
    /// <summary>Namespace of the priced commodity.</summary>
    FromNamespace,
    /// <summary>Currency the price is expressed in.</summary>
    ToCurrency,
}

/// <summary>Settings shared by all CSV importers. Plain data; serialised into presets.</summary>
public class CsvImportSettings
{
    /// <summary>File layout.</summary>
    public CsvFileFormat FileFormat { get; set; } = CsvFileFormat.Delimited;
    /// <summary>Text encoding name used by <c>LoadFile</c> (a byte order mark wins).</summary>
    public string Encoding { get; set; } = "UTF-8";
    /// <summary>Set of separator characters (delimited layout).</summary>
    public string Separators { get; set; } = ",";
    /// <summary>Treat a backslash as an escape character (delimited layout). Off by default so text exported by this application round-trips.</summary>
    public bool EnableEscape { get; set; }
    /// <summary>Number of leading lines to skip (headers).</summary>
    public int SkipStartLines { get; set; }
    /// <summary>Number of trailing lines to skip (footers).</summary>
    public int SkipEndLines { get; set; }
    /// <summary>Skip every second line after the leading skipped lines.</summary>
    public bool SkipAltLines { get; set; }
    /// <summary>Date layout.</summary>
    public ImportDateFormat DateFormat { get; set; } = ImportDateFormat.YearMonthDay;
    /// <summary>Number layout.</summary>
    public ImportNumberFormat NumberFormat { get; set; } = ImportNumberFormat.Period;
    /// <summary>Column widths in characters (fixed-width layout); the last column takes the rest of the line.</summary>
    public List<int> ColumnWidths { get; set; } = new();

    internal void CopyTo(CsvImportSettings target)
    {
        target.FileFormat = FileFormat; target.Encoding = Encoding; target.Separators = Separators; target.EnableEscape = EnableEscape;
        target.SkipStartLines = SkipStartLines; target.SkipEndLines = SkipEndLines; target.SkipAltLines = SkipAltLines;
        target.DateFormat = DateFormat; target.NumberFormat = NumberFormat; target.ColumnWidths = ColumnWidths.ToList();
    }

    internal bool IsSkipped(int index, int count) =>
        index < SkipStartLines || index >= count - SkipEndLines || (SkipAltLines && ((index - SkipStartLines) & 1) == 1);
}

/// <summary>Settings of the CSV transaction importer.</summary>
public sealed class CsvTransactionImportSettings : CsvImportSettings
{
    /// <summary>True: several lines form one transaction (one split per line). False: every line is a transaction of up to two splits.</summary>
    public bool MultiSplit { get; set; }
    /// <summary>Account used for every line when there is no Account column (two-split mode).</summary>
    public Guid? BaseAccountId { get; set; }
    /// <summary>Full name of the base account, used when the id is not found (presets moved between books).</summary>
    public string? BaseAccountName { get; set; }
    /// <summary>Meaning of each column, left to right; missing entries mean <see cref="TransPropType.None"/>.</summary>
    public List<TransPropType> ColumnTypes { get; set; } = new();

    /// <summary>Sets the base account (id and name).</summary>
    public void SetBaseAccount(Account? account)
    {
        BaseAccountId = account?.Id;
        BaseAccountName = account?.FullName;
    }

    /// <summary>Resolves the base account in a book: by id, then by full name.</summary>
    public Account? ResolveBaseAccount(Book book)
    {
        if (BaseAccountId is { } id && book.FindAccount(id) is { IsRoot: false, IsDeleted: false } a) return a;
        return string.IsNullOrEmpty(BaseAccountName) ? null : book.FindAccountByFullName(BaseAccountName);
    }

    /// <summary>A deep copy.</summary>
    public CsvTransactionImportSettings Clone()
    {
        var c = new CsvTransactionImportSettings { MultiSplit = MultiSplit, BaseAccountId = BaseAccountId, BaseAccountName = BaseAccountName, ColumnTypes = ColumnTypes.ToList() };
        CopyTo(c);
        return c;
    }
}

/// <summary>Settings of the CSV price importer.</summary>
public sealed class CsvPriceImportSettings : CsvImportSettings
{
    /// <summary>Fixed currency of the prices (unique name or ISO code) when there is no Currency To column.</summary>
    public string? ToCurrency { get; set; }
    /// <summary>Fixed priced commodity (unique name <c>NAMESPACE::MNEMONIC</c>) when there are no From Symbol/Namespace columns.</summary>
    public string? FromCommodity { get; set; }
    /// <summary>Meaning of each column.</summary>
    public List<PricePropType> ColumnTypes { get; set; } = new();

    /// <summary>A deep copy.</summary>
    public CsvPriceImportSettings Clone()
    {
        var c = new CsvPriceImportSettings { ToCurrency = ToCurrency, FromCommodity = FromCommodity, ColumnTypes = ColumnTypes.ToList() };
        CopyTo(c);
        return c;
    }
}

/// <summary>Splits text into lines of fields.</summary>
public static class CsvTokenizer
{
    /// <summary>Tokenises according to the settings (delimited or fixed width). Empty lines are dropped.</summary>
    public static List<List<string>> Tokenize(string text, CsvImportSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.FileFormat == CsvFileFormat.FixedWidth
            ? SplitFixedWidth(text, settings.ColumnWidths)
            : SplitDelimited(text, settings.Separators, settings.EnableEscape);
    }

    /// <summary>
    /// Delimited tokeniser: any character of <paramref name="separators"/> ends a field; double quotes protect
    /// separators and line breaks (a doubled quote inside quotes is a literal quote); with
    /// <paramref name="enableEscape"/> a backslash makes the next character literal (<c>\n</c> is a line break).
    /// </summary>
    public static List<List<string>> SplitDelimited(string text, string separators, bool enableEscape = false)
    {
        var rows = new List<List<string>>();
        if (string.IsNullOrEmpty(text)) return rows;
        if (text[0] == '﻿') text = text[1..];
        separators ??= "";
        var row = new List<string>();
        var field = new StringBuilder();
        bool inQuotes = false, lineHasContent = false;

        void EndRow()
        {
            if (lineHasContent || row.Count > 0)
            {
                row.Add(field.ToString());
                rows.Add(row);
            }
            row = new List<string>(); field.Clear(); lineHasContent = false;
        }

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (enableEscape && c == '\\' && i + 1 < text.Length)
            {
                char n = text[++i];
                field.Append(n == 'n' ? '\n' : n);
                lineHasContent = true;
            }
            else if (c == '"')
            {
                lineHasContent = true;
                if (inQuotes && i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                else inQuotes = !inQuotes;
            }
            else if (inQuotes) field.Append(c);
            else if (c == '\r') { }
            else if (c == '\n') EndRow();
            else if (separators.Contains(c)) { row.Add(field.ToString()); field.Clear(); lineHasContent = true; }
            else { field.Append(c); lineHasContent = true; }
        }
        EndRow();
        return rows;
    }

    /// <summary>Fixed-width tokeniser: fields are trimmed; the last column takes the rest of the line.</summary>
    public static List<List<string>> SplitFixedWidth(string text, IReadOnlyList<int> widths)
    {
        var rows = new List<List<string>>();
        if (string.IsNullOrEmpty(text)) return rows;
        if (text[0] == '﻿') text = text[1..];
        foreach (var raw in text.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (line.Length == 0) continue;
            var row = new List<string>();
            int pos = 0;
            if (widths is null || widths.Count == 0) row.Add(line.Trim());
            else
            {
                for (int i = 0; i < widths.Count; i++)
                {
                    bool last = i == widths.Count - 1;
                    int len = last ? Math.Max(0, line.Length - pos) : Math.Max(0, Math.Min(widths[i], line.Length - pos));
                    row.Add(pos >= line.Length ? "" : line.Substring(pos, len).Trim());
                    pos += Math.Max(0, widths[i]);
                }
            }
            rows.Add(row);
        }
        return rows;
    }

    /// <summary>
    /// Formats one output line: fields joined by the separator; a field is quoted when <paramref name="quoteAll"/>
    /// is set or it contains the separator, a quote, CR or LF; embedded quotes are doubled. No line ending.
    /// </summary>
    public static string FormatLine(IEnumerable<string?> fields, string separator = ",", bool quoteAll = false)
    {
        var sb = new StringBuilder();
        bool first = true;
        foreach (var f in fields)
        {
            if (!first) sb.Append(separator);
            first = false;
            string v = f ?? "";
            bool quote = quoteAll || v.Contains('"') || v.Contains('\r') || v.Contains('\n') || (separator.Length > 0 && v.Contains(separator, StringComparison.Ordinal));
            if (quote) sb.Append('"').Append(v.Replace("\"", "\"\"")).Append('"');
            else sb.Append(v);
        }
        return sb.ToString();
    }
}

/// <summary>Which importer a preset belongs to.</summary>
public enum CsvPresetKind
{
    /// <summary>Transaction import.</summary>
    Transactions,
    /// <summary>Price import.</summary>
    Prices,
}

/// <summary>A named, saved set of CSV import settings (persisted with the book, discriminator <c>importexport.csvpreset</c>).</summary>
public sealed class CsvImportPreset : ModuleEntity
{
    /// <summary>Preset name, unique per kind.</summary>
    public string Name { get; set; } = "";
    /// <summary>Importer the preset belongs to.</summary>
    public CsvPresetKind Kind { get; set; }
    /// <summary>Settings when <see cref="Kind"/> is Transactions.</summary>
    public CsvTransactionImportSettings? Transactions { get; set; }
    /// <summary>Settings when <see cref="Kind"/> is Prices.</summary>
    public CsvPriceImportSettings? Prices { get; set; }
    /// <summary>True for the built-in, read-only presets (never stored).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsBuiltIn { get; internal set; }
}

/// <summary>Saved CSV import presets of a book plus the built-in ones.</summary>
public static class CsvPresets
{
    /// <summary>Reserved name of the empty preset.</summary>
    public const string NoSettingsName = "No Settings";
    /// <summary>Name of the built-in preset that reads the multi-line transaction export of this application.</summary>
    public const string ExportFormatName = "Export Format";

    /// <summary>The built-in presets for a kind: "No Settings" and, for transactions, "Export Format".</summary>
    public static IReadOnlyList<CsvImportPreset> BuiltIn(CsvPresetKind kind)
    {
        var list = new List<CsvImportPreset>();
        if (kind == CsvPresetKind.Transactions)
        {
            list.Add(new CsvImportPreset { Name = NoSettingsName, Kind = kind, IsBuiltIn = true, Transactions = new CsvTransactionImportSettings() });
            list.Add(new CsvImportPreset
            {
                Name = ExportFormatName, Kind = kind, IsBuiltIn = true,
                Transactions = new CsvTransactionImportSettings
                {
                    MultiSplit = true, SkipStartLines = 1, Separators = ",", DateFormat = ImportDateFormat.YearMonthDay, NumberFormat = ImportNumberFormat.Period,
                    ColumnTypes = new List<TransPropType>
                    {
                        TransPropType.Date, TransPropType.UniqueId, TransPropType.Num, TransPropType.Description, TransPropType.Notes,
                        TransPropType.Commodity, TransPropType.VoidReason, TransPropType.Action, TransPropType.Memo, TransPropType.Account,
                        TransPropType.None, TransPropType.None, TransPropType.Amount, TransPropType.None, TransPropType.Value,
                        TransPropType.RecState, TransPropType.RecDate, TransPropType.Price,
                    },
                },
            });
        }
        else list.Add(new CsvImportPreset { Name = NoSettingsName, Kind = kind, IsBuiltIn = true, Prices = new CsvPriceImportSettings() });
        return list;
    }

    /// <summary>Built-in presets followed by the book's saved presets (by name).</summary>
    public static IReadOnlyList<CsvImportPreset> List(Book book, CsvPresetKind kind)
    {
        ArgumentNullException.ThrowIfNull(book);
        var list = BuiltIn(kind).ToList();
        list.AddRange(book.Collection<CsvImportPreset>().Where(p => p.Kind == kind).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase));
        return list;
    }

    /// <summary>Finds a preset by name (built-in first); null when absent.</summary>
    public static CsvImportPreset? Find(Book book, CsvPresetKind kind, string name) =>
        List(book, kind).FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.Ordinal));

    /// <summary>Saves transaction-import settings under a name, replacing a saved preset of the same name.</summary>
    /// <exception cref="AccountingException">Empty name or a built-in (reserved) name.</exception>
    public static CsvImportPreset Save(Book book, string name, CsvTransactionImportSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return SaveCore(book, name, CsvPresetKind.Transactions, p => { p.Transactions = settings.Clone(); p.Prices = null; });
    }

    /// <summary>Saves price-import settings under a name, replacing a saved preset of the same name.</summary>
    /// <exception cref="AccountingException">Empty name or a built-in (reserved) name.</exception>
    public static CsvImportPreset Save(Book book, string name, CsvPriceImportSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return SaveCore(book, name, CsvPresetKind.Prices, p => { p.Prices = settings.Clone(); p.Transactions = null; });
    }

    private static CsvImportPreset SaveCore(Book book, string name, CsvPresetKind kind, Action<CsvImportPreset> fill)
    {
        ArgumentNullException.ThrowIfNull(book);
        name = (name ?? "").Trim();
        if (name.Length == 0) throw new AccountingException(ErrorCode.InvalidArgument, "A preset name is required.");
        if (BuiltIn(kind).Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new AccountingException(ErrorCode.ReadOnly, $"'{name}' is a built-in preset and cannot be overwritten.");
        var presets = book.Collection<CsvImportPreset>();
        var existing = presets.FirstOrDefault(p => p.Kind == kind && string.Equals(p.Name, name, StringComparison.Ordinal));
        if (existing is not null) { fill(existing); presets.Update(existing); return existing; }
        var created = new CsvImportPreset { Name = name, Kind = kind };
        fill(created);
        return presets.Add(created);
    }

    /// <summary>Deletes a saved preset; returns false when it does not exist. Built-in presets cannot be deleted.</summary>
    public static bool Delete(Book book, CsvPresetKind kind, string name)
    {
        ArgumentNullException.ThrowIfNull(book);
        if (BuiltIn(kind).Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new AccountingException(ErrorCode.ReadOnly, $"'{name}' is a built-in preset and cannot be deleted.");
        var presets = book.Collection<CsvImportPreset>();
        var existing = presets.FirstOrDefault(p => p.Kind == kind && string.Equals(p.Name, name, StringComparison.Ordinal));
        return existing is not null && presets.Remove(existing);
    }
}
