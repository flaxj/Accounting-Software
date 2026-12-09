using System.Globalization;
using AccountingSoftware.Web.Ledger;

namespace AccountingSoftware.Web.Ledger.Tests;

/// <summary>Base of the interactive Ledger tests: the TestKit context plus a few readers of the book.</summary>
public abstract class LedgerTest : UiTestContext
{
    protected const string Checking = "Assets:Current Assets:Checking Account";
    protected const string Savings = "Assets:Current Assets:Savings Account";
    protected const string PettyCash = "Assets:Current Assets:Petty Cash";
    protected const string OfficeSupplies = "Expenses:Office Supplies";
    protected const string Meals = "Expenses:Travel and Entertainment:Meals";
    protected const string Miscellaneous = "Expenses:Miscellaneous";

    protected LedgerTest() : base(typeof(AreaNav).Assembly) { }

    protected DateOnly Today => Read(book => book.Clock.Today());

    protected Guid AccountId(string fullName) =>
        Read(book => book.FindAccountByFullName(fullName)?.Id) ?? throw new UiTestException($"The book has no account '{fullName}'.");

    protected bool AccountExists(string fullName) => Read(book => book.FindAccountByFullName(fullName) is not null);

    /// <summary>The raw (debit-positive) balance of an account.</summary>
    protected decimal Balance(string fullName) => Read(book => book.FindAccountByFullName(fullName)!.Balance.ToDecimal());

    protected int SplitCount(string fullName) => Read(book => book.FindAccountByFullName(fullName)!.Splits.Count);

    protected int TransactionCount => Read(book => book.Transactions.Count);

    /// <summary>Posts a two-split transaction behind the page's back (arrange) and returns its id.</summary>
    protected Guid Post(string description, string debit, string credit, decimal amount, DateOnly? date = null, string user = "clerk")
    {
        Guid id = Guid.Empty;
        ExecuteElsewhere(book =>
        {
            var d = book.FindAccountByFullName(debit)!; var c = book.FindAccountByFullName(credit)!;
            id = book.Post(date ?? book.Clock.Today(), description, (d, (Rational)amount), (c, (Rational)(-amount))).Id;
        }, user);
        return id;
    }

    /// <summary>The figure of a key-figure tile ("Ending balance") as a number.</summary>
    protected decimal TileAmount(string label)
    {
        var tile = FindAll(".tile").FirstOrDefault(t => Norm(t.QuerySelector(".tile-label")?.TextContent) == label)
                   ?? throw new UiTestException($"There is no tile '{label}'.");
        return Amount(Norm(tile.QuerySelector(".tile-value")?.TextContent));
    }

    protected string TileText(string label)
    {
        var tile = FindAll(".tile").FirstOrDefault(t => Norm(t.QuerySelector(".tile-label")?.TextContent) == label)
                   ?? throw new UiTestException($"There is no tile '{label}'.");
        return Norm(tile.QuerySelector(".tile-value")?.TextContent);
    }

    /// <summary>Parses a displayed amount ("-1,234.50 USD", "(1,234.50)").</summary>
    protected static decimal Amount(string text)
    {
        string digits = new(text.Where(ch => char.IsDigit(ch) || ch is '.' or '-').ToArray());
        decimal value = decimal.Parse(digits, NumberStyles.Number, CultureInfo.InvariantCulture);
        return text.Contains('(') && !text.Contains('-') ? -value : value;
    }

    protected static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
