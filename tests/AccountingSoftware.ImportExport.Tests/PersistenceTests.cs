using AccountingSoftware.Core;

namespace AccountingSoftware.ImportExport.Tests;

public class PersistenceTests
{
    [Fact]
    public void Register_is_idempotent_and_attaches_the_module()
    {
        ImportExportModule.Register();
        ImportExportModule.Register();
        Assert.Equal(typeof(CsvImportPreset), BookSerializer.GetModuleType(ImportExportModule.CsvPresetDiscriminator));
        var book = new Book(new ManualClock(2026, 6, 15), "USD");
        Assert.Contains(ImportExportModule.Name, book.AttachedModules);
    }

    [Fact]
    public void Everything_the_module_stores_round_trips_through_the_book_file()
    {
        var t = new TestBook();
        var day = new DateOnly(2026, 6, 1);

        // presets
        var settings = new CsvTransactionImportSettings
        {
            MultiSplit = true, Separators = ";", SkipStartLines = 2, SkipAltLines = true, DateFormat = ImportDateFormat.DayMonthYear,
            NumberFormat = ImportNumberFormat.Comma, FileFormat = CsvFileFormat.FixedWidth, ColumnWidths = { 10, 20, 8 }, EnableEscape = true,
            ColumnTypes = { TransPropType.Date, TransPropType.Description, TransPropType.AmountNeg },
        };
        settings.SetBaseAccount(t.Bank);
        CsvPresets.Save(t.Book, "My bank", settings);
        CsvPresets.Save(t.Book, "Rates", new CsvPriceImportSettings { ToCurrency = "USD", FromCommodity = "CURRENCY::EUR", ColumnTypes = { PricePropType.Date, PricePropType.Amount } });

        // learned mappings and online ids
        AccountImportMap.SetOnlineId(t.Bank, "123 456");
        AccountImportMap.SetAppendText(t.Bank, true);
        AccountImportMap.Add(t.Book, null, AccountImportMap.CsvAccountCategory, "Giro", t.Bank);
        AccountImportMap.Add(t.Book, t.Bank, AccountImportMap.DescriptionCategory, "City Parking", t.Fuel);

        // an imported transaction (learns Bayes tokens)
        var session = new ImportSession(t.Book);
        var draft = t.Draft(t.Bank, "-45.10", day, "SUPERMARKET Café", onlineId: "FIT-1");
        draft.OriginalEnteredAt = new DateTimeOffset(2026, 6, 1, 9, 0, 0, TimeSpan.FromHours(2));
        draft.OriginalEnteredBy = "ofx:123";
        var row = session.AddDrafts(new[] { draft })[0];
        session.SetDestination(row, t.Food);
        var original = session.Apply().CreatedTransactions.Single();

        // QIF mappings
        var qif = new QifImporter(t.Book);
        qif.Commit(qif.Convert(new[] { QifFile.Parse("!Account\nNChecking\nTBank\n^\n!Type:Bank\nD6/2/2026\nT-5.00\nPKiosk\nLSnacks\n^\n") }));

        string json = BookSerializer.Serialize(t.Book);
        var loaded = BookSerializer.Deserialize(json, t.Clock);

        var bank = loaded.FindAccountByFullName("Assets:Bank")!;
        var food = loaded.FindAccountByFullName("Expenses:Food")!;
        var fuel = loaded.FindAccountByFullName("Expenses:Fuel")!;

        var preset = CsvPresets.Find(loaded, CsvPresetKind.Transactions, "My bank")!;
        Assert.False(preset.IsBuiltIn);
        Assert.Equal("alice", preset.EnteredBy);
        var s = preset.Transactions!;
        Assert.True(s.MultiSplit);
        Assert.Equal(";", s.Separators);
        Assert.Equal(2, s.SkipStartLines);
        Assert.True(s.SkipAltLines);
        Assert.True(s.EnableEscape);
        Assert.Equal(ImportDateFormat.DayMonthYear, s.DateFormat);
        Assert.Equal(ImportNumberFormat.Comma, s.NumberFormat);
        Assert.Equal(CsvFileFormat.FixedWidth, s.FileFormat);
        Assert.Equal(new[] { 10, 20, 8 }, s.ColumnWidths);
        Assert.Equal(new[] { TransPropType.Date, TransPropType.Description, TransPropType.AmountNeg }, s.ColumnTypes);
        Assert.Same(bank, s.ResolveBaseAccount(loaded));
        var rates = CsvPresets.Find(loaded, CsvPresetKind.Prices, "Rates")!.Prices!;
        Assert.Equal(("USD", "CURRENCY::EUR"), (rates.ToCurrency, rates.FromCommodity));
        Assert.Equal(new[] { PricePropType.Date, PricePropType.Amount }, rates.ColumnTypes);

        Assert.Same(bank, AccountImportMap.FindByOnlineId(loaded, "123 456"));
        Assert.True(AccountImportMap.GetAppendText(bank));
        Assert.Same(bank, AccountImportMap.Find(loaded, null, AccountImportMap.CsvAccountCategory, "Giro"));
        Assert.Same(fuel, AccountImportMap.Find(loaded, bank, AccountImportMap.DescriptionCategory, "City Parking"));
        Assert.Same(food, AccountImportMap.FindBayes(bank, new[] { "SUPERMARKET", "Café" }));

        var txn = loaded.FindTransaction(original.Id)!;
        Assert.Equal("FIT-1", txn.FindSplit(bank)!.OnlineId);
        Assert.Equal(ReconcileState.Cleared, txn.FindSplit(bank)!.ReconcileState);
        Assert.Equal(draft.OriginalEnteredAt, txn.OriginalEnteredAt);
        Assert.Equal("ofx:123", txn.OriginalEnteredBy);
        Assert.Equal("alice", txn.EnteredBy);
        Assert.Equal("test", txn.Slots.GetString("import.source"));

        // the online id still blocks a re-import after loading
        var again = new ImportSession(loaded);
        var repeat = new ImportDraft { PostedDate = day, Description = "SUPERMARKET Café", Currency = loaded.DefaultCurrency };
        repeat.AddSplit(bank, TestBook.R("-45.10"), TestBook.R("-45.10")).OnlineId = "FIT-1";
        Assert.Empty(again.AddDrafts(new[] { repeat }));
        Assert.Equal(1, again.DuplicatesDropped);

        Assert.Equal("Assets:Checking", loaded.Slots.Get<Dictionary<string, string>>(QifImporter.AccountMapSlot)!["Checking"]);
        Assert.Equal("Expenses:Snacks", loaded.Slots.Get<Dictionary<string, string>>(QifImporter.CategoryMapSlot)!["Snacks"]);

        // a second save produces the same file
        loaded.CurrentUser = "alice";
        Assert.Equal(json, BookSerializer.Serialize(loaded));
    }

    [Fact]
    public void A_book_file_on_disk_keeps_presets_and_imported_data()
    {
        var t = new TestBook();
        string dir = Path.Combine(Path.GetTempPath(), "impexp-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "book.json");
        try
        {
            using (var session = BookSession.Open(path, SessionOpenMode.Create, new BookSessionOptions { Clock = t.Clock }))
            {
                var bank = session.Book.CreateAccount("Bank", AccountType.Bank);
                CsvPresets.Save(session.Book, "Disk preset", new CsvTransactionImportSettings { Separators = "\t" });
                AccountImportMap.AddBayes(bank, new[] { "TOKEN" }, session.Book.CreateAccount("Food", AccountType.Expense));
                session.Save();
            }
            using (var session = BookSession.Open(path, SessionOpenMode.Normal, new BookSessionOptions { Clock = t.Clock }))
            {
                Assert.Equal("\t", CsvPresets.Find(session.Book, CsvPresetKind.Transactions, "Disk preset")!.Transactions!.Separators);
                var bank = session.Book.FindAccountByFullName("Bank")!;
                Assert.Equal("Food", AccountImportMap.FindBayes(bank, new[] { "TOKEN" })!.Name);
            }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}

public class FileEntryPointTests
{
    [Fact]
    public void Files_on_disk_are_read_with_their_encoding()
    {
        var t = new TestBook();
        string dir = Path.Combine(Path.GetTempPath(), "impexp-files-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            // CSV in Latin-1 with fixed-width columns
            string csvPath = Path.Combine(dir, "bank.txt");
            File.WriteAllBytes(csvPath, System.Text.Encoding.Latin1.GetBytes("2026-06-01Café Zürich   -4.50\r\n"));
            var settings = new CsvTransactionImportSettings
            {
                FileFormat = CsvFileFormat.FixedWidth, ColumnWidths = { 10, 14, 6 }, Encoding = "ISO-8859-1",
                ColumnTypes = { TransPropType.Date, TransPropType.Description, TransPropType.Amount },
            };
            settings.SetBaseAccount(t.Bank);
            var csv = new CsvTransactionImporter(t.Book, settings);
            csv.LoadFile(csvPath);
            var draft = Assert.Single(csv.CreateDrafts());
            Assert.Equal("Café Zürich", draft.Description);
            Assert.Equal(TestBook.R("-4.50"), draft.FirstSplit!.Amount);

            // QIF in UTF-8 with a byte order mark: the file name is the default account
            string qifPath = Path.Combine(dir, "Girokonto.qif");
            File.WriteAllText(qifPath, "!Type:Bank\nD31.12.2025\nT-1,50\nPBäckerei\n^\n", new System.Text.UTF8Encoding(true));
            var qif = QifFile.Load(qifPath);
            Assert.Equal("Girokonto", qif.DefaultAccountName);
            Assert.Equal("Bäckerei", qif.Transactions.Single().Payee);
            var plan = new QifImporter(t.Book).Convert(new[] { qif });
            Assert.Equal("Assets:Girokonto", plan.Transactions[0].NearAccountPath);
            Assert.Equal(TestBook.R("-1.5"), plan.Transactions[0].Splits[0].Value);

            // OFX
            string ofxPath = Path.Combine(dir, "stmt.qfx");
            File.WriteAllText(ofxPath, "OFXHEADER:100\nENCODING:UTF-8\n\n<OFX><BANKMSGSRSV1><STMTTRNRS><STMTRS><CURDEF>USD<BANKACCTFROM><BANKID>9<ACCTID>77<ACCTTYPE>SAVINGS</BANKACCTFROM>" +
                                        "<BANKTRANLIST><STMTTRN><TRNTYPE>INT<DTPOSTED>20260601<TRNAMT>1.23<FITID>I1<NAME>Zinsen für Mai</STMTTRN></BANKTRANLIST></STMTRS></STMTTRNRS></BANKMSGSRSV1></OFX>");
            var doc = OfxParser.Load(ofxPath);
            Assert.Equal("Zinsen für Mai", doc.Statements.Single().Transactions.Single().Name);

            // price file
            string pricePath = Path.Combine(dir, "prices.csv");
            File.WriteAllText(pricePath, "2026-06-01;EUR;1,0834\n");
            var prices = new CsvPriceImporter(t.Book, new CsvPriceImportSettings
            {
                Separators = ";", NumberFormat = ImportNumberFormat.Comma, ToCurrency = "USD",
                ColumnTypes = { PricePropType.Date, PricePropType.FromSymbol, PricePropType.Amount },
            });
            prices.LoadFile(pricePath);
            Assert.Equal(1, prices.Import().Added);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Merging_duplicate_accounts_in_the_book_keeps_learned_destinations_working()
    {
        var t = new TestBook();
        var other = t.Book.CreateAccount("Other", AccountType.Expense);
        var dup = t.Book.CreateAccount("Food", AccountType.Expense, parent: other);
        AccountImportMap.AddBayes(t.Bank, new[] { "MARKET" }, dup);
        dup.MoveTo(t.Expenses);                       // now two "Food" siblings under Expenses
        Assert.Equal(1, t.Expenses.MergeDuplicateChildren());
        var survivor = t.Book.FindAccountByFullName("Expenses:Food")!;
        Assert.Same(survivor, AccountImportMap.FindBayes(t.Bank, new[] { "MARKET" }));
    }
}
