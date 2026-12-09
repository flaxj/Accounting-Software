using AccountingSoftware.Business;
using AccountingSoftware.Core;
using AccountingSoftware.Investments;
using AccountingSoftware.Scheduling;
using static AccountingSoftware.Reports.Tests.SampleBook;

namespace AccountingSoftware.Reports.Tests;

/// <summary>The sample book plus customers, a vendor, invoices and payments.</summary>
internal sealed class BusinessScenario
{
    public SampleBook S { get; } = new();
    public Book Book => S.Book;
    public Account Receivable, Payable, Sales, Supplies, Vat;
    public Customer Acme, Beta;
    public Vendor Paper;
    public Invoice Invoice1, Invoice2, BetaInvoice, Bill;

    public BusinessScenario()
    {
        Receivable = Book.CreateAccount("Receivable", AccountType.Receivable, parent: S.Assets);
        Payable = Book.CreateAccount("Payable", AccountType.Payable, parent: S.Liabilities);
        Vat = Book.CreateAccount("VAT", AccountType.Liability, parent: S.Liabilities);
        Sales = Book.CreateAccount("Sales", AccountType.Income, parent: S.Income);
        Supplies = Book.CreateAccount("Supplies", AccountType.Expense, parent: S.Expenses);
        Book.Slots.Set("business.company.name", "Example Ltd");
        var biz = Book.Business();
        Acme = biz.Save(new Customer { Name = "Acme Ltd" });
        Beta = biz.Save(new Customer { Name = "Beta Inc" });
        Paper = biz.Save(new Vendor { Name = "Paper Co" });
        var vat = biz.Save(new TaxTable { Name = "VAT 20", Entries = { new TaxTableEntry { AccountId = Vat.Id, Type = AmountType.Percent, Amount = 20 } } });

        Invoice1 = biz.NewInvoice(Acme.Ref);
        var line = biz.NewEntry(Invoice1);
        line.Description = "Consulting"; line.Quantity = 3; line.Price = 100; line.AccountId = Sales.Id;
        line.Taxable = true; line.TaxTableId = vat.Id; line.TaxIncluded = false;
        biz.Save(Invoice1);
        biz.Post(Invoice1, new PostRequest { PostAccount = Receivable, PostDate = D(3, 1), DueDate = D(3, 31) });
        biz.PayInvoice(Invoice1, S.Bank, 100, D(4, 10));

        Invoice2 = biz.NewInvoice(Acme.Ref);
        line = biz.NewEntry(Invoice2);
        line.Description = "Training"; line.Quantity = 1; line.Price = 500; line.AccountId = Sales.Id; line.Taxable = false;
        biz.Save(Invoice2);
        biz.Post(Invoice2, new PostRequest { PostAccount = Receivable, PostDate = D(6, 1), DueDate = D(7, 1) });

        BetaInvoice = biz.NewInvoice(Beta.Ref);
        line = biz.NewEntry(BetaInvoice);
        line.Description = "Audit"; line.Quantity = 2; line.Price = 100; line.AccountId = Sales.Id; line.Taxable = false;
        biz.Save(BetaInvoice);
        biz.Post(BetaInvoice, new PostRequest { PostAccount = Receivable, PostDate = D(1, 10), DueDate = D(1, 10) });

        Bill = biz.NewInvoice(Paper.Ref);
        line = biz.NewEntry(Bill);
        line.Description = "Paper"; line.Quantity = 4; line.Price = 50; line.AccountId = Supplies.Id; line.Taxable = false;
        biz.Save(Bill);
        biz.Post(Bill, new PostRequest { PostAccount = Payable, PostDate = D(5, 20), DueDate = D(5, 20) });
        biz.PayInvoice(Bill, S.Bank, 150, D(6, 11));
    }
}

/// <summary>The sample book plus one stock: buy 100 @ 10, sell 40 @ 15, dividend 30, price 12 on 1 June.</summary>
internal sealed class InvestmentScenario
{
    public SampleBook S { get; } = new();
    public Book Book => S.Book;
    public Commodity Acme;
    public Account Broker, Stock, Gains, Dividends;

    public InvestmentScenario()
    {
        Acme = Book.Commodities.Add("NASDAQ", "ACME", "Acme Corp", 10000);
        Broker = Book.CreateAccount("Broker", AccountType.Asset, parent: S.Assets);
        Stock = Book.CreateAccount("ACME", AccountType.Stock, Acme, Broker);
        Gains = Book.CreateAccount("Capital Gains", AccountType.Income, parent: S.Income);
        Dividends = Book.CreateAccount("Dividends", AccountType.Income, parent: S.Income);
        var trades = new StockTransactions(Book, new LotService(Book));
        trades.Buy(Stock, S.Bank, D(1, 5), shares: 100, pricePerShare: 10);
        trades.Sell(Stock, S.Bank, D(3, 5), 40, 15, gainsAccount: Gains);
        trades.Dividend(Stock, S.Bank, Dividends, D(4, 20), 30);
        Book.Prices.Add(Acme, S.Usd, D(6, 1), 12);
    }
}

/// <summary>The sample book plus a monthly 2026 budget.</summary>
internal sealed class BudgetScenario
{
    public SampleBook S { get; } = new();
    public Book Book => S.Book;
    public Budget Budget;
    public BudgetService Service;

    public BudgetScenario()
    {
        Service = new BudgetService(Book);
        Budget = Service.Create("Household 2026", Recurrence.Create(1, PeriodType.Month, D(1, 1)), numPeriods: 12);
        for (int p = 0; p < 6; p++)
        {
            Service.SetValue(Budget, S.Salary, p, -3000);     // natural sign: income budgets are negative
            Service.SetValue(Budget, S.Food, p, 300);
            Service.SetValue(Budget, S.Rent, p, 1000);
        }
    }
}
