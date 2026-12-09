using System.Globalization;
using System.Text;
using AccountingSoftware.Core;
using AccountingSoftware.Web.Shared.Services;

namespace AccountingSoftware.Web.Insights;

/// <summary>Small formatting and routing helpers shared by the Insights pages.</summary>
public static class Ui
{
    public const string Reports = AreaNav.Prefix + "/reports";
    public const string Charts = AreaNav.Prefix + "/charts";
    public const string Invest = AreaNav.Prefix + "/investments";

    /// <summary>Reports that have their own polished page: report id to route.</summary>
    private static readonly Dictionary<string, string> FirstClass = new(StringComparer.Ordinal)
    {
        ["balance-sheet"] = Reports + "/balance-sheet",
        ["income-statement"] = Reports + "/income-statement",
        ["trial-balance"] = Reports + "/trial-balance",
        ["cash-flow"] = Reports + "/cash-flow",
        ["equity-statement"] = Reports + "/equity-statement",
        ["general-ledger"] = Reports + "/general-ledger",
        ["transaction-report"] = Reports + "/transactions",
        ["receivable-aging"] = Reports + "/aging/receivable",
        ["payable-aging"] = Reports + "/aging/payable",
        ["budget-report"] = Reports + "/budget/budget-report",
        ["budget-income-statement"] = Reports + "/budget/budget-income-statement",
        ["budget-balance-sheet"] = Reports + "/budget/budget-balance-sheet",
        ["budget-flow"] = Reports + "/budget/budget-flow",
        ["budget-barchart"] = Reports + "/budget/budget-barchart",
        ["tax-schedule"] = Reports + "/tax/tax-schedule",
        ["income-gst-statement"] = Reports + "/tax/income-gst-statement",
    };

    /// <summary>The chart reports shown on the charts page, in menu order: id and short label.</summary>
    public static readonly IReadOnlyList<(string Id, string Label, string Group)> ChartReports = new[]
    {
        ("net-worth-linechart", "Net worth (line)", "Net worth over time"),
        ("net-worth-barchart", "Net worth (bars)", "Net worth over time"),
        ("assets-over-time", "Assets", "Net worth over time"),
        ("liabilities-over-time", "Liabilities", "Net worth over time"),
        ("income-expense-barchart", "Income and expense (bars)", "Income and expense over time"),
        ("income-expense-linechart", "Income and expense (line)", "Income and expense over time"),
        ("income-over-time", "Income by category", "Income and expense over time"),
        ("expense-over-time", "Expense by category", "Income and expense over time"),
        ("cash-flow-barchart", "Cash flow", "Income and expense over time"),
        ("expense-piechart", "Expenses", "Category pie charts"),
        ("income-piechart", "Income", "Category pie charts"),
        ("assets-piechart", "Assets", "Category pie charts"),
        ("liabilities-piechart", "Liabilities", "Category pie charts"),
        ("securities-piechart", "Securities", "Category pie charts"),
        ("balance-forecast", "Balance forecast", "Forecast"),
    };

    /// <summary>The page that runs a report: its first-class page, the charts page or the generic runner.</summary>
    public static string ReportRoute(string reportId, Guid? saved = null, params (string Key, string Value)[] presets)
    {
        string route = FirstClass.TryGetValue(reportId, out var r) ? r
            : ChartReports.Any(c => c.Id == reportId) ? Charts + "/" + reportId
            : Reports + "/run/" + Uri.EscapeDataString(reportId);
        var query = new List<string>();
        if (saved is { } id) query.Add("saved=" + id.ToString("D"));
        foreach (var (key, value) in presets) query.Add("o=" + Uri.EscapeDataString(key + "=" + value));
        return query.Count == 0 ? route : route + "?" + string.Join("&", query);
    }

    /// <summary>General ledger of one account.</summary>
    public static string LedgerOf(Guid accountId) => ReportRoute("general-ledger", null, ("accounts", accountId.ToString("D")));

    /// <summary>"StartThisYear" or "showZeroAccounts" as "Start this year" / "Show zero accounts".</summary>
    public static string Humanize(string name)
    {
        if (string.IsNullOrEmpty(name)) return "";
        var sb = new StringBuilder(name.Length + 8);
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            bool boundary = i > 0 && char.IsUpper(c) && (char.IsLower(name[i - 1]) || (i + 1 < name.Length && char.IsLower(name[i + 1]) && char.IsUpper(name[i - 1])))
                || i > 0 && char.IsDigit(c) && char.IsLetter(name[i - 1]);
            if (boundary) sb.Append(' ');
            sb.Append(i == 0 ? char.ToUpperInvariant(c) : boundary ? char.ToLowerInvariant(c) : c);
        }
        return sb.ToString();
    }

    /// <summary>A ratio (0.25) as "25.00 %"; "n/a" when undefined.</summary>
    public static string Percent(Rational? ratio, int places = 2) =>
        ratio is { } r ? Money.Number(r * 100, places) + " %" : "n/a";

    public static string Percent(double? ratio) =>
        ratio is { } r && !double.IsNaN(r) && !double.IsInfinity(r) ? (r * 100).ToString("#,0.00", CultureInfo.InvariantCulture) + " %" : "n/a";

    /// <summary>A share quantity with up to four decimals (trailing zeros beyond the second removed).</summary>
    public static string Shares(Rational units, int places = 4) => Money.Number(units, places);

    /// <summary>A price with enough decimals to show the stored precision (2 to 6).</summary>
    public static string Price(Rational price)
    {
        for (int places = 2; places < 6; places++)
            if (price.Round(places) == price) return Money.Number(price, places);
        return Money.Number(price, 6);
    }

    /// <summary>File extension of a report export type.</summary>
    public static string ExportExtension(string type) => type switch
    {
        "html" => ".html",
        "csv" => ".csv",
        "text" => ".txt",
        "txf" => ".txf",
        "totals-csv" => "-totals.csv",
        _ => "." + type,
    };

    public static string ExportLabel(string type) => type switch
    {
        "html" => "HTML",
        "csv" => "CSV",
        "text" => "Text",
        "txf" => "TXF",
        "totals-csv" => "Totals CSV",
        _ => type.ToUpperInvariant(),
    };

    /// <summary>Parses a decimal number typed by the user (invariant, optional grouping commas).</summary>
    public static bool TryNumber(string? text, out Rational value)
    {
        value = Rational.Zero;
        text = (text ?? "").Trim().Replace(",", "");
        if (text.Length == 0) return false;
        if (!decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var d)) return false;
        value = d;
        return true;
    }

    public static string Css(Rational value) => value.IsNegative ? "num neg" : "num";
}

/// <summary>
/// Remembers which open book a form was filled from, so the form can be reloaded when another book is opened
/// (BookHost switches books in one step and raises Changed once, with IsOpen true all along). The book is held
/// weakly and only compared by reference inside the read gate; saving or "Save as" keeps the same book.
/// </summary>
public sealed class BookIdentity
{
    private WeakReference<Book>? _book;

    /// <summary>Notes the book that is open now.</summary>
    public void Remember(BookHost host) => _book = host.ReadOrDefault<WeakReference<Book>?>(book => new WeakReference<Book>(book), null);

    /// <summary>True when the open book is still the remembered one.</summary>
    public bool IsCurrent(BookHost host) =>
        _book is { } remembered && host.ReadOrDefault(book => remembered.TryGetTarget(out var b) && ReferenceEquals(b, book), false);
}

/// <summary>A stock or fund account as shown in pick lists of the investment pages.</summary>
public sealed record SecurityAccount(Guid Id, string Name, string Symbol, string SecurityName, string Currency);

/// <summary>Book queries shared by the investment pages. Call inside the book gate.</summary>
public static class InvestQueries
{
    /// <summary>All stock and fund accounts, by full name.</summary>
    public static List<SecurityAccount> SecurityAccounts(Book book)
    {
        var trades = new AccountingSoftware.Investments.StockTransactions(book);
        return new AccountingSoftware.Investments.PortfolioService(book).GetInvestmentAccounts()
            .Where(a => a.Commodity is not null)
            .OrderBy(a => a.FullName, StringComparer.OrdinalIgnoreCase)
            .Select(a => new SecurityAccount(a.Id, a.FullName, a.Commodity!.Mnemonic, a.Commodity.FullName, trades.GetTransactionCurrency(a).Mnemonic))
            .ToList();
    }

    /// <summary>The account when it exists and holds a security; otherwise a friendly error.</summary>
    public static Account RequireSecurity(Book book, Guid id)
    {
        var account = book.FindAccount(id);
        if (account is null || account.IsDeleted || account.Commodity is null || account.Commodity.IsCurrency)
            throw new AccountingException(ErrorCode.NotFound, "Choose a stock or fund account.");
        return account;
    }
}
