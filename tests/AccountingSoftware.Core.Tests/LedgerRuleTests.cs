using AccountingSoftware.Core;

namespace AccountingSoftware.Core.Tests;

public class BalanceTests
{
    private static Fx WithActivity(out Transaction past, out Transaction cleared, out Transaction reconciled, out Transaction future)
    {
        var f = new Fx(); // today = 2026-06-15
        past = f.Book.Transfer(Fx.D(5, 1), "salary", f.Salary, f.Bank, 1000);
        cleared = f.Book.Transfer(Fx.D(6, 1), "food", f.Bank, f.Food, 100);
        reconciled = f.Book.Transfer(Fx.D(6, 10), "food 2", f.Bank, f.Food, 50);
        future = f.Book.Transfer(Fx.D(7, 1), "rent", f.Bank, f.Food, 400);
        cleared.FindSplit(f.Bank)!.SetReconcileState(ReconcileState.Cleared);
        reconciled.FindSplit(f.Bank)!.SetReconcileState(ReconcileState.Reconciled, Fx.D(6, 12));
        return f;
    }

    [Fact]
    public void Total_cleared_reconciled()
    {
        var f = WithActivity(out _, out _, out var rec, out _);
        Assert.Equal(Fx.R(450), f.Bank.Balance);
        Assert.Equal(Fx.R(-150), f.Bank.ClearedBalance);     // cleared + reconciled
        Assert.Equal(Fx.R(-50), f.Bank.ReconciledBalance);
        Assert.Equal(Fx.D(6, 12), rec.FindSplit(f.Bank)!.ReconciledDate);
        rec.FindSplit(f.Bank)!.SetReconcileState(ReconcileState.Frozen);
        Assert.Equal(Fx.R(-50), f.Bank.ReconciledBalance);   // frozen counts as reconciled
        Assert.Equal(Fx.D(6, 12), rec.FindSplit(f.Bank)!.ReconciledDate);
        rec.FindSplit(f.Bank)!.SetReconcileState(ReconcileState.NotReconciled);
        Assert.True(f.Bank.ReconciledBalance.IsZero);
        Assert.Null(rec.FindSplit(f.Bank)!.ReconciledDate);
        Assert.Equal(new System.Numerics.BigInteger(100), f.Bank.Balance.Denominator);
        Assert.Throws<AccountingException>(() => rec.FindSplit(f.Bank)!.SetReconcileState((ReconcileState)'x'));
    }

    [Fact]
    public void As_of_present_future_and_projected_minimum()
    {
        var f = WithActivity(out _, out _, out _, out _);
        Assert.True(f.Bank.GetBalanceAsOf(Fx.D(4, 30)).IsZero);
        Assert.Equal(Fx.R(1000), f.Bank.GetBalanceAsOf(Fx.D(5, 1)));    // inclusive of the day
        Assert.Equal(Fx.R(1000), f.Bank.GetBalanceAsOf(Fx.D(5, 31)));
        Assert.Equal(Fx.R(900), f.Bank.GetBalanceAsOf(Fx.D(6, 1)));
        Assert.Equal(Fx.R(850), f.Bank.PresentBalance);                  // excludes the future rent
        Assert.Equal(Fx.R(450), f.Bank.FutureBalance);
        Assert.Equal(Fx.R(450), f.Bank.ProjectedMinimumBalance);
        Assert.Equal(Fx.R(-100), f.Bank.GetBalanceAsOf(Fx.D(6, 5), BalanceKind.Cleared));
        Assert.Equal(Fx.R(-50), f.Bank.GetBalanceAsOf(Fx.D(6, 10), BalanceKind.Reconciled));
        Assert.True(f.Cash.ProjectedMinimumBalance.IsZero);
        f.Book.Transfer(Fx.D(8, 1), "bonus", f.Salary, f.Bank, 5000);
        Assert.Equal(Fx.R(450), f.Bank.ProjectedMinimumBalance);         // the dip before the bonus
        f.Clock.Now = f.Clock.Now.AddMonths(2);                          // today = 2026-08-15
        Assert.Equal(Fx.R(5450), f.Bank.PresentBalance);
        Assert.Equal(Fx.R(5450), f.Bank.ProjectedMinimumBalance);
    }

    [Fact]
    public void Period_change_is_inclusive_of_both_days()
    {
        var f = WithActivity(out _, out _, out _, out _);
        Assert.Equal(Fx.R(150), f.Food.GetBalanceChange(Fx.D(6, 1), Fx.D(6, 10)));
        Assert.Equal(Fx.R(50), f.Food.GetBalanceChange(Fx.D(6, 2), Fx.D(6, 30)));
        Assert.Equal(Fx.R(100), f.Food.GetBalanceChange(Fx.D(6, 1), Fx.D(6, 9)));
        Assert.Equal(Fx.R(550), f.Food.GetBalanceChange(DateOnly.MinValue, DateOnly.MaxValue));
        Assert.Equal(Fx.R(150), f.Food.GetBalance(new BalanceQuery { From = Fx.D(6, 1), AsOf = Fx.D(6, 30) }));
        Assert.Equal(Fx.R(450), f.Food.GetBalance(new BalanceQuery { From = Fx.D(6, 10) }));
    }

    [Fact]
    public void Running_balances_on_splits()
    {
        var f = WithActivity(out _, out _, out _, out _);
        var splits = f.Bank.Splits;
        Assert.Equal(new[] { Fx.R(1000), Fx.R(900), Fx.R(850), Fx.R(450) }, splits.Select(s => s.RunningBalance));
        Assert.Equal(new[] { Fx.R(0), Fx.R(-100), Fx.R(-150), Fx.R(-150) }, splits.Select(s => s.RunningClearedBalance));
        Assert.Equal(new[] { Fx.R(0), Fx.R(0), Fx.R(-50), Fx.R(-50) }, splits.Select(s => s.RunningReconciledBalance));
    }

    [Fact]
    public void Recursive_balance_includes_descendants()
    {
        var f = WithActivity(out _, out _, out _, out _);
        f.Book.Transfer(Fx.D(6, 2), "atm", f.Bank, f.Cash, 60);
        Assert.True(f.Assets.Balance.IsZero);
        Assert.Equal(Fx.R(450), f.Assets.GetBalance(new BalanceQuery { IncludeDescendants = true }));
        Assert.Equal(Fx.R(1000), f.Assets.GetBalance(new BalanceQuery { IncludeDescendants = true, AsOf = Fx.D(5, 31) }));
        Assert.Equal(Fx.R(-150), f.Assets.GetBalance(new BalanceQuery { IncludeDescendants = true, Kind = BalanceKind.Cleared }));
        Assert.True(f.Book.Root.GetBalance(new BalanceQuery { IncludeDescendants = true, AsOf = Fx.D(5, 31), ReportCurrency = f.Usd }).IsZero);
    }

    [Fact]
    public void Converted_balance_uses_price_database()
    {
        var f = new Fx();
        var eurBank = f.Book.CreateAccount("Euro Bank", AccountType.Bank, f.Eur, f.Assets);
        var buy = f.Book.NewTransaction(f.Usd, Fx.D(5, 1), "buy euros");
        buy.AddSplit(eurBank, 100, 120); buy.AddSplit(f.Bank, -120);
        buy.Commit();
        f.Book.Transfer(Fx.D(5, 2), "open", f.Opening, f.Bank, 1000);

        // no price yet: unconvertible balances count as zero, or throw on request
        var q = new BalanceQuery { IncludeDescendants = true, ReportCurrency = f.Usd };
        Assert.Equal(Fx.R(880), f.Assets.GetBalance(q));
        Fx.Throws(ErrorCode.NoPrice, () => f.Assets.GetBalance(q with { ThrowOnMissingPrice = true }));

        f.Book.Prices.Add(f.Eur, f.Usd, Fx.D(5, 1), 1.20m);
        f.Book.Prices.Add(f.Eur, f.Usd, Fx.D(6, 1), 1.255m);
        Assert.Equal(Fx.R(880 + 125.50m), f.Assets.GetBalance(q));                                   // latest price
        Assert.Equal(Fx.R(880 + 120), f.Assets.GetBalance(q with { AsOf = Fx.D(5, 10) }));            // nearest in time
        Assert.Equal(Fx.R(880 + 125.50m), f.Assets.GetBalance(q with { AsOf = Fx.D(5, 25) }));        // nearest is June 1
        Assert.Equal(Fx.R(880 + 120), f.Assets.GetBalance(q with { AsOf = Fx.D(5, 25), PriceLookup = PriceLookup.NearestBefore }));
        Assert.Equal(Fx.R(125.50m), eurBank.GetBalance(new BalanceQuery { ReportCurrency = f.Usd }));
        Assert.Equal(Fx.R(100), eurBank.GetBalance(new BalanceQuery()));
        // into EUR: 880 USD / 1.255 = 701.195.. -> 701.20 plus 100 EUR
        Assert.Equal(Fx.R(801.20m), f.Assets.GetBalance(q with { ReportCurrency = f.Eur }));
    }

    [Fact]
    public void Display_sign_policy()
    {
        var f = WithActivity(out _, out _, out _, out _);
        Assert.Equal(Fx.R(-1000), f.Salary.Balance);
        Assert.Equal(Fx.R(1000), f.Salary.ToDisplaySign(f.Salary.Balance));
        Assert.Equal(Fx.R(450), f.Bank.ToDisplaySign(f.Bank.Balance));
        Assert.Equal(Fx.R(-1000), f.Salary.ToDisplaySign(f.Salary.Balance, SignReversalPolicy.None));
        f.Book.SignReversal = SignReversalPolicy.IncomeExpense;
        Assert.Equal(Fx.R(-550), f.Food.ToDisplaySign(f.Food.Balance));
    }
}

public class VoidReverseTests
{
    [Fact]
    public void Void_zeroes_amounts_and_makes_read_only()
    {
        var f = new Fx();
        var t = f.Book.Transfer(Fx.D(6, 1), "x", f.Bank, f.Food, 10);
        t.Edit(x => x.Notes = "my notes");
        t.FindSplit(f.Bank)!.SetReconcileState(ReconcileState.Reconciled, Fx.D(6, 2));
        f.Book.CurrentUser = "bob";
        Fx.Throws(ErrorCode.InvalidArgument, () => t.Void(" "));
        t.Void("entered twice");

        Assert.True(t.IsVoided);
        Assert.Equal("entered twice", t.VoidReason);
        Assert.Equal(f.Clock.Now, t.VoidedAt);
        Assert.Equal("bob", t.VoidedBy);
        Assert.Equal(Transaction.VoidedNotes, t.Notes);
        Assert.Equal("my notes", t.VoidFormerNotes);
        Assert.Equal(Transaction.VoidedReadOnlyReason, t.ReadOnlyReason);
        Assert.True(t.IsReadOnly);
        Assert.All(t.Splits, s =>
        {
            Assert.True(s.Amount.IsZero && s.Value.IsZero);
            Assert.Equal(ReconcileState.Voided, s.ReconcileState);
        });
        Assert.Equal(Fx.R(-10), t.FindSplit(f.Bank)!.VoidFormerAmount);
        Assert.True(f.Bank.Balance.IsZero && f.Food.Balance.IsZero);
        Assert.True(f.Bank.ReconciledBalance.IsZero);
        Assert.Equal(2, t.Splits.Count);

        Fx.Throws(ErrorCode.ReadOnly, () => t.BeginEdit());
        Fx.Throws(ErrorCode.ReadOnly, () => t.Void("again"));
        Fx.Throws(ErrorCode.ReadOnly, () => t.Delete());
        Fx.Throws(ErrorCode.InvalidState, () => t.Reverse());
    }

    [Fact]
    public void Unvoid_restores_amounts_but_not_reconcile_state()
    {
        var f = new Fx();
        var t = f.Book.Transfer(Fx.D(6, 1), "x", f.Bank, f.Food, 10);
        t.FindSplit(f.Bank)!.SetReconcileState(ReconcileState.Reconciled, Fx.D(6, 2));
        t.Unvoid(); // no-op when not voided
        t.Void("oops");
        t.Unvoid();
        Assert.False(t.IsVoided);
        Assert.Null(t.VoidReason);
        Assert.Null(t.ReadOnlyReason);
        Assert.Null(t.Notes);
        Assert.Equal(Fx.R(-10), f.Bank.Balance);
        Assert.Equal(Fx.R(10), f.Food.Balance);
        Assert.All(t.Splits, s => Assert.Equal(ReconcileState.NotReconciled, s.ReconcileState));
        Assert.Null(t.FindSplit(f.Bank)!.VoidFormerAmount);
        t.Edit(x => x.Description = "editable again");
    }

    [Fact]
    public void Voiding_keeps_an_existing_imbalance_split_restorable()
    {
        var f = new Fx();
        var t = f.Book.NewTransaction(f.Usd, Fx.D(6, 1), "one-sided");
        t.AddSplit(f.Food, 30);
        t.Commit();
        t.Void("bad");
        Assert.Equal(2, t.Splits.Count);
        t.Unvoid();
        Assert.Equal(Fx.R(-30), f.Book.FindAccountByFullName("Imbalance-USD")!.Balance);
        Assert.True(t.IsBalanced);
    }

    [Fact]
    public void Reverse_creates_linked_negated_copy()
    {
        var f = new Fx();
        var t = f.Book.NewTransaction(f.Usd, Fx.D(6, 1), "invoice");
        t.Num = "77"; t.Notes = "n";
        t.AddSplit(f.Food, 10, "memo"); t.AddSplit(f.Bank, -10);
        t.AddDocumentReference("doc");
        t.Commit();
        t.FindSplit(f.Bank)!.SetReconcileState(ReconcileState.Reconciled, Fx.D(6, 2));
        t.SetReadOnly("posted");
        f.Book.CurrentUser = "bob";

        var r = t.Reverse(Fx.D(6, 14));
        Assert.Equal(r.Id, t.ReversedBy);
        Assert.Equal(t.Id, r.ReversalOf);
        Assert.NotEqual(t.Id, r.Id);
        Assert.Equal(Fx.D(6, 14), r.PostedDate);
        Assert.Equal("invoice", r.Description);
        Assert.Equal("77", r.Num);
        Assert.Equal(new[] { "doc" }, r.DocumentReferences);
        Assert.Null(r.ReadOnlyReason);
        Assert.Equal("bob", r.EnteredBy);
        Assert.Equal("alice", t.EnteredBy);
        Assert.Equal(Fx.R(-10), r.FindSplit(f.Food)!.Value);
        Assert.Equal("memo", r.FindSplit(f.Food)!.Memo);
        Assert.All(r.Splits, s => Assert.Equal(ReconcileState.NotReconciled, s.ReconcileState));
        Assert.NotEqual(t.Splits[0].Id, r.Splits[0].Id);
        Assert.True(f.Bank.Balance.IsZero && f.Food.Balance.IsZero);
        Assert.Equal("posted", t.ReadOnlyReason);
        Assert.Equal(ReconcileState.Reconciled, t.FindSplit(f.Bank)!.ReconcileState);
        r.Edit(x => x.Description = "reversal is writable");
        Fx.Throws(ErrorCode.InvalidState, () => t.Reverse());

        var same = f.Book.Transfer(Fx.D(6, 3), "y", f.Bank, f.Food, 1).Reverse();
        Assert.Equal(Fx.D(6, 3), same.PostedDate);
    }
}

public class ReadOnlyTests
{
    [Fact]
    public void Explicit_read_only_blocks_edit_and_delete_unless_overridden()
    {
        var f = new Fx();
        var t = f.Book.Transfer(Fx.D(6, 1), "x", f.Bank, f.Food, 10);
        Fx.Throws(ErrorCode.InvalidArgument, () => t.SetReadOnly(""));
        t.SetReadOnly("Posted invoice");
        Assert.True(t.IsReadOnly);
        Assert.Equal("Posted invoice", t.EffectiveReadOnlyReason);
        var ex = Fx.Throws(ErrorCode.ReadOnly, () => t.BeginEdit());
        Assert.Contains("Posted invoice", ex.Message);
        Fx.Throws(ErrorCode.ReadOnly, () => t.Delete());

        t.BeginEdit(overrideReadOnly: true);
        t.Description = "forced";
        t.Commit();
        Assert.Equal("forced", t.Description);
        var commit = f.Book.Journal.Entries.Last(e => e.Kind == JournalKind.Commit);
        Assert.True(commit.OverrodeReadOnly);

        t.ClearReadOnly();
        Assert.False(t.IsReadOnly);
        t.Edit(x => x.Description = "normal");
        Assert.False(f.Book.Journal.Entries.Last(e => e.Kind == JournalKind.Commit).OverrodeReadOnly);
    }

    [Fact]
    public void Auto_read_only_by_age_uses_strict_threshold()
    {
        var f = new Fx(); // today 2026-06-15
        var old = f.Book.Transfer(Fx.D(5, 15), "old", f.Bank, f.Food, 10);
        var edge = f.Book.Transfer(Fx.D(5, 16), "edge", f.Bank, f.Food, 10);
        Assert.Null(f.Book.AutoReadOnlyThreshold());
        f.Book.AutoReadOnlyDays = 30;
        Assert.Equal(Fx.D(5, 16), f.Book.AutoReadOnlyThreshold());
        Assert.True(old.IsReadOnlyByPostedDate && old.IsReadOnly);
        Assert.False(edge.IsReadOnly);                       // exactly N days ago is still editable
        Assert.Contains("2026-05-16", old.EffectiveReadOnlyReason);
        Fx.Throws(ErrorCode.ReadOnly, () => old.BeginEdit());
        Fx.Throws(ErrorCode.ReadOnly, () => old.Void("no"));
        edge.Edit(x => x.Description = "fine");

        // cannot move a transaction, or create one, before the threshold
        edge.BeginEdit();
        edge.PostedDate = Fx.D(5, 1);
        Fx.Throws(ErrorCode.ReadOnly, () => edge.Commit());
        edge.Rollback();
        Fx.Throws(ErrorCode.ReadOnly, () => f.Book.Transfer(Fx.D(1, 1), "backdated", f.Bank, f.Food, 1));
        Assert.Equal(2, f.Book.Transactions.Count);

        // explicit override is possible and journaled
        var forced = f.Book.NewTransaction(f.Usd, Fx.D(1, 1), "backdated", overrideReadOnly: true);
        forced.AddSplit(f.Food, 1); forced.AddSplit(f.Bank, -1);
        forced.Commit();
        Assert.True(f.Book.Journal.Entries[^1].OverrodeReadOnly);

        // reconciling an old transaction is still allowed
        old.FindSplit(f.Bank)!.SetReconcileState(ReconcileState.Reconciled, Fx.D(6, 15));
        Assert.Equal(ReconcileState.Reconciled, old.FindSplit(f.Bank)!.ReconcileState);

        f.Clock.Advance(TimeSpan.FromDays(1));
        Assert.True(edge.IsReadOnly);
        f.Book.AutoReadOnlyDays = 0;
        Assert.False(old.IsReadOnly);
        Fx.Throws(ErrorCode.InvalidArgument, () => f.Book.AutoReadOnlyDays = 4000);
    }

    [Fact]
    public void Has_reconciled_splits_helper()
    {
        var f = new Fx();
        var t = f.Book.Transfer(Fx.D(6, 1), "x", f.Bank, f.Food, 10);
        Assert.False(t.HasReconciledSplits());
        t.FindSplit(f.Bank)!.SetReconcileState(ReconcileState.Cleared);
        Assert.False(t.HasReconciledSplits());
        t.FindSplit(f.Bank)!.SetReconcileState(ReconcileState.Reconciled);
        Assert.True(t.HasReconciledSplits());
        Assert.True(t.HasReconciledSplits(f.Bank));
        Assert.False(t.HasReconciledSplits(f.Food));
    }
}

public class BookClosingTests
{
    [Fact]
    public void Close_zeroes_income_and_expense_into_equity()
    {
        var f = new Fx();
        var retained = f.Book.CreateAccount("Retained Earnings", AccountType.Equity, parent: f.Equity);
        f.Book.Transfer(Fx.D(3, 1, 2025), "salary", f.Salary, f.Bank, 5000);
        f.Book.Transfer(Fx.D(4, 1, 2025), "food", f.Bank, f.Food, 1200);
        f.Book.Transfer(Fx.D(2, 1), "salary 2026", f.Salary, f.Bank, 700);   // after the closing date
        f.Book.CurrentUser = "carol";

        var closing = BookCloser.Close(f.Book, Fx.D(12, 31, 2025), "Closing Entries", retained, retained);

        Assert.Equal(2, closing.Count);
        Assert.All(closing, t =>
        {
            Assert.True(t.IsClosing);
            Assert.Equal(Fx.D(12, 31, 2025), t.PostedDate);
            Assert.Equal("Closing Entries", t.Description);
            Assert.Equal("carol", t.EnteredBy);
            Assert.Equal(f.Clock.Now, t.EnteredAt);
            Assert.True(t.IsBalanced);
        });
        Assert.True(f.Salary.GetBalanceAsOf(Fx.D(12, 31, 2025)).IsZero);
        Assert.True(f.Food.GetBalanceAsOf(Fx.D(12, 31, 2025)).IsZero);
        Assert.Equal(Fx.R(-3800), retained.Balance);                          // 5000 income - 1200 expense, credit balance
        Assert.Equal(Fx.R(-700), f.Salary.Balance);

        // no-closing balances still show the period's activity
        Assert.Equal(Fx.R(-5000), f.Salary.GetBalanceAsOf(Fx.D(12, 31, 2025), BalanceKind.NoClosing));
        Assert.Equal(Fx.R(-5700), f.Salary.NoClosingBalance);
        Assert.Equal(Fx.R(1200), f.Food.GetBalanceChange(Fx.D(1, 1, 2025), Fx.D(12, 31, 2025), BalanceKind.NoClosing));
        Assert.True(f.Food.GetBalanceChange(Fx.D(1, 1, 2025), Fx.D(12, 31, 2025)).IsZero);
        Assert.Empty(f.Expenses.Splits);                                      // zero-balance accounts get no split
        Assert.Contains(f.Book.Journal.Entries, e => e.Category == "book.closed" && e.User == "carol");

        // closing again finds nothing left to close
        Assert.Empty(BookCloser.Close(f.Book, Fx.D(12, 31, 2025), "again", retained, retained));
        Fx.Throws(ErrorCode.InvalidArgument, () => BookCloser.Close(f.Book, Fx.D(12, 31, 2025), "x", f.Bank, retained));
    }

    [Fact]
    public void Closing_sorts_after_ordinary_transactions_on_the_same_day()
    {
        var f = new Fx();
        f.Book.Transfer(Fx.D(3, 1, 2025), "salary", f.Salary, f.Bank, 5000);
        var closing = BookCloser.Close(f.Book, Fx.D(12, 31, 2025), "Closing", f.Equity, f.Equity).Single();
        var late = f.Book.Transfer(Fx.D(12, 31, 2025), "year-end bonus", f.Salary, f.Bank, 100);
        Assert.Equal(new[] { "salary", "year-end bonus", "Closing" }, f.Salary.Splits.Select(s => s.Transaction.Description));
        Assert.Same(closing, f.Book.Transactions[^1]);
        Assert.NotNull(late);
    }

    [Fact]
    public void Multiple_commodities_get_one_transaction_and_equity_child_each()
    {
        var f = new Fx();
        var eurBank = f.Book.CreateAccount("Euro Bank", AccountType.Bank, f.Eur, f.Assets);
        var eurIncome = f.Book.CreateAccount("Euro Income", AccountType.Income, f.Eur, f.Income);
        f.Book.Transfer(Fx.D(3, 1, 2025), "usd salary", f.Salary, f.Bank, 5000);
        f.Book.Post(Fx.D(3, 2, 2025), "eur salary", f.Eur, (eurBank, 300), (eurIncome, -300));
        f.Book.AutoReadOnlyDays = 30; // closing entries are system-dated in the past and must still post

        var closing = BookCloser.Close(f.Book, Fx.D(12, 31, 2025), "Closing", f.Equity, f.Equity);
        Assert.Equal(2, closing.Count);
        var usdChild = f.Equity.FindChild("USD")!;
        var eurChild = f.Equity.FindChild("EUR")!;
        Assert.Same(f.Eur, eurChild.Commodity);
        Assert.Equal(Fx.R(-300), eurChild.Balance);
        Assert.Equal(Fx.R(-5000), usdChild.Balance);
        Assert.Same(f.Eur, closing.Single(t => t.FindSplit(eurIncome) is not null).Currency);
        Assert.True(eurIncome.Balance.IsZero && f.Salary.Balance.IsZero);
    }
}
