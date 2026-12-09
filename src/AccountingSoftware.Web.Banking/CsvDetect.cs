using AccountingSoftware.Core;
using AccountingSoftware.ImportExport;

namespace AccountingSoftware.Web.Banking;

/// <summary>What kind of statement file an upload is.</summary>
public enum ImportFileKind { Unknown, Ofx, Qif, Csv }

/// <summary>
/// Format detection for uploaded files: the file kind from its name and content, and for CSV files the separator,
/// the header line, a first column assignment and the date and number formats. The result is only a proposal; the
/// user can change every setting on the mapping step.
/// </summary>
public static class CsvDetect
{
    /// <summary>The kind of a file by extension, falling back to a look at the content.</summary>
    public static ImportFileKind Kind(string fileName, byte[] content)
    {
        string ext = Path.GetExtension(fileName ?? "").ToLowerInvariant();
        if (ext is ".ofx" or ".qfx") return ImportFileKind.Ofx;
        if (ext is ".qif") return ImportFileKind.Qif;
        string head = ImportText.Decode(content.Length > 4096 ? content[..4096] : content).TrimStart();
        if (head.StartsWith("OFXHEADER", StringComparison.OrdinalIgnoreCase) || head.Contains("<OFX>", StringComparison.OrdinalIgnoreCase)) return ImportFileKind.Ofx;
        if (head.StartsWith("!Type:", StringComparison.OrdinalIgnoreCase) || head.StartsWith("!Account", StringComparison.OrdinalIgnoreCase)
            || head.StartsWith("!Option:", StringComparison.OrdinalIgnoreCase) || head.StartsWith("!Clear:", StringComparison.OrdinalIgnoreCase)) return ImportFileKind.Qif;
        if (ext is ".csv" or ".txt" or ".tsv" or ".tab") return ImportFileKind.Csv;
        return head.Length > 0 && head.IndexOfAny(new[] { ',', ';', '\t' }) >= 0 ? ImportFileKind.Csv : ImportFileKind.Unknown;
    }

    /// <summary>The separator that splits the first lines most consistently into more than one column.</summary>
    public static string Separator(string text)
    {
        string sample = string.Join("\n", text.Split('\n').Take(30));
        (int Score, string Sep) best = (0, ",");
        foreach (string candidate in new[] { ",", ";", "\t", "|" })
        {
            var rows = CsvTokenizer.SplitDelimited(sample, candidate);
            if (rows.Count == 0) continue;
            int mode = rows.GroupBy(r => r.Count).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Key).First().Key;
            if (mode < 2) continue;
            int score = rows.Count(r => r.Count == mode) * 100 + Math.Min(mode, 99);
            if (score > best.Score) best = (score, candidate);
        }
        return best.Sep;
    }

    private static readonly ImportDateFormat[] DateFormats = { ImportDateFormat.YearMonthDay, ImportDateFormat.DayMonthYear, ImportDateFormat.MonthDayYear };
    private static readonly ImportNumberFormat[] NumberFormats = { ImportNumberFormat.Period, ImportNumberFormat.Comma };

    private static bool IsDate(string text, DateOnly today) => DateFormats.Any(f => ImportText.TryParseDate(text, f, today, out _));
    private static bool IsNumber(string text) => NumberFormats.Any(f => ImportText.TryParseAmount(text, f, out _));

    /// <summary>
    /// Proposes transaction-import settings for a text: separator, header line, column types, date and number
    /// format. Returns a sentence describing what was detected.
    /// </summary>
    public static string Transactions(string text, CsvTransactionImportSettings settings, DateOnly today)
    {
        settings.FileFormat = CsvFileFormat.Delimited;
        settings.Separators = Separator(text);
        var rows = CsvTokenizer.Tokenize(text, settings);
        if (rows.Count == 0) return "The file is empty.";
        int columns = rows.Max(r => r.Count);

        // a first line without any date or number is a header
        var first = rows[0];
        bool header = rows.Count > 1 && first.Count > 1 && !first.Any(f => f.Trim().Length > 0 && (IsDate(f, today) || IsNumber(f)));
        settings.SkipStartLines = header ? 1 : 0;
        var data = rows.Skip(header ? 1 : 0).Take(200).ToList();

        var types = Enumerable.Repeat(TransPropType.None, columns).ToList();
        if (header)
            for (int i = 0; i < first.Count; i++) types[i] = FromHeader(first[i], types);
        if (!types.Contains(TransPropType.Date) || !types.Contains(TransPropType.Description) || !(types.Contains(TransPropType.Amount) || types.Contains(TransPropType.AmountNeg)))
            FromContent(data, types, today);
        settings.ColumnTypes = types;

        // formats: the first one under which every value of the mapped columns parses
        var dates = Values(data, types, t => t is TransPropType.Date).ToList();
        var okDates = DateFormats.Where(f => dates.Count > 0 && dates.All(v => ImportText.TryParseDate(v, f, today, out _))).ToList();
        if (okDates.Count > 0) settings.DateFormat = okDates[0];
        var numbers = Values(data, types, t => t is TransPropType.Amount or TransPropType.AmountNeg or TransPropType.Value or TransPropType.Price).ToList();
        var okNumbers = NumberFormats.Where(f => numbers.Count > 0 && numbers.All(v => ImportText.TryParseAmount(v, f, out _))).ToList();
        if (okNumbers.Count > 0) settings.NumberFormat = okNumbers[0];

        string sep = settings.Separators switch { "," => "comma", ";" => "semicolon", "\t" => "tab", "|" => "pipe", _ => settings.Separators };
        string dateText = okDates.Count == 0 ? "date format not recognised" : Bk.Words(settings.DateFormat.ToString()).ToLowerInvariant() + (okDates.Count > 1 ? " (ambiguous: check it)" : "");
        string numberText = okNumbers.Count == 0 ? "number format not recognised" : settings.NumberFormat == ImportNumberFormat.Comma ? "decimal comma" : "decimal point";
        return $"Detected: {sep}-separated, {columns} column(s), {(header ? "one header line" : "no header line")}, dates {dateText}, {numberText}.";
    }

    private static IEnumerable<string> Values(List<List<string>> data, List<TransPropType> types, Func<TransPropType, bool> pick)
    {
        for (int c = 0; c < types.Count; c++)
        {
            if (!pick(types[c])) continue;
            foreach (var row in data)
                if (c < row.Count && row[c].Trim().Length > 0) yield return row[c];
        }
    }

    private static TransPropType FromHeader(string name, List<TransPropType> taken)
    {
        string n = name.Trim().ToLowerInvariant();
        bool Has(params string[] words) => words.Any(w => n.Contains(w, StringComparison.Ordinal));
        TransPropType Once(TransPropType t) => taken.Contains(t) ? TransPropType.None : t;
        if (n.Length == 0 || Has("balance")) return TransPropType.None;
        if (Has("reconcile date")) return Once(TransPropType.RecDate);
        if (Has("date")) return Once(TransPropType.Date);
        if (Has("transaction id", "unique")) return Once(TransPropType.UniqueId);
        if (Has("debit", "withdraw", "paid out", "money out")) return TransPropType.AmountNeg;
        if (Has("credit", "deposit", "paid in", "money in")) return TransPropType.Amount;
        if (Has("amount")) return Once(TransPropType.Amount);
        if (Has("transfer", "category")) return Once(TransPropType.TAccount);
        if (Has("account")) return Once(TransPropType.Account);
        if (Has("desc", "payee", "name", "narrative", "details", "merchant")) return Once(TransPropType.Description);
        if (Has("memo", "reference")) return Once(TransPropType.Memo);
        if (Has("note")) return Once(TransPropType.Notes);
        if (Has("check", "cheque", "num")) return Once(TransPropType.Num);
        if (Has("action")) return Once(TransPropType.Action);
        if (Has("price", "rate")) return Once(TransPropType.Price);
        return TransPropType.None;
    }

    private static void FromContent(List<List<string>> data, List<TransPropType> types, DateOnly today)
    {
        if (data.Count == 0) return;
        bool All(int c, Func<string, bool> test)
        {
            var values = data.Where(r => c < r.Count && r[c].Trim().Length > 0).Select(r => r[c]).ToList();
            return values.Count > 0 && values.All(test);
        }
        for (int c = 0; c < types.Count; c++)
        {
            if (types[c] != TransPropType.None) continue;
            if (!types.Contains(TransPropType.Date) && All(c, v => IsDate(v, today) && !IsNumber(v))) types[c] = TransPropType.Date;
            else if (!types.Contains(TransPropType.Amount) && !types.Contains(TransPropType.AmountNeg) && All(c, IsNumber)) types[c] = TransPropType.Amount;
        }
        if (!types.Contains(TransPropType.Description))
        {
            // the widest free text column
            int bestColumn = -1;
            double bestLength = 0;
            for (int c = 0; c < types.Count; c++)
            {
                if (types[c] != TransPropType.None || All(c, IsNumber)) continue;
                double avg = data.Where(r => c < r.Count).Select(r => (double)r[c].Length).DefaultIfEmpty(0).Average();
                if (avg > bestLength) { bestLength = avg; bestColumn = c; }
            }
            if (bestColumn >= 0) types[bestColumn] = TransPropType.Description;
        }
    }

    /// <summary>True when the first line is the header of this application's own multi-line transaction export.</summary>
    public static bool IsOwnExport(string text) =>
        text.TrimStart().StartsWith("Date,Transaction ID,", StringComparison.Ordinal);

    public static string Label(TransPropType type) => type switch
    {
        TransPropType.None => "(ignore)",
        TransPropType.UniqueId => "Transaction id",
        TransPropType.Num => "Number",
        TransPropType.VoidReason => "Void reason",
        TransPropType.AmountNeg => "Amount (negated)",
        TransPropType.ValueNeg => "Value (negated)",
        TransPropType.RecState => "Reconcile state",
        TransPropType.RecDate => "Reconcile date",
        TransPropType.TAction => "Transfer action",
        TransPropType.TAccount => "Transfer account",
        TransPropType.TAmount => "Transfer amount",
        TransPropType.TAmountNeg => "Transfer amount (negated)",
        TransPropType.TMemo => "Transfer memo",
        TransPropType.TRecState => "Transfer reconcile state",
        TransPropType.TRecDate => "Transfer reconcile date",
        _ => type.ToString(),
    };

    public static string Label(PricePropType type) => type switch
    {
        PricePropType.None => "(ignore)",
        PricePropType.Amount => "Price",
        PricePropType.FromSymbol => "Commodity symbol",
        PricePropType.FromNamespace => "Commodity namespace",
        PricePropType.ToCurrency => "Currency",
        _ => type.ToString(),
    };
}
