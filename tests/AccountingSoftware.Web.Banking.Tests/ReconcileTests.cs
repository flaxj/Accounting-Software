using AccountingSoftware.Reconciliation;
using AccountingSoftware.Web.Banking.Pages;

namespace AccountingSoftware.Web.Banking.Tests;

public class ReconcileTests : BankingTest
{
    private const string Totals = "[aria-label='Reconcile totals']";

    private string Difference() => Norm(Find(Totals + " dl:nth-of-type(5) dd").TextContent);

    /// <summary>Opens the reconcile window of the checking account and starts with the true statement balance.</summary>
    private (Guid Id, DateOnly Date, Rational Ending) StartChecking()
    {
        Guid id = AccountId(Checking);
        RenderPageWith<ReconcileWindow>(new { AccountId = id });
        AssertNoErrors();
        var date = DateOnly.Parse(ValueOf("Statement date"));
        Rational ending = BalanceAt(Checking, date);
        Fill("Ending balance", Plain2(ending));
        Click("Start reconciling");
        AssertNoErrors();
        AssertText("Tick the transactions that appear on the statement");
        return (id, date, ending);
    }

    [Fact]
    public void The_start_form_proposes_the_month_after_the_last_statement_and_the_book_balance_of_that_day()
    {
        LoadDemoCompany(user: "controller");
        Guid id = AccountId(Checking);
        var last = Read(book => StatementInfoStore.Read(book.GetAccount(id)).LastDate);
        Assert.NotNull(last);

        RenderPageWith<ReconcileWindow>(new { AccountId = id });

        var date = DateOnly.Parse(ValueOf("Statement date"));
        Assert.Equal(last!.Value.AddDays(1).AddMonths(1).AddDays(-1), date);
        Assert.Equal(Plain2(BalanceAt(Checking, date)), ValueOf("Ending balance"));

        // another statement date proposes the balance of that day as long as the user has not typed one
        var earlier = date.AddDays(-10);
        Fill("Statement date", earlier);
        Assert.Equal(Plain2(BalanceAt(Checking, earlier)), ValueOf("Ending balance"));

        // a typed balance is kept when the date changes
        Fill("Ending balance", "100");
        Fill("Statement date", date);
        Assert.Equal("100.00", ValueOf("Ending balance"));
        AssertNoErrors();
    }

    [Fact]
    public void Starting_needs_a_date_and_a_balance()
    {
        LoadDemoCompany(user: "controller");
        long version = Host.Version;
        RenderPageWith<ReconcileWindow>(new { AccountId = AccountId(Checking) });

        Fill("Statement date", "");
        Click("Start reconciling");

        Assert.Equal("Enter the statement date.", FieldError("Statement date"));
        AssertText("Statement information");
        AssertNoText("Tick the transactions");
        Assert.Equal(version, Host.Version);
        AssertNoErrorPanel();
    }

    [Fact]
    public void Reconciling_the_checking_account_end_to_end_marks_the_statement_lines_as_reconciled()
    {
        LoadDemoCompany(user: "controller");
        var (id, date, ending) = StartChecking();
        var open = Read(book => book.GetAccount(id).Splits
            .Where(s => s.ReconcileState is ReconcileState.NotReconciled or ReconcileState.Cleared)
            .Select(s => (s.Id, s.Transaction.PostedDate, s.Amount, s.ReconcileState)).ToList());
        var onStatement = open.Where(s => s.PostedDate <= date).ToList();
        Assert.True(onStatement.Count >= 5, "the demo leaves the final month of the checking account open");
        Rational reconciledBefore = Read(book => book.GetAccount(id).ReconciledBalance);

        // every open line is offered, in two panes; the imported bank fee is cleared and therefore pre-marked
        Assert.Equal(open.Count, FindAll(".bk-rec-table tbody input[type=checkbox]").Count);
        int preMarked = open.Count(s => s.ReconcileState == ReconcileState.Cleared);
        Assert.Equal(preMarked, FindAll(".bk-rec-table tbody tr.bk-marked").Count);
        AssertText("Starting balance " + Money2(reconciledBefore));
        AssertText("Ending balance " + Money2(ending));
        Assert.DoesNotContain("(balanced)", Difference());

        // tick one deposit through its check box: the marked total and the difference follow
        var deposit = Read(book => book.GetAccount(id).Splits
            .Where(s => s.ReconcileState == ReconcileState.NotReconciled && s.Amount.IsPositive && s.Transaction.PostedDate <= date)
            .OrderBy(s => s.Transaction.PostedDate).Select(s => (s.Transaction.PostedDate, s.Transaction.Description, s.Amount)).First());
        Rational markedSoFar = open.Where(s => s.ReconcileState == ReconcileState.Cleared).Aggregate(Rational.Zero, (a, s) => a + s.Amount);
        Check($"Reconcile {Iso(deposit.PostedDate)} {deposit.Description}", nth: 0);
        using (Within("section[aria-label='Deposits (funds in)']"))
        {
            AssertText("1 of ");
            AssertText("Marked total " + Money2(deposit.Amount));
        }
        Assert.Equal(Money2(ending - (reconciledBefore + markedSoFar + deposit.Amount)), Difference());   // statement minus reconciled

        // clicking the row toggles it back
        ClickRow(Money2(deposit.Amount));
        using (Within("section[aria-label='Deposits (funds in)']")) AssertText("Marked total 0.00");

        // nothing was written by marking
        Assert.Equal(reconciledBefore, Read(book => book.GetAccount(id).ReconciledBalance));

        Click("Mark all up to statement date");
        Assert.Equal("0.00 (balanced)", Difference());
        Assert.Equal(onStatement.Count, FindAll(".bk-rec-table tbody tr.bk-marked").Count);
        AssertText("Reconciled balance " + Money2(ending));

        Click("Finish");

        AssertNoDialog();
        AssertNoErrors();
        AssertText($"{Checking} is reconciled to {Iso(date)}: {onStatement.Count} transaction(s) marked as reconciled.");
        Read(book =>
        {
            var account = book.GetAccount(id);
            Assert.Equal(ending, account.ReconciledBalance);
            Assert.All(onStatement, s => Assert.Equal(ReconcileState.Reconciled, account.Splits.Single(x => x.Id == s.Id).ReconcileState));
            Assert.All(open.Where(s => s.PostedDate > date), s => Assert.Equal(ReconcileState.NotReconciled, account.Splits.Single(x => x.Id == s.Id).ReconcileState));
            var info = StatementInfoStore.Read(account);
            Assert.Equal(date, info.LastDate);
            Assert.Equal(ending, info.LastBalance);
            return 0;
        });

        // the history shows the statement with its transactions
        Click("Reconcile history");
        Page<ReconcileHistory>();
        AssertText("Last statement date " + Iso(date));
        var first = TableRows("Reconcile history")[0];
        Assert.Equal(Iso(date), first[0]);
        Assert.Equal("Finished", first[1]);
        Assert.Equal(Money2(ending), first[3]);
        Assert.Equal(onStatement.Count.ToString(), first[5]);
        Assert.Equal("controller", first[7]);
        ClickInRow(first[8], "Show transactions");
        Assert.Equal(onStatement.Count, TableRows("Transactions of the selected statement").Count);
        Assert.All(TableRows("Transactions of the selected statement"), r => Assert.Equal("Reconciled", r[5]));
        AssertNoErrors();
    }

    [Fact]
    public void Finishing_with_a_difference_is_refused_until_the_user_confirms()
    {
        LoadDemoCompany(user: "controller");
        var (id, date, ending) = StartChecking();
        Rational reconciledBefore = Read(book => book.GetAccount(id).ReconciledBalance);
        int reconciledCount = CountSplits(Checking, ReconcileState.Reconciled);
        string difference = Difference();
        Assert.NotEqual("0.00 (balanced)", difference);

        Click("Finish");

        AssertDialog("The account is not balanced");
        AssertText("The difference is " + difference);
        Assert.Equal(reconciledCount, CountSplits(Checking, ReconcileState.Reconciled));

        Click("Cancel");

        AssertNoDialog();
        AssertText("Tick the transactions that appear on the statement");      // still marking
        Assert.Equal(reconciledBefore, Read(book => book.GetAccount(id).ReconciledBalance));
        Assert.Equal(reconciledCount, CountSplits(Checking, ReconcileState.Reconciled));
        Assert.Null(Read(book => StatementInfoStore.Read(book.GetAccount(id)).PostponeDate));
        Assert.Empty(Toasts);

        // closing the dialog with Escape refuses as well
        Click("Finish");
        PressEscape();
        AssertNoDialog();
        Assert.Equal(reconciledCount, CountSplits(Checking, ReconcileState.Reconciled));

        // marking the rest makes Finish go through without a question
        Click("Mark all up to statement date");
        Click("Finish");
        AssertNoDialog();
        AssertText("marked as reconciled.");
        Assert.Equal(ending, Read(book => book.GetAccount(id).ReconciledBalance));
        AssertNoErrors();
    }

    [Fact]
    public void Finish_anyway_records_the_marked_lines_and_reports_the_difference()
    {
        LoadDemoCompany(user: "controller");
        var (id, date, _) = StartChecking();
        int preMarked = FindAll(".bk-rec-table tbody tr.bk-marked").Count;
        Assert.True(preMarked > 0);
        string difference = Difference();
        int reconciledCount = CountSplits(Checking, ReconcileState.Reconciled);

        Click("Finish");
        Click("Finish anyway");

        AssertNoDialog();
        AssertText($"{preMarked} transaction(s) marked as reconciled, with an unexplained difference of {difference}.");
        Assert.Equal(reconciledCount + preMarked, CountSplits(Checking, ReconcileState.Reconciled));
        Assert.Equal(date, Read(book => StatementInfoStore.Read(book.GetAccount(id)).LastDate));
        AssertNoErrors();
    }

    [Fact]
    public void A_postponed_reconciliation_is_resumed_with_its_statement_and_marks()
    {
        LoadDemoCompany(user: "controller");
        var (id, date, ending) = StartChecking();
        Rational reconciledBefore = Read(book => book.GetAccount(id).ReconciledBalance);
        int preMarked = FindAll(".bk-rec-table tbody tr.bk-marked").Count;

        Click("Mark all up to statement date");
        var skipped = Read(book => book.GetAccount(id).Splits
            .Where(s => s.ReconcileState == ReconcileState.NotReconciled && s.Amount.IsNegative && s.Transaction.PostedDate <= date)
            .OrderBy(s => s.Transaction.PostedDate).Select(s => (s.Id, s.Amount)).First());
        ClickRow(Money2(skipped.Amount.Abs()), nth: 0);         // one withdrawal is not on the statement yet
        int marked = FindAll(".bk-rec-table tbody tr.bk-marked").Count;
        Assert.True(marked > preMarked);
        string difference = Difference();
        Assert.Equal(Money2(skipped.Amount), difference);

        Click("Postpone");

        AssertNoErrors();
        AssertText($"The reconciliation of {Checking} was postponed.");
        Assert.Equal(marked, CountSplits(Checking, ReconcileState.Cleared));
        Assert.Equal(ReconcileState.NotReconciled, Read(book => book.GetAccount(id).Splits.Single(s => s.Id == skipped.Id).ReconcileState));
        Assert.Equal(reconciledBefore, Read(book => book.GetAccount(id).ReconciledBalance));
        Assert.Equal(date, Read(book => StatementInfoStore.Read(book.GetAccount(id)).PostponeDate));

        // the account list flags it
        Click("Back to the account list");
        Page<ReconcileAccounts>();
        var row = TableRows("Accounts that can be reconciled").Single(r => r[0].StartsWith(Checking));
        Assert.Contains("Postponed " + Iso(date), row[0]);

        // resume: the statement comes back, also when the proposal would be different
        Click(Checking);
        Page<ReconcileWindow>();
        AssertText("These values come from a postponed reconciliation.");
        Assert.Equal(Iso(date), ValueOf("Statement date"));
        Assert.Equal(Plain2(ending), ValueOf("Ending balance"));

        Click("Start reconciling");

        Assert.Equal(marked, FindAll(".bk-rec-table tbody tr.bk-marked").Count);
        Assert.Equal(difference, Difference());

        Click("Mark all up to statement date");
        Assert.Equal("0.00 (balanced)", Difference());
        Click("Finish");

        AssertText("marked as reconciled.");
        Read(book =>
        {
            var account = book.GetAccount(id);
            Assert.Equal(ending, account.ReconciledBalance);
            Assert.Equal(0, account.Splits.Count(s => s.ReconcileState == ReconcileState.Cleared));
            var info = StatementInfoStore.Read(account);
            Assert.Null(info.PostponeDate);
            Assert.Equal(date, info.LastDate);
            return 0;
        });
        Click("Reconcile history");
        var rows = TableRows("Reconcile history");
        Assert.Equal("Finished", rows[0][1]);
        Assert.Equal("Postponed", rows[1][1]);
        AssertNoErrors();
    }

    [Fact]
    public void A_postponed_statement_can_be_discarded()
    {
        LoadDemoCompany(user: "controller");
        var (id, date, _) = StartChecking();
        Click("Postpone");
        Click("Back to the account list");
        Click(Checking);
        Fill("Ending balance", "1");

        Click("Discard the postponed statement");

        AssertSuccess("The postponed statement was discarded.");
        AssertNoText("These values come from a postponed reconciliation.");
        Assert.Null(Read(book => StatementInfoStore.Read(book.GetAccount(id)).PostponeDate));
        Assert.Equal(Plain2(BalanceAt(Checking, DateOnly.Parse(ValueOf("Statement date")))), ValueOf("Ending balance"));
    }

    [Fact]
    public void Cancel_asks_before_discarding_marks_and_writes_nothing()
    {
        LoadDemoCompany(user: "controller");
        var (id, _, _) = StartChecking();
        long version = Host.Version;

        Click("Mark all", nth: 0);
        Click("Cancel");
        AssertDialog("Discard the marks?");
        Click("Cancel");                                        // the dialog's cancel: stay
        AssertNoDialog();
        Page<ReconcileWindow>();

        Click("Cancel");
        Click("Discard");

        Page<ReconcileAccounts>();
        Assert.Equal(version, Host.Version);
        AssertNoErrors();
    }

    [Fact]
    public void Auto_clear_in_the_window_finds_the_lines_that_make_up_the_statement_balance()
    {
        LoadDemoCompany(user: "controller");
        Guid id = AccountId(CreditCard);
        RenderPageWith<ReconcileWindow>(new { AccountId = id });
        var open = Read(book => book.GetAccount(id).Splits.Where(s => s.ReconcileState == ReconcileState.NotReconciled)
            .OrderBy(s => s.Transaction.PostedDate).Select(s => (s.Id, s.Transaction.PostedDate, s.Amount)).ToList());
        Assert.True(open.Count >= 2);
        // the statement contains the first open line only
        var wanted = open[0];
        Rational reconciled = Read(book => book.GetAccount(id).ReconciledBalance);
        Rational endingDisplay = -(reconciled + wanted.Amount);  // a credit card shows what is owed as positive
        Fill("Statement date", open[^1].PostedDate);
        Fill("Ending balance", Plain2(endingDisplay));
        Click("Start reconciling");
        AssertNoErrors();
        Assert.Empty(FindAll(".bk-rec-table tbody tr.bk-marked"));

        Click("Auto-clear");
        WaitFor(() => IsEnabled("Auto-clear") && Exists(".bk-rec-table tbody tr.bk-marked"));

        Assert.Single(FindAll(".bk-rec-table tbody tr.bk-marked"));
        Assert.Contains(Iso(wanted.PostedDate), TextOf(".bk-rec-table tbody tr.bk-marked"));
        Assert.Equal("0.00 (balanced)", Difference());
        Assert.True(Exists(".alert-info"));

        Click("Finish");
        AssertText("1 transaction(s) marked as reconciled.");
        Assert.Equal(ReconcileState.Reconciled, Read(book => book.GetAccount(id).Splits.Single(s => s.Id == wanted.Id).ReconcileState));
        Assert.Equal(-endingDisplay, Read(book => book.GetAccount(id).ReconciledBalance));
        AssertNoErrors();
    }

    [Fact]
    public void Auto_clear_from_the_account_list_clears_the_lines_that_reach_the_entered_balance()
    {
        LoadDemoCompany(user: "controller");
        Guid id = AccountId(CreditCard);
        var open = Read(book => book.GetAccount(id).Splits.Where(s => s.ReconcileState == ReconcileState.NotReconciled)
            .OrderBy(s => s.Transaction.PostedDate).Select(s => (s.Id, s.Amount)).ToList());
        Rational cleared = Read(book => book.GetAccount(id).ClearedBalance);
        Rational target = cleared + open[0].Amount;
        RenderPage<ReconcileAccounts>();

        ClickInRow(CreditCard, "Auto-clear");
        AssertDialog("Auto-clear: " + CreditCard);
        AssertText("Currently cleared: " + Money2(-cleared));

        Click("Find and clear");
        Assert.Equal("Enter the cleared balance of the statement.", FieldError("Cleared balance to reach"));

        Fill("Cleared balance to reach", Plain2(-target));
        Click("Find and clear");

        AssertText("1 transaction(s) marked as cleared.");
        Assert.Equal(ReconcileState.Cleared, Read(book => book.GetAccount(id).Splits.Single(s => s.Id == open[0].Id).ReconcileState));
        Assert.Equal(target, Read(book => book.GetAccount(id).ClearedBalance));
        Click("Close");
        AssertNoDialog();
        var row = TableRows("Accounts that can be reconciled").Single(r => r[0] == CreditCard);
        Assert.Equal(Money2(-target), row[4]);
        AssertNoErrors();
    }

    [Fact]
    public void Auto_clear_explains_when_no_combination_reaches_the_balance()
    {
        LoadDemoCompany(user: "controller");
        Guid id = AccountId(CreditCard);
        long version = Host.Version;
        RenderPage<ReconcileAccounts>();
        ClickInRow(CreditCard, "Auto-clear");

        Fill("Cleared balance to reach", "0.01");
        Click("Find and clear");

        AssertDialog("Auto-clear: " + CreditCard);
        Assert.NotEmpty(FormErrors);
        AssertNoText("marked as cleared");
        Assert.Equal(0, CountSplits(CreditCard, ReconcileState.Cleared));
        AssertNoErrorPanel();
    }

    [Fact]
    public void A_balancing_entry_brings_the_difference_to_zero()
    {
        LoadDemoCompany(user: "controller");
        var (id, date, ending) = StartChecking();
        Click("Mark all up to statement date");
        Assert.False(IsEnabled("Balance..."));                  // nothing to balance
        Click("Statement information...");
        AssertDialog("Statement information");
        Fill("Ending balance", Plain2(ending - new Rational(25)));
        Click("Apply");
        AssertNoDialog();
        Assert.Equal("-25.00", Difference());
        int transactions = Read(book => book.Transactions.Count);

        Click("Balance...");
        AssertDialog("Post a balancing entry");
        PickAccount("Other account", "Expenses:Bank Service Charge");
        Click("Post entry");

        AssertNoDialog();
        AssertSuccess("Balancing entry posted.");
        Assert.Equal("0.00 (balanced)", Difference());
        Assert.Equal(transactions + 1, Read(book => book.Transactions.Count));
        Assert.Equal(ending - new Rational(25), BalanceAt(Checking, date));

        Click("Finish");
        AssertText("marked as reconciled.");
        Assert.Equal(ending - new Rational(25), Read(book => book.GetAccount(id).ReconciledBalance));
        AssertNoErrors();
    }

    [Fact]
    public void An_interest_payment_entered_from_the_window_is_posted_and_offered_for_marking()
    {
        LoadDemoCompany(user: "controller");
        var (id, date, ending) = StartChecking();
        Click("Mark all up to statement date");
        int rows = FindAll(".bk-rec-table tbody input[type=checkbox]").Count;

        Click("Enter interest payment...");
        AssertDialog("Interest payment");
        Click("Post entry");
        Assert.Equal("Enter a positive amount.", FieldError("Amount"));
        Assert.Equal("Choose the other account.", FieldError("Income account"));
        Fill("Amount", "3.21");
        PickAccount("Income account", "Income:Interest Income");
        Click("Post entry");

        AssertNoDialog();
        AssertSuccess("Interest payment posted.");
        Assert.Equal(rows + 1, FindAll(".bk-rec-table tbody input[type=checkbox]").Count);
        Assert.Equal(ending + Rational.Parse("3.21"), BalanceAt(Checking, date));
        Assert.Equal("0.00 (balanced)", Difference());         // the new line is offered unmarked
        Check($"Reconcile {Iso(date)} Interest Payment");
        Assert.Equal("-3.21", Difference());                   // the statement balance was not changed
        AssertNoErrors();
    }

    [Fact]
    public void After_reconciling_the_credit_card_a_payment_can_be_recorded()
    {
        LoadDemoCompany(user: "controller");
        Guid id = AccountId(CreditCard);
        RenderPageWith<ReconcileWindow>(new { AccountId = id });
        var date = DateOnly.Parse(ValueOf("Statement date"));
        Rational owed = -BalanceAt(CreditCard, date);
        Assert.True(owed.IsPositive);
        Assert.Equal(Plain2(owed), ValueOf("Ending balance"));
        Click("Start reconciling");
        AssertText("Charges");
        AssertText("Payments");
        Click("Mark all up to statement date");
        Assert.Equal("0.00 (balanced)", Difference());
        Click("Finish");

        AssertText("Pay the credit card?");
        Assert.Equal(Plain2(owed), ValueOf("Amount"));
        Rational checkingBefore = Read(book => book.Accounts.Single(a => a.FullName == Checking).Balance);
        Rational cardBefore = Read(book => book.GetAccount(id).Balance);
        Fill("Amount", "0");
        Click("Record payment");
        Assert.Equal("Enter a positive amount.", FieldError("Amount"));
        Fill("Amount", Plain2(owed));
        Assert.Equal(Checking, ValueOf("Pay from"));            // proposed: where the last payment came from
        Click("Record payment");

        AssertSuccess("Credit card payment recorded.");
        AssertNoText("Pay the credit card?");
        Assert.Equal(checkingBefore - owed, Read(book => book.Accounts.Single(a => a.FullName == Checking).Balance));
        Assert.Equal(cardBefore + owed, Read(book => book.GetAccount(id).Balance));
    }

    [Fact]
    public void Undo_last_reconciliation_restores_the_previous_statement()
    {
        LoadDemoCompany(user: "controller");
        var (id, date, ending) = StartChecking();
        var before = Read(book => (book.GetAccount(id).ReconciledBalance, StatementInfoStore.Read(book.GetAccount(id)).LastDate));
        Click("Mark all up to statement date");
        Click("Finish");
        Click("Reconcile history");

        Click("Undo last reconciliation");
        AssertDialog("Undo the last reconciliation?");
        Click("Undo");

        AssertSuccess("The last reconciliation was undone.");
        Assert.Equal(before, Read(book => (book.GetAccount(id).ReconciledBalance, StatementInfoStore.Read(book.GetAccount(id)).LastDate)));
        AssertText("Last statement date " + Iso(before.LastDate!.Value));
        Assert.Equal("Undone", TableRows("Reconcile history")[0][1]);
    }

    [Fact]
    public void An_auditor_cannot_reconcile()
    {
        LoadDemoCompany(user: "auditor");
        Guid id = AccountId(Checking);
        RenderPage<ReconcileAccounts>();
        AssertText("may not change the ledger");
        Assert.False(HasButton("Auto-clear"));
        Assert.Empty(FindAll("table a.btn-primary"));
        Assert.NotEmpty(FindAll("table a.btn"));               // History stays

        Navigate($"{AreaNav.Reconcile}/{id}");
        AssertText("Reconciling changes the book.");
        Assert.False(HasButton("Start reconciling"));
        AssertNoErrorPanel();
    }

    [Fact]
    public void Preferences_switch_auto_clear_off_in_the_window()
    {
        LoadDemoCompany(user: "controller");
        RenderPage<ReconcileAccounts>();
        Click("Preferences");
        AssertDialog("Reconcile preferences");
        Check("Enable auto-clear in the reconcile window", false);
        Check("Pre-mark cleared transactions when a reconciliation starts", false);
        Click("Save");
        AssertSuccess("Reconcile preferences saved.");
        Assert.False(Read(book => ReconcilePreferences.Load(book).EnableAutoClear));

        Click(Checking);
        Click("Start reconciling");
        Assert.False(HasButton("Auto-clear"));
        Assert.Empty(FindAll(".bk-rec-table tbody tr.bk-marked"));
        AssertNoErrors();
    }
}
