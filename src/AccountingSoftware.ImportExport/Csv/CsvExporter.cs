using System.Globalization;
using System.Text;
using AccountingSoftware.Core;

namespace AccountingSoftware.ImportExport;

/// <summary>Formatting options of the CSV exports.</summary>
public sealed record CsvExportOptions
{
    /// <summary>Field separator (default comma).</summary>
    public string Separator { get; init; } = ",";
    /// <summary>Quote every field, not only those that need it.</summary>
    public bool QuoteAll { get; init; }
    /// <summary>.NET date format for date columns (default ISO <c>yyyy-MM-dd</c>, which the "Export Format" import preset reads).</summary>
    public string DateFormat { get; init; } = "yyyy-MM-dd";
}

/// <summary>CSV export of the account tree and of transactions. Lines end with CRLF.</summary>
public static class CsvExporter
{
    /// <summary>Column headers of the account-tree export, in order.</summary>
    public static IReadOnlyList<string> AccountTreeColumns { get; } = new[]
    {
        "Type", "Full Account Name", "Account Name", "Account Code", "Description", "Account Color", "Notes", "Symbol", "Namespace",
        "Hidden", "Tax Info", "Placeholder",
    };

    /// <summary>Column headers of the multi-line (one row per split) transaction export.</summary>
    public static IReadOnlyList<string> TransactionColumns(bool splitActionAsNumber = false) => new[]
    {
        "Date", "Transaction ID", splitActionAsNumber ? "Transaction Number" : "Number", "Description", "Notes", "Commodity/Currency", "Void Reason",
        splitActionAsNumber ? "Number/Action" : "Action", "Memo", "Full Account Name", "Account Name", "Amount With Sym", "Amount Num.",
        "Value With Sym", "Value Num.", "Reconcile", "Reconcile Date", "Rate/Price",
    };

    /// <summary>Column headers of the simple (one row per transaction) export.</summary>
    public static IReadOnlyList<string> SimpleTransactionColumns { get; } = new[]
    {
        "Date", "Account Name", "Number", "Description", "Full Category Path", "Reconcile", "Amount With Sym", "Amount Num.",
        "Value With Sym", "Value Num.", "Rate/Price",
    };

    /// <summary>Text shown as category for a transaction with more than two splits (simple layout).</summary>
    public const string SplitTransactionCategory = "-- Split Transaction --";

    // ------------------------------------------------------------------ account tree

    /// <summary>
    /// Writes every account (depth-first, siblings in standard account order) with the
    /// <see cref="AccountTreeColumns"/>. Type is the upper-case type name (BANK, EXPENSE, ...); booleans are T/F.
    /// </summary>
    public static void ExportAccountTree(Book book, TextWriter writer, CsvExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(book);
        ArgumentNullException.ThrowIfNull(writer);
        options ??= new CsvExportOptions();
        WriteLine(writer, AccountTreeColumns, options);
        void Walk(Account parent)
        {
            foreach (var a in parent.SortedChildren())
            {
                WriteLine(writer, new[]
                {
                    a.Type.ToString().ToUpperInvariant(), a.FullName, a.Name, a.Code, a.Description, a.Color, a.Notes,
                    a.Commodity?.Mnemonic ?? "", a.Commodity?.Namespace ?? "", Flag(a.Hidden), Flag(a.TaxRelated), Flag(a.Placeholder),
                }, options);
                Walk(a);
            }
        }
        Walk(book.Root);
    }

    /// <summary>Returns the account-tree export as a string.</summary>
    public static string ExportAccountTree(Book book, CsvExportOptions? options = null)
    {
        var sw = new StringWriter(CultureInfo.InvariantCulture);
        ExportAccountTree(book, sw, options);
        return sw.ToString();
    }

    // ------------------------------------------------------------------ transactions

    /// <summary>
    /// Writes the transactions touching the given accounts within the inclusive date range. Each transaction is
    /// written once even when it touches several of the accounts. Multi-line layout: one row per split
    /// (<see cref="TransactionColumns"/>); simple layout: one row per transaction seen from the selected account
    /// (<see cref="SimpleTransactionColumns"/>). Splits in trading accounts are left out unless a trading account is
    /// itself exported. Voided transactions are written with their former amounts and their void reason.
    /// </summary>
    public static void ExportTransactions(Book book, TextWriter writer, IEnumerable<Account> accounts, DateOnly? from = null, DateOnly? to = null,
        bool simpleLayout = false, CsvExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(book);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(accounts);
        options ??= new CsvExportOptions();
        bool actionAsNum = book.UseSplitActionForNum;
        WriteLine(writer, simpleLayout ? SimpleTransactionColumns : TransactionColumns(actionAsNum), options);
        var done = new HashSet<Guid>();
        foreach (var account in accounts)
        {
            bool tradingExported = account.Type == AccountType.Trading;
            foreach (var split in account.Splits)
            {
                var txn = split.Transaction;
                if (from is { } f && txn.PostedDate < f) continue;
                if (to is { } t && txn.PostedDate > t) continue;
                if (!done.Add(txn.Id)) continue;
                if (simpleLayout) { WriteLine(writer, SimpleRow(split, options, actionAsNum), options); continue; }
                WriteLine(writer, SplitRow(split, options), options);
                foreach (var other in txn.Splits)
                {
                    if (ReferenceEquals(other, split)) continue;
                    if (!tradingExported && other.Account?.Type == AccountType.Trading) continue;
                    WriteLine(writer, SplitRow(other, options), options);
                }
            }
        }
    }

    /// <summary>Returns the transaction export as a string.</summary>
    public static string ExportTransactions(Book book, IEnumerable<Account> accounts, DateOnly? from = null, DateOnly? to = null,
        bool simpleLayout = false, CsvExportOptions? options = null)
    {
        var sw = new StringWriter(CultureInfo.InvariantCulture);
        ExportTransactions(book, sw, accounts, from, to, simpleLayout, options);
        return sw.ToString();
    }

    private static string[] SplitRow(Split s, CsvExportOptions o)
    {
        var t = s.Transaction;
        var (amount, value) = Quantities(s);
        var commodity = s.Account?.Commodity ?? t.Currency;
        return new[]
        {
            Date(t.PostedDate, o), t.Id.ToString(), t.Num, t.Description, (t.IsVoided ? t.VoidFormerNotes : t.Notes) ?? "", t.Currency.UniqueName,
            t.VoidReason ?? "", s.Action, s.Memo, s.Account?.FullName ?? "", s.Account?.Name ?? "",
            WithSymbol(amount, commodity, AmountFraction(s)), Plain(amount, AmountFraction(s)), WithSymbol(value, t.Currency), Plain(value, t.Currency),
            ((char)s.ReconcileState).ToString(), s.ReconcileState == ReconcileState.Reconciled && s.ReconciledDate is { } rd ? Date(rd, o) : "",
            Price(amount, value),
        };
    }

    private static string[] SimpleRow(Split s, CsvExportOptions o, bool actionAsNum)
    {
        var t = s.Transaction;
        var (amount, value) = Quantities(s);
        var commodity = s.Account?.Commodity ?? t.Currency;
        var others = t.Splits.Where(x => !ReferenceEquals(x, s) && x.Account?.Type != AccountType.Trading).ToList();
        string category = others.Count == 1 ? others[0].Account?.FullName ?? "" : others.Count == 0 ? "" : SplitTransactionCategory;
        return new[]
        {
            Date(t.PostedDate, o), s.Account?.FullName ?? "", actionAsNum ? s.Action : t.Num, t.Description, category,
            ((char)s.ReconcileState).ToString(), WithSymbol(amount, commodity, AmountFraction(s)), Plain(amount, AmountFraction(s)),
            WithSymbol(value, t.Currency), Plain(value, t.Currency), t.IsVoided ? "0" : Price(amount, value),
        };
    }

    private static (Rational Amount, Rational Value) Quantities(Split s) =>
        s.Transaction.IsVoided ? (s.VoidFormerAmount ?? s.Amount, s.VoidFormerValue ?? s.Value) : (s.Amount, s.Value);

    // ------------------------------------------------------------------ formatting

    private static void WriteLine(TextWriter w, IEnumerable<string?> fields, CsvExportOptions o)
    {
        w.Write(CsvTokenizer.FormatLine(fields, o.Separator, o.QuoteAll));
        w.Write("\r\n");
    }

    private static string Flag(bool b) => b ? "T" : "F";

    private static string Date(DateOnly d, CsvExportOptions o) => d.ToString(o.DateFormat, CultureInfo.InvariantCulture);

    /// <summary>The fraction split amounts of the split's account are kept at: the account's SCU, else the commodity fraction.</summary>
    private static int AmountFraction(Split s) => s.Account?.Scu ?? s.Transaction.Currency.Fraction;

    /// <summary>
    /// Decimal places that show a value kept at 1/<paramref name="fraction"/> without loss: the digits of a
    /// power-of-ten fraction (100 gives 2); for any other fraction (8, 3, ...) as many places as the exact value
    /// needs, at most 12.
    /// </summary>
    internal static int DecimalPlaces(Rational value, int fraction)
    {
        int places = 0;
        long f = 1;
        for (; f < fraction; f *= 10) places++;
        return f == fraction ? places : Math.Max(places, PlacesNeeded(value));
    }

    /// <summary>Number without symbol and without thousands separators, at the commodity's precision ("-1234.50").</summary>
    public static string Plain(Rational value, Commodity commodity) => Plain(value, commodity.Fraction);

    /// <summary>
    /// Number without symbol and without thousands separators at the precision of a smallest fraction, for example
    /// an account's SCU ("12.3456" for 10000). A fraction that is not a power of ten is written with as many places
    /// as the value needs ("0.125" for 8).
    /// </summary>
    public static string Plain(Rational value, int fraction) => value.ToDecimalString(DecimalPlaces(value, fraction));

    /// <summary>Number with the commodity symbol and thousands separators ("-$1,234.50", "-EUR 1,234.50").</summary>
    public static string WithSymbol(Rational value, Commodity commodity) => WithSymbol(value, commodity, commodity.Fraction);

    /// <summary>As <see cref="WithSymbol(Rational, Commodity)"/>, at the precision of a smallest fraction (see <see cref="Plain(Rational, int)"/>).</summary>
    public static string WithSymbol(Rational value, Commodity commodity, int fraction)
    {
        string plain = value.Abs().ToDecimalString(DecimalPlaces(value, fraction));
        int dot = plain.IndexOf('.');
        string whole = dot < 0 ? plain : plain[..dot], frac = dot < 0 ? "" : plain[dot..];
        var sb = new StringBuilder();
        for (int i = 0; i < whole.Length; i++)
        {
            if (i > 0 && (whole.Length - i) % 3 == 0) sb.Append(',');
            sb.Append(whole[i]);
        }
        string symbol = commodity.Symbol;
        bool wordy = symbol.Length > 0 && char.IsLetterOrDigit(symbol[^1]);
        return (value.IsNegative ? "-" : "") + symbol + (wordy ? " " : "") + sb + frac;
    }

    private static string Price(Rational amount, Rational value)
    {
        if (amount.IsZero) return "0.00";
        var price = (value / amount).Abs();
        string s = price.RoundToSignificantFigures(6).Reduce().ToDecimalString(Math.Max(2, PlacesNeeded(price.RoundToSignificantFigures(6))));
        return s;
    }

    private static int PlacesNeeded(Rational r)
    {
        var den = r.Reduce().Denominator;
        int places = 0;
        var ten = new System.Numerics.BigInteger(10);
        var p = System.Numerics.BigInteger.One;
        while (!(p % den).IsZero && places < 12) { p *= ten; places++; }
        return places;
    }
}
