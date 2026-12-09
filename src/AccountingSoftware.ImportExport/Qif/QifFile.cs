using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using AccountingSoftware.Core;

namespace AccountingSoftware.ImportExport;

/// <summary>Order of the date parts in a QIF file.</summary>
public enum QifDateFormat
{
    /// <summary>day-month-year.</summary>
    DayMonthYear,
    /// <summary>month-day-year.</summary>
    MonthDayYear,
    /// <summary>year-month-day.</summary>
    YearMonthDay,
    /// <summary>year-day-month.</summary>
    YearDayMonth,
}

/// <summary>Number layout in a QIF file.</summary>
public enum QifNumberFormat
{
    /// <summary>Decimal period, optional thousands commas.</summary>
    Decimal,
    /// <summary>Decimal comma, optional thousands periods.</summary>
    Comma,
}

/// <summary>An account declared in a QIF file (<c>!Account</c>).</summary>
public sealed class QifAccount
{
    /// <summary>Name (N).</summary>
    public string Name { get; set; } = "";
    /// <summary>Type text (T): Bank, Cash, CCard, Oth A, Oth L, Invst, Port, ...</summary>
    public string Type { get; set; } = "";
    /// <summary>Description (D).</summary>
    public string Description { get; set; } = "";
}

/// <summary>A category declared in a QIF file (<c>!Type:Cat</c>).</summary>
public sealed class QifCategory
{
    /// <summary>Name (N); sub-categories are separated by a colon.</summary>
    public string Name { get; set; } = "";
    /// <summary>Description (D).</summary>
    public string Description { get; set; } = "";
    /// <summary>Income category (I); otherwise expense.</summary>
    public bool IsIncome { get; set; }
    /// <summary>Tax related (T).</summary>
    public bool TaxRelated { get; set; }
    /// <summary>Tax class / schedule (R).</summary>
    public string TaxClass { get; set; } = "";
}

/// <summary>A security declared in a QIF file (<c>!Type:Security</c>).</summary>
public sealed class QifSecurity
{
    /// <summary>Name (N).</summary>
    public string Name { get; set; } = "";
    /// <summary>Ticker symbol (S).</summary>
    public string Symbol { get; set; } = "";
    /// <summary>Type (T): Stock, Mutual Fund, Bond, ...</summary>
    public string Type { get; set; } = "";
}

/// <summary>A price record (<c>!Type:Prices</c>).</summary>
public sealed class QifPrice
{
    /// <summary>Ticker symbol.</summary>
    public string Symbol { get; set; } = "";
    /// <summary>Price text as found.</summary>
    public string PriceText { get; set; } = "";
    /// <summary>Date text as found.</summary>
    public string DateText { get; set; } = "";
}

/// <summary>One split line group (S, E, $) of a QIF transaction.</summary>
public sealed class QifSplit
{
    /// <summary>Category or [account] (S).</summary>
    public string Category { get; set; } = "";
    /// <summary>Memo (E).</summary>
    public string Memo { get; set; } = "";
    /// <summary>Amount text ($).</summary>
    public string AmountText { get; set; } = "";
}

/// <summary>A transaction record of a QIF file, with the raw field texts.</summary>
public sealed class QifTransaction
{
    /// <summary>
    /// Section type of the record, lower case: bank, cash, ccard, oth a, oth l, oth s, invst. Records of
    /// <c>!Type:Invst</c> and <c>!Type:Port</c> sections are "invst"; so are records of 401(k)/403(b) and mutual
    /// sections that carry a security (Y) or quantity (Q); the other records of those sections are "bank".
    /// </summary>
    public string SectionType { get; set; } = "bank";
    /// <summary>Name of the QIF account the record belongs to; null when the file names none.</summary>
    public string? AccountName { get; set; }
    /// <summary>Date text (D).</summary>
    public string DateText { get; set; } = "";
    /// <summary>Amount text (T, else U).</summary>
    public string AmountText { get; set; } = "";
    /// <summary>Payee (P).</summary>
    public string Payee { get; set; } = "";
    /// <summary>Address lines (A).</summary>
    public List<string> Address { get; } = new();
    /// <summary>Number (N) of a bank transaction.</summary>
    public string Number { get; set; } = "";
    /// <summary>Cleared flag text (C).</summary>
    public string Cleared { get; set; } = "";
    /// <summary>Memo (M).</summary>
    public string Memo { get; set; } = "";
    /// <summary>Category or [account] (L).</summary>
    public string Category { get; set; } = "";
    /// <summary>Split lines.</summary>
    public List<QifSplit> Splits { get; } = new();
    /// <summary>Investment action (N of an investment record).</summary>
    public string Action { get; set; } = "";
    /// <summary>Security name (Y).</summary>
    public string Security { get; set; } = "";
    /// <summary>Price text (I).</summary>
    public string PriceText { get; set; } = "";
    /// <summary>Quantity text (Q).</summary>
    public string QuantityText { get; set; } = "";
    /// <summary>Commission text (O).</summary>
    public string CommissionText { get; set; } = "";
    /// <summary>1-based line number of the record's first line.</summary>
    public int Line { get; set; }
    /// <summary>True for investment records (N is the action, not a cheque number).</summary>
    public bool IsInvestment => SectionType is "invst";
}

/// <summary>The date and number formats under which every value of a file is valid.</summary>
public sealed class QifFormatChoices
{
    /// <summary>Possible date formats, most likely first.</summary>
    public IReadOnlyList<QifDateFormat> DateFormats { get; init; } = Array.Empty<QifDateFormat>();
    /// <summary>Possible number formats.</summary>
    public IReadOnlyList<QifNumberFormat> NumberFormats { get; init; } = Array.Empty<QifNumberFormat>();
    /// <summary>True when the user has to choose (more than one date or number format fits).</summary>
    public bool IsAmbiguous => DateFormats.Count > 1 || NumberFormats.Count > 1;
}

/// <summary>A parsed QIF file: accounts, categories, securities, prices and transactions with raw field texts.</summary>
public sealed class QifFile
{
    /// <summary>Accounts declared in the file.</summary>
    public List<QifAccount> Accounts { get; } = new();
    /// <summary>Categories declared in the file.</summary>
    public List<QifCategory> Categories { get; } = new();
    /// <summary>Class names declared in the file.</summary>
    public List<string> Classes { get; } = new();
    /// <summary>Securities declared in the file.</summary>
    public List<QifSecurity> Securities { get; } = new();
    /// <summary>Price records.</summary>
    public List<QifPrice> Prices { get; } = new();
    /// <summary>Transactions in file order.</summary>
    public List<QifTransaction> Transactions { get; } = new();
    /// <summary>Problems noticed while reading.</summary>
    public List<string> Warnings { get; } = new();
    /// <summary>Account name used for transactions that name no account (usually the file name without extension).</summary>
    public string DefaultAccountName { get; set; } = "QIF Import";
    /// <summary>Date format used to interpret the file; set by <see cref="Parse"/> to the first format that fits.</summary>
    public QifDateFormat DateFormat { get; set; } = QifDateFormat.MonthDayYear;
    /// <summary>Number format used to interpret the file; set by <see cref="Parse"/> to the first format that fits.</summary>
    public QifNumberFormat NumberFormat { get; set; } = QifNumberFormat.Decimal;

    /// <summary>Reads a QIF file from disk; the default account name is the file name.</summary>
    public static QifFile Load(string path, string? encoding = null) =>
        Parse(ImportText.Decode(File.ReadAllBytes(path), encoding), Path.GetFileNameWithoutExtension(path));

    /// <summary>
    /// Parses QIF text. Transactions without a date are discarded with a warning. The file's formats are set to the
    /// first candidates of <see cref="DetectFormats"/>.
    /// </summary>
    public static QifFile Parse(string text, string? defaultAccountName = null)
    {
        var file = new QifFile();
        if (!string.IsNullOrWhiteSpace(defaultAccountName)) file.DefaultAccountName = defaultAccountName!;
        string section = "txn";           // txn, account, cat, class, security, prices, ignore
        string sectionType = "bank";
        string? currentAccount = null;
        bool accountListMode = false;
        bool mixedSection = false;
        var record = new List<(char Tag, string Value, int Line)>();
        int lineNo = 0;

        void Flush()
        {
            if (record.Count == 0) return;
            switch (section)
            {
                case "txn": file.AddTransaction(record, sectionType, currentAccount, mixedSection); break;
                case "account":
                {
                    var a = new QifAccount();
                    foreach (var (tag, value, _) in record)
                        switch (tag) { case 'N': a.Name = value; break; case 'T': a.Type = value; break; case 'D': a.Description = value; break; }
                    if (a.Name.Length > 0)
                    {
                        var known = file.Accounts.FirstOrDefault(x => x.Name == a.Name);
                        if (known is null) file.Accounts.Add(a);
                        else { if (known.Type.Length == 0) known.Type = a.Type; if (known.Description.Length == 0) known.Description = a.Description; }
                        if (!accountListMode) currentAccount = a.Name;
                    }
                    break;
                }
                case "cat":
                {
                    var c = new QifCategory();
                    foreach (var (tag, value, _) in record)
                        switch (tag)
                        {
                            case 'N': c.Name = value; break; case 'D': c.Description = value; break; case 'I': c.IsIncome = true; break;
                            case 'E': c.IsIncome = false; break; case 'T': c.TaxRelated = true; break; case 'R': c.TaxClass = value; break;
                        }
                    if (c.Name.Length > 0) file.Categories.Add(c);
                    break;
                }
                case "class":
                    foreach (var (tag, value, _) in record) if (tag == 'N' && value.Length > 0) file.Classes.Add(value);
                    break;
                case "security":
                {
                    var s = new QifSecurity();
                    foreach (var (tag, value, _) in record)
                        switch (tag) { case 'N': s.Name = value; break; case 'S': s.Symbol = value; break; case 'T': s.Type = value; break; }
                    if (s.Name.Length > 0) file.Securities.Add(s);
                    break;
                }
            }
            record.Clear();
        }

        foreach (var rawLine in (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            lineNo++;
            string line = rawLine.TrimEnd();
            if (lineNo == 1 && line.Length > 0 && line[0] == '﻿') line = line[1..];
            if (line.Length == 0) continue;
            if (line[0] == '!')
            {
                Flush();
                string header = line[1..].Trim();
                string lower = header.ToLowerInvariant();
                if (lower.StartsWith("type:", StringComparison.Ordinal))
                {
                    string t = lower[5..].Trim();
                    mixedSection = false;
                    switch (t)
                    {
                        case "cat": section = "cat"; break;
                        case "class": section = "class"; break;
                        case "security": section = "security"; break;
                        case "prices": section = "prices"; break;
                        case "memorized": case "budget": case "invitem": case "template": section = "ignore"; break;
                        case "invst": case "port":
                            section = "txn"; sectionType = "invst"; break;
                        case "401(k)/403(b)": case "mutual":
                            // bank-like registers that may still carry investment records (decided per record)
                            section = "txn"; sectionType = "bank"; mixedSection = true; break;
                        case "bank": case "cash": case "ccard": case "oth a": case "oth l": case "oth s":
                            section = "txn"; sectionType = t; break;
                        default:
                            section = "txn"; sectionType = "bank";
                            file.Warnings.Add($"line {lineNo}: unknown section type '{header[5..].Trim()}' read as a bank account.");
                            break;
                    }
                }
                else if (lower == "account") section = "account";
                else if (lower.StartsWith("option:", StringComparison.Ordinal)) { if (lower.Contains("autoswitch")) accountListMode = true; }
                else if (lower.StartsWith("clear:", StringComparison.Ordinal)) { if (lower.Contains("autoswitch")) accountListMode = false; }
                else { section = "ignore"; file.Warnings.Add($"line {lineNo}: unknown header '{line}' ignored."); }
                continue;
            }
            if (line[0] == '^')
            {
                Flush();
                continue;
            }
            if (section == "prices")
            {
                var parts = CsvTokenizer.SplitDelimited(line, ",");
                if (parts.Count > 0 && parts[0].Count >= 3)
                    file.Prices.Add(new QifPrice { Symbol = parts[0][0].Trim(), PriceText = parts[0][1].Trim(), DateText = parts[0][2].Trim() });
                else file.Warnings.Add($"line {lineNo}: price record '{line}' not understood.");
                continue;
            }
            record.Add((line[0], line[1..].Trim(), lineNo));
        }
        Flush();

        var formats = file.DetectFormats();
        if (formats.DateFormats.Count > 0) file.DateFormat = formats.DateFormats[0];
        else if (file.Transactions.Count > 0) file.Warnings.Add("No date format fits every date in the file; month-day-year is assumed.");
        if (formats.NumberFormats.Count > 0) file.NumberFormat = formats.NumberFormats[0];
        else if (file.Transactions.Count > 0) file.Warnings.Add("No number format fits every amount in the file; a decimal point is assumed.");
        return file;
    }

    private void AddTransaction(List<(char Tag, string Value, int Line)> record, string sectionType, string? account, bool mixedSection)
    {
        // in a 401(k)/403(b) or mutual-fund register a record naming a security or a quantity is an investment record
        if (mixedSection && record.Any(f => f.Tag is 'Y' or 'Q' && f.Value.Length > 0)) sectionType = "invst";
        var t = new QifTransaction { SectionType = sectionType, AccountName = account, Line = record[0].Line };
        bool invst = sectionType == "invst";
        QifSplit? split = null;
        bool haveT = false;
        foreach (var (tag, value, _) in record)
        {
            switch (tag)
            {
                case 'D': t.DateText = value; break;
                case 'T': t.AmountText = value; haveT = true; break;
                case 'U': if (!haveT) t.AmountText = value; break;
                case 'P': t.Payee = value; break;
                case 'A': t.Address.Add(value); break;
                case 'N': if (invst) t.Action = value; else t.Number = value; break;
                case 'C': t.Cleared = value; break;
                case 'M': t.Memo = value; break;
                case 'L': t.Category = value; break;
                case 'S': split = new QifSplit { Category = value }; t.Splits.Add(split); break;
                case 'E': if (split is null) { split = new QifSplit(); t.Splits.Add(split); } split.Memo = value; break;
                case '$':
                    if (invst && split is null) break;       // transfer amount of an investment record: same as T
                    if (split is null || split.AmountText.Length > 0) { split = new QifSplit(); t.Splits.Add(split); }
                    split.AmountText = value;
                    break;
                case 'Y': t.Security = value; break;
                case 'I': t.PriceText = value; break;
                case 'Q': t.QuantityText = value; break;
                case 'O': t.CommissionText = value; break;
            }
        }
        if (t.DateText.Length == 0)
        {
            Warnings.Add($"line {t.Line}: transaction without a date discarded.");
            return;
        }
        Transactions.Add(t);
    }

    // ------------------------------------------------------------------ format detection

    private static readonly QifDateFormat[] DateOrder = { QifDateFormat.DayMonthYear, QifDateFormat.MonthDayYear, QifDateFormat.YearMonthDay, QifDateFormat.YearDayMonth };

    /// <summary>
    /// Finds the date and number formats under which every date and every amount of the file is valid. More than
    /// one surviving format means the user must choose (set <see cref="DateFormat"/> / <see cref="NumberFormat"/>).
    /// </summary>
    public QifFormatChoices DetectFormats()
    {
        var dates = Transactions.Select(t => t.DateText).Concat(Prices.Select(p => p.DateText)).Where(s => s.Length > 0).ToList();
        var numbers = Transactions.SelectMany(t => new[] { t.AmountText, t.PriceText, t.QuantityText, t.CommissionText }.Concat(t.Splits.Select(s => s.AmountText)))
            .Where(s => s.Length > 0).ToList();
        var dateFormats = DateOrder.Where(f => dates.All(d => QifParse.TryParseDate(d, f, out _))).ToList();
        if (dates.Count == 0) dateFormats = new List<QifDateFormat> { QifDateFormat.MonthDayYear };
        var numberFormats = new[] { QifNumberFormat.Decimal, QifNumberFormat.Comma }.Where(f => numbers.All(n => QifParse.IsValidNumber(n, f))).ToList();
        return new QifFormatChoices { DateFormats = dateFormats, NumberFormats = numberFormats };
    }
}

/// <summary>Parsing of QIF dates and amounts.</summary>
public static partial class QifParse
{
    /// <summary>
    /// Parses a QIF date. Separators are <c>- / . '</c> (blanks are ignored); undelimited 8-digit dates are
    /// accepted. Short years: below 50 mean 20xx, 50 to 1901 mean 1900 + y, above 19000 mean 1900 + (y - 19000).
    /// </summary>
    public static bool TryParseDate(string? text, QifDateFormat format, out DateOnly date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string t = text.Replace(" ", "");
        var parts = t.Split(new[] { '-', '/', '.', '\'' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 1 && parts[0].Length == 8)
        {
            string g = parts[0];
            parts = format is QifDateFormat.YearMonthDay or QifDateFormat.YearDayMonth
                ? new[] { g[..4], g.Substring(4, 2), g.Substring(6, 2) }
                : new[] { g[..2], g.Substring(2, 2), g[4..] };
        }
        else if (parts.Length == 1 && parts[0].Length == 6)
        {
            string g = parts[0];
            parts = new[] { g[..2], g.Substring(2, 2), g[4..] };
        }
        if (parts.Length != 3) return false;
        var n = new int[3];
        for (int i = 0; i < 3; i++)
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out n[i])) return false;
        int y, m, d;
        switch (format)
        {
            case QifDateFormat.DayMonthYear: d = n[0]; m = n[1]; y = n[2]; break;
            case QifDateFormat.MonthDayYear: m = n[0]; d = n[1]; y = n[2]; break;
            case QifDateFormat.YearMonthDay: y = n[0]; m = n[1]; d = n[2]; break;
            default: y = n[0]; d = n[1]; m = n[2]; break;
        }
        if (y < 50) y += 2000;
        else if (y > 19000) y = 1900 + (y - 19000);
        else if (y < 1902) y += 1900;
        if (y <= 1930 || y > 9999 || m < 1 || m > 12 || d < 1 || d > DateTime.DaysInMonth(y, m)) return false;
        date = new DateOnly(y, m, d);
        return true;
    }

    [GeneratedRegex(@"^(\d{1,3}(,\d{3})+|\d*)(\.\d*)?$")]
    private static partial Regex DecimalPattern();

    [GeneratedRegex(@"^(\d{1,3}(\.\d{3})+|\d*)(,\d*)?$")]
    private static partial Regex CommaPattern();

    private static string Strip(string text, out bool negative)
    {
        negative = text.Contains('-');
        var sb = new System.Text.StringBuilder(text.Length);
        foreach (char c in text)
            if (c is not ('$' or '\'' or '+' or '-' or ' ' or ' ')) sb.Append(c);
        return sb.ToString();
    }

    /// <summary>True when the text is a valid number under the format (also accepts rationals "n/d" and "w n/d").</summary>
    public static bool IsValidNumber(string? text, QifNumberFormat format)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (text.Contains('/')) return TryParseFraction(text, out _);
        string s = Strip(text, out _);
        if (!s.Any(char.IsDigit)) return false;
        return (format == QifNumberFormat.Decimal ? DecimalPattern() : CommaPattern()).IsMatch(s);
    }

    /// <summary>
    /// Parses a QIF amount exactly. <c>$ ' +</c> and blanks are ignored; a minus sign anywhere makes it negative.
    /// </summary>
    public static bool TryParseAmount(string? text, QifNumberFormat format, out Rational value)
    {
        value = Rational.Zero;
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (text.Contains('/')) return TryParseFraction(text, out value);
        string s = Strip(text, out bool negative);
        s = format == QifNumberFormat.Decimal ? s.Replace(",", "") : s.Replace(".", "").Replace(',', '.');
        if (s.EndsWith('.')) s += "0";
        if (s.StartsWith('.')) s = "0" + s;
        if (!Rational.TryParse(s, out var parsed)) return false;
        value = negative ? parsed.Negate() : parsed;
        return true;
    }

    private static bool TryParseFraction(string text, out Rational value)
    {
        value = Rational.Zero;
        bool negative = text.Contains('-');
        string s = text.Replace("-", "").Replace("$", "").Replace("+", "").Trim();
        var pieces = s.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (pieces.Length is < 1 or > 2) return false;
        string frac = pieces[^1];
        int slash = frac.IndexOf('/');
        if (slash <= 0) return false;
        if (!BigInteger.TryParse(frac[..slash], NumberStyles.None, CultureInfo.InvariantCulture, out var num)) return false;
        if (!BigInteger.TryParse(frac[(slash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var den) || den.IsZero) return false;
        BigInteger whole = BigInteger.Zero;
        if (pieces.Length == 2 && !BigInteger.TryParse(pieces[0], NumberStyles.None, CultureInfo.InvariantCulture, out whole)) return false;
        var r = new Rational(whole * den + num, den);
        value = negative ? r.Negate() : r;
        return true;
    }

    /// <summary>Reconcile state for a QIF cleared flag: X/R reconciled, */C cleared, anything else <paramref name="fallback"/>.</summary>
    public static ReconcileState ClearedStatus(string? flag, ReconcileState fallback = ReconcileState.NotReconciled)
    {
        if (string.IsNullOrEmpty(flag)) return fallback;
        return flag[0] switch
        {
            'X' or 'x' or 'R' or 'r' => ReconcileState.Reconciled,
            '*' or 'C' or 'c' => ReconcileState.Cleared,
            _ => fallback,
        };
    }

    /// <summary>The canonical investment action for a QIF action text (aliases resolved, lower case); null when unknown.</summary>
    public static string? CanonicalAction(string? action)
    {
        if (string.IsNullOrWhiteSpace(action)) return null;
        string a = action.Trim().ToLowerInvariant();
        return a switch
        {
            "cvrshrt" or "kauf" => "buy",
            "int" => "intinc",
            "cash" => "miscinc",
            "shtsell" => "sell",
            "contribx" => "xin",
            "withdrwx" => "xout",
            "buy" or "buyx" or "cglong" or "cglongx" or "cgmid" or "cgmidx" or "cgshort" or "cgshortx" or "div" or "divx" or "intinc" or "intincx"
                or "margint" or "margintx" or "miscexp" or "miscexpx" or "miscinc" or "miscincx" or "reinvdiv" or "reinvint" or "reinvlg" or "reinvmd"
                or "reinvsg" or "reinvsh" or "reminder" or "rtrncap" or "rtrncapx" or "sell" or "sellx" or "shrsin" or "shrsout" or "stksplit"
                or "xin" or "xout" => a,
            _ => null,
        };
    }
}
