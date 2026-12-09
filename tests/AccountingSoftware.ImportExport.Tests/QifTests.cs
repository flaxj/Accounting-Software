using AccountingSoftware.Core;

namespace AccountingSoftware.ImportExport.Tests;

public class QifTests
{
    private const string BankQif =
        "!Account\nNChecking\nTBank\nDMain account\n^\n" +
        "!Type:Cat\nNSalary\nDPay\nI\n^\nNGroceries\nE\nT\nRSchedule C\n^\nNAuto:Fuel\nE\n^\n" +
        "!Account\nNChecking\nTBank\n^\n" +
        "!Type:Bank\n" +
        "D6/13/2026\nT2,500.00\nPEmployer Inc\nLSalary\nC*\nN DEP\n^\n" +
        "D6/14/2026\nT-145.10\nN101\nPSupermarket\nMweekly shop\nCX\nSGroceries\nEfood\n$-100.10\nSAuto:Fuel/Business\n$-45.00\n^\n" +
        "D6/15/2026\nU-20.00\nT-20.00\nP**VOID** Lost cheque\nLGroceries\n^\n" +
        "D6/16/2026\nT-7.50\nMcoffee\n^\n" +
        "T-1.00\nPNo date\n^\n";

    [Fact]
    public void Sections_accounts_categories_and_transactions_are_read()
    {
        var file = QifFile.Parse(BankQif, "fallback");
        var account = Assert.Single(file.Accounts);
        Assert.Equal(("Checking", "Bank", "Main account"), (account.Name, account.Type, account.Description));
        Assert.Equal(3, file.Categories.Count);
        Assert.True(file.Categories[0].IsIncome);
        Assert.True(file.Categories[1].TaxRelated);
        Assert.Equal("Schedule C", file.Categories[1].TaxClass);
        Assert.False(file.Categories[2].IsIncome);

        Assert.Equal(4, file.Transactions.Count);
        Assert.Contains(file.Warnings, w => w.Contains("without a date"));
        var t = file.Transactions[1];
        Assert.Equal("Checking", t.AccountName);
        Assert.Equal("bank", t.SectionType);
        Assert.Equal("101", t.Number);
        Assert.Equal("X", t.Cleared);
        Assert.Equal(2, t.Splits.Count);
        Assert.Equal(("Groceries", "food", "-100.10"), (t.Splits[0].Category, t.Splits[0].Memo, t.Splits[0].AmountText));
        Assert.Equal("Auto:Fuel/Business", t.Splits[1].Category);
        Assert.Equal("-20.00", file.Transactions[2].AmountText);

        var formats = file.DetectFormats();
        Assert.Equal(new[] { QifDateFormat.MonthDayYear }, formats.DateFormats);
        Assert.Equal(new[] { QifNumberFormat.Decimal }, formats.NumberFormats);
        Assert.False(formats.IsAmbiguous);
        Assert.Equal(QifDateFormat.MonthDayYear, file.DateFormat);
    }

    [Fact]
    public void Ambiguous_dates_and_numbers_are_reported_so_the_user_can_choose()
    {
        var file = QifFile.Parse("!Type:Bank\nD01/02/2026\nT1,234\n^\nD03/04/2026\nT5\n^\n");
        var formats = file.DetectFormats();
        Assert.Equal(new[] { QifDateFormat.DayMonthYear, QifDateFormat.MonthDayYear }, formats.DateFormats);
        Assert.Equal(new[] { QifNumberFormat.Decimal, QifNumberFormat.Comma }, formats.NumberFormats);
        Assert.True(formats.IsAmbiguous);

        var european = QifFile.Parse("!Type:Bank\nD31.12.2025\nT-1.234,56\n^\n");
        Assert.Equal(QifDateFormat.DayMonthYear, european.DateFormat);
        Assert.Equal(QifNumberFormat.Comma, european.NumberFormat);

        var iso = QifFile.Parse("!Type:Bank\nD2025-12-31\nT1\n^\n");
        Assert.Equal(new[] { QifDateFormat.YearMonthDay }, iso.DetectFormats().DateFormats);
    }

    [Theory]
    [InlineData("12/31/2025", QifDateFormat.MonthDayYear, 2025, 12, 31)]
    [InlineData("12/31'25", QifDateFormat.MonthDayYear, 2025, 12, 31)]
    [InlineData(" 1/ 5'98", QifDateFormat.MonthDayYear, 1998, 1, 5)]
    [InlineData("1/5/100", QifDateFormat.MonthDayYear, 2000, 1, 5)]
    [InlineData("1/5/19104", QifDateFormat.MonthDayYear, 2004, 1, 5)]
    [InlineData("31.12.2025", QifDateFormat.DayMonthYear, 2025, 12, 31)]
    [InlineData("20251231", QifDateFormat.YearMonthDay, 2025, 12, 31)]
    [InlineData("31122025", QifDateFormat.DayMonthYear, 2025, 12, 31)]
    [InlineData("2025-31-12", QifDateFormat.YearDayMonth, 2025, 12, 31)]
    public void Qif_dates_parse(string text, QifDateFormat format, int y, int m, int d)
    {
        Assert.True(QifParse.TryParseDate(text, format, out var date));
        Assert.Equal(new DateOnly(y, m, d), date);
    }

    [Theory]
    [InlineData("1,234.56", QifNumberFormat.Decimal, "1234.56")]
    [InlineData("-$1,234.56", QifNumberFormat.Decimal, "-1234.56")]
    [InlineData("1.234,56-", QifNumberFormat.Comma, "-1234.56")]
    [InlineData("1'234.5", QifNumberFormat.Decimal, "1234.5")]
    [InlineData("12 1/2", QifNumberFormat.Decimal, "12.5")]
    [InlineData("-3/4", QifNumberFormat.Decimal, "-0.75")]
    [InlineData("100.", QifNumberFormat.Decimal, "100")]
    public void Qif_amounts_parse_exactly(string text, QifNumberFormat format, string expected)
    {
        Assert.True(QifParse.IsValidNumber(text, format));
        Assert.True(QifParse.TryParseAmount(text, format, out var value));
        Assert.Equal(Rational.Parse(expected), value);
    }

    [Fact]
    public void Number_validity_distinguishes_the_formats()
    {
        Assert.False(QifParse.IsValidNumber("1.234,56", QifNumberFormat.Decimal));
        Assert.False(QifParse.IsValidNumber("1,234.56", QifNumberFormat.Comma));
        Assert.False(QifParse.IsValidNumber("12,5", QifNumberFormat.Decimal));
        Assert.True(QifParse.IsValidNumber("12,5", QifNumberFormat.Comma));
        Assert.False(QifParse.IsValidNumber("abc", QifNumberFormat.Decimal));
        Assert.Equal(ReconcileState.Reconciled, QifParse.ClearedStatus("R"));
        Assert.Equal(ReconcileState.Cleared, QifParse.ClearedStatus("c"));
        Assert.Equal(ReconcileState.NotReconciled, QifParse.ClearedStatus("?"));
        Assert.Equal("buy", QifParse.CanonicalAction("Kauf"));
        Assert.Equal("xin", QifParse.CanonicalAction("ContribX"));
        Assert.Null(QifParse.CanonicalAction("Dance"));
    }

    [Fact]
    public void Bank_transactions_convert_to_a_plan_with_default_mappings()
    {
        var t = new TestBook();
        var importer = new QifImporter(t.Book);
        var file = QifFile.Parse(BankQif);
        var mappings = importer.ProposeMappings(new[] { file });
        Assert.Equal("Assets:Checking", mappings.Accounts["Checking"].Path);
        Assert.Equal(AccountType.Bank, mappings.Accounts["Checking"].Type);
        Assert.Equal("Income:Salary", mappings.Categories["Salary"].Path);          // existing account
        Assert.Equal("Expenses:Groceries", mappings.Categories["Groceries"].Path);
        Assert.Equal("Expenses:Auto:Fuel", mappings.Categories["Auto:Fuel"].Path);

        var plan = importer.Convert(new[] { file });
        Assert.Equal(new[] { "Assets:Checking", "Expenses:Groceries", "Expenses:Auto:Fuel", "Unspecified" }, plan.Accounts.Select(a => a.FullName));
        Assert.Equal(4, plan.Transactions.Count);
        Assert.Empty(t.Book.Transactions);                                           // nothing written yet

        var salary = plan.Transactions[0];
        Assert.Equal(new DateOnly(2026, 6, 13), salary.Date);
        Assert.Equal("Employer Inc", salary.Description);
        Assert.Equal("DEP", salary.Num);
        Assert.Equal(("Assets:Checking", TestBook.R("2500"), ReconcileState.Cleared), (salary.Splits[0].AccountPath, salary.Splits[0].Value, salary.Splits[0].ReconcileState));
        Assert.Equal(("Income:Salary", TestBook.R("-2500")), (salary.Splits[1].AccountPath, salary.Splits[1].Value));

        var shop = plan.Transactions[1];
        Assert.Equal("weekly shop", shop.Notes);
        Assert.Equal(3, shop.Splits.Count);
        Assert.Equal(TestBook.R("-145.10"), shop.Splits[0].Value);
        Assert.Equal(ReconcileState.Reconciled, shop.Splits[0].ReconcileState);
        Assert.Equal(("Expenses:Groceries", TestBook.R("100.10"), "food"), (shop.Splits[1].AccountPath, shop.Splits[1].Value, shop.Splits[1].Memo));
        Assert.Equal(("Expenses:Auto:Fuel", TestBook.R("45")), (shop.Splits[2].AccountPath, shop.Splits[2].Value));   // class stripped

        Assert.Equal("QIF", plan.Transactions[2].VoidReason);
        Assert.Equal("Lost cheque", plan.Transactions[2].Description);
        Assert.Equal("coffee", plan.Transactions[3].Description);                   // memo becomes the description without a payee
        Assert.Equal("Unspecified", plan.Transactions[3].Splits[1].AccountPath);
    }

    [Fact]
    public void Committing_a_plan_creates_accounts_and_attributed_transactions_and_remembers_mappings()
    {
        var t = new TestBook();
        var importer = new QifImporter(t.Book);
        var plan = importer.Convert(new[] { QifFile.Parse(BankQif) }, new QifImportOptions { DefaultStatus = ReconcileState.NotReconciled });
        QifImportResult result;
        using (t.Book.ActAs("carol")) result = importer.Commit(plan);

        Assert.Equal(4, result.CreatedTransactions.Count);
        Assert.Empty(result.Warnings);
        var checking = t.Book.FindAccountByFullName("Assets:Checking")!;
        Assert.Equal(AccountType.Bank, checking.Type);
        Assert.Equal(AccountType.Expense, t.Book.FindAccountByFullName("Expenses:Auto")!.Type);
        Assert.Equal(AccountType.Expense, t.Book.FindAccountByFullName("Expenses:Auto:Fuel")!.Type);
        Assert.Contains(result.CreatedAccounts, a => a.FullName == "Expenses:Auto");
        Assert.Equal(TestBook.R("2347.40"), checking.Balance);                      // 2500 - 145.10 - 7.50, the void counts as zero
        Assert.Equal(TestBook.R("-2500"), t.Salary.Balance);

        var shop = result.CreatedTransactions[1];
        Assert.Equal("carol", shop.EnteredBy);
        Assert.Equal("import:qif", shop.OriginalEnteredBy);
        Assert.NotNull(shop.OriginalEnteredAt);
        Assert.Equal("qif", shop.Slots.GetString("import.source"));
        Assert.Equal(ReconcileState.Reconciled, shop.FindSplit(checking)!.ReconcileState);
        Assert.Equal("101", shop.Num);
        Assert.True(result.CreatedTransactions[2].IsVoided);
        Assert.Equal("QIF", result.CreatedTransactions[2].VoidReason);

        // remembered mappings win the next time, even with a different default
        var remembered = t.Book.Slots.Get<Dictionary<string, string>>(QifImporter.AccountMapSlot)!;
        Assert.Equal("Assets:Checking", remembered["Checking"]);
        checking.Name = "Current";
        t.Book.Slots.Set(QifImporter.AccountMapSlot, new Dictionary<string, string> { ["Checking"] = "Assets:Current" });
        var again = importer.ProposeMappings(new[] { QifFile.Parse(BankQif) });
        Assert.Equal("Assets:Current", again.Accounts["Checking"].Path);
    }

    [Fact]
    public void Mappings_can_be_overridden_before_conversion()
    {
        var t = new TestBook();
        var importer = new QifImporter(t.Book);
        var file = QifFile.Parse(BankQif);
        var mappings = importer.ProposeMappings(new[] { file });
        mappings.Accounts["Checking"].Path = "Assets:Bank";
        mappings.Categories["Groceries"].Path = "Expenses:Food";
        var plan = importer.Convert(new[] { file }, new QifImportOptions { Mappings = mappings });
        Assert.DoesNotContain(plan.Accounts, a => a.FullName is "Assets:Checking" or "Expenses:Groceries");
        importer.Commit(plan);
        Assert.Equal(TestBook.R("2347.40"), t.Bank.Balance);
        Assert.Equal(TestBook.R("100.10"), t.Food.Balance);
    }

    [Fact]
    public void Existing_transactions_with_the_same_amount_within_a_week_are_offered_as_duplicates()
    {
        var t = new TestBook();
        var importer = new QifImporter(t.Book);
        var file = QifFile.Parse(BankQif);
        var options = new QifImportOptions();
        var mappings = importer.ProposeMappings(new[] { file }, options);
        mappings.Accounts["Checking"].Path = "Assets:Bank";
        options.Mappings = mappings;

        var existing = t.Book.Post(new DateOnly(2026, 6, 10), "Salary June", (t.Bank, 2500), (t.Salary, -2500));
        t.Book.Post(new DateOnly(2026, 5, 1), "Salary May", (t.Bank, 2500), (t.Salary, -2500));       // outside the window
        var plan = importer.Convert(new[] { file }, options);
        var duplicates = importer.FindDuplicates(plan);
        var dup = Assert.Single(duplicates);
        Assert.Same(existing, dup.Existing);
        Assert.Equal("Employer Inc", dup.Planned.Description);

        var result = importer.Commit(plan, duplicates);
        Assert.Equal(1, result.Skipped);
        Assert.Equal(3, result.CreatedTransactions.Count);
        Assert.Equal(TestBook.R("4847.40"), t.Bank.Balance);       // 5000 existing - 145.10 - 7.50
    }

    [Fact]
    public void An_opening_balance_names_the_account_and_goes_to_equity()
    {
        var t = new TestBook();
        var importer = new QifImporter(t.Book);
        var file = QifFile.Parse("!Type:Bank\nD1/1/2026\nT1,000.00\nPOpening Balance\nL[Household]\n^\nD1/2/2026\nT-10.00\nPShop\nLFood\n^\n", "export");
        var plan = importer.Convert(new[] { file });
        Assert.Equal("Assets:Household", plan.Transactions[0].NearAccountPath);
        Assert.Equal("Equity:Retained Earnings", plan.Transactions[0].Splits[1].AccountPath);
        Assert.Equal("Assets:Household", plan.Transactions[1].NearAccountPath);
        Assert.Equal("Expenses:Food", plan.Transactions[1].Splits[1].AccountPath);   // existing expense account reused
        var result = importer.Commit(plan);
        Assert.Equal(AccountType.Equity, t.Book.FindAccountByFullName("Equity:Retained Earnings")!.Type);
        Assert.Equal(TestBook.R("990"), t.Book.FindAccountByFullName("Assets:Household")!.Balance);
        Assert.Equal(2, result.CreatedTransactions.Count);
    }

    [Fact]
    public void A_file_without_account_information_uses_the_default_account_name()
    {
        var t = new TestBook();
        var plan = new QifImporter(t.Book).Convert(new[] { QifFile.Parse("!Type:CCard\nD1/2/2026\nT-10.00\nPShop\n^\n", "MyCard") });
        Assert.Equal("Liabilities:MyCard", plan.Transactions[0].NearAccountPath);
        Assert.Equal(AccountType.Credit, plan.Accounts.Single(a => a.FullName == "Liabilities:MyCard").Type);
    }

    [Fact]
    public void A_transfer_recorded_in_both_accounts_is_imported_once()
    {
        var t = new TestBook();
        const string qif =
            "!Account\nNChecking\nTBank\n^\n!Type:Bank\n" +
            "D6/1/2026\nT-300.00\nPTo savings\nN55\nL[Savings]\n^\n" +
            "D6/2/2026\nT-80.00\nPMixed\nSGroceries\n$-30.00\nS[Savings]\n$-50.00\n^\n" +
            "!Account\nNSavings\nTBank\n^\n!Type:Bank\n" +
            "D6/1/2026\nT300.00\nL[Checking]\n^\n" +
            "D6/2/2026\nT50.00\nL[Checking]\n^\n" +
            "D6/3/2026\nT25.00\nPGift\nL[Checking]\n^\n";                              // no counterpart in the file: kept
        var importer = new QifImporter(t.Book);
        var plan = importer.Convert(new[] { QifFile.Parse(qif) });
        Assert.Equal(2, plan.TransferHalvesMerged);
        Assert.Equal(3, plan.Transactions.Count);
        Assert.Equal(new[] { "To savings", "Mixed", "Gift" }, plan.Transactions.Select(x => x.Description));
        Assert.Equal("Assets:Savings", plan.Transactions[0].Splits[1].AccountPath);   // existing account reused by name

        importer.Commit(plan);
        Assert.Equal(TestBook.R("375"), t.Savings.Balance);
        Assert.Equal(TestBook.R("-405"), t.Book.FindAccountByFullName("Assets:Checking")!.Balance);
        Assert.Equal(3, t.Book.Transactions.Count);
    }

    private const string InvestQif =
        "!Type:Security\nNAcme Corp\nSACME\nTStock\n^\n" +
        "!Account\nNBroker\nTInvst\n^\n" +
        "!Type:Invst\n" +
        "D1/5/2026\nNBuy\nYAcme Corp\nI10.00\nQ100\nT1,010.00\nO10.00\nC*\n^\n" +
        "D2/5/2026\nNDiv\nYAcme Corp\nT25.00\n^\n" +
        "D3/5/2026\nNStkSplit\nYAcme Corp\nQ20\n^\n" +
        "D4/5/2026\nNSell\nYAcme Corp\nI12.00\nQ50\nO5.00\n^\n" +
        "D5/5/2026\nNXIn\nT500.00\nL[Checking]\n^\n" +
        "D6/5/2026\nNReinvDiv\nYAcme Corp\nI12.50\nQ2\nT25.00\n^\n" +
        "D7/5/2026\nNMargInt\nT3.00\n^\n" +
        "D8/5/2026\nNDance\nT1.00\n^\n" +
        "D9/5/2026\nYAcme Corp\nT1.00\n^\n" +
        "!Type:Prices\n\"ACME\",12 1/2,\" 6/30/26\"\n^\n";

    [Fact]
    public void Investment_actions_convert_to_security_brokerage_income_and_commission_splits()
    {
        var t = new TestBook();
        var importer = new QifImporter(t.Book);
        var file = QifFile.Parse(InvestQif);
        Assert.Single(file.Securities);
        Assert.Single(file.Prices);
        var plan = importer.Convert(new[] { file });

        Assert.Equal(2, plan.Warnings.Count(w => w.Contains("action")));
        var security = Assert.Single(plan.Commodities);
        Assert.Equal(("STOCK", "ACME", "Acme Corp"), (security.Namespace, security.Mnemonic, security.FullName));
        var stockAccount = plan.Accounts.Single(a => a.FullName == "Assets:Broker:Acme Corp");
        Assert.Equal((AccountType.Stock, "ACME"), (stockAccount.Type, stockAccount.CommodityMnemonic));
        Assert.Equal(7, plan.Transactions.Count);

        (string, Rational, Rational)[] Shape(QifPlannedTransaction x) => x.Splits.Select(s => (s.AccountPath, s.Amount, s.Value)).ToArray();
        Rational R(string s) => TestBook.R(s);

        Assert.Equal(new[] { ("Assets:Broker:Acme Corp", R("100"), R("1000")), ("Assets:Broker", R("-1010"), R("-1010")), ("Expenses:Commissions:Broker", R("10"), R("10")) }, Shape(plan.Transactions[0]));
        Assert.Equal(ReconcileState.Cleared, plan.Transactions[0].Splits[0].ReconcileState);
        Assert.Equal(new[] { ("Assets:Broker", R("25"), R("25")), ("Income:Dividends:Broker:Acme Corp", R("-25"), R("-25")) }, Shape(plan.Transactions[1]));
        // 2-for-1 split (Q is ten times the ratio): 100 more shares at zero value
        Assert.Equal(new[] { ("Assets:Broker:Acme Corp", R("100"), R("0")) }, Shape(plan.Transactions[2]));
        Assert.True(plan.Transactions[2].Splits[0].IsStockSplit);
        // sell without T: proceeds = shares * price - commission
        Assert.Equal(new[] { ("Assets:Broker:Acme Corp", R("-50"), R("-600")), ("Assets:Broker", R("595"), R("595")), ("Expenses:Commissions:Broker", R("5"), R("5")) }, Shape(plan.Transactions[3]));
        Assert.Equal(new[] { ("Assets:Broker", R("500"), R("500")), ("Assets:Checking", R("-500"), R("-500")) }, Shape(plan.Transactions[4]));
        Assert.Equal(new[] { ("Assets:Broker:Acme Corp", R("2"), R("25")), ("Income:Dividends:Broker:Acme Corp", R("-25"), R("-25")) }, Shape(plan.Transactions[5]));
        Assert.Equal(new[] { ("Assets:Broker", R("-3"), R("-3")), ("Expenses:Margin Interest:Broker", R("3"), R("3")) }, Shape(plan.Transactions[6]));
        var price = Assert.Single(plan.Prices);
        Assert.Equal((new DateOnly(2026, 6, 30), R("12.5")), (price.Date, price.Value));

        var result = importer.Commit(plan);
        Assert.Empty(result.Warnings);
        var acme = Assert.Single(result.CreatedCommodities);
        var stock = t.Book.FindAccountByFullName("Assets:Broker:Acme Corp")!;
        Assert.Same(acme, stock.Commodity);
        Assert.Equal(R("152"), stock.Balance);                                       // 100 + 100 - 50 + 2
        Assert.Equal(R("107"), t.Book.FindAccountByFullName("Assets:Broker")!.Balance);   // -1010 + 25 + 595 + 500 - 3
        Assert.All(result.CreatedTransactions, x => Assert.True(x.IsBalanced));
        Assert.Equal(1, result.PricesAdded);
        Assert.Equal(R("12.5"), t.Book.Prices.GetPrices(acme, t.Book.DefaultCurrency).Single().Value);

        // importing the price again does not add a second one for that day
        Assert.Equal(0, importer.Commit(new QifImporter(t.Book).Convert(new[] { QifFile.Parse("!Type:Prices\n\"ACME\",13,\"6/30/26\"\n^\n") })).PricesAdded);
    }

    [Fact]
    public void An_existing_security_is_reused()
    {
        var t = new TestBook();
        var acme = t.Book.Commodities.Add("NYSE", "ACME", "Acme Corp", 1000);
        var plan = new QifImporter(t.Book).Convert(new[] { QifFile.Parse(InvestQif) });
        Assert.Empty(plan.Commodities);
        Assert.Equal("NYSE", plan.Accounts.Single(a => a.FullName == "Assets:Broker:Acme Corp").CommodityNamespace);
        new QifImporter(t.Book).Commit(plan);
        Assert.Same(acme, t.Book.FindAccountByFullName("Assets:Broker:Acme Corp")!.Commodity);
    }

    [Fact]
    public void Excluded_planned_transactions_are_not_committed()
    {
        var t = new TestBook();
        var importer = new QifImporter(t.Book);
        var plan = importer.Convert(new[] { QifFile.Parse(BankQif) });
        plan.Transactions[0].Excluded = true;
        var result = importer.Commit(plan);
        Assert.Equal(1, result.Skipped);
        Assert.Equal(3, result.CreatedTransactions.Count);
    }
}
