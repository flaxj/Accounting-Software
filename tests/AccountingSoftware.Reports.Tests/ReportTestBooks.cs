using AccountingSoftware.Core;

namespace AccountingSoftware.Reports.Tests;

/// <summary>A small household book with hand-checkable figures, shared by the report tests.</summary>
internal sealed class SampleBook
{
    public static DateOnly D(int month, int day, int year = 2026) => new(year, month, day);
    public static Rational R(decimal v) => v;

    public Book Book { get; }
    public Commodity Usd { get; }
    public Commodity Eur { get; }
    public Account Assets, Bank, Cash, EuroBank, Liabilities, CreditCard, Income, Salary, Interest, Expenses, Food, Rent, Equity, Opening;

    public SampleBook(bool withTransactions = true)
    {
        ReportsModule.Register();
        Book = new Book(new ManualClock(2026, 6, 15));
        Book.CurrentUser = "tester";
        Usd = Book.DefaultCurrency;
        Eur = Book.Commodities.Currency("EUR");
        Assets = Book.CreateAccount("Assets", AccountType.Asset, code: "1000");
        Bank = Book.CreateAccount("Bank", AccountType.Bank, parent: Assets, code: "1010");
        Cash = Book.CreateAccount("Cash", AccountType.Cash, parent: Assets, code: "1020");
        EuroBank = Book.CreateAccount("Euro Bank", AccountType.Bank, Eur, Assets, code: "1030");
        Liabilities = Book.CreateAccount("Liabilities", AccountType.Liability, code: "2000");
        CreditCard = Book.CreateAccount("Credit Card", AccountType.Credit, parent: Liabilities, code: "2010");
        Income = Book.CreateAccount("Income", AccountType.Income, code: "4000");
        Salary = Book.CreateAccount("Salary", AccountType.Income, parent: Income, code: "4010");
        Interest = Book.CreateAccount("Interest", AccountType.Income, parent: Income, code: "4020");
        Expenses = Book.CreateAccount("Expenses", AccountType.Expense, code: "5000");
        Food = Book.CreateAccount("Food", AccountType.Expense, parent: Expenses, code: "5010");
        Rent = Book.CreateAccount("Rent", AccountType.Expense, parent: Expenses, code: "5020");
        Equity = Book.CreateAccount("Equity", AccountType.Equity, code: "3000");
        Opening = Book.CreateAccount("Opening Balances", AccountType.Equity, parent: Equity, code: "3010");
        if (!withTransactions) return;

        Book.Post(D(12, 31, 2025), "Opening balance", (Bank, 10000), (Opening, -10000));
        Book.Post(D(1, 15), "Salary January", (Bank, 3000), (Salary, -3000));
        Book.Post(D(1, 20), "Groceries", (Food, 200), (Bank, -200));
        Book.Post(D(2, 1), "Rent February", (Rent, 1000), (Bank, -1000));
        Book.Post(D(2, 10), "Restaurant", (Food, 150), (CreditCard, -150));
        var fx = Book.NewTransaction(Usd, D(3, 1), "Buy euros");
        fx.AddSplit(EuroBank, 500, 550);
        fx.AddSplit(Bank, -550);
        fx.Commit();
        Book.Post(D(3, 15), "Bank interest", (Bank, 25), (Interest, -25));
        Book.Post(D(4, 1), "Cash withdrawal", (Cash, 100), (Bank, -100));
        Book.Post(D(5, 5), "Salary May", (Bank, 3000), (Salary, -3000));
        Book.Prices.Add(Eur, Usd, D(3, 1), R(1.10m));
        Book.Prices.Add(Eur, Usd, D(6, 1), R(1.20m));
    }

    public ReportResult Run(string id, Action<ReportOptions>? configure = null) => ReportRegistry.Default.Run(Book, id, configure);

    public static string Text(ReportResult r) => ReportRegistry.Default.Export(r, "text");
}
