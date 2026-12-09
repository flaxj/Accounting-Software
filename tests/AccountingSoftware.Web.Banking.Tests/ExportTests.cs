using System.Globalization;
using AccountingSoftware.Web.Banking.Pages;

namespace AccountingSoftware.Web.Banking.Tests;

public class ExportTests : BankingTest
{
    private void SelectAccount(string fullName)
    {
        Fill("Filter rows", fullName);
        var rows = FindAll("table tbody tr").Where(r => r.QuerySelector("td:nth-child(2)")?.TextContent.Trim() == fullName).ToList();
        Assert.Single(rows);
        rows[0].QuerySelector("input[type=checkbox]")!.Change(true);
        Settle();
        Fill("Filter rows", "");
    }

    private static List<string[]> Lines(string csv, char separator = ',') =>
        csv.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r').Split(separator)).ToList();

    [Fact]
    public void The_account_tree_download_lists_every_account()
    {
        LoadDemoCompany(user: "clerk");
        int accounts = Read(book => book.Accounts.Count(a => a.Type != AccountType.Root));
        RenderPage<Export>();
        AssertText($"({accounts} account(s))");

        Click("Download account tree");

        var file = Assert.Single(Downloads);
        Assert.Equal("accounts.csv", file.FileName);
        Assert.Equal("text/csv", file.ContentType);
        var lines = Lines(file.Text);
        Assert.Equal("Type,Full Account Name,Account Name,Account Code,Description,Account Color,Notes,Symbol,Namespace,Hidden,Tax Info,Placeholder", string.Join(",", lines[0]));
        Assert.Equal(accounts + 1, lines.Count);
        Assert.Contains(lines, l => string.Join(",", l) == "BANK,Assets:Current Assets:Checking Account,Checking Account,1010,,,,USD,CURRENCY,F,F,F");
        Assert.Contains(lines, l => l[0] == "ASSET" && l[1] == "Assets" && l[^1] == "T");
        AssertNoErrors();
    }

    [Fact]
    public void Separator_and_quoting_options_apply_to_the_account_tree()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<Export>();
        Fill("Separator", "Semicolon");
        Check("Quote every field");

        Click("Download account tree");

        string text = Downloads.Single().Text;
        Assert.StartsWith("\"Type\";\"Full Account Name\";\"Account Name\"", text);
        Assert.Contains("\"BANK\";\"Assets:Current Assets:Checking Account\";\"Checking Account\";\"1010\"", text);
        AssertNoErrors();
    }

    [Fact]
    public void Transactions_of_a_selected_account_are_exported_one_line_per_split()
    {
        LoadDemoCompany(user: "clerk");
        var expected = Read(book => book.Accounts.Single(a => a.FullName == CreditCard).Splits
            .Select(s => s.Transaction).Distinct().OrderBy(t => t.PostedDate).Select(t => (t.Id, t.PostedDate, t.Description, Splits: t.Splits.Count)).ToList());
        RenderPage<Export>();
        Assert.False(IsEnabled("Download transactions of 0 account(s)"));
        AssertText("Select at least one account.");

        SelectAccount(CreditCard);
        AssertText("1 selected");
        Click("Download transactions of 1 account(s)");

        var file = Assert.Single(Downloads);
        Assert.Equal("transactions.csv", file.FileName);
        var lines = Lines(file.Text);
        Assert.Equal("Date,Transaction ID,Number,Description,Notes,Commodity/Currency,Void Reason,Action,Memo,Full Account Name,Account Name,Amount With Sym,Amount Num.,Value With Sym,Value Num.,Reconcile,Reconcile Date,Rate/Price",
            string.Join(",", lines[0]));
        Assert.Equal(expected.Sum(t => t.Splits) + 1, lines.Count);
        Assert.Equal(expected.Select(t => t.Id.ToString()).ToHashSet(), lines.Skip(1).Select(l => l[1]).ToHashSet());
        var firstTxn = expected[0];
        var own = lines.First(l => l[1] == firstTxn.Id.ToString() && l[9] == CreditCard);
        Assert.Equal(Iso(firstTxn.PostedDate), own[0]);
        Assert.Equal(firstTxn.Description, own[3]);
        Assert.Equal("CURRENCY::USD", own[5]);
        // the splits of every transaction balance in the file
        foreach (var group in lines.Skip(1).GroupBy(l => l[1]))
            Assert.Equal(0m, group.Sum(l => decimal.Parse(l[14], CultureInfo.InvariantCulture)));
        AssertNoErrors();
    }

    [Fact]
    public void The_simple_layout_with_a_date_range_and_another_date_format()
    {
        LoadDemoCompany(user: "clerk");
        var all = Read(book => book.Accounts.Single(a => a.FullName == CreditCard).Splits
            .OrderBy(s => s.Transaction.PostedDate).Select(s => (s.Transaction.PostedDate, s.Transaction.Description, s.Amount)).ToList());
        var from = all[all.Count / 2].PostedDate;
        var to = from.AddMonths(2);
        var expected = all.Where(s => s.PostedDate >= from && s.PostedDate <= to).ToList();
        Assert.NotEmpty(expected);
        RenderPage<Export>();
        SelectAccount(CreditCard);
        Fill("Layout", "One line per transaction (simple)");
        Fill("Date format", "31.12.2026");
        Fill("From", from);
        Fill("To", to);

        Click("Download transactions of 1 account(s)");

        var lines = Lines(Downloads.Single().Text);
        Assert.Equal("Date,Account Name,Number,Description,Full Category Path,Reconcile,Amount With Sym,Amount Num.,Value With Sym,Value Num.,Rate/Price", string.Join(",", lines[0]));
        Assert.Equal(expected.Count, lines.Count - 1);
        Assert.Equal(expected.Select(e => e.PostedDate.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)), lines.Skip(1).Select(l => l[0]));
        Assert.Equal(expected.Select(e => e.Description), lines.Skip(1).Select(l => l[3]));
        Assert.Equal(expected.Select(e => Plain2(e.Amount)), lines.Skip(1).Select(l => l[7]));
        Assert.All(lines.Skip(1), l => Assert.Equal(CreditCard, l[1]));
        AssertNoErrors();
    }

    [Fact]
    public void An_end_date_before_the_start_date_is_refused()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<Export>();
        SelectAccount(CreditCard);
        Fill("From", Today);
        Fill("To", Today.AddDays(-1));

        Click("Download transactions of 1 account(s)");

        Assert.Empty(Downloads);
        Assert.Equal("The end date is before the start date.", FieldError("To"));
        AssertNoErrorPanel();

        Fill("To", Today);
        Assert.Null(FieldError("To"));                          // corrected: the message goes away
        Click("Download transactions of 1 account(s)");
        Assert.Single(Downloads);
        Assert.Null(FieldError("To"));
    }

    [Fact]
    public void Sub_accounts_are_included_on_request_and_select_all_selects_every_account()
    {
        LoadDemoCompany(user: "clerk");
        int utilities = Read(book => book.Accounts.Where(a => a.FullName.StartsWith("Expenses:Utilities:")).Sum(a => a.Splits.Count));
        Assert.True(utilities > 0);
        int total = Read(book => book.Accounts.Count(a => a.Type != AccountType.Root));
        RenderPage<Export>();
        SelectAccount("Expenses:Utilities");

        Click("Download transactions of 1 account(s)");
        Assert.Single(Lines(Downloads[0].Text));                // the placeholder itself has no transactions: header only

        Check("Include the sub-accounts of the selected accounts");
        Click("Download transactions of 1 account(s)");
        var lines = Lines(Downloads[1].Text);
        Assert.Equal(utilities, lines.Skip(1).Count(l => l[9].StartsWith("Expenses:Utilities:")));

        Click("Select all");
        AssertText($"{total} selected");
        Assert.True(HasButton($"Download transactions of {total} account(s)"));
        Click("Select none");
        AssertText("0 selected");
        AssertNoErrors();
    }

    [Fact]
    public void An_exported_file_can_be_imported_again_and_is_recognised()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<Export>();
        SelectAccount("Assets:Current Assets:Prepaid Expenses");
        Click("Download transactions of 1 account(s)");
        string csv = Downloads.Single().Text;
        int transactions = Read(book => book.Transactions.Count);

        Navigate(AreaNav.Import);
        Upload("transactions.csv", csv);

        AssertText("This looks like a transaction export of this application; the built-in preset \"Export Format\" was loaded.");
        AssertNoText("The file cannot be imported yet");
        Click("Continue to review");
        AssertNoErrors();
        // the only transaction of the file exists already: it is matched, not added a second time
        AssertText("To add 0 new transactions");
        Assert.Equal(transactions, Read(book => book.Transactions.Count));
    }
}
