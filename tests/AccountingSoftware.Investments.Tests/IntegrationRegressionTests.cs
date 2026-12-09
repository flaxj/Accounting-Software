using AccountingSoftware.Core;

namespace AccountingSoftware.Investments.Tests;

/// <summary>Regressions for engine defects found by the interactive UI tests.</summary>
public class IntegrationRegressionTests : InvestTestBase
{
    [Fact]
    public void selling_more_shares_than_held_is_refused_and_nothing_is_posted()
    {
        Trades.Buy(Stock, Bank, D(1, 5), 100, 10);
        int before = Book.Transactions.Count;

        var ex = Assert.Throws<AccountingException>(() => Trades.Sell(Stock, Bank, D(1, 6), 150, 10, gainsAccount: GainsIncome));

        Assert.Contains("Cannot sell more shares than are held on 2026-01-06 (100.0000)", ex.Message);
        Assert.Equal(before, Book.Transactions.Count);
        Assert.Equal(R(100), Stock.Balance);

        var messages = Trades.Validate(new StockTransactionRequest
        {
            Kind = StockTransactionKind.Sell, StockAccount = Stock, Date = D(1, 6), Shares = 100.0001m, StockValue = 1000,
            CashAccount = Bank, CashValue = 1000, CapitalGainsAccount = GainsIncome,
        });
        Assert.Contains(messages, m => m.IsError && m.Text.StartsWith("Cannot sell more shares"));
    }

    [Fact]
    public void selling_exactly_the_holding_is_allowed_and_the_holding_is_measured_on_the_trade_date()
    {
        Trades.Buy(Stock, Bank, D(1, 5), 100, 10);
        Trades.Buy(Stock, Bank, D(2, 5), 50, 10);

        // only 100 were held on 20 January, although 150 are held today
        Assert.Throws<AccountingException>(() => Trades.Sell(Stock, Bank, D(1, 20), 120, 12, gainsAccount: GainsIncome));
        Trades.Sell(Stock, Bank, D(2, 6), 150, 12, gainsAccount: GainsIncome);
        Assert.True(Stock.Balance.IsZero);
    }

    [Fact]
    public void buying_back_more_than_the_short_position_is_refused_and_the_kind_check_switch_still_allows_it()
    {
        Trades.Sell(Stock, Bank, D(1, 5), 50, 10);                       // flat: opens a short position
        Assert.Equal(R(-50), Stock.Balance);

        StockTransactionRequest Cover(bool skipKindCheck) => new()
        {
            Kind = StockTransactionKind.BuyToCoverShort, StockAccount = Stock, Date = D(1, 6), Shares = 80, StockValue = 800,
            CashAccount = Bank, CashValue = 800, CapitalGainsAccount = GainsIncome, SkipKindCheck = skipKindCheck,
        };
        Assert.Contains(Trades.Validate(Cover(false)), m => m.IsError && m.Text.StartsWith("Cannot buy back more shares than are sold short"));
        Assert.DoesNotContain(Trades.Validate(Cover(true)), m => m.IsError);
    }

    [Fact]
    public void deleting_a_lot_whose_gain_another_module_locks_is_refused_before_anything_changes()
    {
        Trades.Buy(Stock, Bank, D(1, 5), 100, 10);
        var sale = Trades.Sell(Stock, Bank, D(2, 5), 40, 15, gainsAccount: GainsIncome);
        var lot = Lots.GetLots(Stock).Single();
        var members = Lots.GetSplits(lot).Select(s => s.Id).ToList();
        var gains = sale.GainsTransactions.Single(t => !ReferenceEquals(t, sale.Transaction));
        Assert.Equal(R(-200), GainsIncome.Balance);

        // what the Reconciliation module's period lock does: veto the deletion of transactions in the closed period
        void Lock(object? sender, TransactionChangingEventArgs e) { if (e.Transaction.PostedDate <= D(3, 1)) e.Veto("The accounting period is closed through 2026-03-01"); }
        Book.TransactionDeleting += Lock;

        Assert.Equal(new[] { "The accounting period is closed through 2026-03-01" }, Book.GetDeleteVetoes(gains));
        foreach (bool overrideReadOnly in new[] { false, true })
        {
            Lots.OverrideReadOnly = overrideReadOnly;                   // the kernel override does not lift a module veto
            var ex = Assert.Throws<AccountingException>(() => Lots.DeleteLot(lot));
            Assert.Equal(ErrorCode.Vetoed, ex.Code);
            Assert.Contains("closed through 2026-03-01", ex.Message);
            Assert.Equal(members, Lots.GetSplits(lot).Select(s => s.Id).ToList());      // nobody left the lot
            Assert.False(gains.IsDeleted);
            Assert.Equal(R(-200), GainsIncome.Balance);
            var first = Book.FindSplit(members[0])!;
            var removal = Assert.Throws<AccountingException>(() => Lots.RemoveSplit(Lots.GetSplits(lot).First(s => s.Amount.IsNegative)));
            Assert.Equal(ErrorCode.Vetoed, removal.Code);
            Assert.Equal(lot.Id, first.LotId);
        }

        Book.TransactionDeleting -= Lock;                               // the caller lifted the lock (PeriodLock.Override)
        Assert.Empty(Book.GetDeleteVetoes(gains));
        Lots.OverrideReadOnly = false;
        Lots.DeleteLot(lot);
        Assert.True(gains.IsDeleted);
        Assert.Empty(Lots.GetLots(Stock));
        Assert.True(GainsIncome.Balance.IsZero);
    }
}
