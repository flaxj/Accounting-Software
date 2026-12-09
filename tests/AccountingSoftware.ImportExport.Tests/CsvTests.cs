using AccountingSoftware.Core;

namespace AccountingSoftware.ImportExport.Tests;

public class CsvTests
{
    private static readonly DateOnly Today = new(2026, 6, 15);

    // ------------------------------------------------------------------ tokenizer and text parsing

    [Fact]
    public void Delimited_tokenizer_handles_quotes_embedded_separators_line_breaks_and_empty_lines()
    {
        var rows = CsvTokenizer.SplitDelimited("a,\"b,1\",c\r\n\r\n\"multi\nline\",\"say \"\"hi\"\"\",\n\uFEFFx;y", ",;");
        Assert.Equal(3, rows.Count);
        Assert.Equal(new[] { "a", "b,1", "c" }, rows[0]);
        Assert.Equal(new[] { "multi\nline", "say \"hi\"", "" }, rows[1]);
        Assert.Equal(new[] { "\uFEFFx", "y" }, rows[2]);
    }

    [Fact]
    public void Backslash_escapes_only_apply_when_enabled()
    {
        Assert.Equal(new[] { @"C:\dir", "b" }, CsvTokenizer.SplitDelimited(@"C:\dir,b", ",")[0]);
        Assert.Equal(new[] { "a,b", "c\"d" }, CsvTokenizer.SplitDelimited("a\\,b,c\\\"d", ",", enableEscape: true)[0]);
    }

    [Fact]
    public void Fixed_width_tokenizer_cuts_columns_and_trims()
    {
        var rows = CsvTokenizer.SplitFixedWidth("2026-06-01Coffee      -4.50\nshort\n", new[] { 10, 12, 5 });
        Assert.Equal(new[] { "2026-06-01", "Coffee", "-4.50" }, rows[0]);
        Assert.Equal(new[] { "short", "", "" }, rows[1]);
    }

    [Fact]
    public void Output_lines_quote_only_when_needed_unless_quote_all()
    {
        Assert.Equal("a,\"b,c\",\"say \"\"x\"\"\",\"two\nlines\"", CsvTokenizer.FormatLine(new[] { "a", "b,c", "say \"x\"", "two\nlines" }));
        Assert.Equal("\"a\";\"b\"", CsvTokenizer.FormatLine(new[] { "a", "b" }, ";", quoteAll: true));
    }

    [Theory]
    [InlineData("2026-06-01", ImportDateFormat.YearMonthDay, 2026, 6, 1)]
    [InlineData("20260601", ImportDateFormat.YearMonthDay, 2026, 6, 1)]
    [InlineData("01/06/2026", ImportDateFormat.DayMonthYear, 2026, 6, 1)]
    [InlineData("06/01/2026", ImportDateFormat.MonthDayYear, 2026, 6, 1)]
    [InlineData("6.1.26", ImportDateFormat.MonthDayYear, 2026, 6, 1)]
    [InlineData("1.6.99", ImportDateFormat.DayMonthYear, 1999, 6, 1)]
    [InlineData("01062026", ImportDateFormat.DayMonthYear, 2026, 6, 1)]
    [InlineData("1/6", ImportDateFormat.DayMonth, 2026, 6, 1)]
    [InlineData("6/1", ImportDateFormat.MonthDay, 2026, 6, 1)]
    [InlineData("2026-06-01T10:59:00Z", ImportDateFormat.YearMonthDay, 2026, 6, 1)]
    public void Dates_parse_in_the_selected_format(string text, ImportDateFormat format, int y, int m, int d)
    {
        Assert.True(ImportText.TryParseDate(text, format, Today, out var date));
        Assert.Equal(new DateOnly(y, m, d), date);
    }

    [Theory]
    [InlineData("31/02/2026", ImportDateFormat.DayMonthYear)]
    [InlineData("13/13/2026", ImportDateFormat.MonthDayYear)]
    [InlineData("hello", ImportDateFormat.YearMonthDay)]
    [InlineData("", ImportDateFormat.YearMonthDay)]
    public void Invalid_dates_are_rejected(string text, ImportDateFormat format) =>
        Assert.False(ImportText.TryParseDate(text, format, Today, out _));

    [Theory]
    [InlineData("1,234.56", ImportNumberFormat.Period, "1234.56")]
    [InlineData("1.234,56", ImportNumberFormat.Comma, "1234.56")]
    [InlineData("$ 12.50", ImportNumberFormat.Period, "12.50")]
    [InlineData("(12.50)", ImportNumberFormat.Period, "-12.50")]
    [InlineData("12,50-", ImportNumberFormat.Comma, "-12.50")]
    [InlineData("-€ 7", ImportNumberFormat.Comma, "-7")]
    [InlineData("USD 1'000.25", ImportNumberFormat.Period, "1000.25")]
    public void Amounts_parse_exactly(string text, ImportNumberFormat format, string expected)
    {
        Assert.True(ImportText.TryParseAmount(text, format, out var value));
        Assert.Equal(Rational.Parse(expected), value);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData("1.2.3")]
    [InlineData("12#")]
    public void Invalid_amounts_are_rejected(string text) => Assert.False(ImportText.TryParseAmount(text, ImportNumberFormat.Period, out _));

    // ------------------------------------------------------------------ transaction import, two-split

    private static CsvTransactionImportSettings BankSettings(TestBook t) => new()
    {
        SkipStartLines = 1, DateFormat = ImportDateFormat.DayMonthYear, NumberFormat = ImportNumberFormat.Comma, Separators = ";",
        BaseAccountId = t.Bank.Id, BaseAccountName = t.Bank.FullName,
        ColumnTypes = { TransPropType.Date, TransPropType.Description, TransPropType.Amount, TransPropType.AmountNeg, TransPropType.Memo, TransPropType.Num },
    };

    private const string BankCsv =
        "Date;Payee;In;Out;Text;No\r\n" +
        "02.06.2026;Employer Inc;2.500,00;;June salary;\r\n" +
        "01.06.2026;Supermarket;;45,10;card;101\r\n" +
        "03.06.2026;\"Fuel; Station\";;60,00;;\r\n";

    [Fact]
    public void Two_split_import_with_a_base_account_creates_one_draft_per_line_ordered_by_date()
    {
        var t = new TestBook();
        var importer = new CsvTransactionImporter(t.Book, BankSettings(t));
        importer.Load(BankCsv);
        Assert.Empty(importer.Verify());
        Assert.Equal(6, importer.ColumnCount);
        Assert.True(importer.Lines[0].Skipped);

        var drafts = importer.CreateDrafts();
        Assert.Equal(3, drafts.Count);
        Assert.Equal(new[] { "Supermarket", "Employer Inc", "Fuel; Station" }, drafts.Select(d => d.Description));
        Assert.Equal(TestBook.R("-45.10"), drafts[0].FirstSplit!.Amount);
        Assert.Equal("101", drafts[0].Num);
        Assert.Equal("card", drafts[0].FirstSplit!.Memo);
        Assert.Equal(TestBook.R("2500"), drafts[1].FirstSplit!.Value);
        Assert.All(drafts, d => { Assert.Single(d.Splits); Assert.Same(t.Bank, d.FirstSplit!.Account); Assert.Equal("csv", d.Source); Assert.Null(d.FirstSplit.OnlineId); });

        var session = new ImportSession(t.Book);
        var rows = session.AddDrafts(drafts);
        session.SetDestination(rows[0], t.Food);
        session.SetDestination(rows[1], t.Salary);
        session.SetDestination(rows[2], t.Fuel);
        Assert.Equal(3, session.Apply().Added);
        Assert.Equal(TestBook.R("2394.90"), t.Bank.Balance);
        Assert.Equal(TestBook.R("-2500"), t.Salary.Balance);
    }

    [Fact]
    public void Column_assignment_is_validated_before_import()
    {
        var t = new TestBook();
        var importer = new CsvTransactionImporter(t.Book, new CsvTransactionImportSettings { ColumnTypes = { TransPropType.Num } });
        importer.Load("1\n");
        var errors = importer.Verify();
        Assert.Contains(errors, e => e.Contains("date column"));
        Assert.Contains(errors, e => e.Contains("account column or set a base account"));
        Assert.Contains(errors, e => e.Contains("description column"));
        Assert.Contains(errors, e => e.Contains("amount"));
        var ex = Assert.Throws<AccountingException>(() => importer.CreateDrafts());
        Assert.Equal(ErrorCode.InvalidState, ex.Code);

        importer.Settings = new CsvTransactionImportSettings
        {
            ColumnTypes = { TransPropType.Date, TransPropType.Description, TransPropType.Amount, TransPropType.UniqueId, TransPropType.Date },
            BaseAccountId = t.Bank.Id,
        };
        errors = importer.Verify();
        Assert.Contains(errors, e => e.Contains("Transaction ID"));
        Assert.Contains(errors, e => e.Contains("more than once"));

        importer.Settings = new CsvTransactionImportSettings
        {
            MultiSplit = true, ColumnTypes = { TransPropType.Date, TransPropType.Description, TransPropType.Amount, TransPropType.TAccount },
        };
        errors = importer.Verify();
        Assert.Contains(errors, e => e.Contains("select an account column"));
        Assert.Contains(errors, e => e.Contains("Transfer columns"));
    }

    [Fact]
    public void Lines_with_errors_block_the_import_until_skipped()
    {
        var t = new TestBook();
        var importer = new CsvTransactionImporter(t.Book, BankSettings(t));
        importer.Load(BankCsv + "31.02.2026;Bad date;;1,00;;\r\n05.06.2026;;;abc;;\r\n");
        var errors = importer.Verify();
        Assert.Contains(errors, e => e.Contains("2 line(s)"));
        Assert.Contains("Date", importer.Lines[4].ErrorText);
        Assert.Equal(2, importer.Lines[5].Errors.Count);     // no description, bad amount
        Assert.Throws<AccountingException>(() => importer.CreateDrafts());

        importer.SkipErrorLines = true;
        Assert.Empty(importer.Verify());
        Assert.Equal(3, importer.CreateDrafts().Count);
        Assert.True(importer.Lines[4].Skipped);
    }

    [Fact]
    public void Header_footer_and_alternate_lines_are_skipped()
    {
        var t = new TestBook();
        var s = BankSettings(t);
        s.SkipEndLines = 1; s.SkipAltLines = true;
        var importer = new CsvTransactionImporter(t.Book, s);
        importer.Load(BankCsv + "TOTAL;;;;;\r\n");
        Assert.Empty(importer.Verify());
        Assert.Equal(new[] { true, false, true, false, true }, importer.Lines.Select(l => l.Skipped));
        Assert.Equal(2, importer.CreateDrafts().Count);
    }

    [Fact]
    public void An_empty_amount_cell_is_zero_and_several_amount_columns_are_summed()
    {
        var t = new TestBook();
        var s = new CsvTransactionImportSettings
        {
            BaseAccountId = t.Bank.Id,
            ColumnTypes = { TransPropType.Date, TransPropType.Description, TransPropType.Amount, TransPropType.Amount, TransPropType.AmountNeg },
        };
        var importer = new CsvTransactionImporter(t.Book, s);
        importer.Load("2026-06-01,Sum,10,2.5,1\n2026-06-02,Nothing,,,\n2026-06-03,Short line\n");
        var drafts = importer.CreateDrafts();
        Assert.Equal(TestBook.R("11.5"), drafts[0].FirstSplit!.Amount);
        Assert.True(drafts[1].FirstSplit!.Amount.IsZero);
        Assert.True(drafts[2].FirstSplit!.Amount.IsZero);       // short lines are padded
    }

    [Fact]
    public void Account_and_transfer_columns_resolve_by_full_name_or_saved_mapping()
    {
        var t = new TestBook();
        var s = new CsvTransactionImportSettings
        {
            ColumnTypes = { TransPropType.Date, TransPropType.Account, TransPropType.Description, TransPropType.Amount, TransPropType.TAccount, TransPropType.TMemo, TransPropType.RecState, TransPropType.RecDate },
        };
        var importer = new CsvTransactionImporter(t.Book, s);
        importer.Load(
            "2026-06-01,Assets:Bank,Lunch,-12.00,Expenses:Food,eat,c,\n" +
            "2026-06-02,Giro,Petrol,-40.00,Car,,y,2026-06-30\n" +
            "2026-06-03,Assets:Bank,No transfer,-1.00,,,n,\n");
        var errors = importer.Verify();
        Assert.Equal(new[] { "Giro", "Car" }, importer.UnresolvedAccounts);
        Assert.Contains(errors, e => e.Contains("Giro"));

        importer.MapAccount("Giro", t.Bank);
        importer.MapAccount("Car", t.Fuel);
        Assert.Empty(importer.Verify());
        var drafts = importer.CreateDrafts();

        Assert.Equal(2, drafts[0].Splits.Count);
        Assert.Same(t.Food, drafts[0].Splits[1].Account);
        Assert.Equal(TestBook.R("12"), drafts[0].Splits[1].Value);
        Assert.Equal("eat", drafts[0].Splits[1].Memo);
        Assert.Equal(ReconcileState.Cleared, drafts[0].FirstSplit!.ReconcileState);
        Assert.True(drafts[0].Imbalance().IsZero);

        Assert.Same(t.Bank, drafts[1].FirstSplit!.Account);
        Assert.Same(t.Fuel, drafts[1].Splits[1].Account);
        Assert.Equal(ReconcileState.Reconciled, drafts[1].FirstSplit!.ReconcileState);
        Assert.Equal(new DateOnly(2026, 6, 30), drafts[1].FirstSplit!.ReconcileDate);
        Assert.Single(drafts[2].Splits);

        // the mapping is remembered in the book for the next file
        var again = new CsvTransactionImporter(t.Book, s);
        again.Load("2026-07-01,Giro,Again,-1.00,Car,,n,\n");
        Assert.Empty(again.Verify());

        var session = new ImportSession(t.Book);
        session.AddDrafts(drafts);
        var result = session.Apply();
        Assert.Equal(3, result.Added);
        var reconciled = result.CreatedTransactions[1].FindSplit(t.Bank)!;
        Assert.Equal(ReconcileState.Reconciled, reconciled.ReconcileState);
        Assert.Equal(new DateOnly(2026, 6, 30), reconciled.ReconciledDate);
    }

    [Fact]
    public void A_reconciled_state_needs_a_date_and_unknown_states_are_errors()
    {
        var t = new TestBook();
        var s = new CsvTransactionImportSettings
        {
            BaseAccountId = t.Bank.Id,
            ColumnTypes = { TransPropType.Date, TransPropType.Description, TransPropType.Amount, TransPropType.RecState, TransPropType.RecDate },
        };
        var importer = new CsvTransactionImporter(t.Book, s);
        importer.Load("2026-06-01,A,1,y,\n2026-06-01,B,1,q,\n2026-06-01,C,1,v,\n");
        importer.Verify();
        Assert.Contains("needs a reconcile date", importer.Lines[0].ErrorText);
        Assert.Contains("not a reconcile state", importer.Lines[1].ErrorText);
        Assert.Empty(importer.Lines[2].Errors);      // voided reads as not reconciled
    }

    [Fact]
    public void Foreign_currency_lines_need_a_value_a_price_or_a_price_in_the_book()
    {
        var t = new TestBook();
        var eur = t.Book.Commodities.Currency("EUR");
        var euro = t.Book.CreateAccount("Euro", AccountType.Bank, eur, t.Assets);
        var stockCommodity = t.Book.Commodities.Add("NASDAQ", "ACME", "Acme Corp", 10000);
        var stock = t.Book.CreateAccount("ACME", AccountType.Stock, stockCommodity, t.Assets);

        var s = new CsvTransactionImportSettings
        {
            ColumnTypes = { TransPropType.Date, TransPropType.Account, TransPropType.Description, TransPropType.Amount, TransPropType.Price, TransPropType.TAccount, TransPropType.Commodity },
        };
        var importer = new CsvTransactionImporter(t.Book, s);
        importer.Load(
            "2026-06-01,Assets:ACME,Buy shares,10,25.5,Assets:Bank,\n" +       // stock: currency from the parent (USD), value = amount * price
            "2026-06-02,Assets:Bank,Buy euros,-110,1.10,Assets:Euro,\n" +       // transfer amount = value / price
            "2026-06-03,Assets:ACME,No price,5,,Assets:Bank,\n" +
            "2026-06-04,Assets:Euro,In dollars,100,1.2,Assets:Bank,USD\n");
        importer.Verify();
        Assert.Contains("no price found", importer.Lines[2].ErrorText);
        importer.SkipErrorLines = true;
        var drafts = importer.CreateDrafts();
        Assert.Equal(3, drafts.Count);

        Assert.Equal("USD", drafts[0].Currency.Mnemonic);
        Assert.Equal(TestBook.R("10"), drafts[0].FirstSplit!.Amount);
        Assert.Equal(TestBook.R("255"), drafts[0].FirstSplit!.Value);
        Assert.Equal(TestBook.R("-255"), drafts[0].Splits[1].Amount);

        Assert.Equal(TestBook.R("-110"), drafts[1].FirstSplit!.Value);
        Assert.Equal(TestBook.R("100"), drafts[1].Splits[1].Amount);
        Assert.Equal(TestBook.R("110"), drafts[1].Splits[1].Value);

        Assert.Equal("USD", drafts[2].Currency.Mnemonic);
        Assert.Equal(TestBook.R("100"), drafts[2].FirstSplit!.Amount);
        Assert.Equal(TestBook.R("120"), drafts[2].FirstSplit!.Value);

        // with a price in the book the line without a price works too
        t.Book.Prices.Add(stockCommodity, t.Book.DefaultCurrency, new DateOnly(2026, 6, 1), TestBook.R("26"));
        importer.SkipErrorLines = false;
        Assert.Empty(importer.Verify());
        Assert.Equal(TestBook.R("130"), importer.CreateDrafts()[2].FirstSplit!.Value);
    }

    [Fact]
    public void A_transfer_into_a_foreign_account_without_any_rate_is_left_to_the_matcher_as_a_hint()
    {
        var t = new TestBook();
        var eur = t.Book.Commodities.Currency("EUR");
        var euro = t.Book.CreateAccount("Euro", AccountType.Bank, eur, t.Assets);
        var s = new CsvTransactionImportSettings
        {
            BaseAccountId = t.Bank.Id,
            ColumnTypes = { TransPropType.Date, TransPropType.Description, TransPropType.Amount, TransPropType.TAccount, TransPropType.TMemo },
        };
        var importer = new CsvTransactionImporter(t.Book, s);
        importer.Load("2026-06-01,Exchange,-110,Assets:Euro,cash\n");
        var draft = importer.CreateDrafts().Single();
        Assert.Single(draft.Splits);
        Assert.Same(euro, draft.LastSplit!.Account);
        Assert.Equal("cash", draft.LastSplit.Memo);

        var session = new ImportSession(t.Book);
        var row = session.AddDrafts(new[] { draft })[0];
        Assert.Same(euro, row.DestAccount);
        session.SetDestination(row, euro, TestBook.R("100"));
        var txn = session.Apply().CreatedTransactions.Single();
        Assert.Equal(TestBook.R("100"), txn.FindSplit(euro)!.Amount);
        Assert.Equal("cash", txn.FindSplit(euro)!.Memo);
    }

    // ------------------------------------------------------------------ transaction import, multi-split

    [Fact]
    public void Multi_split_lines_are_grouped_into_transactions()
    {
        var t = new TestBook();
        var s = new CsvTransactionImportSettings
        {
            MultiSplit = true, SkipStartLines = 1,
            ColumnTypes = { TransPropType.Date, TransPropType.Num, TransPropType.Description, TransPropType.Account, TransPropType.Amount, TransPropType.Memo, TransPropType.VoidReason },
        };
        var importer = new CsvTransactionImporter(t.Book, s);
        importer.Load(
            "Date,Num,Description,Account,Amount,Memo,Void\n" +
            "2026-06-01,7,Shopping,Assets:Bank,-100,,\n" +
            ",,,Expenses:Food,70,food,\n" +
            "2026-06-01,7,Shopping,Expenses:Fuel,30,fuel,\n" +
            "2026-06-01,8,Shopping,Assets:Bank,-5,,\n" +          // different number: new transaction
            ",,,Expenses:Food,5,,\n" +
            "2026-06-02,,Cancelled,Assets:Bank,-9,,bounced\n" +
            "2026-06-02,,Cancelled,Expenses:Food,9,,bounced\n");
        Assert.Empty(importer.Verify());
        var drafts = importer.CreateDrafts();
        Assert.Equal(3, drafts.Count);
        Assert.Equal(3, drafts[0].Splits.Count);
        Assert.Equal("7", drafts[0].Num);
        Assert.Equal(new[] { "", "food", "fuel" }, drafts[0].Splits.Select(x => x.Memo));
        Assert.True(drafts[0].Imbalance().IsZero);
        Assert.Equal(2, drafts[1].Splits.Count);
        Assert.Equal("bounced", drafts[2].VoidReason);

        var session = new ImportSession(t.Book);
        session.AddDrafts(drafts);
        var result = session.Apply();
        Assert.Equal(3, result.Added);
        Assert.Equal(TestBook.R("-105"), t.Bank.Balance);
        Assert.True(result.CreatedTransactions[2].IsVoided);
    }

    [Fact]
    public void A_multi_split_file_must_start_each_transaction_with_a_date_and_description()
    {
        var t = new TestBook();
        var s = new CsvTransactionImportSettings
        {
            MultiSplit = true, ColumnTypes = { TransPropType.Date, TransPropType.Description, TransPropType.Account, TransPropType.Amount },
        };
        var importer = new CsvTransactionImporter(t.Book, s);
        importer.Load(",,Assets:Bank,-1\n");
        Assert.NotEmpty(importer.Verify());
        Assert.Equal(2, importer.Lines[0].Errors.Count);
    }

    // ------------------------------------------------------------------ presets

    [Fact]
    public void Presets_are_saved_listed_replaced_and_deleted_and_built_ins_are_read_only()
    {
        var t = new TestBook();
        var list = CsvPresets.List(t.Book, CsvPresetKind.Transactions);
        Assert.Equal(new[] { CsvPresets.NoSettingsName, CsvPresets.ExportFormatName }, list.Select(p => p.Name));
        Assert.All(list, p => Assert.True(p.IsBuiltIn));

        var settings = BankSettings(t);
        var saved = CsvPresets.Save(t.Book, "My bank", settings);
        Assert.Equal("alice", saved.EnteredBy);
        settings.Separators = "|";                                   // the preset holds a copy
        Assert.Equal(";", CsvPresets.Find(t.Book, CsvPresetKind.Transactions, "My bank")!.Transactions!.Separators);

        CsvPresets.Save(t.Book, "My bank", settings);
        Assert.Single(t.Book.Collection<CsvImportPreset>());
        Assert.Equal("|", CsvPresets.Find(t.Book, CsvPresetKind.Transactions, "My bank")!.Transactions!.Separators);

        CsvPresets.Save(t.Book, "ECB rates", new CsvPriceImportSettings { ToCurrency = "USD" });
        Assert.Equal(3, CsvPresets.List(t.Book, CsvPresetKind.Transactions).Count);
        Assert.Equal(2, CsvPresets.List(t.Book, CsvPresetKind.Prices).Count);

        Assert.Equal(ErrorCode.ReadOnly, Assert.Throws<AccountingException>(() => CsvPresets.Save(t.Book, CsvPresets.ExportFormatName, settings)).Code);
        Assert.Equal(ErrorCode.ReadOnly, Assert.Throws<AccountingException>(() => CsvPresets.Delete(t.Book, CsvPresetKind.Transactions, CsvPresets.NoSettingsName)).Code);
        Assert.Throws<AccountingException>(() => CsvPresets.Save(t.Book, " ", settings));

        Assert.True(CsvPresets.Delete(t.Book, CsvPresetKind.Transactions, "My bank"));
        Assert.False(CsvPresets.Delete(t.Book, CsvPresetKind.Transactions, "My bank"));

        var importer = new CsvTransactionImporter(t.Book);
        importer.ApplyPreset(CsvPresets.Find(t.Book, CsvPresetKind.Transactions, CsvPresets.ExportFormatName)!);
        Assert.True(importer.Settings.MultiSplit);
        Assert.Equal(18, importer.Settings.ColumnTypes.Count);
    }

    [Fact]
    public void A_preset_resolves_its_base_account_by_name_in_another_book()
    {
        var t = new TestBook();
        var other = new TestBook();
        var settings = BankSettings(t);
        Assert.Same(other.Bank, settings.ResolveBaseAccount(other.Book));
        settings.SetBaseAccount(null);
        Assert.Null(settings.ResolveBaseAccount(other.Book));
    }

    // ------------------------------------------------------------------ prices

    [Fact]
    public void Price_import_adds_duplicates_or_replaces_and_reports_failures()
    {
        var t = new TestBook();
        var acme = t.Book.Commodities.Add("NASDAQ", "ACME", "Acme Corp", 10000);
        var settings = new CsvPriceImportSettings
        {
            SkipStartLines = 1,
            ColumnTypes = { PricePropType.Date, PricePropType.FromSymbol, PricePropType.FromNamespace, PricePropType.Amount, PricePropType.ToCurrency },
        };
        var importer = new CsvPriceImporter(t.Book, settings);
        importer.Load(
            "date,symbol,namespace,price,currency\n" +
            "2026-06-01,ACME,NASDAQ,25.123456789,USD\n" +
            "2026-06-02,ACME,,26,USD\n" +
            "2026-06-03,EUR,CURRENCY,1.1,USD\n" +
            "2026-06-03,ACME,NOWHERE,1,USD\n" +
            "2026-06-03,ACME,NASDAQ,1,ACME\n" +
            "2026-06-03,USD,CURRENCY,1,USD\n" +
            "bad,ACME,NASDAQ,1,USD\n" +
            "2026-06-03,ZZZ,NASDAQ,1,USD\n");
        var summary = importer.Import();
        Assert.Equal(3, summary.Added);
        Assert.Equal(5, summary.Failed);
        Assert.Equal(5, summary.Errors.Count);
        Assert.Contains(summary.Errors, e => e.StartsWith("line 5:") && e.Contains("NOWHERE"));

        var price = t.Book.Prices.GetPrices(acme, t.Book.DefaultCurrency).Single(p => p.Date == new DateOnly(2026, 6, 1));
        Assert.Equal(TestBook.R("25.123457"), price.Value);          // USD fraction 100 * 10000
        Assert.Equal(PriceSource.UserPrice, price.Source);
        Assert.Equal("last", price.Type);

        importer.Load("d,s,n,p,c\n2026-06-01,ACME,NASDAQ,30,USD\n");
        Assert.Equal(1, importer.Import().Duplicated);
        Assert.Equal(TestBook.R("25.123457"), t.Book.Prices.GetPrices(acme, t.Book.DefaultCurrency).Single(p => p.Date == new DateOnly(2026, 6, 1)).Value);
        Assert.Equal(1, importer.Import(overwrite: true).Replaced);
        Assert.Equal(TestBook.R("30"), t.Book.Prices.GetPrices(acme, t.Book.DefaultCurrency).Single(p => p.Date == new DateOnly(2026, 6, 1)).Value);
    }

    [Fact]
    public void Price_import_can_fix_commodity_and_currency_in_the_settings()
    {
        var t = new TestBook();
        var acme = t.Book.Commodities.Add("NASDAQ", "ACME", "Acme Corp", 10000);
        var importer = new CsvPriceImporter(t.Book, new CsvPriceImportSettings { ColumnTypes = { PricePropType.Date, PricePropType.Amount } });
        importer.Load("2026-06-01,12.5\n");
        Assert.Equal(2, importer.Verify().Count);
        Assert.Throws<AccountingException>(() => importer.Import());

        importer.Settings.FromCommodity = "NASDAQ::ACME";
        importer.Settings.ToCurrency = "USD";
        Assert.Empty(importer.Verify());
        Assert.Equal(1, importer.Import().Added);
        Assert.Equal(TestBook.R("12.5"), t.Book.Prices.GetPrices(acme, t.Book.DefaultCurrency).Single().Value);
    }
}
