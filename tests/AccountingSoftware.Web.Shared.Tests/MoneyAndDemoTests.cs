using System.Globalization;

namespace AccountingSoftware.Web.Shared.Tests;

/// <summary>Formatting of instants, and properties of the demo company that other tests and the UI rely on.</summary>
public class MoneyAndDemoTests
{
    [Fact]
    public void An_instant_is_shown_in_local_time_so_that_its_day_agrees_with_the_book_dates()
    {
        // 02:18 UTC on 9 December is still the evening of 8 December five hours west of Greenwich
        var instant = new DateTimeOffset(2026, 12, 9, 2, 18, 0, TimeSpan.Zero);
        var west = TimeZoneInfo.CreateCustomTimeZone("test-west", TimeSpan.FromHours(-5), "west", "west");
        var east = TimeZoneInfo.CreateCustomTimeZone("test-east", TimeSpan.FromHours(9.5), "east", "east");

        Assert.Equal("2026-12-08 21:18", Money.DateTime(instant, west));
        Assert.Equal("2026-12-09 11:48", Money.DateTime(instant, east));
        Assert.Equal("2026-12-09 02:18", Money.DateTime(instant, TimeZoneInfo.Utc));

        // the default is the zone the system clock derives "today" from; the offset the instant was stored with is irrelevant
        Assert.Equal(Money.DateTime(instant, TimeZoneInfo.Local), Money.DateTime(instant));
        Assert.Equal(Money.DateTime(instant), Money.DateTime(instant.ToOffset(TimeSpan.FromHours(3))));
        var now = DateTimeOffset.UtcNow;
        Assert.Equal(SystemClock.Instance.ToLocalDate(now).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Money.DateTime(now)[..10]);
    }

    [Fact]
    public void The_demo_company_s_bank_accounts_are_never_overdrawn()
    {
        var book = DemoData.Build();
        foreach (string path in new[] { "Assets:Current Assets:Checking Account", "Assets:Current Assets:Savings Account" })
        {
            var account = book.FindAccountByFullName(path)!;
            var running = Rational.Zero;
            var lowest = (Balance: Rational.Zero, Date: default(DateOnly));
            bool first = true;
            foreach (var day in account.Splits.GroupBy(s => s.Transaction.PostedDate).OrderBy(g => g.Key))
            {
                running += day.Aggregate(Rational.Zero, (sum, s) => sum + s.Amount);
                if (first || running < lowest.Balance) lowest = (running, day.Key);
                first = false;
            }
            Assert.True(lowest.Balance.IsPositive, $"{path} is lowest on {lowest.Date:yyyy-MM-dd}: {lowest.Balance.ToDecimalString(2)}");
            Assert.Equal(running, account.Balance);
        }
    }

    [Fact]
    public void The_demo_company_has_the_accounts_a_loan_needs()
    {
        var book = DemoData.Build();
        var loan = book.FindAccountByFullName("Liabilities:Bank Loan");
        var interest = book.FindAccountByFullName("Expenses:Interest Expense");
        Assert.NotNull(loan);
        Assert.NotNull(interest);
        Assert.Equal(AccountType.Liability, loan!.Type);
        Assert.Equal(AccountType.Expense, interest!.Type);
        Assert.False(loan.Placeholder);
        Assert.False(interest.Placeholder);
        Assert.True(loan.Balance.IsZero);              // nothing is borrowed in the demo: the accounts are there to be used
        Assert.True(interest.Balance.IsZero);
    }
}
