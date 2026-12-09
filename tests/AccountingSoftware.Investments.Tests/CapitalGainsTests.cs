using AccountingSoftware.Core;

namespace AccountingSoftware.Investments.Tests;

public class CapitalGainsTests : InvestTestBase
{
    [Fact]
    public void gains_transaction_has_the_documented_shape()
    {
        var buy = RawTrade(D(1, 5), 100, 1000);
        var sell = RawTrade(D(3, 5), -40, 700);
        Lots.AssignLots(Stock);
        var lot = Lots.GetLot(buy)!;

        Assert.Equal(R(300), Lots.Gains.CalculateGain(sell));
        Assert.Null(Lots.Gains.CalculateGain(buy));
        var result = Lots.Gains.ComputeForSplit(sell);

        Assert.Equal(GainsOutcome.Created, result.Outcome);
        Assert.Equal(R(300), result.Gain);                       // 700 - 40% of 1000
        var txn = result.GainsTransaction!;
        Assert.Equal(CapitalGainsService.GainsDescription, txn.Description);
        Assert.Equal(D(3, 5), txn.PostedDate);
        Assert.Same(Usd, txn.Currency);
        Assert.Equal(2, txn.Splits.Count);
        Assert.True(Lots.Gains.IsGainsTransaction(txn));
        var lotSplit = txn.Splits.Single(s => ReferenceEquals(s.Account, Stock));
        Assert.True(lotSplit.Amount.IsZero);
        Assert.Equal(R(300), lotSplit.Value);
        Assert.Equal(lot.Id, lotSplit.LotId);
        Assert.True(Lots.Gains.IsGainsSplit(lotSplit));
        Assert.Same(sell, Lots.Gains.GetSourceSplit(lotSplit));
        Assert.Same(lotSplit, Lots.Gains.GetGainsSplit(sell));
        Assert.Equal(sell.Id, lotSplit.Slots.Get<Guid>(WellKnownSlots.InvestmentsGainsSourceSplitId));
        var incomeSplit = txn.Splits.Single(s => !ReferenceEquals(s.Account, Stock));
        Assert.Equal("Orphaned Gains-USD", incomeSplit.Account!.Name);
        Assert.Equal(AccountType.Income, incomeSplit.Account.Type);
        Assert.Equal(R(-300), incomeSplit.Value);
        Assert.Equal(R(-300), incomeSplit.Amount);
        Assert.Equal(R(300), Lots.Gains.GetRecordedGain(sell));
        Assert.Equal(R(300), Lots.Gains.GetRecordedGain(lotSplit));
        Assert.Equal(R(60), Stock.Balance);                      // units are untouched by the gains split
        Assert.Equal("alice", txn.EnteredBy);
    }

    [Fact]
    public void computation_is_idempotent_and_follows_edits()
    {
        RawTrade(D(1, 5), 100, 1000);
        var sell = RawTrade(D(3, 5), -40, 700);
        Lots.ScrubAccount(Stock);
        int count = Book.Transactions.Count;

        Assert.Equal(GainsOutcome.Unchanged, Lots.Gains.ComputeForSplit(sell).Outcome);
        var second = Lots.ScrubAccount(Stock);
        Assert.False(second.Changed);
        Assert.Equal(count, Book.Transactions.Count);

        // the sale is corrected: proceeds 800 on another day
        sell.Transaction.Edit(t =>
        {
            t.PostedDate = D(3, 9);
            sell.Value = -800;
            t.Splits.Single(s => ReferenceEquals(s.Account, Bank)).Value = 800;
            t.Splits.Single(s => ReferenceEquals(s.Account, Bank)).Amount = 800;
        });
        var result = Lots.Gains.ComputeForSplit(sell);
        Assert.Equal(GainsOutcome.Updated, result.Outcome);
        Assert.Equal(R(400), result.Gain);
        Assert.Equal(D(3, 9), result.GainsTransaction!.PostedDate);
        Assert.Equal(count, Book.Transactions.Count);
        Assert.Equal(R(400), RecordedGains(Stock));

        // sold at cost: the gains transaction goes away
        sell.Transaction.Edit(t =>
        {
            sell.Value = -400;
            var b = t.Splits.Single(s => ReferenceEquals(s.Account, Bank));
            b.Value = 400; b.Amount = 400;
        });
        Assert.Equal(GainsOutcome.Deleted, Lots.Gains.ComputeForSplit(sell).Outcome);
        Assert.Equal(count - 1, Book.Transactions.Count);
        Assert.Equal(GainsOutcome.Unchanged, Lots.Gains.ComputeForSplit(sell).Outcome);
    }

    [Fact]
    public void a_loss_is_a_negative_gain()
    {
        RawTrade(D(1, 5), 100, 1000);
        var sell = RawTrade(D(3, 5), -100, 900);
        Lots.ScrubAccount(Stock, gainsAccount: GainsIncome);
        Assert.Equal(R(-100), Lots.Gains.GetRecordedGain(sell));
        Assert.Equal(R(100), GainsIncome.Balance);              // a debit to income
    }

    [Fact]
    public void rounding_residue_ends_in_the_last_sale_and_the_closed_lot_balances()
    {
        var buy = RawTrade(D(1, 5), 3, 10);
        var s1 = RawTrade(D(2, 1), -1, 4);
        var s2 = RawTrade(D(2, 2), -1, 4);
        var s3 = RawTrade(D(2, 3), -1, 4);
        var report = Lots.ScrubAccount(Stock);
        var lot = Lots.GetLot(buy)!;
        Assert.True(Lots.IsClosed(lot));
        Assert.True(Lots.GetRemainingBasis(lot).IsZero);
        Assert.Null(Lots.CheckDoubleBalance(lot));
        Assert.Empty(report.Findings);
        Assert.Equal(R(0.67m), Lots.Gains.GetRecordedGain(s1));  // 4 - 3.33
        Assert.Equal(R(0.66m), Lots.Gains.GetRecordedGain(s2));  // 4 - 3.34 (6.67 / 2 rounded half-up)
        Assert.Equal(R(0.67m), Lots.Gains.GetRecordedGain(s3));  // 4 - 3.33
        Assert.Equal(R(2), RecordedGains(Stock));
    }

    [Fact]
    public void gains_account_is_stored_per_stock_account_and_currency()
    {
        Assert.Null(Lots.Gains.GetGainsAccount(Stock, Usd));
        Lots.Gains.SetGainsAccount(Stock, GainsIncome);
        Assert.Same(GainsIncome, Lots.Gains.GetGainsAccount(Stock, Usd));
        Assert.Same(GainsIncome, Lots.Gains.GetOrCreateGainsAccount(Stock, Usd));
        var eur = Book.Commodities.Currency("EUR");
        var orphan = Lots.Gains.GetOrCreateGainsAccount(Stock, eur);
        Assert.Equal("Orphaned Gains-EUR", orphan.Name);
        Assert.Same(eur, orphan.Commodity);
        Assert.Same(orphan, Lots.Gains.GetOrCreateGainsAccount(Stock, eur));
        Assert.Same(orphan, Lots.Gains.GetGainsAccount(Stock, eur));

        RawTrade(D(1, 5), 10, 100);
        var sell = RawTrade(D(2, 5), -10, 130);
        Lots.ScrubAccount(Stock);
        Assert.Equal(R(-30), GainsIncome.Balance);

        // an explicitly passed account in the wrong currency is ignored
        var eurIncome = Book.CreateAccount("EUR gains", AccountType.Income, eur);
        Assert.Equal(GainsOutcome.Unchanged, Lots.Gains.ComputeForSplit(sell, eurIncome).Outcome);
    }

    [Fact]
    public void deleting_the_sale_deletes_its_gains_transaction()
    {
        RawTrade(D(1, 5), 100, 1000);
        var sell = RawTrade(D(3, 5), -40, 700);
        Lots.ScrubAccount(Stock);
        Assert.Equal(R(300), RecordedGains(Stock));
        int count = Book.Transactions.Count;

        sell.Transaction.Delete();

        Assert.Equal(count - 2, Book.Transactions.Count);
        Assert.True(RecordedGains(Stock).IsZero);
        Assert.DoesNotContain(Book.Transactions, t => t.Description == CapitalGainsService.GainsDescription);
    }

    [Fact]
    public void removing_the_sale_split_in_an_edit_deletes_its_gains_transaction()
    {
        RawTrade(D(1, 5), 100, 1000);
        var sell = RawTrade(D(3, 5), -40, 700);
        Lots.ScrubAccount(Stock);
        sell.Transaction.Edit(t =>
        {
            t.RemoveSplit(sell);
            t.AddSplit(DivIncome, -700);
        });
        Assert.DoesNotContain(Book.Transactions, t => t.Description == CapitalGainsService.GainsDescription);
    }

    [Fact]
    public void user_edited_gains_transaction_is_left_alone()
    {
        RawTrade(D(1, 5), 100, 1000);
        var sell = RawTrade(D(3, 5), -40, 700);
        Lots.ScrubAccount(Stock);
        var txn = Lots.Gains.GetGainsTransaction(sell)!;
        txn.Edit(t =>
        {
            var incomeSplit = t.Splits.Single(s => !ReferenceEquals(s.Account, Stock));
            incomeSplit.Value = -250; incomeSplit.Amount = -250;
            t.AddSplit(Fees, -50);                                // the user split the gain over two accounts
        });
        sell.Transaction.Edit(t =>
        {
            sell.Value = -900;
            var b = t.Splits.Single(s => ReferenceEquals(s.Account, Bank));
            b.Value = 900; b.Amount = 900;
        });

        var result = Lots.Gains.ComputeForSplit(sell);

        Assert.Equal(GainsOutcome.UserEdited, result.Outcome);
        Assert.Equal(3, txn.Splits.Count);
        Assert.Equal(R(300), Lots.Gains.GetRecordedGain(sell));
    }

    [Fact]
    public void not_applicable_cases_do_nothing()
    {
        var buy = RawTrade(D(1, 5), 100, 1000);
        var free = RawTrade(D(1, 6), 10, 100);
        LotPolicies.Set(Stock, LotPolicyKind.Manual);
        var lot = Lots.CreateLot(Stock);
        Lots.AddSplit(lot, buy);
        int count = Book.Transactions.Count;
        Assert.Equal(GainsOutcome.NotApplicable, Lots.Gains.ComputeForSplit(buy).Outcome);     // opening split
        Assert.Equal(GainsOutcome.NotApplicable, Lots.Gains.ComputeForSplit(free).Outcome);    // not in a lot
        Lots.AddSplit(lot, free);
        Assert.Equal(GainsOutcome.NotApplicable, Lots.Gains.ComputeForSplit(free).Outcome);    // enlarges the lot
        Assert.Equal(count, Book.Transactions.Count);
        Assert.Empty(Lots.Gains.ComputeForLot(lot));
    }

    [Fact]
    public void lot_too_thin_is_reported()
    {
        LotPolicies.Set(Stock, LotPolicyKind.Manual);
        var buy = RawTrade(D(1, 5), 10, 100);
        var sell = RawTrade(D(2, 5), -15, 300);
        var lot = Lots.CreateLot(Stock);
        Lots.AddSplit(lot, buy);
        Lots.AddSplit(lot, sell);
        Assert.Equal(GainsOutcome.LotTooThin, Lots.Gains.ComputeForSplit(sell).Outcome);
        Lots.AddSplit(lot, RawTrade(D(3, 5), 10, 110));           // the lot ends positive, so it is not reset as over-full
        var report = Lots.ScrubLot(lot);
        Assert.Contains(report.Findings, f => f.Kind == LotFindingKind.LotTooThin);
    }

    [Fact]
    public void double_balance_problem_is_reported_not_repaired()
    {
        LotPolicies.Set(Stock, LotPolicyKind.Manual);
        var buy = RawTrade(D(1, 5), 10, 100);
        var sell = RawTrade(D(2, 5), -10, 150);
        var lot = Lots.CreateLot(Stock);
        Lots.AddSplit(lot, buy);
        Lots.AddSplit(lot, sell);
        var finding = Lots.CheckDoubleBalance(lot);               // no gains recorded yet: -50 left over
        Assert.NotNull(finding);
        Assert.Equal(LotFindingKind.DoubleBalance, finding!.Kind);
        Lots.Gains.ComputeForLot(lot);
        Assert.Null(Lots.CheckDoubleBalance(lot));
    }

    [Fact]
    public void what_if_gain_is_zero_when_preconditions_fail()
    {
        LotPolicies.Set(Stock, LotPolicyKind.Manual);
        var buy = RawTrade(D(2, 5), 10, 100);
        var early = RawTrade(D(1, 5), -5, 80);                    // before the lot was opened
        var big = RawTrade(D(3, 5), -50, 900);                    // more than the lot holds
        var ok = RawTrade(D(3, 6), -5, 80);
        var lot = Lots.CreateLot(Stock);
        var empty = Lots.CreateLot(Stock);
        Lots.AddSplit(lot, buy);
        Assert.True(Lots.Gains.WhatIfGain(early, lot).IsZero);
        Assert.True(Lots.Gains.WhatIfGain(big, lot).IsZero);
        Assert.True(Lots.Gains.WhatIfGain(ok, empty).IsZero);
        Assert.True(Lots.Gains.WhatIfGain(buy, lot).IsZero);      // already in a lot
        Assert.Equal(R(30), Lots.Gains.WhatIfGain(ok, lot));
    }

    [Fact]
    public void gains_in_a_locked_period_need_the_override()
    {
        RawTrade(D(1, 5), 100, 1000);
        var sell = RawTrade(D(2, 5), -100, 1500);
        Book.AutoReadOnlyDays = 30;                               // today is 2026-06-15: February is locked
        var report = Lots.ScrubAccount(Stock);
        Assert.Contains(report.Findings, f => f.Kind == LotFindingKind.GainsFailed);
        Assert.True(RecordedGains(Stock).IsZero);

        Lots.OverrideReadOnly = true;
        Lots.ScrubAccount(Stock);
        Assert.Equal(R(500), Lots.Gains.GetRecordedGain(sell));
    }
}
