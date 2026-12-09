using AccountingSoftware.Core;

namespace AccountingSoftware.Investments.Tests;

public class StockTransactionTests : InvestTestBase
{
    [Fact]
    public void available_kinds_depend_on_the_share_balance()
    {
        Assert.Equal(new[] { StockTransactionKind.OpenBuy, StockTransactionKind.OpenShort }, Trades.AvailableKinds(Stock, D(1, 1)));
        Trades.Buy(Stock, Bank, D(1, 5), 100, 10);
        var longKinds = Trades.AvailableKinds(Stock, D(1, 5));
        Assert.Contains(StockTransactionKind.Sell, longKinds);
        Assert.Contains(StockTransactionKind.StockSplit, longKinds);
        Assert.DoesNotContain(StockTransactionKind.OpenBuy, longKinds);
        Assert.Equal(9, longKinds.Count);
        Assert.Equal(2, Trades.AvailableKinds(Stock, D(1, 4)).Count);       // still flat the day before
        Trades.Sell(Stock, Bank, D(1, 6), 100, 10);                         // 100 long sold: flat
        Trades.Sell(Stock, Bank, D(1, 7), 50, 10);                          // on a flat position: opens 50 short
        var shortKinds = Trades.AvailableKinds(Stock, D(1, 7));
        Assert.Contains(StockTransactionKind.BuyToCoverShort, shortKinds);
        Assert.Equal(9, shortKinds.Count);
        Assert.Equal("Buy to cover short", StockTransactions.DisplayName(StockTransactionKind.BuyToCoverShort));
    }

    [Fact]
    public void buy_capitalises_commission_and_opens_a_lot_and_records_a_price()
    {
        var result = Trades.Buy(Stock, Bank, D(1, 5), 100, R(10.50m), commission: R(9.95m));

        var txn = result.Transaction;
        Assert.Equal("Buy", txn.Description);
        Assert.Equal(2, txn.Splits.Count);
        var s = txn.FindSplit(Stock)!;
        Assert.Equal(R(100), s.Amount);
        Assert.Equal(R(1059.95m), s.Value);
        Assert.Equal("Buy", s.Action);
        Assert.Equal(R(-1059.95m), Bank.Balance);
        Assert.Equal("OpenBuy", txn.Slots.GetString(InvestmentSlots.StockTransactionKind));
        var lot = Lots.GetLot(s)!;
        Assert.Equal("Lot 0", lot.Title);
        Assert.Equal(R(1059.95m), Lots.GetRemainingBasis(lot));
        Assert.NotNull(result.Price);
        Assert.Equal(R(10.50m), result.Price!.Value);            // the price excludes the commission
        Assert.Equal(PriceSource.StockTransaction, result.Price.Source);
        Assert.Equal("unknown", result.Price.Type);
        Assert.Equal(D(1, 5), result.Price.Date);
        Assert.Empty(result.Warnings);
        Assert.Same(Bank, Trades.GetRememberedAccounts(Stock).Cash);
    }

    [Fact]
    public void buy_with_fees_account_expenses_the_commission()
    {
        var result = Trades.Buy(Stock, Bank, D(1, 5), 100, 10, commission: 10, feesAccount: Fees);
        Assert.Equal(3, result.Transaction.Splits.Count);
        Assert.Equal(R(1000), result.Transaction.FindSplit(Stock)!.Value);
        Assert.Equal(R(10), Fees.Balance);
        Assert.Equal("Fee", result.Transaction.FindSplit(Fees)!.Action);
        Assert.Equal(R(-1010), Bank.Balance);
        Assert.Same(Fees, Trades.GetRememberedAccounts(Stock).Fees);
    }

    [Fact]
    public void sell_computes_gains_from_lots_fifo()
    {
        Trades.Buy(Stock, Bank, D(1, 5), 100, 10);
        Trades.Buy(Stock, Bank, D(2, 5), 100, 12);
        var result = Trades.Sell(Stock, Bank, D(3, 5), 150, 15, commission: 10, feesAccount: Fees, gainsAccount: GainsIncome);

        Assert.Equal(StockTransactionKind.Sell.ToString(), result.Transaction.Slots.GetString(InvestmentSlots.StockTransactionKind));
        Assert.Equal(R(650), result.RealizedGain);                // (1500 - 1000) + (750 - 600)
        Assert.Equal(2, result.GainsTransactions.Count);
        Assert.Equal(R(-650), GainsIncome.Balance);
        Assert.Equal(R(10), Fees.Balance);
        Assert.Equal(R(-2200 + 2240), Bank.Balance);
        Assert.Equal(R(50), Stock.Balance);
        Assert.Same(GainsIncome, Trades.GetRememberedAccounts(Stock).CapitalGains);
        Assert.False(Lots.ScrubAccount(Stock).Changed);           // nothing left to repair
    }

    [Fact]
    public void sell_without_fees_account_nets_commission_from_proceeds()
    {
        Trades.Buy(Stock, Bank, D(1, 5), 100, 10);
        var result = Trades.Sell(Stock, Bank, D(3, 5), 100, 15, commission: 20);
        Assert.Equal(R(-1480), result.Transaction.FindSplit(Stock)!.Value);
        Assert.Equal(R(480), result.RealizedGain);
        Assert.Equal(R(15), result.Price!.Value);
    }

    [Fact]
    public void sell_from_chosen_lots_uses_specific_identification()
    {
        var b1 = Trades.Buy(Stock, Bank, D(1, 5), 100, 10);
        var b2 = Trades.Buy(Stock, Bank, D(2, 5), 100, 12);
        var lot1 = Lots.GetLot(b1.Transaction.FindSplit(Stock)!)!;
        var lot2 = Lots.GetLot(b2.Transaction.FindSplit(Stock)!)!;

        var result = Trades.Sell(Stock, Bank, D(3, 5), 90, 15, lots: new[] { new LotSelection(lot2, 60), new LotSelection(lot1, 30) });

        var stockSplits = result.Transaction.Splits.Where(s => ReferenceEquals(s.Account, Stock)).ToList();
        Assert.Equal(2, stockSplits.Count);
        Assert.Equal(R(40), Lots.GetBalance(lot2));
        Assert.Equal(R(70), Lots.GetBalance(lot1));
        Assert.Equal(R(60 * 3 + 30 * 5), result.RealizedGain);
        Assert.Equal(R(-1350), stockSplits.Aggregate(Rational.Zero, (a, s) => a + s.Value));

        var bad = Assert.Throws<AccountingException>(() =>
            Trades.Sell(Stock, Bank, D(3, 6), 50, 15, lots: new[] { new LotSelection(lot2, 50) }));
        Assert.Equal(ErrorCode.InvalidArgument, bad.Code);
        Assert.Contains("holds only", bad.Message);
    }

    [Fact]
    public void manual_policy_buy_opens_a_lot_and_sale_asks_for_lots()
    {
        LotPolicies.Set(Stock, LotPolicyKind.Manual);
        var buy = Trades.Buy(Stock, Bank, D(1, 5), 100, 10);
        Assert.NotNull(Lots.GetLot(buy.Transaction.FindSplit(Stock)!));
        var sell = Trades.Sell(Stock, Bank, D(2, 5), 10, 15);
        Assert.Contains(sell.Warnings, w => w.Contains("manual"));
        Assert.Null(sell.Transaction.FindSplit(Stock)!.LotId);
        Assert.True(sell.RealizedGain.IsZero);
    }

    [Fact]
    public void hand_entered_capital_gain_is_posted_in_the_transaction()
    {
        Trades.Buy(Stock, Bank, D(1, 5), 100, 10);
        var result = Trades.Create(new StockTransactionRequest
        {
            Kind = StockTransactionKind.Sell, StockAccount = Stock, Date = D(3, 5), Shares = 100, StockValue = 1500,
            CashAccount = Bank, CashValue = 1500, CapitalGainsAccount = GainsIncome, CapitalGainsValue = 480,
        });
        var txn = result.Transaction;
        Assert.Equal(4, txn.Splits.Count);
        Assert.True(txn.IsBalanced);
        Assert.Equal(R(-480), GainsIncome.Balance);
        Assert.Equal(R(480), result.RealizedGain);
        Assert.Empty(result.GainsTransactions);
        var sellSplit = txn.Splits.Single(s => ReferenceEquals(s.Account, Stock) && !s.Amount.IsZero);
        Assert.True(sellSplit.Slots.Get<bool>(InvestmentSlots.ManualGains));
        Assert.NotNull(sellSplit.LotId);
        Assert.Equal(GainsOutcome.Manual, Lots.Gains.ComputeForSplit(sellSplit).Outcome);
        var report = Lots.ScrubAccount(Stock);
        Assert.DoesNotContain(Book.Transactions, t => t.Description == CapitalGainsService.GainsDescription);
        Assert.Contains(report.Findings, f => f.Kind == LotFindingKind.ManualGains);
    }

    [Fact]
    public void dividend_posts_marker_split_and_income()
    {
        Trades.Buy(Stock, Bank, D(1, 5), 100, 10);
        var result = Trades.Dividend(Stock, Bank, DivIncome, D(4, 1), 50, fees: R(7.50m), feesAccount: Fees);
        var txn = result.Transaction;
        Assert.Equal("Dividend", txn.Description);
        var marker = txn.FindSplit(Stock)!;
        Assert.True(marker.Amount.IsZero);
        Assert.True(marker.Value.IsZero);
        Assert.Equal(R(-50), DivIncome.Balance);
        Assert.Equal(R(7.50m), Fees.Balance);
        Assert.Equal(R(-1000 + 42.50m), Bank.Balance);
        Assert.Null(result.Price);
        Assert.Same(DivIncome, Trades.GetRememberedAccounts(Stock).Dividend);
        Assert.Equal(R(100), Stock.Balance);
    }

    [Fact]
    public void return_of_capital_reduces_the_basis_of_the_open_lots()
    {
        var b1 = Trades.Buy(Stock, Bank, D(1, 5), 100, 10);
        var b2 = Trades.Buy(Stock, Bank, D(2, 5), 300, 12);
        var lot1 = Lots.GetLot(b1.Transaction.FindSplit(Stock)!)!;
        var lot2 = Lots.GetLot(b2.Transaction.FindSplit(Stock)!)!;

        var roc = Trades.ReturnOfCapital(Stock, Bank, D(3, 1), 200);

        Assert.Equal(R(400), Stock.Balance);
        Assert.Equal(R(950), Lots.GetRemainingBasis(lot1));       // 1000 - 200 * 100/400
        Assert.Equal(R(3450), Lots.GetRemainingBasis(lot2));      // 3600 - 150
        Assert.Equal(3, roc.Transaction.Splits.Count);
        Assert.True(roc.Transaction.IsBalanced);

        var sale = Trades.Sell(Stock, Bank, D(4, 1), 100, 15);
        Assert.Equal(R(550), sale.RealizedGain);                  // 1500 - 950
        Assert.True(Lots.IsClosed(lot1));
        Assert.Null(Lots.CheckDoubleBalance(lot1));
        Assert.False(Lots.ScrubAccount(Stock).Changed);
    }

    [Fact]
    public void stock_split_by_ratio_and_reverse_split()
    {
        var buy = Trades.Buy(Stock, Bank, D(1, 5), 100, 10);
        var lot = Lots.GetLot(buy.Transaction.FindSplit(Stock)!)!;

        var split = Trades.StockSplit(Stock, D(2, 1), 3, 1, pricePerShare: R(3.40m));
        Assert.Equal("Stock split", split.Transaction.Description);
        var s = split.Transaction.Splits.Single();
        Assert.True(s.IsStockSplit);
        Assert.Equal(R(200), s.Amount);
        Assert.True(s.Value.IsZero);
        Assert.Equal(R(300), Stock.Balance);
        Assert.Equal(R(300), Lots.GetBalance(lot));
        Assert.Equal(PriceSource.StockSplit, split.Price!.Source);
        Assert.Equal(R(3.40m), split.Price.Value);

        var reverse = Trades.StockSplitTo(Stock, D(3, 1), 30);
        Assert.Equal("Reverse split", reverse.Transaction.Description);
        Assert.Equal(R(30), Stock.Balance);
        Assert.Equal(R(30), Lots.GetBalance(lot));

        var sale = Trades.Sell(Stock, Bank, D(4, 1), 30, 40);
        Assert.Equal(R(200), sale.RealizedGain);
        Assert.True(Lots.IsClosed(lot));
    }

    [Fact]
    public void short_sale_and_cover_mirror_the_long_side()
    {
        var open = Trades.Sell(Stock, Bank, D(1, 5), 100, 10, commission: 5);
        Assert.Equal("OpenShort", open.Transaction.Slots.GetString(InvestmentSlots.StockTransactionKind));
        Assert.Equal(R(-995), open.Transaction.FindSplit(Stock)!.Value);    // commission reduces the proceeds
        Assert.Equal(R(995), Bank.Balance);
        var div = Trades.Dividend(Stock, Bank, DivIncome, D(1, 20), 20);
        Assert.Equal("Compensatory dividend", div.Transaction.Description);
        Assert.Equal(R(20), DivIncome.Balance);                             // paid, not received
        var cover = Trades.Buy(Stock, Bank, D(2, 5), 100, 8, gainsAccount: GainsIncome);
        Assert.Equal("BuyToCoverShort", cover.Transaction.Slots.GetString(InvestmentSlots.StockTransactionKind));
        Assert.Equal(R(195), cover.RealizedGain);
        Assert.Equal(R(-195), GainsIncome.Balance);
        Assert.True(Stock.Balance.IsZero);
    }

    [Fact]
    public void notional_distribution_and_reclassification_adjust_basis_without_cash()
    {
        var buy = Trades.Buy(Stock, Bank, D(1, 5), 100, 10);
        var lot = Lots.GetLot(buy.Transaction.FindSplit(Stock)!)!;
        Trades.Create(new StockTransactionRequest
        {
            Kind = StockTransactionKind.NotionalDistributionDividend, StockAccount = Stock, Date = D(2, 1),
            StockValue = 40, DividendAccount = DivIncome, DividendValue = 40,
        });
        Assert.Equal(R(1040), Lots.GetRemainingBasis(lot));
        Assert.Equal(R(-40), DivIncome.Balance);
        Trades.Create(new StockTransactionRequest
        {
            Kind = StockTransactionKind.ReturnOfCapitalReclassification, StockAccount = Stock, Date = D(2, 2),
            StockValue = 15, DividendAccount = DivIncome, DividendValue = 15,
        });
        Assert.Equal(R(1025), Lots.GetRemainingBasis(lot));
        Assert.Equal(R(-25), DivIncome.Balance);
        Trades.Create(new StockTransactionRequest
        {
            Kind = StockTransactionKind.NotionalDistributionCapitalGain, StockAccount = Stock, Date = D(2, 3),
            StockValue = 5, CapitalGainsAccount = GainsIncome, CapitalGainsValue = 5,
        });
        Assert.Equal(R(1030), Lots.GetRemainingBasis(lot));
        Assert.Equal(R(-5), GainsIncome.Balance);
        Assert.Equal(R(-1000), Bank.Balance);
    }

    [Fact]
    public void reinvested_dividend_buys_shares_from_income()
    {
        Trades.Buy(Stock, Bank, D(1, 5), 100, 10);
        var result = Trades.ReinvestDividend(Stock, DivIncome, D(4, 1), 50, R(4.5m), fees: 5, feesAccount: Fees);
        Assert.Equal(R(104.5m), Stock.Balance);
        Assert.Equal(R(-50), DivIncome.Balance);
        Assert.Equal(R(5), Fees.Balance);
        Assert.Equal(R(-1000), Bank.Balance);
        var buy = result.Transaction.FindSplit(Stock)!;
        Assert.Equal(R(45), buy.Value);
        Assert.NotNull(Lots.GetLot(buy));
        Assert.Equal(R(10), result.Price!.Value);
        Assert.Equal(2, Lots.GetLots(Stock).Count);
    }

    [Fact]
    public void validation_reports_errors_and_warnings()
    {
        // unbalanced
        var unbalanced = Trades.Validate(new StockTransactionRequest
        {
            Kind = StockTransactionKind.OpenBuy, StockAccount = Stock, Date = D(1, 5), Shares = 10, StockValue = 100, CashAccount = Bank, CashValue = 90,
        });
        Assert.Contains(unbalanced, m => m.IsError && m.Text.Contains("debits"));

        // kind not available while flat
        var wrongKind = Trades.Validate(new StockTransactionRequest
        {
            Kind = StockTransactionKind.Sell, StockAccount = Stock, Date = D(1, 5), Shares = 10, StockValue = 100, CashAccount = Bank, CashValue = 100,
        });
        Assert.Contains(wrongKind, m => m.IsError && m.Text.Contains("not available"));

        // missing account, zero shares
        var missing = Trades.Validate(new StockTransactionRequest { Kind = StockTransactionKind.OpenBuy, StockAccount = Stock, Date = D(1, 5), StockValue = 100, CashValue = 100 });
        Assert.Contains(missing, m => m.IsError && m.Text.Contains("cash account"));
        Assert.Contains(missing, m => m.IsError && m.Text.Contains("shares"));

        // cash account in another currency
        var eurBank = Book.CreateAccount("Euro", AccountType.Bank, Book.Commodities.Currency("EUR"), Bank.Parent);
        var wrongCurrency = Trades.Validate(new StockTransactionRequest
        {
            Kind = StockTransactionKind.OpenBuy, StockAccount = Stock, Date = D(1, 5), Shares = 10, StockValue = 100, CashAccount = eurBank, CashValue = 100,
        });
        Assert.Contains(wrongCurrency, m => m.IsError && m.Text.Contains("denominated in USD"));

        // a dividend needs an income account and an amount
        Trades.Buy(Stock, Bank, D(1, 5), 10, 10);
        var noDividend = Trades.Validate(new StockTransactionRequest { Kind = StockTransactionKind.Dividend, StockAccount = Stock, Date = D(2, 5), CashAccount = Bank, CashValue = 5 });
        Assert.Contains(noDividend, m => m.IsError && m.Text.Contains("dividend"));

        // warning: on or before the latest transaction
        var early = Trades.Validate(new StockTransactionRequest
        {
            Kind = StockTransactionKind.Buy, StockAccount = Stock, Date = D(1, 5), Shares = 10, StockValue = 100, CashAccount = Bank, CashValue = 100,
        });
        Assert.DoesNotContain(early, m => m.IsError);
        Assert.Contains(early, m => !m.IsError && m.Text.Contains("on or before"));

        // split problems
        var badSplit = Trades.Validate(new StockTransactionRequest { Kind = StockTransactionKind.StockSplit, StockAccount = Stock, Date = D(2, 5), NewShareBalance = 5 });
        Assert.Contains(badSplit, m => m.IsError && m.Text.Contains("reverse split"));

        var e = Assert.Throws<AccountingException>(() => Trades.Create(new StockTransactionRequest
        {
            Kind = StockTransactionKind.Buy, StockAccount = Stock, Date = D(2, 5), Shares = 10, StockValue = 100, CashAccount = Bank, CashValue = 1,
        }));
        Assert.Equal(ErrorCode.InvalidArgument, e.Code);
        Assert.Single(Stock.Splits);                              // nothing was posted
    }

    [Fact]
    public void transaction_currency_comes_from_the_nearest_currency_ancestor()
    {
        var eur = Book.Commodities.Currency("EUR");
        var eurBroker = Book.CreateAccount("Euro Broker", AccountType.Asset, eur, Bank.Parent);
        var eurCash = Book.CreateAccount("Cash", AccountType.Bank, eur, eurBroker);
        var sap = Book.Commodities.Add("XETRA", "SAP", "SAP SE", 1000);
        var sapAccount = Book.CreateAccount("SAP", AccountType.Stock, sap, eurBroker);
        Assert.Same(eur, Trades.GetTransactionCurrency(sapAccount));
        Assert.Same(Usd, Trades.GetTransactionCurrency(Stock));
        var buy = Trades.Buy(sapAccount, eurCash, D(1, 5), 10, 120);
        Assert.Same(eur, buy.Transaction.Currency);
        Assert.Same(eur, buy.Price!.Currency);
        var sell = Trades.Sell(sapAccount, eurCash, D(2, 5), 10, 130);
        Assert.Equal(R(100), sell.RealizedGain);
        Assert.Equal("Orphaned Gains-EUR", sell.GainsTransactions.Single().Splits.Single(s => !ReferenceEquals(s.Account, sapAccount)).Account!.Name);
    }
}
