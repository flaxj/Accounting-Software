using System.Globalization;
using AccountingSoftware.Scheduling;
using AccountingSoftware.Web.Banking.Pages;
using Bunit;
using BudgetReportPage = AccountingSoftware.Web.Banking.Pages.BudgetReport;

namespace AccountingSoftware.Web.Banking.Tests;

public class BudgetTests : BankingTest
{
    private const string Rent = "Expenses:Rent", Supplies = "Expenses:Office Supplies", Sales = "Income:Sales";
    private const string ReportTable = "Budget, actual and difference per account";

    /// <summary>The demo's financial year: the last complete calendar year, where the actual figures are.</summary>
    private static int Fy => Today.Year - 1;

    private Rational? Cell(string budget, string account, int period) => Read(book =>
        new BudgetService(book).All.Single(b => b.Name == budget).GetValueOrNull(book.Accounts.Single(a => a.FullName == account).Id, period - 1));

    /// <summary>What was really booked on the account in a month of the financial year, as a positive figure.</summary>
    private Rational Actual(string account, int month) => Read(book => book.Accounts.Single(a => a.FullName == account).Splits
        .Where(s => s.Transaction.PostedDate.Year == Fy && s.Transaction.PostedDate.Month == month).Aggregate(Rational.Zero, (sum, s) => sum + s.Amount).Abs());

    /// <summary>Creates a monthly budget for the demo's financial year through the dialog; ends in its editor.</summary>
    private void CreatePlan(string name = "Plan")
    {
        RenderPage<Budgets>();
        Click("New budget");
        Fill("Name", name);
        Fill("First period starts", new DateOnly(Fy, 1, 1));
        Click("Create and open");
        Page<BudgetEditor>();
        ClearToasts();
    }

    /// <summary>The grid shows 40 accounts a page: brings the account into view with the filter when it is not there.</summary>
    private void Show(string account)
    {
        string cell = $"button[aria-label^='{account}, period 1:'], input[aria-label='Amount of {account} in period 1']";
        if (Exists(cell)) return;
        Fill("Filter", "");
        if (!Exists(cell)) Fill("Filter", account.Split(':')[^1]);
    }

    private void SetCell(string account, int period, string amount)
    {
        Show(account);
        Find($"button[aria-label^='{account}, period {period}:']").Click();
        Fill($"Amount of {account} in period {period}", amount);
    }

    private string CellText(string account, int period)
    {
        Show(account);
        return CellLabel(account, period);
    }

    private string CellLabel(string account, int period) =>
        Find($"button[aria-label^='{account}, period {period}:']").GetAttribute("aria-label")!.Split(": ", 2)[1];

    [Fact]
    public void A_budget_is_created_and_its_cells_are_edited()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<Budgets>();

        Click("New budget");
        AssertDialog("New budget");
        Assert.Equal($"Budget {Today.Year}", ValueOf("Name"));
        Assert.Equal("12", ValueOf("Number of periods"));
        Fill("Name", "");
        Click("Create and open");
        Assert.Equal("Enter a name.", FieldError("Name"));
        Fill("Name", "Plan");
        Fill("Description", "Cost plan");
        Fill("First period starts", new DateOnly(Fy, 1, 1));
        Click("Create and open");

        AssertNoDialog();
        AssertSuccess("Budget created.");
        Page<BudgetEditor>();
        Guid id = Read(book => new BudgetService(book).All.Single(b => b.Name == "Plan").Id);
        AssertUrl($"{AreaNav.Budgets}/{id}");
        AssertText($"12 period(s), Monthly: 1, {Fy}-01-01 to {Fy}-12-31");
        Assert.Equal("empty", CellText(Rent, 1));

        // ---- type amounts
        SetCell(Rent, 1, "1500");
        SetCell(Rent, 2, "1600.50");
        SetCell(Sales, 1, "20000");
        AssertNoErrors();
        Assert.Equal("1,500.00", CellText(Rent, 1));
        Assert.Equal("1,600.50", CellText(Rent, 2));
        Assert.Equal(new Rational(1500), Cell("Plan", Rent, 1));
        Assert.Equal(Rational.Parse("1600.50"), Cell("Plan", Rent, 2));
        Assert.Equal("1,500.00", CellText("Expenses", 1));     // rolled up into the parent
        AssertText("Income 20,000.00 USD");
        AssertText("Remaining to budget 16,899.50 USD");       // 20,000 less 3,100.50
        AssertText($"Period 1: {Fy}-01-01 to {Fy}-01-31. Actual so far: {Money2(Actual(Sales, 1))} USD.");

        // ---- something that is no amount changes nothing
        SetCell(Rent, 3, "plenty");
        AssertInlineError("'plenty' is not a number.");
        Assert.Null(Cell("Plan", Rent, 3));

        // ---- a note and clearing
        SetCell(Rent, 2, "1600");
        Fill("Note", "Lease renewal in February");
        Click("Save note");
        AssertToast("Note saved.");
        Assert.Equal("Lease renewal in February", Read(book =>
            new BudgetService(book).Find(id)!.GetNote(book.Accounts.Single(a => a.FullName == Rent).Id, 1)));
        Click("Clear amount");
        Assert.Null(Cell("Plan", Rent, 2));
        Assert.Equal("empty", CellText(Rent, 2));
        SetCell(Rent, 1, "");                                   // an empty amount clears as well
        Assert.Null(Cell("Plan", Rent, 1));
        AssertText("Remaining to budget 20,000.00 USD");

        // ---- the list shows the new budget
        Navigate(AreaNav.Budgets);
        var row = TableRows("Budgets").Single(r => r[0] == "Plan");
        Assert.Equal(new[] { "Cost plan", "12 x Monthly: 1", $"{Fy}-01-01", $"{Fy}-12-31" }, row.Skip(1).Take(4));
    }

    [Fact]
    public void Ticked_accounts_are_estimated_from_history()
    {
        LoadDemoCompany(user: "clerk");
        CreatePlan();
        Assert.False(IsEnabled("Estimate from history"));
        SetCell(Sales, 4, "111");

        Fill("Filter", "");
        Check($"Tick {Rent}");
        Check($"Tick {Supplies}");
        AssertText("2 account(s) ticked");
        Click("Estimate from history");
        AssertDialog("Estimate from history");
        AssertText("Fills the 2 ticked account(s) from what really happened");
        Fill("History starts", "");
        Click("Estimate");
        AssertInlineError("Enter the start of the history.");
        Fill("History starts", new DateOnly(Fy, 1, 1));
        Fill("Significant figures", "3");
        Click("Estimate");

        AssertNoDialog();
        AssertSuccess("2 account(s) estimated from history.");
        for (int month = 1; month <= 12; month++)
        {
            Assert.Equal(Actual(Rent, month), Cell("Plan", Rent, month));
            // rounded to three leading digits: within half a percent of what happened
            var estimate = Cell("Plan", Supplies, month)!.Value;
            var actual = Actual(Supplies, month);
            Assert.True((estimate - actual).Abs() <= actual * Rational.Parse("0.005"), $"month {month}: {estimate} against {actual}");
        }
        Assert.Equal(Money2(Actual(Rent, 6)), CellText(Rent, 6));
        Assert.Equal(new Rational(-111), Cell("Plan", Sales, 4));               // other accounts are left alone (income is stored as a credit)
        Assert.Equal("111.00", CellText(Sales, 4));

        // ---- the average of the whole history gives every period the same amount
        Click("Estimate from history");
        Fill("History starts", new DateOnly(Fy, 1, 1));
        Check("Use the average of the whole history for every period");
        Click("Estimate");
        AssertNoDialog();
        var supplies = Enumerable.Range(1, 12).Select(m => Cell("Plan", Supplies, m)).Distinct().ToList();
        Assert.Single(supplies);
        Assert.True(supplies[0]!.Value.IsPositive);
        AssertNoErrors();
    }

    [Fact]
    public void All_periods_of_the_ticked_accounts_are_changed_at_once()
    {
        LoadDemoCompany(user: "clerk");
        CreatePlan();
        Assert.False(IsEnabled("All periods..."));
        Check($"Tick {Rent}");

        Click("All periods...");
        AssertDialog("Change all periods");
        Click("Apply");
        AssertInlineError("Enter a number.");
        Fill("Amount", "2500");
        Click("Apply");
        AssertNoDialog();
        AssertSuccess("All periods changed.");
        Assert.All(Enumerable.Range(1, 12), m => Assert.Equal(new Rational(2500), Cell("Plan", Rent, m)));
        AssertText("Expenses -30,000.00 USD");

        Click("All periods...");
        Fill("Action", "Multiply every period by the factor");
        Fill("Factor", "1.1");
        Click("Apply");
        Assert.All(Enumerable.Range(1, 12), m => Assert.Equal(new Rational(2750), Cell("Plan", Rent, m)));

        Click("All periods...");
        Fill("Action", "Add the amount to every period");
        Fill("Amount", "-50");
        Click("Apply");
        Assert.Equal("2,700.00", CellText(Rent, 12));

        Click("All periods...");
        Fill("Action", "Clear every period");
        Click("Apply");
        Assert.All(Enumerable.Range(1, 12), m => Assert.Null(Cell("Plan", Rent, m)));
        AssertNoErrors();
    }

    [Fact]
    public void Budget_vs_actual_compares_the_plan_with_the_books()
    {
        LoadDemoCompany(user: "clerk");
        CreatePlan();
        SetCell(Rent, 1, "1500");
        SetCell(Rent, 2, "3000");
        SetCell(Sales, 1, "20000");
        Rational rent = Actual(Rent, 1), sales = Actual(Sales, 1);
        Rational rentYear = Enumerable.Range(1, 12).Aggregate(Rational.Zero, (sum, m) => sum + Actual(Rent, m));

        Click("Budget vs actual");
        Page<BudgetReportPage>();
        AssertNoErrors();
        AssertText("Budget vs actual: Plan");
        Click("Whole budget");
        Assert.Equal(("0", "11"), (ValueOf("From period"), ValueOf("To period")));

        // budget, actual, difference for the first periods, then the total of the selected periods
        var row = TableRows(ReportTable).Single(r => r[0] == "Rent");
        Assert.Equal(new[] { "1,500.00", Money2(rent), Money2(new Rational(1500) - rent) }, row.Skip(1).Take(3));
        Assert.Equal(new[] { "3,000.00", Money2(rent), Money2(new Rational(3000) - rent) }, row.Skip(4).Take(3));
        Assert.Equal(new[] { "4,500.00", Money2(rentYear), Money2(new Rational(4500) - rentYear) }, row.TakeLast(3));
        row = TableRows(ReportTable).Single(r => r[0] == "Sales");
        Assert.Equal(new[] { "20,000.00", Money2(sales), Money2(new Rational(20000) - sales) }, row.Skip(1).Take(3));

        // ---- a single period
        Fill("From period", $"2: {Fy}-02-01");
        Fill("To period", $"2: {Fy}-02-28");
        row = TableRows(ReportTable).Single(r => r[0] == "Rent");
        Assert.Equal(new[] { "3,000.00", Money2(rent), Money2(new Rational(3000) - rent), "3,000.00", Money2(rent), Money2(new Rational(3000) - rent) }, row.Skip(1));

        // ---- accumulated
        Click("Whole budget");
        Check("Accumulate");
        row = TableRows(ReportTable).Single(r => r[0] == "Rent");
        Assert.Equal(new[] { "4,500.00", Money2(rent + rent), Money2(new Rational(4500) - rent - rent) }, row.Skip(4).Take(3));
        Check("Accumulate", false);

        // ---- rows without budget and without actual can be shown
        int rows = TableRows(ReportTable).Count;
        Check("Hide empty rows", false);
        Assert.True(TableRows(ReportTable).Count > rows);
        Check("Hide empty rows");

        // ---- the CSV has every period
        Click("Download CSV");
        var csv = Downloads[^1];
        Assert.Equal("budget-vs-actual.csv", csv.FileName);
        string[] lines = csv.Text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.StartsWith($"Account,Budget {Fy}-01-31,Actual {Fy}-01-31,Difference {Fy}-01-31,Budget {Fy}-02-28,", lines[0]);
        Assert.EndsWith(",Budget total,Actual total,Difference total", lines[0]);
        string[] rentLine = lines.Single(l => l.StartsWith(Rent + ",")).Split(',');
        Assert.Equal(1 + 13 * 3, rentLine.Length);
        Assert.Equal(new[] { "1500.00", Plain2(rent), Plain2(new Rational(1500) - rent), "3000.00", Plain2(rent), Plain2(new Rational(3000) - rent), "", Plain2(rent), Plain2(-rent) }, rentLine.Skip(1).Take(9));
        Assert.Equal(new[] { "4500.00", Plain2(rentYear), Plain2(new Rational(4500) - rentYear) }, rentLine.TakeLast(3));

        Click("Edit budget");
        Page<BudgetEditor>();
        AssertNoErrors();
    }

    [Fact]
    public void The_demo_budget_report_opens_from_the_list()
    {
        LoadDemoCompany(user: "manager");
        string name = $"Budget {Fy}";
        RenderPage<Budgets>();
        Assert.Contains("default", TableRows("Budgets").Single()[0]);

        ClickInRow(name, "Budget vs actual");

        Page<BudgetReportPage>();
        AssertNoErrors();
        AssertText($"Budget vs actual: {name}");
        var budgeted = Read(book =>
        {
            var service = new BudgetService(book);
            var budget = service.All.Single();
            var account = book.Accounts.First(a => budget.AccountIds.Contains(a.Id) && a.Children.Count == 0 && budget.IsValueSet(a.Id, 0));
            return (account.Name, Value: service.GetDisplayValue(budget, account, 0));
        });
        Click("Whole budget");
        Assert.Equal(Money2(budgeted.Value), TableRows(ReportTable).First(r => r[0] == budgeted.Name)[1]);
    }

    [Fact]
    public void Budgets_are_copied_made_default_and_deleted()
    {
        LoadDemoCompany(user: "clerk");
        string demo = $"Budget {Fy}";
        RenderPage<Budgets>();

        ClickInRow(demo, "Copy");
        AssertNoErrors();
        Assert.Equal(2, TableRows("Budgets").Count);
        string copy = Read(book => new BudgetService(book).All.Single(b => b.Name != demo).Name);
        Assert.Contains(demo, copy);
        Assert.Equal(Read(book => new BudgetService(book).All.Single(b => b.Name == demo).AccountIds.Count),
            Read(book => new BudgetService(book).All.Single(b => b.Name == copy).AccountIds.Count));

        ClickInRow(copy, "Make default");
        Assert.Equal(copy, Read(book => new BudgetService(book).GetDefault()!.Name));
        Assert.Contains("default", TableRows("Budgets").Single(r => r[0].StartsWith(copy))[0]);

        ClickInRow(copy, "Delete");
        AssertDialog("Delete budget");
        Click("Cancel");
        Assert.Equal(2, TableRows("Budgets").Count);
        ClickInRow(copy, "Delete");
        Click("Delete");
        AssertNoDialog();
        AssertNoErrors();
        Assert.Equal(new[] { demo }, Read(book => new BudgetService(book).All.Select(b => b.Name).ToList()));
        Assert.Single(TableRows("Budgets"));
    }

    [Fact]
    public void Budget_options_rename_and_resize_the_budget()
    {
        LoadDemoCompany(user: "clerk");
        CreatePlan();
        SetCell(Rent, 1, "1500");

        Click("Options");
        AssertDialog("Budget options");
        Fill("Name", "");
        Click("Save");
        AssertInlineError("Enter a name.");
        Fill("Name", "Plan B");
        Fill("Number of periods", "6");
        Click("Save");

        AssertNoDialog();
        AssertSuccess("Budget options saved.");
        AssertText($"6 period(s), Monthly: 1, {Fy}-01-01 to {Fy}-06-30");
        Assert.Equal(6, Read(book => new BudgetService(book).All.Single(b => b.Name == "Plan B").NumPeriods));
        Assert.Equal(new Rational(1500), Cell("Plan B", Rent, 1));
        Assert.False(Exists($"button[aria-label^='{Rent}, period 7:']"));
    }

    [Fact]
    public void An_auditor_sees_the_budget_but_cannot_change_it()
    {
        LoadDemoCompany(user: "auditor");
        Guid id = Read(book => new BudgetService(book).All.Single().Id);
        long version = Host.Version;
        Prerender<BudgetEditor>($"{AreaNav.Budgets}/{id}");
        Prerender<BudgetReportPage>($"{AreaNav.Budgets}/{id}/report");
        Assert.Equal(version, Host.Version);

        RenderPage<Budgets>();
        Assert.False(IsEnabled("New budget"));
        Navigate($"{AreaNav.Budgets}/{id}");
        Page<BudgetEditor>();
        Assert.False(IsEnabled("Options"));
        Find("button.bk-cell").Click();                         // a cell can be looked at, not typed into
        AssertText("Actual so far:");
        Assert.False(Exists("input.bk-cell-input"));
        Assert.False(IsEnabled("Save note"));
        Assert.Equal(version, Host.Version);
        AssertNoErrorPanel();
    }

    [Fact]
    public void A_budget_that_does_not_exist_is_reported()
    {
        LoadDemoCompany(user: "clerk");

        RenderPage<BudgetEditor>($"{AreaNav.Budgets}/{Guid.NewGuid()}");

        AssertText("This budget does not exist (any more).");
        Assert.Empty(FindAll("button.bk-cell"));
    }
}
