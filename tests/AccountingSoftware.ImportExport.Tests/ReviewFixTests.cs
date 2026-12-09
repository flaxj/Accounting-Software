using AccountingSoftware.Core;

namespace AccountingSoftware.ImportExport.Tests;

/// <summary>Regression tests for the findings of the independent review.</summary>
public class ReviewFixTests
{
    private static Rational R(string s) => TestBook.R(s);

    // ------------------------------------------------------------------ CSV amounts must fit the selected format

    [Theory]
    [InlineData("12,50", ImportNumberFormat.Period)]        // decimal comma under the period format (was read as 1250)
    [InlineData("1.234,56", ImportNumberFormat.Period)]
    [InlineData("1,234.56", ImportNumberFormat.Comma)]
    [InlineData("12.50", ImportNumberFormat.Comma)]
    [InlineData("1e3", ImportNumberFormat.Period)]          // letters inside the number (was read as 13)
    [InlineData("1,23,456", ImportNumberFormat.Period)]     // groups must be three digits
    [InlineData("1234,567.00", ImportNumberFormat.Period)]
    [InlineData("1,234,56", ImportNumberFormat.Period)]
    [InlineData("12.3,4", ImportNumberFormat.Period)]       // no group separator after the decimal separator
    [InlineData(",5", ImportNumberFormat.Period)]
    [InlineData("USD", ImportNumberFormat.Period)]
    [InlineData("1 23", ImportNumberFormat.Period)]
    public void Amounts_in_the_wrong_format_are_rejected(string text, ImportNumberFormat format) =>
        Assert.False(ImportText.TryParseAmount(text, format, out _));

    [Theory]
    [InlineData("1,234", ImportNumberFormat.Period, "1234")]
    [InlineData("1.234", ImportNumberFormat.Comma, "1234")]
    [InlineData("1,234,567.891", ImportNumberFormat.Period, "1234567.891")]
    [InlineData("1 234,56", ImportNumberFormat.Comma, "1234.56")]
    [InlineData("1\u00A0234,56 €", ImportNumberFormat.Comma, "1234.56")]
    [InlineData(".5", ImportNumberFormat.Period, "0.5")]
    [InlineData("5.", ImportNumberFormat.Period, "5")]
    [InlineData("-$1,234.50", ImportNumberFormat.Period, "-1234.50")]
    [InlineData("-EUR 1,234.50", ImportNumberFormat.Period, "-1234.50")]
    [InlineData("12,50 kr", ImportNumberFormat.Comma, "12.50")]
    [InlineData("+7.25", ImportNumberFormat.Period, "7.25")]
    [InlineData("\u22123.10", ImportNumberFormat.Period, "-3.10")]
    public void Amounts_in_the_selected_format_still_parse(string text, ImportNumberFormat format, string expected)
    {
        Assert.True(ImportText.TryParseAmount(text, format, out var value));
        Assert.Equal(R(expected), value);
    }

    [Fact]
    public void A_csv_file_in_the_other_number_format_gives_line_errors_instead_of_wrong_amounts()
    {
        var t = new TestBook();
        CsvTransactionImportSettings Settings(ImportNumberFormat format) => new()
        {
            SkipStartLines = 1, DateFormat = ImportDateFormat.YearMonthDay, NumberFormat = format, Separators = ";",
            BaseAccountId = t.Bank.Id, BaseAccountName = t.Bank.FullName,
            ColumnTypes = { TransPropType.Date, TransPropType.Description, TransPropType.Amount },
        };
        const string csv = "Date;Payee;Amount\r\n2026-06-01;Baker;12,50\r\n2026-06-02;Rent;1.234,56\r\n";
        var importer = new CsvTransactionImporter(t.Book, Settings(ImportNumberFormat.Period));
        importer.Load(csv);
        Assert.Contains(importer.Verify(), e => e.Contains("2 line(s)"));
        Assert.Contains("12,50", importer.Lines[1].ErrorText);
        Assert.Throws<AccountingException>(() => importer.CreateDrafts());

        // with the right format the same file imports the right amounts
        var fixedImporter = new CsvTransactionImporter(t.Book, Settings(ImportNumberFormat.Comma));
        fixedImporter.Load(csv);
        Assert.Empty(fixedImporter.Verify());
        Assert.Equal(new[] { R("12.50"), R("1234.56") }, fixedImporter.CreateDrafts().Select(d => d.FirstSplit!.Amount));
    }

    [Fact]
    public void A_price_in_the_other_number_format_fails_instead_of_being_misread()
    {
        var t = new TestBook();
        var acme = t.Book.Commodities.Add("NASDAQ", "ACME", "Acme Corp", 10000);
        var importer = new CsvPriceImporter(t.Book, new CsvPriceImportSettings
        {
            Separators = ";", NumberFormat = ImportNumberFormat.Period,
            ColumnTypes = { PricePropType.Date, PricePropType.FromSymbol, PricePropType.Amount, PricePropType.ToCurrency },
        });
        importer.Load("2026-06-01;ACME;25,10;USD\n2026-06-02;ACME;26.10;USD\n");
        var result = importer.Import();
        Assert.Equal(1, result.Added);
        Assert.Equal(R("26.10"), Assert.Single(t.Book.Prices.GetPrices(acme, t.Book.DefaultCurrency)).Value);
    }

    // ------------------------------------------------------------------ QIF: transfers of investment "x" actions

    private const string Securities = "!Type:Security\nNAcme Corp\nSACME\nTStock\n^\n";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_BuyX_paid_from_checking_and_the_checking_side_record_move_the_cash_once(bool bankFirst)
    {
        var t = new TestBook();
        const string broker = "!Account\nNBroker\nTInvst\n^\n!Type:Invst\n" +
                              "D1/5/2026\nNBuyX\nYAcme Corp\nI10.00\nQ100\nT1,010.00\nO10.00\nL[Checking]\n^\n";
        const string checking = "!Account\nNChecking\nTBank\n^\n!Type:Bank\n" +
                                "D1/5/2026\nT-1,010.00\nPBuy Acme\nN77\nL[Broker]\n^\n" +
                                "D1/6/2026\nT-20.00\nPCoffee\nLDining\n^\n";
        var importer = new QifImporter(t.Book);
        var plan = importer.Convert(new[] { QifFile.Parse(Securities + (bankFirst ? checking + broker : broker + checking)) });

        Assert.Equal(1, plan.TransferHalvesMerged);
        Assert.Equal(2, plan.Transactions.Count);
        var buy = plan.Transactions.Single(x => x.IsInvestment);
        Assert.Equal("Assets:Broker", buy.QifAccountPath);
        Assert.Equal("Assets:Broker:Acme Corp", buy.NearAccountPath);
        Assert.Equal("77", buy.Num);                                           // merged from the dropped half
        Assert.Equal(new[] { ("Assets:Broker:Acme Corp", R("100"), R("1000")), ("Assets:Checking", R("-1010"), R("-1010")), ("Expenses:Commissions:Broker", R("10"), R("10")) },
            buy.Splits.Select(s => (s.AccountPath, s.Amount, s.Value)));

        var result = importer.Commit(plan);
        Assert.Empty(result.Warnings);
        Assert.Equal(R("-1030"), t.Book.FindAccountByFullName("Assets:Checking")!.Balance);   // -1010 once, -20
        Assert.True((t.Book.FindAccountByFullName("Assets:Broker")?.Balance ?? Rational.Zero).IsZero);   // no phantom deposit
        Assert.Equal(R("100"), t.Book.FindAccountByFullName("Assets:Broker:Acme Corp")!.Balance);
    }

    [Fact]
    public void DivX_SellX_and_MiscIncX_transfers_pair_with_the_other_accounts_records()
    {
        var t = new TestBook();
        const string qif = Securities +
            "!Account\nNBroker\nTInvst\n^\n!Type:Invst\n" +
            "D2/5/2026\nNDivX\nYAcme Corp\nT25.00\nL[Checking]\n^\n" +
            "D3/5/2026\nNSellX\nYAcme Corp\nI12.00\nQ50\nT595.00\nO5.00\nL[Checking]\n^\n" +
            "D4/5/2026\nNMiscIncX\nT8.00\nL[Checking]|Rebates\n^\n" +
            "D5/5/2026\nNIntIncX\nT3.00\nL[Checking]\n^\n" +                       // no checking-side record: kept as is
            "!Account\nNChecking\nTBank\n^\n!Type:Bank\n" +
            "D2/5/2026\nT25.00\nPAcme dividend\nL[Broker]\n^\n" +
            "D3/5/2026\nT595.00\nL[Broker]\n^\n" +
            "D4/5/2026\nT8.00\nL[Broker]\n^\n";
        var importer = new QifImporter(t.Book);
        var plan = importer.Convert(new[] { QifFile.Parse(qif) });
        Assert.Equal(3, plan.TransferHalvesMerged);
        Assert.Equal(4, plan.Transactions.Count);
        Assert.All(plan.Transactions, x => Assert.True(x.IsInvestment));
        var div = plan.Transactions[0];
        Assert.Equal(new[] { ("Assets:Checking", R("25")), ("Income:Dividends:Broker:Acme Corp", R("-25")) }, div.Splits.Select(s => (s.AccountPath, s.Value)));
        Assert.True(div.Splits[0].IsTransfer);
        Assert.Equal("Acme Corp", div.Description);

        // the shares sold must exist: give the account a holding first
        var acme = t.Book.Commodities.Add("STOCK", "ACME", "Acme Corp", 1_000_000);
        var broker = t.Book.CreateAccount("Broker", AccountType.Bank, parent: t.Assets);
        var stock = t.Book.CreateAccount("Acme Corp", AccountType.Stock, acme, broker);
        plan = importer.Convert(new[] { QifFile.Parse(qif) });
        Assert.Empty(plan.CommodityConflicts);
        var result = importer.Commit(plan);
        Assert.Empty(result.Warnings);
        Assert.Equal(R("631"), t.Book.FindAccountByFullName("Assets:Checking")!.Balance);     // 25 + 595 + 8 + 3, each once
        Assert.True(broker.Balance.IsZero);
        Assert.Equal(R("-50"), stock.Balance);
    }

    [Fact]
    public void A_transfer_between_two_brokerages_keeps_the_trade_and_drops_the_plain_transfer_whatever_the_order()
    {
        var t = new TestBook();
        const string qif = Securities +
            "!Account\nNBroker B\nTInvst\n^\n!Type:Invst\n" +
            "D3/5/2026\nNXIn\nT600.00\nL[Broker A]\n^\n" +
            "!Account\nNBroker A\nTInvst\n^\n!Type:Invst\n" +
            "D3/5/2026\nNSellX\nYAcme Corp\nI12.00\nQ50\nT600.00\nL[Broker B]\n^\n";
        var plan = new QifImporter(t.Book).Convert(new[] { QifFile.Parse(qif) });
        Assert.Equal(1, plan.TransferHalvesMerged);
        var sell = Assert.Single(plan.Transactions);
        Assert.Equal(new[] { ("Assets:Broker A:Acme Corp", R("-600")), ("Assets:Broker B", R("600")) }, sell.Splits.Select(s => (s.AccountPath, s.Value)));
    }

    // ------------------------------------------------------------------ QIF: commodity of mapped accounts

    [Fact]
    public void A_file_for_an_existing_foreign_currency_account_is_imported_in_that_currency()
    {
        var t = new TestBook();
        var eur = t.Book.Commodities.Currency("EUR");
        var euro = t.Book.CreateAccount("Euro Giro", AccountType.Bank, eur, t.Assets);
        const string qif = "!Account\nNEuro Giro\nTBank\n^\n!Type:Bank\nD6/1/2026\nT-40.00\nPBakery\nLBrot\n^\n";
        var importer = new QifImporter(t.Book);
        var plan = importer.Convert(new[] { QifFile.Parse(qif) });
        Assert.Same(eur, plan.Currency);
        Assert.Empty(plan.CommodityConflicts);
        Assert.Contains(plan.Warnings, w => w.Contains("EUR"));
        Assert.Equal("EUR", plan.Accounts.Single(a => a.FullName == "Expenses:Brot").CommodityMnemonic);

        var result = importer.Commit(plan);
        var txn = Assert.Single(result.CreatedTransactions);
        Assert.Same(eur, txn.Currency);
        Assert.Equal(R("-40"), euro.Balance);
        Assert.Same(eur, t.Book.FindAccountByFullName("Expenses:Brot")!.Commodity);
    }

    [Fact]
    public void Posting_into_an_existing_account_of_another_currency_is_reported_and_blocks_the_commit()
    {
        var t = new TestBook();
        var eur = t.Book.Commodities.Currency("EUR");
        var euro = t.Book.CreateAccount("Euro Giro", AccountType.Bank, eur, t.Assets);
        // the category maps to the existing USD account Expenses:Food, the account to the EUR account
        const string qif = "!Account\nNEuro Giro\nTBank\n^\n!Type:Bank\nD6/1/2026\nT-40.00\nPBakery\nLFood\n^\nD6/2/2026\nT-5.00\nPKiosk\nLSnacks\n^\n";
        var importer = new QifImporter(t.Book);
        var plan = importer.Convert(new[] { QifFile.Parse(qif) });
        var conflict = Assert.Single(plan.CommodityConflicts);
        Assert.Equal(("Expenses:Food", "CURRENCY::EUR", "CURRENCY::USD"), (conflict.AccountPath, conflict.ExpectedCommodity, conflict.ActualCommodity));
        Assert.Contains(plan.Warnings, w => w.Contains("Expenses:Food"));

        var ex = Assert.Throws<AccountingException>(() => importer.Commit(plan));
        Assert.Equal(ErrorCode.InvalidState, ex.Code);
        Assert.Empty(t.Book.Transactions);
        Assert.Null(t.Book.FindAccountByFullName("Expenses:Snacks"));              // nothing was written

        // an explicit currency that does not fit the near account is reported the same way
        var usdPlan = importer.Convert(new[] { QifFile.Parse(qif) }, new QifImportOptions { Currency = t.Book.DefaultCurrency });
        Assert.Equal("Assets:Euro Giro", Assert.Single(usdPlan.CommodityConflicts).AccountPath);
        Assert.Throws<AccountingException>(() => importer.Commit(usdPlan));

        // excluding the transaction concerned (or remapping) resolves it
        plan.Transactions[0].Excluded = true;
        var result = importer.Commit(plan);
        Assert.Single(result.CreatedTransactions);
        Assert.Equal(R("-5"), euro.Balance);
        Assert.True(t.Food.Balance.IsZero);

        var remapped = importer.ProposeMappings(new[] { QifFile.Parse(qif) });
        remapped.Categories["Food"].Path = "Expenses:Essen";
        Assert.Empty(importer.Convert(new[] { QifFile.Parse(qif) }, new QifImportOptions { Mappings = remapped }).CommodityConflicts);
    }

    [Fact]
    public void An_existing_security_account_with_another_commodity_blocks_the_commit()
    {
        var t = new TestBook();
        var other = t.Book.Commodities.Add("STOCK", "OTHER", "Other Corp", 1000);
        var broker = t.Book.CreateAccount("Broker", AccountType.Bank, parent: t.Assets);
        t.Book.CreateAccount("Acme Corp", AccountType.Stock, other, broker);
        const string qif = Securities + "!Account\nNBroker\nTInvst\n^\n!Type:Invst\nD1/5/2026\nNBuy\nYAcme Corp\nI10.00\nQ100\nT1,000.00\n^\n";
        var importer = new QifImporter(t.Book);
        var plan = importer.Convert(new[] { QifFile.Parse(qif) });
        var conflict = Assert.Single(plan.CommodityConflicts);
        Assert.Equal(("Assets:Broker:Acme Corp", "STOCK::ACME", "STOCK::OTHER"), (conflict.AccountPath, conflict.ExpectedCommodity, conflict.ActualCommodity));
        Assert.Throws<AccountingException>(() => importer.Commit(plan));
        Assert.Empty(t.Book.Transactions);
        Assert.Null(t.Book.Commodities.Lookup("STOCK", "ACME"));
    }

    [Fact]
    public void A_remembered_ofx_account_in_another_currency_is_not_used_automatically()
    {
        var t = new TestBook();
        var eur = t.Book.Commodities.Currency("EUR");
        var euro = t.Book.CreateAccount("Euro", AccountType.Bank, eur, t.Assets);
        const string ofx = """
            <OFX><BANKMSGSRSV1><STMTTRNRS><STMTRS>
            <CURDEF>USD</CURDEF>
            <BANKACCTFROM><BANKID>999</BANKID><ACCTID>555</ACCTID><ACCTTYPE>CHECKING</ACCTTYPE></BANKACCTFROM>
            <BANKTRANLIST>
            <STMTTRN><TRNTYPE>DEBIT</TRNTYPE><DTPOSTED>20260601</DTPOSTED><TRNAMT>-10.00</TRNAMT><FITID>A1</FITID><NAME>Shop</NAME></STMTTRN>
            </BANKTRANLIST>
            </STMTRS></STMTTRNRS></BANKMSGSRSV1></OFX>
            """;
        var importer = new OfxImporter(t.Book);
        var doc = OfxParser.Parse(ofx);
        AccountImportMap.SetOnlineId(euro, doc.Statements[0].OnlineAccountId);     // e.g. remembered before the account's currency was known

        var batch = importer.Prepare(doc);
        var st = Assert.Single(batch.Statements);
        Assert.Null(st.Account);
        Assert.False(st.AccountMatchedAutomatically);
        Assert.Contains(batch.Warnings, w => w.Contains("Assets:Euro") && w.Contains("EUR") && w.Contains("USD"));
        importer.CreateDrafts(batch);
        Assert.Empty(batch.Drafts);
        Assert.Equal(1, batch.SkippedTransactions);

        // a matching account is still picked up automatically
        AccountImportMap.SetOnlineId(euro, null);
        AccountImportMap.SetOnlineId(t.Bank, doc.Statements[0].OnlineAccountId);
        var again = importer.Read(ofx);
        Assert.Same(t.Bank, again.Statements[0].Account);
        Assert.Single(again.Drafts);
    }

    // ------------------------------------------------------------------ QIF: signs of investment amounts

    [Fact]
    public void A_negative_dividend_or_income_record_keeps_its_sign()
    {
        var t = new TestBook();
        const string qif = Securities + "!Account\nNBroker\nTInvst\n^\n!Type:Invst\n" +
                           "D2/5/2026\nNDiv\nYAcme Corp\nT25.00\n^\n" +
                           "D2/6/2026\nNDiv\nYAcme Corp\nT-12.34\n^\n" +               // reversal
                           "D2/7/2026\nNMiscInc\nT-1.50\nLFees\n^\n" +
                           "D2/8/2026\nNMiscExp\nT-2.00\nLFees\n^\n" +                 // expense refund
                           "D2/9/2026\nNBuy\nYAcme Corp\nI10.00\nQ-3\nT-30.00\n^\n";   // redundant sign on a trade
        var importer = new QifImporter(t.Book);
        var plan = importer.Convert(new[] { QifFile.Parse(qif) });
        (string, Rational)[] Shape(int i) => plan.Transactions[i].Splits.Select(s => (s.AccountPath, s.Value)).ToArray();
        Assert.Equal(new[] { ("Assets:Broker", R("25")), ("Income:Dividends:Broker:Acme Corp", R("-25")) }, Shape(0));
        Assert.Equal(new[] { ("Assets:Broker", R("-12.34")), ("Income:Dividends:Broker:Acme Corp", R("12.34")) }, Shape(1));
        Assert.Equal(R("-1.50"), plan.Transactions[2].Splits[0].Value);
        Assert.Equal(R("2.00"), plan.Transactions[3].Splits[0].Value);
        Assert.Equal(new[] { ("Assets:Broker:Acme Corp", R("30")), ("Assets:Broker", R("-30")) }, Shape(4));
        Assert.Equal(R("3"), plan.Transactions[4].Splits[0].Amount);
        var warning = Assert.Single(plan.Warnings);
        Assert.Contains("read as positive", warning);

        importer.Commit(plan);
        Assert.Equal(R("-12.66"), t.Book.FindAccountByFullName("Income:Dividends:Broker:Acme Corp")!.Balance);
        Assert.Equal(R("-16.84"), t.Book.FindAccountByFullName("Assets:Broker")!.Balance);   // 25 - 12.34 - 1.50 + 2 - 30
    }

    // ------------------------------------------------------------------ QIF: Port and mixed sections

    [Fact]
    public void Port_sections_are_investment_sections_and_mixed_sections_decide_per_record()
    {
        var file = QifFile.Parse(Securities +
            "!Account\nNPortfolio\nTPort\n^\n!Type:Port\n" +
            "D1/5/2026\nNBuy\nYAcme Corp\nI10.00\nQ100\nT1,000.00\n^\n" +
            "!Account\nNPension\nT401(k)/403(b)\n^\n!Type:401(k)/403(b)\n" +
            "D1/6/2026\nNBuy\nYAcme Corp\nI10.00\nQ5\nT50.00\n^\n" +
            "D1/7/2026\nN123\nT-9.00\nPFee\nLFees\n^\n" +
            "!Account\nNChecking\nTBank\n^\n!Type:Bank\n" +
            "D1/8/2026\nNBuy\nT-1.00\nPOdd number\n^\n");
        Assert.Empty(file.Warnings);
        Assert.Equal(new[] { true, true, false, false }, file.Transactions.Select(x => x.IsInvestment));
        Assert.Equal(("Buy", "", "Acme Corp", "100"), (file.Transactions[0].Action, file.Transactions[0].Number, file.Transactions[0].Security, file.Transactions[0].QuantityText));
        Assert.Equal("Buy", file.Transactions[1].Action);
        Assert.Equal(("123", ""), (file.Transactions[2].Number, file.Transactions[2].Action));
        Assert.Equal("Buy", file.Transactions[3].Number);                        // a plain bank section is never investment

        var t = new TestBook();
        var importer = new QifImporter(t.Book);
        var plan = importer.Convert(new[] { file });
        Assert.Equal(AccountType.Bank, plan.Accounts.Single(a => a.FullName == "Assets:Portfolio").Type);
        Assert.Equal(new[] { ("Assets:Portfolio:Acme Corp", R("100"), R("1000")), ("Assets:Portfolio", R("-1000"), R("-1000")) },
            plan.Transactions[0].Splits.Select(s => (s.AccountPath, s.Amount, s.Value)));
        importer.Commit(plan);
        Assert.Equal(R("100"), t.Book.FindAccountByFullName("Assets:Portfolio:Acme Corp")!.Balance);
        Assert.Equal(R("5"), t.Book.FindAccountByFullName("Assets:Pension:Acme Corp")!.Balance);
        Assert.Equal(R("-59"), t.Book.FindAccountByFullName("Assets:Pension")!.Balance);
    }

    // ------------------------------------------------------------------ CSV export precision

    [Fact]
    public void Export_writes_amounts_at_the_account_scu_and_they_import_back_unchanged()
    {
        var t = new TestBook();
        var fund = t.Book.Commodities.Add("FUND", "GLOB", "Global Fund", 100);
        var odd = t.Book.Commodities.Add("STOCK", "EIGHTH", "Eighths Inc", 8);
        var fundAccount = t.Book.CreateAccount("Fund", AccountType.Mutual, fund, t.Assets);
        fundAccount.SetNonStandardScu(10000);
        var oddAccount = t.Book.CreateAccount("Eighths", AccountType.Stock, odd, t.Assets);
        var date = new DateOnly(2026, 6, 1);

        var buy = t.Book.NewTransaction(null, date, "Buy fund");
        buy.AddSplit(fundAccount, R("12.3456"), R("100.00"));
        buy.AddSplit(t.Bank, R("-100.00"), R("-100.00"));
        buy.Commit();
        var buyOdd = t.Book.NewTransaction(null, date.AddDays(1), "Buy eighths");
        buyOdd.AddSplit(oddAccount, R("1234.125"), R("50.00"));
        buyOdd.AddSplit(t.Bank, R("-50.00"), R("-50.00"));
        buyOdd.Commit();
        Assert.Equal(R("12.3456"), fundAccount.Balance);
        Assert.Equal(R("1234.125"), oddAccount.Balance);

        string csv = CsvExporter.ExportTransactions(t.Book, new[] { fundAccount, oddAccount });
        var rows = CsvTokenizer.SplitDelimited(csv, ",");
        int withSym = rows[0].IndexOf("Amount With Sym"), num = rows[0].IndexOf("Amount Num.");
        var fundRow = rows.Single(r => r[9] == "Assets:Fund");
        Assert.Equal("12.3456", fundRow[num]);
        Assert.EndsWith("12.3456", fundRow[withSym]);
        var oddRow = rows.Single(r => r[9] == "Assets:Eighths");
        Assert.Equal("1234.125", oddRow[num]);
        Assert.EndsWith("1,234.125", oddRow[withSym]);
        Assert.Equal("-100.00", rows.First(r => r[9] == "Assets:Bank")[num]);

        string simple = CsvExporter.ExportTransactions(t.Book, new[] { fundAccount }, simpleLayout: true);
        Assert.Contains("12.3456", simple);

        Assert.Equal("0.125", CsvExporter.Plain(R("0.125"), 8));
        Assert.Equal("0.1250", CsvExporter.Plain(R("0.125"), 10000));
        Assert.Equal("3", CsvExporter.Plain(R("3"), 1));
        Assert.Equal("0.13", CsvExporter.Plain(R("0.125"), fund));

        // round trip into a book with the same accounts
        var target = new TestBook();
        var fund2 = target.Book.Commodities.Add("FUND", "GLOB", "Global Fund", 100);
        var odd2 = target.Book.Commodities.Add("STOCK", "EIGHTH", "Eighths Inc", 8);
        var fundAccount2 = target.Book.CreateAccount("Fund", AccountType.Mutual, fund2, target.Assets);
        fundAccount2.SetNonStandardScu(10000);
        var oddAccount2 = target.Book.CreateAccount("Eighths", AccountType.Stock, odd2, target.Assets);
        var importer = new CsvTransactionImporter(target.Book);
        importer.ApplyPreset(CsvPresets.Find(target.Book, CsvPresetKind.Transactions, CsvPresets.ExportFormatName)!);
        importer.Load(csv);
        Assert.Empty(importer.Verify());
        var session = new ImportSession(target.Book, ImportSettings.Default with { MarkAddedAsCleared = false });
        session.AddDrafts(importer.CreateDrafts());
        var result = session.Apply();
        Assert.Equal(2, result.Added);
        Assert.Empty(result.Warnings);
        Assert.Equal(R("12.3456"), fundAccount2.Balance);
        Assert.Equal(R("1234.125"), oddAccount2.Balance);
        Assert.Equal(R("-150"), target.Bank.Balance);
    }

    // ------------------------------------------------------------------ merging the import account away

    [Fact]
    public void Merging_the_import_account_away_carries_its_learned_data_to_the_survivor()
    {
        var t = new TestBook();
        var holder = t.Book.CreateAccount("Old", AccountType.Asset);
        var dup = t.Book.CreateAccount("Bank", AccountType.Bank, parent: holder);
        var date = new DateOnly(2026, 6, 1);

        // the duplicate was the import account: it owns the learned data and the bank's account id
        AccountImportMap.AddBayes(dup, new[] { "MARKET", "FRESH" }, t.Food);
        AccountImportMap.AddBayes(dup, new[] { "SHELL" }, t.Fuel);
        AccountImportMap.Add(t.Book, dup, AccountImportMap.DescriptionCategory, "Employer Inc", t.Salary);
        AccountImportMap.Add(t.Book, dup, AccountImportMap.DescriptionCategory, "Both", t.Fuel);
        AccountImportMap.Add(t.Book, dup, AccountImportMap.MemoCategory, "rent", t.Savings);
        AccountImportMap.SetOnlineId(dup, "0001 12345");
        AccountImportMap.SetAppendText(dup, true);
        // the survivor already knows a little
        AccountImportMap.AddBayes(t.Bank, new[] { "MARKET" }, t.Food);
        AccountImportMap.Add(t.Book, t.Bank, AccountImportMap.DescriptionCategory, "Both", t.Food);

        dup.MoveTo(t.Assets);                              // two "Bank" siblings under Assets
        Assert.Equal(1, t.Assets.MergeDuplicateChildren());
        var survivor = t.Book.FindAccountByFullName("Assets:Bank")!;
        Assert.Single(t.Assets.Children, a => a.Name == "Bank");

        Assert.Same(survivor, AccountImportMap.FindByOnlineId(t.Book, "0001 12345"));
        Assert.True(AccountImportMap.GetAppendText(survivor));
        Assert.Same(t.Food, AccountImportMap.FindBayes(survivor, new[] { "FRESH" }));
        Assert.Same(t.Fuel, AccountImportMap.FindBayes(survivor, new[] { "SHELL" }));
        var market = AccountImportMap.List(t.Book).Single(e => ReferenceEquals(e.BaseAccount, survivor) && e.Category == AccountImportMap.BayesCategory && e.Key == "MARKET");
        Assert.Equal(2, market.Count);                     // counts are added
        Assert.Same(t.Salary, AccountImportMap.Find(t.Book, survivor, AccountImportMap.DescriptionCategory, "Employer Inc"));
        Assert.Same(t.Savings, AccountImportMap.Find(t.Book, survivor, AccountImportMap.MemoCategory, "rent"));
        // an entry the survivor already had wins
        var both = AccountImportMap.Find(t.Book, survivor, AccountImportMap.DescriptionCategory, "Both");
        Assert.Same(ReferenceEquals(survivor, t.Bank) ? t.Food : t.Fuel, both);

        // the next download finds the account and proposes the learned destination
        var session = new ImportSession(t.Book);
        var row = session.AddDrafts(new[] { t.Draft(survivor, "-12.00", date, "FRESH") })[0];
        Assert.Same(t.Food, row.DestAccount);
    }

    [Fact]
    public void MergeOwnData_keeps_what_the_target_has_and_reports_the_number_of_entries()
    {
        var t = new TestBook();
        AccountImportMap.SetOnlineId(t.Bank, "A");
        AccountImportMap.SetOnlineId(t.Savings, "B");
        AccountImportMap.AddBayes(t.Savings, new[] { "X" }, t.Food);
        Assert.Equal(1, AccountImportMap.MergeOwnData(t.Savings, t.Bank));
        Assert.Equal("A", AccountImportMap.GetOnlineId(t.Bank));
        Assert.False(AccountImportMap.GetAppendText(t.Bank));
        Assert.Same(t.Food, AccountImportMap.FindBayes(t.Bank, new[] { "X" }));
        Assert.Equal(0, AccountImportMap.MergeOwnData(t.Bank, t.Bank));
    }
}
