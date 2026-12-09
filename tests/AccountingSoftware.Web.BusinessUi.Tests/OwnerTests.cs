using AccountingSoftware.Business;
using AccountingSoftware.Web.BusinessUi.Pages;

namespace AccountingSoftware.Web.BusinessUi.Tests;

/// <summary>Customers, vendors, employees and jobs: lists, the create / edit dialog and the owner page.</summary>
public class OwnerTests : BizUiTest
{
    [Fact]
    public void Creating_a_customer_stores_every_field_and_lists_it()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<Customers>();
        AssertText("4 active, 0 inactive");

        Click("New customer");
        AssertDialog("New customer");
        Fill("Company name", "Larch Studio");
        Fill("Addressee", "Lena Larch", nth: 0);
        Fill("Address line 1", "5 Mill Road", nth: 0);
        Fill("Address line 2", "Dover, NH", nth: 0);
        Fill("Phone", "+1 603 555 0100", nth: 0);
        Fill("E-mail", "lena@larch.example", nth: 0);
        Fill("Addressee", "Larch warehouse", nth: 1);
        Fill("Address line 1", "9 Dock Street", nth: 1);
        Fill("Billing terms", "Net 15");
        Fill("Tax included", "Yes, prices include tax");
        Fill("Tax table override", true);
        Fill("Tax table", "Sales Tax 5%");
        Fill("Discount %", "7.5");
        Fill("Credit limit", "5000");
        Fill("Notes", "Prefers e-mail");
        Click("Save");

        AssertNoDialog();
        AssertSuccess("Customer saved.");
        AssertText("5 active, 0 inactive");
        Fill("Search name", "Larch");
        var row = Assert.Single(TableRows("Customers"));
        Assert.Equal("000005", Cell("Customers", row, "Number"));
        Assert.Equal("Larch Studio", Cell("Customers", row, "Name"));
        Assert.Equal("Lena Larch", Cell("Customers", row, "Contact"));
        Assert.Equal("lena@larch.example", Cell("Customers", row, "E-mail"));
        Assert.Equal("Net 15", Cell("Customers", row, "Terms"));
        Assert.Equal("USD", Cell("Customers", row, "Currency"));
        Assert.Equal("Active", Cell("Customers", row, "Status"));

        var c = Read(book =>
        {
            var biz = book.Business();
            var x = biz.Customers.Single(k => k.Name == "Larch Studio");
            return (x.Number, x.Address.Name, x.Address.Line1, x.Address.Line2, x.Address.Phone, x.Address.Email, Ship: x.ShippingAddress?.Name, ShipLine: x.ShippingAddress?.Line1,
                Terms: biz.BillTerms.Get(x.TermsId!.Value).Name, x.TaxIncluded, x.TaxTableOverride, Table: biz.TaxTables.Get(x.TaxTableId!.Value).Name, x.Discount, x.CreditLimit,
                x.Notes, x.Active, x.EnteredBy, Currency: biz.CurrencyOf(x.Ref).Mnemonic);
        });
        Assert.Equal(("000005", "Lena Larch", "5 Mill Road", "Dover, NH", "+1 603 555 0100", "lena@larch.example"), (c.Number, c.Name, c.Line1, c.Line2, c.Phone, c.Email));
        Assert.Equal(("Larch warehouse", "9 Dock Street"), (c.Ship, c.ShipLine));
        Assert.Equal("Net 15", c.Terms);
        Assert.Equal(TaxIncluded.Yes, c.TaxIncluded);
        Assert.True(c.TaxTableOverride);
        Assert.Equal("Sales Tax 5%", c.Table);
        Assert.Equal(R("7.5"), c.Discount);
        Assert.Equal(R("5000"), c.CreditLimit);
        Assert.Equal("Prefers e-mail", c.Notes);
        Assert.True(c.Active);
        Assert.Equal("clerk", c.EnteredBy);
        Assert.Equal("USD", c.Currency);
    }

    [Fact]
    public void A_new_customers_defaults_arrive_on_the_lines_of_its_invoice()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<Customers>();
        Click("New customer");
        Fill("Company name", "Larch Studio");
        Fill("Billing terms", "Net 15");
        Fill("Tax included", "Yes, prices include tax");
        Fill("Discount %", "10");
        Click("Save");
        AssertSuccess("Customer saved.");

        ClickRow("Larch Studio");
        Assert.StartsWith("/business/owner/customer/", Url);
        Click("New invoice");

        Assert.StartsWith("/business/document/new?owner=", Url);
        AssertNoErrors();
        Assert.Equal("Net 15", Find("#doc-terms option[selected]").TextContent);
        Click("Add line");
        Assert.Equal("10", ValueOf("Discount, line 1"));
        Assert.Equal("true", ValueOf("Taxable, line 1"));
        Assert.Equal("true", ValueOf("Tax included, line 1"));
        Fill("Account, line 1", Sales);
        Fill("Unit price, line 1", "105");
        // 105 including 5 % tax = 100 net; 10 % discount before tax = 90; tax 4.50
        Assert.Equal("90.00", Totals()["Subtotal"]);
        Assert.Equal("4.50", Totals()["Sales Tax Payable"]);
        Assert.Equal("94.50 USD", Totals()["Total"]);
        AssertNoErrors();
    }

    [Fact]
    public void A_customer_needs_a_name_a_valid_email_and_a_table_for_the_tax_override()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<Customers>();
        int before = Read(book => book.Business().Customers.Count());

        Click("New customer");
        Click("Save");
        Assert.Equal("Enter a name.", FieldError("Company name"));
        AssertDialog("New customer");

        Fill("Company name", "Larch Studio");
        Fill("E-mail", "not an address", nth: 0);
        Click("Save");
        Assert.Null(FieldError("Company name"));
        Assert.Equal("Enter a valid e-mail address.", FieldError("E-mail", nth: 0));

        Fill("E-mail", "lena@larch.example", nth: 0);
        Fill("Tax table override", true);
        Click("Save");
        AssertInlineError("Choose the tax table to use, or turn the tax table override off.");

        Fill("Discount %", "120");
        Assert.Contains(InlineErrors, e => e.Contains("at most 100"));
        Fill("Tax table", "Sales Tax 5%");
        Click("Save");
        AssertDialog("New customer");                       // the rejected discount blocks the save
        AssertInlineError("Discount %");

        Assert.Equal(before, Read(book => book.Business().Customers.Count()));
        Assert.Empty(Toasts);

        Fill("Discount %", "12");
        Click("Save");
        AssertNoDialog();
        AssertSuccess("Customer saved.");
        Assert.Equal(R("12"), Read(book => book.Business().Customers.Single(c => c.Name == "Larch Studio").Discount));
    }

    [Fact]
    public void Creating_a_vendor_stores_it_and_lists_it()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<Vendors>();

        Click("New vendor");
        AssertDialog("New vendor");
        Assert.False(HasField("Discount %"));               // customers only
        Assert.False(HasField("Credit limit"));
        Fill("Company name", "Granite Print Works");
        Fill("Addressee", "Gus Granite");
        Fill("Address line 1", "77 Quarry Road");
        Fill("Phone", "+1 603 555 0177");
        Fill("Billing terms", "Net 30");
        Fill("Notes", "Printing");
        Click("Save");

        AssertNoDialog();
        AssertSuccess("Vendor saved.");
        Fill("Search name", "Granite");
        var row = Assert.Single(TableRows("Vendors"));
        Assert.Equal("000006", Cell("Vendors", row, "Number"));
        Assert.Equal("Granite Print Works", Cell("Vendors", row, "Name"));
        Assert.Equal("Net 30", Cell("Vendors", row, "Terms"));
        Assert.Equal("", Cell("Vendors", row, "We owe"));

        var v = Read(book =>
        {
            var biz = book.Business();
            var x = biz.Vendors.Single(k => k.Name == "Granite Print Works");
            return (x.Number, x.Address.Name, x.Address.Line1, x.Address.Phone, Terms: biz.BillTerms.Get(x.TermsId!.Value).Name, x.Notes, x.Active, x.EnteredBy);
        });
        Assert.Equal(("000006", "Gus Granite", "77 Quarry Road", "+1 603 555 0177", "Net 30", "Printing", true, "clerk"), v);
    }

    [Fact]
    public void Editing_a_customer_from_the_list_changes_it_and_inactive_ones_are_hidden()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<Customers>();

        Click("Edit " + BlueHeron);
        AssertDialog("Edit customer");
        Assert.Equal(BlueHeron, ValueOf("Company name"));
        Fill("Company name", "Blue Heron Freight");
        Fill("Credit limit", "2500");
        Fill("Active", false);
        Click("Save");

        AssertNoDialog();
        AssertSuccess("Customer saved.");
        AssertText("3 active, 1 inactive");
        Assert.DoesNotContain(TableRows("Customers"), r => r.Contains("Blue Heron Freight"));
        Fill("Show inactive", true);
        var row = Assert.Single(TableRows("Customers"), r => r.Contains("Blue Heron Freight"));
        Assert.Equal("Inactive", Cell("Customers", row, "Status"));

        var c = Read(book => { var x = book.Business().Customers.Single(k => k.Number == "000002"); return (x.Name, x.CreditLimit, x.Active, x.ModifiedBy); });
        Assert.Equal(("Blue Heron Freight", R("2500"), false, "clerk"), c);
        AssertNoErrors();
    }

    [Fact]
    public void Cancelling_the_dialog_changes_nothing_and_reopening_starts_clean()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<Customers>();
        long version = Host.Version;

        Click("New customer");
        Fill("Company name", "Never saved");
        Click("Cancel");
        AssertNoDialog();
        Click("New customer");
        Assert.Equal("", ValueOf("Company name"));
        Click("Close dialog");

        AssertNoDialog();
        Assert.Equal(version, Host.Version);
        Assert.Empty(Toasts);
        AssertNoErrors();
    }

    [Fact]
    public void Creating_an_employee_needs_the_name_and_stores_the_card_account()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<Employees>();
        AssertText("No employees yet.");

        Click("New employee");
        AssertDialog("New employee");
        Fill("Username", "erin");
        Click("Save");
        Assert.Equal("Enter a name.", FieldError("Employee name"));

        Fill("Employee name", "Erin Field");
        Fill("Hours per day", "8");
        Fill("Hourly rate", "42.5");
        Fill("Credit-card account", "Liabilities:Credit Card");
        Click("Save");

        AssertNoDialog();
        AssertSuccess("Employee saved.");
        var row = Assert.Single(TableRows("Employees"));
        Assert.Equal("Erin Field", Cell("Employees", row, "Name"));
        Assert.Equal("erin", Cell("Employees", row, "Contact"));
        var e = Read(book =>
        {
            var x = book.Business().Employees.Single();
            return (x.Name, x.Username, x.Workday, x.Rate, Card: book.FindAccount(x.CreditCardAccountId!.Value)!.FullName, x.Number);
        });
        Assert.Equal(("Erin Field", "erin", R("8"), R("42.5"), "Liabilities:Credit Card", "000001"), e);
    }

    [Fact]
    public void The_owner_page_edits_the_customer_adds_a_job_and_invoices_the_job()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<Customers>();
        ClickRow("Cobalt Dental Group");
        var page = Page<OwnerPage>();
        Assert.NotNull(page);
        AssertText("Customer 000003");
        AssertText("Net 30");

        Click("Edit");
        AssertDialog("Edit customer");
        Fill("Discount %", "5");
        Click("Save");
        AssertNoDialog();
        AssertSuccess("Customer saved.");
        AssertText("5 %");

        ClickSelector("#tab-jobs");
        Click("New job");
        AssertDialog("New job");
        Assert.StartsWith("Cobalt Dental Group", Find("#own-owner option[selected]").TextContent);
        Click("Save");
        Assert.Equal("Enter a name.", FieldError("Job name"));
        Fill("Job name", "Clinic refit");
        Fill("Reference", "PO-77");
        Fill("Rate", "135");
        Click("Save");
        AssertNoDialog();
        AssertSuccess("Job saved.");
        var job = Assert.Single(TableRows("Jobs"));
        Assert.Equal("Clinic refit", Cell("Jobs", job, "Job"));
        Assert.Equal("135", Cell("Jobs", job, "Rate"));

        // an invoice for the job: the job's rate is the default unit price and the customer's discount applies
        Click("New invoice");
        Fill("Customer or job", "Job Clinic refit (000001) - Cobalt Dental Group");
        Click("Add line");
        Assert.Equal("135", ValueOf("Unit price, line 1"));
        Assert.Equal("5", ValueOf("Discount, line 1"));
        Fill("Account, line 1", Sales);
        Fill("Quantity, line 1", "2");
        // 270 less 5 % = 256.50, tax 5 % = 12.825 -> 12.83
        Assert.Equal("256.50", Totals()["Subtotal"]);
        Assert.Equal("12.83", Totals()["Sales Tax Payable"]);
        Assert.Equal("269.33 USD", Totals()["Total"]);
        var id = SaveNew();
        AssertText("Cobalt Dental Group / Clinic refit");

        var doc = Read(book =>
        {
            var biz = book.Business();
            var inv = biz.Invoices.Get(id);
            return (inv.Owner!.Type, Job: biz.Jobs.Get(inv.Owner.Id).Name, End: biz.NameOf(biz.EndOwnerOf(inv.Owner)), biz.GetTotals(inv).Total);
        });
        Assert.Equal((OwnerType.Job, "Clinic refit", "Cobalt Dental Group", R("269.33")), doc);
        AssertNoErrors();
    }

    [Fact]
    public void An_unused_owner_can_be_deleted_and_a_used_one_cannot()
    {
        LoadDemoCompany(user: "clerk");
        FreshVendor("Shortlived Supplies");
        RenderPage<Vendors>();

        ClickRow(Paperclip);
        Assert.False(IsEnabled("Delete"));
        AssertText("it can be made inactive but not deleted");

        Navigate("/business/vendors");
        ClickRow("Shortlived Supplies");
        Click("Delete");
        AssertDialog("Delete Shortlived Supplies?");
        Click("Delete");

        AssertSuccess("Deleted.");
        AssertUrl("/business/vendors");
        Assert.DoesNotContain(TableRows("Vendors"), r => r.Contains("Shortlived Supplies"));
        Assert.False(Read(book => book.Business().Vendors.Any(v => v.Name == "Shortlived Supplies")));
    }

    [Fact]
    public void An_auditor_can_look_but_not_change()
    {
        LoadDemoCompany(user: "auditor");
        RenderPage<Customers>();
        long version = Host.Version;

        Assert.False(IsEnabled("New customer"));
        Assert.False(IsEnabled("Edit " + Alder));
        ClickRow(Alder);
        Assert.False(IsEnabled("Edit"));
        Assert.False(IsEnabled("Process payment"));

        var docId = Read(book => { var biz = book.Business(); return biz.Invoices.First(i => i.IsPosted && !biz.IsPaid(i)).Id; });
        Navigate(Biz.DocUrl(docId));
        AssertText("can view documents but not change them");
        Assert.False(IsEnabled("Unpost"));
        Assert.False(IsEnabled("Receive payment"));
        Assert.False(IsEnabled("Write off"));
        Assert.False(IsEnabled("Add line"));

        Assert.Equal(version, Host.Version);
        AssertNoErrors();
    }

    [Fact]
    public void The_customer_list_exports_csv()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<Customers>();

        Click("Export CSV");

        WaitFor(() => Downloads.Count == 1);
        var file = Downloads.Single();
        Assert.Equal("customers.csv", file.FileName);
        var lines = file.Text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("Number,Name,Contact,Phone,E-mail,Terms,Owner,Currency,Balance,Open documents,Active", lines[0]);
        Assert.Equal(5, lines.Length);
        Assert.Contains(lines, l => l.StartsWith("000001,Alder & Finch Architects,"));
        AssertNoErrors();
    }
}
