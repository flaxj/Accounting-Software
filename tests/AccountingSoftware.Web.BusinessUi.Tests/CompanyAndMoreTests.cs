using AccountingSoftware.Business;
using AccountingSoftware.Web.BusinessUi.Pages;

namespace AccountingSoftware.Web.BusinessUi.Tests;

/// <summary>Company information, preferences and numbering, and further document flows that depend on them.</summary>
public class CompanyAndMoreTests : BizUiTest
{
    [Fact]
    public void Company_information_is_saved_and_printed_on_documents()
    {
        LoadDemoCompany(user: "clerk");
        var docId = Read(book => book.Business().Invoices.First(i => i.IsPosted).Id);
        RenderPage<Company>();
        Assert.Equal("Harbor Lane Consulting Ltd", ValueOf("Company name"));

        Fill("Company name", "Harbor Lane Advisory LLC");
        Fill("Address", "1 New Wharf\nPortsmouth, NH 03801");
        Fill("E-mail", "nobody at nowhere");
        Click("Save company information");
        Assert.Equal("Enter a valid e-mail address.", FieldError("E-mail"));
        Assert.Equal("Harbor Lane Consulting Ltd", Read(book => book.Business().Options.CompanyName));

        Fill("E-mail", "billing@harborlane.example");
        Click("Save company information");

        AssertSuccess("Company information saved.");
        var o = Read(book => { var x = book.Business().Options; return (x.CompanyName, x.CompanyAddress, x.CompanyEmail, x.CompanyPhone); });
        Assert.Equal(("Harbor Lane Advisory LLC", "1 New Wharf\nPortsmouth, NH 03801", "billing@harborlane.example", "+1 603 555 0142"), o);

        Navigate(Biz.PrintUrl(docId));
        AssertText("Harbor Lane Advisory LLC");
        AssertText("1 New Wharf");
        AssertText("billing@harborlane.example");
        AssertNoText("Harbor Lane Consulting Ltd");
        AssertNoErrors();
    }

    [Fact]
    public void Preferences_become_the_defaults_of_new_documents_and_the_post_dialog()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<Company>();

        Fill("Default tax table for vendors", "Sales Tax 5%");
        Fill("Invoice prices include tax", true);
        Fill("Accumulate splits when posting", false);
        Fill("Apply customers' pre-payments", true);
        Fill("Show the bills-due reminder", true);
        Fill("Days in advance for the due reminder", "400");
        Click("Save preferences");

        AssertSuccess("Preferences saved.");
        var p = Read(book =>
        {
            var x = book.Business().Options;
            return (Vendor: x.DefaultVendorTaxTableId is not null, x.InvoiceTaxIncluded, x.AccumulateSplits, x.AutoPayInvoices, x.AutoPayBills, x.NotifyWhenDue, x.DueDaysInAdvance);
        });
        Assert.Equal((true, true, false, true, false, true, 400), p);

        // a bill line is taxable with the vendor default: 100 + 5 %
        NewDocument("vendor", Paperclip);
        AddLine(1, "Paper", "Expenses:Office Supplies", "1", "100");
        Assert.Equal("true", ValueOf("Taxable, line 1"));
        Assert.Equal("105.00 USD", Totals()["Total"]);

        // an invoice line's price includes tax: 105 = 100 + 5
        NewDocument("customer", Alder);
        AddLine(1, "Workshop", Sales, "1", "105");
        Assert.Equal("true", ValueOf("Tax included, line 1"));
        Assert.Equal("100.00", Totals()["Subtotal"]);
        Assert.Equal("105.00 USD", Totals()["Total"]);
        SaveNew();
        Click("Post...");
        Assert.Equal("false", ValueOf("Accumulate splits"));
        Assert.Equal("true", ValueOf("Apply the owner's open pre-payments"));
        Click("Cancel");

        // the reminder appears on the overview
        Navigate("/business/overview");
        AssertText("Reminder: documents are due");
        AssertText("due within 400 days");
        AssertNoErrors();
    }

    [Fact]
    public void A_cleared_number_box_is_reported_instead_of_silently_keeping_the_old_number()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<Company>();
        long version = Host.Version;

        Fill("Days in advance for the due reminder", "");
        Click("Save preferences");
        Assert.Equal("Enter a number of days from 0 to 3650.", FieldError("Days in advance for the due reminder"));

        Fill("Last number used, Vendors", "");
        Click("Save numbering");
        AssertInlineError("Enter the last number used for vendors (0 when none was used yet).");
        Assert.Equal(version, Host.Version);

        Navigate("/business/terms");
        Click("Edit Net 30");
        Fill("Days until due", "");
        Click("Save");
        Assert.Equal("Enter a number of days from 0 to 3650.", FieldError("Days until due"));
        AssertDialog("Edit billing terms");
        Assert.Equal(30, Read(book => book.Business().VisibleBillTerms.Single(t => t.Name == "Net 30").DueDays));
        Assert.Equal(version, Host.Version);
        Assert.Empty(Toasts);
        AssertNoErrorPanel();
    }

    [Fact]
    public void Numbering_sets_the_number_and_format_of_the_next_invoice()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<Company>();
        Assert.Equal("103", ValueOf("Last number used, Invoices and customer credit notes"));

        Fill("Format, Invoices and customer credit notes", "");
        Click("Save numbering");
        AssertInlineError("Every sequence needs a format, for example %.6li.");

        Fill("Last number used, Invoices and customer credit notes", "499");
        Fill("Format, Invoices and customer credit notes", "INV-%05d");
        Click("Save numbering");

        AssertSuccess("Numbering saved.");
        var numbering = TableRows("Number sequences").Single(r => r[0] == "Invoices and customer credit notes");
        Assert.Equal("INV-00500", numbering[3]);

        NewDocument("customer", Alder);
        AddLine(1, "Workshop", Sales, "1", "100");
        var id = SaveNew();
        Assert.Equal("INV-00500", Read(book => book.Business().Invoices.Get(id).Number));
        AssertText("Invoice INV-00500");

        // a number typed by the user wins, and a duplicate is refused
        NewDocument("customer", Alder);
        Fill("Number", "INV-00500");
        AddLine(1, "Workshop", Sales, "1", "100");
        int documents = Read(book => book.Business().Invoices.Count());
        Click("Save");
        Assert.Contains(InlineErrors, e => e.Contains("Another document already has the number INV-00500."));
        Assert.Equal(documents, Read(book => book.Business().Invoices.Count()));
        ClearToasts();
        Fill("Number", "SPECIAL-1");
        var special = SaveNew();
        Assert.Equal("SPECIAL-1", Read(book => book.Business().Invoices.Get(special).Number));
    }

    [Fact]
    public void Check_and_repair_reports_a_clean_demo_book()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<Company>();

        Click("Check and repair business lots");

        AssertText("Nothing needed repair.");
        AssertNoErrors();
    }

    [Fact]
    public void An_auditor_sees_the_settings_read_only()
    {
        LoadDemoCompany(user: "auditor");
        RenderPage<Company>();

        AssertText("can view these settings but not change them");
        Assert.True(Field("Company name").HasAttribute("disabled"));
        Assert.False(IsEnabled("Save company information"));
        Assert.False(IsEnabled("Save preferences"));
        Assert.False(IsEnabled("Save numbering"));
        Assert.False(IsEnabled("Check and repair business lots"));
        AssertNoErrors();
    }

    // ------------------------------------------------------------------ further document flows

    [Fact]
    public void Post_on_a_new_document_saves_it_and_goes_straight_on_to_posting()
    {
        LoadDemoCompany(user: "clerk");
        NewDocument("customer", Alder);
        AddLine(1, "Workshop", Sales, "1", "100", taxable: false);

        Click("Post...");

        var id = DocId;                                                         // saved under its own address ...
        AssertDialog("Post invoice");                                           // ... and the post dialog is open
        AssertToast("Document saved.", ToastLevel.Success);
        Assert.False(DocState(id).Posted);
        Click("Post");
        AssertNoDialog();
        AssertSuccess("Document posted.");
        Assert.Equal((true, false, R("100"), R("100")), DocState(id));
    }

    [Fact]
    public void An_approver_can_post_into_the_locked_period_with_the_override()
    {
        LoadDemoCompany(user: "manager");
        var locked = Read(book => book.Transactions.Min(t => t.PostedDate)).AddDays(40);
        NewDocument("customer", Alder);
        AddLine(1, "Late invoice", Sales, "1", "100", taxable: false);
        var id = SaveNew();

        Click("Post...");
        Fill("Posting date", locked);
        Click("Post");
        Assert.Contains(InlineErrors, e => e.Contains("The accounting period is closed through"));
        Assert.False(DocState(id).Posted);

        Fill("Override the locked period", true);
        Click("Post");

        AssertNoDialog();
        AssertToast("Document posted.", ToastLevel.Success);
        Assert.Equal((DateOnly?)locked, Read(book => book.Business().Invoices.Get(id).DatePosted));
        Assert.Equal(R("100"), SplitsOf(PostedTransactionId(id))[Receivable]);

        // unposting it again needs the override as well
        Click("Unpost");
        Click("Unpost");
        Assert.True(DocState(id).Posted);
        Assert.Contains(InlineErrors, e => e.Contains("locked") || e.Contains("closed"));
        Fill("Override the locked period", true);
        Click("Unpost");
        AssertNoDialog();
        Assert.False(DocState(id).Posted);
        AssertNoErrorPanel();
    }

    [Fact]
    public void An_approver_can_record_a_payment_in_the_locked_period_with_the_override()
    {
        LoadDemoCompany(user: "manager");
        var locked = Read(book => book.Transactions.Min(t => t.PostedDate)).AddDays(40);
        var checking = BalanceOf(Checking);
        var id = PostedInvoice(Alder, "100");

        Click("Receive payment");
        Fill("Date", locked);
        Fill("Deposit to", Checking);
        Click("Record payment");
        AssertDialog("Process payment");
        Assert.Contains(InlineErrors, e => e.Contains("The accounting period is closed through"));
        Assert.Equal(checking, BalanceOf(Checking));

        Fill("Override the locked period", true);
        Click("Record payment");

        AssertNoDialog();
        AssertToast("Payment recorded.", ToastLevel.Success);
        Assert.Equal(checking + 100, BalanceOf(Checking));
        Assert.True(Read(book => book.Transactions.Any(t => t.PostedDate == locked && t.Splits.Any(x => x.Value == R("100") || x.Value == R("-100")))));
    }

    [Fact]
    public void Notes_and_reference_of_a_posted_document_can_still_be_saved()
    {
        LoadDemoCompany(user: "clerk");
        var id = PostedInvoice(Alder, "400");
        Assert.False(IsEnabled("Save notes"));                                  // nothing changed yet

        Fill("Notes", "Customer asked for a copy");
        Fill("Customer reference (PO)", "PO-LATE");
        AssertText("Unsaved changes");
        Click("Save notes");

        AssertSuccess("Document saved.");
        var saved = Read(book => { var inv = book.Business().Invoices.Get(id); return (inv.Notes, inv.BillingId, inv.IsPosted); });
        Assert.Equal(("Customer asked for a copy", "PO-LATE", true), saved);
        Assert.Equal(R("400"), DocState(id).Due);
    }

    [Fact]
    public void A_vendor_credit_note_reduces_what_is_owed_and_is_refunded()
    {
        LoadDemoCompany(user: "clerk");
        FreshVendor("Quill & Co");
        var vendor = VendorRef("Quill & Co");
        var checking = BalanceOf(Checking);
        RenderPage<Bills>();
        Click("New credit note");
        AssertUrl("/business/document/new?family=vendor&credit=true");
        Fill("Vendor or job", "Quill & Co");
        AddLine(1, "Returned pens", "Expenses:Office Supplies", "1", "60");
        var id = SaveNew();
        Post();

        var splits = SplitsOf(PostedTransactionId(id));
        Assert.Equal(R("60"), splits[Payable]);
        Assert.Equal(R("-60"), splits["Expenses:Office Supplies"]);
        Assert.Equal(R("-60"), Read(book => book.Business().GetOwnerBalance(vendor)));

        Click("Receive payment");                                               // the vendor pays the credit back
        Assert.Equal("refund", ValueOf("Direction"));
        Assert.Equal("60.00", ValueOf("Amount (USD)"));
        Fill("Deposit to", Checking);
        Click("Record refund");

        AssertNoDialog();
        AssertSuccess("Refund recorded.");
        Assert.True(DocState(id).Paid);
        Assert.Equal(checking + 60, BalanceOf(Checking));
        Assert.Equal(Rational.Zero, Read(book => book.Business().GetOwnerBalance(vendor)));
    }

    [Fact]
    public void An_existing_bank_transaction_is_turned_into_the_payment()
    {
        LoadDemoCompany(user: "cashier");
        FreshCustomer("Maple Works");
        var checking = BalanceOf(Checking);
        var deposit = Today.AddDays(-3);
        Guid bankLine = Guid.Empty;
        ExecuteElsewhere(book => bankLine = book.Post(deposit, "Incoming transfer MAPLE",
            (book.Accounts.Single(a => a.FullName == Checking), R("350")), (book.Accounts.Single(a => a.FullName == "Income:Other Income"), R("-350"))).Id);
        var other = BalanceOf("Income:Other Income");
        int transactions = Read(book => book.Transactions.Count());
        var id = PostedInvoice("Maple Works", "350");

        Click("Receive payment");
        Assert.False(IsEnabledField("Existing transaction"));                   // needs the bank account first
        Fill("Deposit to", Checking);
        var option = Assert.Single(OptionsOf("Existing transaction"), o => o.Contains("Incoming transfer MAPLE"));
        Fill("Existing transaction", option);
        Assert.Equal(deposit.ToString("yyyy-MM-dd"), ValueOf("Date"));          // date and amount follow the bank line
        Assert.Equal("350.00", ValueOf("Amount (USD)"));
        Click("Record payment");

        AssertNoDialog();
        AssertSuccess("Payment recorded.");
        Assert.True(DocState(id).Paid);
        Assert.Equal(checking + 350, BalanceOf(Checking));                      // the money is not counted twice
        Assert.Equal(transactions + 1, Read(book => book.Transactions.Count())); // only the posting was added
        var splits = SplitsOf(bankLine);
        Assert.Equal(R("350"), splits[Checking]);
        Assert.Equal(R("-350"), splits[Receivable]);
        Assert.False(splits.ContainsKey("Income:Other Income"));
        Assert.Equal(other + 350, BalanceOf("Income:Other Income"));
    }

    private bool IsEnabledField(string label) => !Field(label).HasAttribute("disabled");
}
