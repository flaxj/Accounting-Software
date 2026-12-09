using AccountingSoftware.Core;

namespace AccountingSoftware.Investments.Tests;

/// <summary>Regression tests for the findings of the independent review.</summary>
public class ReviewRegressionTests : InvestTestBase
{
    private readonly PortfolioService _portfolio;

    public ReviewRegressionTests() => _portfolio = new PortfolioService(Book);

    private int GainsTransactionCount() => Book.Transactions.Count(t => Lots.Gains.IsGainsTransaction(t));

    private StockTransactionResult ManualSale(DateOnly date, Rational shares, Rational proceeds, Rational gain) =>
        Trades.Create(new StockTransactionRequest
        {
            Kind = StockTransactionKind.Sell, StockAccount = Stock, Date = date, Shares = shares, StockValue = proceeds,
            CashAccount = Bank, CashValue = proceeds, CapitalGainsAccount = GainsIncome, CapitalGainsValue = gain,
        });

    // ------------------------------------------------------------------ 1: hand-entered gain and the lot basis

    [Fact]
    public void hand_entered_gain_is_placed_in_the_lot_so_a_later_automatic_sale_is_right()
    {
        var buy = Trades.Buy(Stock, Bank, D(1, 5), 100, 10);
        var lot = Lots.GetLot(buy.Transaction.FindSplit(Stock)!)!;

        var manual = ManualSale(D(3, 5), 40, 600, 200);
        var piece = manual.Transaction.Splits.Single(s => ReferenceEquals(s.Account, Stock) && !s.Amount.IsZero);
        var balancing = manual.Transaction.Splits.Single(s => ReferenceEquals(s.Account, Stock) && s.Amount.IsZero);
        Assert.Empty(manual.Warnings);
        Assert.Equal(lot.Id, balancing.LotId);
        Assert.True(Lots.Gains.IsManualGainsSplit(balancing));
        Assert.Same(piece, Lots.Gains.GetManualGainsSource(balancing));
        Assert.False(Lots.Gains.IsGainsSplit(balancing));
        Assert.Equal(R(200), Lots.Gains.GetRecordedGain(piece));
        Assert.Equal(R(600), Lots.GetRemainingBasis(lot));                // 60 units at 10, not 1000 - 600
        var info = Lots.Describe(lot);
        Assert.Equal(R(600), info.RemainingBasis);
        Assert.Equal(R(200), info.RealizedGain);

        var auto = Trades.Sell(Stock, Bank, D(4, 5), 60, 15, gainsAccount: GainsIncome);
        Assert.Equal(R(300), auto.RealizedGain);                          // 900 - 600 (was 500 before the fix)
        Assert.Equal(R(-500), GainsIncome.Balance);
        Assert.True(Lots.IsClosed(lot));
        Assert.True(Lots.GetRemainingBasis(lot).IsZero);
        Assert.Null(Lots.CheckDoubleBalance(lot));

        var report = Lots.ScrubAccount(Stock);
        Assert.False(report.Changed);
        Assert.Empty(report.Findings);

        var row = Assert.Single(_portfolio.InvestmentLots(new InvestmentLotsOptions { To = D(6, 1) }).Rows);
        Assert.Equal(R(500), row.RecordedGain);
        Assert.Equal(R(500), row.ComputedGainToDate);
        Assert.Empty(row.Warnings);
    }

    [Fact]
    public void hand_entered_gain_is_divided_with_a_sale_that_spans_lots()
    {
        var b1 = Trades.Buy(Stock, Bank, D(1, 5), 100, 10).Transaction.FindSplit(Stock)!;
        var b2 = Trades.Buy(Stock, Bank, D(2, 5), 100, 20).Transaction.FindSplit(Stock)!;
        var lot1 = Lots.GetLot(b1)!;
        var lot2 = Lots.GetLot(b2)!;

        var sale = ManualSale(D(3, 5), 150, 4500, 2500).Transaction;

        Assert.True(sale.IsBalanced);
        var pieces = sale.Splits.Where(s => ReferenceEquals(s.Account, Stock) && !s.Amount.IsZero).ToList();
        var balancing = sale.Splits.Where(s => ReferenceEquals(s.Account, Stock) && s.Amount.IsZero).ToList();
        Assert.Equal(2, pieces.Count);
        Assert.Equal(2, balancing.Count);
        Assert.Equal(R(2500), balancing.Aggregate(Rational.Zero, (a, s) => a + s.Value));
        foreach (var p in pieces)
        {
            var b = balancing.Single(x => Lots.Gains.GetManualGainsSource(x) == p);
            Assert.NotNull(p.LotId);
            Assert.Equal(p.LotId, b.LotId);
            Assert.Equal((R(2500) * p.Amount / R(-150)).ConvertTo(100, RoundingMode.HalfUp), b.Value);
        }
        Assert.Equal(R(-2500), GainsIncome.Balance);
        // both lots together carry exactly the cost of the 50 units left
        Assert.Equal(R(1000), Lots.GetRemainingBasis(lot1) + Lots.GetRemainingBasis(lot2));

        // taking a piece out of its lot releases its balancing split, putting it back restores it
        var second = pieces.Single(p => p.LotId == lot2.Id);
        var secondBalancing = balancing.Single(x => Lots.Gains.GetManualGainsSource(x) == second);
        Lots.RemoveSplit(second);
        Assert.Null(secondBalancing.LotId);
        Assert.Equal(R(2000), Lots.GetRemainingBasis(lot2));
        Lots.AddSplit(lot2, second);
        Assert.Equal(lot2.Id, secondBalancing.LotId);
        Assert.False(Lots.ScrubAccount(Stock).Changed);
    }

    [Fact]
    public void hand_entered_gain_survives_save_and_load()
    {
        Trades.Buy(Stock, Bank, D(1, 5), 100, 10);
        ManualSale(D(3, 5), 40, 600, 200);

        var loaded = BookSerializer.Deserialize(BookSerializer.Serialize(Book), Clock);
        var stock = loaded.FindAccount(Stock.Id)!;
        var lots = new LotService(loaded);
        var lot = Assert.Single(lots.GetLots(stock));
        Assert.Equal(R(600), lots.GetRemainingBasis(lot));
        Assert.Contains(lots.GetSplits(lot), s => lots.Gains.IsManualGainsSplit(s) && s.Value == R(200));
    }

    // ------------------------------------------------------------------ 2: void / unvoid

    [Fact]
    public void voiding_a_sale_removes_its_gain_and_unvoiding_restores_it()
    {
        var buy = Trades.Buy(Stock, Bank, D(1, 5), 100, 10).Transaction.FindSplit(Stock)!;
        var lot = Lots.GetLot(buy)!;
        var sale = Trades.Sell(Stock, Bank, D(3, 5), 40, 15, gainsAccount: GainsIncome);
        Assert.Equal(R(200), sale.RealizedGain);
        Assert.Equal(1, GainsTransactionCount());

        sale.Transaction.Void("entered twice");

        Assert.Equal(0, GainsTransactionCount());
        Assert.True(GainsIncome.Balance.IsZero);
        Assert.Equal(R(1000), Lots.GetRemainingBasis(lot));
        Assert.Equal(R(100), Lots.GetBalance(lot));
        Assert.False(Lots.ScrubAccount(Stock).Changed);

        // a later sale starts from the full basis again
        var later = Trades.Sell(Stock, Bank, D(4, 5), 50, 15, gainsAccount: GainsIncome);
        Assert.Equal(R(250), later.RealizedGain);
        later.Transaction.Delete();
        Assert.Equal(0, GainsTransactionCount());

        sale.Transaction.Unvoid();

        Assert.Equal(1, GainsTransactionCount());
        Assert.Equal(R(-200), GainsIncome.Balance);                       // same income account as before
        Assert.Equal(R(600), Lots.GetRemainingBasis(lot));
        Assert.False(Lots.ScrubAccount(Stock).Changed);
    }

    // ------------------------------------------------------------------ 3: source leaves the lot outside LotService

    [Fact]
    public void gain_is_removed_when_the_sale_split_changes_account()
    {
        var other = Book.CreateAccount("ACME other broker", AccountType.Stock, Acme, Broker);
        var buy = Trades.Buy(Stock, Bank, D(1, 5), 100, 10).Transaction.FindSplit(Stock)!;
        var lot = Lots.GetLot(buy)!;
        var sale = Trades.Sell(Stock, Bank, D(3, 5), 40, 15, gainsAccount: GainsIncome).Transaction;
        var sell = sale.FindSplit(Stock)!;
        Assert.Equal(R(-200), GainsIncome.Balance);

        sale.Edit(_ => sell.Account = other);

        Assert.Null(sell.LotId);
        Assert.Equal(0, GainsTransactionCount());
        Assert.True(GainsIncome.Balance.IsZero);
        Assert.Equal(R(1000), Lots.GetRemainingBasis(lot));
        Assert.True(Lots.Gains.GetRecordedGain(sell).IsZero);
    }

    [Fact]
    public void gain_is_removed_when_the_kernel_lot_link_is_cleared_directly()
    {
        var buy = Trades.Buy(Stock, Bank, D(1, 5), 100, 10).Transaction.FindSplit(Stock)!;
        var lot = Lots.GetLot(buy)!;
        var sell = Trades.Sell(Stock, Bank, D(3, 5), 40, 15, gainsAccount: GainsIncome).Transaction.FindSplit(Stock)!;

        sell.SetLot(null);                                                // not through LotService.RemoveSplit

        Assert.Equal(0, GainsTransactionCount());
        Assert.Equal(R(1000), Lots.GetRemainingBasis(lot));

        var report = Lots.ScrubAccount(Stock);                            // matches the sale again
        Assert.True(report.Changed);
        Assert.Equal(1, GainsTransactionCount());
        Assert.Equal(R(200), Lots.Gains.GetRecordedGain(sell));
    }

    [Fact]
    public void scrub_removes_a_gains_split_whose_source_no_longer_points_to_it()
    {
        Trades.Buy(Stock, Bank, D(1, 5), 100, 10);
        var sell = Trades.Sell(Stock, Bank, D(3, 5), 40, 15, gainsAccount: GainsIncome).Transaction.FindSplit(Stock)!;
        sell.Slots.Remove(InvestmentSlots.GainsSplitId);                  // broken link: the old gains split is stale

        var report = Lots.ScrubAccount(Stock, gainsAccount: GainsIncome);

        Assert.True(report.Changed);
        Assert.Equal(1, GainsTransactionCount());                         // not two
        Assert.Equal(R(-200), GainsIncome.Balance);
        Assert.Equal(R(200), Lots.Gains.GetRecordedGain(sell));
        Assert.Equal(R(600), Lots.GetRemainingBasis(Lots.GetLot(sell)!));
        Assert.False(Lots.ScrubAccount(Stock).Changed);
    }

    // ------------------------------------------------------------------ 4: read-only is not bypassed

    [Fact]
    public void remove_split_in_a_locked_period_needs_the_override()
    {
        Trades.Buy(Stock, Bank, D(1, 5), 100, 10);
        var sell = Trades.Sell(Stock, Bank, D(2, 5), 40, 15, gainsAccount: GainsIncome).Transaction.FindSplit(Stock)!;
        var lot = Lots.GetLot(sell)!;
        Book.AutoReadOnlyDays = 30;                                       // today is 2026-06-15: February is locked

        var e = Assert.Throws<AccountingException>(() => Lots.RemoveSplit(sell));
        Assert.Equal(ErrorCode.ReadOnly, e.Code);
        Assert.Equal(lot.Id, sell.LotId);
        Assert.Equal(1, GainsTransactionCount());
        Assert.Equal(R(200), Lots.Gains.GetRecordedGain(sell));
        Assert.Equal(ErrorCode.ReadOnly, Assert.Throws<AccountingException>(() => Lots.DeleteLot(lot)).Code);
        Assert.Equal(R(-200), GainsIncome.Balance);

        Lots.OverrideReadOnly = true;
        Assert.True(Lots.RemoveSplit(sell));
        Assert.Null(sell.LotId);
        Assert.Equal(0, GainsTransactionCount());
    }

    [Fact]
    public void scrub_does_not_delete_a_read_only_gains_transaction_without_the_override()
    {
        Trades.Buy(Stock, Bank, D(1, 5), 100, 10);
        var sale = Trades.Sell(Stock, Bank, D(3, 5), 40, 15, gainsAccount: GainsIncome);
        var sell = sale.Transaction.FindSplit(Stock)!;
        var gainsTxn = Assert.Single(sale.GainsTransactions);
        gainsTxn.SetReadOnly("period closed");
        // the sale is corrected to its cost: the gain would become zero and the gains transaction be deleted
        sale.Transaction.Edit(t =>
        {
            sell.Value = R(-400);
            t.FindSplit(Bank)!.Value = R(400);
            t.FindSplit(Bank)!.Amount = R(400);
        });

        var report = Lots.ScrubAccount(Stock);

        Assert.Contains(report.Findings, f => f.Kind == LotFindingKind.GainsFailed);
        Assert.False(gainsTxn.IsDeleted);
        Assert.Equal(R(-200), GainsIncome.Balance);
        Assert.Equal(R(200), Lots.Gains.GetRecordedGain(sell));

        Lots.OverrideReadOnly = true;
        Lots.ScrubAccount(Stock);
        Assert.True(gainsTxn.IsDeleted);
        Assert.True(GainsIncome.Balance.IsZero);
    }

    [Fact]
    public void refused_merge_of_sub_splits_leaves_the_recorded_gains_alone()
    {
        RawTrade(D(1, 5), 100, 1000);
        // one sale posted as two pieces that are peers of each other, both in the same lot
        var txn = Book.NewTransaction(Usd, D(2, 5), "sell");
        var a = txn.AddSplit(Stock, R(-60), R(-900));
        var b = txn.AddSplit(Stock, R(-40), R(-600));
        txn.AddSplit(Bank, R(1500));
        txn.Commit();
        Lots.AssignLots(Stock);
        Assert.Equal(a.LotId, b.LotId);
        var lot = Lots.GetLot(a)!;
        Lots.Gains.ComputeForLot(lot, GainsIncome);
        Assert.Equal(2, GainsTransactionCount());
        a.Slots.Set(InvestmentSlots.LotSplitPeers, new List<Guid> { b.Id });
        b.Slots.Set(InvestmentSlots.LotSplitPeers, new List<Guid> { a.Id });
        Book.AutoReadOnlyDays = 30;                                       // February is locked

        var report = Lots.ScrubAccount(Stock, gainsAccount: GainsIncome);

        Assert.Contains(report.Findings, f => f.Kind == LotFindingKind.SplitNotDivisible);
        Assert.Equal(2, GainsTransactionCount());                         // were deleted (and not re-creatable) before the fix
        Assert.Equal(R(-500), GainsIncome.Balance);
        Assert.Equal(3, txn.Splits.Count);

        Lots.OverrideReadOnly = true;
        report = Lots.ScrubAccount(Stock, gainsAccount: GainsIncome);
        Assert.Equal(1, report.SplitsMerged);
        Assert.Equal(2, txn.Splits.Count);
        Assert.Equal(1, GainsTransactionCount());
        Assert.Equal(R(-500), GainsIncome.Balance);
    }

    // ------------------------------------------------------------------ 5: report date before a later stock split

    [Fact]
    public void reports_dated_before_a_stock_split_use_pre_split_units()
    {
        var buy = RawTrade(D(1, 5), 100, 1000);
        Lots.AssignLots(Stock);
        var lot = Lots.GetLot(buy)!;
        RawStockSplit(D(5, 1), 100);                                      // 2 for 1

        // no database price: the price comes from the purchase
        var march = Assert.Single(_portfolio.Portfolio(new PortfolioOptions { Date = D(3, 1) }).Rows);
        Assert.Equal(R(100), march.Units);
        Assert.Equal(R(10), march.Price);
        Assert.Equal(R(1000), march.Value);
        Assert.Equal(PriceOrigin.Transaction, march.PriceOrigin);
        var june = Assert.Single(_portfolio.Portfolio(new PortfolioOptions { Date = D(6, 1) }).Rows);
        Assert.Equal(R(200), june.Units);
        Assert.Equal(R(5), june.Price);
        Assert.Equal(R(1000), june.Value);

        foreach (var source in new[] { ReportPriceSource.AverageCost, ReportPriceSource.WeightedAverage })
        {
            Assert.Equal(R(10), _portfolio.GetPrice(Stock, Usd, D(3, 1), source).Price);
            Assert.Equal(R(5), _portfolio.GetPrice(Stock, Usd, D(6, 1), source).Price);
        }

        var adv = Assert.Single(_portfolio.AdvancedPortfolio(new AdvancedPortfolioOptions { Date = D(3, 1) }).Rows);
        Assert.Equal(R(1000), adv.Value);
        Assert.True(adv.UnrealizedGain.IsZero);

        Assert.Equal(R(100), Lots.GetBalanceAsOf(lot, D(3, 1)));
        Assert.Equal(R(200), Lots.GetBalanceAsOf(lot, D(6, 1)));
        Assert.Equal(R(200), Lots.GetBalance(lot));

        Book.Prices.Add(Acme, Usd, D(3, 1), 10);                          // pre-split market price
        Book.Prices.Add(Acme, Usd, D(6, 1), 6);
        var lotsMarch = _portfolio.InvestmentLots(new InvestmentLotsOptions { To = D(3, 1) });
        Assert.Empty(lotsMarch.Warnings);
        var rowMarch = Assert.Single(lotsMarch.Rows);
        Assert.Equal(R(100), rowMarch.EndAmount);
        Assert.Equal(R(100), rowMarch.OpenedAmount);
        Assert.True(rowMarch.UnrealizedGain!.Value.IsZero);
        var lotsJune = _portfolio.InvestmentLots(new InvestmentLotsOptions { To = D(6, 1) });
        Assert.Empty(lotsJune.Warnings);
        var rowJune = Assert.Single(lotsJune.Rows);
        Assert.Equal(R(200), rowJune.EndAmount);
        Assert.Equal(R(200), rowJune.UnrealizedGain);
    }

    // ------------------------------------------------------------------ 6: From is inclusive

    [Fact]
    public void lots_report_period_start_is_inclusive()
    {
        Trades.Buy(Stock, Bank, D(1, 5), 300, 10);
        Trades.Sell(Stock, Bank, D(3, 9), 100, 11);                       // gain 100
        Trades.Sell(Stock, Bank, D(3, 10), 100, 12);                      // gain 200
        Trades.Sell(Stock, Bank, D(3, 11), 100, 13);                      // gain 300

        var row = Assert.Single(_portfolio.InvestmentLots(new InvestmentLotsOptions { From = D(3, 10), To = D(6, 1) }).Rows);
        Assert.Equal(R(500), row.RealizedGain);                           // the sale on the From day counts
        Assert.Equal(R(600), row.ComputedGainToDate);
        Assert.Equal(R(500) / R(2000), row.ReturnOnInvestment);

        var all = Assert.Single(_portfolio.InvestmentLots(new InvestmentLotsOptions { To = D(6, 1) }).Rows);
        Assert.Equal(R(600), all.RealizedGain);
        var none = Assert.Single(_portfolio.InvestmentLots(new InvestmentLotsOptions { From = D(3, 12), To = D(6, 1) }).Rows);
        Assert.True(none.RealizedGain.IsZero);
        Assert.Null(none.ReturnOnInvestment);
    }

    // ------------------------------------------------------------------ 7: CAGR

    [Fact]
    public void lots_report_gives_the_compound_annual_growth_rate()
    {
        Trades.Buy(Stock, Bank, new DateOnly(2024, 1, 10), 100, 10);
        Trades.Sell(Stock, Bank, D(1, 10), 100, R(12.10m));               // closed lot: 1000 -> 1210 in 731 days
        Trades.Buy(Stock, Bank, D(2, 1), 50, 20);                         // open lot

        var noPrice = _portfolio.InvestmentLots(new InvestmentLotsOptions { To = D(6, 1), PriceSource = ReportPriceSource.PriceDbBefore });
        var closed = noPrice.Rows[0];
        Assert.NotNull(closed.Cagr);
        Assert.Equal(Math.Pow(1.21, 365.25 / 731) - 1, closed.Cagr!.Value, 12);
        Assert.InRange(closed.Cagr.Value, 0.099, 0.101);

        Book.Prices.Add(Acme, Usd, D(6, 1), 22);
        var open = _portfolio.InvestmentLots(new InvestmentLotsOptions { To = D(6, 1) }).Rows[1];
        int days = D(6, 1).DayNumber - D(2, 1).DayNumber;
        Assert.Equal(Math.Pow(1.1, 365.25 / days) - 1, open.Cagr!.Value, 12);

        // undefined on the opening day (zero years)
        var sameDay = _portfolio.InvestmentLots(new InvestmentLotsOptions { To = D(2, 1), IncludeClosedLots = false }).Rows.Single();
        Assert.Null(sameDay.Cagr);
    }

    [Fact]
    public void cagr_is_undefined_without_a_price_for_units_still_held()
    {
        RawTrade(D(1, 5), 100, 1000);
        Lots.AssignLots(Stock);
        var row = Assert.Single(_portfolio.InvestmentLots(new InvestmentLotsOptions { To = D(6, 1) }).Rows);
        Assert.Null(row.EndPrice);
        Assert.Null(row.Cagr);
    }
}
