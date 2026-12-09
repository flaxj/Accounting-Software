using AccountingSoftware.Core;

namespace AccountingSoftware.Investments.Tests;

public class RoundTripTests : InvestTestBase
{
    [Fact]
    public void module_registration_is_idempotent_and_attached()
    {
        InvestmentsModule.Register();
        InvestmentsModule.Register();
        Assert.Contains(InvestmentsModule.Key, Book.AttachedModules);
        Assert.Equal("Investments", InvestmentsModule.Name);
    }

    [Fact]
    public void lots_gains_policies_and_prices_survive_save_and_load()
    {
        LotPolicies.Set(Stock, LotPolicyKind.Lifo);
        LotPolicies.SetBookDefault(Book, LotPolicyKind.Manual);
        Lots.Gains.SetGainsAccount(Stock, GainsIncome);
        Trades.Buy(Stock, Bank, D(1, 5), 100, 10, commission: 5, feesAccount: Fees);
        Trades.Buy(Stock, Bank, D(2, 5), 100, 12);
        Trades.StockSplit(Stock, D(2, 20), 2, 1);
        Trades.ReturnOfCapital(Stock, Bank, D(2, 25), 80);
        var sale = Trades.Sell(Stock, Bank, D(3, 5), 300, 9);
        Trades.Dividend(Stock, Bank, DivIncome, D(4, 1), 25);
        new PriceEditor(Book).Save(new PriceEntry(Acme, Usd, D(5, 1), R(9.75m)));
        Lots.UpdateLot(Lots.GetLots(Stock)[0], notes: "first purchase");
        var before = new PortfolioService(Book).AdvancedPortfolio(new AdvancedPortfolioOptions { Date = D(6, 1), BasisMethod = BasisMethod.Lifo }).Rows[0];
        var gainBefore = RecordedGains(Stock);
        Assert.Equal(sale.RealizedGain, gainBefore);
        Assert.False(gainBefore.IsZero);

        string json = BookSerializer.Serialize(Book);
        var loaded = BookSerializer.Deserialize(json, Clock);

        var stock = loaded.FindAccount(Stock.Id)!;
        var lots = new LotService(loaded);
        Assert.Equal(LotPolicyKind.Lifo, LotPolicies.Get(stock));
        Assert.Equal(LotPolicyKind.Manual, LotPolicies.GetBookDefault(loaded));
        Assert.Equal(GainsIncome.Id, lots.Gains.GetGainsAccount(stock, loaded.DefaultCurrency)!.Id);

        var loadedLots = lots.GetLots(stock);
        Assert.Equal(2, loadedLots.Count);
        Assert.Equal("Lot 0", loadedLots[0].Title);
        Assert.Equal("first purchase", loadedLots[0].Notes);
        Assert.Equal("alice", loadedLots[0].EnteredBy);
        foreach (var lot in Lots.GetLots(Stock))
        {
            var twin = loaded.Lots.Get(lot.Id);
            Assert.Equal(Lots.GetBalance(lot), lots.GetBalance(twin));
            Assert.Equal(Lots.GetRemainingBasis(lot), lots.GetRemainingBasis(twin));
            Assert.Equal(Lots.GetSplits(lot).Select(s => s.Id), lots.GetSplits(twin).Select(s => s.Id));
        }

        // gains links
        var gains = stock.Splits.Where(s => lots.Gains.IsGainsSplit(s)).ToList();
        Assert.NotEmpty(gains);
        Assert.Equal(gainBefore, gains.Aggregate(Rational.Zero, (a, s) => a + s.Value));
        foreach (var g in gains)
        {
            var source = lots.Gains.GetSourceSplit(g)!;
            Assert.Same(g, lots.Gains.GetGainsSplit(source));
            Assert.True(lots.Gains.IsGainsTransaction(g.Transaction));
        }

        // nothing to repair, same report, same remembered accounts, same next lot number
        Assert.False(lots.ScrubAccount(stock).Changed);
        var after = new PortfolioService(loaded).AdvancedPortfolio(new AdvancedPortfolioOptions { Date = D(6, 1), BasisMethod = BasisMethod.Lifo }).Rows[0];
        Assert.Equal(before.Basis, after.Basis);
        Assert.Equal(before.RealizedGain, after.RealizedGain);
        Assert.Equal(before.Value, after.Value);
        Assert.Equal(before.Income, after.Income);
        Assert.Equal(R(9.75m), after.Price);
        var remembered = new StockTransactions(loaded).GetRememberedAccounts(stock);
        Assert.Equal(Bank.Id, remembered.Cash!.Id);
        Assert.Equal(Fees.Id, remembered.Fees!.Id);
        Assert.Equal(DivIncome.Id, remembered.Dividend!.Id);
        Assert.Equal("Lot 2", lots.CreateLot(stock).Title);

        // the module's upkeep is attached to the loaded book as well
        Assert.Contains(InvestmentsModule.Key, loaded.AttachedModules);
        loaded.FindTransaction(sale.Transaction.Id)!.Delete();
        Assert.DoesNotContain(loaded.Transactions, t => t.Description == CapitalGainsService.GainsDescription);
    }

    [Fact]
    public void book_file_round_trip_through_a_session()
    {
        string dir = Path.Combine(Path.GetTempPath(), "invest-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "book.json");
        try
        {
            Guid stockId, lotId;
            using (var session = BookSession.Open(path, SessionOpenMode.Create, new BookSessionOptions { Clock = Clock }))
            {
                var book = session.Book;
                var acme = book.Commodities.Add("NASDAQ", "ACME", "Acme", 1000);
                var bank = book.CreateAccount("Bank", AccountType.Bank);
                var stock = book.CreateAccount("ACME", AccountType.Stock, acme);
                var trades = new StockTransactions(book);
                trades.Buy(stock, bank, D(1, 5), 10, 100);
                trades.Sell(stock, bank, D(2, 5), 4, 150);
                stockId = stock.Id;
                lotId = trades.Lots.GetLots(stock).Single().Id;
                session.Save();
            }
            using (var session = BookSession.Open(path, SessionOpenMode.Normal, new BookSessionOptions { Clock = Clock }))
            {
                var book = session.Book;
                var stock = book.GetAccount(stockId);
                var lots = new LotService(book);
                var lot = book.Lots.Get(lotId);
                Assert.Equal(R(6), lots.GetBalance(lot));
                Assert.Equal(R(600), lots.GetRemainingBasis(lot));
                Assert.Equal(R(200), lots.Describe(lot).RealizedGain);
                Assert.Equal(R(150), book.Prices.LookupLatest(stock.Commodity!, book.DefaultCurrency)!.Value);
            }
        }
        finally { Directory.Delete(dir, true); }
    }
}

public class TradingAccountsTests : InvestTestBase
{
    [Fact]
    public void lots_and_gains_work_with_trading_accounts_enabled()
    {
        Book.UseTradingAccounts = true;
        Trades.Buy(Stock, Bank, D(1, 5), 100, 10);
        Trades.Buy(Stock, Bank, D(2, 5), 100, 12);
        var sale = Trades.Sell(Stock, Bank, D(3, 5), 150, 15, gainsAccount: GainsIncome);

        Assert.Equal(R(650), sale.RealizedGain);
        Assert.Equal(R(-650), GainsIncome.Balance);
        Assert.Equal(R(50), Stock.Balance);
        Assert.All(Book.Transactions, t => Assert.True(t.IsBalanced));
        Assert.False(Lots.ScrubAccount(Stock).Changed);

        var row = new PortfolioService(Book).AdvancedPortfolio(new AdvancedPortfolioOptions { Date = D(6, 1), BasisMethod = BasisMethod.Fifo }).Rows[0];
        Assert.Equal(R(650), row.RealizedGain);
        Assert.True(row.Income.IsZero);

        // releasing the lots removes the generated gains transactions
        foreach (var lot in Lots.GetLots(Stock)) Lots.DeleteLot(lot);
        Assert.DoesNotContain(Book.Transactions, t => t.Description == CapitalGainsService.GainsDescription);
        Assert.True(GainsIncome.Balance.IsZero);

        // and a scrub rebuilds everything
        Lots.ScrubAccount(Stock, gainsAccount: GainsIncome);
        Assert.Equal(R(-650), GainsIncome.Balance);
        string json = BookSerializer.Serialize(Book);
        var loaded = BookSerializer.Deserialize(json, Clock);
        Assert.False(new LotService(loaded).ScrubAccount(loaded.GetAccount(Stock.Id)).Changed);
    }
}
