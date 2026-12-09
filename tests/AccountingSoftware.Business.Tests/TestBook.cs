using AccountingSoftware.Core;

namespace AccountingSoftware.Business.Tests;

/// <summary>A small book with the accounts the business tests need.</summary>
public class TestBook
{
    public readonly ManualClock Clock = new(2026, 6, 15);
    public readonly Book Book;
    public readonly BusinessService Biz;
    public readonly Account Receivable, Payable, Sales, Services, Supplies, Travel, Bank, Vat, VatIn, CityTax, Card, BadDebt;

    public TestBook()
    {
        BusinessModule.Register();
        Book = new Book(Clock, "USD") { CurrentUser = "alice" };
        Biz = Book.Business();
        var assets = Book.CreateAccount("Assets", AccountType.Asset);
        Bank = Book.CreateAccount("Bank", AccountType.Bank, parent: assets);
        Receivable = Book.CreateAccount("Accounts Receivable", AccountType.Receivable, parent: assets);
        VatIn = Book.CreateAccount("VAT Paid", AccountType.Asset, parent: assets);
        var liabilities = Book.CreateAccount("Liabilities", AccountType.Liability);
        Payable = Book.CreateAccount("Accounts Payable", AccountType.Payable, parent: liabilities);
        Vat = Book.CreateAccount("VAT", AccountType.Liability, parent: liabilities);
        CityTax = Book.CreateAccount("City Tax", AccountType.Liability, parent: liabilities);
        Card = Book.CreateAccount("Company Card", AccountType.Credit, parent: liabilities);
        var income = Book.CreateAccount("Income", AccountType.Income);
        Sales = Book.CreateAccount("Sales", AccountType.Income, parent: income);
        Services = Book.CreateAccount("Services", AccountType.Income, parent: income);
        var expenses = Book.CreateAccount("Expenses", AccountType.Expense);
        Supplies = Book.CreateAccount("Supplies", AccountType.Expense, parent: expenses);
        Travel = Book.CreateAccount("Travel", AccountType.Expense, parent: expenses);
        BadDebt = Book.CreateAccount("Bad Debt", AccountType.Expense, parent: expenses);
    }

    public static DateOnly D(int month, int day, int year = 2026) => new(year, month, day);

    public Customer NewCustomer(string name = "Acme") => Biz.Save(new Customer { Name = name });
    public Vendor NewVendor(string name = "Supplier") => Biz.Save(new Vendor { Name = name });
    public Employee NewEmployee(string name = "Eve", bool withCard = true) =>
        Biz.Save(new Employee { Address = new Address { Name = name }, CreditCardAccountId = withCard ? Card.Id : null });

    public TaxTable NewTaxTable(string name, params (Account Account, AmountType Type, Rational Amount)[] entries) =>
        Biz.Save(new TaxTable { Name = name, Entries = entries.Select(e => new TaxTableEntry { AccountId = e.Account.Id, Type = e.Type, Amount = e.Amount }).ToList() });

    /// <summary>A posted customer invoice with one line of the given net amount, without tax.</summary>
    public Invoice PostedInvoice(Customer customer, Rational amount, DateOnly? postDate = null, bool creditNote = false, DateOnly? due = null)
    {
        var inv = Biz.NewInvoice(customer.Ref, creditNote);
        Biz.AddEntry(inv, "Work", 1, amount, Sales);
        Biz.Post(inv, new PostRequest { PostAccount = Receivable, PostDate = postDate ?? D(6, 1), DueDate = due, AutoPay = false });
        return inv;
    }

    /// <summary>A posted vendor bill with one line of the given net amount, without tax.</summary>
    public Invoice PostedBill(Vendor vendor, Rational amount, DateOnly? postDate = null, bool creditNote = false, DateOnly? due = null)
    {
        var bill = Biz.NewInvoice(vendor.Ref, creditNote);
        Biz.AddEntry(bill, "Goods", 1, amount, Supplies);
        Biz.Post(bill, new PostRequest { PostAccount = Payable, PostDate = postDate ?? D(6, 1), DueDate = due, AutoPay = false });
        return bill;
    }

    public Rational LotBalance(Invoice inv) => Biz.GetPostedLot(inv)!.GetBalance(Book);

    public static Rational Value(Transaction t, Account a) => t.Splits.Where(s => ReferenceEquals(s.Account, a)).Aggregate(Rational.Zero, (x, s) => x + s.Value);
}
