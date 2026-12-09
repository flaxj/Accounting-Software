using AccountingSoftware.Business;
using AccountingSoftware.Web.BusinessUi.Pages;

namespace AccountingSoftware.Web.BusinessUi.Tests;

/// <summary>Tax tables and billing terms: create, edit, validation, delete, and their effect on documents.</summary>
public class SetupTests : BizUiTest
{
    // ------------------------------------------------------------------ tax tables

    [Fact]
    public void Creating_a_tax_table_with_two_rates()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<TaxTables>();
        var only = Assert.Single(TableRows("Tax tables"));
        Assert.Equal("Sales Tax 5%", Cell("Tax tables", only, "Name"));
        Assert.Equal("5 % to " + SalesTax, Cell("Tax tables", only, "Rates"));
        Assert.Equal("Customers", Cell("Tax tables", only, "Default for"));

        Click("New tax table");
        AssertDialog("New tax table");
        Fill("Name", "City and state");
        Fill("Tax account, rate 1", SalesTax);
        Fill("Amount, rate 1", "6.25");
        Click("Add rate");
        Fill("Tax account, rate 2", "Income:Other Income");
        Fill("Kind, rate 2", "Fixed value per line");
        Fill("Amount, rate 2", "1.5");
        Click("Save");

        AssertNoDialog();
        AssertSuccess("Tax table saved.");
        var row = Assert.Single(TableRows("Tax tables"), r => r.Contains("City and state"));
        // the engine keeps the rates in account order
        Assert.Equal("1.5 per line to Income:Other Income; 6.25 % to " + SalesTax, Cell("Tax tables", row, "Rates"));
        Assert.Equal("0", Cell("Tax tables", row, "Used by"));
        Assert.Equal("clerk", Cell("Tax tables", row, "Changed by"));
        var entries = Read(book => book.Business().TaxTables.Single(t => t.Name == "City and state").Entries
            .Select(e => (book.FindAccount(e.AccountId)!.FullName, e.Type, e.Amount)).ToList());
        Assert.Equal(new[] { ("Income:Other Income", AmountType.Value, R("1.5")), (SalesTax, AmountType.Percent, R("6.25")) }, entries);

        // usable on an invoice line straight away: 200 net, 6.25 % = 12.50, plus 1.50
        NewDocument("customer", Alder);
        AddLine(1, "Workshop", Sales, "1", "200", taxTable: "City and state");
        Assert.Equal("12.50", Totals()["Sales Tax Payable"]);
        Assert.Equal("1.50", Totals()["Other Income"]);
        Assert.Equal("214.00 USD", Totals()["Total"]);
        AssertNoErrors();
    }

    [Fact]
    public void A_tax_table_needs_a_name_accounts_and_valid_amounts()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<TaxTables>();
        long version = Host.Version;

        Click("New tax table");
        Click("Save");
        Assert.Equal("Enter a name.", FieldError("Name"));

        Fill("Name", "sales tax 5%");
        Click("Save");
        AssertInlineError("Choose the tax account of every rate, or remove the empty rate.");

        Fill("Tax account, rate 1", SalesTax);
        Fill("Amount, rate 1", "5");
        Click("Save");
        Assert.Equal("Another tax table already has this name.", FieldError("Name"));

        Fill("Name", "Luxury");
        Fill("Amount, rate 1", "120");
        Click("Save");
        AssertInlineError("A percentage cannot exceed 100.");

        Fill("Amount, rate 1", "twelve");                                       // not a number: the box keeps the text and says so
        Click("Save");
        AssertDialog("New tax table");
        Assert.Contains(InlineErrors, e => e.StartsWith("Rate 1: the amount is not valid"));

        Fill("Amount, rate 1", "-3");
        Click("Save");
        AssertDialog("New tax table");
        Assert.Equal(version, Host.Version);
        Assert.Empty(Toasts);

        Fill("Amount, rate 1", "12");
        Click("Save");
        AssertNoDialog();
        AssertSuccess("Tax table saved.");
        Assert.Equal(R("12"), Read(book => book.Business().TaxTables.Single(t => t.Name == "Luxury").Entries.Single().Amount));
    }

    [Fact]
    public void Editing_a_tax_table_changes_new_documents_but_not_posted_ones()
    {
        LoadDemoCompany(user: "clerk");
        var posted = Read(book =>
        {
            var biz = book.Business();
            var inv = biz.Invoices.First(i => i.IsPosted && !biz.IsPaid(i) && i.Owner is { Type: OwnerType.Customer });
            return (inv.Id, biz.GetTotals(inv).Total, Due: biz.GetAmountDue(inv));
        });
        RenderPage<TaxTables>();

        ClickRow("Sales Tax 5%");
        AssertDialog("Edit tax table");
        Assert.Equal("Sales Tax 5%", ValueOf("Name"));
        Assert.Equal(SalesTax, ValueOf("Tax account, rate 1"));
        Assert.Equal("5", ValueOf("Amount, rate 1"));
        Fill("Name", "Sales Tax 6%");
        Fill("Amount, rate 1", "6");
        Click("Save");

        AssertNoDialog();
        AssertSuccess("Tax table saved.");
        var row = Assert.Single(TableRows("Tax tables"));
        Assert.Equal("Sales Tax 6%", Cell("Tax tables", row, "Name"));
        Assert.Equal("6 % to " + SalesTax, Cell("Tax tables", row, "Rates"));
        Assert.Equal("Customers", Cell("Tax tables", row, "Default for"));

        // posted documents keep the rate they were posted with
        var after = Read(book => { var biz = book.Business(); var inv = biz.Invoices.Get(posted.Id); return (biz.GetTotals(inv).Total, biz.GetAmountDue(inv)); });
        Assert.Equal((posted.Total, posted.Due), after);
        Navigate(Biz.DocUrl(posted.Id));
        Assert.Contains("Sales Tax 5% (as posted)", OptionsOf("Tax table, line 1"));
        AssertNoErrors();

        // a new invoice uses 6 %
        NewDocument("customer", Alder);
        AddLine(1, "Workshop", Sales, "1", "200");
        Assert.Equal("Sales Tax 6%", Find("[aria-label='Tax table, line 1'] option[selected]").TextContent);
        Assert.Equal("12.00", Totals()["Sales Tax Payable"]);
        Assert.Equal("212.00 USD", Totals()["Total"]);
        AssertNoErrors();
    }

    [Fact]
    public void Removing_a_rate_and_deleting_an_unused_tax_table()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<TaxTables>();
        Click("New tax table");
        Fill("Name", "Temporary");
        Fill("Tax account, rate 1", SalesTax);
        Fill("Amount, rate 1", "3");
        Click("Add rate");
        Fill("Tax account, rate 2", "Income:Other Income");
        Fill("Amount, rate 2", "1");
        Click("Remove rate 1");
        Assert.Equal("Income:Other Income", ValueOf("Tax account, rate 1"));    // the remaining rate keeps its values
        Assert.Equal("1", ValueOf("Amount, rate 1"));
        Click("Save");
        AssertSuccess("Tax table saved.");
        Assert.Equal("1 % to Income:Other Income", Cell("Tax tables", TableRows("Tax tables").Single(r => r.Contains("Temporary")), "Rates"));

        Assert.False(IsEnabled("Delete Sales Tax 5%"));                         // in use
        Click("Delete Temporary");
        AssertDialog("Delete tax table Temporary?");
        Click("Delete");

        AssertNoDialog();
        AssertSuccess("Tax table deleted.");
        Assert.Single(TableRows("Tax tables"));
        Assert.False(Read(book => book.Business().VisibleTaxTables.Any(t => t.Name == "Temporary")));
    }

    // ------------------------------------------------------------------ billing terms

    [Fact]
    public void Creating_billing_terms_in_days_and_proximo()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<Terms>();
        Assert.Equal(2, TableRows("Billing terms").Count);

        Click("New billing terms");
        AssertDialog("New billing terms");
        Fill("Name", "Net 45");
        Fill("Description", "Payable within 45 days");
        Fill("Days until due", "45");
        Fill("Discount days", "10");
        Fill("Early-payment discount %", "2");
        AssertText("falls due on " + Today.AddDays(45).ToString("yyyy-MM-dd"));
        Click("Save");

        AssertNoDialog();
        AssertSuccess("Billing terms saved.");
        var row = Assert.Single(TableRows("Billing terms"), r => r.Contains("Net 45"));
        Assert.Equal("Days", Cell("Billing terms", row, "Kind"));
        Assert.Equal("45 days after posting", Cell("Billing terms", row, "Due"));
        Assert.Equal("2 % within 10 days", Cell("Billing terms", row, "Early-payment discount"));
        Assert.Equal(Today.AddDays(45).ToString("yyyy-MM-dd"), Cell("Billing terms", row, "Posted today, due"));
        var t = Read(book => { var x = book.Business().BillTerms.Single(k => k.Name == "Net 45"); return (x.Description, x.Type, x.DueDays, x.DiscountDays, x.Discount, x.Cutoff); });
        Assert.Equal(("Payable within 45 days", BillTermType.Days, 45, 10, R("2"), 0), t);

        Click("New billing terms");
        Fill("Name", "10th of next month");
        Fill("Kind", "Fixed day of a following month (proximo)");
        Assert.False(HasField("Days until due"));
        Fill("Due day of the month", "10");
        Fill("Cut-off day", "31");
        var today = Today;
        var nextMonth = new DateOnly(today.Year, today.Month, 1).AddMonths(1);
        AssertText("falls due on " + new DateOnly(nextMonth.Year, nextMonth.Month, 10).ToString("yyyy-MM-dd"));
        Click("Save");

        AssertSuccess("Billing terms saved.");
        row = Assert.Single(TableRows("Billing terms"), r => r.Contains("10th of next month"));
        Assert.Equal("Proximo", Cell("Billing terms", row, "Kind"));
        Assert.Equal("Day 10 of the next month, cut-off 31", Cell("Billing terms", row, "Due"));
        var p = Read(book => { var x = book.Business().BillTerms.Single(k => k.Name == "10th of next month"); return (x.Type, x.DueDays, x.Cutoff); });
        Assert.Equal((BillTermType.Proximo, 10, 31), p);
    }

    [Fact]
    public void Billing_terms_need_a_unique_name_and_sensible_days()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<Terms>();
        long version = Host.Version;

        Click("New billing terms");
        Click("Save");
        Assert.Equal("Enter a name.", FieldError("Name"));

        Fill("Name", "net 30");
        Click("Save");
        Assert.Equal("Other billing terms already have this name.", FieldError("Name"));

        Fill("Name", "Net 4000");
        Fill("Days until due", "4000");
        Click("Save");
        Assert.Equal("Enter a number of days from 0 to 3650.", FieldError("Days until due"));

        Fill("Days until due", "40");
        Fill("Discount days", "-1");
        Click("Save");
        Assert.Equal("Enter a number that is not negative.", FieldError("Discount days"));

        Fill("Discount days", "5");
        Fill("Early-payment discount %", "250");
        Click("Save");
        AssertDialog("New billing terms");
        Assert.Contains(InlineErrors, e => e.StartsWith("The early-payment discount is not valid"));

        Fill("Kind", "Fixed day of a following month (proximo)");
        Fill("Early-payment discount %", "2");
        Fill("Due day of the month", "32");
        Click("Save");
        Assert.Equal("Enter a day of the month from 1 to 31.", FieldError("Due day of the month"));
        Fill("Due day of the month", "15");
        Fill("Cut-off day", "40");
        Click("Save");
        Assert.Equal("Enter a day from -30 to 31.", FieldError("Cut-off day"));

        Assert.Equal(version, Host.Version);
        Assert.Empty(Toasts);
        AssertNoErrorPanel();
    }

    [Fact]
    public void Editing_billing_terms_changes_the_due_date_of_new_postings_only()
    {
        LoadDemoCompany(user: "clerk");
        var posted = Read(book =>
        {
            var biz = book.Business();
            var inv = biz.Invoices.First(i => i.IsPosted && !biz.IsPaid(i) && i.Owner is { Type: OwnerType.Customer });
            return (inv.Id, Due: biz.GetDueDate(inv));
        });
        RenderPage<Terms>();

        Click("Edit Net 30");
        AssertDialog("Edit billing terms");
        Assert.Equal("30", ValueOf("Days until due"));
        Assert.Equal("Payable within 30 days", ValueOf("Description"));
        Fill("Days until due", "60");
        Fill("Description", "Payable within 60 days");
        Click("Save");

        AssertNoDialog();
        AssertSuccess("Billing terms saved.");
        var row = Assert.Single(TableRows("Billing terms"), r => r[0] == "Net 30");
        Assert.Equal("60 days after posting", Cell("Billing terms", row, "Due"));
        Assert.Equal(60, Read(book => book.Business().VisibleBillTerms.Single(t => t.Name == "Net 30").DueDays));
        Assert.Equal(posted.Due, Read(book => book.Business().GetDueDate(book.Business().Invoices.Get(posted.Id))));   // frozen at posting

        NewDocument("customer", Alder);
        AddLine(1, "Workshop", Sales, "1", "200", taxable: false);
        var id = SaveNew();
        Click("Post...");
        Assert.Equal(Today.AddDays(60).ToString("yyyy-MM-dd"), ValueOf("Due date"));
        Click("Post");
        Assert.Equal(Today.AddDays(60), Read(book => book.Business().GetDueDate(book.Business().Invoices.Get(id))));
        AssertText("Due " + Today.AddDays(60).ToString("yyyy-MM-dd"));
        AssertNoErrors();
    }

    [Fact]
    public void Unused_billing_terms_can_be_deleted_and_used_ones_cannot()
    {
        LoadDemoCompany(user: "clerk");
        ExecuteElsewhere(book => book.Business().Save(new BillTerm { Name = "Obsolete", DueDays = 7 }));
        RenderPage<Terms>();

        Assert.False(IsEnabled("Delete Net 30"));
        Assert.Equal("In use: cannot be deleted", Find("[aria-label='Delete Net 30']").GetAttribute("title"));
        Click("Delete Obsolete");
        AssertDialog("Delete billing terms Obsolete?");
        Click("Delete");

        AssertNoDialog();
        AssertSuccess("Billing terms deleted.");
        Assert.DoesNotContain(TableRows("Billing terms"), r => r.Contains("Obsolete"));
        Assert.False(Read(book => book.Business().BillTerms.Any(t => t.Name == "Obsolete")));
    }

    [Fact]
    public void An_auditor_cannot_change_the_setup()
    {
        LoadDemoCompany(user: "auditor");
        RenderPage<TaxTables>();
        long version = Host.Version;

        Assert.False(IsEnabled("New tax table"));
        Assert.False(IsEnabled("Edit Sales Tax 5%"));
        ClickRow("Sales Tax 5%");                                               // row click does not open the editor either
        AssertNoDialog();
        Navigate("/business/terms");
        Assert.False(IsEnabled("New billing terms"));
        ClickRow("Net 15");
        AssertNoDialog();

        Assert.Equal(version, Host.Version);
        AssertNoErrors();
    }
}
