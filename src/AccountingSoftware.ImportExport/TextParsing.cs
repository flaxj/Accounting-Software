using System.Globalization;
using System.Text;
using AccountingSoftware.Core;

namespace AccountingSoftware.ImportExport;

/// <summary>Order of the date parts in an import file. The numeric values are persisted in presets.</summary>
public enum ImportDateFormat
{
    /// <summary>year-month-day.</summary>
    YearMonthDay = 0,
    /// <summary>day-month-year.</summary>
    DayMonthYear = 1,
    /// <summary>month-day-year.</summary>
    MonthDayYear = 2,
    /// <summary>day-month, current year.</summary>
    DayMonth = 3,
    /// <summary>month-day, current year.</summary>
    MonthDay = 4,
    /// <summary>The part order of the current culture's short date pattern.</summary>
    Locale = 5,
}

/// <summary>Number layout in an import file. The numeric values are persisted in presets.</summary>
public enum ImportNumberFormat
{
    /// <summary>Separators of the current culture.</summary>
    Locale = 0,
    /// <summary>Decimal period, optional thousands commas: 123,456.78.</summary>
    Period = 1,
    /// <summary>Decimal comma, optional thousands periods: 123.456,78.</summary>
    Comma = 2,
}

/// <summary>Culture-independent parsing of dates and amounts found in import files.</summary>
public static class ImportText
{
    /// <summary>
    /// Parses a date. Parts may be separated by any non-digit characters; undelimited 8-digit (and 6-digit) dates
    /// are accepted. Two-digit years are placed in the century that keeps them at most 20 years after
    /// <paramref name="today"/>. Formats without a year use the year of <paramref name="today"/>.
    /// </summary>
    public static bool TryParseDate(string? text, ImportDateFormat format, DateOnly today, out DateOnly date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (format == ImportDateFormat.Locale) format = LocaleDateFormat();

        var groups = new List<string>();
        var sb = new StringBuilder();
        foreach (char c in text.Trim())
        {
            if (c is >= '0' and <= '9') sb.Append(c);
            else if (sb.Length > 0)
            {
                groups.Add(sb.ToString()); sb.Clear();
                if (c == 'T' && groups.Count == 3) break;   // ISO timestamp: ignore the time part
            }
            if (groups.Count == 3 && sb.Length == 0 && c == ' ') break;
        }
        if (sb.Length > 0 && groups.Count < 3) groups.Add(sb.ToString());

        bool yearless = format is ImportDateFormat.DayMonth or ImportDateFormat.MonthDay;
        if (groups.Count == 1)
        {
            string g = groups[0];
            if (g.Length == 8)
                groups = format == ImportDateFormat.YearMonthDay
                    ? new List<string> { g[..4], g.Substring(4, 2), g.Substring(6, 2) }
                    : new List<string> { g[..2], g.Substring(2, 2), g[4..] };
            else if (g.Length == 6) groups = new List<string> { g[..2], g.Substring(2, 2), g[4..] };
            else if (g.Length == 4 && yearless) groups = new List<string> { g[..2], g[2..] };
            else return false;
        }

        int y, m, d;
        if (yearless)
        {
            if (groups.Count < 2) return false;
            if (!Int(groups[0], out int a) || !Int(groups[1], out int b)) return false;
            (d, m) = format == ImportDateFormat.DayMonth ? (a, b) : (b, a);
            y = today.Year;
        }
        else
        {
            if (groups.Count < 3) return false;
            if (!Int(groups[0], out int a) || !Int(groups[1], out int b) || !Int(groups[2], out int c)) return false;
            string yearText;
            switch (format)
            {
                case ImportDateFormat.YearMonthDay: y = a; m = b; d = c; yearText = groups[0]; break;
                case ImportDateFormat.DayMonthYear: d = a; m = b; y = c; yearText = groups[2]; break;
                default: m = a; d = b; y = c; yearText = groups[2]; break;
            }
            if (yearText.Length <= 2)
            {
                y += 2000;
                if (y > today.Year + 20) y -= 100;
            }
        }
        if (y < 1 || y > 9999 || m < 1 || m > 12 || d < 1 || d > DateTime.DaysInMonth(y, m)) return false;
        date = new DateOnly(y, m, d);
        return true;
    }

    private static bool Int(string s, out int value) => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out value);

    private static ImportDateFormat LocaleDateFormat()
    {
        string p = CultureInfo.CurrentCulture.DateTimeFormat.ShortDatePattern;
        int y = p.IndexOf('y'), m = p.IndexOf('M'), d = p.IndexOf('d');
        if (y >= 0 && y < m && y < d) return ImportDateFormat.YearMonthDay;
        return d >= 0 && d < m ? ImportDateFormat.DayMonthYear : ImportDateFormat.MonthDayYear;
    }

    /// <summary>
    /// Parses an amount exactly and strictly in the selected format. Around the number a sign (leading or trailing
    /// minus, or parentheses for negative), blanks, currency symbols and a currency code or word ("USD 12.50",
    /// "12,50 kr") are ignored. The number itself must fit the format: digits with an optional decimal separator,
    /// and group separators (the format's, an apostrophe or a blank) only between groups of exactly three digits.
    /// Text that does not fit - for example "12,50" or "1.234,56" under <see cref="ImportNumberFormat.Period"/>,
    /// or "1e3" - is rejected, so a file in the other number format is reported instead of being misread.
    /// </summary>
    public static bool TryParseAmount(string? text, ImportNumberFormat format, out Rational value)
    {
        value = Rational.Zero;
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (format == ImportNumberFormat.Locale)
            format = CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator == "," ? ImportNumberFormat.Comma : ImportNumberFormat.Period;
        char decimalSep = format == ImportNumberFormat.Comma ? ',' : '.';
        char groupSep = format == ImportNumberFormat.Comma ? '.' : ',';

        bool negative = false;
        string t = text.Trim();
        if (t.Length >= 2 && t[0] == '(' && t[^1] == ')') { negative = true; t = t[1..^1]; }

        // strip sign, blanks and currency symbol/code from both ends; nothing but the number may remain
        static bool IsMinus(char c) => c is '-' or '\u2212';
        static bool IsDecoration(char c) =>
            char.IsWhiteSpace(c) || c == '+' || IsMinus(c) || char.IsLetter(c) || char.GetUnicodeCategory(c) == UnicodeCategory.CurrencySymbol;
        int start = 0, end = t.Length;
        while (start < end && IsDecoration(t[start])) { if (IsMinus(t[start])) negative = true; start++; }
        while (end > start && IsDecoration(t[end - 1])) { if (IsMinus(t[end - 1])) negative = true; end--; }
        string body = t[start..end];
        if (body.Length == 0) return false;

        var sb = new StringBuilder(body.Length + 2);
        bool seenDecimal = false, anyDigit = false, grouped = false;
        int run = 0;            // digits since the last separator (integer part only)
        for (int i = 0; i < body.Length; i++)
        {
            char c = body[i];
            if (c is >= '0' and <= '9') { sb.Append(c); anyDigit = true; if (!seenDecimal) run++; continue; }
            if (seenDecimal) return false;                       // only digits after the decimal separator
            if (c == decimalSep)
            {
                if (grouped && run != 3) return false;
                seenDecimal = true;
                if (sb.Length == 0) sb.Append('0');
                sb.Append('.');
                continue;
            }
            if (c == groupSep || c == '\'' || c == ' ' || c == '\u00A0' || c == '\u202F' || c == '\u2009')
            {
                // a group separator follows 1-3 digits at the start, or exactly 3 digits after another separator
                if (run == 0 || run > 3 || (grouped && run != 3)) return false;
                grouped = true; run = 0;
                continue;
            }
            return false;
        }
        if (!anyDigit) return false;
        if (!seenDecimal && grouped && run != 3) return false;
        if (sb[^1] == '.') sb.Append('0');
        if (!Rational.TryParse(sb.ToString(), out var parsed)) return false;
        value = negative ? parsed.Negate() : parsed;
        return true;
    }

    /// <summary>Parses a one-letter reconcile state: n, c, y, f or v (v is treated as not reconciled).</summary>
    public static bool TryParseReconcileState(string? text, out ReconcileState state)
    {
        state = ReconcileState.NotReconciled;
        if (string.IsNullOrWhiteSpace(text)) return false;
        switch (text.Trim().ToLowerInvariant())
        {
            case "n": state = ReconcileState.NotReconciled; return true;
            case "c": state = ReconcileState.Cleared; return true;
            case "y": state = ReconcileState.Reconciled; return true;
            case "f": state = ReconcileState.Frozen; return true;
            case "v": state = ReconcileState.NotReconciled; return true;
            default: return false;
        }
    }

    /// <summary>
    /// Finds a commodity by text: unique name <c>NAMESPACE::MNEMONIC</c>, then currency code, then mnemonic in any
    /// other namespace. Null when unknown.
    /// </summary>
    public static Commodity? FindCommodity(Book book, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.Trim();
        if (text.Contains("::", StringComparison.Ordinal) && book.Commodities.LookupUnique(text) is { } unique) return unique;
        if (book.Commodities.Lookup(Commodity.CurrencyNamespace, text) is { } cur) return cur;
        return book.Commodities.All.FirstOrDefault(c => c.Namespace != Commodity.TemplateNamespace && string.Equals(c.Mnemonic, text, StringComparison.Ordinal));
    }

    /// <summary>Decodes file bytes: honours a UTF-8/UTF-16 byte order mark, otherwise uses the named encoding (UTF-8 when unknown).</summary>
    public static string Decode(byte[] bytes, string? encodingName = null)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        return GetEncoding(encodingName).GetString(bytes);
    }

    internal static Encoding GetEncoding(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return Encoding.UTF8;
        try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); } catch (Exception) { /* provider unavailable */ }
        try
        {
            return int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out int codePage)
                ? Encoding.GetEncoding(codePage) : Encoding.GetEncoding(name);
        }
        catch (Exception) { return name.Contains("1252", StringComparison.Ordinal) || name.Contains("8859", StringComparison.Ordinal) ? Encoding.Latin1 : Encoding.UTF8; }
    }
}
