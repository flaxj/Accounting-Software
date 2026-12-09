using System.Globalization;
using System.Numerics;
using System.Text;
using AccountingSoftware.Core;

namespace AccountingSoftware.Web.Shared.Services;

/// <summary>
/// Formatting of exact amounts for display. Text is culture-invariant on purpose (1,234.56 and ISO dates) so
/// that what is shown, what <c>AmountInput</c> parses and what tests assert never depend on the server's locale.
/// </summary>
public static class Money
{
    /// <summary>Number of decimal places of a commodity fraction (100 -> 2, 10000 -> 4, 1 -> 0).</summary>
    public static int Places(int fraction)
    {
        int places = 0;
        for (long f = 1; f < fraction && places < 9; f *= 10) places++;
        return places;
    }

    public static int Places(Commodity? commodity) => commodity is null ? 2 : Places(commodity.Fraction);

    /// <summary>Formats a number with a fixed number of decimals and digit grouping, e.g. <c>-1,234.50</c>.</summary>
    public static string Number(Rational value, int places, bool group = true, bool parentheses = false)
    {
        var rounded = value.Round(places);
        bool negative = rounded.IsNegative;
        string digits = rounded.Abs().ToDecimalString(places);
        int dot = digits.IndexOf('.');
        string whole = dot < 0 ? digits : digits[..dot], fraction = dot < 0 ? "" : digits[dot..];
        if (group && whole.Length > 3)
        {
            var sb = new StringBuilder(whole.Length + whole.Length / 3);
            int lead = whole.Length % 3;
            if (lead > 0) sb.Append(whole, 0, lead);
            for (int i = lead; i < whole.Length; i += 3)
            {
                if (sb.Length > 0) sb.Append(',');
                sb.Append(whole, i, 3);
            }
            whole = sb.ToString();
        }
        string text = whole + fraction;
        if (!negative) return text;
        return parentheses ? "(" + text + ")" : "-" + text;
    }

    /// <summary>
    /// Formats an amount with the commodity's fraction. With <paramref name="showCommodity"/> the mnemonic is
    /// appended (<c>1,234.50 USD</c>, <c>12.0000 ACME</c>).
    /// </summary>
    public static string Format(Rational value, Commodity? commodity, bool showCommodity = false, bool parentheses = false, bool group = true)
    {
        string text = Number(value, Places(commodity), group, parentheses);
        return showCommodity && commodity is not null ? text + " " + commodity.Mnemonic : text;
    }

    /// <summary>
    /// The balance of an account in display sign (credit-normal accounts shown positive according to the book's
    /// sign-reversal policy). Call inside the book gate.
    /// </summary>
    public static Rational DisplaySign(Account account, Rational rawValue) => account.ToDisplaySign(rawValue);

    /// <summary>Formats a raw (debit-positive) value of an account in display sign with the account's fraction.</summary>
    public static string FormatFor(Account account, Rational rawValue, bool showCommodity = false) =>
        Format(account.ToDisplaySign(rawValue), account.Commodity, showCommodity);

    /// <summary>Plain decimal text for an input box: no grouping, the commodity's decimals (<c>1234.50</c>).</summary>
    public static string ForInput(Rational value, int fraction = 100) => Number(value, Places(fraction), group: false);

    /// <summary>ISO date (<c>yyyy-MM-dd</c>), the only date format the UI shows and accepts.</summary>
    public static string Date(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public static string Date(DateOnly? date) => date is { } d ? Date(d) : "";
    /// <summary>
    /// Date and time of a stored instant (entered, approved, voided ...) in the local time zone: the zone the book
    /// clock derives "today" from, so that the day shown agrees with the dates of the book. Instants are stored in UTC.
    /// </summary>
    public static string DateTime(DateTimeOffset time) => DateTime(time, TimeZoneInfo.Local);

    /// <summary>Date and time of an instant in a given zone (<c>yyyy-MM-dd HH:mm</c>).</summary>
    public static string DateTime(DateTimeOffset time, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(time, zone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    /// <summary>Parses an ISO date; false for anything else.</summary>
    public static bool TryParseDate(string? text, out DateOnly date) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    /// <summary>A double for chart geometry only (never for stored or shown amounts).</summary>
    public static double ToChartValue(Rational value) => value.ToDouble();
}
