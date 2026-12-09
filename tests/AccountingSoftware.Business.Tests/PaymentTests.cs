using AccountingSoftware.Core;

namespace AccountingSoftware.Business.Tests;

public class PaymentTests : TestBook
{
    private IReadOnlyList<Lot> BusinessLots => Book.Lots.Where(Biz.IsBusinessLot).ToList();

    [Fact]
    public void Paying_an_invoice_in_full_closes_its_lot()
    {
        var c = NewCustomer();
        var inv = PostedInvoice(c, 100);
        var result = Biz.PayInvoice(inv, Bank, 100, D(6, 10), memo: "cheque", num: "1234");

        var txn = result.Transaction!;
        Assert.Null(result.PrePaymentLot);
        Assert.Equal("Acme", txn.Description);
        Assert.Equal("1234", txn.Num);
        Assert.Equal(D(6, 10), txn.PostedDate);
        Assert.Equal(2, txn.Splits.Count);
        Assert.Equal(new Rational(100), Value(txn, Bank));
        Assert.Equal(new Rational(-100), Value(txn, Receivable));
        Assert.All(txn.Splits, s => { Assert.Equal("Payment", s.Action); Assert.Equal("cheque", s.Memo); });
        Assert.Equal(BusinessTransactionType.Payment, Biz.GetTransactionType(txn));
        Assert.Equal(c.Id, txn.Slots.Get<Guid?>(WellKnownSlots.BusinessOwnerId));
        Assert.Null(txn.ReadOnlyReason);

        Assert.True(Biz.IsPaid(inv));
        Assert.Equal(Rational.Zero, Biz.GetAmountDue(inv));
        Assert.Equal(2, Biz.GetPostedLot(inv)!.GetSplits(Book).Count);
        Assert.Single(BusinessLots);                                   // the temporary payment lot is gone
        Assert.Equal(Rational.Zero, Receivable.Balance);
        Assert.Equal(Rational.Zero, Biz.GetOwnerBalance(c.Ref));
        Assert.Empty(Biz.GetOpenLots(c.Ref, Receivable));
    }

    [Fact]
    public void A_partial_payment_leaves_the_rest_open()
    {
        var inv = PostedInvoice(NewCustomer(), 100);
        Biz.PayInvoice(inv, Bank, 40, D(6, 10));
        Assert.False(Biz.IsPaid(inv));
        Assert.Equal(new Rational(60), Biz.GetAmountDue(inv));
        Biz.PayInvoice(inv, Bank, 60, D(6, 11));
        Assert.True(Biz.IsPaid(inv));
        Assert.Equal(3, Biz.GetPostedLot(inv)!.GetSplits(Book).Count);
    }

    [Fact]
    public void An_overpayment_is_split_and_the_rest_becomes_a_prepayment_used_by_the_next_invoice()
    {
        var c = NewCustomer();
        var inv = PostedInvoice(c, 100);
        var result = Biz.PayInvoice(inv, Bank, 150, D(6, 10));

        var txn = result.Transaction!;
        Assert.True(Biz.IsPaid(inv));
        Assert.Equal(3, txn.Splits.Count);                             // bank, 100 applied, 50 left over
        Assert.True(txn.IsBalanced);
        Assert.Equal(new Rational(-150), Value(txn, Receivable));
        var pre = result.PrePaymentLot!;
        Assert.Equal(BusinessModule.PaymentLotKind, pre.OwnerKind);
        Assert.Equal(c.Id, pre.OwnerId);
        Assert.Equal(c.Ref, Biz.GetLotOwner(pre));
        Assert.Equal(new Rational(-50), pre.GetBalance(Book));
        Assert.Equal(new Rational(-50), Assert.Single(pre.GetSplits(Book)).Amount);
        Assert.Equal(Rational.Zero, Biz.GetOwnerBalance(c.Ref));                               // pre-payments are not counted ...
        Assert.Equal(new Rational(-50), Biz.GetOwnerBalance(c.Ref, includePrePayments: true)); // ... unless asked
        var open = Assert.Single(Biz.GetOpenDocuments(c.Ref, Receivable));
        Assert.Equal("Pre-Payment", open.Type);
        Assert.Equal(new Rational(-50), open.Balance);

        // posting with auto-pay consumes the pre-payment
        var next = Biz.NewInvoice(c.Ref);
        Biz.AddEntry(next, "More", 1, 80, Sales);
        Biz.Post(next, new PostRequest { PostAccount = Receivable, PostDate = D(6, 12), AutoPay = true });
        Assert.Equal(new Rational(30), Biz.GetAmountDue(next));
        Assert.False(Book.Lots.Contains(pre.Id));
        Assert.Equal(2, BusinessLots.Count);
        Assert.Equal(new Rational(30), Receivable.Balance);
    }

    [Fact]
    public void Auto_pay_option_applies_at_posting_without_being_asked()
    {
        Biz.Options.AutoPayInvoices = true;
        var c = NewCustomer();
        var deposit = Biz.ApplyPayment(new PaymentRequest { Owner = c.Ref, PostAccount = Receivable, TransferAccount = Bank, Amount = 30, Date = D(6, 1) });
        Assert.NotNull(deposit.PrePaymentLot);                         // nothing to apply to yet
        var inv = Biz.NewInvoice(c.Ref);
        Biz.AddEntry(inv, "x", 1, 100, Sales);
        Biz.Post(inv, new PostRequest { PostAccount = Receivable });
        Assert.Equal(new Rational(70), Biz.GetAmountDue(inv));
    }

    [Fact]
    public void A_payment_without_selection_and_with_auto_pay_settles_the_oldest_due_documents_first()
    {
        var c = NewCustomer();
        var later = PostedInvoice(c, 60, D(6, 1), due: D(6, 20));
        var sooner = PostedInvoice(c, 70, D(6, 2), due: D(6, 10));
        var result = Biz.ApplyPayment(new PaymentRequest
        {
            Owner = c.Ref, PostAccount = Receivable, TransferAccount = Bank, Amount = 100, Date = D(6, 12), AutoPay = true,
        });
        Assert.True(Biz.IsPaid(sooner));
        Assert.Equal(new Rational(30), Biz.GetAmountDue(later));
        Assert.Null(result.PrePaymentLot);
        Assert.Equal(3, result.Transaction!.Splits.Count);
        Assert.Equal(new Rational(30), Receivable.Balance);
        Assert.Equal(new Rational(30), Biz.GetOwnerBalance(c.Ref));
    }

    [Fact]
    public void A_payment_without_selection_and_without_auto_pay_stays_unattached()
    {
        var c = NewCustomer();
        var inv = PostedInvoice(c, 60);
        var result = Biz.ApplyPayment(new PaymentRequest { Owner = c.Ref, PostAccount = Receivable, TransferAccount = Bank, Amount = 60, Date = D(6, 12) });
        Assert.False(Biz.IsPaid(inv));
        Assert.Equal(new Rational(-60), result.PrePaymentLot!.GetBalance(Book));
        Assert.Equal(2, Biz.GetOpenLots(c.Ref, Receivable).Count);

        // later: balance the two lots without a new transaction
        var none = Biz.ApplyPayment(new PaymentRequest
        {
            Owner = c.Ref, PostAccount = Receivable, Amount = 0, Date = D(6, 13), Lots = new[] { Biz.GetPostedLot(inv)!, result.PrePaymentLot! },
        });
        Assert.Null(none.Transaction);
        Assert.True(Biz.IsPaid(inv));
        Assert.Single(BusinessLots);
    }

    [Fact]
    public void One_payment_can_settle_several_selected_documents()
    {
        var c = NewCustomer();
        var a = PostedInvoice(c, 40);
        var b = PostedInvoice(c, 60);
        var other = PostedInvoice(c, 5);
        var result = Biz.ApplyPayment(new PaymentRequest
        {
            Owner = c.Ref, PostAccount = Receivable, TransferAccount = Bank, Amount = 100, Date = D(6, 12),
            Lots = new[] { Biz.GetPostedLot(a)!, Biz.GetPostedLot(b)! },
        });
        Assert.True(Biz.IsPaid(a));
        Assert.True(Biz.IsPaid(b));
        Assert.False(Biz.IsPaid(other));
        Assert.Null(result.PrePaymentLot);
        Assert.Equal(new[] { -60, -40 }.Select(x => new Rational(x)),
            result.Transaction!.Splits.Where(s => ReferenceEquals(s.Account, Receivable)).Select(s => s.Amount).OrderBy(x => x));
    }

    [Fact]
    public void Invoice_and_credit_note_are_offset_by_a_lot_link_transaction()
    {
        var c = NewCustomer();
        var inv = PostedInvoice(c, 100, D(6, 1));
        var cn = PostedInvoice(c, 30, D(6, 5), creditNote: true);
        Assert.Equal(new Rational(70), Biz.GetOwnerBalance(c.Ref));
        int before = Book.Transactions.Count;

        var result = Biz.ApplyPayment(new PaymentRequest
        {
            Owner = c.Ref, PostAccount = Receivable, Amount = 0, Date = D(6, 6), Lots = new[] { Biz.GetPostedLot(inv)!, Biz.GetPostedLot(cn)! },
        });
        Assert.Null(result.Transaction);
        Assert.Equal(before + 1, Book.Transactions.Count);
        var link = Book.Transactions.Single(t => Biz.GetTransactionType(t) == BusinessTransactionType.Link);
        Assert.Equal("Acme", link.Description);
        Assert.Equal(D(6, 5), link.PostedDate);                        // the later of the two documents
        Assert.Equal(2, link.Splits.Count);
        Assert.All(link.Splits, s =>
        {
            Assert.Same(Receivable, s.Account);
            Assert.Equal("Lot Link", s.Action);
            Assert.Equal("Offset between business items: Credit Note 000002 - Invoice 000001", s.Memo);
        });
        Assert.Equal(new Rational(-30), link.Splits.Single(s => s.LotId == inv.PostedLotId).Amount);
        Assert.Equal(new Rational(30), link.Splits.Single(s => s.LotId == cn.PostedLotId).Amount);
        Assert.True(Biz.IsPaid(cn));
        Assert.Equal(new Rational(70), Biz.GetAmountDue(inv));
        Assert.Equal(new Rational(70), Receivable.Balance);

        // a second credit note re-uses the link transaction
        var cn2 = PostedInvoice(c, 20, D(6, 8), creditNote: true);
        Biz.AutoApplyPayments(cn2);
        Assert.Single(Book.Transactions, t => Biz.GetTransactionType(t) == BusinessTransactionType.Link);
        Assert.Equal(3, link.Splits.Count);                            // merged per lot
        Assert.Equal(new Rational(-50), link.Splits.Single(s => s.LotId == inv.PostedLotId).Amount);
        Assert.Equal(D(6, 8), link.PostedDate);
        Assert.Contains("Credit Note 000003", link.Splits[0].Memo);
        Assert.Equal(new Rational(50), Biz.GetAmountDue(inv));

        // unposting a linked credit note removes the link and re-links the remaining documents
        Biz.Unpost(cn);
        Assert.False(cn.IsPosted);
        Assert.Equal(new Rational(80), Biz.GetAmountDue(inv));
        Assert.True(Biz.IsPaid(cn2));
        Assert.Equal(2, BusinessLots.Count);
        Assert.Equal(new Rational(80), Receivable.Balance);
        Assert.Equal(0, Biz.ScrubLots());
    }

    [Fact]
    public void Unposting_a_paid_invoice_keeps_the_payment_as_a_prepayment()
    {
        var c = NewCustomer();
        var inv = PostedInvoice(c, 100);
        Biz.PayInvoice(inv, Bank, 100, D(6, 10));
        var lotId = inv.PostedLotId!.Value;

        Biz.Unpost(inv);
        var lot = Book.Lots.Get(lotId);
        Assert.Equal(BusinessModule.PaymentLotKind, lot.OwnerKind);
        Assert.Equal(c.Id, lot.OwnerId);
        Assert.Equal("", lot.Title);
        Assert.Null(Biz.FindInvoiceForLot(lot));
        Assert.Equal(new Rational(-100), lot.GetBalance(Book));
        Assert.Equal(new Rational(-100), Receivable.Balance);
        Assert.Equal(new Rational(100), Bank.Balance);

        Biz.Post(inv, new PostRequest { PostAccount = Receivable, AutoPay = true });
        Assert.True(Biz.IsPaid(inv));
        Assert.False(Book.Lots.Contains(lotId));
    }

    [Fact]
    public void Vendor_bills_are_paid_with_money_going_out()
    {
        var v = NewVendor();
        var bill = PostedBill(v, 200);
        var txn = Biz.PayInvoice(bill, Bank, 200, D(6, 10)).Transaction!;
        Assert.Equal(new Rational(-200), Value(txn, Bank));
        Assert.Equal(new Rational(200), Value(txn, Payable));
        Assert.True(Biz.IsPaid(bill));
        Assert.Equal(Rational.Zero, Biz.GetOwnerBalance(v.Ref));

        // a vendor credit note is settled by money coming in
        var cn = PostedBill(v, 50, creditNote: true);
        var refund = Biz.PayInvoice(cn, Bank, 50, D(6, 11)).Transaction!;
        Assert.Equal(new Rational(50), Value(refund, Bank));
        Assert.True(Biz.IsPaid(cn));
    }

    [Fact]
    public void A_prepayment_can_be_refunded()
    {
        var c = NewCustomer();
        var pre = Biz.ApplyPayment(new PaymentRequest { Owner = c.Ref, PostAccount = Receivable, TransferAccount = Bank, Amount = 50, Date = D(6, 1) }).PrePaymentLot!;
        var refund = Biz.ApplyPayment(new PaymentRequest
        {
            Owner = c.Ref, PostAccount = Receivable, TransferAccount = Bank, Amount = -50, Date = D(6, 5), Lots = new[] { pre },
        });
        Assert.Equal(new Rational(-50), Value(refund.Transaction!, Bank));
        Assert.Null(refund.PrePaymentLot);
        Assert.Empty(Biz.GetOpenLots(c.Ref, Receivable));
        Assert.Equal(Rational.Zero, Receivable.Balance);
        Assert.Equal(Rational.Zero, Bank.Balance);
    }

    [Fact]
    public void Write_off_settles_the_remainder_against_an_expense_account()
    {
        var inv = PostedInvoice(NewCustomer(), 100);
        Biz.PayInvoice(inv, Bank, 60, D(6, 10));
        var txn = Biz.WriteOff(inv, BadDebt, D(6, 14))!;
        Assert.Equal(new Rational(40), Value(txn, BadDebt));
        Assert.Equal(new Rational(-40), Value(txn, Receivable));
        Assert.Equal("Write-off", txn.Splits[0].Memo);
        Assert.True(Biz.IsPaid(inv));
        Assert.Null(Biz.WriteOff(inv, BadDebt, D(6, 14)));
    }

    [Fact]
    public void An_existing_bank_transaction_can_be_turned_into_the_payment()
    {
        var c = NewCustomer();
        var inv = PostedInvoice(c, 100);
        var imported = Book.Post(D(6, 9), "DEPOSIT 4711", (Bank, 100), (Sales, -100));
        var bankSplit = imported.FindSplit(Bank)!;
        bankSplit.SetReconcileState(ReconcileState.Cleared);

        var result = Biz.ApplyPayment(new PaymentRequest
        {
            Owner = c.Ref, PostAccount = Receivable, TransferAccount = Bank, Amount = 100, Date = D(6, 9),
            Lots = new[] { Biz.GetPostedLot(inv)! }, ExistingTransaction = imported,
        });
        Assert.Same(imported, result.Transaction);
        Assert.Equal(2, imported.Splits.Count);
        Assert.Same(bankSplit, imported.FindSplit(Bank));
        Assert.Equal(ReconcileState.Cleared, bankSplit.ReconcileState);     // unchanged amount keeps its state
        Assert.Null(imported.FindSplit(Sales));
        Assert.Equal("Acme", imported.Description);
        Assert.Equal(BusinessTransactionType.Payment, Biz.GetTransactionType(imported));
        Assert.True(Biz.IsPaid(inv));
        Assert.Equal(new Rational(-100), Sales.Balance);                    // only the invoice's income remains
    }

    [Fact]
    public void A_payment_through_a_foreign_currency_account_converts_at_the_given_rate()
    {
        var eur = Book.Commodities.Currency("EUR");
        var euroBank = Book.CreateAccount("Euro Bank", AccountType.Bank, eur, Bank.Parent);
        var c = NewCustomer();
        var inv = PostedInvoice(c, 100);
        var result = Biz.PayInvoice(inv, euroBank, 150, D(6, 10), exchangeRate: 0.8m);
        var txn = result.Transaction!;
        Assert.Same(eur, txn.Currency);
        var bank = txn.FindSplit(euroBank)!;
        Assert.Equal(new Rational(120), bank.Amount);
        Assert.Equal(new Rational(120), bank.Value);
        var applied = txn.Splits.Single(s => s.LotId == inv.PostedLotId);
        Assert.Equal(new Rational(-100), applied.Amount);
        Assert.Equal(new Rational(-80), applied.Value);                     // value scaled with the split
        var rest = Assert.Single(result.PrePaymentLot!.GetSplits(Book));
        Assert.Equal(new Rational(-50), rest.Amount);
        Assert.Equal(new Rational(-40), rest.Value);
        Assert.True(txn.IsBalanced);
        Assert.True(Biz.IsPaid(inv));
    }

    [Fact]
    public void Payment_validation()
    {
        var c = NewCustomer(); var other = NewCustomer("Other");
        var inv = PostedInvoice(other, 10);
        PaymentRequest Req(Account post, Account? transfer, Rational amount, params Lot[] lots) =>
            new() { Owner = c.Ref, PostAccount = post, TransferAccount = transfer, Amount = amount, Date = D(6, 1), Lots = lots };
        Assert.Equal(ErrorCode.IncompatibleAccountType, Assert.Throws<AccountingException>(() => Biz.ApplyPayment(Req(Payable, Bank, 10))).Code);
        Assert.Equal(ErrorCode.InvalidArgument, Assert.Throws<AccountingException>(() => Biz.ApplyPayment(Req(Receivable, null, 10))).Code);
        Assert.Equal(ErrorCode.IncompatibleAccountType, Assert.Throws<AccountingException>(() => Biz.ApplyPayment(Req(Receivable, Payable, 10))).Code);
        Assert.Equal(ErrorCode.InvalidArgument, Assert.Throws<AccountingException>(() => Biz.ApplyPayment(Req(Receivable, Bank, 10, Biz.GetPostedLot(inv)!))).Code);
        Assert.Equal(ErrorCode.InvalidState, Assert.Throws<AccountingException>(() => Biz.PayInvoice(Biz.NewInvoice(c.Ref), Bank, 1, D(6, 1))).Code);
        Assert.Single(Book.Transactions);
        Assert.Single(BusinessLots);
    }

    [Fact]
    public void Deleting_a_payment_transaction_reopens_the_document_and_drops_empty_payment_lots()
    {
        var c = NewCustomer();
        var inv = PostedInvoice(c, 100);
        var result = Biz.PayInvoice(inv, Bank, 150, D(6, 10));
        var pre = result.PrePaymentLot!;
        result.Transaction!.Delete();
        Assert.False(Biz.IsPaid(inv));
        Assert.Equal(new Rational(100), Biz.GetAmountDue(inv));
        Assert.False(Book.Lots.Contains(pre.Id));
        Assert.Single(BusinessLots);
    }

    [Fact]
    public void Owner_balance_sums_open_documents_and_job_documents_count_for_the_end_owner()
    {
        var c = NewCustomer();
        var job = Biz.Save(new Job { Name = "J", Owner = c.Ref });
        PostedInvoice(c, 100);
        var jobInv = Biz.NewInvoice(job.Ref);
        Biz.AddEntry(jobInv, "x", 1, 50, Sales);
        Biz.Post(jobInv, new PostRequest { PostAccount = Receivable });
        Biz.PayInvoice(jobInv, Bank, 30, D(6, 10));
        Assert.Equal(new Rational(120), Biz.GetOwnerBalance(c.Ref));
        Assert.Equal(new Rational(120), Biz.GetOwnerBalance(job.Ref));
        Assert.Equal(c.Ref, Biz.GetLotOwner(Biz.GetPostedLot(jobInv)!));
        Assert.Equal("Acme", Biz.GetPostedTransaction(jobInv)!.Description);
        Assert.Equal(2, Biz.InvoicesOf(c.Ref).Count);
        Assert.Single(Biz.InvoicesOf(job.Ref));

        var eur = Book.Commodities.Currency("EUR");
        Book.Prices.Add(Book.DefaultCurrency, eur, D(6, 1), 0.5m);
        Assert.Equal(new Rational(60), Biz.GetOwnerBalance(c.Ref, eur));
    }

    [Fact]
    public void Scrub_removes_empty_payment_lots_and_orphaned_document_lots()
    {
        var c = NewCustomer();
        var stray = Book.CreateLot(Receivable, "", BusinessModule.PaymentLotKind, c.Id);
        var orphan = Book.CreateLot(Receivable, "Invoice 9", BusinessModule.InvoiceLotKind, Guid.NewGuid());
        Assert.Equal(3, Biz.ScrubLots());
        Assert.False(Book.Lots.Contains(stray.Id));
        Assert.False(Book.Lots.Contains(orphan.Id));
    }
}
