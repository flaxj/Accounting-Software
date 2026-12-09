using AccountingSoftware.Core;
using static AccountingSoftware.Reconciliation.Tests.Fixture;

namespace AccountingSoftware.Reconciliation.Tests;

public class AutoClearTests
{
    [Fact]
    public void Finds_the_unique_subset_that_reaches_the_target()
    {
        var f = new Fixture();
        var a = f.Deposit(D(2026, 5, 1), "100");
        var b = f.Spend(D(2026, 5, 2), "30");
        f.Spend(D(2026, 5, 3), "12");
        f.Spend(D(2026, 5, 4), "7");

        var r = AutoClear.FindSplits(f.Bank, R("70"));

        Assert.Equal(AutoClearError.None, r.Error);
        Assert.Equal(new[] { a.Id, b.Id }, r.Splits.Select(s => s.Id).ToArray());
        Assert.Equal("", r.Message);

        Assert.Equal(2, AutoClear.Apply(r.Splits));
        Assert.Equal(R("70"), f.Bank.ClearedBalance);
        Assert.Equal(0, AutoClear.Apply(r.Splits));
    }

    [Fact]
    public void Already_cleared_reconciled_and_voided_splits_count_towards_the_current_balance()
    {
        var f = new Fixture();
        f.Deposit(D(2026, 5, 1), "100").SetReconcileState(ReconcileState.Reconciled, D(2026, 5, 1));
        f.Spend(D(2026, 5, 2), "30").SetReconcileState(ReconcileState.Cleared);
        var c = f.Spend(D(2026, 5, 3), "12");
        f.Spend(D(2026, 5, 4), "7");

        var r = AutoClear.FindSplits(f.Bank, R("58"));

        Assert.True(r.Success);
        Assert.Equal(c.Id, Assert.Single(r.Splits).Id);
    }

    [Fact]
    public void Reports_when_the_account_is_already_at_the_balance()
    {
        var f = new Fixture();
        f.Deposit(D(2026, 5, 1), "100").SetReconcileState(ReconcileState.Cleared);
        f.Spend(D(2026, 5, 2), "30");

        var r = AutoClear.FindSplits(f.Bank, R("100"));

        Assert.Equal(AutoClearError.AlreadyAtBalance, r.Error);
        Assert.Equal("Account is already at Auto-Clear Balance.", r.Message);
        Assert.Empty(r.Splits);
    }

    [Fact]
    public void Ambiguity_is_an_error_not_a_pick()
    {
        var f = new Fixture();
        f.Spend(D(2026, 5, 2), "10");
        f.Spend(D(2026, 5, 3), "10");

        var r = AutoClear.FindSplits(f.Bank, R("-10"));

        Assert.Equal(AutoClearError.Ambiguous, r.Error);
        Assert.Equal("Cannot uniquely clear splits. Found multiple possibilities.", r.Message);
    }

    [Fact]
    public void Unreachable_target_is_reported()
    {
        var f = new Fixture();
        f.Spend(D(2026, 5, 2), "10");
        f.Spend(D(2026, 5, 3), "20");

        Assert.Equal(AutoClearError.Unreachable, AutoClear.FindSplits(f.Bank, R("-15")).Error);
        Assert.Equal(AutoClearError.Unreachable, AutoClear.FindSplits(f.Bank, R("5")).Error);
        Assert.Equal("The selected amount cannot be cleared.", AutoClear.FindSplits(f.Bank, R("5")).Message);
    }

    [Fact]
    public void End_date_bounds_the_candidates()
    {
        var f = new Fixture();
        f.Spend(D(2026, 5, 2), "10");
        var late = f.Spend(D(2026, 6, 2), "20");

        Assert.Equal(AutoClearError.Unreachable, AutoClear.FindSplits(f.Bank, R("-20"), D(2026, 5, 31)).Error);
        Assert.Equal(late.Id, Assert.Single(AutoClear.FindSplits(f.Bank, R("-20")).Splits).Id);
    }

    [Fact]
    public void Zero_amount_splits_are_ignored()
    {
        var f = new Fixture();
        var t = f.Book.NewTransaction(null, D(2026, 5, 1), "memo only");
        t.AddSplit(f.Bank, R("0"));
        t.AddSplit(f.Food, R("0"));
        t.Commit();
        var a = f.Spend(D(2026, 5, 2), "10");

        var r = AutoClear.FindSplits(f.Bank, R("-10"));

        Assert.True(r.Success);
        Assert.Equal(a.Id, Assert.Single(r.Splits).Id);
    }

    [Fact]
    public void Node_budget_produces_a_timeout()
    {
        var f = new Fixture();
        // 24 amounts whose subsets are all distinct; the target is not reachable, so the search must exhaust or time out
        for (int i = 0; i < 24; i++) f.Spend(D(2026, 5, 1), (3 * (1L << i) + 1).ToString());

        var r = AutoClear.FindSplits(f.Bank, R("-2"), null, new AutoClearOptions { MaxNodes = 5 });

        Assert.Equal(AutoClearError.Timeout, r.Error);
        Assert.Equal("Auto-clear exceeds allocated time", r.Message);
    }

    [Fact]
    public void Handles_mixed_signs_and_many_candidates()
    {
        var f = new Fixture();
        var ids = new List<Guid>();
        ids.Add(f.Deposit(D(2026, 5, 1), "1024.00").Id);
        for (int i = 0; i < 9; i++) f.Spend(D(2026, 5, 2), (1 << i).ToString());     // 1,2,4,...,256
        // target: +1024 -1 -4 -64 = 955
        var r = AutoClear.FindSplits(f.Bank, R("955"));
        Assert.True(r.Success);
        Assert.Equal(4, r.Splits.Count);
        Assert.Equal(R("955"), r.Splits.Aggregate(Rational.Zero, (a, s) => a + s.Amount));
    }

    [Fact]
    public void Sub_accounts_can_take_part()
    {
        var f = new Fixture();
        var sub = f.Book.CreateAccount("Sub", AccountType.Bank, parent: f.Bank);
        f.Deposit(D(2026, 5, 1), "100");
        var s = f.Post(D(2026, 5, 3), "to sub", sub, f.Salary, "25");

        Assert.Equal(AutoClearError.Unreachable, AutoClear.FindSplits(f.Bank, R("25")).Error);
        var r = AutoClear.FindSplits(f.Bank, R("25"), includeDescendants: true);
        Assert.Equal(s.Id, Assert.Single(r.Splits).Id);
    }
}
