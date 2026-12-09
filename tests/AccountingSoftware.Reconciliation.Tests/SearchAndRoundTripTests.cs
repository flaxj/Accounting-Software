using AccountingSoftware.Core;
using static AccountingSoftware.Reconciliation.Tests.Fixture;

namespace AccountingSoftware.Reconciliation.Tests;

public class SearchTests
{
    private static (Fixture F, Split Pay, Split Bakery, Split Aldi, TransactionSearch Search) Setup()
    {
        var f = new Fixture();
        var pay = f.Deposit(D(2026, 5, 1), "1000", "Pay May");
        var bakery = f.Spend(D(2026, 6, 2), "40", "Bakery");
        var aldi = f.Spend(D(2026, 6, 3), "70", "Aldi");
        bakery.Transaction.Edit(t => { t.Num = "101"; t.Notes = "weekly bread"; });
        aldi.Transaction.Edit(t => { t.FindSplit(f.Food)!.Memo = "Bread and milk"; t.FindSplit(f.Food)!.Action = "Buy"; });
        return (f, pay, bakery, aldi, new TransactionSearch(f.Book));
    }

    [Fact]
    public void Text_criteria()
    {
        var (f, pay, bakery, aldi, search) = Setup();

        Assert.Equal(2, search.Find(FindCriterion.Text(FindField.Description, "bakery")).Count);
        Assert.Empty(search.Find(FindCriterion.Text(FindField.Description, "bakery", caseSensitive: true)));
        Assert.Equal(2, search.Find(FindCriterion.Text(FindField.Description, "Aldi", TextMatch.Equals)).Count);
        Assert.Equal(4, search.Find(FindCriterion.Text(FindField.Description, "Pay", TextMatch.DoesNotContain)).Count);
        Assert.Empty(search.Find(FindCriterion.Text(FindField.Description, "a", TextMatch.DoesNotContain)));
        Assert.Equal(2, search.Find(FindCriterion.Text(FindField.Description, "^Pay \\w+$", TextMatch.MatchesRegex)).Count);
        Assert.Equal(4, search.Find(FindCriterion.Text(FindField.Description, "^Pay", TextMatch.DoesNotMatchRegex)).Count);
        Assert.Equal(2, search.Find(FindCriterion.Text(FindField.Notes, "bread")).Count);
        Assert.Same(aldi.OtherSplit(), Assert.Single(search.Find(FindCriterion.Text(FindField.Memo, "bread"))));
        Assert.Equal(3, search.Find(FindCriterion.Text(FindField.DescriptionNotesOrMemo, "bread")).Count);
        Assert.Equal(2, search.Find(FindCriterion.Text(FindField.Number, "101", TextMatch.Equals)).Count);
        Assert.Single(search.Find(FindCriterion.Text(FindField.Action, "buy")));
        Assert.Throws<AccountingException>(() => FindCriterion.Text(FindField.Value, "1"));
        Assert.Throws<AccountingException>(() => FindCriterion.Text(FindField.Description, "(", TextMatch.MatchesRegex));
        Assert.NotNull(pay);
        Assert.NotNull(bakery);
        Assert.NotNull(f);
    }

    [Fact]
    public void Date_number_and_state_criteria()
    {
        var (f, pay, bakery, aldi, search) = Setup();
        bakery.SetReconcileState(ReconcileState.Reconciled, D(2026, 6, 10));
        aldi.SetReconcileState(ReconcileState.Cleared);

        Assert.Equal(4, search.Find(FindCriterion.Date(FindField.DatePosted, CompareOp.GreaterThan, D(2026, 5, 1))).Count);
        Assert.Equal(2, search.Find(FindCriterion.DateBetween(FindField.DatePosted, D(2026, 6, 2), D(2026, 6, 2))).Count);
        Assert.Equal(4, search.Find(FindCriterion.DateBetween(FindField.DatePosted, null, D(2026, 6, 2))).Count);
        Assert.Same(bakery, Assert.Single(search.Find(FindCriterion.Date(FindField.DateReconciled, CompareOp.Equal, D(2026, 6, 10)))));
        Assert.Throws<AccountingException>(() => FindCriterion.Date(FindField.Memo, CompareOp.Equal, D(2026, 1, 1)));
        Assert.Throws<AccountingException>(() => FindCriterion.DateBetween(FindField.Value, null, null));

        Assert.Same(aldi, Assert.Single(search.Find(FindCriterion.Number(FindField.Value, CompareOp.Equal, R("-70")))));
        Assert.Same(aldi, Assert.Single(search.Find(FindCriterion.Number(FindField.Value, CompareOp.Equal, R("70"), SignMatch.Credit))));
        Assert.Equal(2, search.Find(FindCriterion.Number(FindField.Value, CompareOp.LessOrEqual, R("70"), SignMatch.Debit)).Count);
        Assert.Same(pay, Assert.Single(search.Find(FindCriterion.Number(FindField.Shares, CompareOp.GreaterThan, R("500")))));
        Assert.Equal(6, search.Find(FindCriterion.Number(FindField.SharePrice, CompareOp.Equal, R("1"))).Count);
        Assert.Throws<AccountingException>(() => FindCriterion.Number(FindField.Memo, CompareOp.Equal, R("1")));

        Assert.Same(bakery, Assert.Single(search.Find(FindCriterion.Reconcile(ReconcileFlags.Reconciled))));
        Assert.Equal(2, search.Find(FindCriterion.Reconcile(ReconcileFlags.Reconciled | ReconcileFlags.Cleared)).Count);
        Assert.Empty(search.Find(FindCriterion.ClosingEntries()));
        Assert.Equal(6, search.Find(FindCriterion.ClosingEntries(false)).Count);
        Assert.Equal(6, search.Find(FindCriterion.Balanced()).Count);
        Assert.Empty(search.Find(FindCriterion.Balanced(false)));

        Assert.Equal(3, search.Find(FindCriterion.Account(new[] { f.Bank })).Count);
        Assert.Equal(3, search.Find(FindCriterion.Account(new[] { f.Bank }, matchesAny: false)).Count);
        Assert.Equal(2, search.Find(FindCriterion.Account(new[] { f.Expenses }, includeDescendants: true)).Count);
        Assert.Empty(search.Find(FindCriterion.Account(new[] { f.Expenses })));
        Assert.Equal(4, search.Find(FindCriterion.AllAccounts(new[] { f.Bank, f.Food })).Count);
        Assert.Empty(search.Find(FindCriterion.AllAccounts(new[] { f.Salary, f.Food })));
        Assert.False(string.IsNullOrEmpty(FindCriterion.AllAccounts(new[] { f.Bank }).Description));
        Assert.Equal(FindField.Reconcile, FindCriterion.Reconcile(ReconcileFlags.Cleared).Field);
    }

    [Fact]
    public void Combination_modes_scope_and_limits()
    {
        var (f, pay, bakery, aldi, search) = Setup();
        var isBakery = FindCriterion.Text(FindField.Description, "Bakery");
        var isAldi = FindCriterion.Text(FindField.Description, "Aldi");
        var inBank = FindCriterion.Account(new[] { f.Bank });

        Assert.Same(bakery, Assert.Single(search.Find(FindRequest.All(isBakery, inBank)).Splits));
        var any = search.Find(FindRequest.Any(isBakery, isAldi));
        Assert.Equal(4, any.Splits.Count);
        Assert.Equal(2, any.Transactions.Count);
        Assert.Equal(6, search.Find(FindRequest.All()).Splits.Count);

        var first = search.Find(FindRequest.All(inBank));
        var refined = search.Find(FindRequest.All(isAldi) with { Mode = SearchMode.RefineCurrent }, first.Query);
        Assert.Same(aldi, Assert.Single(refined.Splits));
        var added = search.Find(FindRequest.All(isBakery) with { Mode = SearchMode.AddToCurrent }, refined.Query);
        Assert.Equal(3, added.Splits.Count);
        var removed = search.Find(FindRequest.All(inBank) with { Mode = SearchMode.DeleteFromCurrent }, added.Query);
        Assert.Same(bakery.OtherSplit(), Assert.Single(removed.Splits));
        Assert.Throws<AccountingException>(() => search.Find(FindRequest.All(isAldi) with { Mode = SearchMode.RefineCurrent }));

        // opened from a register: every search stays inside it
        var scoped = search.Find(FindRequest.Any(isBakery, isAldi), scope: search.RegisterQuery(f.Bank));
        Assert.Equal(new[] { bakery, aldi }.ToHashSet(), scoped.Splits.ToHashSet());
        Assert.Equal(4, search.Find(FindRequest.All(), scope: search.RegisterQuery(f.Assets, includeSubAccounts: true)).Splits.Count + 1);

        Assert.Equal(2, search.Find(FindRequest.All() with { MaxResults = 2 }).Splits.Count);
        aldi.Transaction.Void("oops");
        Assert.Equal(4, search.Find(FindRequest.All() with { IncludeVoided = false }).Splits.Count);
        Assert.Equal(6, search.Find(FindRequest.All()).Splits.Count);

        Assert.Equal(("Number", "Action"), search.NumberLabels);
        f.Book.UseSplitActionForNum = true;
        Assert.Equal(("Transaction Number", "Number/Action"), search.NumberLabels);
        Assert.NotNull(pay);
    }
}

public class RoundTripTests
{
    [Fact]
    public void Everything_the_module_stores_survives_save_and_load()
    {
        var f = new Fixture();
        var deposit = f.Deposit(D(2025, 11, 1), "1000");
        var spend = f.Spend(D(2025, 11, 5), "40");
        f.Spend(D(2026, 6, 1), "25");
        f.Deposit(D(2026, 6, 2), "500");

        // reconcile: one finished statement and one postponed session
        var service = new ReconciliationService(f.Book);
        var session = service.Begin(f.Bank, D(2025, 11, 30), R("960"));
        service.SetAllMarked(session, true, upToStatementDateOnly: true);
        var finished = service.Finish(session);
        Assert.Equal(2, finished.ReconciledCount);
        var postponed = service.Begin(f.Bank, D(2026, 6, 30), R("1435"));
        service.Toggle(postponed, postponed.Rows[0].Split.Id);
        service.Postpone(postponed);
        StatementInfoStore.SetAutoInterest(f.Bank, true);
        StatementInfoStore.SetIncludeChildren(f.Assets, true);
        (service.Preferences with { CheckCleared = false, AlwaysReconcileToToday = true }).Save(f.Book);

        // periods
        AccountingPeriods.SetFiscalYearEnd(f.Book, new FiscalYearEnd(3, 31));
        var closer = new PeriodCloseAssistant(f.Book);
        var record = closer.Close(new PeriodCloseRequest { ClosingDate = D(2025, 12, 31), Title = "FY2025", Notes = "first year" });
        Assert.True(record.Locked);

        // loan
        var mortgage = f.Book.CreateAccount("Mortgage", AccountType.Liability, parent: f.Liabilities);
        var loans = new LoanAssistant(f.Book);
        var loan = loans.NewLoan();
        loan.Name = "House";
        loan.PrimaryAccountId = mortgage.Id;
        loan.Principal = R("100000");
        loan.InterestRate = R("6");
        loan.StartDate = D(2026, 7, 1);
        loan.RepayFromAccountId = f.Bank.Id;
        loan.RepayInterestAccountId = f.Interest.Id;
        loan.Options[0].Enabled = true;
        loan.Options[0].ThroughEscrow = false;
        loan.Options[0].Amount = R("150.25");
        loan.Options[0].ToAccountId = f.Food.Id;
        loan.Options[0].Schedule = PeriodRecurrence.Quarterly;
        loans.Save(loan);
        var before = loans.Preview(loan);

        // register and calculator state
        var registers = new RegisterService(f.Book);
        var options = new RegisterOptions { Sort = RegisterSort.Amount, Style = RegisterStyle.Journal, ReverseOrder = true, Status = ReconcileFlags.Cleared };
        registers.SaveOptions(f.Bank, options);
        registers.RecordNumber(f.Bank, "0107");
        var parser = ExpressionParser.ForBook(f.Book);
        Assert.Equal(R("1.5"), parser.Evaluate("rate = 3/2").Value);
        parser.SaveVariables(f.Book);

        var json = BookSerializer.Serialize(f.Book);
        var book = BookSerializer.Deserialize(json, f.Clock);
        book.CurrentUser = "alice";
        Assert.Equal(json, BookSerializer.Serialize(book));                 // stable: a second save is identical

        var bank = book.FindAccountByFullName("Assets:Bank")!;
        var info = StatementInfoStore.Read(bank);
        Assert.Equal(D(2025, 11, 30), info.LastDate);
        Assert.Equal(R("960"), info.LastBalance);
        Assert.Equal(D(2026, 6, 30), info.PostponeDate);
        Assert.Equal(R("1435"), info.PostponeBalance);
        Assert.True(info.AutoInterest);
        Assert.True(StatementInfoStore.Read(book.FindAccountByFullName("Assets")!).IncludeChildren);
        var prefs = ReconcilePreferences.Load(book);
        Assert.False(prefs.CheckCleared);
        Assert.True(prefs.AlwaysReconcileToToday);
        Assert.True(prefs.EnableAutoClear);

        var service2 = new ReconciliationService(book);
        var history = service2.GetHistory(bank);
        Assert.Equal(2, history.Count);
        var done = history.Single(h => h.Kind == ReconcileHistoryKind.Finished);
        Assert.Equal(D(2025, 11, 30), done.StatementDate);
        Assert.Equal(R("960"), done.EndingBalance);
        Assert.Equal(new[] { deposit.Id, spend.Id }.ToHashSet(), service2.GetHistorySplits(done).Select(s => s.Id).ToHashSet());
        Assert.Equal(R("960"), bank.ReconciledBalance);
        // the postponed marks are kept as cleared splits
        var resumed = service2.Begin(bank, D(2026, 6, 30), R("1435"));
        Assert.Single(resumed.Rows, r => r.Split.ReconcileState == ReconcileState.Cleared);
        Assert.DoesNotContain(resumed.Rows, r => r.Marked);                 // "pre-check cleared" was switched off above
        (prefs with { CheckCleared = true }).Save(book);
        Assert.Single(new ReconciliationService(book).Begin(bank, D(2026, 6, 30), R("1435")).Rows, r => r.Marked);

        Assert.Equal(new FiscalYearEnd(3, 31), AccountingPeriods.GetFiscalYearEnd(book));
        var closed = Assert.Single(new PeriodCloseAssistant(book).Records);
        Assert.Equal(D(2025, 12, 31), closed.ClosingDate);
        Assert.Equal("FY2025", closed.Title);
        Assert.Equal("first year", closed.Notes);
        Assert.Equal(record.ClosingTransactionIds, closed.ClosingTransactionIds);
        Assert.Equal(D(2025, 12, 31), PeriodLock.GetLockDate(book));
        // the lock is enforced again without any further set-up
        var ex = Assert.Throws<AccountingException>(() => book.Post(D(2025, 12, 1), "late", (book.FindAccountByFullName("Expenses:Food")!, R("1")), (bank, R("-1"))));
        Assert.Equal(ErrorCode.Vetoed, ex.Code);
        using (PeriodLock.Override(book, "correction"))
            book.Post(D(2025, 12, 1), "late", (book.FindAccountByFullName("Expenses:Food")!, R("1")), (bank, R("-1")));

        var loans2 = new LoanAssistant(book);
        var loaded = Assert.Single(loans2.Loans);
        Assert.Equal("House", loaded.Name);
        Assert.Equal(R("100000"), loaded.Principal);
        Assert.Equal(R("6"), loaded.InterestRate);
        Assert.Equal(D(2026, 7, 1), loaded.StartDate);
        Assert.Equal(book.FindAccountByFullName("Liabilities:Mortgage")!.Id, loaded.PrimaryAccountId);
        Assert.Equal(4, loaded.Options.Count);
        Assert.True(loaded.Options[0].Enabled);
        Assert.Equal(R("150.25"), loaded.Options[0].Amount);
        Assert.Equal(PeriodRecurrence.Quarterly, loaded.Options[0].Schedule);
        var after = loans2.Preview(loaded);
        Assert.Equal(before.Count, after.Count);
        Assert.Equal(before.Select(r => (r.Date, r.Payment, r.Principal, r.Interest, r.Total)), after.Select(r => (r.Date, r.Payment, r.Principal, r.Interest, r.Total)));

        var registers2 = new RegisterService(book);
        Assert.Equal(options, registers2.LoadOptions(bank));
        Assert.Equal("0108", registers2.NextNumber(bank));
        Assert.Equal(R("3"), ExpressionParser.ForBook(book).Evaluate("rate * 2").Value);
    }

    [Fact]
    public void A_book_saved_to_disk_reloads_with_module_data()
    {
        var f = new Fixture();
        f.Deposit(D(2026, 6, 1), "100");
        var service = new ReconciliationService(f.Book);
        var session = service.Begin(f.Bank, D(2026, 6, 10), R("100"));
        service.SetAllMarked(session, true);
        service.Finish(session);
        var path = Path.Combine(Path.GetTempPath(), "recon-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            BookSerializer.Save(f.Book, path);
            var book = BookSerializer.Load(path, f.Clock);
            var bank = book.FindAccountByFullName("Assets:Bank")!;
            Assert.Single(new ReconciliationService(book).GetHistory(bank));
            Assert.Equal(D(2026, 6, 10), StatementInfoStore.Read(bank).LastDate);
            // undo still works on the reloaded book
            Assert.NotNull(new ReconciliationService(book).UndoLast(bank));
            Assert.Equal(R("0"), bank.ReconciledBalance);
            Assert.Null(StatementInfoStore.Read(bank).LastDate);
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + "*")) File.Delete(file);
        }
    }
}
