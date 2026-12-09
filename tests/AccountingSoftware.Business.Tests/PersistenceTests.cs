using AccountingSoftware.Core;

namespace AccountingSoftware.Business.Tests;

public class PersistenceTests : TestBook
{
    private (Customer c, Vendor v, Employee e, Job job, Invoice paid, Invoice open, Invoice draft, Invoice bill, TaxTable vat, BillTerm terms) Scenario()
    {
        var vat = NewTaxTable("VAT", (Vat, AmountType.Percent, 20), (CityTax, AmountType.Value, 1));
        var terms = Biz.Save(new BillTerm { Name = "Proximo", Description = "20th of next month", Type = BillTermType.Proximo, DueDays = 20, Cutoff = 19, Discount = 2, DiscountDays = 5 });
        Biz.Options.CompanyName = "My Co";
        Biz.Options.DefaultCustomerTaxTableId = vat.Id;
        Book.SetCounterFormat(BusinessModule.InvoiceCounter, "INV-%04d");
        var c = Biz.Save(new Customer
        {
            Name = "Acme", Notes = "good payer", TermsId = terms.Id, Discount = 2.5m, CreditLimit = 5000, TaxIncluded = TaxIncluded.No,
            Address = new Address { Name = "Acme Inc", Line1 = "1 Road", Email = "ap@acme.test" }, ShippingAddress = new Address { Name = "Depot" },
        });
        var v = Biz.Save(new Vendor { Name = "Supplier", Currency = "CURRENCY::USD", TaxTableId = vat.Id, TaxTableOverride = true });
        var e = Biz.Save(new Employee { Address = new Address { Name = "Eve" }, Username = "eve", CreditCardAccountId = Card.Id, Rate = 42.5m, Workday = 8, Language = "en", Acl = "all" });
        var job = Biz.Save(new Job { Name = "Roof", Reference = "R-1", Owner = c.Ref, Rate = 80 });

        var paid = Biz.NewInvoice(job.Ref);
        paid.BillingId = "PO-1"; paid.DocumentLink = "docs/po-1.pdf";
        var line = Biz.NewEntry(paid);
        line.Description = "Hours"; line.Quantity = new Rational(7, 3); line.AccountId = Services.Id; line.DiscountHow = DiscountHow.PostTax;
        Biz.Post(paid, new PostRequest { PostAccount = Receivable, PostDate = D(6, 3) });
        Biz.PayInvoice(paid, Bank, Biz.GetAmountDue(paid) + 10, D(6, 9), num: "55");

        var open = PostedInvoice(c, 300, D(5, 1), due: D(5, 20));
        var draft = Biz.NewInvoice(c.Ref, creditNote: true);
        Biz.AddEntry(draft, "Return", 1, 12, Sales);
        Biz.Save(draft);

        var bill = Biz.NewInvoice(e.Ref);
        Biz.AddEntry(bill, "Taxi", 1, 40, Travel).Payment = EntryPaymentType.Card;
        var hotel = Biz.AddEntry(bill, "Hotel", 1, 100, Travel);
        hotel.Billable = true; hotel.BillTo = c.Ref;
        bill.ToChargeAmount = 3;
        Biz.Post(bill, new PostRequest { PostAccount = Payable, PostDate = D(6, 5) });
        return (c, v, e, job, paid, open, draft, bill, vat, terms);
    }

    private static void AssertSameState(BusinessService a, BusinessService b)
    {
        Assert.Equal(a.Customers.Count, b.Customers.Count);
        Assert.Equal(a.Vendors.Count, b.Vendors.Count);
        Assert.Equal(a.Employees.Count, b.Employees.Count);
        Assert.Equal(a.Jobs.Count, b.Jobs.Count);
        Assert.Equal(a.BillTerms.Count, b.BillTerms.Count);
        Assert.Equal(a.TaxTables.Count, b.TaxTables.Count);
        Assert.Equal(a.Invoices.Count, b.Invoices.Count);
        Assert.Equal(a.Book.Lots.Count, b.Book.Lots.Count);
        Assert.Equal(a.Book.Transactions.Count, b.Book.Transactions.Count);
        foreach (var x in a.Invoices)
        {
            var y = b.Invoices.Get(x.Id);
            Assert.Equal(x.Number, y.Number);
            Assert.Equal(x.Owner, y.Owner);
            Assert.Equal(x.IsCreditNote, y.IsCreditNote);
            Assert.Equal(x.DateOpened, y.DateOpened);
            Assert.Equal(x.DatePosted, y.DatePosted);
            Assert.Equal(x.PostedTransactionId, y.PostedTransactionId);
            Assert.Equal(x.PostedLotId, y.PostedLotId);
            Assert.Equal(x.PostedFingerprint, y.PostedFingerprint);
            Assert.Equal(x.Entries.Count, y.Entries.Count);
            Assert.Equal(a.GetInvoiceType(x), b.GetInvoiceType(y));
            Assert.Equal(a.GetTotals(x).Total, b.GetTotals(y).Total);
            Assert.Equal(a.GetTotals(x).TaxTotal, b.GetTotals(y).TaxTotal);
            Assert.Equal(a.IsPaid(x), b.IsPaid(y));
            Assert.Equal(a.GetAmountDue(x), b.GetAmountDue(y));
            Assert.Equal(a.GetDueDate(x), b.GetDueDate(y));
            b.Save(y);                                                 // the posted fingerprint still matches after loading
        }
        foreach (var x in a.Customers)
        {
            Assert.Equal(a.GetOwnerBalance(x.Ref), b.GetOwnerBalance(x.Ref));
            Assert.Equal(a.GetOwnerBalance(x.Ref, includePrePayments: true), b.GetOwnerBalance(x.Ref, includePrePayments: true));
        }
        var ra = a.GetAging(); var rb = b.GetAging();
        Assert.Equal(ra.Rows.Select(r => (r.OwnerName, r.Buckets)), rb.Rows.Select(r => (r.OwnerName, r.Buckets)));
        var pa = a.GetAging(new AgingOptions { Receivable = false }); var pb = b.GetAging(new AgingOptions { Receivable = false });
        Assert.Equal(pa.Rows.Select(r => (r.OwnerName, r.Buckets)), pb.Rows.Select(r => (r.OwnerName, r.Buckets)));
    }

    [Fact]
    public void Everything_round_trips_through_the_book_file_format()
    {
        var s = Scenario();
        string json = BookSerializer.Serialize(Book);
        var loadedBook = BookSerializer.Deserialize(json, Clock);
        var loaded = loadedBook.Business();
        loadedBook.CurrentUser = "alice";
        Assert.Equal(json, BookSerializer.Serialize(loadedBook));      // stable
        AssertSameState(Biz, loaded);

        var c = loaded.Customers.Get(s.c.Id);
        Assert.Equal("Acme", c.Name);
        Assert.Equal("000001", c.Number);
        Assert.Equal("good payer", c.Notes);
        Assert.Equal((Rational)2.5m, c.Discount);
        Assert.Equal(new Rational(5000), c.CreditLimit);
        Assert.Equal(TaxIncluded.No, c.TaxIncluded);
        Assert.Equal(s.terms.Id, c.TermsId);
        Assert.Equal("ap@acme.test", c.Address.Email);
        Assert.Equal("Depot", c.ShippingAddress.Name);
        Assert.Equal("alice", c.EnteredBy);
        Assert.Same(loadedBook.FindAccount(Receivable.Id), loaded.GetLastPostedAccount(c.Ref));

        var v = loaded.Vendors.Get(s.v.Id);
        Assert.True(v.TaxTableOverride);
        Assert.Equal(s.vat.Id, v.TaxTableId);
        var e = loaded.Employees.Get(s.e.Id);
        Assert.Equal("Eve", e.Name);
        Assert.Equal("eve", e.Username);
        Assert.Equal(Card.Id, e.CreditCardAccountId);
        Assert.Equal((Rational)42.5m, e.Rate);
        Assert.Equal(new Rational(8), e.Workday);
        var job = loaded.Jobs.Get(s.job.Id);
        Assert.Equal(c.Ref, job.Owner);
        Assert.Equal(new Rational(80), job.Rate);
        Assert.Equal("R-1", job.Reference);

        var terms = loaded.BillTerms.Get(s.terms.Id);
        Assert.Equal(BillTermType.Proximo, terms.Type);
        Assert.Equal(19, terms.Cutoff);
        Assert.Equal(new Rational(2), terms.Discount);
        Assert.NotNull(terms.ChildId);
        Assert.True(loaded.BillTerms.Get(terms.ChildId!.Value).Invisible);
        var vat = loaded.TaxTables.Get(s.vat.Id);
        Assert.Equal(2, vat.Entries.Count);
        Assert.Equal(AmountType.Value, vat.Entries[0].Type);           // City Tax sorts before VAT
        Assert.Equal(new Rational(20), vat.Entries[1].Amount);
        Assert.Equal(vat.Id, loaded.Options.DefaultCustomerTaxTableId);
        Assert.Equal("My Co", loaded.Options.CompanyName);

        var paid = loaded.Invoices.Get(s.paid.Id);
        Assert.Equal("INV-0001", paid.Number);
        Assert.Equal("PO-1", paid.BillingId);
        Assert.Equal("docs/po-1.pdf", paid.DocumentLink);
        var line = Assert.Single(paid.Entries);
        Assert.Equal(new Rational(7, 3), line.Quantity);               // exact rational survives
        Assert.Equal(new Rational(80), line.Price);
        Assert.Equal(DiscountHow.PostTax, line.DiscountHow);
        Assert.Equal((Rational)2.5m, line.Discount);
        Assert.True(loaded.IsPaid(paid));
        Assert.Equal(InvoiceType.CustomerInvoice, loaded.GetInvoiceType(paid));
        var txn = loaded.GetPostedTransaction(paid)!;
        Assert.Equal(BusinessModule.PostedReadOnlyReason, txn.ReadOnlyReason);
        Assert.Equal(BusinessTransactionType.Invoice, loaded.GetTransactionType(txn));
        Assert.Same(paid, loaded.FindInvoiceForTransaction(txn));
        var lot = loaded.GetPostedLot(paid)!;
        Assert.Same(paid, loaded.FindInvoiceForLot(lot));
        Assert.Equal(c.Ref, loaded.GetLotOwner(lot));

        var bill = loaded.Invoices.Get(s.bill.Id);
        Assert.Equal(new Rational(3), bill.ToChargeAmount);
        Assert.Equal(EntryPaymentType.Card, bill.Entries.Single(x => x.Description == "Taxi").Payment);
        Assert.Equal(c.Ref, Assert.Single(loaded.GetBillableEntries(c.Ref)).Entry.BillTo);
        var draft = loaded.Invoices.Get(s.draft.Id);
        Assert.True(draft.IsCreditNote);
        Assert.False(draft.IsPosted);

        // the overpayment is still an open pre-payment of the customer
        var pre = Assert.Single(loaded.GetOpenDocuments(c.Ref, loadedBook.FindAccount(Receivable.Id)!), d => d.Invoice is null);
        Assert.Equal(new Rational(-10), pre.Balance);
        Assert.Equal(BusinessModule.PaymentLotKind, pre.Lot.OwnerKind);
    }

    [Fact]
    public void A_loaded_book_keeps_working_and_enforcing_the_rules()
    {
        var s = Scenario();
        var book = BookSerializer.Deserialize(BookSerializer.Serialize(Book), Clock);
        book.CurrentUser = "bob";
        var biz = book.Business();
        var receivable = book.FindAccount(Receivable.Id)!;
        var c = biz.Customers.Get(s.c.Id);

        // counters continue, hooks are attached
        var draft = biz.Invoices.Get(s.draft.Id);
        var txn = biz.Post(draft, new PostRequest { PostAccount = receivable, AutoPay = true });
        Assert.Equal("bob", txn.EnteredBy);
        Assert.Equal(ErrorCode.Vetoed, Assert.Throws<AccountingException>(() => txn.Delete(overrideReadOnly: true)).Code);
        var open = biz.Invoices.Get(s.open.Id);
        var rest = biz.GetTotals(open).Total - biz.GetTotals(draft).Total;
        Assert.True(biz.IsPaid(draft));
        Assert.Equal(rest, biz.GetAmountDue(open));                    // the open invoice less the credit note
        var next = biz.NewInvoice(c.Ref);
        biz.AddEntry(next, "x", 1, 1, book.FindAccount(Sales.Id)!);
        Assert.Equal("INV-0004", biz.Save(next).Number);
        Assert.Equal("000002", biz.Save(new Customer { Name = "New" }).Number);

        // unpost and pay on the loaded book
        biz.Unpost(biz.Invoices.Get(s.paid.Id));
        Assert.Equal(rest, biz.GetOwnerBalance(c.Ref));
        biz.PayInvoice(open, book.FindAccount(Bank.Id)!, rest, D(6, 15));
        Assert.True(biz.IsPaid(open));
        Assert.Equal(ErrorCode.Vetoed, Assert.Throws<AccountingException>(() => book.DeleteAccount(receivable)).Code);
    }

    [Fact]
    public void A_book_session_saves_and_reopens_business_data()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "session-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "book.json");
            Guid invoiceId;
            using (var session = BookSession.Open(path, SessionOpenMode.Create, new BookSessionOptions { Clock = Clock }))
            {
                var book = session.Book;
                var biz = book.Business();
                var ar = book.CreateAccount("AR", AccountType.Receivable);
                var income = book.CreateAccount("Income", AccountType.Income);
                var bank = book.CreateAccount("Bank", AccountType.Bank);
                var c = biz.Save(new Customer { Name = "Acme" });
                var inv = biz.NewInvoice(c.Ref);
                biz.AddEntry(inv, "Work", 2, 12.5m, income);
                biz.Post(inv, new PostRequest { PostAccount = ar });
                biz.PayInvoice(inv, bank, 10, D(6, 15));
                invoiceId = inv.Id;
                session.Save();
            }
            using (var session = BookSession.Open(path, SessionOpenMode.Normal, new BookSessionOptions { Clock = Clock }))
            {
                var biz = session.Book.Business();
                var inv = biz.Invoices.Get(invoiceId);
                Assert.Equal(new Rational(25), biz.GetTotals(inv).Total);
                Assert.Equal(new Rational(15), biz.GetAmountDue(inv));
                Assert.Equal("Acme", biz.NameOf(inv.Owner));
                Assert.Equal(new Rational(15), Assert.Single(biz.GetAging().Rows).Buckets.Total);
            }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Register_is_idempotent_and_exposes_the_discriminators()
    {
        BusinessModule.Register();
        BusinessModule.Register();
        Assert.Equal(typeof(Invoice), BookSerializer.GetModuleType(BusinessModule.InvoiceDiscriminator));
        Assert.Equal("business.customer", BookSerializer.GetDiscriminator(typeof(Customer)));
        Assert.Contains("business", Book.AttachedModules);
        Assert.Same(Biz, Book.Business());
    }
}
