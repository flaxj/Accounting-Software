using AccountingSoftware.Core;

namespace AccountingSoftware.Core.Tests;

/// <summary>Shared fixture: a small chart of accounts on a deterministic clock (today = 2026-06-15).</summary>
internal sealed class Fx
{
    public ManualClock Clock { get; } = new(2026, 6, 15);
    public Book Book { get; }
    public Commodity Usd { get; }
    public Commodity Eur { get; }
    public Account Assets, Bank, Cash, Expenses, Food, Income, Salary, Equity, Opening, Liabilities, Card;

    public Fx()
    {
        Book = new Book(Clock) { CurrentUser = "alice" };
        Usd = Book.Commodities.Currency("USD");
        Eur = Book.Commodities.Currency("EUR");
        Assets = Book.CreateAccount("Assets", AccountType.Asset);
        Bank = Book.CreateAccount("Bank", AccountType.Bank, parent: Assets, code: "1010");
        Cash = Book.CreateAccount("Cash", AccountType.Cash, parent: Assets, code: "1020");
        Expenses = Book.CreateAccount("Expenses", AccountType.Expense);
        Food = Book.CreateAccount("Food", AccountType.Expense, parent: Expenses);
        Income = Book.CreateAccount("Income", AccountType.Income);
        Salary = Book.CreateAccount("Salary", AccountType.Income, parent: Income);
        Equity = Book.CreateAccount("Equity", AccountType.Equity);
        Opening = Book.CreateAccount("Opening Balances", AccountType.Equity, parent: Equity);
        Liabilities = Book.CreateAccount("Liabilities", AccountType.Liability);
        Card = Book.CreateAccount("Card", AccountType.Credit, parent: Liabilities);
    }

    public static DateOnly D(int month, int day, int year = 2026) => new(year, month, day);
    public static Rational R(decimal v) => v;

    public static AccountingException Throws(ErrorCode code, Action action)
    {
        var ex = Assert.Throws<AccountingException>(action);
        Assert.Equal(code, ex.Code);
        return ex;
    }
}
