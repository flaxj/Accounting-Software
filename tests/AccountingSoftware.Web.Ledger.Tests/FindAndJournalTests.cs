using AccountingSoftware.Web.Ledger.Pages;

namespace AccountingSoftware.Web.Ledger.Tests;

/// <summary>Find transactions with several criteria; the general journal and the transaction journal (audit trail) filters.</summary>
public class FindAndJournalTests : LedgerTest
{
    private const string Results = "Search results";

    /// <summary>Three transactions of today that only these tests know: two by the clerk, one by the cashier.</summary>
    private void ArrangeZebras(string user = "clerk")
    {
        LoadDemoCompany(user: user);
        Post("Zebra toner", OfficeSupplies, Checking, 60m, user: "clerk");
        Post("Zebra paper", OfficeSupplies, Checking, 250m, user: "clerk");
        Post("Zebra lunch", Meals, PettyCash, 45m, date: Today.AddDays(-2), user: "cashier");
    }

    private int ResultTransactions => FindAll("table[aria-label='" + Results + "'] tbody tr.lg-main").Count;

    private List<string> ResultDescriptions => FindAll("table[aria-label='" + Results + "'] tbody tr.lg-main")
        .Select(r => Norm(r.QuerySelectorAll("td")[2].TextContent)).OrderBy(x => x).ToList();

    // ---------------------------------------------------------------- find

    [Fact]
    public void A_description_search_lists_the_matching_transactions()
    {
        ArrangeZebras();
        RenderPage<Find>();

        Fill("Criterion 1 text", "zebra");
        Click("New search");

        AssertText("in 3 transactions");
        Assert.Equal(new[] { "Zebra lunch", "Zebra paper", "Zebra toner" }, ResultDescriptions);
        AssertNoErrors();
    }

    [Fact]
    public void Several_criteria_must_all_match()
    {
        ArrangeZebras();
        RenderPage<Find>();

        Fill("Criterion 1 text", "zebra");
        Click("Add criterion");
        Fill("Criterion 2 field", "Value (amount)");
        Fill("Criterion 2 comparison", "greater than");
        Fill("Criterion 2 amount", "100");
        Click("New search");

        AssertText("in 1 transactions");
        Assert.Equal(new[] { "Zebra paper" }, ResultDescriptions);

        // a third criterion: the account
        Click("Add criterion");
        Fill("Criterion 3 field", "Account");
        Fill("Criterion 3 add account", Meals);
        Click("New search");
        AssertText("0 splits in 0 transactions");
        AssertText("No transaction matches the search.");

        // any criterion instead of all: the meal joins the big amounts
        Fill("Match all or any criteria", "any criterion");
        Fill("Criterion 2 comparison", "greater than");
        Click("New search");
        var meals = AccountId(Meals);
        int expected = Read(b => b.Transactions.Count(t => !t.IsVoided && (t.Description.Contains("zebra", StringComparison.OrdinalIgnoreCase)
            || t.Splits.Any(s => s.Value.Abs() > (Rational)100 || s.Account?.Id == meals))));
        Assert.True(expected > 3);                                   // the zebras plus every demo transaction above 100 or on Meals
        AssertText("in " + expected + " transactions");
        AssertNoErrors();
    }

    [Fact]
    public void A_date_criterion_and_the_entering_user_narrow_the_search()
    {
        ArrangeZebras();
        RenderPage<Find>();

        Fill("Criterion 1 text", "zebra");
        Click("Add criterion");
        Fill("Criterion 2 field", "Date posted");
        Fill("Criterion 2 comparison", "is on or after");
        Fill("Criterion 2 date", Today);
        Click("New search");
        Assert.Equal(new[] { "Zebra paper", "Zebra toner" }, ResultDescriptions);

        Click("Remove criterion 2");
        Fill("Entered by user", "cashier");
        Click("New search");
        Assert.Equal(new[] { "Zebra lunch" }, ResultDescriptions);
        AssertNoErrors();
    }

    [Fact]
    public void A_search_is_refined_extended_and_reduced_step_by_step()
    {
        ArrangeZebras();
        RenderPage<Find>();
        Assert.False(IsEnabled("Refine current search"));

        Fill("Criterion 1 text", "zebra");
        Click("New search");
        Assert.Equal(3, ResultTransactions);

        Fill("Criterion 1 text", "paper");
        Click("Refine current search");
        Assert.Equal(new[] { "Zebra paper" }, ResultDescriptions);
        AssertText("refined by");

        Fill("Criterion 1 text", "Zebra lunch");
        Click("Add results to current search");
        Assert.Equal(new[] { "Zebra lunch", "Zebra paper" }, ResultDescriptions);

        Fill("Criterion 1 text", "Zebra paper");
        Click("Delete results from current search");
        Assert.Equal(new[] { "Zebra lunch" }, ResultDescriptions);

        Click("Clear");
        Assert.False(Exists("table[aria-label='" + Results + "']"));
        Assert.Equal("", ValueOf("Criterion 1 text"));
        AssertNoErrors();
    }

    [Fact]
    public void An_empty_criterion_is_refused_with_a_message()
    {
        ArrangeZebras();
        RenderPage<Find>();

        Click("New search");

        AssertInlineError("Enter the text to look for in Description.");
        Assert.False(Exists("table[aria-label='" + Results + "']"));

        Fill("Criterion 1 field", "Value (amount)");
        Click("New search");
        AssertInlineError("Enter the amount to compare Value (amount) with.");
        AssertNoErrorPanel();
    }

    [Fact]
    public void The_not_approved_preset_lists_what_waits_for_approval_and_a_result_opens_with_its_actions()
    {
        ArrangeZebras(user: "manager");
        int waiting = Read(b => b.Transactions.Count(t => t.ApprovedBy is null && !t.IsVoided));
        var toner = Read(b => b.Transactions.Single(t => t.Description == "Zebra toner").Id);

        RenderPage<Find>("/ledger/find?approval=no");

        AssertText("in " + waiting + " transactions");
        Assert.Equal("no", ValueOf("Approval"));

        // narrow to the zebras and approve one from the result list
        Fill("Criterion 1 text", "Zebra toner");
        Click("New search");
        Assert.Equal(new[] { "Zebra toner" }, ResultDescriptions);
        Find("table[aria-label='" + Results + "'] tbody tr.lg-main").DoubleClick();
        AssertDialog("Transaction");
        Click("Approve");
        AssertToast("Transaction approved.", ToastLevel.Success);
        Assert.Equal("manager", Read(b => b.FindTransaction(toner)!.ApprovedBy));
        Click("Close dialog");
        AssertNoDialog();
        AssertNoErrors();
    }

    [Fact]
    public void A_search_started_from_a_register_stays_inside_that_account()
    {
        ArrangeZebras();

        RenderPage<Find>("/ledger/find?account=" + AccountId(Checking));
        AssertText("Results are limited to " + Checking);
        Fill("Criterion 1 text", "zebra");
        Click("New search");

        Assert.Equal(new[] { "Zebra paper", "Zebra toner" }, ResultDescriptions);   // the lunch was paid from petty cash
        AssertNoErrors();
    }

    // ---------------------------------------------------------------- general journal

    [Fact]
    public void The_general_journal_is_filtered_by_date_and_status()
    {
        ArrangeZebras();
        var voided = Post("Zebra voided", OfficeSupplies, Checking, 5m);
        ExecuteElsewhere(b => b.FindTransaction(voided)!.Void("test"));
        int all = TransactionCount;
        RenderPage<Journal>();
        AssertText(all + " transactions");

        Fill("From date", Today.AddDays(-2));
        Fill("To date", Today);
        Click("One line");

        AssertText("4 transactions");
        var rows = TableRows("General journal");
        Assert.Equal(4, rows.Count);
        Assert.Equal(new[] { "Zebra lunch", "Zebra paper", "Zebra toner", "Zebra voided" }, rows.Select(r => r[2]).OrderBy(x => x));

        Fill("Status", "Voided");
        Assert.Equal("Zebra voided", Assert.Single(TableRows("General journal"))[2]);
        Fill("Status", "All");

        Fill("To date", Today.AddDays(-1));
        Assert.Equal("Zebra lunch", Assert.Single(TableRows("General journal"))[2]);

        Fill("From date", "");
        Fill("To date", "");
        AssertText(all + " transactions");
        AssertNoErrors();
    }

    [Fact]
    public void The_journal_sort_order_can_be_reversed_and_all_splits_are_shown_on_request()
    {
        ArrangeZebras();
        RenderPage<Journal>();
        Fill("From date", Today.AddDays(-2));
        Click("One line");
        Assert.Equal("Zebra lunch", TableRows("General journal")[0][2]);

        Check("Newest first");
        Assert.NotEqual("Zebra lunch", TableRows("General journal")[0][2]);
        Assert.Equal("Zebra lunch", TableRows("General journal")[^1][2]);

        Fill("Sort", "Description");
        Check("Newest first", false);
        Assert.Equal(new[] { "Zebra lunch", "Zebra paper", "Zebra toner" }, TableRows("General journal").Select(r => r[2]));

        Click("All splits");
        Assert.Equal(3 + 6, TableRows("General journal").Count);     // each transaction line followed by its two splits
        Assert.Contains(TableRows("General journal"), r => r.Any(c => c == Meals));
        AssertNoErrors();
    }

    [Fact]
    public void A_transaction_is_entered_from_the_general_journal()
    {
        LoadDemoCompany(user: "clerk");
        decimal savings = Balance(Savings);
        RenderPage<Journal>();

        Click("New transaction");
        AssertDialog("New transaction");
        Fill("Date", Today);
        Fill("Description", "Journal entry from the journal page");
        Fill("Split 1 account", Savings);
        Fill("Split 1 debit", "300");
        Fill("Split 2 account", "Income:Other Income");
        Fill("Split 2 credit", "300");
        Click("Enter transaction");

        AssertSuccess("Transaction entered.");
        Assert.Equal(savings + 300m, Balance(Savings));
        Click("Close dialog");
        Fill("From date", Today);
        Click("One line");
        Assert.Equal("Journal entry from the journal page", Assert.Single(TableRows("General journal"))[2]);
    }

    // ---------------------------------------------------------------- transaction journal (audit trail)

    [Fact]
    public void The_transaction_journal_is_filtered_by_user_record_operation_and_text()
    {
        ArrangeZebras();
        var toner = Read(b => b.Transactions.Single(t => t.Description == "Zebra toner").Id);
        ExecuteElsewhere(b => b.FindTransaction(toner)!.Approve(), "controller");
        int total = Read(b => b.Journal.Entries.Count);
        int byCashier = Read(b => b.Journal.Entries.Count(e => e.User == "cashier"));
        RenderPage<Trail>();
        AssertText(total + " of " + total + " records");

        Fill("User", "cashier");
        AssertText(byCashier + " of " + total + " records");
        Assert.All(TableRows("Transaction journal"), r => Assert.Equal("cashier", r[2]));

        Fill("Record kind", "Commit (saved state)");
        Fill("Operation or event category", "Create");
        Fill("Filter by text", "Zebra");
        var row = Assert.Single(TableRows("Transaction journal"));
        Assert.Equal(new[] { "cashier", "Commit", "Create" }, new[] { row[2], row[3], row[4] });
        Assert.Contains("Zebra lunch", row[6]);
        Assert.Contains("2 splits", row[7]);

        Fill("User", "controller");
        Fill("Operation or event category", "Approve");
        row = Assert.Single(TableRows("Transaction journal"));
        Assert.Contains("Zebra toner", row[6]);

        // a record opens with its full content
        ClickRow("Zebra toner");
        Assert.StartsWith("Journal record #", DialogTitle);
        AssertText("by controller");
        Assert.Equal(2, TableRows("Split image").Count);
        Click("Close dialog");
        AssertNoDialog();

        Fill("User", "All");
        Fill("Operation or event category", "All");
        Fill("Record kind", "All");
        Fill("Filter by text", "");
        Fill("Recorded from date", Today.AddDays(400));
        AssertText("0 of " + total + " records");
        AssertText("No journal record matches the filters.");
        AssertNoErrors();
    }

    [Fact]
    public void Overrides_only_shows_the_changes_that_broke_the_read_only_protection()
    {
        LoadDemoCompany(user: "manager");
        var id = Post("Old courier bill", OfficeSupplies, Checking, 33m, date: Today.AddDays(-90));
        ExecuteElsewhere(b => b.AutoReadOnlyDays = 30);
        ExecuteElsewhere(b => b.FindTransaction(id)!.Delete(overrideReadOnly: true), "manager");
        int overrides = Read(b => b.Journal.Entries.Count(e => e.OverrodeReadOnly));
        Assert.True(overrides > 0);
        RenderPage<Trail>();

        Check("Overrides only");

        var rows = TableRows("Transaction journal");
        Assert.Equal(overrides, rows.Count);
        Assert.All(rows, r => Assert.Equal("Override", r[8]));
        Assert.Contains(rows, r => r[2] == "manager" && r[6].Contains("Old courier bill"));

        Click("Export (TSV)");
        var tsv = Assert.Single(Downloads);
        Assert.Equal("transaction-journal.tsv", tsv.FileName);
        Assert.Contains("Old courier bill", tsv.Text);
        AssertNoErrors();
    }

    [Fact]
    public void The_journal_of_one_transaction_shows_only_its_records()
    {
        ArrangeZebras();
        var toner = Read(b => b.Transactions.Single(t => t.Description == "Zebra toner").Id);
        int records = Read(b => b.Journal.ForTransaction(toner).Count());

        RenderPage<Trail>("/ledger/trail?txn=" + toner);

        AssertText("Showing the records of one transaction");
        Assert.Equal(records, TableRows("Transaction journal").Count);
        Assert.All(TableRows("Transaction journal"), r => Assert.Contains("Zebra toner", r[6]));
        AssertNoErrors();
    }
}
