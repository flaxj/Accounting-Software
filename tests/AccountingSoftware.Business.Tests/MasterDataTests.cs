using AccountingSoftware.Core;

namespace AccountingSoftware.Business.Tests;

public class MasterDataTests : TestBook
{
    [Fact]
    public void Blank_numbers_come_from_per_type_counters()
    {
        var c1 = NewCustomer("A"); var c2 = NewCustomer("B"); var v = NewVendor(); var e = NewEmployee();
        var j = Biz.Save(new Job { Name = "Roof", Owner = c1.Ref });
        Assert.Equal("000001", c1.Number);
        Assert.Equal("000002", c2.Number);
        Assert.Equal("000001", v.Number);
        Assert.Equal("000001", e.Number);
        Assert.Equal("000001", j.Number);
        Assert.Equal("alice", c1.EnteredBy);
    }

    [Fact]
    public void Counter_format_is_configurable_and_explicit_numbers_are_kept()
    {
        Book.SetCounterFormat(BusinessModule.CustomerCounter, "C-%04d");
        Assert.Equal("C-0001", NewCustomer().Number);
        Assert.Equal("X9", Biz.Save(new Customer { Name = "N", Number = "X9" }).Number);
    }

    [Fact]
    public void Customer_validation()
    {
        Assert.Equal(ErrorCode.InvalidArgument, Assert.Throws<AccountingException>(() => Biz.Save(new Customer { Name = " " })).Code);
        Assert.Equal(ErrorCode.InvalidArgument, Assert.Throws<AccountingException>(() => Biz.Save(new Customer { Name = "A", Discount = 101 })).Code);
        Assert.Equal(ErrorCode.InvalidArgument, Assert.Throws<AccountingException>(() => Biz.Save(new Customer { Name = "A", CreditLimit = -1 })).Code);
        Assert.Equal(ErrorCode.InvalidArgument, Assert.Throws<AccountingException>(() => Biz.Save(new Customer { Name = "A", Currency = "CURRENCY::ZZZ" })).Code);
        Assert.Equal(0, Biz.Customers.Count);
        var c = Biz.Save(new Customer { Name = "A", Discount = 100 });
        Assert.Equal("CURRENCY::USD", c.Currency);
    }

    [Fact]
    public void Vendor_employee_and_job_validation()
    {
        Assert.Throws<AccountingException>(() => Biz.Save(new Vendor()));
        Assert.Throws<AccountingException>(() => Biz.Save(new Employee()));
        Assert.Throws<AccountingException>(() => Biz.Save(new Job { Name = "J" }));
        var e = NewEmployee();
        Assert.Throws<AccountingException>(() => Biz.Save(new Job { Name = "J", Owner = e.Ref }));
        var c = NewCustomer();
        Assert.Throws<AccountingException>(() => Biz.Save(new Job { Name = "", Owner = c.Ref }));
        Assert.Equal("Eve", e.Name);
    }

    [Fact]
    public void A_job_resolves_to_its_end_owner()
    {
        var eur = Book.Commodities.Currency("EUR");
        var v = Biz.Save(new Vendor { Name = "V", Currency = eur.UniqueName });
        var job = Biz.Save(new Job { Name = "J", Owner = v.Ref });
        Assert.Equal(v.Ref, Biz.EndOwnerOf(job.Ref));
        Assert.Equal(v.Ref, Biz.EndOwnerOf(v.Ref));
        Assert.Same(eur, Biz.CurrencyOf(job.Ref));
        Assert.Equal(AccountType.Payable, Biz.PostAccountTypeFor(job.Ref));
        Assert.Equal(AccountType.Receivable, Biz.PostAccountTypeFor(NewCustomer().Ref));
        Assert.Single(Biz.JobsOf(v.Ref));
        Assert.Equal("J", Biz.NameOf(job.Ref));
    }

    [Fact]
    public void Referenced_owners_cannot_be_deleted()
    {
        var c = NewCustomer();
        var job = Biz.Save(new Job { Name = "J", Owner = c.Ref });
        Assert.Equal(ErrorCode.InvalidState, Assert.Throws<AccountingException>(() => Biz.Delete(c)).Code);
        Biz.Delete(job);
        var inv = Biz.Save(Biz.NewInvoice(c.Ref));
        Assert.Throws<AccountingException>(() => Biz.Delete(c));
        Biz.Delete(inv);
        Biz.Delete(c);
        Assert.Equal(0, Biz.Customers.Count);
    }

    [Theory]
    [InlineData(6, 14, 7, 20)]   // on or before the cutoff: next month
    [InlineData(6, 19, 7, 20)]
    [InlineData(6, 22, 8, 20)]   // after the cutoff: the month after
    [InlineData(12, 22, 2, 20)]  // wraps the year
    public void Proximo_terms_with_cutoff_19_and_due_day_20(int month, int day, int dueMonth, int dueDay)
    {
        var t = new BillTerm { Name = "P", Type = BillTermType.Proximo, DueDays = 20, Cutoff = 19 };
        var due = t.ComputeDueDate(D(month, day));
        Assert.Equal(dueMonth, due.Month);
        Assert.Equal(dueDay, due.Day);
        Assert.Equal(month == 12 ? 2027 : 2026, due.Year);
    }

    [Fact]
    public void Proximo_cutoff_zero_or_negative_counts_from_month_end_and_due_day_is_clamped()
    {
        var last = new BillTerm { Type = BillTermType.Proximo, DueDays = 31, Cutoff = 0 };
        Assert.Equal(D(2, 28), last.ComputeDueDate(D(1, 31)));          // 31 <= 31: next month, clamped to Feb 28
        var minus3 = new BillTerm { Type = BillTermType.Proximo, DueDays = 10, Cutoff = -3 };
        Assert.Equal(D(7, 10), minus3.ComputeDueDate(D(6, 27)));        // 27 <= 30-3
        Assert.Equal(D(8, 10), minus3.ComputeDueDate(D(6, 28)));
    }

    [Fact]
    public void Day_terms_and_no_terms()
    {
        var t = Biz.Save(new BillTerm { Name = "Net 30", DueDays = 30 });
        Assert.Equal(D(7, 1), t.ComputeDueDate(D(6, 1)));
        Assert.Equal(D(7, 1), Biz.ComputeDueDate(t.Id, D(6, 1)));
        Assert.Equal(D(6, 1), Biz.ComputeDueDate(null, D(6, 1)));
    }

    [Fact]
    public void Bill_term_validation_and_delete()
    {
        Assert.Throws<AccountingException>(() => Biz.Save(new BillTerm { Name = "" }));
        Assert.Throws<AccountingException>(() => Biz.Save(new BillTerm { Name = "x", DueDays = -1 }));
        Assert.Throws<AccountingException>(() => Biz.Save(new BillTerm { Name = "x", Type = BillTermType.Proximo, DueDays = 0 }));
        var t = Biz.Save(new BillTerm { Name = "Net 30", DueDays = 30 });
        Assert.Equal(ErrorCode.Duplicate, Assert.Throws<AccountingException>(() => Biz.Save(new BillTerm { Name = "Net 30" })).Code);
        var c = Biz.Save(new Customer { Name = "A", TermsId = t.Id });
        Assert.Equal(1, Biz.ReferenceCount(t));
        Assert.Throws<AccountingException>(() => Biz.Delete(t));
        c.TermsId = null; Biz.Save(c);
        Biz.Delete(t);
        Assert.Empty(Biz.VisibleBillTerms);
    }

    [Fact]
    public void Frozen_copies_are_created_once_and_detached_by_an_edit()
    {
        var t = NewTaxTable("VAT", (Vat, AmountType.Percent, 20));
        var f1 = Biz.GetFrozenCopy(t);
        Assert.NotSame(t, f1);
        Assert.True(f1.Invisible);
        Assert.Equal(t.Id, f1.ParentId);
        Assert.Same(f1, Biz.GetFrozenCopy(t));
        Assert.Same(f1, Biz.GetFrozenCopy(f1));
        Assert.Single(Biz.VisibleTaxTables);
        Assert.Equal(ErrorCode.ReadOnly, Assert.Throws<AccountingException>(() => Biz.Save(f1)).Code);

        t.Entries[0].Amount = 25;
        Biz.Save(t);
        Assert.Null(t.ChildId);
        var f2 = Biz.GetFrozenCopy(t);
        Assert.NotSame(f1, f2);
        Assert.Equal(new Rational(20), f1.Entries[0].Amount);
        Assert.Equal(new Rational(25), f2.Entries[0].Amount);

        var term = Biz.Save(new BillTerm { Name = "Net 10", DueDays = 10 });
        var ft = Biz.GetFrozenCopy(term);
        Assert.Same(ft, Biz.GetFrozenCopy(term));
        term.DueDays = 15; Biz.Save(term);
        Assert.Equal(10, ft.DueDays);
        Assert.NotSame(ft, Biz.GetFrozenCopy(term));
        Assert.Single(Biz.VisibleBillTerms);
    }

    [Fact]
    public void Tax_table_entries_are_sorted_by_account_name_and_validated()
    {
        var t = NewTaxTable("Mixed", (Vat, AmountType.Percent, 20), (CityTax, AmountType.Value, 1));
        Assert.Equal(CityTax.Id, t.Entries[0].AccountId);
        Assert.Throws<AccountingException>(() => Biz.Save(new TaxTable { Name = "Bad", Entries = { new TaxTableEntry { AccountId = Guid.NewGuid(), Amount = 1 } } }));
        Assert.Throws<AccountingException>(() => Biz.Save(new TaxTable { Name = "Bad", Entries = { new TaxTableEntry { AccountId = Vat.Id, Amount = -1 } } }));
        Assert.Throws<AccountingException>(() => Biz.Save(new TaxTable { Name = "Mixed" }));
        Biz.Options.DefaultCustomerTaxTableId = t.Id;
        Assert.Equal(1, Biz.ReferenceCount(t));
        Assert.Throws<AccountingException>(() => Biz.Delete(t));
        Biz.Options.DefaultCustomerTaxTableId = null;
        Biz.Delete(t);
    }

    [Fact]
    public void Company_information_and_preferences_are_book_options()
    {
        var o = Biz.Options;
        Assert.Equal("", o.CompanyName);
        Assert.True(o.AccumulateSplits);
        Assert.False(o.AutoPayInvoices);
        Assert.Equal(7, o.DueDaysInAdvance);
        o.CompanyName = "My Co"; o.CompanyAddress = "1 Main St\nSpringfield"; o.CompanyId = "VAT123"; o.CompanyPhone = "555";
        o.CompanyEmail = "a@b.c"; o.CompanyWebsite = "https://x"; o.CompanyFax = "556"; o.CompanyContactPerson = "Al";
        o.AutoPayBills = true; o.AccumulateSplits = false; o.DueDaysInAdvance = 3; o.NotifyWhenDue = true; o.InvoiceTaxIncluded = true;
        Assert.Equal("My Co", Book.Slots.GetString("business.company.name"));
        var loaded = BookSerializer.Deserialize(BookSerializer.Serialize(Book), Clock).Business().Options;
        var info = loaded.GetCompanyInfo();
        Assert.Equal("My Co", info.Name);
        Assert.Equal("1 Main St\nSpringfield", info.Address);
        Assert.Equal("VAT123", info.Id);
        Assert.Equal("Al", info.ContactPerson);
        Assert.True(loaded.AutoPayBills);
        Assert.False(loaded.AccumulateSplits);
        Assert.True(loaded.NotifyWhenDue);
        Assert.True(loaded.InvoiceTaxIncluded);
        Assert.Equal(3, loaded.DueDaysInAdvance);
    }

    [Fact]
    public void Accounts_used_by_business_data_cannot_be_deleted()
    {
        NewTaxTable("VAT", (Vat, AmountType.Percent, 20));
        Assert.Equal(ErrorCode.Vetoed, Assert.Throws<AccountingException>(() => Book.DeleteAccount(Vat)).Code);
        NewEmployee();
        Assert.Equal(ErrorCode.Vetoed, Assert.Throws<AccountingException>(() => Book.DeleteAccount(Card)).Code);
        var inv = Biz.NewInvoice(NewCustomer().Ref);
        Biz.AddEntry(inv, "x", 1, 10, Services);
        Biz.Save(inv);
        Assert.Equal(ErrorCode.Vetoed, Assert.Throws<AccountingException>(() => Book.DeleteAccount(Services)).Code);
        Biz.Post(inv, new PostRequest { PostAccount = Receivable });
        Assert.Equal(ErrorCode.Vetoed, Assert.Throws<AccountingException>(() => Book.DeleteAccount(Receivable)).Code);
        Book.DeleteAccount(Travel);
    }

    [Fact]
    public void Merging_duplicate_accounts_re_points_business_references()
    {
        var duplicate = Book.CreateAccount("Sales", AccountType.Income, parent: Sales.Parent);
        var table = NewTaxTable("Odd", (duplicate, AmountType.Percent, 5));
        var inv = Biz.NewInvoice(NewCustomer().Ref);
        var entry = Biz.AddEntry(inv, "x", 1, 10, duplicate);
        Biz.Save(inv);
        Assert.Equal(1, Sales.Parent!.MergeDuplicateChildren());
        Assert.Equal(Sales.Id, entry.AccountId);
        Assert.Equal(Sales.Id, table.Entries[0].AccountId);
        Assert.Equal(new Rational(-10), Value(Biz.Post(inv, new PostRequest { PostAccount = Receivable }), Sales));
    }

    [Fact]
    public void Work_is_attributed_to_the_acting_user_of_the_kernel_gate()
    {
        var c = Book.Execute("bob", b => b.Business().Save(new Customer { Name = "Bobs" }));
        Assert.Equal("bob", c.EnteredBy);
        var txn = Book.Execute("carol", b =>
        {
            var inv = Biz.NewInvoice(c.Ref);
            Biz.AddEntry(inv, "x", 1, 10, Sales);
            return Biz.Post(inv, new PostRequest { PostAccount = Receivable });
        });
        Assert.Equal("carol", txn.EnteredBy);
        Assert.Equal("carol", Biz.Invoices.Single().ModifiedBy);
        Assert.Contains(Book.Journal.Entries, j => j.Category == "business.invoice.posted" && j.User == "carol");
    }
}
