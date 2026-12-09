using AccountingSoftware.Web.Ledger.Pages;

namespace AccountingSoftware.Web.Ledger.Tests;

/// <summary>Entering transactions in an account register: basic line, split mode, unbalanced entries, other currencies.</summary>
public class RegisterEntryTests : LedgerTest
{
    private const string Table = "Register of " + Checking;

    private void OpenChecking(string user = "clerk")
    {
        LoadDemoCompany(user: user);
        RenderPageWith<Register>(new { AccountId = AccountId(Checking) });
    }

    private IReadOnlyList<string> RowOf(string description) =>
        Assert.Single(TableRows(Table), r => r.Count > 2 && r[2] == description);

    [Fact]
    public void A_withdrawal_entered_on_the_basic_line_posts_two_splits_and_lowers_the_balance()
    {
        OpenChecking();
        decimal before = Balance(Checking), suppliesBefore = Balance(OfficeSupplies);
        int count = TransactionCount;
        Assert.Equal(before, TileAmount("Ending balance"));
        Assert.Equal(new[] { "Date", "Num", "Description", "Transfer", "R", "Deposit", "Withdrawal", "Balance", "Status" }, TableHeaders(Table));

        Fill("Date", Today);
        Fill("Num", "UI-1");
        Fill("Description", "Stationery for the UI test");
        Fill("Transfer", OfficeSupplies);
        Fill("Withdrawal", "125.50");
        Click("Enter transaction");

        AssertSuccess("Transaction entered.");
        Assert.Equal(before - 125.50m, TileAmount("Ending balance"));
        Assert.Equal(before - 125.50m, TileAmount("Present balance"));
        var row = RowOf("Stationery for the UI test");
        Assert.Equal(Iso(Today), row[0]);
        Assert.Equal("UI-1", row[1]);
        Assert.Equal(OfficeSupplies, row[3]);
        Assert.Equal("", row[5]);
        Assert.Equal("125.50", row[6]);
        Assert.Equal(before - 125.50m, Amount(row[7]));              // the running balance of the last row

        Assert.Equal(count + 1, TransactionCount);
        var txn = Read(b =>
        {
            var t = b.Transactions.Single(x => x.Description == "Stationery for the UI test");
            return (t.PostedDate, t.Num, t.EnteredBy, t.IsBalanced, Splits: t.Splits.Select(s => (s.Account!.FullName, s.Value.ToDecimal())).OrderBy(x => x.Item2).ToList());
        });
        Assert.Equal((Today, "UI-1", "clerk", true), (txn.PostedDate, txn.Num, txn.EnteredBy, txn.IsBalanced));
        Assert.Equal(new[] { (Checking, -125.50m), (OfficeSupplies, 125.50m) }, txn.Splits);
        Assert.Equal(before - 125.50m, Balance(Checking));
        Assert.Equal(suppliesBefore + 125.50m, Balance(OfficeSupplies));

        // the entry line is ready for the next transaction
        Assert.Equal("", ValueOf("Description"));
        Assert.Equal("", ValueOf("Withdrawal"));
        Assert.Equal("", ValueOf("Transfer"));
        Assert.Equal(Iso(Today), ValueOf("Date"));
    }

    [Fact]
    public void A_deposit_with_arithmetic_raises_the_balance()
    {
        OpenChecking();
        decimal before = Balance(Checking);

        Fill("Date", Today);
        Fill("Description", "Refund of three licences");
        Fill("Transfer", "Income:Other Income");
        Fill("Deposit", "12.50*3");
        Assert.Equal("37.50", ValueOf("Deposit"));
        Click("Enter transaction");

        AssertSuccess("Transaction entered.");
        Assert.Equal(before + 37.50m, Balance(Checking));
        Assert.Equal(before + 37.50m, TileAmount("Ending balance"));
        Assert.Equal("37.50", RowOf("Refund of three licences")[5]);
    }

    [Fact]
    public void Entering_a_deposit_clears_a_withdrawal_typed_before()
    {
        OpenChecking();

        Fill("Withdrawal", "10");
        Fill("Deposit", "20");

        Assert.Equal("", ValueOf("Withdrawal"));
        Assert.Equal("20.00", ValueOf("Deposit"));
        AssertNoErrors();
    }

    [Fact]
    public void A_multi_split_transaction_is_entered_in_split_mode()
    {
        OpenChecking();
        decimal before = Balance(Checking), supplies = Balance(OfficeSupplies), meals = Balance(Meals);

        Fill("Date", Today);
        Fill("Description", "Team offsite");
        Click("Split...");
        Assert.Equal(Checking, ValueOf("Split 1 account"));
        Fill("Split 1 credit", "150");
        Fill("Split 2 account", OfficeSupplies);
        Fill("Split 2 debit", "100");
        Fill("Split 2 memo", "flip charts");
        AssertText("Out of balance by 50.00 USD");
        Click("Add split");
        Fill("Split 3 account", Meals);
        Fill("Split 3 debit", "50");
        Fill("Split 3 memo", "lunch");
        AssertText("Balanced");
        AssertNoText("Out of balance");
        Click("Enter transaction");

        AssertSuccess("Transaction entered.");
        var splits = Read(b => b.Transactions.Single(x => x.Description == "Team offsite").Splits
            .Select(s => (s.Account!.FullName, s.Value.ToDecimal(), s.Memo)).OrderBy(x => x.Item2).ToList());
        Assert.Equal(new[] { (Checking, -150m, ""), (Meals, 50m, "lunch"), (OfficeSupplies, 100m, "flip charts") }, splits);
        Assert.Equal(before - 150m, Balance(Checking));
        Assert.Equal(supplies + 100m, Balance(OfficeSupplies));
        Assert.Equal(meals + 50m, Balance(Meals));
        Assert.Equal(before - 150m, TileAmount("Ending balance"));
        var row = RowOf("Team offsite");
        Assert.Equal("150.00", row[6]);
        Assert.Contains("Split Transaction", row[3]);
    }

    [Fact]
    public void An_unbalanced_entry_asks_how_to_balance_and_saves_nothing_until_decided()
    {
        OpenChecking();
        int count = TransactionCount;
        decimal before = Balance(Checking);

        Fill("Date", Today);
        Fill("Description", "Lopsided");
        Click("Split...");
        Fill("Split 1 credit", "150");
        Fill("Split 2 account", OfficeSupplies);
        Fill("Split 2 debit", "100");
        Click("Enter transaction");

        Assert.True(Exists("[role=alertdialog][aria-label='Rebalance transaction']"));
        AssertText("The transaction is out of balance by 50.00 USD.");
        Assert.False(IsEnabled("Enter transaction"));
        Assert.Equal(count, TransactionCount);
        Assert.Empty(Toasts);

        // going back keeps what was typed and still saves nothing
        Check("Balance it manually (go back to the transaction)");
        Click("Continue");
        Assert.False(Exists("[role=alertdialog]"));
        Assert.Equal("150.00", ValueOf("Split 1 credit"));
        Assert.Equal("100.00", ValueOf("Split 2 debit"));
        Assert.Equal("Lopsided", ValueOf("Description"));
        Assert.Equal(count, TransactionCount);

        // letting the program balance it books the difference on the imbalance account
        Click("Enter transaction");
        Check("Let the program add an adjusting split (Imbalance account)");
        Click("Continue");

        AssertSuccess("Transaction entered.");
        Assert.Equal(count + 1, TransactionCount);
        var splits = Read(b => b.Transactions.Single(x => x.Description == "Lopsided").Splits
            .Select(s => (s.Account!.FullName, s.Value.ToDecimal())).OrderBy(x => x.Item2).ToList());
        Assert.Equal(new[] { (Checking, -150m), ("Imbalance-USD", 50m), (OfficeSupplies, 100m) }, splits);
        Assert.True(Read(b => b.Transactions.Single(x => x.Description == "Lopsided").IsBalanced));
        Assert.Equal(before - 150m, Balance(Checking));
    }

    [Fact]
    public void An_unbalanced_entry_can_be_balanced_by_adjusting_the_other_account()
    {
        OpenChecking();

        Fill("Date", Today);
        Fill("Description", "Adjust other");
        Click("Split...");
        Fill("Split 1 credit", "150");
        Fill("Split 2 account", OfficeSupplies);
        Fill("Split 2 debit", "100");
        Click("Enter transaction");
        Check("Adjust the split total of the other account");
        Click("Continue");

        AssertSuccess("Transaction entered.");
        var splits = Read(b => b.Transactions.Single(x => x.Description == "Adjust other").Splits
            .Select(s => (s.Account!.FullName, s.Value.ToDecimal())).OrderBy(x => x.Item2).ToList());
        Assert.Equal(new[] { (Checking, -150m), (OfficeSupplies, 150m) }, splits);
    }

    [Fact]
    public void The_difference_of_an_unbalanced_entry_can_be_put_on_a_new_split()
    {
        OpenChecking();

        Fill("Date", Today);
        Fill("Description", "Difference on a new split");
        Click("Split...");
        Fill("Split 1 credit", "150");
        Fill("Split 2 account", OfficeSupplies);
        Fill("Split 2 debit", "100");
        Click("Put the difference on a new split");

        Assert.Equal("50.00", ValueOf("Split 3 debit"));
        AssertText("Balanced");
        Fill("Split 3 account", Miscellaneous);
        Click("Enter transaction");

        AssertSuccess("Transaction entered.");
        Assert.False(Exists("[role=alertdialog]"));
        var splits = Read(b => b.Transactions.Single(x => x.Description == "Difference on a new split").Splits
            .Select(s => (s.Account!.FullName, s.Value.ToDecimal())).OrderBy(x => x.Item2).ToList());
        Assert.Equal(new[] { (Checking, -150m), (Miscellaneous, 50m), (OfficeSupplies, 100m) }, splits);
    }

    [Fact]
    public void A_basic_line_without_a_transfer_account_is_unbalanced_and_asks()
    {
        OpenChecking();
        int count = TransactionCount;

        Fill("Date", Today);
        Fill("Description", "No other side");
        Fill("Withdrawal", "80");
        Click("Enter transaction");

        Assert.True(Exists("[role=alertdialog][aria-label='Rebalance transaction']"));
        AssertText("out of balance by 80.00 USD");
        Assert.Equal(count, TransactionCount);
        Click("Cancel");
        Assert.False(Exists("[role=alertdialog]"));
        Assert.Equal(count, TransactionCount);
        Assert.Equal("80.00", ValueOf("Withdrawal"));
        AssertNoErrors();
    }

    [Fact]
    public void A_transaction_needs_an_amount_and_a_date()
    {
        OpenChecking();
        int count = TransactionCount;

        Fill("Description", "Nothing");
        Click("Enter transaction");
        AssertInlineError("Enter an amount.");

        Fill("Withdrawal", "5");
        Fill("Date", "");
        Click("Enter transaction");
        AssertInlineError("Enter the posting date.");

        Assert.Equal(count, TransactionCount);
        Assert.Empty(Toasts);
        AssertNoErrorPanel();
    }

    [Fact]
    public void Invalid_amount_text_blocks_saving_until_it_is_corrected()
    {
        OpenChecking();
        int count = TransactionCount;

        Fill("Date", Today);
        Fill("Description", "Typo in the amount");
        Fill("Transfer", OfficeSupplies);
        Fill("Withdrawal", "12..5x");
        Assert.NotNull(FieldError("Withdrawal"));
        Click("Enter transaction");

        AssertInlineError("Correct the highlighted amount first.");
        Assert.Equal(count, TransactionCount);

        Fill("Withdrawal", "12.50");
        Click("Enter transaction");
        AssertToast("Transaction entered.", ToastLevel.Success);
        Assert.Equal(count + 1, TransactionCount);
        Assert.Equal(-12.50m, Read(b => b.Transactions.Single(x => x.Description == "Typo in the amount").Splits.Single(s => s.Account!.FullName == Checking).Value.ToDecimal()));
        AssertNoErrors();
    }

    [Fact]
    public void A_split_in_another_currency_takes_a_rate_and_calculates_the_quantity()
    {
        LoadDemoCompany(user: "clerk");
        ExecuteElsewhere(b => b.CreateAccount("Euro Account", AccountType.Bank, b.Commodities.Lookup("CURRENCY", "EUR"), b.FindAccountByFullName("Assets:Current Assets")));
        const string euro = "Assets:Current Assets:Euro Account";
        decimal before = Balance(Checking);
        RenderPageWith<Register>(new { AccountId = AccountId(Checking) });

        Fill("Date", Today);
        Fill("Description", "Buy euros");
        Click("Split...");
        Fill("Split 1 credit", "110");
        Fill("Split 2 account", euro);
        AssertText("EUR account in a USD transaction");
        Fill("Split 2 debit", "110");
        Fill("Split 2 exchange rate", "1.1");
        Assert.Equal("100.00", ValueOf("Split 2 quantity"));
        AssertText("Balanced");
        Click("Enter transaction");

        AssertSuccess("Transaction entered.");
        var split = Read(b =>
        {
            var s = b.Transactions.Single(x => x.Description == "Buy euros").Splits.Single(x => x.Account!.FullName == euro);
            return (Amount: s.Amount.ToDecimal(), Value: s.Value.ToDecimal(), Currency: s.Transaction.Currency.Mnemonic);
        });
        Assert.Equal((100m, 110m, "USD"), split);
        Assert.Equal(100m, Balance(euro));
        Assert.Equal(before - 110m, Balance(Checking));

        // the euro register shows the quantity in its own currency
        Navigate("/ledger/register/" + AccountId(euro));
        Assert.Equal(100m, TileAmount("Ending balance"));
        Assert.Contains("EUR", TileText("Ending balance"));
        AssertNoErrors();
    }

    [Fact]
    public void Quantity_and_rate_give_the_amount_of_a_foreign_split()
    {
        LoadDemoCompany(user: "clerk");
        ExecuteElsewhere(b => b.CreateAccount("Euro Account", AccountType.Bank, b.Commodities.Lookup("CURRENCY", "EUR"), b.FindAccountByFullName("Assets:Current Assets")));
        const string euro = "Assets:Current Assets:Euro Account";
        RenderPageWith<Register>(new { AccountId = AccountId(Checking) });

        Fill("Date", Today);
        Fill("Description", "Buy 200 euros");
        Fill("Transfer", euro);                                      // a foreign account switches the line to split mode
        Assert.True(HasField("Split 2 quantity"));
        Fill("Split 2 quantity", "200");
        Fill("Split 2 exchange rate", "1.25");
        Assert.Equal("250.00", ValueOf("Split 2 debit"));
        Fill("Split 1 credit", "250");
        Click("Enter transaction");

        AssertSuccess("Transaction entered.");
        Assert.Equal(200m, Balance(euro));
        Assert.Equal(250m, Read(b => b.FindAccountByFullName(euro)!.Splits.Single().Value.ToDecimal()));
    }

    [Fact]
    public void A_foreign_split_without_quantity_or_rate_is_refused_when_no_price_is_known()
    {
        LoadDemoCompany(user: "clerk");
        ExecuteElsewhere(b => b.CreateAccount("Euro Account", AccountType.Bank, b.Commodities.Lookup("CURRENCY", "EUR"), b.FindAccountByFullName("Assets:Current Assets")));
        const string euro = "Assets:Current Assets:Euro Account";
        int count = TransactionCount;
        RenderPageWith<Register>(new { AccountId = AccountId(Checking) });

        Fill("Date", Today);
        Fill("Description", "Euros without a rate");
        Click("Split...");
        Fill("Split 1 credit", "110");
        Fill("Split 2 account", euro);
        Fill("Split 2 debit", "110");
        Click("Enter transaction");

        AssertInlineError("Enter the quantity or the rate for " + euro);
        Assert.Equal(count, TransactionCount);
        Assert.Equal(0m, Balance(euro));
        AssertNoErrorPanel();
    }

    [Fact]
    public void Quick_fill_copies_the_last_transaction_with_the_same_description()
    {
        OpenChecking();
        var last = Read(b => b.FindAccountByFullName(Checking)!.Splits.Select(s => s.Transaction)
            .Where(t => t.Description == "Payroll").OrderBy(t => t.PostedDate).Last().Splits.Count);
        Assert.Equal(3, last);

        Fill("Date", Today);
        Fill("Description", "Payroll");

        AssertToast("Filled in from the last transaction with this description.");
        Assert.True(HasField("Split 3 account"));                    // three splits: shown in split mode
        Assert.Equal(Checking, ValueOf("Split 1 account"));
        AssertText("Balanced");
        Assert.NotEqual("", ValueOf("Split 1 credit"));
        AssertNoErrors();
    }

    [Fact]
    public void The_transfer_dialog_moves_money_between_two_accounts()
    {
        OpenChecking();
        decimal checking = Balance(Checking), savings = Balance(Savings);

        Click("Transfer...");
        AssertDialog("Transfer funds");
        Assert.Equal(Checking, ValueOf("Transfer from"));
        Click("Transfer");
        AssertInlineError("Choose both accounts.");

        Fill("Transfer to", Savings);
        Fill("Amount (in the from account's commodity)", "500");
        Fill("Date", Today);
        Fill("Description", "Move to savings");
        Click("Transfer");

        AssertNoDialog();
        AssertSuccess("Transfer entered.");
        Assert.Equal(checking - 500m, Balance(Checking));
        Assert.Equal(savings + 500m, Balance(Savings));
        Assert.Equal(checking - 500m, TileAmount("Ending balance"));
        Assert.Equal("500.00", RowOf("Move to savings")[6]);
    }

    [Fact]
    public void New_transaction_opens_the_full_editor_in_a_dialog_and_shows_the_saved_transaction()
    {
        OpenChecking();
        decimal before = Balance(Checking);

        Click("New transaction");
        AssertDialog("New transaction");
        Fill("Date", Today);
        Fill("Description", "Dialog entry");
        Fill("Notes", "entered in the dialog");
        Assert.Equal(Checking, ValueOf("Split 1 account"));
        Fill("Split 1 debit", "75");
        Fill("Split 2 account", "Income:Other Income");
        Fill("Split 2 credit", "75");
        Click("Enter transaction");

        AssertSuccess("Transaction entered.");
        AssertDialog("Transaction");                                 // the details of the new transaction
        AssertText("Dialog entry");
        AssertText("entered in the dialog");
        AssertText("Not approved");
        Click("Close dialog");
        AssertNoDialog();
        Assert.Equal(before + 75m, Balance(Checking));
        Assert.Equal("75.00", RowOf("Dialog entry")[5]);
    }

    [Fact]
    public void An_auditor_can_read_the_register_but_not_enter_transactions()
    {
        OpenChecking(user: "auditor");

        Assert.False(IsEnabled("New transaction"));
        Assert.False(IsEnabled("Transfer..."));
        Assert.False(HasButton("Enter transaction"));
        AssertText("Auditor cannot enter transactions.");
        Assert.NotEmpty(TableRows(Table));
        AssertNoErrors();
    }

    [Fact]
    public void A_placeholder_account_shows_no_entry_line()
    {
        LoadDemoCompany(user: "clerk");
        RenderPageWith<Register>(new { AccountId = AccountId("Assets:Current Assets") });

        AssertText("This is a placeholder account");
        Assert.False(HasButton("Enter transaction"));
        Assert.False(IsEnabled("New transaction"));
        AssertNoErrors();
    }

    [Fact]
    public void Rendering_the_register_twice_changes_nothing_and_another_user_s_entry_appears_by_itself()
    {
        LoadDemoCompany(user: "clerk");
        var id = AccountId(Checking);
        long version = Host.Version;
        Prerender<Register>("/ledger/register/" + id);
        Assert.Equal(version, Host.Version);
        RenderPageWith<Register>(new { AccountId = id });
        Assert.Equal(version, Host.Version);
        decimal before = Balance(Checking);

        Fill("Description", "Half typed");
        Post("Entered by the cashier elsewhere", Checking, "Income:Other Income", 10m, user: "cashier");

        Assert.Equal(before + 10m, TileAmount("Ending balance"));
        Assert.Equal("10.00", RowOf("Entered by the cashier elsewhere")[5]);
        Assert.Equal("Half typed", ValueOf("Description"));          // the reload does not wipe the entry line
        AssertNoErrors();
    }

    [Fact]
    public void Going_to_another_register_shows_that_account()
    {
        LoadDemoCompany(user: "clerk");
        RenderPageWith<Register>(new { AccountId = AccountId(Checking) });

        Navigate("/ledger/register/" + AccountId(Savings));

        Assert.Equal(Balance(Savings), TileAmount("Ending balance"));
        Assert.NotEmpty(TableRows("Register of " + Savings));
        AssertNoErrors();
    }

    [Fact]
    public void Date_filter_and_status_filter_narrow_the_register()
    {
        OpenChecking();
        var (from, to) = Read(b => { int fy = b.Clock.Today().Year - 1; return (new DateOnly(fy, 3, 1), new DateOnly(fy, 3, 31)); });
        int expected = Read(b => b.FindAccountByFullName(Checking)!.Splits.Count(s => s.Transaction.PostedDate >= from && s.Transaction.PostedDate <= to));
        Assert.True(expected is > 0 and < 50);

        Fill("Show from date", from);
        Fill("Show to date", to);

        Assert.Equal(expected, TableRows(Table).Count);
        Assert.All(TableRows(Table), r => Assert.StartsWith(Iso(from)[..7], r[0]));

        Fill("Status", "Not reconciled");
        int open = Read(b => b.FindAccountByFullName(Checking)!.Splits.Count(s => s.Transaction.PostedDate >= from && s.Transaction.PostedDate <= to && s.ReconcileState == ReconcileState.NotReconciled));
        Assert.Equal(open, TableRows(Table).Count);
        Click("Reset");
        AssertText("of " + SplitCount(Checking));
        AssertNoErrors();
    }
}
