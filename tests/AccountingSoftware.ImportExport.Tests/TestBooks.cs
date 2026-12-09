using AccountingSoftware.Core;

namespace AccountingSoftware.ImportExport.Tests;

/// <summary>A small chart of accounts shared by the tests.</summary>
internal sealed class TestBook
{
    public ManualClock Clock { get; } = new(2026, 6, 15);
    public Book Book { get; }
    public Account Assets, Bank, Savings, Expenses, Food, Fuel, Income, Salary, Liabilities, Visa;

    public TestBook()
    {
        ImportExportModule.Register();
        Book = new Book(Clock, "USD") { CurrentUser = "alice" };
        Assets = Book.CreateAccount("Assets", AccountType.Asset);
        Bank = Book.CreateAccount("Bank", AccountType.Bank, parent: Assets);
        Savings = Book.CreateAccount("Savings", AccountType.Bank, parent: Assets);
        Expenses = Book.CreateAccount("Expenses", AccountType.Expense);
        Food = Book.CreateAccount("Food", AccountType.Expense, parent: Expenses);
        Fuel = Book.CreateAccount("Fuel", AccountType.Expense, parent: Expenses);
        Income = Book.CreateAccount("Income", AccountType.Income);
        Salary = Book.CreateAccount("Salary", AccountType.Income, parent: Income);
        Liabilities = Book.CreateAccount("Liabilities", AccountType.Liability);
        Visa = Book.CreateAccount("Visa", AccountType.Credit, parent: Liabilities);
    }

    public static Rational R(string s) => Rational.Parse(s);

    public ImportDraft Draft(Account account, string amount, DateOnly date, string description, string? onlineId = null, string num = "", string memo = "")
    {
        var d = new ImportDraft { PostedDate = date, Description = description, Currency = Book.DefaultCurrency, Num = num, Source = "test" };
        var s = d.AddSplit(account, R(amount), R(amount), memo);
        s.OnlineId = onlineId;
        return d;
    }
}
