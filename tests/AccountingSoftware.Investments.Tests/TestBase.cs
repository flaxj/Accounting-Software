using AccountingSoftware.Core;

namespace AccountingSoftware.Investments.Tests;

/// <summary>A small book with a bank account, a brokerage with one stock account and the usual income/expense accounts.</summary>
public abstract class InvestTestBase
{
    protected readonly ManualClock Clock = new(2026, 6, 15);
    protected readonly Book Book;
    protected readonly Commodity Usd, Acme;
    protected readonly Account Bank, Broker, Stock, Fees, DivIncome, GainsIncome;
    protected readonly LotService Lots;
    protected readonly StockTransactions Trades;

    protected InvestTestBase()
    {
        InvestmentsModule.Register();
        Book = new Book(Clock, "USD") { CurrentUser = "alice" };
        Usd = Book.DefaultCurrency;
        Acme = Book.Commodities.Add("NASDAQ", "ACME", "Acme Corp", 10000);
        var assets = Book.CreateAccount("Assets", AccountType.Asset);
        Bank = Book.CreateAccount("Bank", AccountType.Bank, parent: assets);
        Broker = Book.CreateAccount("Broker", AccountType.Asset, parent: assets);
        Stock = Book.CreateAccount("ACME", AccountType.Stock, Acme, Broker);
        var expenses = Book.CreateAccount("Expenses", AccountType.Expense);
        Fees = Book.CreateAccount("Commissions", AccountType.Expense, parent: expenses);
        var income = Book.CreateAccount("Income", AccountType.Income);
        DivIncome = Book.CreateAccount("Dividends", AccountType.Income, parent: income);
        GainsIncome = Book.CreateAccount("Capital Gains", AccountType.Income, parent: income);
        Lots = new LotService(Book);
        Trades = new StockTransactions(Book, Lots);
    }

    protected static DateOnly D(int month, int day, int year = 2026) => new(year, month, day);
    protected static Rational R(decimal v) => v;

    /// <summary>Posts a raw trade without any lot handling: positive shares = buy, negative = sell; value is the absolute money amount.</summary>
    protected Split RawTrade(DateOnly date, Rational shares, Rational money, Account? stock = null, Commodity? currency = null, Account? cash = null)
    {
        stock ??= Stock;
        var value = shares.IsPositive ? money : money.Negate();
        var txn = Book.NewTransaction(currency ?? Usd, date, shares.IsPositive ? "buy" : "sell");
        var s = txn.AddSplit(stock, shares, value);
        txn.AddSplit(cash ?? Bank, value.Negate());
        txn.Commit();
        return s;
    }

    protected Split RawStockSplit(DateOnly date, Rational delta)
    {
        var txn = Book.NewTransaction(Usd, date, "split");
        var s = txn.AddSplit(Stock, delta, Rational.Zero);
        s.IsStockSplit = true;
        txn.Commit();
        return s;
    }

    protected Rational RecordedGains(Account stock) =>
        stock.Splits.Where(s => Lots.Gains.IsGainsSplit(s)).Aggregate(Rational.Zero, (a, s) => a + s.Value);
}
