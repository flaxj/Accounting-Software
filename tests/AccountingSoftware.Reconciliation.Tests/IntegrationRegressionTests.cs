using AccountingSoftware.Core;
using static AccountingSoftware.Reconciliation.Tests.Fixture;

namespace AccountingSoftware.Reconciliation.Tests;

/// <summary>Regressions for engine defects found by the interactive UI tests.</summary>
public class IntegrationRegressionTests
{
    [Fact]
    public void Resuming_a_postponed_reconciliation_restores_the_marks_dated_after_the_statement_date()
    {
        var f = new Fixture();
        var inPeriod = f.Deposit(D(2026, 5, 2), "1000");
        var unmarked = f.Spend(D(2026, 5, 5), "40");
        var late = f.Spend(D(2026, 6, 3), "25");                    // on the statement although dated after it
        var lateOther = f.Spend(D(2026, 6, 10), "5");
        lateOther.SetReconcileState(ReconcileState.Cleared);        // cleared elsewhere, never marked in the session
        var svc = new ReconciliationService(f.Book);

        var first = svc.Begin(f.Bank, D(2026, 5, 31), R("975"));
        svc.Toggle(first, inPeriod.Id);
        svc.Toggle(first, late.Id);
        Assert.True(svc.GetTotals(first).IsBalanced);
        svc.Postpone(first);

        var resumed = svc.Begin(f.Bank, D(2026, 5, 31), R("975"));
        Assert.True(resumed.FindRow(inPeriod.Id)!.Marked);
        Assert.True(resumed.FindRow(late.Id)!.Marked);              // was lost before
        Assert.False(resumed.FindRow(unmarked.Id)!.Marked);
        Assert.False(resumed.FindRow(lateOther.Id)!.Marked);        // cleared after the statement date, not part of the postponed session
        Assert.True(svc.GetTotals(resumed).IsBalanced);
        Assert.False(resumed.HasChanges);

        // a session for another statement date does not take the late mark over
        var other = svc.Begin(f.Bank, D(2026, 5, 30), R("975"));
        Assert.False(other.FindRow(late.Id)!.Marked);

        // finishing the resumed session reconciles exactly what was marked
        svc.Finish(resumed);
        Assert.Equal(ReconcileState.Reconciled, late.ReconcileState);
        Assert.Equal(ReconcileState.Cleared, lateOther.ReconcileState);
    }

    [Fact]
    public void The_kernel_read_only_override_does_not_lift_the_period_lock_and_the_veto_can_be_asked_for_in_advance()
    {
        var f = new Fixture();
        var txn = f.Deposit(D(2026, 5, 2), "1000").Transaction;
        var open = f.Deposit(D(2026, 6, 2), "10").Transaction;
        PeriodLock.SetLockDate(f.Book, D(2026, 5, 31));

        Assert.Contains("closed through 2026-05-31", Assert.Single(f.Book.GetDeleteVetoes(txn)));
        Assert.Empty(f.Book.GetDeleteVetoes(open));
        var ex = Assert.Throws<AccountingException>(() => txn.Delete(overrideReadOnly: true));
        Assert.Equal(ErrorCode.Vetoed, ex.Code);
        Assert.False(txn.IsDeleted);                                // asking and being refused changed nothing

        using (PeriodLock.Override(f.Book, "correction"))
        {
            Assert.Empty(f.Book.GetDeleteVetoes(txn));
            txn.Delete();
        }
        Assert.True(txn.IsDeleted);
    }
}
