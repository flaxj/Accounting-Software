using AccountingSoftware.Business;
using AccountingSoftware.Core;
using AccountingSoftware.ImportExport;
using AccountingSoftware.Investments;
using AccountingSoftware.Reconciliation;
using AccountingSoftware.Scheduling;

namespace AccountingSoftware.Reports.Tests;

/// <summary>
/// Cross-module integration: one realistic book built with Business, Investments, Scheduling, ImportExport and
/// Reconciliation on top of the kernel, saved to disk through a <see cref="BookSession"/> and loaded again.
/// </summary>
public class EndToEndBookTests
{
    private static DateOnly D(int month, int day) => new(2026, month, day);
    private static Rational R(decimal v) => v;

    private static void RegisterAll()
    {
        BusinessModule.Register();
        InvestmentsModule.Register();
        SchedulingModule.Register();
        ReconciliationModule.Register();
        ImportExportModule.Register();
    }

    [Fact]
    public void A_book_built_with_every_module_survives_save_and_reload()
    {
        RegisterAll();
        var clock = new ManualClock(2026, 6, 15);
        string dir = Path.Combine(Path.GetTempPath(), "acct-e2e-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "household.book");
        try
        {
            Dictionary<string, Rational> balances;
            Guid invoiceId, billId, lotId, rentId, budgetId, bankId, foodId;

            using (var session = BookSession.Open(path, SessionOpenMode.Create, new BookSessionOptions { Clock = clock }))
            {
                var book = session.Book;
                book.CurrentUser = "alice";

                // ---- chart of accounts (kernel) -------------------------------------------------
                var assets = book.CreateAccount("Assets", AccountType.Asset);
                var bank = book.CreateAccount("Bank", AccountType.Bank, parent: assets, code: "1010");
                var receivable = book.CreateAccount("Receivable", AccountType.Receivable, parent: assets);
                var broker = book.CreateAccount("Broker", AccountType.Asset, parent: assets);
                var acme = book.Commodities.Add("NASDAQ", "ACME", "Acme Corp", 10000);
                var stock = book.CreateAccount("ACME", AccountType.Stock, acme, broker);
                var liabilities = book.CreateAccount("Liabilities", AccountType.Liability);
                var payable = book.CreateAccount("Payable", AccountType.Payable, parent: liabilities);
                var vatAccount = book.CreateAccount("VAT", AccountType.Liability, parent: liabilities);
                var income = book.CreateAccount("Income", AccountType.Income);
                var sales = book.CreateAccount("Sales", AccountType.Income, parent: income);
                var gains = book.CreateAccount("Capital Gains", AccountType.Income, parent: income);
                var expenses = book.CreateAccount("Expenses", AccountType.Expense);
                var rentAccount = book.CreateAccount("Rent", AccountType.Expense, parent: expenses);
                var food = book.CreateAccount("Food", AccountType.Expense, parent: expenses);
                var supplies = book.CreateAccount("Supplies", AccountType.Expense, parent: expenses);
                var equity = book.CreateAccount("Equity", AccountType.Equity);
                var opening = book.CreateAccount("Opening Balances", AccountType.Equity, parent: equity);

                book.Post(D(1, 1), "Opening balance", (bank, 10000), (opening, -10000));

                // ---- Business: taxed customer invoice paid in full, vendor bill paid in part ---
                var biz = book.Business();
                var customer = biz.Save(new Customer { Name = "Acme Ltd" });
                var vendor = biz.Save(new Vendor { Name = "Paper Co" });
                var vat = biz.Save(new TaxTable { Name = "VAT 20", Entries = {
                    new TaxTableEntry { AccountId = vatAccount.Id, Type = AmountType.Percent, Amount = 20 } } });

                var invoice = biz.NewInvoice(customer.Ref);
                var line = biz.NewEntry(invoice);
                line.Description = "Consulting"; line.Quantity = 3; line.Price = 100; line.AccountId = sales.Id;
                line.Taxable = true; line.TaxTableId = vat.Id; line.TaxIncluded = false;
                biz.Save(invoice);
                Assert.Equal(R(360), biz.GetTotals(invoice).Total);
                biz.Post(invoice, new PostRequest { PostAccount = receivable, PostDate = D(6, 1) });
                biz.PayInvoice(invoice, bank, 360, D(6, 10));
                Assert.True(biz.IsPaid(invoice));

                var bill = biz.NewInvoice(vendor.Ref);
                var billLine = biz.NewEntry(bill);
                billLine.Description = "Paper"; billLine.Quantity = 4; billLine.Price = 50; billLine.AccountId = supplies.Id;
                billLine.Taxable = false;
                biz.Save(bill);
                biz.Post(bill, new PostRequest { PostAccount = payable, PostDate = D(6, 2) });
                biz.PayInvoice(bill, bank, 150, D(6, 11));
                Assert.Equal(R(50), biz.GetAmountDue(bill));

                // ---- Investments: buy, 2:1 split, partial sale with FIFO gains ------------------
                var lots = new LotService(book);
                var trades = new StockTransactions(book, lots);
                trades.Buy(stock, bank, D(1, 5), shares: 100, pricePerShare: 10);
                trades.StockSplit(stock, D(2, 1), newShares: 2, oldShares: 1);
                var sell = trades.Sell(stock, bank, D(3, 5), 80, 8, gainsAccount: gains);
                Assert.Equal(R(240), sell.RealizedGain);                 // 640 proceeds - 80 * 5 restated cost
                var lot = Assert.Single(lots.DescribeLots(stock, includeClosed: true)).Lot;
                Assert.Equal(R(120), lots.GetBalance(lot));
                Assert.Equal(R(120), lot.GetAdjustedBalance(book));      // kernel view agrees with the module

                // ---- Scheduling: monthly rent entered by "since last run", and a budget ---------
                var sx = new ScheduledTransactionService(book);
                var rent = sx.Create("Rent", D(4, 1), Recurrence.Create(1, PeriodType.Month, D(4, 1)),
                    new TemplateTransaction { Description = "Rent" }.Debit(rentAccount, "1000").Credit(bank, "1000"));
                rent.AutoCreate = true;
                sx.Update(rent);
                var run = sx.RunSinceLastRun();
                Assert.Equal(3, run.AutoCreatedCount);                   // April, May, June

                var budgets = new BudgetService(book);
                var budget = budgets.Create("Household 2026", Recurrence.Create(1, PeriodType.Month, D(1, 1)), numPeriods: 12);
                budgets.SetValue(budget, food, period: 5, 400);

                // ---- ImportExport: a bank statement line through the matcher ---------------------
                var draft = new ImportDraft { PostedDate = D(6, 12), Description = "SUPERMARKET 123", Currency = book.DefaultCurrency, Source = "ofx" };
                draft.AddSplit(bank, amount: -45.10m, value: -45.10m).OnlineId = "FITID-1";
                var import = new ImportSession(book, ImportSettings.Default);
                var row = Assert.Single(import.AddDrafts(new[] { draft }));
                import.SetDestination(row, food);
                import.SetAction(row, ImportAction.Add);
                var imported = import.Apply();
                Assert.Equal(1, imported.Added);
                Assert.Equal(0, imported.Failed);
                Assert.Equal(R(45.10m), budgets.GetActual(budget, food, 5));

                // ---- Reconciliation: reconcile the bank account against the statement ----------
                var expectedBank = R(10000 + 360 - 150 - 1000 + 640 - 3000 - 45.10m);
                Assert.Equal(expectedBank, bank.Balance);
                var rec = new ReconciliationService(book);
                var rs = rec.Begin(bank, D(6, 15), bank.Balance);
                rec.SetAllMarked(rs, true);
                Assert.True(rec.GetTotals(rs).IsBalanced);
                rec.Finish(rs);
                Assert.Equal(expectedBank, bank.ReconciledBalance);

                // ---- the ledger as a whole -------------------------------------------------------
                Assert.Equal(R(0), receivable.Balance);
                Assert.Equal(R(-50), payable.Balance);
                Assert.Equal(R(-60), vatAccount.Balance);
                Assert.Equal(R(-300), sales.Balance);
                Assert.Equal(R(200), supplies.Balance);
                Assert.Equal(R(3000), rentAccount.Balance);
                Assert.Equal(R(45.10m), food.Balance);
                Assert.Equal(R(120), stock.Balance);
                Assert.Equal(R(-240), gains.Balance);
                Assert.Null(book.FindAccountByFullName("Imbalance-USD"));
                AssertLedgerBalanced(book);

                balances = Snapshot(book);
                (invoiceId, billId, lotId, rentId, budgetId, bankId, foodId) = (invoice.Id, bill.Id, lot.Id, rent.Id, budget.Id, bank.Id, food.Id);
                session.Save();
            }

            using (var session = BookSession.Open(path, SessionOpenMode.Normal, new BookSessionOptions { Clock = clock }))
            {
                var book = session.Book;
                Assert.Equal(balances, Snapshot(book));
                AssertLedgerBalanced(book);

                var bank = book.FindAccount(bankId)!;
                var food = book.FindAccount(foodId)!;
                Assert.Equal(bank.Balance, bank.ReconciledBalance);
                Assert.Equal(D(6, 15), bank.Slots.Get<DateOnly>(WellKnownSlots.ReconcileLastDate));
                Assert.Same(bank.Splits.Single(s => s.OnlineId == "FITID-1"), bank.FindSplitByOnlineId("FITID-1"));

                var biz = book.Business();
                Assert.True(biz.IsPaid(biz.Invoices.Get(invoiceId)));
                Assert.Equal(R(50), biz.GetAmountDue(biz.Invoices.Get(billId)));

                var lots = new LotService(book);
                var lot = book.Lots.Get(lotId);
                Assert.Equal(R(120), lots.GetBalance(lot));
                Assert.Equal(R(120), lot.GetAdjustedBalance(book));
                Assert.Equal(R(600), lots.GetRemainingBasis(lot));

                var rent = book.Collection<ScheduledTransaction>().Get(rentId);
                Assert.Equal(D(6, 1), rent.LastOccurrence);
                Assert.Equal(0, new ScheduledTransactionService(book).RunSinceLastRun().AutoCreatedCount);   // nothing is entered twice

                var budgets = new BudgetService(book);
                var budget = book.Collection<Budget>().Get(budgetId);
                Assert.Equal(R(400), budgets.GetRolledUpValue(budget, food, 5));
                Assert.Equal(R(45.10m), budgets.GetActual(budget, food, 5));

                // importing the same statement line again is recognised as a duplicate
                var again = new ImportDraft { PostedDate = D(6, 12), Description = "SUPERMARKET 123", Currency = book.DefaultCurrency, Source = "ofx" };
                again.AddSplit(bank, amount: -45.10m, value: -45.10m).OnlineId = "FITID-1";
                var import = new ImportSession(book, ImportSettings.Default);
                import.AddDrafts(new[] { again });
                Assert.Equal(0, import.Apply().Added);
                Assert.Equal(balances, Snapshot(book));
            }
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static Dictionary<string, Rational> Snapshot(Book book) =>
        book.Accounts.ToDictionary(a => a.FullName, a => a.Balance);

    /// <summary>Every transaction balances in its currency.</summary>
    private static void AssertLedgerBalanced(Book book)
    {
        foreach (var t in book.Transactions)
            Assert.True(t.Splits.Aggregate(Rational.Zero, (sum, s) => sum + s.Value).IsZero, $"unbalanced: {t.PostedDate} {t.Description}");
    }
}
