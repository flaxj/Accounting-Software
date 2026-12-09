using System.Globalization;
using AccountingSoftware.Web.Banking;

namespace AccountingSoftware.Web.Banking.Tests;

/// <summary>Base of the Banking UI tests: the area assembly plus a few lookups in the demo company.</summary>
public abstract class BankingTest : UiTestContext
{
    protected const string Checking = "Assets:Current Assets:Checking Account";
    protected const string CreditCard = "Liabilities:Credit Card";

    protected BankingTest() : base(typeof(AreaNav).Assembly) { }

    protected static DateOnly Today => DateOnly.FromDateTime(DateTime.Today);

    protected Guid AccountId(string fullName) => Read(book => book.Accounts.Single(a => a.FullName == fullName).Id);

    /// <summary>Balance of an account up to a date in the account's own (debit-positive) sign.</summary>
    protected Rational BalanceAt(string fullName, DateOnly date) => Read(book => book.Accounts.Single(a => a.FullName == fullName)
        .Splits.Where(s => s.Transaction.PostedDate <= date).Aggregate(Rational.Zero, (sum, s) => sum + s.Amount));

    protected int CountSplits(string fullName, ReconcileState state) =>
        Read(book => book.Accounts.Single(a => a.FullName == fullName).Splits.Count(s => s.ReconcileState == state));

    protected static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>A number the way the pages print money: 1,234.50.</summary>
    protected static string Money2(Rational value) => ((decimal)value.ToDouble()).ToString("N2", CultureInfo.InvariantCulture);

    protected static string Plain2(Rational value) => ((decimal)value.ToDouble()).ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>Text of an element found by CSS in the current scope.</summary>
    protected string TextOf(string css) => Norm(Find(css).TextContent);
}
