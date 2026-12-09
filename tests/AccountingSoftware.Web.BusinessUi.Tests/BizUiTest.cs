using System.Text.RegularExpressions;
using AccountingSoftware.Business;
using AccountingSoftware.Web.BusinessUi;
using AccountingSoftware.Web.BusinessUi.Pages;

namespace AccountingSoftware.Web.BusinessUi.Tests;

/// <summary>Shared steps of the Business area tests: every step goes through the rendered page, like a user.</summary>
public abstract class BizUiTest : UiTestContext
{
    protected const string Sales = "Income:Sales";
    protected const string Checking = "Assets:Current Assets:Checking Account";
    protected const string Receivable = "Assets:Accounts Receivable";
    protected const string Payable = "Liabilities:Accounts Payable";
    protected const string SalesTax = "Liabilities:Sales Tax Payable";
    protected const string Alder = "Alder & Finch Architects";
    protected const string BlueHeron = "Blue Heron Logistics";
    protected const string Paperclip = "Paperclip Office Supply";

    protected BizUiTest() : base(typeof(AreaNav).Assembly) { }

    protected static Rational R(string text) => Rational.Parse(text);

    protected DateOnly Today => Read(book => book.Clock.Today());

    /// <summary>Id of the document whose editor (or print view) is shown, from the URL.</summary>
    protected Guid DocId
    {
        get
        {
            var m = Regex.Match(Url, "^/business/document/([0-9a-f]{32})(/print)?$");
            Assert.True(m.Success, "The URL is not a saved document: " + Url);
            return Guid.Parse(m.Groups[1].Value);
        }
    }

    protected Guid AccountId(string fullName) => Read(book => book.Accounts.Single(a => a.FullName == fullName).Id);
    protected Rational BalanceOf(string fullName) => Read(book => book.Accounts.Single(a => a.FullName == fullName).Balance);

    protected OwnerRef CustomerRef(string name) => Read(book => book.Business().Customers.Single(c => c.Name == name).Ref);
    protected OwnerRef VendorRef(string name) => Read(book => book.Business().Vendors.Single(c => c.Name == name).Ref);

    /// <summary>The rows of the live totals box of the document editor (or of the print view): label -> text.</summary>
    protected Dictionary<string, string> Totals()
    {
        using (Within(".biz-totals"))
            return TableRows().ToDictionary(r => r[0], r => r[1]);
    }

    /// <summary>Opens the editor for a new document of a family ("customer", "vendor", "employee") and chooses the owner.</summary>
    protected void NewDocument(string family, string ownerLabel, bool creditNote = false)
    {
        RenderPage<DocumentEditor>("/business/document/new?family=" + family + (creditNote ? "&credit=true" : ""));
        AssertNoErrors();
        Fill(family == "customer" ? "Customer or job" : family == "vendor" ? "Vendor or job" : "Employee", ownerLabel);
    }

    /// <summary>Adds a line with "Add line" and fills its cells.</summary>
    protected void AddLine(int n, string description, string account, string quantity, string price, bool? taxable = null, string? taxTable = null)
    {
        Click("Add line");
        string line = ", line " + n;
        Fill("Description" + line, description);
        if (ValueOf("Account" + line) != account) Fill("Account" + line, account);   // carried over from the line above otherwise
        Fill("Quantity" + line, quantity);
        Fill("Unit price" + line, price);
        if (taxable is { } t) Fill("Taxable" + line, t);
        if (taxTable is not null) Fill("Tax table" + line, taxTable);
    }

    /// <summary>Saves the new document; the editor moves to the URL of the saved document.</summary>
    protected Guid SaveNew()
    {
        Click("Save");
        AssertSuccess("Document saved.");
        return DocId;
    }

    /// <summary>Opens the post dialog, optionally sets the dates, and posts.</summary>
    protected void Post(DateOnly? postDate = null, DateOnly? due = null)
    {
        Click("Post...");
        Assert.StartsWith("Post ", DialogTitle ?? "(no dialog: " + string.Join(" | ", InlineErrors) + ")");
        if (postDate is { } p) Fill("Posting date", p);
        if (due is { } d) Fill("Due date", d);
        Click("Post");
        AssertNoDialog();
        AssertSuccess("Document posted.");
    }

    /// <summary>A saved and posted customer invoice with one untaxed line, made through the editor. Returns its id.</summary>
    protected Guid PostedInvoice(string customer, string amount, DateOnly? postDate = null, DateOnly? due = null, string description = "Consulting")
    {
        NewDocument("customer", customer);
        AddLine(1, description, Sales, "1", amount, taxable: false);
        var id = SaveNew();
        Post(postDate, due);
        return id;
    }

    /// <summary>Arrangement: a customer without history (terms Net 30, book default tax table), added behind the page.</summary>
    protected string FreshCustomer(string name)
    {
        ExecuteElsewhere(book =>
        {
            var biz = book.Business();
            biz.Save(new Customer { Name = name, TermsId = biz.VisibleBillTerms.Single(t => t.Name == "Net 30").Id, Address = new Address { Name = name, Line1 = "1 Test Street" } });
        });
        return name;
    }

    /// <summary>Arrangement: a vendor without history (terms Net 15).</summary>
    protected string FreshVendor(string name)
    {
        ExecuteElsewhere(book =>
        {
            var biz = book.Business();
            biz.Save(new Vendor { Name = name, TermsId = biz.VisibleBillTerms.Single(t => t.Name == "Net 15").Id, Address = new Address { Name = name } });
        });
        return name;
    }

    /// <summary>Net amount per account of a transaction (debits positive).</summary>
    protected Dictionary<string, Rational> SplitsOf(Guid transactionId) => Read(book =>
        book.FindTransaction(transactionId)!.Splits.GroupBy(s => s.Account!.FullName).ToDictionary(g => g.Key, g => g.Aggregate(Rational.Zero, (a, s) => a + s.Amount)));

    protected Guid PostedTransactionId(Guid docId) => Read(book => book.Business().Invoices.Get(docId).PostedTransactionId!.Value);

    /// <summary>The cell of a table row under a column title.</summary>
    protected string Cell(string caption, IReadOnlyList<string> row, string header)
    {
        var headers = TableHeaders(caption).ToList();
        int i = headers.FindIndex(h => string.Equals(h.TrimEnd(' ', '▲', '▼'), header, StringComparison.OrdinalIgnoreCase));
        Assert.True(i >= 0, $"The table '{caption}' has no column '{header}': {string.Join(" | ", headers)}");
        return row[i];
    }

    /// <summary>In the open payment dialog: chooses the bank account and records the payment.</summary>
    protected void RecordPayment(string? amount = null, string bank = Checking, bool paidFrom = false)
    {
        AssertDialog("Process payment");
        if (amount is not null) Fill("Amount (USD)", amount);
        Fill(paidFrom ? "Paid from" : "Deposit to", bank);
        Click("Record payment");
    }

    protected (bool Posted, bool Paid, Rational Due, Rational Total) DocState(Guid id) => Read(book =>
    {
        var biz = book.Business();
        var inv = biz.Invoices.Get(id);
        return (inv.IsPosted, inv.IsPosted && biz.IsPaid(inv), inv.IsPosted ? biz.GetAmountDue(inv) : Rational.Zero, biz.GetTotals(inv).Total);
    });
}
