using AccountingSoftware.Business;
using AccountingSoftware.Web.BusinessUi.Pages;

namespace AccountingSoftware.Web.BusinessUi.Tests;

/// <summary>Aging, the due list, statements and the overview after documents were posted through the editor.</summary>
public class AgingAndOverviewTests : BizUiTest
{
    private const string Customer = "Maple Works";

    private IReadOnlyList<string> AgingRow(string name)
    {
        Fill("Search name or number", name);
        return Assert.Single(TableRows("Receivable aging"));
    }

    [Fact]
    public void A_posted_overdue_invoice_lands_in_its_aging_bucket()
    {
        LoadDemoCompany(user: "clerk");
        FreshCustomer(Customer);
        var totalBefore = Read(book => book.Business().GetAging(new AgingOptions { Receivable = true }).AccountTotals.Single().Buckets);
        // posted 75 days ago, due 45 days ago: 45 days overdue
        var overdueId = PostedInvoice(Customer, "900", postDate: Today.AddDays(-75), due: Today.AddDays(-45));
        AssertText("Overdue");
        // posted today, due in 30 days: current
        PostedInvoice(Customer, "300");

        RenderPage<Aging>("/business/aging/receivable");

        AssertText("As of " + Today.ToString("yyyy-MM-dd"));
        var row = AgingRow(Customer);
        Assert.Equal(Customer, Cell("Receivable aging", row, "Customer"));
        Assert.Equal("", Cell("Receivable aging", row, "Pre-payment"));
        Assert.Equal("300.00", Cell("Receivable aging", row, "Current"));
        Assert.Equal("", Cell("Receivable aging", row, "0-30 days"));
        Assert.Equal("900.00", Cell("Receivable aging", row, "31-60 days"));
        Assert.Equal("", Cell("Receivable aging", row, "61-90 days"));
        Assert.Equal("", Cell("Receivable aging", row, "91+ days"));
        Assert.Equal("1,200.00", Cell("Receivable aging", row, "Total"));
        // the account totals moved by the same amounts
        var total = Assert.Single(TableRows("Totals by account"));
        Assert.Equal(Receivable + " (USD)", total[0]);
        Assert.Equal(Money.Format(totalBefore.Current + 300, null), total[2]);
        Assert.Equal(Money.Format(totalBefore.Days31To60 + 900, null), total[4]);
        Assert.Equal(Money.Format(totalBefore.Total + 1200, null), total[7]);

        // aged by posting date the same invoice is 75 days old; the one posted today is 0 days old
        Fill("Age by", "Posting date");
        row = AgingRow(Customer);
        Assert.Equal("", Cell("Receivable aging", row, "31-60 days"));
        Assert.Equal("900.00", Cell("Receivable aging", row, "61-90 days"));
        Assert.Equal("1,200.00", Cell("Receivable aging", row, "Total"));

        // 50 days ago the first invoice was posted but not yet due, and the second did not exist
        Fill("Age by", "Due date");
        Fill("Report date", Today.AddDays(-50));
        AssertText("As of " + Today.AddDays(-50).ToString("yyyy-MM-dd"));
        row = AgingRow(Customer);
        Assert.Equal("900.00", Cell("Receivable aging", row, "Current"));
        Assert.Equal("", Cell("Receivable aging", row, "31-60 days"));
        Assert.Equal("900.00", Cell("Receivable aging", row, "Total"));

        // paying the overdue invoice in part moves the bucket
        Navigate(Biz.DocUrl(overdueId));
        Click("Receive payment");
        RecordPayment("650");
        Navigate("/business/aging/receivable");
        row = AgingRow(Customer);
        Assert.Equal("250.00", Cell("Receivable aging", row, "31-60 days"));
        Assert.Equal("550.00", Cell("Receivable aging", row, "Total"));
        AssertNoErrors();
    }

    [Fact]
    public void A_pre_payment_shows_in_its_own_bucket_and_the_csv_matches_the_table()
    {
        LoadDemoCompany(user: "cashier");
        FreshCustomer(Customer);
        var owner = CustomerRef(Customer);
        RenderPage<Payments>();
        Click("Process payment");
        Fill("Customer, vendor or employee", Customer);
        RecordPayment("120");

        Navigate("/business/aging/receivable");

        var row = AgingRow(Customer);
        Assert.Equal("-120.00", Cell("Receivable aging", row, "Pre-payment"));
        Assert.Equal("-120.00", Cell("Receivable aging", row, "Total"));
        Click("Export CSV");
        WaitFor(() => Downloads.Count == 1);
        Assert.Equal("receivable-aging.csv", Downloads[0].FileName);
        string number = Read(book => book.Business().Customers.Get(owner.Id).Number);
        Assert.Contains(number + "," + Customer + "," + Receivable + ",USD,-120.00,0.00,0.00,0.00,0.00,0.00,-120.00", Downloads[0].Text);

        // the row leads to the customer
        ClickRow(Customer);
        AssertUrl(Biz.OwnerUrl(owner));
        AssertText("Unapplied pre-payments: 120.00");
        AssertNoErrors();
    }

    [Fact]
    public void An_overdue_bill_lands_in_the_payable_aging()
    {
        LoadDemoCompany(user: "clerk");
        FreshVendor("Quill & Co");
        NewDocument("vendor", "Quill & Co");
        AddLine(1, "Pens", "Expenses:Office Supplies", "1", "80");
        SaveNew();
        Post(postDate: Today.AddDays(-20), due: Today.AddDays(-5));
        AssertText("Overdue");

        Navigate("/business/aging/payable");

        AssertText("Payable aging");
        Fill("Search name or number", "Quill");
        var row = Assert.Single(TableRows("Payable aging"));
        Assert.Equal("Quill & Co", Cell("Payable aging", row, "Vendor / employee"));
        Assert.Equal("80.00", Cell("Payable aging", row, "0-30 days"));
        Assert.Equal("80.00", Cell("Payable aging", row, "Total"));

        // going from payable to receivable aging reuses the page: the other report must show
        Navigate("/business/aging/receivable");
        AssertText("Receivable aging");
        Fill("Search name or number", "Quill");
        Assert.Empty(TableRows("Receivable aging"));
        AssertNoErrors();
    }

    [Fact]
    public void The_due_list_offers_the_overdue_invoice_for_payment()
    {
        LoadDemoCompany(user: "cashier");
        FreshCustomer(Customer);
        var id = PostedInvoice(Customer, "900", postDate: Today.AddDays(-75), due: Today.AddDays(-45));

        RenderPage<Due>();

        AssertNoErrors();
        ClickSelector("#tab-receivable");
        var row = Assert.Single(TableRows("Invoices due"), r => r.Contains(Customer));
        Assert.Equal(Today.AddDays(-45).ToString("yyyy-MM-dd"), Cell("Invoices due", row, "Due"));
        Assert.Equal("45 days overdue", Cell("Invoices due", row, "When"));
        Assert.Equal("900.00 USD", Cell("Invoices due", row, "Open"));
        int listed = TableRows("Invoices due").Count;

        ClickInRow(Customer, "Receive");
        AssertDialog("Process payment");
        Assert.Equal("900.00", ValueOf("Amount (USD)"));
        RecordPayment();

        AssertNoDialog();
        AssertSuccess("Payment recorded.");
        Assert.Equal(listed - 1, TableRows("Invoices due").Count);              // settled: no longer due
        Assert.DoesNotContain(TableRows("Invoices due"), r => r.Contains(Customer));
        Assert.True(DocState(id).Paid);

        // a wider window is validated
        Fill("Look ahead (days)", "-4");
        Assert.Equal("Enter a number of days from 0 to 3650.", FieldError("Look ahead (days)"));
        AssertNoErrorPanel();
    }

    [Fact]
    public void The_overview_counts_the_new_overdue_invoice()
    {
        LoadDemoCompany(user: "clerk");
        FreshCustomer(Customer);
        RenderPage<Overview>();
        var before = Read(book => book.Business().GetAging(new AgingOptions { Receivable = true }).AccountTotals.Single().Buckets.Total);
        AssertText(Money.Format(before, null));

        PostedInvoice(Customer, "900", postDate: Today.AddDays(-75), due: Today.AddDays(-45));
        Navigate("/business/overview");

        AssertText(Money.Format(before + 900, null));
        AssertNoErrors();
    }

    [Fact]
    public void The_statement_lists_invoice_and_payment_with_a_running_balance()
    {
        LoadDemoCompany(user: "cashier");
        FreshCustomer(Customer);
        var owner = CustomerRef(Customer);
        var id = PostedInvoice(Customer, "900");
        Click("Receive payment");
        RecordPayment("400");

        Navigate(Biz.OwnerUrl(owner));
        Click("Statement");

        Assert.StartsWith("/business/statements?owner=", Url);
        Page<Statements>();
        AssertNoErrors();
        AssertText(Customer);
        AssertText("900.00");
        AssertText("400.00");
        AssertText("500.00");                                                   // closing balance
    }
}
