using AccountingSoftware.Scheduling;
using AccountingSoftware.Web.Banking.Pages;

namespace AccountingSoftware.Web.Banking.Tests;

public class ScheduledTests : BankingTest
{
    private const string Retainer = "Consulting retainer";
    private const string Sales = "Income:Sales";

    /// <summary>The first of the month two months ago: a monthly schedule from here has exactly three occurrences up to today.</summary>
    private static DateOnly Start => new DateOnly(Today.Year, Today.Month, 1).AddMonths(-2);

    private T Sx<T>(string name, Func<ScheduledTransaction, T> read) => Read(book => read(new ScheduledTransactionService(book).All.Single(s => s.Name == name)));

    private List<(DateOnly Date, string Description, Rational Checking)> Created(string name) => Read(book =>
    {
        var service = new ScheduledTransactionService(book);
        return service.GetCreatedTransactions(service.All.Single(s => s.Name == name)).OrderBy(t => t.PostedDate)
            .Select(t => (t.PostedDate, t.Description, t.Splits.Where(s => s.Account!.FullName == Checking).Aggregate(Rational.Zero, (a, s) => a + s.Amount))).ToList();
    });

    /// <summary>Switches the demo's own schedules off (through the list), so only the schedule of the test is due.</summary>
    private void DisableDemoSchedules()
    {
        ClickInRow("Office rent", "Disable");
        ClickInRow("Software licences renewal", "Disable");
        ClearToasts();
    }

    /// <summary>Creates the monthly retainer with the formula variable <c>hours</c> through the editor; ends on the list.</summary>
    private void CreateRetainer()
    {
        Click("New");
        Page<ScheduledEditor>();
        Fill("Name", Retainer);
        Fill("First occurrence", Start);
        PickAccount("Account of split 1", Checking);
        Fill("Debit formula of split 1", "hours * 120");
        PickAccount("Account of split 2", Sales);
        Fill("Credit formula of split 2", "hours * 120");
        Click("Save");
        Page<Scheduled>();
    }

    [Fact]
    public void A_monthly_schedule_with_a_formula_variable_is_created_reviewed_and_posted()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<Scheduled>();
        DisableDemoSchedules();
        DateOnly d1 = Start, d2 = Start.AddMonths(1), d3 = Start.AddMonths(2);
        Rational checking = Read(book => book.Accounts.Single(a => a.FullName == Checking).Balance);

        // ---- the editor
        Click("New");
        Page<ScheduledEditor>();
        AssertUrl(AreaNav.Scheduled + "/new");
        Fill("Name", Retainer);
        Fill("First occurrence", d1);
        Assert.Equal("Month", ValueOf("Repeats"));
        Assert.Equal(Iso(d1), ValueOf("Counted from"));         // the recurrence follows the first occurrence
        AssertText($"Next occurrences: {Iso(d1)}, {Iso(d2)}, {Iso(d3)}, {Iso(d3.AddMonths(1))}");
        PickAccount("Account of split 1", Checking);
        Fill("Debit formula of split 1", "hours * 120");
        PickAccount("Account of split 2", Sales);
        Fill("Credit formula of split 2", "hours * 120");
        AssertText("Variables asked for at creation: hours");
        Click("Save");

        AssertSuccess($"'{Retainer}' saved.");
        AssertUrl(AreaNav.Scheduled);
        var row = TableRows("Scheduled transactions").Single(r => r[0] == Retainer);
        Assert.Equal(new[] { "Monthly: 1", "never", Iso(d1), "never", "review first", "0" }, row.Skip(1).Take(6));
        Read(book =>
        {
            var sx = new ScheduledTransactionService(book).All.Single(s => s.Name == Retainer);
            Assert.True(sx.Enabled);
            Assert.False(sx.AutoCreate);
            Assert.Equal(d1, sx.StartDate);
            var template = Assert.Single(sx.Templates);
            Assert.Equal(Retainer, template.Description);       // an empty description takes the name
            Assert.Equal(2, template.Splits.Count);
            Assert.Equal("hours * 120", template.Splits[0].DebitFormula);
            Assert.Equal("hours * 120", template.Splits[1].CreditFormula);
            Assert.Equal(book.Accounts.Single(a => a.FullName == Checking).Id, template.Splits[0].AccountId);
            return 0;
        });

        // ---- since last run: three instances wait for the hours
        Click("Since last run");
        Page<SinceLastRun>();
        AssertText("3 instance(s): 3 to review and create, 0 automatic");
        AssertText("3 variable(s) of instances to create have no value yet.");
        Assert.Equal("ToCreate", ValueOf($"State of {Retainer} on {Iso(d1)}"));
        Assert.Equal("", ValueOf($"hours of {Retainer} on {Iso(d1)}"));
        Assert.Equal("1", ValueOf($"i of {Retainer} on {Iso(d1)}"));
        Assert.Equal("3", ValueOf($"i of {Retainer} on {Iso(d3)}"));

        // without a value nothing is created and the page says why
        Click("Apply decisions");
        AssertToast("Some instances could not be created; see the messages.", ToastLevel.Warning);
        AssertText("0 transaction(s) created from 0 instance(s).");
        AssertText($"{Retainer}, {Iso(d1)}: Variable 'hours' of scheduled transaction [{Retainer}] has no value.");
        Assert.Empty(Created(Retainer));

        Fill($"hours of {Retainer} on {Iso(d1)}", "10");
        Fill($"hours of {Retainer} on {Iso(d2)}", "12.5");
        AssertText("1 variable(s) of instances to create have no value yet.");
        SelectOption($"State of {Retainer} on {Iso(d3)}", "Postponed");
        AssertNoText("have no value yet");
        ClearToasts();
        Click("Apply decisions");

        AssertSuccess("2 transaction(s) created.");
        AssertText("Decisions applied");
        AssertText("2 transaction(s) created from 2 instance(s).");
        Assert.Equal(new[] { (d1, Retainer, new Rational(1200)), (d2, Retainer, new Rational(1500)) }, Created(Retainer));
        Assert.Equal(checking + new Rational(2700), Read(book => book.Accounts.Single(a => a.FullName == Checking).Balance));
        Assert.Equal(-new Rational(1500), Read(book => book.Transactions.Single(t => t.Description == Retainer && t.PostedDate == d2)
            .Splits.Single(s => s.Account!.FullName == Sales).Amount));
        Assert.Equal((d3, 1), Sx(Retainer, s => (s.LastOccurrence!.Value, s.Deferred.Count)));
        Assert.False(HasField($"State of {Retainer} on {Iso(d1)}"));          // applied rows are final
        AssertText($"{Iso(d1)} 1 Created");
        AssertText($"{Iso(d3)} 3 Postponed");

        // ---- the postponed one comes back and is posted with its own value
        Click("Refresh");
        AssertText("1 instance(s): 0 to review and create, 0 automatic");
        AssertText("postponed earlier");
        Assert.Equal("Postponed", ValueOf($"State of {Retainer} on {Iso(d3)}"));
        SelectOption($"State of {Retainer} on {Iso(d3)}", "To create");
        Fill($"hours of {Retainer} on {Iso(d3)}", "8");
        ClearToasts();
        Click("Apply decisions");

        AssertSuccess("1 transaction(s) created.");
        Assert.Equal(new[] { new Rational(1200), new Rational(1500), new Rational(960) }, Created(Retainer).Select(c => c.Checking));
        Assert.Equal(0, Sx(Retainer, s => s.Deferred.Count));
        Click("Refresh");
        AssertText("Nothing is due");

        // ---- the list and the editor show what was created
        Click("Scheduled transactions", nth: 0);
        Page<Scheduled>();
        row = TableRows("Scheduled transactions").Single(r => r[0] == Retainer);
        Assert.Equal(new[] { "Monthly: 1", Iso(d3), Iso(d3.AddMonths(1)), "never", "review first", "3" }, row.Skip(1).Take(6));
        Click(Retainer);
        Page<ScheduledEditor>();
        Assert.Equal("4", ValueOf("Instance counter"));
        var created = TableRows("Created transactions");
        Assert.Equal(3, created.Count);
        Assert.Equal(new[] { Iso(d3), "", Retainer, "960.00" }, created[0]);
        AssertNoErrors();
    }

    [Fact]
    public void An_ignored_instance_is_consumed_without_a_transaction()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<Scheduled>();
        DisableDemoSchedules();
        CreateRetainer();
        int transactions = Read(book => book.Transactions.Count);
        Click("Since last run");

        SelectOption($"State of {Retainer} on {Iso(Start)}", "Ignored (skip this occurrence)");
        SelectOption($"State of {Retainer} on {Iso(Start.AddMonths(1))}", "Reminder (not yet)");
        SelectOption($"State of {Retainer} on {Iso(Start.AddMonths(2))}", "Reminder (not yet)");
        Click("Apply decisions");

        AssertText("0 transaction(s) created from 0 instance(s).");
        Assert.Equal(transactions, Read(book => book.Transactions.Count));
        Assert.Equal(Start, Sx(Retainer, s => s.LastOccurrence));
        Click("Refresh");
        AssertText("2 instance(s): 2 to review and create");    // the ignored one is gone, the others still wait
        Assert.False(HasField($"State of {Retainer} on {Iso(Start)}"));
        AssertNoErrorPanel();
    }

    [Fact]
    public void A_variable_that_is_not_a_number_is_refused()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<Scheduled>();
        DisableDemoSchedules();
        CreateRetainer();
        Click("Since last run");
        string hours = $"hours of {Retainer} on {Iso(Start)}";

        Fill(hours, "ten");

        Assert.Equal("ten", ValueOf(hours));                    // what was typed stays to be corrected
        AssertInlineError("Enter a number.");
        Click("Apply decisions");
        AssertInlineError("Correct the variable values marked in the list.");
        Assert.Empty(Created(Retainer));

        Fill(hours, "1/2");                                     // fractions are numbers
        Assert.Equal("0.5", ValueOf(hours));
        SelectOption($"State of {Retainer} on {Iso(Start.AddMonths(1))}", "Reminder (not yet)");
        SelectOption($"State of {Retainer} on {Iso(Start.AddMonths(2))}", "Reminder (not yet)");
        Click("Apply decisions");
        Assert.Equal(new[] { new Rational(60) }, Created(Retainer).Select(c => c.Checking));
        AssertNoErrorPanel();
    }

    [Fact]
    public void Review_up_to_a_later_date_shows_future_instances_and_is_limited_to_a_year()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<Scheduled>();
        DisableDemoSchedules();
        CreateRetainer();
        Click("Since last run");
        Assert.Equal(Iso(Today), ValueOf("Review up to"));

        Fill("Review up to", Start.AddMonths(4));
        AssertText("5 instance(s)");
        Assert.True(HasField($"State of {Retainer} on {Iso(Start.AddMonths(4))}"));

        Fill("Review up to", Today.AddYears(2));
        AssertInlineError($"Choose a date up to {Iso(Today.AddDays(366))} (one year ahead).");
        AssertText("5 instance(s)");
        AssertNoErrorPanel();
    }

    [Fact]
    public void Automatic_creation_posts_the_rent_that_fell_due()
    {
        LoadDemoCompany(user: "clerk");
        var next = Sx("Office rent", s => s.GetNextInstance()!.Value);
        int due = 0;
        for (var d = next; d <= Today; d = d.AddMonths(1)) due++;
        Assert.True(due > 0);
        int before = Created("Office rent").Count;
        Rational amount = Created("Office rent")[^1].Checking;
        Assert.True(amount.IsNegative);
        Rational checking = Read(book => book.Accounts.Single(a => a.FullName == Checking).Balance);
        RenderPage<SinceLastRun>();
        AssertText($"{due} automatic");
        AssertText("automatic");

        Click("Run automatic creation now");

        AssertNoErrors();
        AssertText("Automatic creation finished");
        AssertText($"{due} transaction(s) created from {due} instance(s).");
        var created = Created("Office rent");
        Assert.Equal(before + due, created.Count);
        Assert.Equal(next, created[before].Date);
        Assert.All(created.Skip(before), c => Assert.Equal(amount, c.Checking));
        Assert.Equal(checking + amount * new Rational(due), Read(book => book.Accounts.Single(a => a.FullName == Checking).Balance));
        // the yearly renewal is not automatic: it still waits for the review
        AssertText("Some instances still need your review below.");
        Assert.True(HasField($"State of Software licences renewal on {Iso(Sx("Software licences renewal", s => s.StartDate!.Value))}"));

        // a second run finds nothing more
        Click("Refresh");
        Assert.False(IsEnabled("Run automatic creation now"));
        Assert.Equal(before + due, Created("Office rent").Count);
    }

    [Fact]
    public void The_editor_validates_before_saving()
    {
        LoadDemoCompany(user: "clerk");
        int count = Read(book => new ScheduledTransactionService(book).All.Count);
        RenderPage<ScheduledEditor>(AreaNav.Scheduled + "/new");

        Click("Save");
        Assert.Equal("Enter a name.", FieldError("Name"));

        Fill("Name", Retainer);
        Fill("Debit formula of split 1", "hours * (120");
        AssertInlineError("Missing ')' in formula 'hours * (120'.");
        Click("Save");
        AssertText("Choose an account for every template split.");
        AssertText("Correct the formulas marked in the template.");
        Assert.Equal(count, Read(book => new ScheduledTransactionService(book).All.Count));

        // fixed amounts that do not balance: the engine asks, the user decides
        PickAccount("Account of split 1", Checking);
        Fill("Debit formula of split 1", "100");
        PickAccount("Account of split 2", Sales);
        Fill("Credit formula of split 2", "90");
        AssertText("Out of balance by 10.");
        Click("Save");
        AssertDialog("Save anyway?");
        AssertText($"cannot automatically balance this transaction ('{Retainer}')");
        Click("Cancel");
        AssertNoDialog();
        Page<ScheduledEditor>();
        Assert.Equal(count, Read(book => new ScheduledTransactionService(book).All.Count));

        Fill("Credit formula of split 2", "100");
        AssertText("Debits and credits balance.");
        Fill("Ends", "On a date");
        Click("Save");
        Assert.Equal("Enter the end date.", FieldError("End date"));
        Fill("End date", Today.AddYears(-3));
        Click("Save");
        Assert.Equal("The end date is before the first occurrence.", FieldError("End date"));
        Fill("End date", Today.AddMonths(2).AddDays(1));
        Click("Save");

        AssertSuccess($"'{Retainer}' saved.");
        Assert.Equal(Today.AddMonths(2).AddDays(1), Sx(Retainer, s => s.EndDate));
        Assert.Equal("on " + Iso(Today.AddMonths(2).AddDays(1)), TableRows("Scheduled transactions").Single(r => r[0] == Retainer)[4]);
    }

    [Fact]
    public void The_recurrence_builder_combines_recurrences_and_ends_after_a_number_of_occurrences()
    {
        LoadDemoCompany(user: "clerk");
        var first = new DateOnly(Today.Year + 1, 3, 1);
        RenderPage<ScheduledEditor>(AreaNav.Scheduled + "/new");
        Fill("Name", "Payroll advance");
        Fill("First occurrence", first);

        Click("Quarterly");
        AssertText($"Next occurrences: {Iso(first)}, {Iso(first.AddMonths(3))}, {Iso(first.AddMonths(6))}");
        Click("Monthly");
        Click("Add another recurrence");
        using (Within("[aria-label='Recurrence 2']")) Fill("Counted from", first.AddDays(14));
        AssertText($"Next occurrences: {Iso(first)}, {Iso(first.AddDays(14))}, {Iso(first.AddMonths(1))}, {Iso(first.AddMonths(1).AddDays(14))}");

        Click("Remove recurrence 2");
        AssertText($"Next occurrences: {Iso(first)}, {Iso(first.AddMonths(1))}, {Iso(first.AddMonths(2))}");
        Fill("Repeats", "Monthly, on the last day");
        AssertText($"Next occurrences: {Iso(first.AddMonths(1).AddDays(-1))}, {Iso(first.AddMonths(2).AddDays(-1))}");

        Fill("Repeats", "Weekly (weekday of the start date)");
        Fill("Every", "2");
        AssertText($"Next occurrences: {Iso(first)}, {Iso(first.AddDays(14))}, {Iso(first.AddDays(28))}");

        Fill("Ends", "After a number of occurrences");
        Fill("Total occurrences", "5");
        PickAccount("Account of split 1", "Expenses:Payroll Expenses");
        Fill("Debit formula of split 1", "250");
        PickAccount("Account of split 2", Checking);
        Fill("Credit formula of split 2", "250");
        Check("Create automatically when due");
        Click("Save");

        AssertSuccess("'Payroll advance' saved.");
        Read(book =>
        {
            var sx = new ScheduledTransactionService(book).All.Single(s => s.Name == "Payroll advance");
            var r = Assert.Single(sx.Schedule);
            Assert.Equal((PeriodType.Week, 2, first), (r.Period, r.Multiplier, r.Start));
            Assert.Equal((SxEndType.AfterOccurrences, 5, 5), (sx.EndType, sx.TotalOccurrences, sx.RemainingOccurrences));
            Assert.True(sx.AutoCreate);
            return 0;
        });
        var row = TableRows("Scheduled transactions").Single(r => r[0] == "Payroll advance");
        Assert.Equal("5 of 5 left", row[4]);
        Assert.Equal("automatic", row[5]);
        AssertNoErrors();
    }

    [Fact]
    public void An_existing_schedule_is_edited_disabled_and_deleted()
    {
        LoadDemoCompany(user: "clerk");
        int created = Created("Office rent").Count;
        RenderPage<Scheduled>();

        Click("Office rent");
        Page<ScheduledEditor>();
        Assert.Equal("Office rent", ValueOf("Name"));
        AssertText("Transactions created from this schedule");
        Fill("Name", "Office rent (Harbor Lane)");
        Fill("Remind days in advance", "3");
        Click("Save");
        AssertSuccess("'Office rent (Harbor Lane)' saved.");
        Assert.Equal(3, Sx("Office rent (Harbor Lane)", s => s.AdvanceRemindDays));
        Assert.Equal(created, Created("Office rent (Harbor Lane)").Count);      // still linked to what it created

        ClickInRow("Office rent (Harbor Lane)", "Disable");
        AssertSuccess("'Office rent (Harbor Lane)' disabled.");
        Assert.False(Sx("Office rent (Harbor Lane)", s => s.Enabled));
        Assert.Contains("disabled", TableRows("Scheduled transactions").Single(r => r[0].StartsWith("Office rent"))[0]);
        ClearToasts();
        Navigate(AreaNav.SinceLastRun);
        AssertNoText("Office rent");                            // a disabled schedule is not due
        Navigate(AreaNav.Scheduled);
        ClickInRow("Office rent (Harbor Lane)", "Enable");
        Assert.True(Sx("Office rent (Harbor Lane)", s => s.Enabled));

        int transactions = Read(book => book.Transactions.Count);
        ClickInRow("Office rent (Harbor Lane)", "Delete");
        AssertDialog("Delete scheduled transaction");
        AssertText($"Its {created} already created transaction(s) stay in the book.");
        Click("Cancel");
        Assert.Equal(2, TableRows("Scheduled transactions").Count);
        ClickInRow("Office rent (Harbor Lane)", "Delete");
        Click("Delete");

        AssertSuccess("'Office rent (Harbor Lane)' deleted.");
        Assert.Single(TableRows("Scheduled transactions"));
        Assert.Equal(transactions, Read(book => book.Transactions.Count));
        Assert.DoesNotContain("Office rent (Harbor Lane)", Read(book => new ScheduledTransactionService(book).All.Select(s => s.Name).ToList()));
    }

    [Fact]
    public void A_schedule_is_made_from_an_existing_transaction()
    {
        LoadDemoCompany(user: "clerk");
        var latest = Read(book => book.Accounts.Single(a => a.FullName == CreditCard).Splits
            .OrderByDescending(s => s.Transaction.PostedDate).Select(s => (s.Transaction.Description, s.Amount)).First());
        RenderPage<Scheduled>();

        Click("From a transaction");
        AssertDialog("Schedule an existing transaction");
        Click("Create and open");
        AssertInlineError("Choose an account and a transaction.");
        PickAccount("Account of the transaction", CreditCard);
        Assert.Contains(latest.Description, OptionsOf("Transaction (the most recent 100 of the account)")[0]);
        Fill("Name", "Card subscription");
        Fill("Frequency", "Quarterly");
        Fill("First occurrence", Today.AddDays(10));
        Fill("Ends", "After a number of occurrences");
        Fill("Occurrences", "4");
        Click("Create and open");

        AssertNoDialog();
        AssertSuccess("Scheduled transaction created.");
        Page<ScheduledEditor>();
        Assert.Equal("Card subscription", ValueOf("Name"));
        Assert.Equal("4", ValueOf("Total occurrences"));
        Assert.Contains(CreditCard, new[] { ValueOf("Account of split 1"), ValueOf("Account of split 2") });
        AssertText($"Next occurrences: {Iso(Today.AddDays(10))}, {Iso(Today.AddDays(10).AddMonths(3))}");
        Read(book =>
        {
            var sx = new ScheduledTransactionService(book).All.Single(s => s.Name == "Card subscription");
            Assert.Equal(latest.Description, sx.Templates.Single().Description);
            var split = sx.Templates.Single().Splits.Single(s => s.AccountId == book.Accounts.Single(a => a.FullName == CreditCard).Id);
            Assert.Equal(Plain2(latest.Amount.Abs()), Plain2(Rational.Parse(latest.Amount.IsNegative ? split.CreditFormula : split.DebitFormula)));
            return 0;
        });
        AssertNoErrors();
    }

    [Fact]
    public void Defaults_apply_to_new_scheduled_transactions()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<Scheduled>();

        Click("Defaults");
        AssertDialog("Defaults for new scheduled transactions");
        Check("Create automatically when due");
        Fill("Create this many days in advance", "400");
        Click("Save");
        AssertInlineError("The days must be between 0 and 365.");
        Fill("Create this many days in advance", "5");
        Fill("Remind this many days in advance", "2");
        Click("Save");
        AssertNoDialog();
        AssertSuccess("Defaults saved.");

        Click("New");
        Assert.True(Field("Create automatically when due").HasAttribute("checked"));
        Assert.Equal("5", ValueOf("Create days in advance"));
        Assert.Equal("2", ValueOf("Remind days in advance"));
        AssertNoErrors();
    }

    [Fact]
    public void Opening_the_editor_changes_nothing_and_an_auditor_cannot_save()
    {
        LoadDemoCompany(user: "auditor");
        long version = Host.Version;
        Prerender<ScheduledEditor>(AreaNav.Scheduled + "/new");
        Prerender<SinceLastRun>();
        Assert.Equal(version, Host.Version);

        RenderPage<ScheduledEditor>(AreaNav.Scheduled + "/new");
        AssertText("may not change the ledger");
        Assert.False(IsEnabled("Save"));
        Navigate(AreaNav.SinceLastRun);
        Assert.False(IsEnabled("Apply decisions"));
        Assert.False(IsEnabled("Run automatic creation now"));
        Navigate(AreaNav.Scheduled);
        Assert.False(IsEnabled("Defaults"));
        Assert.Equal(version, Host.Version);
        AssertNoErrorPanel();
    }

    [Fact]
    public void The_calendar_shows_the_upcoming_occurrences_of_the_month()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<Scheduled>();
        DisableDemoSchedules();
        CreateRetainer();

        Click("Upcoming calendar");
        Page<Calendar>();

        AssertNoErrors();
        AssertText(Retainer);
    }
}
