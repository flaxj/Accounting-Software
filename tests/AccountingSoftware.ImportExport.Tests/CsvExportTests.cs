using AccountingSoftware.Core;

namespace AccountingSoftware.ImportExport.Tests;

public class CsvExportTests
{
    private static readonly DateOnly D1 = new(2026, 6, 1);

    private static List<List<string>> Rows(string csv) => CsvTokenizer.SplitDelimited(csv, ",");

    [Fact]
    public void Account_tree_export_writes_the_documented_columns_depth_first()
    {
        var t = new TestBook();
        t.Bank.Code = "1010"; t.Bank.Description = "Main, \"daily\" account"; t.Bank.Notes = "line1\nline2"; t.Bank.Color = "#00ff00";
        t.Savings.Hidden = true; t.Expenses.Placeholder = true; t.Food.TaxRelated = true;

        string csv = CsvExporter.ExportAccountTree(t.Book);
        Assert.EndsWith("\r\n", csv);
        var rows = Rows(csv);
        Assert.Equal(CsvExporter.AccountTreeColumns, rows[0]);
        Assert.Equal(new[] { "Type", "Full Account Name", "Account Name", "Account Code", "Description", "Account Color", "Notes", "Symbol", "Namespace", "Hidden", "Tax Info", "Placeholder" }, rows[0]);
        Assert.Equal(11, rows.Count);

        var bank = rows.Single(r => r[1] == "Assets:Bank");
        Assert.Equal(new[] { "BANK", "Assets:Bank", "Bank", "1010", "Main, \"daily\" account", "#00ff00", "line1\nline2", "USD", "CURRENCY", "F", "F", "F" }, bank);
        Assert.Equal("T", rows.Single(r => r[1] == "Assets:Savings")[9]);
        Assert.Equal("T", rows.Single(r => r[1] == "Expenses")[11]);
        Assert.Equal("T", rows.Single(r => r[1] == "Expenses:Food")[10]);
        Assert.Equal("CREDIT", rows.Single(r => r[1] == "Liabilities:Visa")[0]);
        // parents come before their children
        Assert.True(rows.FindIndex(r => r[1] == "Assets") < rows.FindIndex(r => r[1] == "Assets:Bank"));
        Assert.Contains("\"Main, \"\"daily\"\" account\"", csv);
    }

    [Fact]
    public void Account_tree_round_trips_into_an_empty_book_and_updates_existing_accounts()
    {
        var t = new TestBook();
        t.Bank.Code = "1010"; t.Bank.Notes = "note"; t.Savings.Hidden = true; t.Expenses.Placeholder = true;
        string csv = CsvExporter.ExportAccountTree(t.Book);

        var target = new Book(new ManualClock(2026, 6, 15), "USD");
        var summary = CsvAccountImporter.Import(target, csv);
        Assert.Equal(10, summary.Added);
        Assert.Equal(0, summary.Failed);
        var bank = target.FindAccountByFullName("Assets:Bank")!;
        Assert.Equal(AccountType.Bank, bank.Type);
        Assert.Equal("1010", bank.Code);
        Assert.Equal("note", bank.Notes);
        Assert.True(target.FindAccountByFullName("Assets:Savings")!.Hidden);
        Assert.True(target.FindAccountByFullName("Expenses")!.Placeholder);
        Assert.Equal(csv, CsvExporter.ExportAccountTree(target));

        // second run: nothing new, only non-empty text fields are updated
        t.Bank.Code = "1011";
        summary = CsvAccountImporter.Import(target, CsvExporter.ExportAccountTree(t.Book));
        Assert.Equal(0, summary.Added);
        Assert.Equal(10, summary.Updated);
        Assert.Equal("1011", bank.Code);
    }

    [Fact]
    public void Account_import_rejects_bad_rows_and_puts_orphans_at_the_top_level()
    {
        var book = new Book(new ManualClock(2026, 6, 15), "USD");
        var summary = CsvAccountImporter.Import(book,
            "Type,Full Account Name,Account Name,Account Code,Description,Account Color,Notes,Symbol,Namespace,Hidden,Tax Info,Placeholder\r\n" +
            "BANK,Missing:Child,Child,,,,,USD,CURRENCY,F,F,F\r\n" +
            "WEIRD,X,X,,,,,USD,CURRENCY,F,F,F\r\n" +
            "BANK,Y,Y,,,,,XXX,NOPE,F,F,F\r\n" +
            "BANK,A:B,C,,,,,USD,CURRENCY,F,F,F\r\n");
        Assert.Equal(1, summary.Added);
        Assert.Equal(3, summary.Failed);
        Assert.NotNull(book.FindAccountByFullName("Child"));
        Assert.Contains(summary.Messages, m => m.Contains("top level"));
    }

    private static Transaction Shopping(TestBook t)
    {
        var txn = t.Book.NewTransaction(null, D1, "Shopping, weekly");
        txn.Num = "42";
        txn.Notes = "note";
        txn.AddSplit(t.Bank, TestBook.R("-1234.50"), TestBook.R("-1234.50"), "paid", "Withdraw");
        txn.AddSplit(t.Food, TestBook.R("1000.00"), "food");
        txn.AddSplit(t.Fuel, TestBook.R("234.50"), "fuel");
        txn.Commit();
        txn.FindSplit(t.Bank)!.SetReconcileState(ReconcileState.Reconciled, new DateOnly(2026, 6, 30));
        return txn;
    }

    [Fact]
    public void Multi_line_transaction_export_writes_one_row_per_split()
    {
        var t = new TestBook();
        var txn = Shopping(t);
        string csv = CsvExporter.ExportTransactions(t.Book, new[] { t.Bank });
        var rows = Rows(csv);
        Assert.Equal(CsvExporter.TransactionColumns(), rows[0]);
        Assert.Equal(new[] { "Date", "Transaction ID", "Number", "Description", "Notes", "Commodity/Currency", "Void Reason", "Action", "Memo", "Full Account Name",
            "Account Name", "Amount With Sym", "Amount Num.", "Value With Sym", "Value Num.", "Reconcile", "Reconcile Date", "Rate/Price" }, rows[0]);
        Assert.Equal(4, rows.Count);
        Assert.Equal(new[] { "2026-06-01", txn.Id.ToString(), "42", "Shopping, weekly", "note", "CURRENCY::USD", "", "Withdraw", "paid", "Assets:Bank", "Bank",
            "-$1,234.50", "-1234.50", "-$1,234.50", "-1234.50", "y", "2026-06-30", "1.00" }, rows[1]);
        Assert.Equal("Expenses:Food", rows[2][9]);
        Assert.Equal("1000.00", rows[2][12]);
        Assert.Equal("n", rows[2][15]);
        Assert.Equal("", rows[2][16]);
        Assert.Equal("Expenses:Fuel", rows[3][9]);
    }

    [Fact]
    public void A_transaction_touching_several_selected_accounts_is_exported_once_and_dates_filter()
    {
        var t = new TestBook();
        t.Book.Post(D1, "Transfer", (t.Savings, 100), (t.Bank, -100));
        t.Book.Post(D1.AddDays(10), "Later", (t.Food, 5), (t.Bank, -5));
        t.Book.Post(D1.AddDays(-10), "Earlier", (t.Food, 6), (t.Bank, -6));

        var rows = Rows(CsvExporter.ExportTransactions(t.Book, new[] { t.Bank, t.Savings }, D1, D1.AddDays(5)));
        Assert.Equal(3, rows.Count);                 // header + two splits of the transfer
        Assert.Equal("Assets:Bank", rows[1][9]);     // the selected account's split comes first
        rows = Rows(CsvExporter.ExportTransactions(t.Book, new[] { t.Bank, t.Savings }));
        Assert.Equal(7, rows.Count);
        Assert.Equal(new[] { "Earlier", "Transfer", "Later" }, rows.Skip(1).Select(r => r[3]).Distinct());
    }

    [Fact]
    public void Simple_layout_writes_one_row_per_transaction_with_the_category()
    {
        var t = new TestBook();
        Shopping(t);
        t.Book.Post(D1.AddDays(1), "Lunch", (t.Food, TestBook.R("12.30")), (t.Bank, TestBook.R("-12.30")));
        var rows = Rows(CsvExporter.ExportTransactions(t.Book, new[] { t.Bank }, simpleLayout: true, options: new CsvExportOptions { DateFormat = "dd/MM/yyyy" }));
        Assert.Equal(CsvExporter.SimpleTransactionColumns, rows[0]);
        Assert.Equal(new[] { "01/06/2026", "Assets:Bank", "42", "Shopping, weekly", CsvExporter.SplitTransactionCategory, "y", "-$1,234.50", "-1234.50", "-$1,234.50", "-1234.50", "1.00" }, rows[1]);
        Assert.Equal("Expenses:Food", rows[2][4]);
        Assert.Equal("-12.30", rows[2][7]);
    }

    [Fact]
    public void Options_change_separator_and_quoting_and_header_follows_the_number_source()
    {
        var t = new TestBook();
        t.Book.Post(D1, "Lunch", (t.Food, 12), (t.Bank, -12));
        t.Book.UseSplitActionForNum = true;
        string csv = CsvExporter.ExportTransactions(t.Book, new[] { t.Bank }, options: new CsvExportOptions { Separator = ";", QuoteAll = true });
        var first = csv.Split("\r\n")[0];
        Assert.StartsWith("\"Date\";\"Transaction ID\";\"Transaction Number\";", first);
        Assert.Contains("\"Number/Action\"", first);
    }

    [Fact]
    public void Voided_transactions_export_their_former_amounts_and_the_price_of_a_stock_split()
    {
        var t = new TestBook();
        var acme = t.Book.Commodities.Add("NASDAQ", "ACME", "Acme Corp", 10000);
        var stock = t.Book.CreateAccount("ACME", AccountType.Stock, acme, t.Assets);
        var buy = t.Book.NewTransaction(null, D1, "Buy");
        buy.AddSplit(stock, TestBook.R("3"), TestBook.R("100"), "", "Buy");
        buy.AddSplit(t.Bank, TestBook.R("-100"));
        buy.Commit();
        var voided = t.Book.Post(D1, "Mistake", (t.Food, 9), (t.Bank, -9));
        voided.Void("wrong");

        var rows = Rows(CsvExporter.ExportTransactions(t.Book, new[] { stock, t.Food }));
        var stockRow = rows.Single(r => r[9] == "Assets:ACME");
        Assert.Equal("ACME 3.0000", stockRow[11]);
        Assert.Equal("3.0000", stockRow[12]);
        Assert.Equal("100.00", stockRow[14]);
        Assert.Equal("33.3333", stockRow[17]);
        var voidRow = rows.Single(r => r[9] == "Expenses:Food");
        Assert.Equal("wrong", voidRow[6]);
        Assert.Equal("9.00", voidRow[12]);
        Assert.Equal("v", voidRow[15]);

        var simple = Rows(CsvExporter.ExportTransactions(t.Book, new[] { t.Food }, simpleLayout: true));
        Assert.Equal("0", simple[1][10]);
    }

    [Fact]
    public void Trading_splits_are_left_out_unless_a_trading_account_is_exported()
    {
        var t = new TestBook();
        t.Book.UseTradingAccounts = true;
        var eur = t.Book.Commodities.Currency("EUR");
        var euro = t.Book.CreateAccount("Euro", AccountType.Bank, eur, t.Assets);
        var txn = t.Book.NewTransaction(null, D1, "Exchange");
        txn.AddSplit(euro, TestBook.R("100"), TestBook.R("110"));
        txn.AddSplit(t.Bank, TestBook.R("-110"));
        txn.Commit();
        Assert.True(txn.Splits.Count > 2);

        var rows = Rows(CsvExporter.ExportTransactions(t.Book, new[] { t.Bank }));
        Assert.Equal(3, rows.Count);
        Assert.DoesNotContain(rows, r => r[9].StartsWith("Trading"));

        var trading = txn.Splits.First(s => s.Account!.Type == AccountType.Trading).Account!;
        rows = Rows(CsvExporter.ExportTransactions(t.Book, new[] { trading }));
        Assert.Equal(txn.Splits.Count + 1, rows.Count);
    }

    [Fact]
    public void The_multi_line_export_imports_back_through_the_built_in_preset()
    {
        var t = new TestBook();
        Shopping(t);
        t.Book.Post(D1.AddDays(1), "Lunch \"special\"", (t.Food, TestBook.R("12.30")), (t.Bank, TestBook.R("-12.30")));
        var voided = t.Book.Post(D1.AddDays(2), "Mistake", (t.Food, 9), (t.Bank, -9));
        voided.Void("wrong");
        string csv = CsvExporter.ExportTransactions(t.Book, new[] { t.Bank });

        var target = new TestBook();
        var importer = new CsvTransactionImporter(target.Book);
        importer.ApplyPreset(CsvPresets.Find(target.Book, CsvPresetKind.Transactions, CsvPresets.ExportFormatName)!);
        importer.Load(csv);
        Assert.Empty(importer.Verify());
        var drafts = importer.CreateDrafts();
        Assert.Equal(3, drafts.Count);

        var session = new ImportSession(target.Book, ImportSettings.Default with { MarkAddedAsCleared = false });
        session.AddDrafts(drafts);
        var result = session.Apply();
        Assert.Equal(3, result.Added);
        Assert.Empty(result.Warnings);

        Assert.Equal(t.Bank.Balance, target.Bank.Balance);
        Assert.Equal(t.Food.Balance, target.Food.Balance);
        Assert.Equal(t.Fuel.Balance, target.Fuel.Balance);
        var shopping = result.CreatedTransactions[0];
        Assert.Equal("Shopping, weekly", shopping.Description);
        Assert.Equal("42", shopping.Num);
        Assert.Equal("note", shopping.Notes);
        Assert.Equal(3, shopping.Splits.Count);
        var bankSplit = shopping.FindSplit(target.Bank)!;
        Assert.Equal("Withdraw", bankSplit.Action);
        Assert.Equal("paid", bankSplit.Memo);
        Assert.Equal(ReconcileState.Reconciled, bankSplit.ReconcileState);
        Assert.Equal(new DateOnly(2026, 6, 30), bankSplit.ReconciledDate);
        Assert.Equal("Lunch \"special\"", result.CreatedTransactions[1].Description);
        Assert.True(result.CreatedTransactions[2].IsVoided);
        Assert.Equal("wrong", result.CreatedTransactions[2].VoidReason);

        // exporting the imported book gives the same file apart from the transaction ids
        static string Strip(string s) => string.Join("\n", CsvTokenizer.SplitDelimited(s, ",").Select(r => string.Join("|", r.Where((_, i) => i != 1))));
        Assert.Equal(Strip(csv), Strip(CsvExporter.ExportTransactions(target.Book, new[] { target.Bank })));
    }
}
