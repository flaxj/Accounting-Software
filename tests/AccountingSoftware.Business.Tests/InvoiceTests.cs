using AccountingSoftware.Core;

namespace AccountingSoftware.Business.Tests;

public class InvoiceTests : TestBook
{
    [Fact]
    public void Document_type_follows_end_owner_and_credit_note_flag()
    {
        var c = NewCustomer(); var v = NewVendor(); var e = NewEmployee();
        var job = Biz.Save(new Job { Name = "J", Owner = v.Ref });
        Assert.Equal(InvoiceType.CustomerInvoice, Biz.GetInvoiceType(Biz.NewInvoice(c.Ref)));
        Assert.Equal(InvoiceType.CustomerCreditNote, Biz.GetInvoiceType(Biz.NewInvoice(c.Ref, true)));
        Assert.Equal(InvoiceType.VendorBill, Biz.GetInvoiceType(Biz.NewInvoice(job.Ref)));
        Assert.Equal(InvoiceType.VendorCreditNote, Biz.GetInvoiceType(Biz.NewInvoice(v.Ref, true)));
        Assert.Equal(InvoiceType.EmployeeVoucher, Biz.GetInvoiceType(Biz.NewInvoice(e.Ref)));
        Assert.Equal(InvoiceType.EmployeeCreditNote, Biz.GetInvoiceType(Biz.NewInvoice(e.Ref, true)));
        Assert.Equal("Invoice", Biz.TypeString(Biz.NewInvoice(c.Ref)));
        Assert.Equal("Bill", Biz.TypeString(Biz.NewInvoice(v.Ref)));
        Assert.Equal("Expense", Biz.TypeString(Biz.NewInvoice(e.Ref)));
        Assert.Equal("Credit Note", Biz.TypeString(Biz.NewInvoice(v.Ref, true)));
        Assert.True(Biz.IsAmountPositive(Biz.NewInvoice(c.Ref)));
        Assert.True(Biz.IsAmountPositive(Biz.NewInvoice(v.Ref, true)));
        Assert.False(Biz.IsAmountPositive(Biz.NewInvoice(v.Ref)));
        Assert.False(Biz.IsAmountPositive(Biz.NewInvoice(c.Ref, true)));
    }

    [Fact]
    public void Document_numbers_come_from_the_counter_of_the_end_owner_type()
    {
        var c = NewCustomer(); var v = NewVendor(); var e = NewEmployee();
        Book.SetCounterFormat(BusinessModule.BillCounter, "B%03d");
        Assert.Equal("000001", Biz.Save(Biz.NewInvoice(c.Ref)).Number);
        Assert.Equal("000002", Biz.Save(Biz.NewInvoice(c.Ref, creditNote: true)).Number);
        Assert.Equal("B001", Biz.Save(Biz.NewInvoice(v.Ref)).Number);
        Assert.Equal("000001", Biz.Save(Biz.NewInvoice(e.Ref)).Number);
    }

    [Fact]
    public void New_invoice_takes_terms_currency_and_date_from_the_owner()
    {
        var terms = Biz.Save(new BillTerm { Name = "Net 30", DueDays = 30 });
        var c = Biz.Save(new Customer { Name = "A", TermsId = terms.Id, Currency = "CURRENCY::EUR" });
        var inv = Biz.NewInvoice(c.Ref);
        Assert.Equal(terms.Id, inv.TermsId);
        Assert.Equal("CURRENCY::EUR", inv.Currency);
        Assert.Equal(D(6, 15), inv.DateOpened);
        Assert.False(inv.IsPosted);
        Assert.Null(Biz.GetDueDate(inv));
    }

    [Fact]
    public void New_line_defaults_for_customers_vendors_jobs_and_employees()
    {
        var vat = NewTaxTable("VAT", (Vat, AmountType.Percent, 20));
        var special = NewTaxTable("Special", (Vat, AmountType.Percent, 5));
        Biz.Options.DefaultCustomerTaxTableId = vat.Id;
        Biz.Options.InvoiceTaxIncluded = true;

        var plain = Biz.Save(new Customer { Name = "Plain", Discount = 5 });
        var e1 = Biz.NewEntry(Biz.NewInvoice(plain.Ref));
        Assert.Equal(vat.Id, e1.TaxTableId);
        Assert.True(e1.Taxable);
        Assert.True(e1.TaxIncluded);                       // use-global -> book option
        Assert.Equal(new Rational(5), e1.Discount);
        Assert.Equal(Rational.Zero, e1.Price);
        Assert.Equal(D(6, 15), e1.Date);

        var custom = Biz.Save(new Customer { Name = "Custom", TaxTableId = special.Id, TaxTableOverride = true, TaxIncluded = TaxIncluded.No });
        var job = Biz.Save(new Job { Name = "J", Owner = custom.Ref, Rate = 80 });
        var e2 = Biz.NewEntry(Biz.NewInvoice(job.Ref));
        Assert.Equal(special.Id, e2.TaxTableId);
        Assert.False(e2.TaxIncluded);
        Assert.Equal(new Rational(80), e2.Price);          // job rate

        var noTable = Biz.Save(new Customer { Name = "None", TaxTableOverride = true });
        var e3 = Biz.NewEntry(Biz.NewInvoice(noTable.Ref));
        Assert.Null(e3.TaxTableId);
        Assert.False(e3.Taxable);

        var e4 = Biz.NewEntry(Biz.NewInvoice(NewVendor().Ref));
        Assert.Null(e4.TaxTableId);                        // no default vendor table
        Assert.False(e4.Taxable);
        Assert.Equal(Rational.Zero, e4.Discount);

        var e5 = Biz.NewEntry(Biz.NewInvoice(NewEmployee().Ref));
        Assert.False(e5.Taxable);
        Assert.False(e5.TaxIncluded);
        Assert.Equal(EntryPaymentType.Cash, e5.Payment);
    }

    [Fact]
    public void Totals_round_lines_individually_and_taxes_per_account()
    {
        var vat = NewTaxTable("VAT", (Vat, AmountType.Percent, 10));
        var inv = Biz.NewInvoice(NewCustomer().Ref);
        for (int i = 0; i < 3; i++)
        {
            var e = Biz.AddEntry(inv, "item " + i, 1, 0.33m, Sales);
            e.TaxTableId = vat.Id; e.Taxable = true;
        }
        var t = Biz.GetTotals(inv);
        Assert.Equal((Rational)0.99m, t.Subtotal);
        Assert.Equal((Rational)0.10m, t.TaxTotal);                 // 0.099 rounded once
        Assert.Equal((Rational)1.09m, t.Total);
        Assert.All(t.Lines, l => Assert.Equal((Rational)0.03m, l.TaxRounded));   // per-line display differs by a cent in sum
        Assert.Equal(Vat.Id, Assert.Single(t.Taxes).AccountId);
    }

    [Fact]
    public void Untaxable_lines_ignore_the_tax_table_and_bills_ignore_discounts()
    {
        var vat = NewTaxTable("VAT", (Vat, AmountType.Percent, 10));
        var inv = Biz.NewInvoice(NewCustomer().Ref);
        var e = Biz.AddEntry(inv, "x", 1, 110, Sales);
        e.TaxTableId = vat.Id; e.Taxable = false; e.TaxIncluded = true; e.Discount = 10;
        var t = Biz.GetTotals(inv);
        Assert.Equal(new Rational(99), t.Subtotal);
        Assert.Equal(Rational.Zero, t.TaxTotal);

        var bill = Biz.NewInvoice(NewVendor().Ref);
        var b = Biz.AddEntry(bill, "x", 1, 110, Supplies);
        b.Discount = 50;
        Assert.Equal(new Rational(110), Biz.GetTotals(bill).Total);
    }

    [Fact]
    public void Posting_a_customer_invoice_creates_the_exact_transaction_and_lot()
    {
        var vat = NewTaxTable("VAT", (Vat, AmountType.Percent, 20));
        var terms = Biz.Save(new BillTerm { Name = "Net 30", DueDays = 30 });
        var c = Biz.Save(new Customer { Name = "Acme", TermsId = terms.Id });
        var inv = Biz.NewInvoice(c.Ref);
        var a = Biz.AddEntry(inv, "Widgets", 2, 50, Sales); a.TaxTableId = vat.Id; a.Taxable = true;
        var b = Biz.AddEntry(inv, "Setup", 1, 30, Services); b.TaxTableId = vat.Id; b.Taxable = true;
        var c2 = Biz.AddEntry(inv, "More widgets", 1, 20, Sales);

        var txn = Biz.Post(inv, new PostRequest { PostAccount = Receivable, PostDate = D(6, 10), Memo = "posted", AccumulateSplits = true });

        Assert.True(inv.IsPosted);
        Assert.Equal("000001", inv.Number);
        Assert.Equal(D(6, 10), inv.DatePosted);
        Assert.Equal(Receivable.Id, inv.PostedAccountId);
        Assert.Same(txn, Biz.GetPostedTransaction(inv));
        Assert.Equal("Acme", txn.Description);
        Assert.Equal("000001", txn.Num);
        Assert.Equal(D(6, 10), txn.PostedDate);
        Assert.Equal(D(7, 10), txn.DueDate);
        Assert.Equal(D(7, 10), Biz.GetDueDate(inv));
        Assert.Equal(BusinessModule.PostedReadOnlyReason, txn.ReadOnlyReason);
        Assert.True(txn.IsBalanced);
        Assert.Equal("alice", txn.EnteredBy);
        Assert.Equal(4, txn.Splits.Count);                              // Sales, Services, VAT, A/R
        Assert.Equal(new Rational(-120), Value(txn, Sales));
        Assert.Equal(new Rational(-30), Value(txn, Services));
        Assert.Equal(new Rational(-26), Value(txn, Vat));
        Assert.Equal(new Rational(176), Value(txn, Receivable));
        Assert.All(txn.Splits, s => { Assert.Equal("posted", s.Memo); Assert.Equal("Invoice", s.Action); });

        Assert.Equal(BusinessTransactionType.Invoice, Biz.GetTransactionType(txn));
        Assert.Equal("invoice", txn.Slots.GetString(WellKnownSlots.BusinessTransactionType));
        Assert.Equal(inv.Id, txn.Slots.Get<Guid?>(WellKnownSlots.BusinessInvoiceId));
        Assert.Equal(c.Id, txn.Slots.Get<Guid?>(WellKnownSlots.BusinessOwnerId));
        Assert.Same(inv, Biz.FindInvoiceForTransaction(txn));

        var lot = Biz.GetPostedLot(inv)!;
        Assert.Equal("Invoice 000001", lot.Title);
        Assert.Equal(BusinessModule.InvoiceLotKind, lot.OwnerKind);
        Assert.Equal(inv.Id, lot.OwnerId);
        Assert.Equal(Receivable.Id, lot.AccountId);
        Assert.Same(inv, Biz.FindInvoiceForLot(lot));
        Assert.Equal(c.Ref, Biz.GetLotOwner(lot));
        var lotSplit = Assert.Single(lot.GetSplits(Book));
        Assert.Same(Receivable, lotSplit.Account);
        Assert.Equal(new Rational(176), lot.GetBalance(Book));
        Assert.False(Biz.IsPaid(inv));
        Assert.Equal(new Rational(176), Biz.GetAmountDue(inv));
        Assert.Equal(new Rational(176), Receivable.Balance);

        // terms and tax tables are frozen
        Assert.NotEqual(terms.Id, inv.TermsId);
        Assert.Equal(terms.Id, Biz.BillTerms.Get(inv.TermsId!.Value).ParentId);
        Assert.All(inv.Entries.Where(e => e.TaxTableId is not null), e => Assert.True(Biz.TaxTables.Get(e.TaxTableId!.Value).Invisible));
        Assert.Same(Receivable, Biz.GetLastPostedAccount(c.Ref));
        Assert.Contains(Book.Journal.Entries, j => j.Category == "business.invoice.posted" && j.EntityId == inv.Id && j.User == "alice");
    }

    [Fact]
    public void Without_accumulation_every_line_gets_its_own_split_but_taxes_stay_per_account()
    {
        var vat = NewTaxTable("VAT", (Vat, AmountType.Percent, 20));
        var inv = Biz.NewInvoice(NewCustomer().Ref);
        foreach (var (d, p) in new[] { ("A", 10), ("B", 20) })
        {
            var e = Biz.AddEntry(inv, d, 1, p, Sales); e.TaxTableId = vat.Id; e.Taxable = true;
        }
        var txn = Biz.Post(inv, new PostRequest { PostAccount = Receivable, AccumulateSplits = false, Memo = "m" });
        var sales = txn.Splits.Where(s => ReferenceEquals(s.Account, Sales)).ToList();
        Assert.Equal(2, sales.Count);
        Assert.Equal(new[] { "A", "B" }, sales.Select(s => s.Memo).OrderBy(x => x));
        var tax = Assert.Single(txn.Splits, s => ReferenceEquals(s.Account, Vat));
        Assert.Equal(new Rational(-6), tax.Value);
        Assert.Equal("m", tax.Memo);
        Assert.Equal(D(6, 15), txn.PostedDate);                        // customer documents default to today
        Assert.Equal(D(6, 15), txn.DueDate);                           // no terms: due on posting
    }

    [Fact]
    public void A_posted_invoice_keeps_the_tax_rate_in_force_at_posting()
    {
        var vat = NewTaxTable("VAT", (Vat, AmountType.Percent, 20));
        var inv = Biz.NewInvoice(NewCustomer().Ref);
        var e = Biz.AddEntry(inv, "x", 1, 100, Sales); e.TaxTableId = vat.Id; e.Taxable = true;
        Biz.Post(inv, new PostRequest { PostAccount = Receivable });
        vat.Entries[0].Amount = 25; Biz.Save(vat);
        Assert.Equal(new Rational(120), Biz.GetTotals(inv).Total);
        var later = Biz.NewInvoice(inv.Owner!);
        var e2 = Biz.AddEntry(later, "x", 1, 100, Sales); e2.TaxTableId = vat.Id; e2.Taxable = true;
        Assert.Equal(new Rational(125), Biz.GetTotals(later).Total);
    }

    [Fact]
    public void Posting_a_vendor_bill_debits_expense_and_tax_and_credits_payable()
    {
        var vat = NewTaxTable("VAT in", (VatIn, AmountType.Percent, 10));
        var v = NewVendor();
        var bill = Biz.NewInvoice(v.Ref);
        var e = Biz.AddEntry(bill, "Paper", 4, 25, Supplies, D(6, 3)); e.TaxTableId = vat.Id; e.Taxable = true;
        Biz.AddEntry(bill, "Pens", 1, 10, Supplies, D(6, 5));
        var txn = Biz.Post(bill, new PostRequest { PostAccount = Payable });
        Assert.Equal(D(6, 5), txn.PostedDate);                         // vendor documents default to the latest line date
        Assert.Equal(new Rational(110), Value(txn, Supplies));
        Assert.Equal(new Rational(10), Value(txn, VatIn));
        Assert.Equal(new Rational(-120), Value(txn, Payable));
        Assert.All(txn.Splits, s => Assert.Equal("Bill", s.Action));
        Assert.Equal("Bill 000001", Biz.GetPostedLot(bill)!.Title);
        Assert.Equal(new Rational(120), Biz.GetAmountDue(bill));
        Assert.Equal(new Rational(120), Biz.GetOwnerBalance(v.Ref));
    }

    [Fact]
    public void Credit_notes_post_with_all_signs_reversed()
    {
        var vat = NewTaxTable("VAT", (Vat, AmountType.Percent, 20));
        var c = NewCustomer();
        var cn = Biz.NewInvoice(c.Ref, creditNote: true);
        var e = Biz.AddEntry(cn, "Return", 2, 50, Sales); e.TaxTableId = vat.Id; e.Taxable = true;
        Assert.Equal(new Rational(120), Biz.GetTotals(cn).Total);     // document sign stays positive
        var txn = Biz.Post(cn, new PostRequest { PostAccount = Receivable });
        Assert.Equal(new Rational(100), Value(txn, Sales));
        Assert.Equal(new Rational(20), Value(txn, Vat));
        Assert.Equal(new Rational(-120), Value(txn, Receivable));
        Assert.Equal("Credit Note 000001", Biz.GetPostedLot(cn)!.Title);
        Assert.Equal(new Rational(120), Biz.GetAmountDue(cn));
        Assert.Equal(new Rational(-120), Biz.GetOwnerBalance(c.Ref));

        var vcn = PostedBill(NewVendor(), 70, creditNote: true);
        var vt = Biz.GetPostedTransaction(vcn)!;
        Assert.Equal(new Rational(-70), Value(vt, Supplies));
        Assert.Equal(new Rational(70), Value(vt, Payable));
    }

    [Fact]
    public void Employee_voucher_card_lines_and_extra_charge_bypass_payable()
    {
        var emp = NewEmployee();
        var v = Biz.NewInvoice(emp.Ref);
        Biz.AddEntry(v, "Hotel", 1, 100, Travel);
        Biz.AddEntry(v, "Taxi", 1, 40, Travel).Payment = EntryPaymentType.Card;
        v.ToChargeAmount = 5;
        Assert.Equal(new Rational(100), Biz.GetTotals(v, EntryPaymentType.Cash).Total);
        Assert.Equal(new Rational(40), Biz.GetTotals(v, EntryPaymentType.Card).Total);

        var txn = Biz.Post(v, new PostRequest { PostAccount = Payable, PostDate = D(6, 12) });
        Assert.Equal(new Rational(140), Value(txn, Travel));
        Assert.Equal(new Rational(-45), Value(txn, Card));
        Assert.Equal(new Rational(-95), Value(txn, Payable));
        Assert.Contains(txn.Splits, s => ReferenceEquals(s.Account, Card) && s.Memo == "Extra to Charge Card" && s.Value == new Rational(-5));
        Assert.Contains(txn.Splits, s => ReferenceEquals(s.Account, Card) && s.Memo == "Taxi" && s.Value == new Rational(-40));
        Assert.Equal("Expense 000001", Biz.GetPostedLot(v)!.Title);
        Assert.True(txn.IsBalanced);
    }

    [Fact]
    public void A_voucher_paid_entirely_by_card_is_paid_at_once()
    {
        var v = Biz.NewInvoice(NewEmployee().Ref);
        Biz.AddEntry(v, "Taxi", 1, 40, Travel).Payment = EntryPaymentType.Card;
        var txn = Biz.Post(v, new PostRequest { PostAccount = Payable });
        Assert.Equal(Rational.Zero, Value(txn, Payable));
        Assert.Single(Biz.GetPostedLot(v)!.GetSplits(Book));
        Assert.True(Biz.IsPaid(v));
        // without a card account the line goes through payable like any other
        var v2 = Biz.NewInvoice(NewEmployee("Bob", withCard: false).Ref);
        Biz.AddEntry(v2, "Taxi", 1, 40, Travel).Payment = EntryPaymentType.Card;
        Assert.Equal(new Rational(-40), Value(Biz.Post(v2, new PostRequest { PostAccount = Payable }), Payable));
    }

    [Fact]
    public void Lines_in_a_foreign_currency_account_use_the_exchange_rate()
    {
        var eur = Book.Commodities.Currency("EUR");
        var euSales = Book.CreateAccount("EU Sales", AccountType.Income, eur, Sales.Parent);
        var inv = Biz.NewInvoice(NewCustomer().Ref);
        Biz.AddEntry(inv, "Export", 1, 100, euSales);
        Assert.Equal(ErrorCode.NoPrice, Assert.Throws<AccountingException>(() => Biz.Post(inv, new PostRequest { PostAccount = Receivable })).Code);
        Assert.False(inv.IsPosted);
        Assert.Equal(0, Book.Lots.Count);

        var txn = Biz.Post(inv, new PostRequest { PostAccount = Receivable, ExchangeRates = new Dictionary<Commodity, Rational> { [eur] = 1.25m } });
        var split = txn.Splits.Single(s => ReferenceEquals(s.Account, euSales));
        Assert.Equal(new Rational(-100), split.Value);
        Assert.Equal(new Rational(-80), split.Amount);
        Assert.Equal((Rational)1.25m, inv.ExchangeRates["CURRENCY::EUR"]);

        // without an explicit rate the price database is used
        Book.Prices.Add(eur, Book.DefaultCurrency, D(6, 1), 2);
        var inv2 = Biz.NewInvoice(inv.Owner!);
        Biz.AddEntry(inv2, "Export", 1, 100, euSales);
        var t2 = Biz.Post(inv2, new PostRequest { PostAccount = Receivable });
        Assert.Equal(new Rational(-50), t2.Splits.Single(s => ReferenceEquals(s.Account, euSales)).Amount);
    }

    [Fact]
    public void Posting_is_refused_without_lines_account_or_proper_post_account_and_changes_nothing()
    {
        var c = NewCustomer();
        var inv = Biz.NewInvoice(c.Ref);
        Assert.Equal(ErrorCode.InvalidState, Assert.Throws<AccountingException>(() => Biz.Post(inv, new PostRequest { PostAccount = Receivable })).Code);
        var e = Biz.NewEntry(inv); e.Quantity = 1; e.Price = 10;
        Assert.Equal(ErrorCode.InvalidArgument, Assert.Throws<AccountingException>(() => Biz.Post(inv, new PostRequest { PostAccount = Receivable })).Code);
        e.AccountId = Sales.Id;
        Assert.Equal(ErrorCode.InvalidArgument, Assert.Throws<AccountingException>(() => Biz.Post(inv)).Code);       // no account, no previous one
        Assert.Equal(ErrorCode.IncompatibleAccountType, Assert.Throws<AccountingException>(() => Biz.Post(inv, new PostRequest { PostAccount = Payable })).Code);
        var eurAr = Book.CreateAccount("AR EUR", AccountType.Receivable, Book.Commodities.Currency("EUR"), Receivable.Parent);
        Assert.Equal(ErrorCode.InvalidArgument, Assert.Throws<AccountingException>(() => Biz.Post(inv, new PostRequest { PostAccount = eurAr })).Code);
        Assert.False(inv.IsPosted);
        Assert.Empty(Book.Transactions);
        Assert.Equal(0, Book.Lots.Count);

        Biz.Post(inv, new PostRequest { PostAccount = Receivable });
        Assert.Equal(ErrorCode.InvalidState, Assert.Throws<AccountingException>(() => Biz.Post(inv)).Code);
        // the next document of the owner defaults to the same account
        var next = Biz.NewInvoice(c.Ref);
        Biz.AddEntry(next, "x", 1, 1, Sales);
        Assert.Equal(new Rational(1), Value(Biz.Post(next), Receivable));
    }

    [Fact]
    public void Posting_into_a_locked_period_needs_the_override()
    {
        Book.AutoReadOnlyDays = 10;
        var inv = Biz.NewInvoice(NewCustomer().Ref);
        Biz.AddEntry(inv, "x", 1, 10, Sales);
        Assert.Equal(ErrorCode.ReadOnly, Assert.Throws<AccountingException>(() => Biz.Post(inv, new PostRequest { PostAccount = Receivable, PostDate = D(5, 1) })).Code);
        Assert.False(inv.IsPosted);
        Assert.Equal(0, Book.Lots.Count);
        Biz.Post(inv, new PostRequest { PostAccount = Receivable, PostDate = D(5, 1), OverrideReadOnly = true });
        Assert.True(inv.IsPosted);
        Assert.Equal(ErrorCode.ReadOnly, Assert.Throws<AccountingException>(() => Biz.Unpost(inv)).Code);
        Biz.Unpost(inv, overrideLockedPeriod: true);
        Assert.False(inv.IsPosted);
    }

    [Fact]
    public void A_posted_document_only_accepts_notes_and_cannot_be_deleted()
    {
        var inv = PostedInvoice(NewCustomer(), 100);
        inv.Notes = "thanks"; inv.Active = false; inv.BillingId = "PO-1";
        Biz.Save(inv);
        inv.Entries[0].Price = 200;
        Assert.Equal(ErrorCode.ReadOnly, Assert.Throws<AccountingException>(() => Biz.Save(inv)).Code);
        inv.Entries[0].Price = 100;
        Biz.Save(inv);
        Assert.Equal(ErrorCode.InvalidState, Assert.Throws<AccountingException>(() => Biz.Delete(inv)).Code);
    }

    [Fact]
    public void The_posting_transaction_cannot_be_deleted_or_voided_directly()
    {
        var inv = PostedInvoice(NewCustomer(), 100);
        var txn = Biz.GetPostedTransaction(inv)!;
        Assert.Equal(ErrorCode.ReadOnly, Assert.Throws<AccountingException>(() => txn.Delete()).Code);
        Assert.Equal(ErrorCode.Vetoed, Assert.Throws<AccountingException>(() => txn.Delete(overrideReadOnly: true)).Code);
        Assert.Equal(ErrorCode.ReadOnly, Assert.Throws<AccountingException>(() => txn.Void("oops")).Code);
        txn.ClearReadOnly();                                           // even with the read-only mark removed by hand
        Assert.Equal(ErrorCode.Vetoed, Assert.Throws<AccountingException>(() => txn.Void("oops")).Code);
        Assert.Equal(ErrorCode.Vetoed, Assert.Throws<AccountingException>(() => txn.Delete()).Code);
        Assert.False(txn.IsVoided);
        Assert.True(inv.IsPosted);
        Assert.Equal(new Rational(100), Receivable.Balance);
    }

    [Fact]
    public void Unposting_removes_the_transaction_and_the_lot_and_can_reset_tax_tables()
    {
        var vat = NewTaxTable("VAT", (Vat, AmountType.Percent, 20));
        var inv = Biz.NewInvoice(NewCustomer().Ref);
        var e = Biz.AddEntry(inv, "x", 1, 100, Sales); e.TaxTableId = vat.Id; e.Taxable = true;
        Biz.Post(inv, new PostRequest { PostAccount = Receivable });
        var frozen = e.TaxTableId;
        Assert.NotEqual(vat.Id, frozen);

        Biz.Unpost(inv);
        Assert.False(inv.IsPosted);
        Assert.Null(inv.DatePosted);
        Assert.Null(inv.PostedAccountId);
        Assert.Null(inv.PostedLotId);
        Assert.Empty(Book.Transactions);
        Assert.Equal(0, Book.Lots.Count);
        Assert.Equal(Rational.Zero, Receivable.Balance);
        Assert.Equal(frozen, e.TaxTableId);                            // not reset unless asked
        Assert.Contains(Book.Journal.Entries, j => j.Category == "business.invoice.unposted" && j.EntityId == inv.Id);
        Assert.Equal(ErrorCode.InvalidState, Assert.Throws<AccountingException>(() => Biz.Unpost(inv)).Code);

        e.Price = 200;                                                 // editable again
        Biz.Save(inv);
        Biz.Post(inv, new PostRequest { PostAccount = Receivable });
        Biz.Unpost(inv, resetTaxTables: true);
        Assert.Equal(vat.Id, e.TaxTableId);
        Biz.Delete(inv);
        Assert.Equal(0, Biz.Invoices.Count);
    }

    [Fact]
    public void Copy_carries_content_but_no_posted_state()
    {
        var vat = NewTaxTable("VAT", (Vat, AmountType.Percent, 20));
        var inv = Biz.NewInvoice(NewCustomer().Ref);
        inv.Notes = "n"; inv.BillingId = "PO";
        var e = Biz.AddEntry(inv, "x", 3, 10, Sales, D(6, 2)); e.TaxTableId = vat.Id; e.Taxable = true;
        Biz.Post(inv, new PostRequest { PostAccount = Receivable });

        var copy = Biz.Copy(inv, date: D(7, 1));
        Assert.False(copy.IsPosted);
        Assert.Equal("", copy.Number);
        Assert.Equal("n", copy.Notes);
        Assert.Equal(D(7, 1), copy.DateOpened);
        var ce = Assert.Single(copy.Entries);
        Assert.NotEqual(e.Id, ce.Id);
        Assert.Equal(D(7, 1), ce.Date);
        Assert.Equal(vat.Id, ce.TaxTableId);                           // back on the live table
        Assert.Equal("000002", Biz.Save(copy).Number);

        var cn = Biz.Copy(inv, flipCreditNote: true);
        Assert.True(cn.IsCreditNote);
        Assert.Equal(new Rational(3), cn.Entries[0].Quantity);
        Assert.Equal(Biz.GetTotals(inv).Total, Biz.GetTotals(cn).Total);
    }

    [Fact]
    public void Documents_due_lists_unpaid_posted_documents_of_one_family()
    {
        var c = NewCustomer(); var v = NewVendor();
        var soon = PostedInvoice(c, 10, D(6, 1), due: D(6, 18));
        var overdue = PostedInvoice(c, 20, D(5, 1), due: D(5, 31));
        var far = PostedInvoice(c, 30, D(6, 1), due: D(7, 30));
        var paid = PostedInvoice(c, 40, D(5, 1), due: D(5, 15));
        Biz.PayInvoice(paid, Bank, 40, D(6, 1));
        var bill = PostedBill(v, 50, D(6, 1), due: D(6, 15));
        Biz.Save(Biz.NewInvoice(c.Ref));                               // unposted: never listed

        Assert.Equal(new[] { overdue, soon }, Biz.GetDocumentsDue(receivables: true, daysInAdvance: 7));
        Assert.Equal(new[] { overdue }, Biz.GetDocumentsDue(true, -5));        // negative days = today
        Assert.Equal(new[] { overdue, soon, far }, Biz.GetDocumentsDue(true, 60));
        Assert.Equal(new[] { bill }, Biz.GetDocumentsDue(false, 0));
    }

    [Fact]
    public void Billable_lines_of_a_bill_can_be_charged_on_to_the_customer()
    {
        var vat = NewTaxTable("VAT in", (VatIn, AmountType.Percent, 10));
        var c = NewCustomer();
        var bill = Biz.NewInvoice(NewVendor().Ref);
        var e = Biz.AddEntry(bill, "Parts", 2, 55, Supplies);
        e.TaxTableId = vat.Id; e.Taxable = true; e.TaxIncluded = true; e.Billable = true; e.BillTo = c.Ref;
        Biz.AddEntry(bill, "Own use", 1, 10, Supplies);
        Assert.Empty(Biz.GetBillableEntries(c.Ref));                   // not posted yet
        Biz.Post(bill, new PostRequest { PostAccount = Payable });

        var billable = Assert.Single(Biz.GetBillableEntries(c.Ref));
        var inv = Biz.NewInvoice(c.Ref);
        var line = Biz.ChargeBack(inv, billable, Sales);
        Assert.Equal(new Rational(50), line.Price);                    // net price
        Assert.Equal(new Rational(2), line.Quantity);
        Assert.False(line.TaxIncluded);
        Assert.Equal(bill.Id, line.ChargedFromInvoiceId);
        Assert.Equal(inv.Id, e.ChargedToInvoiceId);
        Assert.Empty(Biz.GetBillableEntries(c.Ref));
        Assert.Throws<AccountingException>(() => Biz.ChargeBack(inv, billable, Sales));
        Biz.Delete(inv);                                               // deleting the invoice frees the line again
        Assert.Single(Biz.GetBillableEntries(c.Ref));
    }

    [Fact]
    public void Entries_and_invoices_have_a_stable_order()
    {
        var c = NewCustomer();
        var inv = Biz.NewInvoice(c.Ref);
        Biz.AddEntry(inv, "late", 1, 1, Sales, D(6, 9));
        Biz.AddEntry(inv, "b", 1, 1, Sales, D(6, 2));
        Biz.AddEntry(inv, "a", 1, 1, Sales, D(6, 2));
        Biz.Save(inv);
        Assert.Equal(new[] { "a", "b", "late" }, inv.Entries.Select(e => e.Description));
        var second = Biz.Save(Biz.NewInvoice(c.Ref));
        Assert.Equal(new[] { inv, second }, Biz.InvoicesOf(c.Ref));
        Assert.True(BusinessService.CompareInvoices(inv, second) < 0);
    }
}
