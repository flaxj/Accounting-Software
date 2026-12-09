using AccountingSoftware.Core;
using static AccountingSoftware.Reconciliation.Tests.Fixture;

namespace AccountingSoftware.Reconciliation.Tests;

public class TemplateTests
{
    private static Book NewBook(string currency = "USD")
    {
        ReconciliationModule.Register();
        return new Book(new ManualClock(2026, 6, 15), currency);
    }

    [Fact]
    public void Embedded_templates_are_listed_with_their_flags()
    {
        var all = AccountTemplateService.List();
        var ids = all.Select(t => t.Id).ToList();
        foreach (var id in new[] { "common", "checkbook", "business", "full", "brokerage", "retiremt", "spouseretire", "cdmoneymkt",
                     "fixedassets", "carloan", "eduloan", "homeloan", "otherloan", "homeown", "renter", "childcare", "spouseinc" })
            Assert.Contains(id, ids);
        Assert.Equal(ids.Count, ids.Distinct().Count());

        var common = AccountTemplateService.Find("COMMON")!;
        Assert.Equal("Common Accounts", common.Title);
        Assert.True(common.StartSelected);
        Assert.False(common.ExcludeFromSelectAll);
        Assert.NotEmpty(common.ShortDescription);
        Assert.NotEmpty(common.LongDescription);
        Assert.Equal(new[] { "Assets", "Liabilities", "Income", "Expenses", "Equity" }, common.Roots.Select(r => r.Name).ToArray());
        Assert.True(common.AccountCount > 60);

        Assert.Equal(new[] { "common" }, AccountTemplateService.DefaultSelection().Select(t => t.Id).ToArray());
        var selectAll = AccountTemplateService.SelectAll().Select(t => t.Id).ToList();
        Assert.DoesNotContain("business", selectAll);
        Assert.DoesNotContain("full", selectAll);
        Assert.Contains("homeown", selectAll);
        Assert.Same(all, AccountTemplateService.List("en-GB"));      // falls back to "en"
        Assert.Same(all, AccountTemplateService.List("xx"));
    }

    [Fact]
    public void Template_accounts_inherit_types_and_carry_placeholder_flags()
    {
        var common = AccountTemplateService.Find("common")!;
        var assets = common.Roots[0];
        Assert.Equal(AccountType.Asset, assets.Type);
        Assert.True(assets.Placeholder);
        var current = assets.Children[0];
        Assert.Equal("Current Assets", current.Name);
        Assert.Equal(AccountType.Asset, current.Type);
        Assert.Equal(new[] { AccountType.Bank, AccountType.Bank, AccountType.Cash }, current.Children.Select(c => c.Type).ToArray());
        Assert.False(current.Children[0].Placeholder);
        var expenses = common.Roots.Single(r => r.Name == "Expenses");
        Assert.Equal(AccountType.Expense, expenses.Children.Single(c => c.Name == "Groceries").Type);
        Assert.Equal(5, expenses.Children.Single(c => c.Name == "Taxes").Children.Count);
        var spouse = AccountTemplateService.Find("spouseinc")!;
        Assert.Equal("Taxes (Spouse)", spouse.Roots[1].Children[0].Name);
        Assert.True(spouse.Roots[1].Children[0].Placeholder);
        Assert.Equal("Salary (Spouse)", spouse.Roots[0].Children[0].Name);
        Assert.False(spouse.Roots[0].Children[0].Placeholder);
    }

    [Fact]
    public void Every_template_can_be_applied_to_an_empty_book()
    {
        foreach (var template in AccountTemplateService.List())
        {
            var book = NewBook();
            var result = AccountTemplateService.Apply(AccountTemplateService.Merge(book, new[] { template }));
            Assert.Equal(template.AccountCount, result.CreatedAccounts.Count);
            Assert.Empty(result.ExistingAccounts);
            Assert.Equal(template.AccountCount, book.Accounts.Count());
        }
    }

    [Fact]
    public void All_templates_together_merge_into_one_tree()
    {
        var book = NewBook();
        var plan = AccountTemplateService.Merge(book, AccountTemplateService.List());
        var paths = plan.AllNodes.Select(n => n.FullPath).ToList();
        Assert.Equal(paths.Count, paths.Distinct().Count());
        var result = AccountTemplateService.Apply(plan);
        Assert.Equal(paths.Count, result.CreatedAccounts.Count);
        Assert.NotNull(book.FindAccountByFullName("Expenses:Interest:Mortgage Interest"));
        Assert.NotNull(book.FindAccountByFullName("Assets:Investments:Retirement:Mutual Fund"));
    }

    [Fact]
    public void Merge_is_by_full_path_and_the_first_definition_wins()
    {
        var book = NewBook();
        var homeFirst = AccountTemplateService.Merge(book, new[] { AccountTemplateService.Find("homeown")!, AccountTemplateService.Find("common")! });
        var insurance = homeFirst.Get("Expenses:Insurance");
        Assert.False(insurance.Placeholder);                                   // homeowner's definition came first
        Assert.Equal(new[] { "Home Insurance", "Auto Insurance", "Health Insurance", "Life Insurance" }, insurance.Children.Select(c => c.Name).ToArray());
        Assert.Single(homeFirst.Roots, r => r.Name == "Expenses");

        var commonFirst = AccountTemplateService.Merge(book, new[] { AccountTemplateService.Find("common")!, AccountTemplateService.Find("homeown")! });
        Assert.True(commonFirst.Get("Expenses:Insurance").Placeholder);
        Assert.NotNull(commonFirst.Find("Expenses:Taxes:Property Tax"));
        Assert.Null(commonFirst.Find("Expenses:Nope"));
        Assert.Throws<AccountingException>(() => commonFirst.Get("Expenses:Nope"));
    }

    [Fact]
    public void Existing_accounts_are_reused_and_cannot_get_an_opening_balance()
    {
        var book = NewBook();
        var assets = book.CreateAccount("Assets", AccountType.Asset);
        var current = book.CreateAccount("Current Assets", AccountType.Asset, parent: assets);
        var checking = book.CreateAccount("Checking Account", AccountType.Bank, parent: current);

        var plan = AccountTemplateService.Merge(book, AccountTemplateService.DefaultSelection());

        var node = plan.Get("Assets:Current Assets:Checking Account");
        Assert.Equal(AccountDisposition.UseExisting, node.Disposition);
        Assert.Same(checking, node.ExistingAccount);
        Assert.Equal("existing account", node.OpeningBalanceDisplay);
        Assert.False(node.CanHaveOpeningBalance);
        Assert.Throws<AccountingException>(() => node.OpeningBalance = R("5"));
        Assert.Throws<AccountingException>(() => node.Placeholder = true);
        Assert.Equal(AccountDisposition.CreateNew, plan.Get("Assets:Current Assets:Savings Account").Disposition);

        var result = AccountTemplateService.Apply(plan);
        Assert.Equal(3, result.ExistingAccounts.Count);
        Assert.DoesNotContain(checking, result.CreatedAccounts);
        Assert.Single(current.Children, c => c.Name == "Checking Account");
        Assert.NotNull(book.FindAccountByFullName("Assets:Current Assets:Savings Account"));
    }

    [Fact]
    public void Opening_balances_are_posted_against_equity_with_the_display_sign_applied()
    {
        var book = NewBook();
        book.CurrentUser = "carol";
        var plan = AccountTemplateService.Merge(book, AccountTemplateService.DefaultSelection());
        var checking = plan.Get("Assets:Current Assets:Checking Account");
        var card = plan.Get("Liabilities:Credit Card");
        checking.SetOpeningBalance("1000 + 234.565");
        card.OpeningBalance = R("300");                                         // "300 owed"
        Assert.Equal("1234.57", checking.OpeningBalanceDisplay);
        Assert.Equal("zero", plan.Get("Equity:Opening Balances").OpeningBalanceDisplay);
        Assert.Equal("zero", plan.Get("Assets").OpeningBalanceDisplay);
        Assert.Throws<AccountingException>(() => plan.Get("Equity:Opening Balances").OpeningBalance = R("1"));
        Assert.Throws<AccountingException>(() => plan.Get("Assets").OpeningBalance = R("1"));
        plan.Get("Assets:Current Assets:Savings Account").SetOpeningBalance("not a number");

        var result = AccountTemplateService.Apply(plan, D(2026, 1, 1));

        Assert.Equal(2, result.OpeningTransactions.Count);
        Assert.All(result.OpeningTransactions, t =>
        {
            Assert.Equal("Opening Balance", t.Description);
            Assert.Equal(D(2026, 1, 1), t.PostedDate);
            Assert.Equal("carol", t.EnteredBy);
            Assert.True(t.IsBalanced);
        });
        Assert.Equal(R("1234.57"), book.FindAccountByFullName("Assets:Current Assets:Checking Account")!.Balance);
        Assert.Equal(R("-300"), book.FindAccountByFullName("Liabilities:Credit Card")!.Balance);
        var equity = book.FindAccountByFullName("Equity:Opening Balances")!;
        Assert.Equal(R("-934.57"), equity.Balance);
        Assert.True(equity.IsOpeningBalance);
        Assert.Same(equity, book.FindOpeningBalanceAccount(book.DefaultCurrency));
        Assert.True(book.FindAccountByFullName("Assets")!.Placeholder);
        Assert.False(book.FindAccountByFullName("Assets:Current Assets:Checking Account")!.Placeholder);
    }

    [Fact]
    public void Turning_on_placeholder_zeroes_the_opening_balance()
    {
        var book = NewBook();
        var plan = AccountTemplateService.Merge(book, AccountTemplateService.DefaultSelection());
        var node = plan.Get("Assets:Current Assets:Cash in Wallet");
        node.OpeningBalance = R("20");
        node.Placeholder = true;
        Assert.Equal(R("0"), node.OpeningBalance);
        Assert.False(node.CanHaveOpeningBalance);
        var result = AccountTemplateService.Apply(plan);
        Assert.Empty(result.OpeningTransactions);
        Assert.True(book.FindAccountByFullName("Assets:Current Assets:Cash in Wallet")!.Placeholder);
    }

    [Fact]
    public void Accounts_get_the_chosen_currency_and_their_own_opening_balance_account()
    {
        var book = NewBook();
        AccountTemplateService.Apply(AccountTemplateService.Merge(book, new[] { AccountTemplateService.Find("checkbook")! }));
        var eur = book.Commodities.Currency("EUR");
        var plan = AccountTemplateService.Merge(book, new[] { AccountTemplateService.Find("cdmoneymkt")! }, eur);
        plan.Get("Assets:Current Assets:Bank CD").OpeningBalance = R("500");

        var result = AccountTemplateService.Apply(plan);

        var cd = book.FindAccountByFullName("Assets:Current Assets:Bank CD")!;
        Assert.Same(eur, cd.Commodity);
        var txn = Assert.Single(result.OpeningTransactions);
        Assert.Same(eur, txn.Currency);
        var equity = txn.Splits.Single(s => s.Account!.Type == AccountType.Equity).Account!;
        Assert.Equal("Opening Balances - EUR", equity.Name);
        Assert.Same(eur, equity.Commodity);
        Assert.Same(equity, OpeningBalances.GetOrCreateAccount(book, eur));
    }

    [Fact]
    public void Opening_balance_helper_validates_the_account()
    {
        var f = new Fixture();
        var txn = OpeningBalances.Post(f.Bank, R("250"), D(2026, 1, 1));
        Assert.Equal(R("250"), f.Bank.Balance);
        Assert.Equal("Opening Balances", txn.Splits.Single(s => s.Account != f.Bank).Account!.Name);
        OpeningBalances.Post(f.Card, R("40"));
        Assert.Equal(R("-40"), f.Card.Balance);
        OpeningBalances.Post(f.Savings, R("-5"), balanceIsDisplaySign: false);
        Assert.Equal(R("-5"), f.Savings.Balance);
        Assert.Throws<AccountingException>(() => OpeningBalances.Post(f.Equity, R("1")));
        Assert.Throws<AccountingException>(() => OpeningBalances.Post(f.Bank, R("0")));
        f.Food.Placeholder = true;
        Assert.Throws<AccountingException>(() => OpeningBalances.Post(f.Food, R("1")));
    }

    [Fact]
    public void Parser_reports_malformed_templates()
    {
        var ok = AccountTemplateService.Parse("# c\n@template t | Title | start-selected, exclude-from-select-all\n@short s\n@long l\nA [Asset] (P) -- top\n  B [Bank]\n  C\n");
        var t = Assert.Single(ok);
        Assert.True(t.StartSelected && t.ExcludeFromSelectAll);
        Assert.Equal("top", t.Roots[0].Description);
        Assert.Equal(AccountType.Asset, t.Roots[0].Children[1].Type);

        foreach (var bad in new[]
                 {
                     "A [Asset]\n",                                           // no @template
                     "@template x\nA [Asset]\n",                              // no title
                     "@template x | T |\nA\n",                                // top-level without type
                     "@template x | T |\nA [Nope]\n",                         // unknown type
                     "@template x | T |\nA [Asset]\n    B\n",                 // skipped level
                     "@template x | T |\nA [Asset]\n B\n",                    // odd indentation
                     "@template x | T |\nA [Asset]\nA [Asset]\n",             // duplicate
                     "@template x | T |\nA [Asset]\n  B [Income]\n",          // incompatible child type
                     "@template x | T | wrong\nA [Asset]\n",                  // unknown flag
                     "@template x | T |\n@template x | U |\n",                // duplicate id
                 })
        {
            var ex = Assert.Throws<AccountingException>(() => AccountTemplateService.Parse(bad));
            Assert.Equal(ErrorCode.DataCorrupt, ex.Code);
        }
    }

    [Fact]
    public void New_book_setup_creates_a_ready_to_use_book()
    {
        var clock = new ManualClock(2026, 6, 15);
        var result = NewBookSetup.Create(new NewBookOptions
        {
            Currency = "EUR",
            TemplateIds = new[] { "common", "homeloan" },
            OpeningBalances = new Dictionary<string, Rational>
            {
                ["Assets:Current Assets:Checking Account"] = R("1500"),
                ["Liabilities:Loans:Mortgage Loan"] = R("200000"),
            },
            Placeholders = new Dictionary<string, bool> { ["Expenses:Miscellaneous"] = true },
            OpeningDate = D(2026, 1, 1),
            UseTradingAccounts = true,
            AutoReadOnlyDays = 400,
            FiscalYearEnd = new FiscalYearEnd(3, 31),
            User = "setup",
        }, clock);

        var book = result.Book;
        Assert.Equal("EUR", book.DefaultCurrency.Mnemonic);
        Assert.True(book.UseTradingAccounts);
        Assert.Equal(400, book.AutoReadOnlyDays);
        Assert.Equal(new FiscalYearEnd(3, 31), AccountingPeriods.GetFiscalYearEnd(book));
        Assert.Equal(2, result.Hierarchy.OpeningTransactions.Count);
        Assert.All(result.Hierarchy.OpeningTransactions, t => Assert.Equal("setup", t.EnteredBy));
        Assert.Equal(R("1500"), book.FindAccountByFullName("Assets:Current Assets:Checking Account")!.Balance);
        Assert.Equal(R("-200000"), book.FindAccountByFullName("Liabilities:Loans:Mortgage Loan")!.Balance);
        Assert.Equal(R("198500"), book.FindAccountByFullName("Equity:Opening Balances")!.Balance);
        Assert.True(book.FindAccountByFullName("Expenses:Miscellaneous")!.Placeholder);
        Assert.All(book.Accounts, a => Assert.Equal("EUR", a.Commodity!.Mnemonic));

        // applying more templates later only adds what is missing
        int before = book.Accounts.Count();
        var more = NewBookSetup.Apply(book, new NewBookOptions { Currency = "EUR", TemplateIds = new[] { "common", "childcare" }, UseTradingAccounts = true, AutoReadOnlyDays = 400 });
        Assert.Equal("Childcare", Assert.Single(more.CreatedAccounts).Name);
        Assert.Equal(before + 1, book.Accounts.Count());

        Assert.Throws<AccountingException>(() => NewBookSetup.Create(new NewBookOptions { TemplateIds = new[] { "nope" } }, clock));
        var defaults = NewBookSetup.Create(new NewBookOptions(), clock);
        Assert.NotNull(defaults.Book.FindAccountByFullName("Expenses:Groceries"));
    }

    [Fact]
    public void Renumber_gives_children_evenly_spaced_codes()
    {
        var f = new Fixture();
        f.Expenses.Code = "5000";
        f.Book.CreateAccount("Clothes", AccountType.Expense, parent: f.Expenses);

        var ordered = AccountRenumberer.Renumber(f.Expenses);
        Assert.Equal(3, ordered.Count);
        Assert.Equal(new[] { "5000-10", "5000-20", "5000-30" }, ordered.Select(a => a.Code).ToArray());

        AccountRenumberer.Renumber(f.Expenses, "", interval: 0, digits: 4);
        Assert.Equal(new[] { "0010", "0020", "0030" }, f.Expenses.SortedChildren().Select(a => a.Code).ToArray());
        Assert.Equal(3, AccountRenumberer.MinimumDigits(12, 10));
        Assert.Equal(2, AccountRenumberer.MinimumDigits(9, 10));
    }

    /// <summary>Regression (docs/ui-engine-issues/Ledger.md, 2): a refused opening balance left all accounts created.</summary>
    [Fact]
    public void Apply_creates_nothing_when_the_opening_date_is_before_the_read_only_threshold()
    {
        var book = NewBook();
        book.AutoReadOnlyDays = 10;
        var plan = AccountTemplateService.Merge(book, AccountTemplateService.DefaultSelection());
        plan.Get("Assets:Current Assets:Checking Account").OpeningBalance = R("123.45");

        var ex = Assert.Throws<AccountingException>(() => AccountTemplateService.Apply(plan, book.Clock.Today().AddDays(-100)));

        Assert.Equal(ErrorCode.ReadOnly, ex.Code);
        Assert.Empty(book.Accounts);
        Assert.Empty(book.Transactions);

        // without an opening balance the date does not matter, and a date inside the open range works
        plan.Get("Assets:Current Assets:Checking Account").OpeningBalance = R("0");
        Assert.NotEmpty(AccountTemplateService.Apply(plan, book.Clock.Today().AddDays(-100)).CreatedAccounts);
    }

    [Fact]
    public void Apply_undoes_the_accounts_when_an_opening_balance_is_refused_by_the_period_lock()
    {
        var book = NewBook();
        var existing = book.CreateAccount("Assets", AccountType.Asset);
        PeriodLock.SetLockDate(book, book.Clock.Today().AddDays(-30));
        var plan = AccountTemplateService.Merge(book, AccountTemplateService.DefaultSelection());
        plan.Get("Assets:Current Assets:Checking Account").OpeningBalance = R("100");
        plan.Get("Assets:Current Assets:Savings Account").OpeningBalance = R("200");

        Assert.Throws<AccountingException>(() => AccountTemplateService.Apply(plan, book.Clock.Today().AddDays(-60)));

        Assert.Equal(new[] { existing }, book.Accounts.ToArray());
        Assert.Empty(book.Transactions);
    }
}
