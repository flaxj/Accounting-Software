using AccountingSoftware.Web.Ledger.Pages;

namespace AccountingSoftware.Web.Ledger.Tests;

public class AccountsTests : LedgerTest
{
    private const string Table = "Chart of accounts";

    [Fact]
    public void Creating_an_account_with_an_opening_balance_posts_it_against_opening_balances()
    {
        LoadDemoCompany(user: "clerk");
        decimal equityBefore = Balance("Equity:Opening Balances");
        int accountsBefore = Read(b => b.Accounts.Count());
        RenderPage<Accounts>();

        Click("New account");
        AssertDialog("New account");
        Fill("Account name", "Petty cash 2");
        Fill("Account code", "1040");
        Fill("Account type", "Cash");
        Fill("Parent account", "Current Assets");
        Fill("Balance", "100/4");
        Fill("As of", Today);
        Click("Create account");

        AssertNoDialog();
        AssertSuccess("Account created.");
        Fill("Filter accounts", "Petty cash 2");
        var row = Assert.Single(TableRows(Table));
        Assert.Contains("Assets:Current Assets:Petty cash 2", row[0]);
        Assert.Equal("1040", row[1]);
        Assert.Equal("Cash", row[2]);
        Assert.Equal("25.00", row[5]);

        Assert.Equal(accountsBefore + 1, Read(b => b.Accounts.Count()));
        Assert.Equal(25m, Balance("Assets:Current Assets:Petty cash 2"));
        Assert.Equal(equityBefore - 25m, Balance("Equity:Opening Balances"));
        Assert.Equal(AccountType.Cash, Read(b => b.FindAccountByFullName("Assets:Current Assets:Petty cash 2")!.Type));
    }

    [Fact]
    public void An_account_needs_a_name()
    {
        LoadDemoCompany(user: "clerk");
        int before = Read(b => b.Accounts.Count());
        RenderPage<Accounts>();

        Click("New account");
        Click("Create account");

        Assert.Equal("Enter a name.", FieldError("Account name"));
        AssertDialog("New account");
        Assert.Empty(Toasts);
        Assert.Equal(before, Read(b => b.Accounts.Count()));
        AssertNoErrorPanel();
    }

    [Fact]
    public void A_second_account_with_the_same_name_at_the_same_place_is_refused()
    {
        LoadDemoCompany(user: "clerk");
        int before = Read(b => b.Accounts.Count());
        RenderPage<Accounts>();

        Click("New account");
        Fill("Account name", "Petty Cash");
        Fill("Account type", "Cash");
        Fill("Parent account", "Current Assets");
        Click("Create account");

        AssertDialog("New account");
        AssertInlineError("already an account named 'Petty Cash'");
        Assert.Equal(before, Read(b => b.Accounts.Count()));
        AssertNoErrorPanel();
    }

    [Fact]
    public void An_invalid_opening_balance_text_blocks_the_creation()
    {
        LoadDemoCompany(user: "clerk");
        int before = Read(b => b.Accounts.Count());
        RenderPage<Accounts>();

        Click("New account");
        Fill("Account name", "Float");
        Fill("Account type", "Cash");
        Fill("Balance", "12,,x");
        Click("Create account");

        AssertDialog("New account");
        AssertInlineError("Correct the highlighted amount first.");
        Assert.NotNull(FieldError("Balance"));
        Assert.Equal(before, Read(b => b.Accounts.Count()));

        Fill("Balance", "12");
        Click("Create account");
        AssertNoDialog();
        Assert.Equal(12m, Balance("Float"));
        AssertNoErrorPanel();
    }

    [Fact]
    public void An_opening_balance_in_the_closed_period_is_refused_before_the_account_exists()
    {
        LoadDemoCompany(user: "clerk");
        var locked = Read(b => AccountingSoftware.Reconciliation.PeriodLock.GetLockDate(b))!.Value;
        RenderPage<Accounts>();

        Click("New account");
        Fill("Account name", "Old float");
        Fill("Account type", "Cash");
        Fill("Balance", "50");
        Fill("As of", locked);
        Click("Create account");

        AssertDialog("New account");
        Assert.Contains("closed through " + Iso(locked), FieldError("As of"));
        Assert.False(AccountExists("Old float"));
        AssertNoErrorPanel();
    }

    [Fact]
    public void Editing_an_account_changes_name_code_and_description()
    {
        LoadDemoCompany(user: "clerk");
        var id = AccountId(PettyCash);
        RenderPage<Accounts>();

        Click("Edit Petty Cash");
        AssertDialog("Edit account");
        Assert.Equal("Petty Cash", ValueOf("Account name"));
        Fill("Account name", "Cash Box");
        Fill("Account code", "1030");
        Fill("Description", "Office cash box");
        Click("Save");

        AssertNoDialog();
        AssertSuccess("Account saved.");
        var account = Read(b => { var a = b.FindAccount(id)!; return (a.FullName, a.Code, a.Description); });
        Assert.Equal(("Assets:Current Assets:Cash Box", "1030", "Office cash box"), account);
        Fill("Filter accounts", "Cash Box");
        var row = Assert.Single(TableRows(Table));
        Assert.Equal("1030", row[1]);
        Assert.Equal("Office cash box", row[3]);
    }

    [Fact]
    public void The_edit_query_parameter_opens_the_edit_dialog_of_that_account()
    {
        LoadDemoCompany(user: "clerk");
        var id = AccountId(Savings);

        RenderPage<Accounts>("/ledger/accounts?edit=" + id);

        AssertDialog("Edit account");
        Assert.Equal("Savings Account", ValueOf("Account name"));
        Assert.Equal("1020", ValueOf("Account code"));
        Click("Cancel");
        AssertNoDialog();
        AssertNoErrors();
    }

    [Fact]
    public void Moving_an_account_to_another_parent_keeps_its_transactions()
    {
        LoadDemoCompany(user: "clerk");
        var id = AccountId(Savings);
        int splits = SplitCount(Savings);
        decimal balance = Balance(Savings);
        RenderPage<Accounts>();

        Click("Edit Savings Account");
        Fill("Parent account", "Assets:Investments");
        Click("Save");

        AssertNoDialog();
        AssertSuccess("Account saved.");
        Assert.Equal("Assets:Investments:Savings Account", Read(b => b.FindAccount(id)!.FullName));
        Assert.Equal(splits, SplitCount("Assets:Investments:Savings Account"));
        Assert.Equal(balance, Balance("Assets:Investments:Savings Account"));
        Fill("Filter accounts", "Savings Account");
        Assert.Contains("Assets:Investments:Savings Account", Assert.Single(TableRows(Table))[0]);
    }

    [Fact]
    public void An_account_can_be_moved_to_the_top_level()
    {
        LoadDemoCompany(user: "clerk");
        var id = AccountId(PettyCash);
        RenderPage<Accounts>();

        Click("Edit Petty Cash");
        Find("button[aria-label='Clear account']").MouseDown();      // the picker's clear button reacts to mousedown (no TestKit helper)
        Settle();
        Assert.Equal("", ValueOf("Parent account"));
        Click("Save");

        AssertNoDialog();
        AssertSuccess("Account saved.");
        Assert.Equal("Petty Cash", Read(b => b.FindAccount(id)!.FullName));
    }

    [Fact]
    public void Only_compatible_types_are_offered_for_an_existing_account()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<Accounts>();

        Click("Edit Petty Cash");

        var types = OptionsOf("Account type");
        Assert.Contains("Cash", types);
        Assert.Contains("Bank", types);
        Assert.DoesNotContain("Stock", types);
        Assert.DoesNotContain("Mutual fund", types);
        Assert.DoesNotContain("A/Receivable", types);
        Assert.DoesNotContain("A/Payable", types);
        Assert.DoesNotContain("Trading", types);
        AssertNoErrors();
    }

    [Fact]
    public void A_type_that_does_not_fit_the_parent_is_refused_and_nothing_changes()
    {
        LoadDemoCompany(user: "clerk");
        var id = AccountId(PettyCash);
        RenderPage<Accounts>();

        Click("Edit Petty Cash");
        Fill("Account name", "Renamed although refused");
        Fill("Account type", "Income");
        Click("Save");

        AssertDialog("Edit account");
        AssertInlineError("Income");
        Assert.DoesNotContain(Toasts, t => t.Level == ToastLevel.Success);
        var account = Read(b => { var a = b.FindAccount(id)!; return (a.FullName, a.Type); });
        Assert.Equal((PettyCash, AccountType.Cash), account);
        AssertNoErrorPanel();
    }

    [Fact]
    public void Moving_an_account_under_a_parent_of_an_incompatible_type_is_refused()
    {
        LoadDemoCompany(user: "clerk");
        var id = AccountId(PettyCash);
        RenderPage<Accounts>();

        Click("Edit Petty Cash");
        Fill("Parent account", "Expenses");
        Click("Save");

        AssertDialog("Edit account");
        AssertInlineError("Expense");
        Assert.Equal(PettyCash, Read(b => b.FindAccount(id)!.FullName));
        AssertNoErrorPanel();
    }

    [Fact]
    public void Type_and_parent_can_be_changed_together_when_the_result_is_consistent()
    {
        LoadDemoCompany(user: "clerk");
        var id = AccountId(PettyCash);
        RenderPage<Accounts>();

        Click("Edit Petty Cash");
        Fill("Account type", "Expense");
        Fill("Parent account", "Expenses");
        Click("Save");

        AssertNoDialog();
        AssertSuccess("Account saved.");
        var account = Read(b => { var a = b.FindAccount(id)!; return (a.FullName, a.Type); });
        Assert.Equal(("Expenses:Petty Cash", AccountType.Expense), account);
    }

    [Fact]
    public void A_new_sub_account_is_offered_only_the_types_that_fit_its_parent()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<Accounts>();

        Click("New sub-account of Expenses");

        AssertDialog("New account");
        Assert.Equal(new[] { "Income", "Expense" }, OptionsOf("Account type"));
        Assert.Equal("Expense", ValueOf("Account type"));
        Assert.Equal("Expenses", ValueOf("Parent account"));
        Fill("Account name", "Team events");
        Click("Create account");
        AssertNoDialog();
        Assert.Equal(AccountType.Expense, Read(b => b.FindAccountByFullName("Expenses:Team events")!.Type));
        AssertSuccess("Account created.");
    }

    [Fact]
    public void A_new_account_whose_type_does_not_fit_the_chosen_parent_is_refused()
    {
        LoadDemoCompany(user: "clerk");
        int before = Read(b => b.Accounts.Count());
        RenderPage<Accounts>();

        Click("New account");
        Fill("Account name", "Misplaced income");
        Fill("Account type", "Income");
        Fill("Parent account", "Assets");
        Click("Create account");

        AssertDialog("New account");
        Assert.NotEmpty(InlineErrors);
        Assert.Equal(before, Read(b => b.Accounts.Count()));
        AssertNoErrorPanel();
    }

    [Fact]
    public void An_account_without_transactions_is_deleted_after_confirmation()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<Accounts>();

        Click("Delete Petty Cash");
        AssertDialog("Delete account");
        AssertText("It has 0 splits in 0 transactions, 0 sub-accounts");
        Assert.True(AccountExists(PettyCash));                       // nothing happens before the confirmation
        Click("Delete account");

        AssertNoDialog();
        AssertSuccess("Account " + PettyCash + " deleted.");
        Assert.False(AccountExists(PettyCash));
        Fill("Filter accounts", "Petty Cash");
        Assert.Empty(TableRows(Table));
    }

    [Fact]
    public void Deleting_an_account_with_transactions_needs_a_target_and_moves_them_there()
    {
        LoadDemoCompany(user: "clerk");
        ExecuteElsewhere(b => b.CreateAccount("Courier", AccountType.Expense, b.DefaultCurrency, b.FindAccountByFullName("Expenses")));
        var first = Post("Courier run A", "Expenses:Courier", Checking, 40m);
        var second = Post("Courier run B", "Expenses:Courier", Checking, 60m);
        decimal miscBefore = Balance(Miscellaneous);
        int transactions = TransactionCount;
        RenderPage<Accounts>();

        Click("Delete Courier");
        AssertDialog("Delete account");
        AssertText("It has 2 splits in 2 transactions");
        Click("Delete account");                                     // no target chosen yet

        AssertDialog("Delete account");
        AssertInlineError("Choose the account the transactions move to.");
        Assert.True(AccountExists("Expenses:Courier"));
        Assert.Equal(2, SplitCount("Expenses:Courier"));

        Fill("Move transactions to", Miscellaneous);
        Click("Delete account");

        AssertNoDialog();
        AssertSuccess("Account Expenses:Courier deleted.");
        Assert.False(AccountExists("Expenses:Courier"));
        Assert.Equal(miscBefore + 100m, Balance(Miscellaneous));
        Assert.Equal(transactions, TransactionCount);
        Assert.Equal(Miscellaneous, Read(b => b.FindTransaction(first)!.Splits.Single(s => s.Value.IsPositive).Account!.FullName));
        Assert.Equal(Miscellaneous, Read(b => b.FindTransaction(second)!.Splits.Single(s => s.Value.IsPositive).Account!.FullName));
    }

    [Fact]
    public void Deleting_an_account_together_with_its_whole_transactions_states_what_is_lost()
    {
        LoadDemoCompany(user: "clerk");
        ExecuteElsewhere(b => b.CreateAccount("Courier", AccountType.Expense, b.DefaultCurrency, b.FindAccountByFullName("Expenses")));
        var first = Post("Courier run A", "Expenses:Courier", Checking, 40m);
        var second = Post("Courier run B", "Expenses:Courier", Checking, 60m);
        decimal checkingBefore = Balance(Checking);
        int transactions = TransactionCount;
        RenderPage<Accounts>();

        Click("Delete Courier");
        Check("Delete the whole transactions (including their splits in other accounts)");
        AssertText("2 transactions will be deleted completely, including their splits in other accounts.");
        Click("Delete account");

        AssertNoDialog();
        AssertSuccess("Account Expenses:Courier deleted.");
        Assert.False(AccountExists("Expenses:Courier"));
        Assert.Equal(transactions - 2, TransactionCount);
        Assert.True(Read(b => b.FindTransaction(first) is null && b.FindTransaction(second) is null));
        Assert.Equal(checkingBefore + 100m, Balance(Checking));
    }

    [Fact]
    public void An_account_with_transactions_in_the_closed_period_cannot_be_deleted_by_a_bookkeeper()
    {
        LoadDemoCompany(user: "clerk");
        const string doomed = "Income:Dividend Income";
        int splits = SplitCount(doomed);
        Assert.True(splits > 0);
        decimal balance = Balance(doomed), otherBalance = Balance("Income:Other Income");
        int otherSplits = SplitCount("Income:Other Income");
        RenderPage<Accounts>();

        Click("Delete Dividend Income");
        AssertDialog("Delete account");
        Assert.True(Field("Override read-only transactions and the closed period").HasAttribute("disabled"));
        Fill("Move transactions to", "Income:Other Income");
        Click("Delete account");

        AssertDialog("Delete account");
        Assert.NotEmpty(InlineErrors);
        Assert.DoesNotContain(Toasts, t => t.Level == ToastLevel.Success);
        Assert.True(AccountExists(doomed));
        Assert.Equal(splits, SplitCount(doomed));                    // refused as a whole: nothing was moved
        Assert.Equal(balance, Balance(doomed));
        Assert.Equal(otherSplits, SplitCount("Income:Other Income"));
        Assert.Equal(otherBalance, Balance("Income:Other Income"));
        AssertNoErrorPanel();
    }

    [Fact]
    public void An_approver_can_delete_an_account_with_closed_period_transactions_with_the_override()
    {
        LoadDemoCompany(user: "manager");
        const string doomed = "Income:Dividend Income";
        int splits = SplitCount(doomed);
        decimal balance = Balance(doomed), otherBalance = Balance("Income:Other Income");
        int otherSplits = SplitCount("Income:Other Income");
        RenderPage<Accounts>();

        Click("Delete Dividend Income");
        Fill("Move transactions to", "Income:Other Income");
        Check("Override read-only transactions and the closed period");
        Click("Delete account");

        AssertNoDialog();
        AssertSuccess("Account " + doomed + " deleted.");
        Assert.False(AccountExists(doomed));
        Assert.Equal(otherSplits + splits, SplitCount("Income:Other Income"));
        Assert.Equal(otherBalance + balance, Balance("Income:Other Income"));
        // the lifted period lock is on record
        Assert.True(Read(b => b.Journal.Entries.Any(e => e.Category == "reconciliation.period.lock-override" && e.User == "manager"
            && (e.Message ?? "").Contains("account deleted: " + doomed))));
    }

    [Fact]
    public void An_auditor_cannot_change_the_chart_of_accounts()
    {
        LoadDemoCompany(user: "auditor");
        RenderPage<Accounts>();

        Assert.False(IsEnabled("New account"));
        Assert.False(IsEnabled("Edit Petty Cash"));
        Assert.False(IsEnabled("Delete Petty Cash"));
        Assert.False(IsEnabled("Renumber codes..."));
        AssertNoErrors();
    }

    [Fact]
    public void The_filter_and_the_type_filter_narrow_the_tree_and_the_csv_export_lists_every_account()
    {
        LoadDemoCompany(user: "clerk");
        int all = Read(b => b.Accounts.Count());
        int banks = Read(b => b.Accounts.Count(a => a.Type == AccountType.Bank && !a.IsEffectivelyHidden));
        RenderPage<Accounts>();

        Assert.Equal(all, TableRows(Table).Count);
        Fill("Filter by account type", "Bank");
        Assert.Equal(banks, TableRows(Table).Count);
        Assert.All(TableRows(Table), r => Assert.Equal("Bank", r[2]));
        Fill("Filter by account type", "All types");
        Fill("Filter accounts", "1010");
        Assert.Contains(Checking, Assert.Single(TableRows(Table))[0]);

        Click("Export CSV");
        var csv = Assert.Single(Downloads);
        Assert.Equal("chart-of-accounts.csv", csv.FileName);
        Assert.Equal(all + 1, csv.Text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Contains("\"" + Checking + "\",\"1010\",Bank", csv.Text);
        AssertNoErrors();
    }
}
