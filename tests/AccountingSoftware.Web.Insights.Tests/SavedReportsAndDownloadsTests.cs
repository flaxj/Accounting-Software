using AccountingSoftware.Reports;
using AccountingSoftware.Web.Insights.Pages.Reports;

namespace AccountingSoftware.Web.Insights.Tests;

public class SavedReportsAndDownloadsTests : InsightsTest
{
    [Fact]
    public void The_three_renderers_download_the_figures_shown_on_screen()
    {
        LoadDemoCompany(user: "manager");
        RenderPage<BalanceSheet>();
        SetFixedDate("Balance Sheet Date", YearEnd);
        Rational assets = Read(book => Registry.Run(book, "balance-sheet", o => o.Set("date", YearEnd)).GetData<BalanceSheetData>().TotalAssets);
        Assert.Equal(Usd(assets), Tile("Total assets"));

        using (Within("[aria-label='Download the report']"))
        {
            Click("HTML");
            Click("CSV");
            Click("Text");
        }

        Assert.Equal(3, Downloads.Count);
        string day = Money.Date(DateOnly.FromDateTime(DateTime.Today));
        var (html, csv, text) = (Downloads[0], Downloads[1], Downloads[2]);
        Assert.Equal($"balance-sheet-{day}.html", html.FileName);
        Assert.Equal($"balance-sheet-{day}.csv", csv.FileName);
        Assert.Equal($"balance-sheet-{day}.txt", text.FileName);
        Assert.StartsWith("text/html", html.ContentType);
        Assert.StartsWith("text/csv", csv.ContentType);
        Assert.StartsWith("text/plain", text.ContentType);

        Assert.Contains("<table", html.Text);
        Assert.Contains("Total Assets", html.Text);
        Assert.Contains(Plain(assets), html.Text);
        Assert.Contains("Harbor Lane Consulting", html.Text);

        var csvLine = csv.Text.Split('\n').Single(l => l.Contains("Total Assets"));
        Assert.Contains(Money.Format(assets, null, group: false), csvLine);
        Assert.Contains("Total Liabilities", csv.Text);

        Assert.Contains("Total Assets", text.Text);
        Assert.Contains(Plain(assets), text.Text);
        Assert.Contains(Money.Date(YearEnd), text.Text);
        Assert.DoesNotContain("<", text.Text);
        AssertNoErrors();
    }

    [Fact]
    public void A_report_configuration_is_saved_reopened_from_the_centre_updated_renamed_and_deleted()
    {
        LoadDemoCompany(user: "manager");
        RenderPage<IncomeStatement>();
        SetFixedDate("Start Date", YearStart);
        SetFixedDate("End Date", YearEnd);
        Fill("Levels of Subaccounts (0 = all)", "1");
        string netIncome = Tile("Net income");
        Assert.False(HasButton("Update saved"));

        // a name is required
        Click("Save as...");
        AssertDialog("Save report configuration");
        Assert.Equal("Income Statement", ValueOf("Name"));
        Fill("Name", "  ");
        ClickSelector(".modal-footer .btn-primary");
        Assert.Equal("Enter a name.", FieldError("Name"));
        AssertDialog("Save report configuration");
        Assert.Equal(0, Read(book => new SavedReportStore(book).List().Count));

        Fill("Name", "Year result");
        ClickSelector(".modal-footer .btn-primary");
        AssertNoDialog();
        AssertSuccess("Saved as \"Year result\". Find it in the reports centre.");
        AssertText("Saved: Year result");
        var stored = Read(book =>
        {
            var store = new SavedReportStore(book);
            var cfg = store.List().Single();
            var o = store.LoadOptions(cfg);
            return (cfg.Id, cfg.Name, cfg.ReportId, cfg.EnteredBy, From: o.DateValue("from").Absolute, To: o.DateValue("to").Absolute, Depth: o.Integer("depth"));
        });
        Assert.Equal(("Year result", "income-statement", YearStart, YearEnd, 1), (stored.Name, stored.ReportId, stored.From, stored.To, stored.Depth));
        Assert.True(Host.IsDirty);

        // the reports centre lists it and opens it with the saved options
        Navigate(Ui.Reports);
        AssertText("1 saved");
        var row = TableRows("Saved report configurations").Single();
        Assert.Equal("Year result", row[0]);
        Assert.Equal("Income Statement", row[1]);
        Click("Year result");
        AssertUrl("/insights/reports/income-statement?saved=" + stored.Id.ToString("D"));
        Page<IncomeStatement>();
        AssertText("Saved: Year result");
        Assert.Equal("abs", ValueOf("Start Date"));
        Assert.Equal(Money.Date(YearStart), ValueOf("Start Date (date)"));
        Assert.Equal(Money.Date(YearEnd), ValueOf("End Date (date)"));
        Assert.Equal("1", ValueOf("Levels of Subaccounts (0 = all)"));
        Assert.Equal(netIncome, Tile("Net income"));

        // change an option and update the saved configuration
        Fill("Comparison columns (earlier periods)", "2");
        Click("Update saved");
        AssertSuccess("Saved configuration \"Year result\" updated.");
        Assert.Equal(2, Read(book => { var store = new SavedReportStore(book); return store.LoadOptions(store.List().Single()).Integer("compareColumns"); }));

        // "Defaults" leaves the saved configuration: the report is back to its own options
        Click("Defaults");
        AssertNoText("Saved: Year result");
        Assert.False(HasButton("Update saved"));
        Assert.Equal("StartAccountingPeriod", ValueOf("Start Date"));

        // rename and delete in the centre
        Navigate(Ui.Reports);
        Click("Rename Year result");
        AssertDialog("Rename saved configuration");
        Fill("Name", "");
        ClickSelector(".modal-footer .btn-primary");
        AssertInlineError("Enter a name.");
        Fill("Name", "FY result");
        ClickSelector(".modal-footer .btn-primary");
        AssertNoDialog();
        AssertSuccess("Renamed.");
        Assert.Equal("FY result", TableRows("Saved report configurations").Single()[0]);
        Assert.Equal("FY result", Read(book => new SavedReportStore(book).List().Single().Name));

        Click("Delete FY result");
        AssertDialog("Delete saved configuration?");
        Click("Cancel");
        Assert.Equal(1, Read(book => new SavedReportStore(book).List().Count));
        Click("Delete FY result");
        Click("Delete");
        AssertNoDialog();
        AssertSuccess("\"FY result\" deleted.");
        AssertText("Nothing saved yet.");
        Assert.Equal(0, Read(book => new SavedReportStore(book).List().Count));
        AssertNoErrorPanel();
    }

    [Fact]
    public void A_saved_configuration_of_a_generic_report_reloads_through_the_runner_and_a_taken_name_gets_a_number()
    {
        LoadDemoCompany(user: "manager");
        Navigate(Ui.ReportRoute("account-summary"));
        Page<RunReport>();
        using (Within(".options-panel")) Click("Display");
        using (Within(".options-panel")) Check("Account Type");
        Assert.Contains("Type", FindAll("[data-section='accounts'] thead th").Select(h => Norm(h.TextContent)));

        Click("Save as...");
        Fill("Name", "With types");
        Submit(".modal form");
        AssertNoDialog();
        Click("Save as...");
        Assert.Equal("With types", ValueOf("Name"));
        Submit(".modal form");
        var names = Read(book => new SavedReportStore(book).List().Select(c => c.Name).OrderBy(n => n).ToList());
        Assert.Equal(2, names.Count);
        Assert.Equal("With types", names[0]);
        Assert.StartsWith("With types", names[1]);
        Assert.NotEqual(names[0], names[1]);
        AssertText("Saved: " + names[1]);

        Guid id = Read(book => new SavedReportStore(book).List().Single(c => c.Name == "With types").Id);
        Navigate(Ui.Reports);
        Assert.Equal(2, TableRows("Saved report configurations").Count);
        Fill("Filter saved reports", names[1]);
        Assert.Single(TableRows("Saved report configurations"));
        Fill("Filter saved reports", "");
        Assert.NotEqual(Guid.Empty, id);
        Navigate(Ui.ReportRoute("account-summary", id));
        Page<RunReport>();
        Assert.Contains("Type", FindAll("[data-section='accounts'] thead th").Select(h => Norm(h.TextContent)));
        AssertNoErrors();
    }

    [Fact]
    public void A_read_only_book_cannot_save_configurations_but_still_runs_and_downloads()
    {
        LoadDemoCompany(user: "manager");
        ReopenReadOnly();
        RenderPage<TrialBalance>();
        Assert.False(IsEnabled("Save as..."));
        Assert.Equal("Balanced", Tile("Check"));
        using (Within("[aria-label='Download the report']")) Click("CSV");
        Assert.Single(Downloads);
        AssertNoErrors();
    }
}
