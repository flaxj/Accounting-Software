using AccountingSoftware.Core;
using static AccountingSoftware.Reconciliation.Tests.Fixture;

namespace AccountingSoftware.Reconciliation.Tests;

public class PeriodTests
{
    [Theory]
    [InlineData(AccountingPeriodKind.Today, "2026-06-15", "2026-06-15")]
    [InlineData(AccountingPeriodKind.Month, "2026-06-01", "2026-06-30")]
    [InlineData(AccountingPeriodKind.MonthPrev, "2026-05-01", "2026-05-31")]
    [InlineData(AccountingPeriodKind.Quarter, "2026-04-01", "2026-06-30")]
    [InlineData(AccountingPeriodKind.QuarterPrev, "2026-01-01", "2026-03-31")]
    [InlineData(AccountingPeriodKind.CalendarYear, "2026-01-01", "2026-12-31")]
    [InlineData(AccountingPeriodKind.CalendarYearPrev, "2025-01-01", "2025-12-31")]
    [InlineData(AccountingPeriodKind.FiscalYear, "2026-04-01", "2027-03-31")]
    [InlineData(AccountingPeriodKind.FiscalYearPrev, "2025-04-01", "2026-03-31")]
    public void Periods_resolve_relative_to_the_reference_date(AccountingPeriodKind kind, string start, string end)
    {
        var range = AccountingPeriods.Resolve(kind, new FiscalYearEnd(3, 31), D(2026, 6, 15));
        Assert.Equal(new DateRange(DateOnly.Parse(start), DateOnly.Parse(end)), range);
    }

    [Fact]
    public void Edge_cases_of_period_resolution()
    {
        Assert.Null(AccountingPeriods.Resolve(AccountingPeriodKind.FiscalYear, null, D(2026, 6, 15)));
        Assert.Null(AccountingPeriods.Resolve(AccountingPeriodKind.FiscalYearPrev, null, D(2026, 6, 15)));
        // January: previous month and quarter cross the year boundary
        Assert.Equal(new DateRange(D(2025, 12, 1), D(2025, 12, 31)), AccountingPeriods.Resolve(AccountingPeriodKind.MonthPrev, null, D(2026, 1, 10)));
        Assert.Equal(new DateRange(D(2025, 10, 1), D(2025, 12, 31)), AccountingPeriods.Resolve(AccountingPeriodKind.QuarterPrev, null, D(2026, 2, 10)));
        // on the fiscal year end itself the year is the one that ends that day
        Assert.Equal(new DateRange(D(2025, 4, 1), D(2026, 3, 31)), AccountingPeriods.Resolve(AccountingPeriodKind.FiscalYear, new FiscalYearEnd(3, 31), D(2026, 3, 31)));
        // 29 February fiscal year end
        Assert.Equal(new DateRange(D(2025, 3, 1), D(2026, 2, 28)), AccountingPeriods.Resolve(AccountingPeriodKind.FiscalYear, new FiscalYearEnd(2, 29), D(2026, 1, 1)));
        Assert.Equal(new DateRange(D(2027, 3, 1), D(2028, 2, 29)), AccountingPeriods.Resolve(AccountingPeriodKind.FiscalYear, new FiscalYearEnd(2, 29), D(2027, 6, 1)));
        Assert.True(new DateRange(D(2026, 1, 1), D(2026, 1, 31)).Contains(D(2026, 1, 31)));
    }

    [Fact]
    public void Fiscal_year_end_and_window_are_stored_in_the_book()
    {
        var f = new Fixture();
        Assert.Null(AccountingPeriods.GetFiscalYearEnd(f.Book));
        Assert.Null(AccountingPeriods.Resolve(f.Book, AccountingPeriodKind.FiscalYear));
        AccountingPeriods.SetFiscalYearEnd(f.Book, new FiscalYearEnd(9, 30));
        Assert.Equal(new DateRange(D(2025, 10, 1), D(2026, 9, 30)), AccountingPeriods.Resolve(f.Book, AccountingPeriodKind.FiscalYear));
        Assert.Throws<AccountingException>(() => AccountingPeriods.SetFiscalYearEnd(f.Book, new FiscalYearEnd(2, 30)));
        Assert.Throws<AccountingException>(() => AccountingPeriods.SetFiscalYearEnd(f.Book, new FiscalYearEnd(13, 1)));

        Assert.Equal((null, null), AccountingPeriods.ResolveWindow(f.Book));
        AccountingPeriods.SetWindow(f.Book, new AccountingPeriodWindow(new PeriodBound(Relative: AccountingPeriodKind.FiscalYear), null));
        Assert.Equal((D(2025, 10, 1), null), AccountingPeriods.ResolveWindow(f.Book));
        AccountingPeriods.SetWindow(f.Book, new AccountingPeriodWindow(new PeriodBound(D(2026, 1, 1)), new PeriodBound(Relative: AccountingPeriodKind.MonthPrev)));
        Assert.Equal((D(2026, 1, 1), D(2026, 5, 31)), AccountingPeriods.ResolveWindow(f.Book));

        var loaded = BookSerializer.Deserialize(BookSerializer.Serialize(f.Book), f.Clock);
        Assert.Equal(new FiscalYearEnd(9, 30), AccountingPeriods.GetFiscalYearEnd(loaded));
        Assert.Equal((D(2026, 1, 1), D(2026, 5, 31)), AccountingPeriods.ResolveWindow(loaded));
        AccountingPeriods.SetFiscalYearEnd(loaded, null);
        AccountingPeriods.SetWindow(loaded, null);
        Assert.Null(AccountingPeriods.GetFiscalYearEnd(loaded));
    }

    [Fact]
    public void Recurrence_steps_and_periods_per_year()
    {
        Assert.Equal(D(2026, 2, 28), PeriodRecurrence.Monthly.Occurrence(D(2026, 1, 31), 1));
        Assert.Equal(D(2026, 3, 31), PeriodRecurrence.Monthly.Occurrence(D(2026, 1, 31), 2));
        Assert.Equal(D(2026, 4, 30), PeriodRecurrence.Quarterly.Occurrence(D(2026, 1, 31), 1));
        Assert.Equal(D(2027, 1, 31), PeriodRecurrence.Yearly.Occurrence(D(2026, 1, 31), 1));
        Assert.Equal(D(2026, 1, 15), new PeriodRecurrence(PeriodUnit.Week, 2).Occurrence(D(2026, 1, 1), 1));
        Assert.Equal(D(2025, 12, 31), new PeriodRecurrence(PeriodUnit.Day, 1).Occurrence(D(2026, 1, 1), -1));
        Assert.Equal(12, PeriodRecurrence.Monthly.PeriodsPerYear);
        Assert.Equal(4, PeriodRecurrence.Quarterly.PeriodsPerYear);
        Assert.Equal(26, new PeriodRecurrence(PeriodUnit.Week, 2).PeriodsPerYear);
        Assert.Equal(1, PeriodRecurrence.Yearly.PeriodsPerYear);
        Assert.Equal(365, new PeriodRecurrence(PeriodUnit.Day).PeriodsPerYear);
    }

    private static Fixture BookWithActivity()
    {
        var f = new Fixture();
        f.Deposit(D(2025, 3, 10), "3000", "Salary March");
        f.Spend(D(2025, 3, 12), "200");
        f.Deposit(D(2025, 12, 10), "3000", "Salary December");
        f.Spend(D(2025, 12, 20), "450");
        f.Deposit(D(2026, 2, 10), "3000", "Salary February");
        f.Spend(D(2026, 2, 11), "100");
        return f;
    }

    [Fact]
    public void Assistant_proposes_dates_and_previews_the_close()
    {
        var f = BookWithActivity();
        var a = new PeriodCloseAssistant(f.Book);

        Assert.Equal(D(2025, 3, 10), a.EarliestTransactionDate());
        Assert.Null(a.LastClosingDate);
        Assert.Equal(D(2026, 3, 10), a.SuggestClosingDate());
        Assert.Equal(5, a.CountPeriods(D(2026, 1, 31), PeriodRecurrence.Monthly));    // Jan..May 2026; the June date is in the future
        Assert.Equal(0, a.CountPeriods(D(2026, 7, 1), PeriodRecurrence.Monthly));

        var p = a.Preview(D(2025, 12, 31));
        Assert.True(p.CanClose);
        Assert.Equal(4, p.TransactionCount);
        Assert.Equal(4, p.TransactionsInPeriod);
        Assert.Equal(f.Book.Accounts.Count(), p.AccountCount);
        Assert.Equal("Period 2025-03-10 - 2025-12-31", p.DefaultTitle);

        Assert.False(a.Preview(D(2026, 6, 16)).CanClose);                 // future
        Assert.Contains("future", a.Preview(D(2026, 6, 16)).Errors[0]);

        var empty = new PeriodCloseAssistant(new Fixture().Book);
        Assert.Equal(D(2026, 6, 15), empty.EarliestTransactionDate());
        Assert.Equal(D(2027, 6, 15), empty.SuggestClosingDate());
    }

    [Fact]
    public void Close_posts_closing_entries_records_the_close_and_locks_the_period()
    {
        var f = BookWithActivity();
        var a = new PeriodCloseAssistant(f.Book);
        f.Book.CurrentUser = "dana";

        var record = a.Close(new PeriodCloseRequest { ClosingDate = D(2025, 12, 31), Notes = "first year" });

        Assert.Equal("Period 2025-03-10 - 2025-12-31", record.Title);
        Assert.Equal("first year", record.Notes);
        Assert.Equal("dana", record.EnteredBy);
        Assert.Equal(4, record.TransactionCount);
        Assert.True(record.Locked);
        Assert.Equal(2, record.ClosingTransactionIds.Count);
        var closing = record.ClosingTransactionIds.Select(id => f.Book.FindTransaction(id)!).ToList();
        Assert.All(closing, t => { Assert.True(t.IsClosing); Assert.Equal(D(2025, 12, 31), t.PostedDate); Assert.Equal(record.Title, t.Description); });
        // income and expense are zero as of the closing date, the result sits in retained earnings
        Assert.Equal(R("0"), f.Salary.GetBalanceAsOf(D(2025, 12, 31)));
        Assert.Equal(R("0"), f.Food.GetBalanceAsOf(D(2025, 12, 31)));
        var retained = f.Book.FindAccountByFullName("Equity:Retained Earnings")!;
        Assert.Equal(record.IncomeEquityAccountId, retained.Id);
        Assert.Equal(R("-5350"), retained.Balance);
        // later activity is untouched
        Assert.Equal(R("-3000"), f.Salary.Balance);
        Assert.Equal(D(2025, 12, 31), PeriodLock.GetLockDate(f.Book));
        Assert.Equal(D(2025, 12, 31), a.LastClosingDate);
        Assert.Equal(D(2026, 1, 31), a.SuggestClosingDate());
        Assert.Contains(f.Book.Journal.Entries, e => e.Category == "reconciliation.period.closed" && e.User == "dana");

        // validation: not on or before the previous close, not in the future
        var ex = Assert.Throws<AccountingException>(() => a.Close(new PeriodCloseRequest { ClosingDate = D(2025, 12, 31) }));
        Assert.Equal(ErrorCode.InvalidArgument, ex.Code);
        Assert.Throws<AccountingException>(() => a.Close(new PeriodCloseRequest { ClosingDate = D(2025, 6, 30) }));
        Assert.Throws<AccountingException>(() => a.Close(new PeriodCloseRequest { ClosingDate = D(2026, 12, 31) }));

        var second = a.Preview(D(2026, 3, 31));
        Assert.Equal("Period 2026-01-01 - 2026-03-31", second.DefaultTitle);
        Assert.Equal(2, second.TransactionsInPeriod);
    }

    [Fact]
    public void A_locked_period_refuses_changes_but_allows_reconciling()
    {
        var f = BookWithActivity();
        var old = f.Book.Transactions.First(t => t.Description == "Salary March");
        new PeriodCloseAssistant(f.Book).Close(new PeriodCloseRequest { ClosingDate = D(2025, 12, 31) });
        int count = f.Book.Transactions.Count;

        // new transaction in the closed period
        var ex = Assert.Throws<AccountingException>(() => f.Spend(D(2025, 11, 1), "5"));
        Assert.Equal(ErrorCode.Vetoed, ex.Code);
        // editing, moving out of, moving into, deleting and voiding
        Assert.Equal(ErrorCode.Vetoed, Assert.Throws<AccountingException>(() => old.Edit(t => t.Description = "changed")).Code);
        Assert.Equal(ErrorCode.Vetoed, Assert.Throws<AccountingException>(() => old.Edit(t => t.PostedDate = D(2026, 5, 1))).Code);
        var recent = f.Book.Transactions.First(t => t.Description == "Salary February");
        Assert.Equal(ErrorCode.Vetoed, Assert.Throws<AccountingException>(() => recent.Edit(t => t.PostedDate = D(2025, 5, 1))).Code);
        Assert.Equal(ErrorCode.Vetoed, Assert.Throws<AccountingException>(() => old.Delete()).Code);
        Assert.Equal(ErrorCode.Vetoed, Assert.Throws<AccountingException>(() => old.Void("oops")).Code);
        Assert.Equal("Salary March", old.Description);
        Assert.Equal(D(2025, 3, 10), old.PostedDate);
        Assert.False(old.IsVoided);
        Assert.Equal(count, f.Book.Transactions.Count);
        Assert.True(PeriodLock.IsLocked(f.Book, D(2025, 12, 31)));
        Assert.False(PeriodLock.IsLocked(f.Book, D(2026, 1, 1)));

        // reconcile state is not ledger content
        old.FindSplit(f.Bank)!.SetReconcileState(ReconcileState.Reconciled, D(2025, 3, 31));
        Assert.Equal(ReconcileState.Reconciled, old.FindSplit(f.Bank)!.ReconcileState);
        // the open period works as usual
        recent.Edit(t => t.Description = "Salary Feb");
        f.Spend(D(2026, 1, 1), "5");

        // a deliberate, journaled override
        using (PeriodLock.Override(f.Book, "correcting a typo"))
            old.Edit(t => t.Description = "Salary for March");
        Assert.Equal("Salary for March", old.Description);
        Assert.Contains(f.Book.Journal.Entries, e => e.Category == "reconciliation.period.lock-override" && e.Message == "correcting a typo");
        Assert.Throws<AccountingException>(() => old.Edit(t => t.Description = "again"));

        PeriodLock.SetLockDate(f.Book, null);
        old.Edit(t => t.Description = "unlocked");
        Assert.Equal("unlocked", old.Description);
    }

    [Fact]
    public void Close_without_lock_and_with_explicit_equity_accounts()
    {
        var f = BookWithActivity();
        var incomeEq = f.Book.CreateAccount("Income Summary", AccountType.Equity, parent: f.Equity);
        var expenseEq = f.Book.CreateAccount("Expense Summary", AccountType.Equity, parent: f.Equity);
        var a = new PeriodCloseAssistant(f.Book);

        var r = a.Close(new PeriodCloseRequest { ClosingDate = D(2025, 12, 31), Title = "FY2025", IncomeEquity = incomeEq, ExpenseEquity = expenseEq, LockPeriod = false, Description = "Closing FY2025" });

        Assert.Equal("FY2025", r.Title);
        Assert.False(r.Locked);
        Assert.Null(PeriodLock.GetLockDate(f.Book));
        Assert.Equal(R("-6000"), incomeEq.Balance);
        Assert.Equal(R("650"), expenseEq.Balance);
        Assert.All(r.ClosingTransactionIds, id => Assert.Equal("Closing FY2025", f.Book.FindTransaction(id)!.Description));
        f.Spend(D(2025, 11, 1), "5");                                    // not locked
    }

    [Fact]
    public void Reopen_removes_the_closing_entries_and_restores_the_lock()
    {
        var f = BookWithActivity();
        var a = new PeriodCloseAssistant(f.Book);
        var first = a.Close(new PeriodCloseRequest { ClosingDate = D(2025, 6, 30) });
        var second = a.Close(new PeriodCloseRequest { ClosingDate = D(2025, 12, 31) });
        Assert.Equal(D(2025, 6, 30), second.PreviousClosingDate);
        Assert.Equal("Period 2025-07-01 - 2025-12-31", second.Title);

        Assert.Throws<AccountingException>(() => a.Reopen(first));          // only the latest
        a.Reopen(second);

        Assert.Single(a.Records);
        Assert.Equal(D(2025, 6, 30), PeriodLock.GetLockDate(f.Book));
        Assert.All(second.ClosingTransactionIds, id => Assert.Null(f.Book.FindTransaction(id)));
        Assert.Equal(R("-3000"), f.Salary.GetBalanceAsOf(D(2025, 12, 31)));
        a.Reopen(first);
        Assert.Null(PeriodLock.GetLockDate(f.Book));
        Assert.Empty(a.Records);
        Assert.Equal(R("-9000"), f.Salary.Balance);
        Assert.DoesNotContain(f.Book.Transactions, t => t.IsClosing);
    }

    [Fact]
    public void Close_all_steps_through_the_recurrence_until_today()
    {
        var f = BookWithActivity();
        var a = new PeriodCloseAssistant(f.Book);

        var records = a.CloseAll(D(2025, 6, 30), new PeriodRecurrence(PeriodUnit.Month, 6));

        Assert.Equal(new[] { D(2025, 6, 30), D(2025, 12, 30) }, records.Select(r => r.ClosingDate).ToArray());
        Assert.Equal(D(2025, 12, 30), PeriodLock.GetLockDate(f.Book));
        Assert.Equal(2, a.Records.Count);
        Assert.Equal(R("0"), f.Salary.GetBalanceAsOf(D(2025, 12, 30)));
    }
}
