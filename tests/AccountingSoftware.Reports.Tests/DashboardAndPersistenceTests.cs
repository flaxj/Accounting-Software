using AccountingSoftware.Business;
using AccountingSoftware.Core;
using static AccountingSoftware.Reports.Tests.SampleBook;

namespace AccountingSoftware.Reports.Tests;

public class DashboardTests
{
    [Fact]
    public void Dashboard_combines_four_reports_in_a_grid()
    {
        var s = new SampleBook();
        var r = s.Run("dashboard");
        var grid = Assert.Single(r.Sections);
        Assert.Equal(2, grid.LayoutColumns);
        Assert.Equal(4, grid.Children.Count);
        Assert.Equal(new[] { 2, 2, 1, 1 }, grid.Children.Select(c => c.ColumnSpan));
        Assert.StartsWith("Account Summary", grid.Children[0].Title);
        Assert.StartsWith("Expense Piechart", grid.Children[2].Title);
        var children = r.GetData<List<ReportResult>>();
        Assert.Equal(new[] { "account-summary", "income-expense-barchart", "expense-piechart", "income-piechart" }, children.Select(c => c.ReportId));
        Assert.Equal(3, r.Charts.Count());                                 // charts of nested reports are found
        string html = ReportRegistry.Default.Export(r, "html");
        Assert.Contains("grid", html);
        Assert.Contains("Salary", html);
        Assert.Contains("<svg", html);
        Assert.Contains("Rent", SampleBook.Text(r));
    }

    [Fact]
    public void Multicolumn_view_runs_reports_and_saved_configurations()
    {
        var s = new SampleBook();
        var store = new SavedReportStore(s.Book);
        var options = ReportRegistry.Default.CreateOptions("income-statement");
        options.Set("from", D(1, 1)).Set("to", D(1, 31));
        store.Save("January P&L", "income-statement", options);
        var r = s.Run("multicolumn-view", o => { o.Set("reports", "balance-sheet, saved:January P&L:2, no-such-report, dashboard"); o.Set("columns", 3); });
        var grid = Assert.Single(r.Sections);
        Assert.Equal(3, grid.LayoutColumns);
        Assert.Equal(2, grid.Children.Count);
        Assert.Equal(2, grid.Children[1].ColumnSpan);
        var january = r.GetData<List<ReportResult>>()[1].GetData<IncomeStatementData>();
        Assert.Equal(R(2800), january.NetIncome);                          // the saved period was applied
        Assert.Contains(r.Notices, n => n.Contains("no-such-report"));
        Assert.Contains(r.Notices, n => n.Contains("cannot be nested"));
        Assert.Contains("no reports", Assert.Single(s.Run("multicolumn-view").Notices));

        Assert.Equal(new[] { new DashboardReports.Child("a", 1), new DashboardReports.Child("saved:My Report", 3) }, DashboardReports.ParseChildren("a, saved:My Report:3"));
        Assert.Equal("a, b:2", DashboardReports.FormatChildren(new[] { new DashboardReports.Child("a", 1), new DashboardReports.Child("b", 2) }));
    }
}

public class PersistenceTests
{
    [Fact]
    public void Saved_configurations_settings_and_tax_info_round_trip_in_the_book_file()
    {
        var b = new BusinessScenario();
        var s = b.S;
        var store = new SavedReportStore(s.Book);
        var options = ReportRegistry.Default.CreateOptions("balance-sheet");
        options.Set("date", D(3, 31)).Set("accounts", new[] { s.Bank, s.EuroBank, s.CreditCard }).Set("priceSource", ExchangeSource.PriceDbNearest).Set("showForeign", false);
        var saved = store.Save("Quarter end", "balance-sheet", options);
        var relative = ReportRegistry.Default.CreateOptions("customer-report");
        relative.Set("owner", b.Acme).Set("from", RelativeDate.StartThisYear).Set("linkDetail", LinkDetail.Detailed);
        store.Save("Acme statement", "customer-report", relative);
        var settings = ReportSettings.For(s.Book);
        settings.Preparer = "Pat";
        settings.PeriodStartMonth = 4;
        TaxInfo.SetEntityType(s.Book, "F1040");
        TaxInfo.SetTaxName(s.Book, "Household");
        TaxInfo.Set(s.Salary, true, "N460", PayerNameSource.Current, copy: 2);
        var before = s.Run("balance-sheet", o => o.Set("priceSource", ExchangeSource.PriceDbNearest)).GetData<BalanceSheetData>();
        string beforeText = SampleBook.Text(store.Run(saved));

        string json = BookSerializer.Serialize(s.Book);
        var loaded = BookSerializer.Deserialize(json, new ManualClock(2026, 6, 15));

        Assert.Empty(loaded.UnloadedModuleData);
        var store2 = new SavedReportStore(loaded);
        Assert.Equal(new[] { "Acme statement", "Quarter end" }, store2.List().Select(c => c.Name));
        var again = store2.FindByName("Quarter end")!;
        Assert.Equal(saved.Id, again.Id);
        Assert.Equal("balance-sheet", again.ReportId);
        Assert.Equal("tester", again.EnteredBy);
        var restored = store2.LoadOptions(again);
        Assert.Equal(D(3, 31), restored.Date(loaded, "date"));
        Assert.Equal(new[] { "Bank", "Euro Bank", "Credit Card" }, restored.Accounts(loaded, "accounts")!.Select(a => a.Name));
        Assert.Equal(beforeText, SampleBook.Text(store2.Run(again)));       // the same report comes out of the reloaded book

        var statement = store2.Run(store2.FindByName("Acme statement")!);
        Assert.Equal(R(760), statement.GetData<OwnerStatement>().ClosingBalance);
        Assert.Equal(RelativeDate.StartThisYear, store2.LoadOptions(store2.FindByName("Acme statement")!).DateValue("from").Relative);

        var settings2 = ReportSettings.For(loaded);
        Assert.Equal("Pat", settings2.Preparer);
        Assert.Equal(4, settings2.PeriodStartMonth);
        Assert.Equal("Example Ltd", settings2.CompanyName);
        var salary = loaded.FindAccountByFullName("Income:Salary")!;
        Assert.Equal("F1040", TaxInfo.GetEntityType(loaded));
        Assert.Equal("Household", TaxInfo.GetTaxName(loaded));
        Assert.True(salary.TaxRelated);
        Assert.Equal(("N460", PayerNameSource.Current, 2), (TaxInfo.GetCode(salary), TaxInfo.GetPayerNameSource(salary), TaxInfo.GetCopyNumber(salary)));

        var after = ReportRegistry.Default.Run(loaded, "balance-sheet", o => o.Set("priceSource", ExchangeSource.PriceDbNearest)).GetData<BalanceSheetData>();
        Assert.Equal((before.TotalAssets, before.TotalLiabilities, before.TotalEquity, before.UnrealizedGains), (after.TotalAssets, after.TotalLiabilities, after.TotalEquity, after.UnrealizedGains));
        // a second save of the reloaded book is byte-for-byte stable
        loaded.CurrentUser = "tester";
        Assert.Equal(json, BookSerializer.Serialize(loaded));
    }

    [Fact]
    public void Saved_report_store_manages_names()
    {
        var s = new SampleBook();
        var store = new SavedReportStore(s.Book);
        var options = ReportRegistry.Default.CreateOptions("income-statement");
        var a = store.Save("Monthly", "income-statement", options);
        Assert.Equal("Monthly", a.Name);
        Assert.Equal("Monthly 2", store.MakeUniqueName("Monthly"));
        Assert.Equal("Other", store.MakeUniqueName("Other"));
        var b = store.Save("Monthly", "income-statement", options);          // saving under a taken name makes it unique
        Assert.Equal("Monthly 2", b.Name);
        Assert.Equal(ErrorCode.Duplicate, Assert.Throws<AccountingException>(() => store.Rename(b, "Monthly")).Code);
        store.Rename(b, "Yearly");
        Assert.Same(b, store.FindByName("Yearly"));
        Assert.Same(b, store.Find(b.Id));
        Assert.Equal(ErrorCode.NotFound, Assert.Throws<AccountingException>(() => store.Save("X", "no-such-report", options)).Code);

        options.Set("to", D(2, 28));
        store.Update(a, options);
        Assert.Equal(D(2, 28), store.LoadOptions(a).Date(s.Book, "to"));
        Assert.Equal(R(3000 - 1350), store.Run(a).GetData<IncomeStatementData>().NetIncome);

        Assert.True(store.Delete(b));
        Assert.False(store.Delete(b));
        Assert.Same(a, Assert.Single(store.List()));
    }

    [Fact]
    public void Module_registration_is_idempotent_and_named()
    {
        ReportsModule.Register();
        ReportsModule.Register();
        Assert.Equal("Reports", ReportsModule.Name);
        var s = new SampleBook(false);
        new SavedReportStore(s.Book).Save("A", "balance-sheet", ReportRegistry.Default.CreateOptions("balance-sheet"));
        Assert.Contains("\"reports.savedConfig\"", BookSerializer.Serialize(s.Book));
    }
}
