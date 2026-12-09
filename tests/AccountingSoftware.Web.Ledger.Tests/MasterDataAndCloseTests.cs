using AccountingSoftware.Reconciliation;
using AccountingSoftware.Web.Ledger.Pages;

namespace AccountingSoftware.Web.Ledger.Tests;

/// <summary>Commodities and prices, the integrity check with its repair, the period close and the new-book wizard.</summary>
public class MasterDataAndCloseTests : LedgerTest
{
    // ---------------------------------------------------------------- commodities and prices

    [Fact]
    public void A_commodity_is_added_and_then_priced()
    {
        LoadDemoCompany(user: "clerk");
        int prices = Read(b => b.Prices.All.Count());
        RenderPage<Commodities>();

        Click("New commodity");
        AssertDialog("New commodity");
        Fill("Namespace / exchange", "NYSE");
        Fill("Symbol / abbreviation", "ZEB");
        Fill("Full name", "Zebra Holdings");
        Fill("Fraction traded", "1/10000");
        Click("Create commodity");

        AssertNoDialog();
        AssertSuccess("Commodity created.");
        var created = Read(b => { var c = b.Commodities.Lookup("NYSE", "ZEB"); return c is null ? default : (c.FullName, c.Fraction); });
        Assert.Equal(("Zebra Holdings", 10000), created);
        Fill("Filter by symbol or name", "ZEB");
        var row = Assert.Single(TableRows("Commodities"));
        Assert.Equal(new[] { "NYSE", "ZEB", "Zebra Holdings" }, row.Take(3));
        Assert.Equal("1/10000", row[4]);

        // price it
        Navigate("/ledger/prices");
        Click("Add price");
        AssertDialog("Add price");
        Fill("Commodity", "NYSE::ZEB");
        Fill("Priced in", "CURRENCY::USD");
        Fill("Date", Today);
        Fill("Price", "12.3456");
        Fill("Type", "Net asset value");
        Click("Save price");

        AssertNoDialog();
        AssertToast("Price saved.", ToastLevel.Success);
        Assert.Equal(prices + 1, Read(b => b.Prices.All.Count()));
        var price = Read(b => b.Prices.All.Single(p => p.Commodity.Mnemonic == "ZEB"));
        Assert.Equal((12.3456m, Today, "USD"), (price.Value.ToDecimal(), price.Date, price.Currency.Mnemonic));
        Fill("Filter prices", "ZEB");
        row = Assert.Single(TableRows("Prices"));
        Assert.Equal(Iso(Today), row[0]);
        Assert.StartsWith("12.3456", row[3]);
        AssertNoErrorPanel();
    }

    [Fact]
    public void A_commodity_needs_namespace_and_symbol_and_must_be_new()
    {
        LoadDemoCompany(user: "clerk");
        int before = Read(b => b.Commodities.All.Count());
        RenderPage<Commodities>();

        Click("New commodity");
        Click("Create commodity");
        Assert.NotNull(FieldError("Symbol / abbreviation"));
        AssertDialog("New commodity");

        Fill("Namespace / exchange", "NASDAQ");
        Fill("Symbol / abbreviation", "ACME");
        Click("Create commodity");

        AssertDialog("New commodity");
        Assert.NotEmpty(InlineErrors);
        Assert.Equal(before, Read(b => b.Commodities.All.Count()));
        AssertNoErrorPanel();
    }

    [Fact]
    public void A_price_needs_a_value_and_saving_the_same_day_again_replaces_it()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<Prices>();
        int before = Read(b => b.Prices.All.Count());

        Click("Add price");
        Fill("Commodity", "NASDAQ::ACME");
        Fill("Priced in", "CURRENCY::USD");
        Fill("Date", Today);
        Click("Save price");
        AssertDialog("Add price");
        Assert.NotEmpty(InlineErrors);
        Assert.Equal(before, Read(b => b.Prices.All.Count()));

        Fill("Price", "40");
        Click("Save price");
        AssertNoDialog();
        Assert.Equal(before + 1, Read(b => b.Prices.All.Count()));

        Click("Add price");
        Fill("Commodity", "NASDAQ::ACME");
        Fill("Priced in", "CURRENCY::USD");
        Fill("Date", Today);
        Fill("Price", "41.5");
        Click("Save price");
        AssertNoDialog();
        Assert.Equal(before + 1, Read(b => b.Prices.All.Count()));   // one price per pair and day
        Assert.Equal(41.5m, Read(b => b.Prices.All.Single(p => p.Commodity.Mnemonic == "ACME" && p.Date == b.Clock.Today()).Value.ToDecimal()));
        AssertNoErrorPanel();
    }

    [Fact]
    public void An_unused_commodity_is_removed_after_confirmation_and_a_used_one_is_kept()
    {
        LoadDemoCompany(user: "clerk");
        ExecuteElsewhere(b => b.Commodities.Add("NYSE", "GONE", "Soon gone", 100));
        RenderPage<Commodities>();

        Click("Remove NYSE::GONE");
        Assert.True(Read(b => b.Commodities.Lookup("NYSE", "GONE") is not null));   // asked first
        Click("Remove");
        Assert.True(Read(b => b.Commodities.Lookup("NYSE", "GONE") is null));
        AssertNoErrors();

        Click("Remove NASDAQ::ACME");                                // used by an account and by prices
        Click("Remove");
        Assert.NotEmpty(ErrorToasts);
        Assert.True(Read(b => b.Commodities.Lookup("NASDAQ", "ACME") is not null));
        AssertNoErrorPanel();
    }

    // ---------------------------------------------------------------- integrity check

    [Fact]
    public void The_integrity_check_of_the_demo_book_is_clean()
    {
        LoadDemoCompany(user: "clerk");
        long version = Host.Version;
        RenderPage<Integrity>();
        AssertText("Not checked yet");
        Assert.False(IsEnabled("Repair fixable findings"));

        Click("Check (dry run)");

        Assert.Equal("Clean", TileText("Result"));
        Assert.Equal("0", TileText("Errors"));
        AssertText("No findings");
        Assert.False(IsEnabled("Repair fixable findings"));
        Assert.Equal(version, Host.Version);                         // the check changes nothing
        AssertNoErrors();
    }

    /// <summary>Leaves a reversal whose original is gone: a finding the scrubber can repair.</summary>
    private Guid ArrangeDanglingReversal()
    {
        var original = Post("Reversed and then deleted", OfficeSupplies, Checking, 10m);
        Guid reversal = Guid.Empty;
        ExecuteElsewhere(b => reversal = b.FindTransaction(original)!.Reverse(b.Clock.Today()).Id);
        ExecuteElsewhere(b => b.FindTransaction(original)!.Delete());
        Assert.NotNull(Read(b => b.FindTransaction(reversal)!.ReversalOf));
        return reversal;
    }

    [Fact]
    public void A_finding_is_listed_by_the_check_and_repaired_after_confirmation()
    {
        LoadDemoCompany(user: "clerk");
        var reversal = ArrangeDanglingReversal();
        RenderPage<Integrity>();

        Click("Check (dry run)");

        Assert.Equal("Clean", TileText("Result"));                   // an informational finding: nothing is wrong with the figures
        Assert.Equal("0", TileText("Errors"));
        Assert.Equal("1", TileText("Fixable"));
        var finding = Assert.Single(TableRows("Integrity findings"));
        Assert.Equal("Info", finding[0]);
        Assert.Contains("Reversal link to a missing transaction", string.Join(" ", finding));
        Assert.Equal("Automatic", finding[4]);
        Assert.NotNull(Read(b => b.FindTransaction(reversal)!.ReversalOf));          // dry run: nothing repaired

        Click("Repair fixable findings");
        AssertDialog("Repair the book?");
        Assert.NotNull(Read(b => b.FindTransaction(reversal)!.ReversalOf));
        Click("Repair");

        AssertNoDialog();
        AssertSuccess("1 findings repaired.");
        Assert.Null(Read(b => b.FindTransaction(reversal)!.ReversalOf));
        Assert.Equal("1", TileText("Repaired"));
        Assert.Equal("Repaired", Assert.Single(TableRows("Integrity findings"))[4]);
        Assert.False(IsEnabled("Repair fixable findings"));

        ClearToasts();
        Click("Check (dry run)");
        Assert.Equal("Clean", TileText("Result"));
        AssertNoErrors();
    }

    [Fact]
    public void A_check_that_the_book_has_outrun_cannot_be_repaired_until_it_is_run_again()
    {
        LoadDemoCompany(user: "clerk");
        ArrangeDanglingReversal();
        RenderPage<Integrity>();
        Click("Check (dry run)");
        Assert.True(IsEnabled("Repair fixable findings"));

        Post("Change elsewhere", OfficeSupplies, Checking, 1m, user: "cashier");

        AssertText("The book has changed since this check. Run it again for current results.");
        Assert.False(IsEnabled("Repair fixable findings"));
        Click("Check (dry run)");
        Assert.True(IsEnabled("Repair fixable findings"));
        AssertNoErrors();
    }

    [Fact]
    public void An_auditor_can_check_but_not_repair()
    {
        LoadDemoCompany(user: "auditor");
        var reversal = ArrangeDanglingReversal();
        RenderPage<Integrity>();

        Click("Check (dry run)");

        Assert.Equal("1", TileText("Fixable"));
        Assert.False(IsEnabled("Repair fixable findings"));
        Assert.NotNull(Read(b => b.FindTransaction(reversal)!.ReversalOf));
        AssertNoErrors();
    }

    // ---------------------------------------------------------------- period close

    [Fact]
    public void Closing_a_period_creates_the_closing_entries_and_locks_it()
    {
        LoadDemoCompany(user: "manager");
        var date = new DateOnly(Today.Year - 1, 12, 31);
        var (income, expenses) = Read(b =>
        {
            var q = new BalanceQuery { AsOf = date, IncludeDescendants = true };
            return (b.FindAccountByFullName("Income")!.GetBalance(q).ToDecimal(), b.FindAccountByFullName("Expenses")!.GetBalance(q).ToDecimal());
        });
        Assert.True(income < 0 && expenses > 0);
        decimal retained = Balance("Equity:Retained Earnings");
        int closes = Read(b => new PeriodCloseAssistant(b).Records.Count);
        int transactions = TransactionCount;
        RenderPage<PeriodClose>();
        Assert.Equal(Iso(date), ValueOf("Closing date"));            // the next yearly close is proposed
        Assert.Equal(Iso(date.AddYears(-1)), TileText("Period locked through"));

        Fill("Title", "FY " + date.Year);
        Click("Close the period");
        AssertDialog("Close the period?");
        Assert.Equal(transactions, TransactionCount);                // only asked so far
        Click("Close period");

        AssertNoDialog();
        AssertSuccess("Period closed through " + Iso(date) + ".");
        Assert.Equal(Iso(date), TileText("Period locked through"));
        Assert.Equal(Iso(date), TileText("Last closing date"));
        Assert.Equal(date, Read(b => PeriodLock.GetLockDate(b)));
        Assert.Equal(closes + 1, Read(b => new PeriodCloseAssistant(b).Records.Count));

        var closing = Read(b => b.Transactions.Where(t => t.IsClosing && t.PostedDate == date)
            .Select(t => t.Splits.Where(s => s.Account!.FullName == "Equity:Retained Earnings").Sum(s => s.Value.ToDecimal())).ToList());
        Assert.NotEmpty(closing);
        Assert.Equal(transactions + closing.Count, TransactionCount);
        Assert.Equal(income + expenses, closing.Sum());              // the net result moved to equity
        Assert.Equal(retained + income + expenses, Balance("Equity:Retained Earnings"));
        var q2 = new BalanceQuery { AsOf = date, IncludeDescendants = true };
        Assert.Equal(0m, Read(b => b.FindAccountByFullName("Income")!.GetBalance(q2).ToDecimal()));
        Assert.Equal(0m, Read(b => b.FindAccountByFullName("Expenses")!.GetBalance(q2).ToDecimal()));

        var record = TableRows("Period closes")[0];
        Assert.Equal(Iso(date), record[0]);
        Assert.Equal("FY " + date.Year, record[1]);
        Assert.Contains("Locked", record[5]);
        Assert.Contains("manager", record[6]);
        Assert.Equal(Iso(date.AddYears(1)), ValueOf("Closing date")); // the following period is proposed next ...
        AssertText("The next yearly closing date, " + Iso(date.AddYears(1)) + ", cannot be closed yet: The closing date must not be in the future.");
        Assert.False(IsEnabled("Close the period"));                 // ... as a notice, and it cannot be closed before its end
    }

    [Fact]
    public void The_last_close_is_reopened_after_confirmation()
    {
        LoadDemoCompany(user: "manager");
        var date = new DateOnly(Today.Year - 1, 12, 31);
        RenderPage<PeriodClose>();
        Click("Close the period");
        Click("Close period");
        int transactions = TransactionCount;
        int closingEntries = Read(b => b.Transactions.Count(t => t.IsClosing && t.PostedDate == date));
        Assert.True(closingEntries > 0);
        ClearToasts();

        Click("Reopen");
        AssertDialog("Reopen the last close?");
        Assert.Equal(transactions, TransactionCount);
        Click("Reopen");

        AssertNoDialog();
        AssertSuccess("The close of " + Iso(date) + " was reopened.");
        Assert.Equal(transactions - closingEntries, TransactionCount);
        Assert.Equal(date.AddYears(-1), Read(b => PeriodLock.GetLockDate(b)));
        Assert.Equal(Iso(date.AddYears(-1)), TileText("Period locked through"));
        Assert.DoesNotContain(TableRows("Period closes"), r => r[0] == Iso(date));
    }

    [Fact]
    public void A_closing_date_inside_the_closed_period_is_refused()
    {
        LoadDemoCompany(user: "manager");
        var locked = Read(b => PeriodLock.GetLockDate(b)!.Value);
        int closes = Read(b => new PeriodCloseAssistant(b).Records.Count);
        RenderPage<PeriodClose>();

        Fill("Closing date", locked.AddMonths(-1));

        Assert.NotEmpty(InlineErrors);
        Assert.False(IsEnabled("Close the period"));
        Assert.Equal(closes, Read(b => new PeriodCloseAssistant(b).Records.Count));
        AssertNoErrorPanel();
    }

    [Fact]
    public void A_bookkeeper_cannot_close_or_reopen_a_period()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<PeriodClose>();

        AssertText("Closing and reopening periods needs an approver or administrator; you are signed in as Carl Clerk (Bookkeeper).");
        Assert.False(IsEnabled("Close the period"));
        Assert.False(IsEnabled("Reopen"));
        Assert.True(Field("Closing date").HasAttribute("disabled"));
        Assert.False(IsEnabled("Set lock date"));
        AssertNoErrors();
    }

    // ---------------------------------------------------------------- new-book wizard

    [Fact]
    public void The_wizard_creates_a_book_from_a_template_with_opening_balances()
    {
        SignIn("admin");
        RenderPage<Setup>();

        // step 1: the book
        Click("Next");
        Assert.Equal("Enter a name for the book.", FieldError("Book name"));
        Fill("Book name", "Zebra Ltd");
        Fill("Default currency", "EUR");
        Fill("Company or owner name", "Zebra Limited");
        Click("Next");

        // step 2: the templates
        AssertText("Choose account templates");
        Assert.True(Field("Common Accounts").HasAttribute("checked"));
        Click("Clear");
        Check("A Simple Checkbook");
        Check("Fixed Assets");
        AssertText("2 selected");
        Click("Next");

        // step 3: opening balances
        AssertText("Review accounts and enter opening balances");
        var opening = new DateOnly(DateTime.Now.Year, 1, 1);
        Fill("Opening balances as of", opening);
        Fill("Opening balance of Assets:Current Assets:Checking Account", "1500");
        Fill("Opening balance of Assets:Fixed Assets:Vehicle", "8000.50");
        Click("Next");

        // step 4: summary
        AssertText("New book \"Zebra Ltd\" in EUR");
        AssertText("A Simple Checkbook, Fixed Assets");
        AssertText("2 accounts as of " + Iso(opening));
        var openings = TableRows("Opening balances");
        Assert.Contains(openings, r => r[0] == "Assets:Current Assets:Checking Account" && r[2] == "1,500.00");
        Assert.Contains(openings, r => r[0] == "Assets:Fixed Assets:Vehicle" && r[2] == "8,000.50");
        Assert.False(Host.IsOpen);                                   // nothing is created before the last button

        Click("Create the book");

        AssertSuccess("The book \"Zebra Ltd\" was created");
        Assert.True(Host.IsOpen);
        Assert.Equal("Zebra Ltd", Host.BookName);
        Assert.Equal("EUR", Read(b => b.DefaultCurrency.Mnemonic));
        Assert.Equal(1500m, Balance("Assets:Current Assets:Checking Account"));
        Assert.Equal(8000.50m, Balance("Assets:Fixed Assets:Vehicle"));
        Assert.Equal(-9500.50m, Balance("Equity:Opening Balances"));
        Assert.Equal(AccountType.Bank, Read(b => b.FindAccountByFullName("Assets:Current Assets:Checking Account")!.Type));
        Assert.True(AccountExists("Assets:Fixed Assets:House"));
        Assert.True(AccountExists("Income"));
        Assert.True(AccountExists("Expenses"));
        Assert.Equal(2, TransactionCount);
        Assert.All(Read(b => b.Transactions.Select(t => (t.PostedDate, t.IsBalanced)).ToList()), t => Assert.Equal((opening, true), t));
        Assert.False(IsEnabled("Create the book"));                  // not a second time
        AssertText("Open the chart of accounts");

        // the new book is what the other pages show
        Navigate("/ledger/accounts");
        Fill("Filter accounts", "Vehicle");
        var row = Assert.Single(TableRows("Chart of accounts"));
        Assert.Equal("8,000.50", row[5]);
        AssertNoErrors();
    }

    [Fact]
    public void The_wizard_goes_back_without_losing_the_choices_and_refuses_an_invalid_balance()
    {
        SignIn("admin");
        RenderPage<Setup>();
        Fill("Book name", "Back and forth");
        Click("Next");
        Click("Clear");
        Check("A Simple Checkbook");
        Click("Next");

        Fill("Opening balance of Assets:Current Assets:Checking Account", "12x");
        Click("Next");
        AssertInlineError("Correct the highlighted amount first.");
        AssertText("Review accounts and enter opening balances");    // still on step 3

        Fill("Opening balance of Assets:Current Assets:Checking Account", "12");
        Click("Next");
        AssertText("1 accounts as of");
        Click("Back");
        Assert.Equal("12.00", ValueOf("Opening balance of Assets:Current Assets:Checking Account"));
        Click("Back");
        Assert.True(Field("A Simple Checkbook").HasAttribute("checked"));
        Click("Back");
        Assert.Equal("Back and forth", ValueOf("Book name"));
        Assert.False(Host.IsOpen);
        AssertNoErrorPanel();
    }

    [Fact]
    public void The_wizard_adds_template_accounts_to_the_open_book_and_keeps_existing_ones()
    {
        LoadDemoCompany(user: "clerk");
        int accounts = Read(b => b.Accounts.Count());
        decimal checking = Balance(Checking);
        Assert.False(AccountExists("Expenses:Childcare"));
        RenderPage<Setup>();

        Check("Add accounts to the open book");
        Click("Next");
        Click("Clear");
        Check("Childcare Expenses");
        Click("Next");
        AssertText("already exist");
        Click("Next");
        Click("Create the accounts");

        Assert.Contains(Toasts, t => t.Level == ToastLevel.Success);
        Assert.True(Read(b => b.Accounts.Count()) > accounts);
        Assert.True(AccountExists("Expenses:Childcare"));
        Assert.Equal(checking, Balance(Checking));
        AssertNoErrorPanel();
    }
}
