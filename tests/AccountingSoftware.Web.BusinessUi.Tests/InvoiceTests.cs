using AccountingSoftware.Business;
using AccountingSoftware.Web.BusinessUi.Pages;

namespace AccountingSoftware.Web.BusinessUi.Tests;

/// <summary>The document editor for customer invoices: lines, live totals, save, post, unpost, print, validation.</summary>
public class InvoiceTests : BizUiTest
{
    /// <summary>A second tax table: 2 % to the sales tax account plus a fixed 1.50 per line to Other Income.</summary>
    private void AddHandlingTable() => ExecuteElsewhere(book =>
    {
        book.Business().Save(new TaxTable
        {
            Name = "Handling",
            Entries =
            {
                new TaxTableEntry { AccountId = book.Accounts.Single(a => a.FullName == SalesTax).Id, Type = AmountType.Percent, Amount = 2 },
                new TaxTableEntry { AccountId = book.Accounts.Single(a => a.FullName == "Income:Other Income").Id, Type = AmountType.Value, Amount = R("1.5") },
            },
        });
    });

    private (string Net, string Tax) LineAmounts(int n)
    {
        var row = TableRows("Document lines")[n - 1];
        return (row[^3], row[^2]);
    }

    /// <summary>
    /// Five lines, hand-computed (USD, two decimals; tax is summed unrounded per tax account and rounded once):
    ///  1. 3 x 19.99, 10 % discount before tax, 5 % tax:   net 59.97 - 5.997 = 53.973;        tax 5 % of 53.973 = 2.69865
    ///  2. 2.5 x 120, discount value 25 "same time", 5 %:   net 300 - 25 = 275;                tax 5 % of 300 = 15
    ///  3. 1 x 105 tax included, 5 %:                       net 105 / 1.05 = 100;              tax 5
    ///  4. 7 x 33.33, 5 % discount after tax, 5 %:          net 233.31 - 5 % of 244.9755 = 221.061225; tax 5 % of 233.31 = 11.6655
    ///  5. 4 x 12.50, table Handling (2 % + 1.50 fixed):    net 50;                            tax 1.00 + 1.50 to Other Income
    /// Subtotal 53.97 + 275.00 + 100.00 + 221.06 + 50.00 = 700.03; sales tax 35.36415 -> 35.36; other income 1.50; total 736.89.
    /// </summary>
    private void EnterFiveLines()
    {
        Click("Add line");
        Assert.Equal("true", ValueOf("Taxable, line 1"));                       // defaults of the customer: taxable, book tax table
        Assert.Equal("Sales Tax 5%", Find("[aria-label='Tax table, line 1'] option[selected]").TextContent);
        Fill("Description, line 1", "Site photos");
        Fill("Action, line 1", "Material");
        Fill("Account, line 1", Sales);
        Fill("Quantity, line 1", "3");
        Fill("Unit price, line 1", "19.99");
        Fill("Discount, line 1", "10");
        Assert.Equal(("53.97", "2.70"), LineAmounts(1));
        Assert.Equal("53.97", Totals()["Subtotal"]);
        Assert.Equal("2.70", Totals()["Sales Tax Payable"]);
        Assert.Equal("56.67 USD", Totals()["Total"]);

        Click("Add line");
        Assert.Equal(Sales, ValueOf("Account, line 2"));                        // the account of the line above is carried on
        Fill("Description, line 2", "Consulting hour");
        Fill("Quantity, line 2", "2.5");
        Fill("Unit price, line 2", "120");
        Fill("Discount, line 2", "25");
        Fill("Discount type, line 2", "Value");
        Fill("Discount applied, line 2", "Same time as tax");
        Assert.Equal(("275.00", "15.00"), LineAmounts(2));
        Assert.Equal("328.97", Totals()["Subtotal"]);
        Assert.Equal("17.70", Totals()["Sales Tax Payable"]);
        Assert.Equal("346.67 USD", Totals()["Total"]);

        Click("Add line");
        Fill("Description, line 3", "Travel, tax included");
        Fill("Quantity, line 3", "1");
        Fill("Unit price, line 3", "105");
        Fill("Tax included, line 3", true);
        Assert.Equal(("100.00", "5.00"), LineAmounts(3));
        Assert.Equal("428.97", Totals()["Subtotal"]);
        Assert.Equal("22.70", Totals()["Sales Tax Payable"]);
        Assert.Equal("451.67 USD", Totals()["Total"]);

        Click("Add line");
        Fill("Description, line 4", "Support plan");
        Fill("Quantity, line 4", "7");
        Fill("Unit price, line 4", "33.33");
        Fill("Discount, line 4", "5");
        Fill("Discount applied, line 4", "After tax");
        Assert.Equal(("221.06", "11.67"), LineAmounts(4));
        Assert.Equal("650.03", Totals()["Subtotal"]);
        Assert.Equal("34.36", Totals()["Sales Tax Payable"]);              // 34.36415: the line taxes shown add up to 34.37
        Assert.Equal("684.39 USD", Totals()["Total"]);

        Click("Add line");
        Fill("Description, line 5", "Courier");
        Fill("Quantity, line 5", "4");
        Fill("Unit price, line 5", "12.50");
        Fill("Tax table, line 5", "Handling");
        Assert.Equal(("50.00", "2.50"), LineAmounts(5));
        var totals = Totals();
        Assert.Equal(new[] { "Subtotal", "Sales Tax Payable", "Other Income", "Total" }, totals.Keys);
        Assert.Equal("700.03", totals["Subtotal"]);
        Assert.Equal("35.36", totals["Sales Tax Payable"]);
        Assert.Equal("1.50", totals["Other Income"]);
        Assert.Equal("736.89 USD", totals["Total"]);
    }

    [Fact]
    public void Live_totals_follow_discounts_and_tax_tables_exactly()
    {
        LoadDemoCompany(user: "clerk");
        AddHandlingTable();
        long version = Host.Version;
        NewDocument("customer", Alder);
        Assert.Equal("0.00 USD", Totals()["Total"]);

        EnterFiveLines();

        AssertText("Unsaved changes");
        Assert.Equal(version, Host.Version);                                    // nothing is written before Save

        // changing and removing lines recalculates: without line 2 (275.00 net, 15.00 tax)
        Click("Remove line 2");
        Assert.Equal(4, TableRows("Document lines").Count);
        Assert.Equal("425.03", Totals()["Subtotal"]);
        Assert.Equal("20.36", Totals()["Sales Tax Payable"]);              // 35.36415 - 15 = 20.36415
        Assert.Equal("446.89 USD", Totals()["Total"]);
        // not taxable any more: line 1 (53.973 net) loses its 2.69865 of tax
        Fill("Taxable, line 1", false);
        Assert.Equal(("53.97", ""), LineAmounts(1));
        Assert.Equal("17.67", Totals()["Sales Tax Payable"]);              // 17.6655
        Assert.Equal("444.20 USD", Totals()["Total"]);
        // duplicating line 1 adds 53.973 again: 425.03 + 53.97
        Click("Duplicate line 1");
        Assert.Equal("Site photos", ValueOf("Description, line 2"));
        Assert.Equal("479.00", Totals()["Subtotal"]);
        Assert.Equal("498.17 USD", Totals()["Total"]);
        AssertNoErrors();
    }

    [Fact]
    public void Saving_stores_the_lines_and_posting_creates_the_transaction_and_the_receivable()
    {
        LoadDemoCompany(user: "clerk");
        AddHandlingTable();
        var customer = CustomerRef(Alder);
        var receivableBefore = BalanceOf(Receivable);
        var owedBefore = Read(book => book.Business().GetOwnerBalance(customer));
        int transactionsBefore = Read(book => book.Transactions.Count());
        NewDocument("customer", Alder);
        Fill("Customer reference (PO)", "PO-2231");
        Fill("Notes", "Thank you");
        EnterFiveLines();

        var id = SaveNew();

        AssertText("Unposted");
        AssertNoText("Unsaved changes");
        var saved = Read(book =>
        {
            var biz = book.Business();
            var inv = biz.Invoices.Get(id);
            var l2 = inv.Entries.Single(e => e.Description == "Consulting hour");
            return (inv.IsPosted, inv.BillingId, inv.Notes, inv.EnteredBy, Owner: biz.NameOf(inv.Owner), Lines: inv.Entries.Count,
                biz.GetTotals(inv).Subtotal, biz.GetTotals(inv).Total,
                L2: (l2.Quantity, l2.Price, l2.Discount, l2.DiscountType, l2.DiscountHow, l2.Taxable, l2.TaxIncluded), Terms: biz.BillTerms.Get(inv.TermsId!.Value).Name);
        });
        Assert.False(saved.IsPosted);
        Assert.Equal(("PO-2231", "Thank you", "clerk", Alder, 5), (saved.BillingId, saved.Notes, saved.EnteredBy, saved.Owner, saved.Lines));
        Assert.Equal((R("700.03"), R("736.89")), (saved.Subtotal, saved.Total));
        Assert.Equal((R("2.5"), R("120"), R("25"), AmountType.Value, DiscountHow.SameTime, true, false), saved.L2);
        Assert.Equal("Net 30", saved.Terms);
        Assert.Equal(transactionsBefore, Read(book => book.Transactions.Count()));    // a saved document is not in the ledger
        Assert.Equal(receivableBefore, BalanceOf(Receivable));

        Click("Post...");
        AssertDialog("Post invoice");
        Assert.Equal(Today.ToString("yyyy-MM-dd"), ValueOf("Posting date"));
        Assert.Equal(Today.AddDays(30).ToString("yyyy-MM-dd"), ValueOf("Due date"));  // Net 30
        Assert.Equal(Receivable, ValueOf("Receivable account"));
        AssertText("Total: 736.89 USD");
        Fill("Memo", "March services");
        Click("Post");

        AssertNoDialog();
        AssertSuccess("Document posted.");
        AssertText("Open");
        AssertText("Still open 736.89 USD");
        AssertText("to " + Receivable);
        Assert.Equal("736.89 USD", Totals()["Amount due"]);
        Assert.Equal("0.00", Totals()["Paid or credited"]);
        Assert.False(HasButton("Post..."));                                     // a posted document cannot be posted again
        Assert.False(HasButton("Delete"));
        Assert.True(Field("Quantity, line 1").HasAttribute("disabled"));        // the lines are protected
        Assert.False(IsEnabled("Add line"));

        var posted = Read(book =>
        {
            var biz = book.Business();
            var inv = biz.Invoices.Get(id);
            var txn = biz.GetPostedTransaction(inv)!;
            return (inv.IsPosted, inv.Number, inv.DatePosted, Due: biz.GetDueDate(inv), AmountDue: biz.GetAmountDue(inv), Paid: biz.IsPaid(inv), txn.PostedDate, txn.EnteredBy,
                Balanced: txn.Splits.Aggregate(Rational.Zero, (a, s) => a + s.Value).IsZero, Account: book.FindAccount(inv.PostedAccountId!.Value)!.FullName,
                Lot: biz.GetPostedLot(inv)!.GetBalance(book), TxnId: txn.Id);
        });
        Assert.True(posted.IsPosted);
        Assert.Equal("000104", posted.Number);
        AssertText("Invoice 000104");
        Assert.Equal(((DateOnly?)Today, (DateOnly?)Today.AddDays(30), Today), (posted.DatePosted, posted.Due, posted.PostedDate));
        Assert.Equal(R("736.89"), posted.AmountDue);
        Assert.False(posted.Paid);
        Assert.True(posted.Balanced);
        Assert.Equal(Receivable, posted.Account);
        Assert.Equal(R("736.89"), posted.Lot);
        Assert.Equal("clerk", posted.EnteredBy);
        var splits = SplitsOf(posted.TxnId);
        Assert.Equal(4, splits.Count);
        Assert.Equal(R("736.89"), splits[Receivable]);
        Assert.Equal(R("-700.03"), splits[Sales]);
        Assert.Equal(R("-35.36"), splits[SalesTax]);
        Assert.Equal(R("-1.50"), splits["Income:Other Income"]);
        Assert.Equal(receivableBefore + R("736.89"), BalanceOf(Receivable));
        Assert.Equal(owedBefore + R("736.89"), Read(book => book.Business().GetOwnerBalance(customer)));
        Assert.Equal(transactionsBefore + 1, Read(book => book.Transactions.Count()));

        // the invoice list shows it as open
        Navigate("/business/invoices");
        Fill("Search number", "000104");
        var row = Assert.Single(TableRows("Invoices"));
        Assert.Equal(Alder, Cell("Invoices", row, "Customer"));
        Assert.Equal("736.89", Cell("Invoices", row, "Total"));
        Assert.Equal("736.89", Cell("Invoices", row, "Open"));
        Assert.Equal("Open", Cell("Invoices", row, "Status"));
        Assert.Equal("PO-2231", Cell("Invoices", row, "Reference"));
        AssertNoErrors();
    }

    [Fact]
    public void Posting_makes_one_split_per_line_when_accumulate_is_off()
    {
        LoadDemoCompany(user: "clerk");
        NewDocument("customer", Alder);
        AddLine(1, "Workshop day", Sales, "2", "1500", taxable: false);
        AddLine(2, "Site survey", Sales, "1", "780", taxable: false);
        var id = SaveNew();

        Click("Post...");
        Fill("Accumulate splits", false);
        Click("Post");

        AssertSuccess("Document posted.");
        var amounts = Read(book => book.Business().GetPostedTransaction(book.Business().Invoices.Get(id))!.Splits
            .Select(s => (s.Account!.FullName, s.Amount)).OrderBy(x => x.Amount).ToList());
        Assert.Equal(new[] { (Sales, R("-3000")), (Sales, R("-780")), (Receivable, R("3780")) }, amounts);
    }

    [Fact]
    public void Unposting_removes_the_transaction_and_makes_the_lines_editable_again()
    {
        LoadDemoCompany(user: "clerk");
        var receivableBefore = BalanceOf(Receivable);
        var id = PostedInvoice(Alder, "400");
        var txnId = PostedTransactionId(id);
        Assert.Equal(receivableBefore + 400, BalanceOf(Receivable));

        Click("Unpost");
        AssertDialog("Unpost document");
        Click("Cancel");
        AssertNoDialog();
        Assert.True(DocState(id).Posted);

        Click("Unpost");
        Click("Unpost");                                                        // the dialog's button

        AssertNoDialog();
        AssertSuccess("Document unposted.");
        AssertText("Unposted");
        AssertNoText("Still open");
        Assert.True(HasButton("Post..."));
        Assert.False(HasButton("Unpost"));
        Assert.False(HasButton("Receive payment"));
        Assert.False(Field("Quantity, line 1").HasAttribute("disabled"));
        var state = Read(book =>
        {
            var inv = book.Business().Invoices.Get(id);
            return (inv.IsPosted, inv.PostedTransactionId, inv.DatePosted, Txn: book.FindTransaction(txnId) is null, inv.Number);
        });
        Assert.Equal((false, (Guid?)null, (DateOnly?)null, true), (state.IsPosted, state.PostedTransactionId, state.DatePosted, state.Txn));
        Assert.Equal("000104", state.Number);                                   // the number stays with the document
        Assert.Equal(receivableBefore, BalanceOf(Receivable));

        // change the line and post again
        Fill("Unit price, line 1", "450");
        Assert.Equal("450.00 USD", Totals()["Total"]);
        Post();
        Assert.Equal((true, false, R("450"), R("450")), DocState(id));
        Assert.Equal(receivableBefore + 450, BalanceOf(Receivable));
        Assert.Equal("000104", Read(book => book.Business().Invoices.Get(id).Number));
    }

    [Fact]
    public void A_document_without_lines_cannot_be_posted()
    {
        LoadDemoCompany(user: "clerk");
        int documents = Read(book => book.Business().Invoices.Count());
        NewDocument("customer", Alder);

        Click("Post...");

        AssertNoDialog();
        AssertInlineError("Add at least one line before posting.");
        Assert.Equal(documents, Read(book => book.Business().Invoices.Count()));

        // also for a saved document whose lines were all removed
        AddLine(1, "Workshop day", Sales, "1", "1500");
        var id = SaveNew();
        Click("Remove line 1");
        Click("Post...");
        AssertNoDialog();
        AssertInlineError("Add at least one line before posting.");
        Assert.False(DocState(id).Posted);
        AssertNoErrorPanel();
    }

    [Fact]
    public void A_line_without_account_blocks_posting_but_not_saving()
    {
        LoadDemoCompany(user: "clerk");
        NewDocument("customer", Alder);
        Click("Add line");
        Fill("Description, line 1", "Workshop day");
        Fill("Unit price, line 1", "1500");

        Click("Post...");

        AssertNoDialog();
        AssertInlineError("Every line needs an account before the document can be posted.");
        Assert.Equal("/business/document/new?family=customer", Url);

        var id = SaveNew();                                                     // a draft may be incomplete
        Click("Post...");
        AssertNoDialog();
        AssertInlineError("Every line needs an account before the document can be posted.");
        Assert.False(DocState(id).Posted);

        Fill("Account, line 1", Sales);
        Post();
        Assert.True(DocState(id).Posted);
    }

    [Fact]
    public void Saving_needs_an_owner_a_date_and_valid_numbers()
    {
        LoadDemoCompany(user: "clerk");
        int documents = Read(book => book.Business().Invoices.Count());
        RenderPage<DocumentEditor>("/business/document/new?family=customer");

        Click("Save");
        Assert.Equal("Choose who the document is for.", FieldError("Customer or job"));

        Fill("Customer or job", Alder);
        Fill("Date opened", "");
        Click("Save");
        Assert.Null(FieldError("Customer or job"));
        Assert.Equal("Enter the document date.", FieldError("Date opened"));

        Fill("Date opened", Today);
        Click("Add line");
        Fill("Account, line 1", Sales);
        Fill("Quantity, line 1", "two");
        Click("Save");
        Assert.Contains(InlineErrors, e => e.StartsWith("Line 1: the quantity is not valid"));
        Click("Post...");
        AssertNoDialog();
        Assert.Contains(InlineErrors, e => e.StartsWith("Line 1: the quantity is not valid"));
        Assert.Equal(documents, Read(book => book.Business().Invoices.Count()));
        Assert.Empty(Toasts);

        Fill("Quantity, line 1", "1+1");                                        // arithmetic is allowed
        Assert.Equal("2", ValueOf("Quantity, line 1"));
        Fill("Unit price, line 1", "10");
        SaveNew();
        Assert.Equal(documents + 1, Read(book => book.Business().Invoices.Count()));
    }

    [Fact]
    public void The_post_dialog_validates_dates_and_account()
    {
        LoadDemoCompany(user: "clerk");
        NewDocument("customer", Alder);
        AddLine(1, "Workshop day", Sales, "1", "1500", taxable: false);
        var id = SaveNew();

        Click("Post...");
        Fill("Posting date", "");
        Click("Post");
        Assert.Equal("Enter the posting date.", FieldError("Posting date"));
        AssertDialog("Post invoice");

        Fill("Posting date", Today);
        Fill("Due date", Today.AddDays(-1));
        Click("Post");
        AssertInlineError("The due date is before the posting date.");
        Assert.False(DocState(id).Posted);

        // moving the posting date moves a due date the user did not set
        Fill("Due date", "");
        Fill("Posting date", Today.AddDays(-10));
        Assert.Equal(Today.AddDays(20).ToString("yyyy-MM-dd"), ValueOf("Due date"));
        Click("Post");

        AssertNoDialog();
        AssertSuccess("Document posted.");
        var posted = Read(book => { var biz = book.Business(); var inv = biz.Invoices.Get(id); return (inv.DatePosted, biz.GetDueDate(inv)); });
        Assert.Equal(((DateOnly?)Today.AddDays(-10), (DateOnly?)Today.AddDays(20)), posted);
    }

    [Fact]
    public void Posting_into_the_locked_period_is_refused_with_the_engines_reason()
    {
        LoadDemoCompany(user: "clerk");
        var locked = Read(book => book.Transactions.Min(t => t.PostedDate));    // the first day of the closed year
        NewDocument("customer", Alder);
        AddLine(1, "Workshop day", Sales, "1", "1500", taxable: false);
        var id = SaveNew();
        int transactions = Read(book => book.Transactions.Count());

        Click("Post...");
        Assert.False(HasField("Override the locked period"));                   // approvers only
        Fill("Posting date", locked);
        Click("Post");

        AssertDialog("Post invoice");
        Assert.Contains(InlineErrors, e => e.Contains("The accounting period is closed through"));
        Assert.False(DocState(id).Posted);
        Assert.Equal(transactions, Read(book => book.Transactions.Count()));
        Assert.Equal(0, Read(book => book.Lots.Count(l => book.Business().FindInvoiceForLot(l)?.Id == id)));    // nothing is left behind

        // with a date in the open period the same dialog posts
        Fill("Posting date", Today);
        Click("Post");
        AssertNoDialog();
        Assert.True(DocState(id).Posted);
        AssertNoErrorPanel();
    }

    [Fact]
    public void Two_users_cannot_post_the_same_document_twice()
    {
        LoadDemoCompany(user: "clerk");
        NewDocument("customer", Alder);
        AddLine(1, "Workshop day", Sales, "1", "1500", taxable: false);
        var id = SaveNew();
        Click("Post...");
        AssertDialog("Post invoice");                                           // clerk is about to post

        using (var other = NewCircuit("cashier"))
        {
            other.RenderPage<DocumentEditor>(Biz.DocUrl(id));
            other.Click("Post...");
            other.Click("Post");
            other.AssertSuccess("Document posted.");
        }

        Settle();
        // the clerk's page has followed: the document is posted, the dialog is gone and says why
        AssertNoDialog();
        AssertToast("posted", ToastLevel.Info);
        Assert.False(HasButton("Post..."));
        AssertText("Still open 1,500.00 USD");
        var state = Read(book =>
        {
            var biz = book.Business();
            return (Posting: book.Transactions.Count(t => biz.FindInvoiceForTransaction(t)?.Id == id), Due: biz.GetAmountDue(biz.Invoices.Get(id)));
        });
        Assert.Equal((1, R("1500")), state);
        AssertNoErrors();
    }

    [Fact]
    public void Edits_to_a_document_somebody_else_posted_are_discarded_with_a_warning()
    {
        LoadDemoCompany(user: "clerk");
        NewDocument("customer", Alder);
        AddLine(1, "Workshop day", Sales, "1", "1500", taxable: false);
        var id = SaveNew();
        Fill("Unit price, line 1", "9999");                                     // unsaved edit

        ExecuteElsewhere(book =>
        {
            var biz = book.Business();
            biz.Post(biz.Invoices.Get(id), new PostRequest { PostAccount = book.Accounts.Single(a => a.FullName == Receivable) });
        }, "cashier");

        AssertToast("posted by another user; your unsaved changes were discarded", ToastLevel.Warning);
        Assert.DoesNotContain(FindAll(".badge"), b => b.TextContent.Contains("Unsaved changes"));
        Assert.Equal("1500", ValueOf("Unit price, line 1"));
        Assert.True(Field("Unit price, line 1").HasAttribute("disabled"));
        Assert.Equal("1,500.00 USD", Totals()["Amount due"]);
        Assert.Equal(R("1500"), DocState(id).Total);

        // and unposting elsewhere brings the editable form back
        ExecuteElsewhere(book => { var biz = book.Business(); biz.Unpost(biz.Invoices.Get(id)); }, "cashier");
        AssertToast("unposted by another user", ToastLevel.Info);
        Assert.True(HasButton("Post..."));
        // deleting it elsewhere leaves a clear page
        ExecuteElsewhere(book => { var biz = book.Business(); biz.Delete(biz.Invoices.Get(id)); }, "cashier");
        AssertToast("deleted by another user", ToastLevel.Info);
        AssertText("Document not found");
        AssertNoErrorPanel();
    }

    [Fact]
    public void Unsaved_edits_survive_a_change_by_another_user()
    {
        LoadDemoCompany(user: "clerk");
        NewDocument("customer", Alder);
        AddLine(1, "Workshop day", Sales, "1", "1500", taxable: false);
        var id = SaveNew();
        Fill("Description, line 1", "Workshop day (two trainers)");
        Fill("Unit price, line 1", "1800");

        FreshCustomer("Someone Else Ltd");                                      // another user changes the book

        Assert.Equal("Workshop day (two trainers)", ValueOf("Description, line 1"));
        Assert.Equal("1800", ValueOf("Unit price, line 1"));
        AssertText("Unsaved changes");
        Assert.Contains(OptionsOf("Customer or job"), o => o.StartsWith("Someone Else Ltd"));   // the pick lists follow
        Click("Save");
        AssertSuccess("Document saved.");
        Assert.Equal(R("1800"), DocState(id).Total);
    }

    [Fact]
    public void Deleting_an_unposted_document_removes_it()
    {
        LoadDemoCompany(user: "clerk");
        NewDocument("customer", Alder);
        AddLine(1, "Workshop day", Sales, "1", "1500");
        var id = SaveNew();

        Click("Delete");
        AssertDialog("Delete this document?");
        Click("Cancel");
        AssertNoDialog();
        Assert.True(Read(book => book.Business().Invoices.Find(id) is not null));

        Click("Delete");
        Click("Delete");

        AssertSuccess("Document deleted.");
        AssertUrl("/business/invoices");
        Assert.True(Read(book => book.Business().Invoices.Find(id) is null));
        // the old address now says so instead of failing
        Navigate(Biz.DocUrl(id));
        AssertText("Document not found");
        AssertNoErrorPanel();
    }

    [Fact]
    public void Opening_the_new_document_page_twice_creates_nothing()
    {
        LoadDemoCompany(user: "clerk");
        long version = Host.Version;
        string owner = Uri.EscapeDataString(Biz.Key(CustomerRef(Alder)));

        Prerender<DocumentEditor>("/business/document/new?owner=" + owner);
        RenderPage<DocumentEditor>("/business/document/new?owner=" + owner);

        Assert.Equal(version, Host.Version);
        Assert.Equal("", ValueOf("Number"));
        AssertText("New invoice");
        AssertNoErrors();
    }

    [Fact]
    public void The_print_view_shows_company_customer_lines_and_totals()
    {
        LoadDemoCompany(user: "clerk");
        AddHandlingTable();
        NewDocument("customer", Alder);
        Fill("Customer reference (PO)", "PO-2231");
        Fill("Notes", "Thank you for your business");
        EnterFiveLines();
        var id = SaveNew();

        Click("Print view");                                                    // the draft
        AssertUrl(Biz.PrintUrl(id));
        Page<DocumentPrint>();
        AssertText("Draft - not posted");
        AssertNoText("Amount due");
        Click("Back to the document");
        AssertUrl(Biz.DocUrl(id));
        Post();
        Click("Print view");

        AssertUrl(Biz.PrintUrl(id));
        AssertNoText("Draft - not posted");
        using (Within("article.biz-doc"))
        {
            AssertText("Harbor Lane Consulting Ltd");
            AssertText("12 Harbor Lane");
            AssertText("Portsmouth, NH 03801");
            AssertText("EIN 02-5550142");
            AssertText("Bill to");
            AssertText(Alder);
            AssertText("Portsmouth, NH");
            AssertText("Account 000001");
            AssertText("Number 000104");
            AssertText("Date " + Today.ToString("yyyy-MM-dd"));
            AssertText("Due " + Today.AddDays(30).ToString("yyyy-MM-dd"));
            AssertText("Reference PO-2231");
            AssertText("Terms Payable within 30 days");
            AssertText("Thank you for your business");

            Assert.Equal(new[] { "Date", "Description", "Action", "Quantity", "Unit price", "Discount", "Net", "Tax", "Total" }, TableHeaders("Lines"));
            var lines = TableRows("Lines");
            string today = Today.ToString("yyyy-MM-dd");
            Assert.Equal(new[] { today, "Site photos", "Material", "3", "19.99", "10 %", "53.97", "2.70", "56.67" }, lines[0]);
            Assert.Equal(new[] { today, "Consulting hour", "", "2.5", "120.00", "25.00", "275.00", "15.00", "290.00" }, lines[1]);
            Assert.Equal(new[] { today, "Travel, tax included", "", "1", "105.00", "", "100.00", "5.00", "105.00" }, lines[2]);
            Assert.Equal(new[] { today, "Support plan", "", "7", "33.33", "5 %", "221.06", "11.67", "232.73" }, lines[3]);
            Assert.Equal(new[] { today, "Courier", "", "4", "12.50", "", "50.00", "2.50", "52.50" }, lines[4]);
        }
        var totals = Totals();
        Assert.Equal("700.03", totals["Subtotal"]);
        Assert.Equal("35.36", totals["Sales Tax Payable"]);
        Assert.Equal("1.50", totals["Other Income"]);
        Assert.Equal("736.89 USD", totals["Total"]);
        Assert.Equal("0.00", totals["Paid or credited"]);
        Assert.Equal("736.89 USD", totals["Amount due"]);
        AssertNoErrors();
    }

    [Fact]
    public void Print_view_saves_unsaved_edits_first()
    {
        LoadDemoCompany(user: "clerk");
        NewDocument("customer", Alder);
        AddLine(1, "Workshop day", Sales, "1", "1500", taxable: false);
        var id = SaveNew();
        Fill("Unit price, line 1", "1650");
        Fill("Notes", "Revised price");

        Click("Print view");

        AssertUrl(Biz.PrintUrl(id));
        AssertText("Revised price");
        Assert.Equal("1,650.00 USD", Totals()["Total"]);
        Assert.Equal(R("1650"), DocState(id).Total);
        AssertNoErrors();
    }

    [Fact]
    public void Duplicate_and_copy_as_credit_note_start_new_unsaved_documents()
    {
        LoadDemoCompany(user: "clerk");
        var id = PostedInvoice(Alder, "400", description: "Site survey");
        int documents = Read(book => book.Business().Invoices.Count());

        Click("Duplicate");

        Assert.StartsWith("/business/document/new?copy=", Url);
        AssertText("New invoice");
        AssertText("Unsaved changes");
        Assert.Equal("", ValueOf("Number"));
        Assert.Equal("Site survey", ValueOf("Description, line 1"));
        Assert.Equal("400.00 USD", Totals()["Total"]);
        Assert.Equal(documents, Read(book => book.Business().Invoices.Count()));
        var copyId = SaveNew();
        Assert.NotEqual(id, copyId);
        Assert.Equal((false, false, Rational.Zero, R("400")), DocState(copyId));

        Navigate(Biz.DocUrl(id));
        Click("Copy as credit note");
        AssertText("New credit note");
        Assert.Equal("true", ValueOf("Credit note"));
        var creditId = SaveNew();
        Assert.True(Read(book => book.Business().Invoices.Get(creditId).IsCreditNote));
        AssertNoErrors();
    }

    [Fact]
    public void Changing_the_customer_reapplies_the_defaults_to_untouched_lines()
    {
        LoadDemoCompany(user: "clerk");
        ExecuteElsewhere(book =>
        {
            var biz = book.Business();
            var c = biz.Customers.Single(x => x.Name == BlueHeron);
            c.Discount = 20;
            biz.Save(c);
        });
        NewDocument("customer", Alder);
        AddLine(1, "Workshop day", Sales, "1", "1000");
        Assert.Equal("1,050.00 USD", Totals()["Total"]);
        ClearToasts();

        Fill("Customer or job", BlueHeron);

        Assert.Equal("20", ValueOf("Discount, line 1"));
        AssertToast("1 line was updated with the defaults", ToastLevel.Info);
        Assert.Equal("800.00", Totals()["Subtotal"]);                           // 1000 less 20 %
        Assert.Equal("840.00 USD", Totals()["Total"]);
        AssertNoErrors();
    }
}
