using AccountingSoftware.Core;

namespace AccountingSoftware.Investments.Tests;

public class PortfolioTests : InvestTestBase
{
    private readonly PortfolioService _portfolio;

    public PortfolioTests() => _portfolio = new PortfolioService(Book);

    [Fact]
    public void simple_portfolio_values_units_at_the_database_price()
    {
        Trades.Buy(Stock, Bank, D(1, 5), 100, 10);
        Book.Prices.Add(Acme, Usd, D(3, 1), R(12.345m));
        Book.Prices.Add(Acme, Usd, D(5, 1), 14);

        var latest = _portfolio.Portfolio(new PortfolioOptions { Date = D(6, 1) });
        var row = Assert.Single(latest.Rows);
        Assert.Same(Stock, row.Account);
        Assert.Equal(R(100), row.Units);
        Assert.Equal(R(14), row.Price);
        Assert.Equal(PriceOrigin.PriceDb, row.PriceOrigin);
        Assert.Equal(R(1400), row.Value);
        Assert.Equal(R(1400), latest.TotalValue);
        Assert.Empty(latest.Warnings);

        var before = _portfolio.Portfolio(new PortfolioOptions { Date = D(3, 15), PriceSource = ReportPriceSource.PriceDbBefore });
        Assert.Equal(R(1234.50m), before.Rows[0].Value);

        var nearest = _portfolio.Portfolio(new PortfolioOptions { Date = D(4, 25), PriceSource = ReportPriceSource.PriceDbNearest });
        Assert.Equal(R(14), nearest.Rows[0].Price);

        Assert.Empty(_portfolio.Portfolio(new PortfolioOptions { Date = D(1, 1) }).Rows);
        Assert.Single(_portfolio.Portfolio(new PortfolioOptions { Date = D(1, 1), IncludeZeroShares = true }).Rows);
    }

    [Fact]
    public void missing_price_falls_back_to_transactions_then_to_one()
    {
        RawTrade(D(1, 5), 100, 1000);                              // raw: no price recorded
        var report = _portfolio.Portfolio(new PortfolioOptions { Date = D(6, 1) });
        Assert.Equal(PriceOrigin.Transaction, report.Rows[0].PriceOrigin);
        Assert.Equal(R(1000), report.Rows[0].Value);

        var beta = Book.Commodities.Add("NASDAQ", "BETA", "Beta", 1);
        var gifted = Book.CreateAccount("BETA", AccountType.Stock, beta, Broker);
        var t = Book.NewTransaction(Usd, D(1, 5), "gift");
        t.AddSplit(gifted, 7, Rational.Zero);
        t.Commit();
        var second = _portfolio.Portfolio(new PortfolioOptions { Date = D(6, 1), Accounts = new[] { gifted } });
        Assert.Equal(PriceOrigin.None, second.Rows[0].PriceOrigin);
        Assert.Equal(R(7), second.Rows[0].Value);
        Assert.Single(second.Warnings);
    }

    [Fact]
    public void transaction_based_price_sources()
    {
        RawTrade(D(1, 5), 100, 1000);
        RawTrade(D(2, 5), 100, 1400);
        RawTrade(D(3, 5), -50, 900);
        var (weighted, o1) = _portfolio.GetPrice(Stock, Usd, D(6, 1), ReportPriceSource.WeightedAverage);
        Assert.Equal(R(13.2m), weighted);                         // 3300 / 250
        Assert.Equal(PriceOrigin.Transaction, o1);
        var (average, _) = _portfolio.GetPrice(Stock, Usd, D(6, 1), ReportPriceSource.AverageCost);
        Assert.Equal(R(12), average);                             // 2400 / 200, unchanged by the sale
    }

    [Fact]
    public void report_currency_conversion_uses_the_price_database()
    {
        Trades.Buy(Stock, Bank, D(1, 5), 100, 10);
        var eur = Book.Commodities.Currency("EUR");
        Book.Prices.Add(eur, Usd, D(1, 1), R(1.25m));
        var report = _portfolio.Portfolio(new PortfolioOptions { Date = D(6, 1), Currency = eur });
        Assert.Equal(R(8), report.Rows[0].Price);                 // 10 USD / 1.25 through USD
        Assert.Equal(R(800), report.Rows[0].Value);
    }

    private void TradeHistory()
    {
        Trades.Buy(Stock, Bank, D(1, 5), 100, 10, commission: 10, feesAccount: Fees);     // 1000 + 10 fee
        Trades.Buy(Stock, Bank, D(2, 5), 100, 14, commission: 10, feesAccount: Fees);     // 1400 + 10 fee
        Trades.Sell(Stock, Bank, D(3, 5), 100, 15, commission: 10, feesAccount: Fees);    // 1500 - 10 fee
        Trades.Dividend(Stock, Bank, DivIncome, D(4, 1), 30);
        Book.Prices.Add(Acme, Usd, D(5, 1), 16);
    }

    [Fact]
    public void advanced_portfolio_average_basis()
    {
        TradeHistory();
        var report = _portfolio.AdvancedPortfolio(new AdvancedPortfolioOptions { Date = D(6, 1) });
        var row = Assert.Single(report.Rows);
        Assert.Equal(R(100), row.Units);
        Assert.Equal(R(16), row.Price);
        Assert.Equal(R(1600), row.Value);
        Assert.Equal(R(1210), row.Basis);                         // (1010 + 1410) / 2
        Assert.Equal(R(2420), row.MoneyIn);
        Assert.Equal(R(1490), row.MoneyOut);
        Assert.Equal(R(280), row.RealizedGain);                   // 1490 - 1210
        Assert.Equal(R(390), row.UnrealizedGain);
        Assert.Equal(R(670), row.TotalGain);
        Assert.Equal(R(30), row.Income);                          // the dividend; recorded gains are not income
        Assert.Equal(R(30), row.BrokerageFees);
        Assert.Equal(R(700), row.TotalReturn);
        Assert.Equal(new Rational(670, 2420), row.RateOfGain);
        Assert.Equal(new Rational(700, 2420), row.RateOfReturn);
        Assert.Equal(row.TotalReturn, report.Totals.TotalReturn);
        Assert.Equal(row.RateOfReturn, report.Totals.RateOfReturn);
        Assert.Empty(report.Warnings);
    }

    [Fact]
    public void advanced_portfolio_fifo_and_lifo_and_fee_handling()
    {
        TradeHistory();
        var fifo = _portfolio.AdvancedPortfolio(new AdvancedPortfolioOptions { Date = D(6, 1), BasisMethod = BasisMethod.Fifo }).Rows[0];
        Assert.Equal(R(1410), fifo.Basis);
        Assert.Equal(R(480), fifo.RealizedGain);                  // 1490 - 1010

        var lifo = _portfolio.AdvancedPortfolio(new AdvancedPortfolioOptions { Date = D(6, 1), BasisMethod = BasisMethod.Lifo }).Rows[0];
        Assert.Equal(R(1010), lifo.Basis);
        Assert.Equal(R(80), lifo.RealizedGain);                   // 1490 - 1410
        Assert.Equal(fifo.TotalGain, lifo.TotalGain);             // the method only moves gain between realized and unrealized

        var inGain = _portfolio.AdvancedPortfolio(new AdvancedPortfolioOptions { Date = D(6, 1), BasisMethod = BasisMethod.Fifo, FeeHandling = FeeHandling.IncludeInGain }).Rows[0];
        Assert.Equal(R(1400), inGain.Basis);
        Assert.Equal(R(470), inGain.RealizedGain);                // 1500 - 1000 - 30 fees
        Assert.Equal(R(2400), inGain.MoneyIn);

        var ignore = _portfolio.AdvancedPortfolio(new AdvancedPortfolioOptions { Date = D(6, 1), BasisMethod = BasisMethod.Fifo, FeeHandling = FeeHandling.Ignore }).Rows[0];
        Assert.Equal(R(500), ignore.RealizedGain);
        Assert.Equal(R(30), ignore.BrokerageFees);
    }

    [Fact]
    public void advanced_portfolio_fifo_matches_recorded_lot_gains()
    {
        Trades.Buy(Stock, Bank, D(1, 5), 100, 10);
        Trades.Buy(Stock, Bank, D(2, 5), 50, 13);
        Trades.StockSplit(Stock, D(2, 20), 2, 1);
        var sale = Trades.Sell(Stock, Bank, D(3, 5), 250, 8);
        var row = _portfolio.AdvancedPortfolio(new AdvancedPortfolioOptions { Date = D(6, 1), BasisMethod = BasisMethod.Fifo }).Rows[0];
        Assert.Equal(sale.RealizedGain, row.RealizedGain);        // 2000 - (1000 + 325)
        Assert.Equal(R(675), row.RealizedGain);
        Assert.Equal(R(50), row.Units);
        Assert.Equal(R(325), row.Basis);
        Assert.True(row.Income.IsZero);
        Assert.Equal(R(8), row.Price);
    }

    [Fact]
    public void advanced_portfolio_handles_return_of_capital_and_reinvestment()
    {
        Trades.Buy(Stock, Bank, D(1, 5), 100, 10);
        Trades.ReturnOfCapital(Stock, Bank, D(2, 1), 100);
        Trades.ReinvestDividend(Stock, DivIncome, D(3, 1), 60, 5);
        Book.Prices.Add(Acme, Usd, D(5, 1), 12);
        var row = _portfolio.AdvancedPortfolio(new AdvancedPortfolioOptions { Date = D(6, 1) }).Rows[0];
        Assert.Equal(R(105), row.Units);
        Assert.Equal(R(960), row.Basis);                          // 1000 - 100 + 60
        Assert.Equal(R(1000), row.MoneyIn);                       // the reinvested dividend is not new money
        Assert.Equal(R(100), row.MoneyOut);
        Assert.Equal(R(60), row.Income);
        Assert.Equal(R(1260), row.Value);
        Assert.Equal(R(300), row.UnrealizedGain);
        Assert.Equal(R(360), row.TotalReturn);
    }

    [Fact]
    public void advanced_portfolio_short_position_and_no_money_in()
    {
        Trades.Sell(Stock, Bank, D(1, 5), 100, 10);
        Trades.Buy(Stock, Bank, D(2, 5), 40, 8);
        Book.Prices.Add(Acme, Usd, D(5, 1), 9);
        var row = _portfolio.AdvancedPortfolio(new AdvancedPortfolioOptions { Date = D(6, 1) }).Rows[0];
        Assert.Equal(R(-60), row.Units);
        Assert.Equal(R(-600), row.Basis);
        Assert.Equal(R(-540), row.Value);
        Assert.Equal(R(80), row.RealizedGain);                    // 40 * (10 - 8)
        Assert.Equal(R(60), row.UnrealizedGain);
        Assert.Equal(R(320), row.MoneyIn);
        Assert.Equal(R(1000), row.MoneyOut);
    }

    [Fact]
    public void advanced_portfolio_counts_income_booked_beside_the_stock_account()
    {
        Trades.Buy(Stock, Bank, D(1, 5), 100, 10);
        var named = Book.CreateAccount("ACME", AccountType.Income, parent: DivIncome.Parent);
        Book.Post(D(3, 1), "dividend", (Broker, 25), (named, -25));
        var row = _portfolio.AdvancedPortfolio(new AdvancedPortfolioOptions { Date = D(6, 1) }).Rows[0];
        Assert.Equal(R(25), row.Income);
        Assert.Null(_portfolio.AdvancedPortfolio(new AdvancedPortfolioOptions { Date = D(1, 1), IncludeZeroShares = true }).Rows[0].RateOfGain);
    }

    [Fact]
    public void investment_lots_report_splits_gains_by_holding_period()
    {
        Trades.Buy(Stock, Bank, new DateOnly(2024, 1, 10), 100, 10);
        Trades.Buy(Stock, Bank, new DateOnly(2025, 12, 1), 100, 20);
        Trades.Sell(Stock, Bank, D(3, 1), 150, 30);               // 100 held > 1 year, 50 held 3 months
        Book.Prices.Add(Acme, Usd, D(5, 1), 32);

        var report = _portfolio.InvestmentLots(new InvestmentLotsOptions { To = D(6, 1) });

        Assert.Empty(report.Warnings);
        Assert.Equal(2, report.Rows.Count);
        var first = report.Rows[0];
        Assert.Equal(new DateOnly(2024, 1, 10), first.OpenedOn);
        Assert.Equal(D(3, 1), first.ClosedOn);
        Assert.Equal(R(2000), first.LongTermGain);
        Assert.True(first.ShortTermGain.IsZero);
        Assert.True(first.EndAmount.IsZero);
        Assert.Equal(R(2), first.ReturnOnInvestment);
        Assert.Equal(first.RecordedGain, first.ComputedGainToDate);
        Assert.Empty(first.Warnings);
        var second = report.Rows[1];
        Assert.Equal(R(500), second.ShortTermGain);
        Assert.True(second.LongTermGain.IsZero);
        Assert.Equal(R(50), second.EndAmount);
        Assert.Equal(R(1000), second.EndBasis);
        Assert.Equal(R(32), second.EndPrice);
        Assert.Equal(R(600), second.UnrealizedGain);
        Assert.Null(second.ClosedOn);

        var openOnly = _portfolio.InvestmentLots(new InvestmentLotsOptions { To = D(6, 1), IncludeClosedLots = false });
        Assert.Single(openOnly.Rows);
        var earlier = _portfolio.InvestmentLots(new InvestmentLotsOptions { To = D(2, 1) });
        Assert.All(earlier.Rows, r => Assert.True(r.RealizedGain.IsZero));
        Assert.Equal(R(100), earlier.Rows[0].EndAmount);
    }

    [Fact]
    public void investment_lots_report_warns_about_unassigned_splits()
    {
        RawTrade(D(1, 5), 100, 1000);
        var report = _portfolio.InvestmentLots(new InvestmentLotsOptions { To = D(6, 1) });
        Assert.Empty(report.Rows);
        Assert.Equal(2, report.Warnings.Count);
    }
}
