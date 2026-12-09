using AccountingSoftware.Core;

namespace AccountingSoftware.Reconciliation.Tests;

/// <summary>A small book used by most tests: today is 2026-06-15.</summary>
internal sealed class Fixture
{
    public ManualClock Clock { get; } = new(2026, 6, 15);
    public Book Book { get; }
    public Account Assets { get; }
    public Account Bank { get; }
    public Account Savings { get; }
    public Account Expenses { get; }
    public Account Food { get; }
    public Account Interest { get; }
    public Account Income { get; }
    public Account Salary { get; }
    public Account Liabilities { get; }
    public Account Card { get; }
    public Account Equity { get; }

    public Fixture()
    {
        ReconciliationModule.Register();
        Book = new Book(Clock, "USD") { CurrentUser = "alice" };
        Assets = Book.CreateAccount("Assets", AccountType.Asset);
        Bank = Book.CreateAccount("Bank", AccountType.Bank, parent: Assets);
        Savings = Book.CreateAccount("Savings", AccountType.Bank, parent: Assets);
        Expenses = Book.CreateAccount("Expenses", AccountType.Expense);
        Food = Book.CreateAccount("Food", AccountType.Expense, parent: Expenses);
        Interest = Book.CreateAccount("Interest", AccountType.Expense, parent: Expenses);
        Income = Book.CreateAccount("Income", AccountType.Income);
        Salary = Book.CreateAccount("Salary", AccountType.Income, parent: Income);
        Liabilities = Book.CreateAccount("Liabilities", AccountType.Liability);
        Card = Book.CreateAccount("Card", AccountType.Credit, parent: Liabilities);
        Equity = Book.CreateAccount("Equity", AccountType.Equity);
    }

    public static Rational R(string text) => Rational.Parse(text);
    public static DateOnly D(int y, int m, int d) => new(y, m, d);

    /// <summary>Posts "to +amount, from -amount" and returns the split in <paramref name="to"/>.</summary>
    public Split Post(DateOnly date, string description, Account to, Account from, string amount)
    {
        var t = Book.Post(date, description, (to, R(amount)), (from, R(amount).Negate()));
        return t.FindSplit(to)!;
    }

    /// <summary>Deposit into the bank from salary; returns the bank split.</summary>
    public Split Deposit(DateOnly date, string amount, string description = "Deposit") => Post(date, description, Bank, Salary, amount);

    /// <summary>Payment out of the bank to food; returns the bank split.</summary>
    public Split Spend(DateOnly date, string amount, string description = "Groceries")
    {
        var t = Book.Post(date, description, (Food, R(amount)), (Bank, R(amount).Negate()));
        return t.FindSplit(Bank)!;
    }
}
