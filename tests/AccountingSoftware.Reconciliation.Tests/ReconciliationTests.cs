using AccountingSoftware.Core;
using static AccountingSoftware.Reconciliation.Tests.Fixture;

namespace AccountingSoftware.Reconciliation.Tests;

public class ReconciliationTests
{
    [Fact]
    public void Defaults_without_history_are_today_and_the_current_balance()
    {
        var f = new Fixture();
        f.Deposit(D(2026, 6, 1), "1000");
        f.Spend(D(2026, 6, 20), "50");                       // future, not part of today's balance
        var svc = new ReconciliationService(f.Book);

        var d = svc.GetDefaults(f.Bank);

        Assert.Equal(D(2026, 6, 15), d.StatementDate);
        Assert.Equal(R("1000"), d.EndingBalance);
        Assert.Equal(R("1000"), d.EndingBalanceDisplay);
        Assert.False(d.FromPostponed);
        Assert.Equal(InterestEntryKind.Payment, d.InterestKind);
    }

    [Theory]
    [InlineData("2026-01-31", 1, 0, "2026-02-28")]   // month end sticks to month end
    [InlineData("2026-02-28", 1, 0, "2026-03-31")]
    [InlineData("2026-03-15", 1, 0, "2026-04-15")]
    [InlineData("2026-03-15", 0, 14, "2026-03-29")]
    [InlineData("2026-03-31", 3, 0, "2026-06-30")]
    public void Next_statement_date_adds_the_interval(string last, int months, int days, string expected)
    {
        Assert.Equal(DateOnly.Parse(expected), ReconciliationService.NextStatementDate(DateOnly.Parse(last), months, days));
    }

    [Fact]
    public void Defaults_use_last_date_plus_interval_and_never_exceed_today()
    {
        var f = new Fixture();
        var svc = new ReconciliationService(f.Book);
        StatementInfoStore.SetLast(f.Bank, D(2026, 4, 30), R("10"));
        Assert.Equal(D(2026, 5, 31), svc.GetDefaults(f.Bank).StatementDate);

        StatementInfoStore.SetLast(f.Bank, D(2026, 5, 31), R("10"));
        Assert.Equal(D(2026, 6, 15), svc.GetDefaults(f.Bank).StatementDate);   // 30 June would be in the future

        svc.Preferences = svc.Preferences with { AlwaysReconcileToToday = true };
        StatementInfoStore.SetLast(f.Bank, D(2026, 3, 31), R("10"));
        Assert.Equal(D(2026, 6, 15), svc.GetDefaults(f.Bank).StatementDate);
    }

    [Fact]
    public void Begin_lists_candidates_premarks_cleared_and_computes_totals()
    {
        var f = new Fixture();
        var old = f.Deposit(D(2026, 4, 1), "500");
        old.SetReconcileState(ReconcileState.Reconciled, D(2026, 4, 30));
        var dep = f.Deposit(D(2026, 5, 2), "1000");
        var cleared = f.Spend(D(2026, 5, 5), "40");
        cleared.SetReconcileState(ReconcileState.Cleared);
        var open = f.Spend(D(2026, 5, 20), "60");
        var late = f.Spend(D(2026, 6, 10), "5");
        late.SetReconcileState(ReconcileState.Cleared);                 // cleared but after the statement date
        var svc = new ReconciliationService(f.Book);

        var s = svc.Begin(f.Bank, D(2026, 5, 31), R("1400"));

        Assert.Equal(4, s.Rows.Count);                                    // the reconciled split is not a candidate
        Assert.Single(s.Debits);
        Assert.Equal(3, s.Credits.Count);
        Assert.True(s.FindRow(cleared.Id)!.Marked);
        Assert.False(s.FindRow(dep.Id)!.Marked);
        Assert.False(s.FindRow(late.Id)!.Marked);
        Assert.True(s.FindRow(late.Id)!.AfterStatementDate);
        Assert.False(s.HasChanges);

        var t = svc.GetTotals(s);
        Assert.Equal(R("500"), t.Starting);
        Assert.Equal(R("0"), t.Debits);
        Assert.Equal(R("40"), t.Credits);
        Assert.Equal(R("460"), t.Reconciled);
        Assert.Equal(R("940"), t.Difference);
        Assert.False(t.IsBalanced);

        Assert.True(svc.Toggle(s, dep.Id));
        svc.SetMarked(s, new[] { open.Id }, true);
        Assert.True(s.HasChanges);
        t = svc.GetTotals(s);
        Assert.Equal(R("1000"), t.Debits);
        Assert.Equal(R("100"), t.Credits);
        Assert.True(t.IsBalanced);
    }

    [Fact]
    public void Finish_reconciles_marked_splits_and_stores_statement_info_and_history()
    {
        var f = new Fixture();
        var dep = f.Deposit(D(2026, 5, 2), "1000");
        var spend = f.Spend(D(2026, 5, 5), "40");
        var unmarked = f.Spend(D(2026, 5, 25), "10");
        var svc = new ReconciliationService(f.Book);
        StatementInfoStore.SetPostponed(f.Bank, D(2026, 5, 31), R("1"));
        var s = svc.Begin(f.Bank, D(2026, 5, 31), R("960"));
        svc.SetMarked(s, new[] { dep.Id, spend.Id }, true);

        f.Book.CurrentUser = "bob";
        var result = svc.Finish(s);

        Assert.Equal(2, result.ReconciledCount);
        Assert.Null(result.PaymentSuggestion);
        Assert.Equal(ReconcileState.Reconciled, dep.ReconcileState);
        Assert.Equal(D(2026, 5, 31), dep.ReconciledDate);
        Assert.Equal(ReconcileState.Reconciled, spend.ReconcileState);
        Assert.Equal(ReconcileState.NotReconciled, unmarked.ReconcileState);
        Assert.Equal(R("960"), f.Bank.ReconciledBalance);

        var info = StatementInfoStore.Read(f.Bank);
        Assert.Equal(D(2026, 5, 31), info.LastDate);
        Assert.Equal(R("960"), info.LastBalance);
        Assert.Null(info.PostponeDate);
        Assert.Null(info.PostponeBalance);
        // other modules read the same data through the well-known slot keys
        Assert.Equal(D(2026, 5, 31), f.Bank.Slots.Get<DateOnly?>(WellKnownSlots.ReconcileLastDate));
        Assert.Equal(R("960"), f.Bank.Slots.Get<Rational?>(WellKnownSlots.ReconcileLastBalance));

        var history = Assert.Single(svc.GetHistory(f.Bank));
        Assert.Equal(ReconcileHistoryKind.Finished, history.Kind);
        Assert.Equal("bob", history.EnteredBy);
        Assert.Equal(R("0"), history.StartingBalance);
        Assert.Equal(R("960"), history.EndingBalance);
        Assert.Equal(2, svc.GetHistorySplits(history).Count);
        Assert.True(s.IsClosed);
        Assert.Throws<AccountingException>(() => svc.Toggle(s, unmarked.Id));
        Assert.Contains(f.Book.Journal.Entries, e => e.Category == "reconciliation.finished" && e.User == "bob");
    }

    [Fact]
    public void Finish_refuses_a_difference_unless_explicitly_allowed()
    {
        var f = new Fixture();
        var dep = f.Deposit(D(2026, 5, 2), "1000");
        var svc = new ReconciliationService(f.Book);
        var s = svc.Begin(f.Bank, D(2026, 5, 31), R("990"));
        svc.Toggle(s, dep.Id);

        var ex = Assert.Throws<AccountingException>(() => svc.Finish(s));
        Assert.Equal(ErrorCode.InvalidState, ex.Code);
        Assert.Equal(ReconcileState.NotReconciled, dep.ReconcileState);

        var result = svc.Finish(s, allowUnbalanced: true);
        Assert.Equal(ReconcileState.Reconciled, dep.ReconcileState);
        Assert.Equal(R("-10"), result.History.Difference);
    }

    [Fact]
    public void Postpone_clears_marked_rows_resets_unmarked_ones_and_keeps_later_rows()
    {
        var f = new Fixture();
        var marked = f.Deposit(D(2026, 5, 2), "1000");
        var wasCleared = f.Spend(D(2026, 5, 5), "40");
        wasCleared.SetReconcileState(ReconcileState.Cleared);
        var laterCleared = f.Spend(D(2026, 6, 10), "5");
        laterCleared.SetReconcileState(ReconcileState.Cleared);
        var svc = new ReconciliationService(f.Book);
        var s = svc.Begin(f.Bank, D(2026, 5, 31), R("777"));
        svc.Toggle(s, marked.Id);
        svc.Toggle(s, wasCleared.Id);            // un-tick the pre-marked row

        var entry = svc.Postpone(s);

        Assert.Equal(ReconcileHistoryKind.Postponed, entry.Kind);
        Assert.Equal(ReconcileState.Cleared, marked.ReconcileState);
        Assert.Equal(ReconcileState.NotReconciled, wasCleared.ReconcileState);
        Assert.Equal(ReconcileState.Cleared, laterCleared.ReconcileState);       // unmarked, after the statement date
        var info = StatementInfoStore.Read(f.Bank);
        Assert.Equal(D(2026, 5, 31), info.PostponeDate);
        Assert.Equal(R("777"), info.PostponeBalance);
        Assert.Null(info.LastDate);

        var d = svc.GetDefaults(f.Bank);
        Assert.True(d.FromPostponed);
        Assert.Equal(D(2026, 5, 31), d.StatementDate);
        Assert.Equal(R("777"), d.EndingBalance);

        svc.ClearPostponed(f.Bank);
        Assert.False(svc.GetDefaults(f.Bank).FromPostponed);
    }

    [Theory]
    [InlineData("2026-03-31", "2026-04-30", 1, 0, 1, 0)]     // 30 days -> one month
    [InlineData("2026-03-31", "2026-06-30", 1, 0, 3, 0)]     // quarter
    [InlineData("2026-03-01", "2026-03-15", 1, 0, 0, 14)]    // under 28 days -> days
    [InlineData("2026-02-01", "2026-03-01", 1, 0, 1, 0)]     // exactly 28 days, previous interval one month
    [InlineData("2026-02-01", "2026-03-01", 0, 14, 0, 28)]   // exactly 28 days, previous interval in days
    public void Begin_saves_the_statement_interval(string last, string next, int prevMonths, int prevDays, int months, int days)
    {
        var f = new Fixture();
        var svc = new ReconciliationService(f.Book);
        StatementInfoStore.SetLast(f.Bank, DateOnly.Parse(last), R("0"));
        StatementInfoStore.SetInterval(f.Bank, prevMonths, prevDays);

        svc.Begin(f.Bank, DateOnly.Parse(next), R("0"));

        var info = StatementInfoStore.Read(f.Bank);
        Assert.Equal((months, days), (info.IntervalMonths, info.IntervalDays));
    }

    [Fact]
    public void A_statement_before_the_previous_one_does_not_change_the_interval()
    {
        var f = new Fixture();
        var svc = new ReconciliationService(f.Book);
        StatementInfoStore.SetLast(f.Bank, D(2026, 5, 31), R("0"));
        svc.Begin(f.Bank, D(2026, 5, 1), R("0"));
        var info = StatementInfoStore.Read(f.Bank);
        Assert.Equal((1, 0), (info.IntervalMonths, info.IntervalDays));
    }

    [Fact]
    public void Sub_accounts_are_included_only_when_they_share_the_commodity()
    {
        var f = new Fixture();
        var sub = f.Book.CreateAccount("Sub", AccountType.Bank, parent: f.Bank);
        f.Deposit(D(2026, 5, 2), "100");
        var subSplit = f.Post(D(2026, 5, 3), "to sub", sub, f.Salary, "25");
        var svc = new ReconciliationService(f.Book);

        var s = svc.Begin(f.Bank, D(2026, 5, 31), R("125"), includeChildren: true);
        Assert.True(s.IncludeChildren);
        Assert.Equal(2, s.Rows.Count);
        svc.SetAllMarked(s, true);
        Assert.True(svc.GetTotals(s).IsBalanced);
        Assert.True(StatementInfoStore.Read(f.Bank).IncludeChildren);
        Assert.Equal(R("125"), svc.SuggestedEndingBalance(f.Bank, D(2026, 5, 31), true));
        svc.Finish(s);
        Assert.Equal(ReconcileState.Reconciled, subSplit.ReconcileState);

        f.Book.CreateAccount("Euro", AccountType.Bank, f.Book.Commodities.Currency("EUR"), f.Bank);
        Assert.False(ReconciliationService.CanIncludeChildren(f.Bank));
        var s2 = svc.Begin(f.Bank, D(2026, 6, 15), R("125"), includeChildren: true);
        Assert.False(s2.IncludeChildren);
        Assert.False(svc.GetDefaults(f.Bank).CanIncludeChildren);
    }

    [Fact]
    public void Ending_balance_is_entered_in_display_sign_for_reverse_balance_accounts()
    {
        var f = new Fixture();
        var charge = f.Book.Post(D(2026, 5, 3), "Shoes", (f.Food, R("80")), (f.Card, R("-80"))).FindSplit(f.Card)!;
        var svc = new ReconciliationService(f.Book);

        var d = svc.GetDefaults(f.Card);
        Assert.Equal(R("-80"), d.EndingBalance);
        Assert.Equal(R("80"), d.EndingBalanceDisplay);
        Assert.Equal(InterestEntryKind.Charge, d.InterestKind);

        var s = svc.Begin(f.Card, D(2026, 5, 31), R("80"));       // the statement says "80 owed"
        Assert.Equal(R("-80"), s.EndingBalance);
        svc.Toggle(s, charge.Id);
        var t = svc.GetTotals(s);
        Assert.True(t.IsBalanced);
        Assert.True(t.Reversed);
        Assert.Equal(R("80"), t.EndingDisplay);
        Assert.Equal(R("80"), t.ReconciledDisplay);

        var raw = svc.Begin(f.Card, D(2026, 5, 31), R("-80"), balanceIsDisplaySign: false);
        Assert.Equal(R("-80"), raw.EndingBalance);
    }

    [Fact]
    public void Credit_card_finish_suggests_a_payment_from_the_last_paying_account()
    {
        var f = new Fixture();
        f.Book.Post(D(2026, 4, 3), "Old charge", (f.Food, R("30")), (f.Card, R("-30")));
        f.Book.Post(D(2026, 4, 20), "Card payment", (f.Card, R("30")), (f.Savings, R("-30")));
        var charge = f.Book.Post(D(2026, 5, 3), "Shoes", (f.Food, R("80")), (f.Card, R("-80"))).FindSplit(f.Card)!;
        var svc = new ReconciliationService(f.Book);
        var s = svc.Begin(f.Card, D(2026, 5, 31), R("80"));
        svc.SetAllMarked(s, true);

        var result = svc.Finish(s);

        Assert.NotNull(result.PaymentSuggestion);
        Assert.Equal(R("80"), result.PaymentSuggestion!.Amount);
        Assert.Same(f.Savings, result.PaymentSuggestion.FromAccount);
        Assert.Same(f.Card, result.PaymentSuggestion.CreditCard);
        Assert.Equal(ReconcileState.Reconciled, charge.ReconcileState);

        // preference off -> no suggestion
        f.Book.Post(D(2026, 6, 3), "More", (f.Food, R("5")), (f.Card, R("-5")));
        svc.Preferences = svc.Preferences with { AutoCreditCardPayment = false };
        var s2 = svc.Begin(f.Card, D(2026, 6, 15), R("85"));
        svc.SetAllMarked(s2, true);
        Assert.Null(svc.Finish(s2).PaymentSuggestion);
    }

    [Fact]
    public void Interest_entries_follow_the_account_type()
    {
        var f = new Fixture();
        var svc = new ReconciliationService(f.Book);
        Assert.Equal(InterestEntryKind.Payment, ReconciliationService.GetInterestKind(AccountType.Bank));
        Assert.Equal(InterestEntryKind.Payment, ReconciliationService.GetInterestKind(AccountType.Receivable));
        Assert.Equal(InterestEntryKind.Charge, ReconciliationService.GetInterestKind(AccountType.Liability));
        Assert.Equal(InterestEntryKind.None, ReconciliationService.GetInterestKind(AccountType.Expense));

        var pay = svc.EnterInterest(f.Bank, f.Salary, R("1.25"), D(2026, 5, 31));
        Assert.Equal("Interest Payment", pay.Description);
        Assert.Equal(R("1.25"), pay.FindSplit(f.Bank)!.Amount);
        Assert.Equal(R("-1.25"), pay.FindSplit(f.Salary)!.Amount);
        Assert.Equal("Interest", pay.FindSplit(f.Bank)!.Action);

        var charge = svc.EnterInterest(f.Card, f.Interest, R("3"), D(2026, 5, 31));
        Assert.Equal("Interest Charge", charge.Description);
        Assert.Equal(R("-3"), charge.FindSplit(f.Card)!.Amount);
        Assert.Equal(R("3"), charge.FindSplit(f.Interest)!.Amount);

        Assert.Throws<AccountingException>(() => svc.EnterInterest(f.Food, f.Salary, R("1"), D(2026, 5, 31)));
        Assert.Throws<AccountingException>(() => svc.EnterInterest(f.Bank, f.Salary, R("0"), D(2026, 5, 31)));
    }

    [Fact]
    public void Interest_entered_in_a_session_shows_up_and_can_move_the_ending_balance()
    {
        var f = new Fixture();
        f.Deposit(D(2026, 5, 2), "100");
        var svc = new ReconciliationService(f.Book);
        var s = svc.Begin(f.Bank, D(2026, 5, 31), R("100"));

        var txn = svc.EnterInterest(s, f.Salary, R("2"), adjustEndingBalance: true);

        Assert.Equal(D(2026, 5, 31), txn.PostedDate);
        Assert.Equal(R("102"), s.EndingBalance);
        Assert.Equal(2, s.Rows.Count);
        svc.SetAllMarked(s, true);
        Assert.True(svc.GetTotals(s).IsBalanced);
    }

    [Fact]
    public void Balancing_entry_posts_the_difference_and_marks_it()
    {
        var f = new Fixture();
        var dep = f.Deposit(D(2026, 5, 2), "100");
        var svc = new ReconciliationService(f.Book);
        var s = svc.Begin(f.Bank, D(2026, 5, 31), R("93.50"));
        svc.Toggle(s, dep.Id);

        var txn = svc.CreateBalancingEntry(s, f.Food);

        Assert.Equal(D(2026, 5, 31), txn.PostedDate);
        Assert.Equal(R("-6.50"), txn.FindSplit(f.Bank)!.Amount);
        Assert.Equal(R("6.50"), txn.FindSplit(f.Food)!.Amount);
        Assert.True(svc.GetTotals(s).IsBalanced);
        Assert.Throws<AccountingException>(() => svc.CreateBalancingEntry(s));
        svc.Finish(s);
        Assert.Equal(R("93.50"), f.Bank.ReconciledBalance);
    }

    [Fact]
    public void Balancing_entry_without_counter_account_goes_to_the_imbalance_account()
    {
        var f = new Fixture();
        var svc = new ReconciliationService(f.Book);
        var s = svc.Begin(f.Bank, D(2026, 5, 31), R("10"));
        var txn = svc.CreateBalancingEntry(s);
        Assert.Contains(txn.Splits, x => x.Account!.Name == "Imbalance-USD");
        Assert.True(svc.GetTotals(s).IsBalanced);
    }

    [Fact]
    public void Session_follows_changes_made_to_the_book_while_it_is_open()
    {
        var f = new Fixture();
        var a = f.Deposit(D(2026, 5, 2), "100");
        var b = f.Spend(D(2026, 5, 3), "10");
        var svc = new ReconciliationService(f.Book);
        var s = svc.Begin(f.Bank, D(2026, 5, 31), R("100"));
        svc.SetAllMarked(s, true);

        b.Transaction.Delete();
        var added = f.Spend(D(2026, 5, 4), "1");

        var t = svc.GetTotals(s);
        Assert.Equal(2, s.Rows.Count);
        Assert.True(s.FindRow(a.Id)!.Marked);
        Assert.False(s.FindRow(added.Id)!.Marked);
        Assert.True(t.IsBalanced);
    }

    [Fact]
    public void Change_statement_keeps_marks_and_updates_the_session()
    {
        var f = new Fixture();
        var a = f.Deposit(D(2026, 5, 2), "100");
        var svc = new ReconciliationService(f.Book);
        var s = svc.Begin(f.Bank, D(2026, 4, 30), R("0"));
        svc.Toggle(s, a.Id);
        Assert.True(s.FindRow(a.Id)!.AfterStatementDate);

        svc.ChangeStatement(s, D(2026, 5, 31), R("100"), includeChildren: false);

        Assert.True(s.FindRow(a.Id)!.Marked);
        Assert.False(s.FindRow(a.Id)!.AfterStatementDate);
        Assert.True(svc.GetTotals(s).IsBalanced);
    }

    [Fact]
    public void Undo_restores_previous_states_and_statement_info()
    {
        var f = new Fixture();
        var a = f.Deposit(D(2026, 4, 2), "100");
        var svc = new ReconciliationService(f.Book);
        var s1 = svc.Begin(f.Bank, D(2026, 4, 30), R("100"));
        svc.SetAllMarked(s1, true);
        svc.Finish(s1);
        var b = f.Spend(D(2026, 5, 3), "10");
        b.SetReconcileState(ReconcileState.Cleared);
        var c = f.Spend(D(2026, 5, 4), "5");
        var s2 = svc.Begin(f.Bank, D(2026, 5, 31), R("85"));
        svc.SetAllMarked(s2, true);
        svc.Finish(s2);
        Assert.Equal(R("85"), f.Bank.ReconciledBalance);

        var undone = svc.UndoLast(f.Bank);

        Assert.NotNull(undone);
        Assert.Equal(ReconcileHistoryKind.Undone, undone!.Kind);
        Assert.Equal(ReconcileState.Cleared, b.ReconcileState);
        Assert.Equal(ReconcileState.NotReconciled, c.ReconcileState);
        Assert.Equal(ReconcileState.Reconciled, a.ReconcileState);
        Assert.Equal(R("100"), f.Bank.ReconciledBalance);
        var info = StatementInfoStore.Read(f.Bank);
        Assert.Equal(D(2026, 4, 30), info.LastDate);
        Assert.Equal(R("100"), info.LastBalance);
        Assert.Equal(2, svc.GetHistory(f.Bank).Count);
    }

    [Fact]
    public void Statement_date_in_the_future_is_only_a_warning()
    {
        var f = new Fixture();
        var svc = new ReconciliationService(f.Book);
        Assert.Equal(15, svc.DaysAfterToday(D(2026, 6, 30)));
        Assert.Equal(0, svc.DaysAfterToday(D(2026, 6, 1)));
        Assert.NotNull(svc.Begin(f.Bank, D(2026, 6, 30), R("0")));
    }

    [Fact]
    public void Auto_clear_inside_a_session_marks_cleared_rows_plus_the_found_ones()
    {
        var f = new Fixture();
        var cleared = f.Deposit(D(2026, 5, 1), "100");
        cleared.SetReconcileState(ReconcileState.Cleared);
        var x = f.Spend(D(2026, 5, 2), "30");
        var y = f.Spend(D(2026, 5, 3), "12");
        var z = f.Spend(D(2026, 5, 4), "7");
        var late = f.Spend(D(2026, 6, 5), "42");                   // would also fit, but is after the statement date
        var svc = new ReconciliationService(f.Book);
        var s = svc.Begin(f.Bank, D(2026, 5, 31), R("58"));
        svc.SetAllMarked(s, true);

        var result = svc.SuggestAutoClear(s);

        Assert.True(result.Success);
        Assert.Equal(new[] { x.Id, y.Id }, result.Splits.Select(p => p.Id).ToArray());
        Assert.Contains("Automatically select 2 transactions up to 2026-05-31 that clear to 58.00", svc.DescribeAutoClear(s, result));
        svc.ApplyAutoClear(s, result);
        Assert.True(s.FindRow(cleared.Id)!.Marked);
        Assert.True(s.FindRow(x.Id)!.Marked);
        Assert.True(s.FindRow(y.Id)!.Marked);
        Assert.False(s.FindRow(z.Id)!.Marked);
        Assert.False(s.FindRow(late.Id)!.Marked);
        Assert.True(svc.GetTotals(s).IsBalanced);
        Assert.Equal(ReconcileState.NotReconciled, x.ReconcileState);   // nothing written yet
    }

    [Fact]
    public void History_follows_account_removal_and_merge()
    {
        var f = new Fixture();
        f.Deposit(D(2026, 5, 2), "100");
        var svc = new ReconciliationService(f.Book);
        var s = svc.Begin(f.Bank, D(2026, 5, 31), R("100"));
        svc.SetAllMarked(s, true);
        svc.Finish(s);
        Assert.Single(f.Book.Collection<ReconcileHistoryEntry>());

        f.Book.DeleteAccount(f.Bank, new AccountDeletion { MoveSplitsTo = f.Savings });

        Assert.Empty(f.Book.Collection<ReconcileHistoryEntry>());
    }
}
