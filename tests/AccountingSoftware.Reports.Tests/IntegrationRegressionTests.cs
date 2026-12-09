using AccountingSoftware.Core;
using static AccountingSoftware.Reports.Tests.SampleBook;

namespace AccountingSoftware.Reports.Tests;

/// <summary>Regressions for engine defects found by the interactive UI tests.</summary>
public class IntegrationRegressionTests
{
    [Fact]
    public void The_securities_piechart_shows_securities_that_lie_below_the_level_limit()
    {
        var i = new InvestmentScenario();                       // Assets:Broker:ACME is at level 3, the default limit is 2

        var pie = i.S.Run("securities-piechart").GetData<ChartReports.PieData>();

        var slice = Assert.Single(pie.Slices);
        Assert.Equal("ACME", slice.Name);
        Assert.Equal(i.Stock.Id, slice.AccountId);
        Assert.Equal(R(720), slice.Amount);                     // 60 shares at the price of 12
        Assert.Equal(R(720), pie.Total);
    }

    [Fact]
    public void Series_accounts_never_drop_a_selected_account_and_never_count_one_twice()
    {
        var s = new SampleBook();
        var utilities = s.Book.CreateAccount("Utilities", AccountType.Expense, parent: s.Expenses);
        var power = s.Book.CreateAccount("Power", AccountType.Expense, parent: utilities);
        var grid = s.Book.CreateAccount("Grid fee", AccountType.Expense, parent: power);

        // everything selected, limit 2: Power and Grid fee roll up into Utilities, as before
        var all = new[] { s.Expenses, s.Food, s.Rent, utilities, power, grid };
        var series = ChartReports.SeriesAccounts(s.Book, all, 2);
        Assert.Equal(new[] { "Expenses", "Food", "Rent", "Utilities" }, series.Select(x => x.Account.Name).Order());
        Assert.Equal(new[] { "Grid fee", "Power", "Utilities" }, series.Single(x => x.Account == utilities).Members.Select(a => a.Name).Order());
        Assert.Equal(all.Length, series.Sum(x => x.Members.Count));

        // the ancestor at the limit is not selected: the deep accounts are series of their own
        var deep = ChartReports.SeriesAccounts(s.Book, new[] { s.Food, power, grid }, 2);
        Assert.Equal(new[] { "Food", "Grid fee", "Power" }, deep.Select(x => x.Account.Name).Order());
        Assert.All(deep, x => Assert.Equal(new[] { x.Account }, x.Members));

        // limit 1 with only the top-level account's children selected
        var top = ChartReports.SeriesAccounts(s.Book, new[] { s.Food, s.Rent }, 1);
        Assert.Equal(new[] { "Food", "Rent" }, top.Select(x => x.Account.Name).Order());
    }

    [Fact]
    public void An_export_that_cannot_be_produced_is_not_offered_or_says_why()
    {
        var registry = ReportRegistry.Default;
        var s = new SampleBook();

        // the reconciliation report always has funds-in / funds-out columns: it no longer advertises the totals CSV
        Assert.DoesNotContain(TransactionReports.TotalsCsvFormat, registry.ExportTypesOf("reconciliation-report"));

        // every advertised report-specific export either produces content or states a reason, with default options
        foreach (var d in registry.All.Where(d => d.ExportTypes.Count > 0))
        {
            var result = registry.Run(s.Book, d.Id);
            foreach (string type in d.ExportTypes)
            {
                string? reason = registry.ExportUnavailableReason(result, type);
                if (reason is null) Assert.False(string.IsNullOrWhiteSpace(registry.Export(result, type)), $"{d.Id}/{type}");
                else Assert.False(string.IsNullOrWhiteSpace(reason), $"{d.Id}/{type}");
            }
        }

        // debit/credit columns: the totals CSV says why; a single amount column: it is available
        var dual = s.Run("transaction-report", o => { o.Set("accounts", new[] { s.Bank }); o.Set("amount", AmountDisplay.Double); });
        Assert.Contains("not available with debit/credit columns", registry.ExportUnavailableReason(dual, TransactionReports.TotalsCsvFormat));
        var single = s.Run("transaction-report", o => { o.Set("accounts", new[] { s.Bank }); o.Set("amount", AmountDisplay.Single); });
        Assert.Null(registry.ExportUnavailableReason(single, TransactionReports.TotalsCsvFormat));
        Assert.StartsWith("from,", registry.Export(single, TransactionReports.TotalsCsvFormat));

        // standard formats are always available; an unknown format names itself
        Assert.Null(registry.ExportUnavailableReason(dual, "csv"));
        Assert.Contains("cannot be exported as 'pdf'", registry.ExportUnavailableReason(dual, "pdf"));

        // a report that only shows a notice has no figures for its own format
        var empty = registry.Run(new SampleBook(withTransactions: false).Book, "transaction-report", o => o.Set("accounts", Array.Empty<Account>()));
        Assert.NotNull(registry.ExportUnavailableReason(empty, TransactionReports.TotalsCsvFormat));
    }
}
