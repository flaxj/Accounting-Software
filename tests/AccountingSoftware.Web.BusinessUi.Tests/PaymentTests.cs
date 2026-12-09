using AccountingSoftware.Business;
using AccountingSoftware.Web.BusinessUi.Pages;

namespace AccountingSoftware.Web.BusinessUi.Tests;

/// <summary>Payments: full and partial payment, pre-payment and its later application, credit notes, write-off, delete and reverse.</summary>
public class PaymentTests : BizUiTest
{
    private const string Customer = "Maple Works";

    private OwnerRef Arrange()
    {
        LoadDemoCompany(user: "cashier");
        FreshCustomer(Customer);
        return CustomerRef(Customer);
    }

    private Rational Owed(OwnerRef owner, bool net = false) => Read(book => book.Business().GetOwnerBalance(owner, includePrePayments: net));

    [Fact]
    public void A_full_payment_settles_the_invoice()
    {
        var owner = Arrange();
        var checking = BalanceOf(Checking);
        var receivable = BalanceOf(Receivable);
        var id = PostedInvoice(Customer, "1250");
        Assert.Equal(receivable + 1250, BalanceOf(Receivable));

        Click("Receive payment");

        AssertDialog("Process payment");
        Assert.StartsWith(Customer, Find("#pay-owner option[selected]").TextContent);
        Assert.Equal(Receivable, ValueOf("Receivable account"));
        Assert.Equal("1250.00", ValueOf("Amount (USD)"));                      // the open amount of the invoice
        Assert.Equal("true", ValueOf("Select Invoice 000104"));
        AssertText("1 selected, balance 1,250.00 USD");
        Fill("Deposit to", Checking);
        Fill("Number", "DEP-1");
        Fill("Memo", "Bank transfer");
        Click("Record payment");

        AssertNoDialog();
        AssertSuccess("Payment recorded.");
        Assert.DoesNotContain(Toasts, t => t.Message.Contains("pre-payment"));
        AssertText("Paid");
        AssertText("Settled");
        AssertText("Paid or credited 1,250.00 USD");
        AssertText("Still open 0.00 USD");
        Assert.Equal("0.00 USD", Totals()["Amount due"]);
        Assert.False(HasButton("Receive payment"));
        Assert.False(HasButton("Write off"));
        var applied = Assert.Single(TableRows("Payments applied"));
        Assert.Equal(Today.ToString("yyyy-MM-dd"), applied[0]);
        Assert.Equal("1,250.00", applied[2]);

        Assert.Equal((true, true, Rational.Zero, R("1250")), DocState(id));
        Assert.Equal(checking + 1250, BalanceOf(Checking));
        Assert.Equal(receivable, BalanceOf(Receivable));
        Assert.Equal(Rational.Zero, Owed(owner));
        var payment = Read(book =>
        {
            var biz = book.Business();
            var t = book.Transactions.Single(x => biz.GetTransactionType(x) == BusinessTransactionType.Payment && x.Splits.Any(s => s.Memo == "Bank transfer"));
            return (t.Num, t.PostedDate, t.EnteredBy, t.Id);
        });
        Assert.Equal(("DEP-1", Today, "cashier"), (payment.Num, payment.PostedDate, payment.EnteredBy));
        var splits = SplitsOf(payment.Id);
        Assert.Equal(R("1250"), splits[Checking]);
        Assert.Equal(R("-1250"), splits[Receivable]);
    }

    [Fact]
    public void A_payment_needs_a_bank_account_and_an_amount()
    {
        Arrange();
        var id = PostedInvoice(Customer, "1250");
        long version = Host.Version;
        Click("Receive payment");

        Click("Record payment");
        Assert.Equal("Choose the bank or cash account.", FieldError("Deposit to"));
        AssertDialog("Process payment");

        Fill("Amount (USD)", "");
        Fill("Deposit to", Checking);
        Click("Offset selected");                                               // without an amount the button offsets
        Assert.Equal("Enter an amount, or select at least two items to offset against each other.", FieldError("Amount (USD)"));

        Fill("Date", "");
        Fill("Amount (USD)", "100");
        Click("Record payment");
        Assert.Equal("Enter the date.", FieldError("Date"));

        Assert.Equal(version, Host.Version);
        Assert.Equal(R("1250"), DocState(id).Due);
        Assert.DoesNotContain(Toasts, t => t.Message.Contains("Payment"));
        Click("Close");
        AssertNoDialog();
        AssertNoErrorPanel();
    }

    [Fact]
    public void A_partial_payment_leaves_the_rest_open_and_a_second_one_settles_it()
    {
        var owner = Arrange();
        var checking = BalanceOf(Checking);
        var id = PostedInvoice(Customer, "1000");

        Click("Receive payment");
        Fill("Amount (USD)", "400");
        AssertText("Partial payment: 600.00 USD of the selection stays open.");
        Fill("Deposit to", Checking);
        Click("Record payment");

        AssertNoDialog();
        AssertSuccess("Payment recorded.");
        AssertText("Open");
        AssertText("Paid or credited 400.00 USD");
        AssertText("Still open 600.00 USD");
        Assert.Equal("400.00", Totals()["Paid or credited"]);
        Assert.Equal("600.00 USD", Totals()["Amount due"]);
        Assert.Equal((true, false, R("600"), R("1000")), DocState(id));
        Assert.Equal(R("600"), Owed(owner));
        Assert.Equal(checking + 400, BalanceOf(Checking));

        // the print view lists the payment
        Click("Print view");
        var payment = Assert.Single(TableRows("Payments and credits"));
        Assert.Equal("400.00", payment[2]);
        Assert.Equal("400.00", Totals()["Paid or credited"]);
        Assert.Equal("600.00 USD", Totals()["Amount due"]);
        Click("Back to the document");

        // the rest
        Click("Receive payment");
        Assert.Equal("600.00", ValueOf("Amount (USD)"));
        Fill("Deposit to", Checking);
        Click("Record payment");

        AssertNoDialog();
        AssertText("Still open 0.00 USD");
        Assert.Equal(2, TableRows("Payments applied").Count);
        Assert.Equal((true, true, Rational.Zero, R("1000")), DocState(id));
        Assert.Equal(Rational.Zero, Owed(owner));
        Assert.Equal(checking + 1000, BalanceOf(Checking));
        AssertNoErrors();
    }

    [Fact]
    public void An_overpayment_settles_the_invoice_and_keeps_the_rest_as_a_pre_payment()
    {
        var owner = Arrange();
        var id = PostedInvoice(Customer, "1000");

        Click("Receive payment");
        Fill("Amount (USD)", "1150");
        AssertText("The amount exceeds the selection: 150.00 USD will stay as a pre-payment.");
        Fill("Deposit to", Checking);
        Click("Record payment");

        AssertNoDialog();
        AssertToast("Payment recorded.", ToastLevel.Success);
        AssertToast("150.00 USD remains as a pre-payment.", ToastLevel.Info);
        Assert.True(DocState(id).Paid);
        Assert.Equal(Rational.Zero, Owed(owner));
        Assert.Equal(R("-150"), Owed(owner, net: true));
        AssertNoErrors();
    }

    [Fact]
    public void A_pre_payment_is_kept_and_later_applied_to_an_invoice()
    {
        var owner = Arrange();
        var checking = BalanceOf(Checking);
        var receivable = BalanceOf(Receivable);
        RenderPage<Payments>();

        Click("Process payment");
        AssertDialog("Process payment");
        AssertText("Choose an owner to see what is open.");
        Fill("Customer, vendor or employee", Customer);
        AssertText("Nothing is open for this owner in this account. A payment will be kept as a pre-payment.");
        Assert.Equal(Receivable, ValueOf("Receivable account"));
        Fill("Amount (USD)", "500");
        AssertText("The whole amount is kept as a pre-payment for later documents.");
        Fill("Deposit to", Checking);
        Fill("Memo", "Deposit for the spring project");
        Click("Record payment");

        AssertNoDialog();
        AssertToast("Payment recorded.", ToastLevel.Success);
        AssertToast("500.00 USD remains as a pre-payment.", ToastLevel.Info);
        Fill("Search owner", Customer);
        var row = Assert.Single(TableRows("Payments"));
        Assert.Equal(Customer, Cell("Payments", row, "Owner"));
        Assert.Equal("Payment", Cell("Payments", row, "Kind"));
        Assert.Equal(Checking, Cell("Payments", row, "Bank / transfer account"));
        Assert.Equal("Pre-payment", Cell("Payments", row, "Applied to"));
        Assert.Equal("500.00", Cell("Payments", row, "Amount"));
        Assert.Equal("500.00", Cell("Payments", row, "Unapplied"));
        Assert.Equal("cashier", Cell("Payments", row, "By"));
        Assert.Equal(checking + 500, BalanceOf(Checking));
        Assert.Equal(receivable - 500, BalanceOf(Receivable));
        Assert.Equal(Rational.Zero, Owed(owner));
        Assert.Equal(R("-500"), Owed(owner, net: true));
        Fill("Show", "With an unapplied rest");
        Assert.Contains(TableRows("Payments"), r => r.Contains(Customer));

        // later: an invoice of 800; the pre-payment is applied with one click
        var id = PostedInvoice(Customer, "800");
        Assert.Equal((true, false, R("800"), R("800")), DocState(id));          // posting alone does not apply it
        ClearToasts();
        Click("Apply pre-payments");

        AssertSuccess("Open pre-payments and credit notes were applied.");
        AssertText("Paid or credited 500.00 USD");
        AssertText("Still open 300.00 USD");
        Assert.Equal((true, false, R("300"), R("800")), DocState(id));
        Assert.Equal(R("300"), Owed(owner));
        Assert.Equal(R("300"), Owed(owner, net: true));                         // nothing is left unapplied
        Assert.Equal(checking + 500, BalanceOf(Checking));                      // no money moved
        Assert.Equal(receivable + 300, BalanceOf(Receivable));

        Navigate("/business/payments");
        Fill("Search owner", Customer);
        row = Assert.Single(TableRows("Payments"), r => Cell("Payments", r, "Kind") == "Payment");
        Assert.Equal("", Cell("Payments", row, "Unapplied"));
        AssertNoErrors();
    }

    [Fact]
    public void Posting_can_apply_an_open_pre_payment_automatically()
    {
        var owner = Arrange();
        ExecuteElsewhere(book => book.Business().ApplyPayment(new PaymentRequest
        {
            Owner = owner, PostAccount = book.Accounts.Single(a => a.FullName == Receivable), TransferAccount = book.Accounts.Single(a => a.FullName == Checking),
            Amount = 200, Date = book.Clock.Today(),
        }));
        NewDocument("customer", Customer);
        AddLine(1, "Consulting", Sales, "1", "700", taxable: false);
        var id = SaveNew();

        Click("Post...");
        Fill("Apply the owner's open pre-payments", true);
        Click("Post");

        AssertSuccess("Document posted.");
        AssertText("Still open 500.00 USD");
        Assert.Equal((true, false, R("500"), R("700")), DocState(id));
        Assert.Equal(R("500"), Owed(owner, net: true));
    }

    [Fact]
    public void A_credit_note_is_posted_and_offset_against_an_invoice()
    {
        var owner = Arrange();
        var receivable = BalanceOf(Receivable);
        var sales = BalanceOf(Sales);
        var checking = BalanceOf(Checking);
        var invoiceId = PostedInvoice(Customer, "500");

        NewDocument("customer", Customer, creditNote: true);
        AssertText("New credit note");
        AddLine(1, "Returned goods", Sales, "1", "200", taxable: false);
        Assert.Equal("200.00 USD", Totals()["Total"]);                          // entered positive
        var creditId = SaveNew();
        Click("Post...");
        AssertDialog("Post credit note");
        Click("Post");
        AssertSuccess("Document posted.");
        Assert.True(HasButton("Pay"));                                          // a customer credit note is paid out, not received
        Assert.False(HasButton("Receive payment"));

        var credit = SplitsOf(PostedTransactionId(creditId));
        Assert.Equal(R("-200"), credit[Receivable]);                            // the ledger sign is reversed
        Assert.Equal(R("200"), credit[Sales]);
        Assert.Equal(receivable + 300, BalanceOf(Receivable));
        Assert.Equal(R("300"), Owed(owner));
        Assert.True(Read(book => book.Business().Invoices.Get(creditId).IsCreditNote));

        // offset: both items selected, no money
        Navigate(Biz.DocUrl(invoiceId));
        Click("Receive payment");
        var candidates = TableRows("Open documents and pre-payments");
        Assert.Equal(2, candidates.Count);
        Assert.Contains(candidates, r => r[1] == "Credit Note" && r[5] == "-200.00");
        Assert.Contains(candidates, r => r[1] == "Invoice" && r[5] == "500.00");
        Fill("Select all", true);
        AssertText("2 selected, balance 300.00 USD");
        Fill("Amount (USD)", "");
        AssertText("No money moves");
        Click("Offset selected");

        AssertNoDialog();
        AssertSuccess("Selected items offset.");
        AssertText("Paid or credited 200.00 USD");
        AssertText("Still open 300.00 USD");
        Assert.Equal((true, false, R("300"), R("500")), DocState(invoiceId));
        Assert.Equal((true, true, Rational.Zero, R("200")), DocState(creditId));
        Assert.Equal(checking, BalanceOf(Checking));
        Assert.Equal(receivable + 300, BalanceOf(Receivable));
        Assert.Equal(sales - 300, BalanceOf(Sales));

        // the credit notes list knows it
        Navigate("/business/credit-notes");
        Fill("Search number", Customer);
        var row = Assert.Single(TableRows("Credit notes"));
        Assert.Equal("Paid", Cell("Credit notes", row, "Status"));
        Assert.Equal("200.00", Cell("Credit notes", row, "Total"));

        // the payments page lists the offset
        Navigate("/business/payments");
        Fill("Show", "Offsets (no money)");
        Fill("Search owner", Customer);
        var offset = Assert.Single(TableRows("Payments"));
        Assert.Equal("Offset", Cell("Payments", offset, "Kind"));
        AssertNoErrors();
    }

    [Fact]
    public void Selecting_invoice_and_credit_note_pays_the_difference()
    {
        var owner = Arrange();
        var checking = BalanceOf(Checking);
        var invoiceId = PostedInvoice(Customer, "500");
        NewDocument("customer", Customer, creditNote: true);
        AddLine(1, "Returned goods", Sales, "1", "200", taxable: false);
        var creditId = SaveNew();
        Post();

        Navigate(Biz.OwnerUrl(owner));
        Click("Process payment");
        Assert.True(Field("Customer, vendor or employee").HasAttribute("disabled"));   // fixed to this customer
        Fill("Select all", true);
        Click("Set amount to the selection");
        Assert.Equal("300.00", ValueOf("Amount (USD)"));
        Fill("Deposit to", Checking);
        Click("Record payment");

        AssertNoDialog();
        AssertSuccess("Payment recorded.");
        Assert.True(DocState(invoiceId).Paid);
        Assert.True(DocState(creditId).Paid);
        Assert.Equal(checking + 300, BalanceOf(Checking));
        Assert.Equal(Rational.Zero, Owed(owner, net: true));
        AssertText("0 overdue, 0 unposted");
    }

    [Fact]
    public void Writing_off_an_invoice_settles_it_against_an_expense_account()
    {
        var owner = Arrange();
        var expense = BalanceOf("Expenses:Miscellaneous");
        var checking = BalanceOf(Checking);
        var id = PostedInvoice(Customer, "75");

        Click("Write off");
        AssertDialog("Write off");
        Assert.Equal("true", ValueOf("Select Invoice 000104"));
        Click("Write off");                                                     // the dialog's button
        Assert.Equal("Choose the account to write off against.", FieldError("Write-off account"));
        Assert.False(DocState(id).Paid);

        Fill("Write-off account", "Expenses:Miscellaneous");
        Fill("Memo", "Uncollectable");
        Click("Write off");

        AssertNoDialog();
        AssertSuccess("1 document written off.");
        AssertText("Paid");
        Assert.Equal((true, true, Rational.Zero, R("75")), DocState(id));
        Assert.Equal(expense + 75, BalanceOf("Expenses:Miscellaneous"));
        Assert.Equal(checking, BalanceOf(Checking));
        Assert.Equal(Rational.Zero, Owed(owner));

        Navigate("/business/payments");
        Fill("Search owner", Customer);
        var row = Assert.Single(TableRows("Payments"));
        Assert.Equal("Write-off", Cell("Payments", row, "Kind"));
        Assert.Equal("Invoice 000104", Cell("Payments", row, "Applied to"));
    }

    [Fact]
    public void Deleting_a_payment_reopens_the_invoice()
    {
        var owner = Arrange();
        var checking = BalanceOf(Checking);
        var id = PostedInvoice(Customer, "640");
        Click("Receive payment");
        RecordPayment();
        Assert.True(DocState(id).Paid);

        Navigate("/business/payments");
        Fill("Search owner", Customer);
        var row = Assert.Single(TableRows("Payments"));
        Assert.Equal("Invoice 000104", Cell("Payments", row, "Applied to"));
        Assert.Equal("640.00", Cell("Payments", row, "Amount"));
        ClickInRow(Customer, "Delete payment");
        AssertDialog("Delete this payment?");
        AssertText("Payment of " + Today.ToString("yyyy-MM-dd") + " for " + Customer);
        Click("Cancel");
        AssertNoDialog();
        Assert.True(DocState(id).Paid);

        ClickInRow(Customer, "Delete payment");
        Click("Delete");

        AssertNoDialog();
        AssertSuccess("Payment deleted; the documents it settled are open again.");
        AssertText("No rows match the filter.");
        Assert.Equal((true, false, R("640"), R("640")), DocState(id));
        Assert.Equal(checking, BalanceOf(Checking));
        Assert.Equal(R("640"), Owed(owner));
    }

    [Fact]
    public void Reversing_a_payment_keeps_the_history_and_reopens_the_amount()
    {
        var owner = Arrange();
        var checking = BalanceOf(Checking);
        var id = PostedInvoice(Customer, "640");
        Click("Receive payment");
        RecordPayment();

        Navigate("/business/payments");
        Fill("Search owner", Customer);
        ClickInRow(Customer, "Reverse payment");
        AssertDialog("Reverse payment");
        Fill("Reversal date", Today.AddDays(-1));
        Click("Reverse");
        AssertInlineError("The reversal cannot be dated before the payment.");
        Fill("Reversal date", "");
        Click("Reverse");
        AssertInlineError("Enter the reversal date.");
        Assert.Equal(checking + 640, BalanceOf(Checking));

        Fill("Reversal date", Today);
        Click("Reverse");

        AssertNoDialog();
        AssertSuccess("Payment reversed; the amount is open again.");
        Assert.Equal(checking, BalanceOf(Checking));
        Assert.Equal(R("640"), Owed(owner, net: true));
        // the original stays listed and cannot be reversed twice; the reversing entry is listed as money paid back
        var rows = TableRows("Payments");
        Assert.Equal(2, rows.Count);
        Assert.Contains(rows, r => Cell("Payments", r, "Amount") == "640.00");
        Assert.Contains(rows, r => Cell("Payments", r, "Amount") == "-640.00");
        Assert.Single(FindAll("button[title='Already reversed'][disabled]"));
        // the amount is open again as an item of the customer that can be paid like any other
        Click("Process payment");
        Fill("Customer, vendor or employee", Customer);
        var open = Assert.Single(TableRows("Open documents and pre-payments"));
        Assert.Equal("640.00", open[5]);
        Fill("Select all", true);
        Click("Set amount to the selection");
        RecordPayment();
        AssertNoDialog();
        Assert.Equal(Rational.Zero, Owed(owner, net: true));
        Assert.Equal(checking + 640, BalanceOf(Checking));
        AssertNoErrors();
    }

    [Fact]
    public void A_refund_pays_a_pre_payment_back()
    {
        var owner = Arrange();
        var checking = BalanceOf(Checking);
        RenderPage<Payments>();
        Click("Process payment");
        Fill("Customer, vendor or employee", Customer);
        RecordPayment("500");
        Assert.Equal(R("-500"), Owed(owner, net: true));

        Click("Process payment");
        Fill("Customer, vendor or employee", Customer);
        var candidate = Assert.Single(TableRows("Open documents and pre-payments"));
        Assert.Equal("-500.00", candidate[5]);
        Fill("Select all", true);
        Click("Set amount to the selection");
        Assert.Equal("refund", ValueOf("Direction"));                           // a negative selection is a refund
        Assert.Equal("500.00", ValueOf("Amount (USD)"));
        Fill("Paid from", Checking);
        Click("Record refund");

        AssertNoDialog();
        AssertSuccess("Refund recorded.");
        Assert.Equal(checking, BalanceOf(Checking));
        Assert.Equal(Rational.Zero, Owed(owner, net: true));
        Fill("Search owner", Customer);
        Assert.Contains(TableRows("Payments"), r => Cell("Payments", r, "Kind") == "Refund" && Cell("Payments", r, "Amount") == "-500.00");
        AssertNoErrors();
    }

    [Fact]
    public void The_dialog_keeps_what_was_typed_when_another_user_changes_the_book()
    {
        Arrange();
        PostedInvoice(Customer, "1000");
        Click("Receive payment");
        Fill("Amount (USD)", "250");
        Fill("Deposit to", Checking);
        Fill("Memo", "First instalment");

        FreshCustomer("Someone Else Ltd");

        AssertDialog("Process payment");
        Assert.Equal("250.00", ValueOf("Amount (USD)"));
        Assert.Equal(Checking, ValueOf("Deposit to"));
        Assert.Equal("First instalment", ValueOf("Memo"));
        Assert.Equal("true", ValueOf("Select Invoice 000104"));
        Click("Record payment");
        AssertSuccess("Payment recorded.");
        AssertText("Still open 750.00 USD");
    }

    [Fact]
    public void The_kind_buttons_tell_assistive_technology_which_one_is_pressed()
    {
        Arrange();
        RenderPage<Payments>();
        Click("Process payment");

        Assert.Equal("true", Find("[aria-label='Kind of entry'] button:nth-child(1)").GetAttribute("aria-pressed"));
        Assert.Equal("false", Find("[aria-label='Kind of entry'] button:nth-child(2)").GetAttribute("aria-pressed"));
        Click("Write-off");
        Assert.Equal("false", Find("[aria-label='Kind of entry'] button:nth-child(1)").GetAttribute("aria-pressed"));
        Assert.Equal("true", Find("[aria-label='Kind of entry'] button:nth-child(2)").GetAttribute("aria-pressed"));
        AssertDialog("Write off");
        AssertNoErrors();
    }
}
