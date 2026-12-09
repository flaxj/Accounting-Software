using AccountingSoftware.Business;
using AccountingSoftware.Web.BusinessUi.Pages;

namespace AccountingSoftware.Web.BusinessUi.Tests;

/// <summary>Vendor bills and employee expense vouchers from entry to payment.</summary>
public class BillAndVoucherTests : BizUiTest
{
    private const string Supplies = "Expenses:Office Supplies";
    private const string Travel = "Expenses:Travel and Entertainment:Travel";
    private const string Meals = "Expenses:Travel and Entertainment:Meals";
    private const string Card = "Liabilities:Credit Card";

    [Fact]
    public void A_bill_goes_from_entry_through_posting_to_payment()
    {
        LoadDemoCompany(user: "clerk");
        var vendor = VendorRef(Paperclip);
        var payable = BalanceOf(Payable);
        var supplies = BalanceOf(Supplies);
        var checking = BalanceOf(Checking);
        int bills = Read(book => book.Business().Invoices.Count());

        // from the list
        RenderPage<Bills>();
        Click("New bill");
        AssertUrl("/business/document/new?family=vendor");
        AssertText("New bill");
        Assert.Contains("Expense account", TableHeaders("Document lines"));
        Assert.DoesNotContain("Discount", TableHeaders("Document lines"));       // discounts are for customer documents
        Fill("Vendor or job", Paperclip);
        Assert.Equal("Net 15", Find("#doc-terms option[selected]").TextContent);
        Fill("Their reference", "PC-88123");
        Click("Add line");
        Assert.Equal("false", ValueOf("Taxable, line 1"));                      // no default tax table for vendors
        Fill("Description, line 1", "Toner cartridges");
        Fill("Account, line 1", Supplies);
        Fill("Quantity, line 1", "4");
        Fill("Unit price, line 1", "62.50");
        Click("Add line");
        Fill("Description, line 2", "Copy paper");
        Fill("Quantity, line 2", "10");
        Fill("Unit price, line 2", "4.95");
        Assert.Equal("299.50", Totals()["Subtotal"]);                           // 250.00 + 49.50
        Assert.Equal("299.50 USD", Totals()["Total"]);
        var id = SaveNew();

        AssertText("Unposted");
        Assert.Equal(bills + 1, Read(book => book.Business().Invoices.Count()));
        Assert.Equal(payable, BalanceOf(Payable));

        Click("Post...");
        AssertDialog("Post bill");
        Assert.Equal(Payable, ValueOf("Payable account"));
        Assert.Equal(Today.AddDays(15).ToString("yyyy-MM-dd"), ValueOf("Due date"));
        Click("Post");

        AssertNoDialog();
        AssertSuccess("Document posted.");
        AssertText("Still open 299.50 USD");
        AssertText("to " + Payable);
        var splits = SplitsOf(PostedTransactionId(id));
        Assert.Equal(R("-299.50"), splits[Payable]);
        Assert.Equal(R("299.50"), splits[Supplies]);
        Assert.Equal(2, splits.Count);
        Assert.Equal(supplies + R("299.50"), BalanceOf(Supplies));
        Assert.Equal(R("299.50"), Read(book => book.Business().GetOwnerBalance(vendor)));
        Assert.Equal((true, false, R("299.50"), R("299.50")), DocState(id));
        var number = Read(book => book.Business().Invoices.Get(id).Number);

        // listed as open
        Navigate("/business/bills");
        Click("Open");
        Fill("Search number", "PC-88123");
        var row = Assert.Single(TableRows("Bills"));
        Assert.Equal(number, Cell("Bills", row, "Number"));
        Assert.Equal(Paperclip, Cell("Bills", row, "Vendor"));
        Assert.Equal("299.50", Cell("Bills", row, "Open"));
        Assert.Equal("Open", Cell("Bills", row, "Status"));
        ClickRow("PC-88123");
        AssertUrl(Biz.DocUrl(id));

        // pay by cheque
        Assert.False(HasButton("Receive payment"));
        Click("Pay");
        AssertDialog("Process payment");
        Assert.Equal(Payable, ValueOf("Payable account"));
        Assert.Equal("299.50", ValueOf("Amount (USD)"));
        Assert.Equal(new[] { "Payment made", "Refund received" }, OptionsOf("Direction"));
        Fill("Paid from", Checking);
        Fill("Number", "CHK-9001");
        Click("Record payment");

        AssertNoDialog();
        AssertSuccess("Payment recorded.");
        AssertText("Paid");
        AssertText("Still open 0.00 USD");
        Assert.Equal((true, true, Rational.Zero, R("299.50")), DocState(id));
        Assert.Equal(checking - R("299.50"), BalanceOf(Checking));
        Assert.Equal(payable, BalanceOf(Payable));
        Assert.Equal(Rational.Zero, Read(book => book.Business().GetOwnerBalance(vendor)));

        Navigate("/business/payments");
        Fill("Search owner", "CHK-9001");
        var payment = Assert.Single(TableRows("Payments"));
        Assert.Equal("Payment", Cell("Payments", payment, "Kind"));
        Assert.Equal("-299.50", Cell("Payments", payment, "Amount"));            // money paid is negative
        Assert.Equal("Bill " + number, Cell("Payments", payment, "Applied to"));
        AssertNoErrors();
    }

    [Fact]
    public void A_paid_bill_can_be_unposted_and_the_payment_stays_as_a_credit_with_the_vendor()
    {
        LoadDemoCompany(user: "clerk");
        FreshVendor("Quill & Co");
        var vendor = VendorRef("Quill & Co");
        NewDocument("vendor", "Quill & Co");
        AddLine(1, "Pens", Supplies, "1", "80");
        var id = SaveNew();
        Post();
        Click("Pay");
        RecordPayment(paidFrom: true);
        Assert.True(DocState(id).Paid);

        Click("Unpost");
        AssertText("Payments already applied stay with the owner as a pre-payment.");
        Click("Unpost");

        AssertSuccess("Document unposted.");
        AssertText("Unposted");
        Assert.False(DocState(id).Posted);
        Assert.Equal(Rational.Zero, Read(book => book.Business().GetOwnerBalance(vendor)));
        Assert.Equal(R("-80"), Read(book => book.Business().GetOwnerBalance(vendor, includePrePayments: true)));

        // posting again with "apply pre-payments" settles it with the money already paid
        Click("Post...");
        Fill("Apply the owner's open pre-payments", true);
        Click("Post");
        Assert.Equal((true, true, Rational.Zero, R("80")), DocState(id));
        Assert.Equal(Rational.Zero, Read(book => book.Business().GetOwnerBalance(vendor, includePrePayments: true)));
        AssertNoErrors();
    }

    [Fact]
    public void A_billable_bill_line_is_charged_on_to_the_customers_invoice()
    {
        LoadDemoCompany(user: "clerk");
        NewDocument("vendor", Paperclip);
        AddLine(1, "Plotter paper for Alder", Supplies, "2", "45");
        Fill("Billable, line 1", true);
        Click("Save");
        AssertInlineError("A billable line needs the customer or job it is charged to.");
        Fill("Bill to, line 1", Alder);
        var billId = SaveNew();
        Post();

        NewDocument("customer", Alder);
        AddLine(1, "Consulting hour", Sales, "1", "120", taxable: false);
        var invoiceId = SaveNew();
        Click("Add billable expenses...");
        AssertDialog("Add billable expenses");
        var line = Assert.Single(TableRows("Billable expense lines"));
        Assert.Equal("Plotter paper for Alder", line[3]);
        Assert.Equal("2", line[4]);
        Assert.False(IsEnabled("Add 0 line(s)"));
        Fill("Select Plotter paper for Alder", true);
        Click("Add 1 line(s)");
        AssertInlineError("Choose the income account for the charged lines.");
        Fill("Income account", "Income:Reimbursed Expenses");
        Click("Add 1 line(s)");

        AssertNoDialog();
        AssertSuccess("1 line added.");
        Assert.Equal(2, TableRows("Document lines").Count);
        Assert.Equal("Plotter paper for Alder", ValueOf("Description, line 2"));
        Assert.Equal("45", ValueOf("Unit price, line 2"));
        AssertText("charged on from a bill");
        var state = Read(book =>
        {
            var biz = book.Business();
            var bill = biz.Invoices.Get(billId);
            var inv = biz.Invoices.Get(invoiceId);
            return (To: bill.Entries.Single().ChargedToInvoiceId, From: inv.Entries.Single(e => e.ChargedFromInvoiceId is not null).ChargedFromInvoiceId,
                Left: biz.GetBillableEntries(inv.Owner!).Count);
        });
        Assert.Equal(((Guid?)invoiceId, (Guid?)billId, 0), state);
        AssertNoErrors();
    }

    private void CreateEmployee(string name, string? cardAccount = null)
    {
        RenderPage<Employees>();
        Click("New employee");
        Fill("Employee name", name);
        if (cardAccount is not null) Fill("Credit-card account", cardAccount);
        Click("Save");
        AssertSuccess("Employee saved.");
    }

    [Fact]
    public void An_expense_voucher_goes_from_entry_through_posting_to_reimbursement()
    {
        LoadDemoCompany(user: "clerk");
        CreateEmployee("Erin Field");
        var employee = Read(book => book.Business().Employees.Single().Ref);
        var payable = BalanceOf(Payable);
        var travel = BalanceOf(Travel);
        var meals = BalanceOf(Meals);
        var checking = BalanceOf(Checking);

        ClickRow("Erin Field");
        Click("New expense voucher");
        AssertText("New expense voucher");
        Assert.Contains("Paid by", TableHeaders("Document lines"));
        Assert.StartsWith("Erin Field", Find("#doc-owner option[selected]").TextContent);
        AddLine(1, "Train to Boston", Travel, "1", "84");
        AddLine(2, "Client lunch", Meals, "1", "46.50");
        Assert.Equal("130.50 USD", Totals()["Total"]);
        Assert.Equal("0.00", Totals()["of which paid by card"]);
        var id = SaveNew();
        AssertText("Expense voucher");
        Navigate("/business/vouchers");
        var listed = Assert.Single(TableRows("Expense vouchers"));
        Assert.Equal("Erin Field", Cell("Expense vouchers", listed, "Employee"));
        Assert.Equal("Unposted", Cell("Expense vouchers", listed, "Status"));
        Assert.Equal("130.50", Cell("Expense vouchers", listed, "Total"));
        ClickRow("Erin Field");

        Click("Post...");
        AssertDialog("Post expense voucher");
        Assert.Equal(Payable, ValueOf("Payable account"));
        Click("Post");

        AssertNoDialog();
        AssertSuccess("Document posted.");
        var splits = SplitsOf(PostedTransactionId(id));
        Assert.Equal(R("-130.50"), splits[Payable]);
        Assert.Equal(R("84"), splits[Travel]);
        Assert.Equal(R("46.50"), splits[Meals]);
        Assert.Equal(R("130.50"), Read(book => book.Business().GetOwnerBalance(employee)));
        Assert.Equal(travel + 84, BalanceOf(Travel));
        Assert.Equal(meals + R("46.50"), BalanceOf(Meals));

        // partial reimbursement, then the rest
        Click("Pay");
        Fill("Amount (USD)", "100");
        Fill("Paid from", Checking);
        Click("Record payment");
        AssertText("Still open 30.50 USD");
        Click("Pay");
        Fill("Paid from", Checking);
        Click("Record payment");

        AssertNoDialog();
        AssertText("Paid");
        Assert.Equal((true, true, Rational.Zero, R("130.50")), DocState(id));
        Assert.Equal(checking - R("130.50"), BalanceOf(Checking));
        Assert.Equal(payable, BalanceOf(Payable));
        Assert.Equal(Rational.Zero, Read(book => book.Business().GetOwnerBalance(employee)));
        AssertNoErrors();
    }

    [Fact]
    public void Voucher_lines_paid_by_card_go_to_the_employees_card_account()
    {
        LoadDemoCompany(user: "clerk");
        CreateEmployee("Erin Field", Card);
        var card = BalanceOf(Card);
        NewDocument("employee", "Erin Field");
        AddLine(1, "Hotel", Travel, "1", "60");
        Fill("Paid by, line 1", "Card");
        AddLine(2, "Taxi", Travel, "1", "40");
        Assert.Equal("100.00 USD", Totals()["Total"]);
        Assert.Equal("60.00", Totals()["of which paid by card"]);
        var id = SaveNew();

        Post();

        var splits = SplitsOf(PostedTransactionId(id));
        Assert.Equal(R("100"), splits[Travel]);
        Assert.Equal(R("-60"), splits[Card]);                                   // the company card was charged
        Assert.Equal(R("-40"), splits[Payable]);                                // only the cash line is owed to the employee
        Assert.Equal(R("40"), DocState(id).Due);
        AssertText("Still open 40.00 USD");
        Assert.Equal(card - 60, BalanceOf(Card));
        AssertNoErrors();
    }

    [Fact]
    public void The_bill_list_filters_by_status_and_counts()
    {
        LoadDemoCompany(user: "clerk");
        NewDocument("vendor", Paperclip);
        AddLine(1, "Draft only", Supplies, "1", "10");
        SaveNew();
        var counts = Read(book =>
        {
            var biz = book.Business();
            var bills = biz.Invoices.Where(i => !i.IsCreditNote && i.Owner is { Type: OwnerType.Vendor }).ToList();
            return (All: bills.Count, Draft: bills.Count(b => !b.IsPosted), Paid: bills.Count(b => b.IsPosted && biz.IsPaid(b)));
        });
        Assert.Equal(1, counts.Draft);

        Navigate("/business/bills");

        AssertText("All " + counts.All);
        AssertText("Unposted 1");
        AssertText("Paid " + counts.Paid);
        Click("Unposted");
        Assert.Equal("true", Find("[aria-label='Status filter'] button.active").GetAttribute("aria-pressed"));
        var row = Assert.Single(TableRows("Bills"));
        Assert.Equal("Unposted", Cell("Bills", row, "Status"));
        Click("Paid");
        AssertText("1-50 of " + counts.Paid);
        Click("Export CSV");
        WaitFor(() => Downloads.Count == 1);
        Assert.Equal("bills.csv", Downloads[0].FileName);
        Assert.Equal(counts.Paid + 1, Downloads[0].Text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
        AssertNoErrors();
    }
}
