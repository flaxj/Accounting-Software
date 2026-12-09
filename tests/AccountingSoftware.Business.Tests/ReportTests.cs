using AccountingSoftware.Core;

namespace AccountingSoftware.Business.Tests;

public class ReportTests : TestBook
{
    private static readonly Rational Zero = Rational.Zero;

    [Fact]
    public void Aging_buckets_follow_the_due_date_boundaries()
    {
        // report date 15 Jun 2026: boundaries 16 May (T-30), 16 Apr (T-60), 17 Mar (T-90)
        var c = NewCustomer();
        void Inv(int amount, DateOnly due) => PostedInvoice(c, amount, D(3, 1), due: due);
        Inv(1, D(6, 20));        // not yet due          -> current
        Inv(2, D(6, 15));        // due today            -> current
        Inv(4, D(6, 14));        //                      -> 0-30
        Inv(8, D(5, 16));        // exactly T-30         -> 0-30
        Inv(16, D(5, 15));       //                      -> 31-60
        Inv(32, D(4, 16));       // exactly T-60         -> 31-60
        Inv(64, D(4, 15));       //                      -> 61-90
        Inv(128, D(3, 17));      // exactly T-90         -> 61-90
        Inv(256, D(3, 16));      //                      -> 91+
        Biz.ApplyPayment(new PaymentRequest { Owner = c.Ref, PostAccount = Receivable, TransferAccount = Bank, Amount = 25, Date = D(6, 1) });

        var report = Biz.GetAging();
        Assert.True(report.Receivable);
        Assert.Equal(D(6, 15), report.ReportDate);
        var row = Assert.Single(report.Rows);
        Assert.Equal("Acme", row.OwnerName);
        Assert.Same(Receivable, row.Account);
        var b = row.Buckets;
        Assert.Equal(new Rational(-25), b.PrePayment);
        Assert.Equal(new Rational(3), b.Current);
        Assert.Equal(new Rational(12), b.Days0To30);
        Assert.Equal(new Rational(48), b.Days31To60);
        Assert.Equal(new Rational(192), b.Days61To90);
        Assert.Equal(new Rational(256), b.Days91Plus);
        Assert.Equal(new Rational(486), b.Total);
        Assert.Equal(Receivable.Balance, b.Total);
        Assert.Equal(b, Assert.Single(report.AccountTotals).Buckets);
        Assert.Empty(report.Unprocessed);

        // by posting date everything is 91+ days old (posted 1 Mar)
        var byPost = Assert.Single(Biz.GetAging(new AgingOptions { ByDueDate = false }).Rows).Buckets;
        Assert.Equal(new Rational(511), byPost.Days91Plus);
        Assert.Equal(new Rational(-25), byPost.PrePayment);
    }

    [Fact]
    public void Aging_is_as_of_the_report_date()
    {
        var c = NewCustomer();
        var inv = PostedInvoice(c, 100, D(5, 1), due: D(5, 10));
        Biz.PayInvoice(inv, Bank, 60, D(6, 10));
        PostedInvoice(c, 500, D(6, 12));

        var early = Assert.Single(Biz.GetAging(new AgingOptions { ReportDate = D(6, 5) }).Rows).Buckets;
        Assert.Equal(new Rational(100), early.Days0To30);              // payment of 10 Jun and invoice of 12 Jun not yet there
        Assert.Equal(new Rational(100), early.Total);
        var now = Assert.Single(Biz.GetAging().Rows).Buckets;
        Assert.Equal(new Rational(40), now.Days31To60);
        Assert.Equal(new Rational(500), now.Days0To30);
        Assert.Empty(Biz.GetAging(new AgingOptions { ReportDate = D(4, 1) }).Rows);
    }

    [Fact]
    public void Payable_aging_shows_positive_amounts_owed_to_vendors_and_employees()
    {
        var v = NewVendor("Zeta"); var e = NewEmployee("Adam", withCard: false);
        PostedBill(v, 200, D(4, 20), due: D(5, 1));
        var voucher = Biz.NewInvoice(e.Ref);
        Biz.AddEntry(voucher, "Trip", 1, 75, Travel, D(6, 10));
        Biz.Post(voucher, new PostRequest { PostAccount = Payable });
        PostedInvoice(NewCustomer(), 999);

        var report = Biz.GetAging(new AgingOptions { Receivable = false });
        Assert.Equal(new[] { "Adam", "Zeta" }, report.Rows.Select(r => r.OwnerName));
        Assert.Equal(new Rational(75), report.Rows[0].Buckets.Days0To30);   // due on posting, 10 Jun
        Assert.Equal(new Rational(200), report.Rows[1].Buckets.Days31To60);
        Assert.Equal(new Rational(275), report.AccountTotals[0].Buckets.Total);

        var sorted = Biz.GetAging(new AgingOptions { Receivable = false, Sort = AgingSort.Total, Descending = true });
        Assert.Equal(new[] { "Zeta", "Adam" }, sorted.Rows.Select(r => r.OwnerName));
        var oneOwner = Biz.GetAging(new AgingOptions { Receivable = false, Owner = v.Ref });
        Assert.Equal("Zeta", Assert.Single(oneOwner.Rows).OwnerName);
    }

    [Fact]
    public void Aging_options_for_zero_balances_inactive_owners_and_foreign_splits()
    {
        var active = NewCustomer("Active");
        var settled = NewCustomer("Settled");
        var retired = NewCustomer("Retired");
        var idle = NewCustomer("Idle");
        PostedInvoice(active, 10);
        Biz.PayInvoice(PostedInvoice(settled, 20), Bank, 20, D(6, 2));
        PostedInvoice(retired, 30);
        retired.Active = false; Biz.Save(retired);
        Book.Post(D(6, 3), "manual journal", (Receivable, 7), (Sales, -7));

        var plain = Biz.GetAging();
        Assert.Equal(new[] { "Active" }, plain.Rows.Select(r => r.OwnerName));
        Assert.Equal(new Rational(7), Assert.Single(plain.Unprocessed).Amount);

        var all = Biz.GetAging(new AgingOptions { ShowZeroBalances = true, IncludeInactive = true });
        Assert.Equal(new[] { "Active", "Idle", "Retired", "Settled" }, all.Rows.Select(r => r.OwnerName));
        Assert.False(all.Rows.Single(r => r.OwnerName == "Retired").Active);
        Assert.Equal(Zero, all.Rows.Single(r => r.OwnerName == "Settled").Buckets.Total);
        Assert.NotNull(all.Rows[0].Address);
    }

    [Fact]
    public void Owner_statement_lists_documents_and_payments_with_running_balance_and_links()
    {
        var vat = NewTaxTable("VAT", (Vat, AmountType.Percent, 10));
        var c = Biz.Save(new Customer { Name = "Acme", Address = new Address { Name = "Acme Inc", Line1 = "1 Road" } });
        Biz.Options.CompanyName = "My Co";
        PostedInvoice(c, 50, D(5, 1));                                 // before the period -> opening balance
        var inv = Biz.NewInvoice(c.Ref);
        inv.Notes = "June work";
        var e = Biz.AddEntry(inv, "Work", 1, 100, Sales); e.TaxTableId = vat.Id; e.Taxable = true;
        Biz.Post(inv, new PostRequest { PostAccount = Receivable, PostDate = D(6, 2), DueDate = D(6, 12) });
        var pay = Biz.PayInvoice(inv, Bank, 60, D(6, 10), memo: "part", num: "77").Transaction!;
        var cn = PostedInvoice(c, 20, D(6, 11), creditNote: true);
        PostedInvoice(c, 1000, D(7, 5));                               // after the period

        var st = Biz.GetStatement(c.Ref, D(6, 1), D(6, 30));
        Assert.Equal("Acme", st.OwnerName);
        Assert.Equal("My Co", st.Company.Name);
        Assert.Equal("1 Road", st.Address!.Line1);
        Assert.Equal(new Rational(50), st.OpeningBalance);
        Assert.Equal(3, st.Rows.Count);

        var r0 = st.Rows[0];
        Assert.Equal("Invoice", r0.Type);
        Assert.Equal(inv.Number, r0.Reference);
        Assert.Equal("June work", r0.Description);
        Assert.Equal(D(6, 12), r0.DueDate);
        Assert.Equal(new Rational(100), r0.Sale);
        Assert.Equal(new Rational(10), r0.Tax);
        Assert.Equal(new Rational(110), r0.Charge);
        Assert.Equal(Zero, r0.Credit);
        Assert.Equal(new Rational(160), r0.Balance);
        Assert.Equal(new Rational(50), r0.Unpaid);
        var l0 = Assert.Single(r0.Links);
        Assert.Equal("Payment", l0.Type);
        Assert.Equal("77", l0.Reference);
        Assert.Equal(new Rational(60), l0.Amount);
        Assert.Equal(pay.Id, l0.TransactionId);

        var r1 = st.Rows[1];
        Assert.Equal("Payment", r1.Type);
        Assert.Equal("part", r1.Description);
        Assert.Equal(new Rational(60), r1.Credit);
        Assert.Equal(new Rational(100), r1.Balance);
        Assert.Null(r1.Sale);
        var l1 = Assert.Single(r1.Links);
        Assert.Equal("Invoice", l1.Type);
        Assert.Equal(inv.Number, l1.Reference);
        Assert.Equal(inv.Id, l1.InvoiceId);

        var r2 = st.Rows[2];
        Assert.Equal("Credit Note", r2.Type);
        Assert.Equal(new Rational(-20), r2.Sale);
        Assert.Equal(new Rational(20), r2.Credit);
        Assert.Equal(new Rational(80), r2.Balance);

        Assert.Equal(new Rational(110), st.TotalCharges);
        Assert.Equal(new Rational(80), st.TotalCredits);
        Assert.Equal(new Rational(80), st.ClosingBalance);
        Assert.Equal(st.ClosingBalance, st.Aging.Total);
        Assert.Equal(Zero, st.Aging.Current);
        Assert.Equal(new Rational(30), st.Aging.Days0To30);            // 50 due 12 Jun less the credit note of 11 Jun, as of 30 Jun
        Assert.Equal(new Rational(50), st.Aging.Days31To60);           // the May invoice
        Assert.Same(Book.DefaultCurrency, st.Currency);
    }

    [Fact]
    public void Vendor_and_job_statements()
    {
        var v = NewVendor();
        var bill = PostedBill(v, 200, D(6, 2));
        Biz.PayInvoice(bill, Bank, 200, D(6, 9));
        var overpaid = Biz.ApplyPayment(new PaymentRequest { Owner = v.Ref, PostAccount = Payable, TransferAccount = Bank, Amount = -30, Date = D(6, 12) });
        var st = Biz.GetStatement(v.Ref, D(6, 1), D(6, 30), Payable);
        Assert.Equal(new[] { "Bill", "Payment", "Payment" }, st.Rows.Select(r => r.Type));
        Assert.Equal(new Rational(200), st.Rows[0].Charge);
        Assert.Equal(Zero, st.Rows[0].Unpaid);
        Assert.Equal(new Rational(200), st.Rows[1].Credit);
        Assert.Equal("Pre-Payment", Assert.Single(st.Rows[2].Links).Type);
        Assert.Equal(new Rational(-30), st.ClosingBalance);
        Assert.Equal(new Rational(-30), st.Aging.PrePayment);
        Assert.NotNull(overpaid.PrePaymentLot);

        var c = NewCustomer();
        var job = Biz.Save(new Job { Name = "Roof", Owner = c.Ref });
        PostedInvoice(c, 10, D(6, 3));
        var jobInv = Biz.NewInvoice(job.Ref);
        Biz.AddEntry(jobInv, "x", 1, 40, Sales);
        Biz.Post(jobInv, new PostRequest { PostAccount = Receivable, PostDate = D(6, 4) });
        var js = Biz.GetStatement(job.Ref, D(6, 1), D(6, 30));
        Assert.Equal("Roof", js.OwnerName);
        Assert.Equal(new Rational(40), Assert.Single(js.Rows).Charge);
        Assert.Equal(2, Biz.GetStatement(c.Ref, D(6, 1), D(6, 30)).Rows.Count);
    }

    [Fact]
    public void Printable_invoice_carries_header_lines_totals_and_payments()
    {
        var vat = NewTaxTable("VAT", (Vat, AmountType.Percent, 10));
        var terms = Biz.Save(new BillTerm { Name = "Net 14", Description = "Payable within 14 days", DueDays = 14 });
        var c = Biz.Save(new Customer
        {
            Name = "Acme", TermsId = terms.Id,
            Address = new Address { Name = "Acme Inc", Line1 = "1 Road", Phone = "123" }, ShippingAddress = new Address { Name = "Acme Depot" },
        });
        var job = Biz.Save(new Job { Name = "Roof", Owner = c.Ref });
        Biz.Options.CompanyName = "My Co"; Biz.Options.CompanyId = "VAT1";
        var inv = Biz.NewInvoice(job.Ref);
        inv.BillingId = "PO-7"; inv.Notes = "Thank you";
        var a = Biz.AddEntry(inv, "Widgets", 3, 10, Sales, D(6, 1)); a.TaxTableId = vat.Id; a.Taxable = true; a.Discount = 10; a.Action = "Material";
        Biz.AddEntry(inv, "Delivery", 1, 5, Services, D(6, 2));

        var draft = Biz.GetPrintableInvoice(inv);
        Assert.False(draft.IsPosted);
        Assert.Equal((Rational)34.7m, draft.AmountDue);
        Assert.Null(draft.DueDate);

        Biz.Post(inv, new PostRequest { PostAccount = Receivable, PostDate = D(6, 3) });
        Biz.PayInvoice(inv, Bank, 20, D(6, 8), memo: "deposit");
        var p = Biz.GetPrintableInvoice(inv);
        Assert.Equal("Invoice", p.Title);
        Assert.Equal(InvoiceType.CustomerInvoice, p.Type);
        Assert.Equal(inv.Number, p.Number);
        Assert.Equal("My Co", p.Company.Name);
        Assert.Equal("VAT1", p.Company.Id);
        Assert.Equal("Acme", p.OwnerName);
        Assert.Equal(c.Number, p.OwnerNumber);
        Assert.Equal(new[] { "Acme Inc", "1 Road" }, p.BillingAddress.Lines);
        Assert.Equal("Acme Depot", p.ShippingAddress!.Name);
        Assert.Equal("Roof", p.JobName);
        Assert.Equal(D(6, 15), p.DateOpened);
        Assert.Equal(D(6, 3), p.DatePosted);
        Assert.Equal(D(6, 17), p.DueDate);
        Assert.Equal("Payable within 14 days", p.Terms);
        Assert.Equal("PO-7", p.BillingId);
        Assert.Equal("Thank you", p.Notes);
        Assert.Same(Book.DefaultCurrency, p.Currency);

        Assert.Equal(2, p.Lines.Count);
        var l = p.Lines[0];
        Assert.Equal("Widgets", l.Description);
        Assert.Equal("Material", l.Action);
        Assert.Equal(new Rational(3), l.Quantity);
        Assert.Equal(new Rational(10), l.UnitPrice);
        Assert.Equal(new Rational(10), l.Discount);
        Assert.Equal(AmountType.Percent, l.DiscountType);
        Assert.Equal(new Rational(3), l.DiscountValue);
        Assert.True(l.Taxable);
        Assert.Equal(new Rational(27), l.Net);
        Assert.Equal((Rational)2.7m, l.Tax);
        Assert.Equal((Rational)29.7m, l.Total);
        Assert.False(p.Lines[1].Taxable);

        Assert.Equal(new Rational(32), p.Subtotal);
        var tax = Assert.Single(p.Taxes);
        Assert.Equal("VAT", tax.AccountName);
        Assert.Equal((Rational)2.7m, tax.Amount);
        Assert.Equal((Rational)2.7m, p.TaxTotal);
        Assert.Equal((Rational)34.7m, p.Total);
        var pay = Assert.Single(p.Payments);
        Assert.Equal(D(6, 8), pay.Date);
        Assert.Equal("Payment: deposit", pay.Description);
        Assert.Equal(new Rational(20), pay.Amount);
        Assert.Equal(new Rational(20), p.AmountPaid);
        Assert.Equal((Rational)14.7m, p.AmountDue);
        Assert.True(p.IsPosted);
        Assert.False(p.IsPaid);
    }

    [Fact]
    public void Printable_credit_note_shows_the_invoice_it_was_offset_against()
    {
        var c = NewCustomer();
        var inv = PostedInvoice(c, 100);
        var cn = PostedInvoice(c, 30, creditNote: true);
        Biz.AutoApplyPayments(cn);
        var p = Biz.GetPrintableInvoice(cn);
        Assert.Equal("Credit Note", p.Title);
        Assert.Equal(new Rational(30), p.Total);
        Assert.Equal("Invoice " + inv.Number, Assert.Single(p.Payments).Description);
        Assert.Equal(new Rational(30), p.AmountPaid);
        Assert.Equal(Zero, p.AmountDue);
        Assert.True(p.IsPaid);
        var pi = Biz.GetPrintableInvoice(inv);
        Assert.Equal("Credit Note " + cn.Number, Assert.Single(pi.Payments).Description);
        Assert.Equal(new Rational(70), pi.AmountDue);
    }
}
