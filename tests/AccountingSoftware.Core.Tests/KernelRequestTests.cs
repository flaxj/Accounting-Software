using static AccountingSoftware.Core.Tests.Fx;

namespace AccountingSoftware.Core.Tests;

/// <summary>Kernel additions made at integration time from docs/kernel-requests/*.md.</summary>
public class KernelRequestTests
{
    [Fact]
    public void Price_lookup_by_calendar_day_finds_the_forward_price_of_that_day_only()
    {
        var f = new Fx();
        var mar10 = f.Book.Prices.Add(f.Eur, f.Usd, D(3, 10), R(1.1m));
        f.Book.Prices.Add(f.Eur, f.Usd, D(3, 12), R(1.2m));

        Assert.Same(mar10, f.Book.Prices.LookupDay(f.Eur, f.Usd, D(3, 10)));
        Assert.Null(f.Book.Prices.LookupDay(f.Eur, f.Usd, D(3, 11)));
        Assert.Null(f.Book.Prices.LookupDay(f.Usd, f.Eur, D(3, 10)));      // forward direction only, like GetPrices
        Assert.Equal(f.Book.Prices.GetPrices(f.Eur, f.Usd).FirstOrDefault(p => p.Date == D(3, 12)),
                     f.Book.Prices.LookupDay(f.Eur, f.Usd, D(3, 12)));
    }

    [Fact]
    public void Adjusted_lot_balance_restates_members_for_stock_splits()
    {
        var f = new Fx();
        var acme = f.Book.Commodities.Add("NASDAQ", "ACME", "Acme Corp", 10000);
        var stock = f.Book.CreateAccount("ACME", AccountType.Stock, acme, f.Assets);
        var lot = f.Book.CreateLot(stock, "Lot 1", "invest.lot");
        Assert.False(lot.IsClosedAdjusted(f.Book));                         // an empty lot is open

        var buy = f.Book.NewTransaction(f.Usd, D(1, 5), "buy");
        var bought = buy.AddSplit(stock, R(100), R(1000));
        buy.AddSplit(f.Bank, R(-1000));
        buy.Commit();
        bought.SetLot(lot.Id);

        var split = f.Book.NewTransaction(f.Usd, D(2, 1), "2:1 split");
        split.AddSplit(stock, R(100), Rational.Zero).IsStockSplit = true;
        split.Commit();

        Assert.Equal(R(100), lot.GetBalance(f.Book));                       // raw
        Assert.Equal(R(200), lot.GetAdjustedBalance(f.Book));               // restated

        var sell = f.Book.NewTransaction(f.Usd, D(3, 1), "sell");
        var sold = sell.AddSplit(stock, R(-200), R(-1000));
        sell.AddSplit(f.Bank, R(1000));
        sell.Commit();
        sold.SetLot(lot.Id);

        Assert.True(stock.Balance.IsZero);
        Assert.Equal(R(-100), lot.GetBalance(f.Book));
        Assert.False(lot.IsClosed(f.Book));
        Assert.True(lot.GetAdjustedBalance(f.Book).IsZero);
        Assert.True(lot.IsClosedAdjusted(f.Book));

        var loaded = BookSerializer.Deserialize(BookSerializer.Serialize(f.Book), f.Clock);
        Assert.True(loaded.Lots.Single().IsClosedAdjusted(loaded));
    }

    [Fact]
    public void Well_known_slot_names_requested_by_modules_keep_their_stored_keys()
    {
        Assert.Equal("invest.gainsTxn", WellKnownSlots.InvestmentsGainsTransaction);
        Assert.Equal("invest.kind", WellKnownSlots.InvestmentsStockTransactionKind);
        Assert.Equal("invest.manualGains", WellKnownSlots.InvestmentsManualGains);
        Assert.Equal("invest.manualGainsFor", WellKnownSlots.InvestmentsManualGainsFor);
        Assert.Equal("reconcile.autoInterest", WellKnownSlots.ReconcileAutoInterest);
    }
}
