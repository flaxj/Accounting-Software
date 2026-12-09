using AccountingSoftware.Core;

namespace AccountingSoftware.Business.Tests;

/// <summary>Regression tests for the findings of the independent module review.</summary>
public class ReviewRegressionTests : TestBook
{
    private IReadOnlyList<Lot> BusinessLots => Book.Lots.Where(Biz.IsBusinessLot).ToList();

    private PaymentResult Deposit(Customer c, Rational amount, DateOnly date) =>
        Biz.ApplyPayment(new PaymentRequest { Owner = c.Ref, PostAccount = Receivable, TransferAccount = Bank, Amount = amount, Date = date, AutoPay = false });

    private Invoice Draft(Customer c, Rational amount)
    {
        var inv = Biz.NewInvoice(c.Ref);
        Biz.AddEntry(inv, "Work", 1, amount, Sales);
        return inv;
    }

    // ------------------------------------------------------------------ aging as of a date

    [Fact]
    public void Aging_between_a_prepayment_and_its_later_invoice_shows_the_prepayment()
    {
        var c = NewCustomer();
        Deposit(c, 100, D(5, 10));
        var inv = Draft(c, 100);
        Biz.Post(inv, new PostRequest { PostAccount = Receivable, PostDate = D(6, 1), AutoPay = true });
        Assert.True(Biz.IsPaid(inv));                                   // the deposit now sits in the invoice's lot

        var report = Biz.GetAging(new AgingOptions { ReportDate = D(5, 31) });
        var buckets = Assert.Single(report.Rows).Buckets;
        Assert.Equal(new Rational(-100), buckets.PrePayment);
        Assert.Equal(new Rational(-100), buckets.Total);
        Assert.Empty(report.Unprocessed);
        Assert.Equal(Receivable.GetBalanceAsOf(D(5, 31)), Assert.Single(report.AccountTotals).Buckets.Total);

        var statement = Biz.GetStatement(c.Ref, D(5, 1), D(5, 31));
        Assert.Equal(new Rational(-100), statement.Aging.PrePayment);
        Assert.Equal(statement.ClosingBalance, statement.Aging.Total);

        Assert.Empty(Biz.GetAging(new AgingOptions { ReportDate = D(6, 1) }).Rows);   // settled once the invoice exists
    }

    // ------------------------------------------------------------------ lot balancing

    [Fact]
    public void A_prepayment_lot_with_several_splits_is_applied_completely()
    {
        var c = NewCustomer();
        var inv = PostedInvoice(c, 100);
        Biz.PayInvoice(inv, Bank, 60, D(6, 10));
        Biz.PayInvoice(inv, Bank, 40, D(6, 11));
        Biz.Unpost(inv);
        var pre = Assert.Single(Biz.GetOpenLots(c.Ref, Receivable));
        Assert.Equal(2, pre.GetSplits(Book).Count);                     // both payments stay with the owner

        Biz.Post(inv, new PostRequest { PostAccount = Receivable, PostDate = D(6, 12), AutoPay = true });
        Assert.True(Biz.IsPaid(inv));
        Assert.Equal(Rational.Zero, Biz.GetAmountDue(inv));
        Assert.False(Book.Lots.Contains(pre.Id));
        Assert.Empty(Biz.GetOpenLots(c.Ref, Receivable));
        Assert.Empty(Biz.GetDocumentsDue(true, 365));
    }

    [Fact]
    public void A_prepayment_lot_with_several_splits_is_applied_until_the_document_is_paid_and_the_rest_stays()
    {
        var c = NewCustomer();
        var first = PostedInvoice(c, 100);
        Biz.PayInvoice(first, Bank, 60, D(6, 10));
        Biz.PayInvoice(first, Bank, 40, D(6, 11));
        Biz.Unpost(first);
        var pre = Assert.Single(Biz.GetOpenLots(c.Ref, Receivable));

        var smaller = PostedInvoice(c, 75, D(6, 12));
        Biz.ApplyPayment(new PaymentRequest
        {
            Owner = c.Ref, PostAccount = Receivable, Amount = 0, Date = D(6, 12), Lots = new[] { Biz.GetPostedLot(smaller)!, pre },
        });
        Assert.True(Biz.IsPaid(smaller));
        Assert.Equal(new Rational(-25), pre.GetBalance(Book));
        Assert.Equal(new Rational(-25), Receivable.Balance);
    }

    // ------------------------------------------------------------------ locked periods

    [Fact]
    public void Auto_pay_does_not_divide_a_payment_in_a_locked_period_without_the_override()
    {
        var c = NewCustomer();
        var deposit = Deposit(c, 150, D(5, 1));
        var payment = deposit.Transaction!;
        payment.Approve();
        Book.AutoReadOnlyDays = 10;                                     // everything before 5 June is locked
        int journal = Book.Journal.ForTransaction(payment.Id).Count();

        var inv = Draft(c, 100);
        Biz.Post(inv, new PostRequest { PostAccount = Receivable, PostDate = D(6, 10), AutoPay = true });
        Assert.Equal(new Rational(100), Biz.GetAmountDue(inv));         // nothing applied ...
        Assert.Equal(2, payment.Splits.Count);                          // ... and the locked payment is untouched
        Assert.NotNull(payment.ApprovedBy);
        Assert.Equal(journal, Book.Journal.ForTransaction(payment.Id).Count());
        Assert.Equal(1, Biz.AutoApplyPayments(inv));                    // the skipped step is reported

        var result = Biz.ApplyPayment(new PaymentRequest
        {
            Owner = c.Ref, PostAccount = Receivable, Amount = 0, Date = D(6, 10), Lots = new[] { Biz.GetPostedLot(inv)!, deposit.PrePaymentLot! },
        });
        Assert.Equal(1, result.SkippedReadOnlySteps);
        Assert.False(Biz.IsPaid(inv));

        // with the caller's explicit override the payment is divided (journaled as an override)
        Assert.Equal(0, Biz.AutoApplyPayments(inv, overrideReadOnly: true));
        Assert.True(Biz.IsPaid(inv));
        Assert.Equal(3, payment.Splits.Count);
        Assert.Equal(new Rational(-50), deposit.PrePaymentLot!.GetBalance(Book));
    }

    [Fact]
    public void A_whole_locked_payment_can_still_be_applied_because_only_lot_membership_changes()
    {
        var c = NewCustomer();
        var deposit = Deposit(c, 100, D(5, 1));
        deposit.Transaction!.Approve();
        Book.AutoReadOnlyDays = 10;
        var inv = Draft(c, 100);
        Biz.Post(inv, new PostRequest { PostAccount = Receivable, PostDate = D(6, 10), AutoPay = true });
        Assert.True(Biz.IsPaid(inv));
        Assert.NotNull(deposit.Transaction!.ApprovedBy);                // a metadata edit keeps the approval
        Assert.Equal(2, deposit.Transaction!.Splits.Count);
    }

    [Fact]
    public void A_lot_link_for_documents_in_a_locked_period_is_dated_on_the_first_open_day()
    {
        var c = NewCustomer();
        var inv = PostedInvoice(c, 100, D(5, 1));
        var cn = PostedInvoice(c, 30, D(5, 2), creditNote: true);
        Book.AutoReadOnlyDays = 10;
        var threshold = Book.AutoReadOnlyThreshold()!.Value;

        Biz.ApplyPayment(new PaymentRequest
        {
            Owner = c.Ref, PostAccount = Receivable, Amount = 0, Date = D(6, 15), Lots = new[] { Biz.GetPostedLot(inv)!, Biz.GetPostedLot(cn)! },
        });
        var link = Book.Transactions.Single(t => Biz.GetTransactionType(t) == BusinessTransactionType.Link);
        Assert.Equal(threshold, link.PostedDate);
        Assert.False(link.IsReadOnly);
        Assert.True(Biz.IsPaid(cn));
        Assert.Equal(new Rational(70), Biz.GetAmountDue(inv));
        Assert.DoesNotContain(Book.Journal.ForTransaction(link.Id), j => j.OverrodeReadOnly);
    }

    [Fact]
    public void A_read_only_lot_link_is_not_extended_or_deleted_without_the_override()
    {
        var c = NewCustomer();
        var inv = PostedInvoice(c, 100, D(6, 1));
        var cn = PostedInvoice(c, 30, D(6, 2), creditNote: true);
        Biz.AutoApplyPayments(cn);
        var link = Book.Transactions.Single(t => Biz.GetTransactionType(t) == BusinessTransactionType.Link);
        link.SetReadOnly("audited");

        // a second credit note gets its own link instead of rewriting the read-only one
        var cn2 = PostedInvoice(c, 20, D(6, 3), creditNote: true);
        Biz.AutoApplyPayments(cn2);
        Assert.Equal(2, link.Splits.Count);
        Assert.Equal(2, Book.Transactions.Count(t => Biz.GetTransactionType(t) == BusinessTransactionType.Link));
        Assert.Equal(new Rational(50), Biz.GetAmountDue(inv));

        // unposting would have to delete the read-only link
        var error = Assert.Throws<AccountingException>(() => Biz.Unpost(cn));
        Assert.Equal(ErrorCode.ReadOnly, error.Code);
        Assert.True(cn.IsPosted);
        Assert.NotNull(Book.FindTransaction(link.Id));
        Assert.Equal(new Rational(50), Biz.GetAmountDue(inv));

        Biz.Unpost(cn, overrideLockedPeriod: true);
        Assert.False(cn.IsPosted);
        Assert.Null(Book.FindTransaction(link.Id));
        Assert.Equal(new Rational(80), Biz.GetAmountDue(inv));
    }

    [Fact]
    public void Scrub_rewrites_memos_of_read_only_links_only_with_the_override()
    {
        var c = NewCustomer();
        var inv = PostedInvoice(c, 100, D(6, 1));
        var cn = PostedInvoice(c, 30, D(6, 2), creditNote: true);
        Biz.AutoApplyPayments(cn);
        var link = Book.Transactions.Single(t => Biz.GetTransactionType(t) == BusinessTransactionType.Link);
        link.Edit(t => { foreach (var s in t.Splits) s.Memo = "edited"; });
        link.SetReadOnly("audited");

        Assert.Equal(0, Biz.ScrubLots());
        Assert.All(link.Splits, s => Assert.Equal("edited", s.Memo));
        Assert.Equal(1, Biz.ScrubLots(overrideReadOnly: true));
        Assert.All(link.Splits, s => Assert.StartsWith("Offset between business items:", s.Memo));
    }

    // ------------------------------------------------------------------ reversals

    [Fact]
    public void A_posting_transaction_cannot_be_reversed()
    {
        var c = NewCustomer();
        var inv = PostedInvoice(c, 100);
        var txn = Biz.GetPostedTransaction(inv)!;
        var error = Assert.Throws<AccountingException>(() => txn.Reverse());
        Assert.Equal(ErrorCode.Vetoed, error.Code);
        Assert.Single(Book.Transactions);
        Assert.Null(txn.ReversedBy);
        Assert.Equal(new Rational(100), Receivable.Balance);
        Assert.Equal(new Rational(100), Biz.GetAmountDue(inv));
    }

    [Fact]
    public void A_lot_link_cannot_be_reversed()
    {
        var c = NewCustomer();
        PostedInvoice(c, 100, D(6, 1));
        var cn = PostedInvoice(c, 30, D(6, 2), creditNote: true);
        Biz.AutoApplyPayments(cn);
        var link = Book.Transactions.Single(t => Biz.GetTransactionType(t) == BusinessTransactionType.Link);
        Assert.Equal(ErrorCode.Vetoed, Assert.Throws<AccountingException>(() => link.Reverse()).Code);
        Assert.True(Biz.IsPaid(cn));
    }

    [Fact]
    public void Reversing_a_payment_keeps_ledger_and_sub_ledger_in_step()
    {
        var c = NewCustomer();
        var inv = PostedInvoice(c, 100);
        var payment = Biz.PayInvoice(inv, Bank, 100, D(6, 10)).Transaction!;

        var reversal = payment.Reverse(D(6, 14));                       // the cheque bounced
        Assert.Equal(BusinessTransactionType.Payment, Biz.GetTransactionType(reversal));
        Assert.Equal(c.Id, reversal.Slots.Get<Guid?>(WellKnownSlots.BusinessOwnerId));
        var split = reversal.FindSplit(Receivable)!;
        var lot = Book.Lots.Get(split.LotId!.Value);
        Assert.Equal(BusinessModule.PaymentLotKind, lot.OwnerKind);
        Assert.Equal(c.Ref, Biz.GetLotOwner(lot));
        Assert.Equal(new Rational(100), lot.GetBalance(Book));

        // the receivable is open again in the ledger and in the sub-ledger
        Assert.Equal(new Rational(100), Receivable.Balance);
        var report = Biz.GetAging();
        Assert.Empty(report.Unprocessed);
        Assert.Equal(Receivable.Balance, Assert.Single(report.AccountTotals).Buckets.Total);
        Assert.Equal(new Rational(100), Biz.GetOwnerBalance(c.Ref, includePrePayments: true));
        var open = Assert.Single(Biz.GetOpenDocuments(c.Ref, Receivable));
        Assert.Equal(new Rational(100), open.Balance);
        Assert.Equal(new Rational(100), Biz.GetStatement(c.Ref, D(6, 1), D(6, 30)).ClosingBalance);

        // and can be settled like anything else
        Biz.ApplyPayment(new PaymentRequest { Owner = c.Ref, PostAccount = Receivable, TransferAccount = Bank, Amount = 100, Date = D(6, 15), Lots = new[] { lot } });
        Assert.Equal(Rational.Zero, Receivable.Balance);
        Assert.Empty(Biz.GetOpenLots(c.Ref, Receivable));
        Assert.Equal(0, Biz.ScrubLots());
    }

    // ------------------------------------------------------------------ existing transaction as payment

    [Fact]
    public void A_business_transaction_cannot_be_taken_over_as_a_payment()
    {
        var c = NewCustomer();
        var inv = PostedInvoice(c, 100);
        var payment = Biz.PayInvoice(inv, Bank, 100, D(6, 10)).Transaction!;
        var other = PostedInvoice(c, 50);
        var cn = PostedInvoice(c, 10, creditNote: true);
        Biz.AutoApplyPayments(cn);
        var link = Book.Transactions.Single(t => Biz.GetTransactionType(t) == BusinessTransactionType.Link);
        int lots = BusinessLots.Count;

        PaymentRequest Req(Transaction existing, bool overrideReadOnly = false) => new()
        {
            Owner = c.Ref, PostAccount = Receivable, TransferAccount = Bank, Amount = 50, Date = D(6, 12),
            Lots = new[] { Biz.GetPostedLot(other)! }, ExistingTransaction = existing, OverrideReadOnly = overrideReadOnly,
        };
        Assert.Equal(ErrorCode.InvalidState, Assert.Throws<AccountingException>(() => Biz.ApplyPayment(Req(payment))).Code);
        Assert.Equal(ErrorCode.InvalidState, Assert.Throws<AccountingException>(() => Biz.ApplyPayment(Req(Biz.GetPostedTransaction(inv)!, true))).Code);
        Assert.Equal(ErrorCode.InvalidState, Assert.Throws<AccountingException>(() => Biz.ApplyPayment(Req(link, true))).Code);

        var voided = Book.Post(D(6, 9), "DEPOSIT", (Bank, 50), (Sales, -50));
        voided.Void("mistake");
        Assert.Equal(ErrorCode.InvalidState, Assert.Throws<AccountingException>(() => Biz.ApplyPayment(Req(voided, true))).Code);
        var editing = Book.Post(D(6, 9), "DEPOSIT", (Bank, 50), (Sales, -50));
        editing.BeginEdit();
        Assert.Equal(ErrorCode.InvalidState, Assert.Throws<AccountingException>(() => Biz.ApplyPayment(Req(editing))).Code);
        editing.Rollback();

        // nothing was touched
        Assert.True(Biz.IsPaid(inv));
        Assert.Equal(2, payment.Splits.Count);
        Assert.Equal(BusinessTransactionType.Invoice, Biz.GetTransactionType(Biz.GetPostedTransaction(inv)!));
        Assert.Equal(2, Biz.GetPostedTransaction(inv)!.Splits.Count);
        Assert.Equal(2, link.Splits.Count);
        Assert.Equal(new Rational(40), Biz.GetAmountDue(other));
        Assert.Equal(lots, BusinessLots.Count);
    }

    // ------------------------------------------------------------------ owner currency / job owner

    [Fact]
    public void An_owner_currency_cannot_change_once_documents_or_payments_exist()
    {
        var eur = Book.Commodities.Currency("EUR");
        var fresh = NewCustomer("Fresh");
        fresh.Currency = eur.UniqueName;
        Biz.Save(fresh);                                                // nothing posted yet: fine
        Assert.Same(eur, Biz.CurrencyOf(fresh.Ref));

        var c = NewCustomer();
        var inv = PostedInvoice(c, new Rational(1005, 100));
        string usd = c.Currency;
        c.Currency = eur.UniqueName;
        Assert.Equal(ErrorCode.InvalidState, Assert.Throws<AccountingException>(() => Biz.Save(c)).Code);
        Assert.Same(Book.DefaultCurrency, Biz.CurrencyOf(inv));         // a posted document keeps its own currency
        Assert.Same(Book.DefaultCurrency, Biz.GetPrintableInvoice(inv).Currency);
        c.Currency = usd;
        Biz.Save(c);
        Assert.Equal(new Rational(1005, 100), Biz.GetOwnerBalance(c.Ref));

        // a pre-payment alone pins the currency too
        var payer = NewCustomer("Payer");
        Deposit(payer, 10, D(6, 1));
        payer.Currency = eur.UniqueName;
        Assert.Equal(ErrorCode.InvalidState, Assert.Throws<AccountingException>(() => Biz.Save(payer)).Code);

        var v = NewVendor();
        PostedBill(v, 5);
        v.Currency = eur.UniqueName;
        Assert.Equal(ErrorCode.InvalidState, Assert.Throws<AccountingException>(() => Biz.Save(v)).Code);

        // once the document is unposted (and nothing else is in the ledger) the change is allowed
        var movable = NewCustomer("Movable");
        var doc = PostedInvoice(movable, 7);
        Biz.Unpost(doc);
        movable.Currency = eur.UniqueName;
        Biz.Save(movable);
        Biz.Save(doc);
        Assert.Equal(eur.UniqueName, doc.Currency);
    }

    [Fact]
    public void A_job_cannot_move_to_another_owner_while_it_has_posted_documents()
    {
        var a = NewCustomer("A"); var b = NewCustomer("B");
        var job = Biz.Save(new Job { Name = "Roof", Owner = a.Ref });
        var inv = Biz.NewInvoice(job.Ref);
        Biz.AddEntry(inv, "x", 1, 50, Sales);
        Biz.Save(inv);
        job.Owner = b.Ref;
        Biz.Save(job);                                                  // only a draft: fine
        job.Owner = a.Ref;
        Biz.Save(job);

        Biz.Post(inv, new PostRequest { PostAccount = Receivable });
        job.Owner = b.Ref;
        Assert.Equal(ErrorCode.InvalidState, Assert.Throws<AccountingException>(() => Biz.Save(job)).Code);
        job.Owner = a.Ref;
        job.Name = "Roof repair";
        Biz.Save(job);                                                  // other changes are still fine
        Assert.Equal(new Rational(50), Biz.GetOwnerBalance(a.Ref));
        Assert.Equal(Rational.Zero, Biz.GetOwnerBalance(b.Ref));
    }

    // ------------------------------------------------------------------ charge-backs

    private (Invoice Bill, InvoiceEntry Entry) BillableBill(OwnerRef billTo, bool post = true)
    {
        var bill = Biz.NewInvoice(NewVendor().Ref);
        var e = Biz.AddEntry(bill, "Parts", 2, 50, Supplies);
        e.Billable = true; e.BillTo = billTo;
        if (post) Biz.Post(bill, new PostRequest { PostAccount = Payable }); else Biz.Save(bill);
        return (bill, e);
    }

    [Fact]
    public void Removing_a_charged_line_from_the_customer_invoice_makes_the_source_line_billable_again()
    {
        var c = NewCustomer();
        var (bill, entry) = BillableBill(c.Ref);
        var inv = Biz.NewInvoice(c.Ref);
        Biz.AddEntry(inv, "Own work", 1, 10, Sales);
        var line = Biz.ChargeBack(inv, Assert.Single(Biz.GetBillableEntries(c.Ref)), Sales);
        Assert.Equal(entry.Id, line.ChargedFromEntryId);
        Biz.Save(inv);                                                  // saving with the line keeps the marker
        Assert.Equal(inv.Id, entry.ChargedToInvoiceId);

        inv.Entries.Remove(line);
        Biz.Save(inv);
        Assert.Null(entry.ChargedToInvoiceId);
        var again = Assert.Single(Biz.GetBillableEntries(c.Ref));
        Assert.Same(entry, again.Entry);
        Biz.Save(bill);                                                 // the posted bill is still consistent

        var second = Biz.ChargeBack(inv, again, Sales);                 // and can be charged once more
        Assert.Equal(2, inv.Entries.Count);
        Assert.Equal(new Rational(50), second.Price);
        Assert.Empty(Biz.GetBillableEntries(c.Ref));

        // a copy of the invoice does not claim the source line
        var copy = Biz.Copy(inv);
        Assert.All(copy.Entries, e => Assert.Null(e.ChargedFromEntryId));
    }

    [Fact]
    public void Charge_back_validates_source_state_customer_and_currency()
    {
        var c = NewCustomer(); var other = NewCustomer("Other");
        var (draftBill, draftEntry) = BillableBill(c.Ref, post: false);
        var inv = Biz.NewInvoice(c.Ref);
        Assert.Equal(ErrorCode.InvalidState, Assert.Throws<AccountingException>(() => Biz.ChargeBack(inv, new BillableEntry(draftBill, draftEntry), Sales)).Code);

        var (bill, entry) = BillableBill(c.Ref);
        var billable = new BillableEntry(bill, entry);
        var wrong = Biz.NewInvoice(other.Ref);
        Assert.Equal(ErrorCode.InvalidArgument, Assert.Throws<AccountingException>(() => Biz.ChargeBack(wrong, billable, Sales)).Code);
        Assert.Equal(ErrorCode.InvalidArgument, Assert.Throws<AccountingException>(() => Biz.ChargeBack(inv, new BillableEntry(draftBill, entry), Sales)).Code);
        Assert.Null(entry.ChargedToInvoiceId);
        Assert.Empty(inv.Entries);
        Assert.Empty(wrong.Entries);

        // another currency needs a rate
        var eur = Book.Commodities.Currency("EUR");
        var euro = Biz.Save(new Customer { Name = "Euro", Currency = eur.UniqueName });
        var (euroBill, euroEntry) = BillableBill(euro.Ref);
        var euroInv = Biz.NewInvoice(euro.Ref);
        var euroBillable = new BillableEntry(euroBill, euroEntry);
        Assert.Equal(ErrorCode.InvalidArgument, Assert.Throws<AccountingException>(() => Biz.ChargeBack(euroInv, euroBillable, Sales)).Code);
        var line = Biz.ChargeBack(euroInv, euroBillable, Sales, exchangeRate: new Rational(9, 10));
        Assert.Equal(new Rational(45), line.Price);
    }

    // ------------------------------------------------------------------ scrub

    [Fact]
    public void Scrub_gives_the_excess_of_an_over_applied_document_back_as_a_prepayment()
    {
        var c = NewCustomer();
        var inv = PostedInvoice(c, 100);
        var payment = Biz.PayInvoice(inv, Bank, 100, D(6, 10)).Transaction!;
        payment.Edit(t =>
        {
            t.FindSplit(Bank)!.Value = 130; t.FindSplit(Bank)!.Amount = 130;
            t.FindSplit(Receivable)!.Value = -130; t.FindSplit(Receivable)!.Amount = -130;
        });
        Assert.Equal(new Rational(-30), LotBalance(inv));              // over-applied: looks like a credit document

        Assert.Equal(1, Biz.ScrubLots());
        Assert.True(Biz.IsPaid(inv));
        var pre = Assert.Single(Biz.GetOpenLots(c.Ref, Receivable));
        Assert.Null(Biz.FindInvoiceForLot(pre));
        Assert.Equal(new Rational(-30), pre.GetBalance(Book));
        Assert.Equal(3, payment.Splits.Count);
        Assert.True(payment.IsBalanced);
        Assert.Equal(new Rational(-30), Receivable.Balance);
        Assert.Equal(0, Biz.ScrubLots());
    }

    [Fact]
    public void Scrub_moves_whole_excess_payments_out_of_an_over_applied_document()
    {
        var c = NewCustomer();
        var inv = PostedInvoice(c, 100);
        Biz.PayInvoice(inv, Bank, 100, D(6, 10));
        // a second payment forced into the already settled document
        var extra = Deposit(c, 40, D(6, 11));
        extra.Transaction!.FindSplit(Receivable)!.SetLot(inv.PostedLotId);
        Assert.Equal(new Rational(-40), LotBalance(inv));

        Assert.Equal(1, Biz.ScrubLots());
        Assert.True(Biz.IsPaid(inv));
        Assert.Equal(2, extra.Transaction!.Splits.Count);               // moved whole, not divided
        Assert.Equal(new Rational(-40), Assert.Single(Biz.GetOpenLots(c.Ref, Receivable)).GetBalance(Book));
    }

    [Fact]
    public void Scrub_puts_payment_splits_that_lost_their_lot_into_a_payment_lot()
    {
        var c = NewCustomer();
        var deposit = Deposit(c, 50, D(6, 1));
        var split = deposit.Transaction!.FindSplit(Receivable)!;
        split.SetLot(null);                                             // e.g. the split was moved to another account and back
        Assert.Empty(Biz.GetOpenLots(c.Ref, Receivable));
        Assert.Single(Biz.GetAging().Unprocessed);

        Assert.Equal(1, Biz.ScrubLots());
        var lot = Assert.Single(Biz.GetOpenLots(c.Ref, Receivable));
        Assert.Equal(lot.Id, split.LotId);
        Assert.Equal(c.Ref, Biz.GetLotOwner(lot));
        Assert.Equal(new Rational(-50), lot.GetBalance(Book));
        Assert.Empty(Biz.GetAging().Unprocessed);
        Assert.Equal(0, Biz.ScrubLots());
    }

    [Fact]
    public void Scrub_leaves_an_unapplied_prepayment_next_to_an_open_document_alone()
    {
        var c = NewCustomer();
        var inv = PostedInvoice(c, 60);
        Deposit(c, 60, D(6, 12));
        Assert.Equal(0, Biz.ScrubLots());
        Assert.False(Biz.IsPaid(inv));
        Assert.Equal(2, Biz.GetOpenLots(c.Ref, Receivable).Count);
    }

    [Fact]
    public void Scrub_takes_zero_amount_splits_out_of_business_lots()
    {
        var c = NewCustomer();
        var inv = PostedInvoice(c, 100);
        var payment = Biz.PayInvoice(inv, Bank, 100, D(6, 10)).Transaction!;
        payment.Edit(t => t.AddSplit(Receivable, 0, 0, "nothing").LotId = inv.PostedLotId);
        var zero = payment.Splits.SingleOrDefault(x => x.Amount.IsZero);
        if (zero is null) { Assert.Equal(0, Biz.ScrubLots()); return; }   // the ledger dropped the empty split itself
        Assert.Equal(inv.PostedLotId, zero.LotId);

        Assert.Equal(1, Biz.ScrubLots());
        Assert.Null(zero.LotId);
        Assert.True(Biz.IsPaid(inv));
        Assert.Equal(0, Biz.ScrubLots());
    }

    // ------------------------------------------------------------------ failed posting

    [Fact]
    public void A_post_refused_by_the_ledger_leaves_no_trace()
    {
        var terms = Biz.Save(new BillTerm { Name = "Net 30", DueDays = 30 });
        var vat = NewTaxTable("VAT", (Vat, AmountType.Percent, 10));
        var c = NewCustomer();
        var inv = Biz.NewInvoice(c.Ref);
        inv.TermsId = terms.Id;
        var e = Biz.AddEntry(inv, "Work", 1, 100, Sales);
        e.TaxTableId = vat.Id; e.Taxable = true;
        long counter = Book.GetCounter(BusinessModule.InvoiceCounter);
        int termCount = Biz.BillTerms.Count, tableCount = Biz.TaxTables.Count;

        void AssertUntouched()
        {
            Assert.False(inv.IsPosted);
            Assert.Equal("", inv.Number);
            Assert.Equal(counter, Book.GetCounter(BusinessModule.InvoiceCounter));
            Assert.Equal(terms.Id, inv.TermsId);
            Assert.Equal(vat.Id, e.TaxTableId);
            Assert.Null(terms.ChildId);
            Assert.Null(vat.ChildId);
            Assert.Equal(termCount, Biz.BillTerms.Count);
            Assert.Equal(tableCount, Biz.TaxTables.Count);
            Assert.Empty(Book.Transactions);
            Assert.Equal(0, Book.Lots.Count);
            Assert.False(Biz.Invoices.Contains(inv.Id));
        }

        // locked period
        Book.AutoReadOnlyDays = 10;
        Assert.Equal(ErrorCode.ReadOnly, Assert.Throws<AccountingException>(() => Biz.Post(inv, new PostRequest { PostAccount = Receivable, PostDate = D(5, 1) })).Code);
        AssertUntouched();
        Book.AutoReadOnlyDays = 0;

        // veto by another module at commit time
        bool veto = true;
        Book.TransactionCommitting += (_, args) => { if (veto) args.Veto("four eyes"); };
        Assert.Equal(ErrorCode.Vetoed, Assert.Throws<AccountingException>(() => Biz.Post(inv, new PostRequest { PostAccount = Receivable })).Code);
        AssertUntouched();

        // read-only book
        Book.IsReadOnly = true;
        Assert.Throws<AccountingException>(() => Biz.Post(inv, new PostRequest { PostAccount = Receivable }));
        Book.IsReadOnly = false;
        AssertUntouched();

        // the next successful posting gets the first number: no gap in the sequence
        veto = false;
        Biz.Post(inv, new PostRequest { PostAccount = Receivable });
        Assert.Equal("000001", inv.Number);
        Assert.Equal(counter + 1, Book.GetCounter(BusinessModule.InvoiceCounter));
        Assert.NotNull(terms.ChildId);
    }

    // ------------------------------------------------------------------ persistence of the new state

    [Fact]
    public void Charge_back_links_and_reversal_lots_survive_a_round_trip()
    {
        var c = NewCustomer();
        var (bill, entry) = BillableBill(c.Ref);
        var inv = Biz.NewInvoice(c.Ref);
        var line = Biz.ChargeBack(inv, Assert.Single(Biz.GetBillableEntries(c.Ref)), Sales);
        var paid = PostedInvoice(c, 100);
        var reversal = Biz.PayInvoice(paid, Bank, 100, D(6, 10)).Transaction!.Reverse();

        var loaded = BookSerializer.Deserialize(BookSerializer.Serialize(Book), Clock);
        var biz = loaded.Business();
        var loadedInv = biz.Invoices.Get(inv.Id);
        Assert.Equal(entry.Id, loadedInv.Entries.Single(x => x.Id == line.Id).ChargedFromEntryId);
        Assert.Equal(inv.Id, biz.Invoices.Get(bill.Id).Entries.Single().ChargedToInvoiceId);
        var loadedReversal = loaded.FindTransaction(reversal.Id)!;
        Assert.Equal(BusinessTransactionType.Payment, biz.GetTransactionType(loadedReversal));
        var receivable = loaded.FindAccount(Receivable.Id)!;
        Assert.Equal(new Rational(100), biz.GetOwnerBalance(c.Ref, includePrePayments: true));
        Assert.Empty(biz.GetAging().Unprocessed);
        Assert.Equal(receivable.Balance, biz.GetAging().AccountTotals.Single().Buckets.Total);
        Assert.Equal(0, biz.ScrubLots());
    }
}
