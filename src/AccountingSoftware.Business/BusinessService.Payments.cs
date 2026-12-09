using AccountingSoftware.Core;

namespace AccountingSoftware.Business;

/// <summary>Parameters of <see cref="BusinessService.ApplyPayment"/>.</summary>
public sealed class PaymentRequest
{
    /// <summary>The customer, vendor, employee or job the payment is for (a job pays for its owner).</summary>
    public required OwnerRef Owner { get; init; }
    /// <summary>The receivable / payable account, in the owner's currency.</summary>
    public required Account PostAccount { get; init; }
    /// <summary>Where the money goes to or comes from (bank, cash, or an expense account for a write-off).
    /// Required unless <see cref="Amount"/> is zero; must not be a receivable or payable account.</summary>
    public Account? TransferAccount { get; init; }
    /// <summary>Amount in the posting account's currency. Positive = money received (customer payment, vendor
    /// refund); negative = money paid out (vendor / employee payment, customer refund). Zero = no transaction, only
    /// balance the selected lots against each other (e.g. invoice against credit note).</summary>
    public Rational Amount { get; init; }
    /// <summary>When the transfer account is in another currency: transfer-currency units per one unit of the posting currency. Default 1.</summary>
    public Rational ExchangeRate { get; init; } = Rational.One;
    /// <summary>Payment date.</summary>
    public required DateOnly Date { get; init; }
    /// <summary>Memo of both splits.</summary>
    public string Memo { get; init; } = "";
    /// <summary>Transaction number (cheque number).</summary>
    public string Num { get; init; } = "";
    /// <summary>The documents / pre-payments (their lots) to pay. Empty: with auto-pay all open lots of the owner
    /// in the posting account, oldest first; without it the payment stays an unattached pre-payment.</summary>
    public IReadOnlyList<Lot>? Lots { get; init; }
    /// <summary>Used when <see cref="Lots"/> is empty. Default: the book option for the owner's document family.</summary>
    public bool? AutoPay { get; init; }
    /// <summary>An existing (e.g. imported bank) transaction to turn into the payment: its split in the transfer
    /// account is kept, all its other splits are replaced by the receivable / payable split.</summary>
    public Transaction? ExistingTransaction { get; init; }
    /// <summary>Allow a date inside the book's read-only period, re-using a read-only existing transaction, and
    /// dividing read-only payment transactions while applying them (journaled as overrides).</summary>
    public bool OverrideReadOnly { get; init; }
}

/// <summary>Outcome of <see cref="BusinessService.ApplyPayment"/>.</summary>
/// <param name="Transaction">The payment transaction; null when the amount was zero.</param>
/// <param name="PrePaymentLot">The lot holding what was not applied to documents; null when everything was applied.</param>
public sealed record PaymentResult(Transaction? Transaction, Lot? PrePaymentLot)
{
    /// <summary>Number of lot-balancing steps left undone because they would have rewritten a read-only
    /// transaction (locked period or read-only reason) and <see cref="PaymentRequest.OverrideReadOnly"/> was not set.</summary>
    public int SkippedReadOnlySteps { get; init; }
}

/// <summary>An open document or pre-payment offered for payment.</summary>
/// <param name="Lot">The lot.</param>
/// <param name="Invoice">The document; null for a pre-payment.</param>
/// <param name="Date">Posting date of the document, or latest split date of a pre-payment.</param>
/// <param name="DueDate">Due date of the document.</param>
/// <param name="Number">Document number ("" for a pre-payment).</param>
/// <param name="Type">"Invoice", "Bill", "Expense", "Credit Note" or "Pre-Payment".</param>
/// <param name="Balance">Raw lot balance in the posting account (positive = debit).</param>
public sealed record OpenDocument(Lot Lot, Invoice? Invoice, DateOnly Date, DateOnly? DueDate, string Number, string Type, Rational Balance);

public sealed partial class BusinessService
{
    // ------------------------------------------------------------------ lots

    /// <summary>True when the lot is managed by this module (document lot or payment lot).</summary>
    public bool IsBusinessLot(Lot lot) => lot.OwnerKind is BusinessModule.InvoiceLotKind or BusinessModule.PaymentLotKind;

    /// <summary>The customer, vendor or employee a business lot belongs to; null when unknown.</summary>
    public OwnerRef? GetLotOwner(Lot lot)
    {
        if (FindInvoiceForLot(lot) is { Owner: { } o }) return EndOwnerOf(o);
        return IsBusinessLot(lot) ? lot.Slots.Get<OwnerRef>(BusinessModule.LotOwnerSlot) : null;
    }

    private DateOnly LotSortDate(Lot lot)
    {
        if (FindInvoiceForLot(lot) is { } inv && GetDueDate(inv) is { } due) return due;
        var splits = lot.GetSplits(Book);
        return splits.Count > 0 ? splits.Min(s => s.Transaction.PostedDate) : DateOnly.MaxValue;
    }

    /// <summary>
    /// The owner's open lots (non-zero balance) in a receivable / payable account: unpaid documents and unapplied
    /// pre-payments, ordered by due date (documents) or first split date (pre-payments).
    /// </summary>
    public IReadOnlyList<Lot> GetOpenLots(OwnerRef owner, Account postAccount)
    {
        ArgumentNullException.ThrowIfNull(owner); ArgumentNullException.ThrowIfNull(postAccount);
        var end = EndOwnerOf(owner);
        return postAccount.LotIds()
            .Select(id => Book.Lots.Find(id)).OfType<Lot>()
            .Where(l => IsBusinessLot(l) && GetLotOwner(l) == end && !l.GetBalance(Book).IsZero)
            .OrderBy(LotSortDate).ThenBy(l => l.Title, StringComparer.Ordinal).ThenBy(l => l.Id)
            .ToList();
    }

    /// <summary>The candidate list of the payment dialog: the owner's open documents and pre-payments in an account.</summary>
    public IReadOnlyList<OpenDocument> GetOpenDocuments(OwnerRef owner, Account postAccount) =>
        GetOpenLots(owner, postAccount).Select(l =>
        {
            var inv = FindInvoiceForLot(l);
            var splits = l.GetSplits(Book);
            var date = inv?.DatePosted ?? (splits.Count > 0 ? splits.Max(s => s.Transaction.PostedDate) : Book.Clock.Today());
            return new OpenDocument(l, inv, date, inv is null ? null : GetDueDate(inv), inv?.Number ?? "", inv is null ? "Pre-Payment" : TypeString(inv), l.GetBalance(Book));
        }).ToList();

    private void DestroyLot(Lot lot)
    {
        if (Book.Lots.Contains(lot.Id) && lot.GetSplits(Book).Count == 0 && FindInvoiceForLot(lot) is null) Book.Lots.Remove(lot);
    }

    /// <summary>
    /// Balances lots against each other in list order. For every open lot and every later open lot of the same
    /// account with a balance of opposite sign: two documents are offset by a lot-link transaction; a payment and a
    /// document by moving payment splits (dividing the last one when needed) into the document's lot until one of
    /// the two is settled; two payment lots by moving splits from the larger into the smaller. Emptied payment lots
    /// are removed.
    /// </summary>
    /// <param name="lots">The lots, in the order they are to be settled.</param>
    /// <param name="overrideReadOnly">
    /// Allow rewriting read-only transactions (journaled as overrides). Without it nothing in a locked period is
    /// rewritten: a step that would have to divide a split of a read-only payment transaction is skipped, a
    /// read-only lot-link transaction is not extended, and a new lot link is dated no earlier than the first day
    /// that is still open. Moving a whole split between lots is a metadata edit and is always allowed.
    /// </param>
    /// <returns>Number of steps skipped because of read-only transactions.</returns>
    public int BalanceLots(IReadOnlyList<Lot> lots, bool overrideReadOnly = false)
    {
        ArgumentNullException.ThrowIfNull(lots);
        var list = lots.Where(IsBusinessLot).Distinct().ToList();
        int skipped = 0;
        Internally(() =>
        {
            bool Usable(Lot l) => Book.Lots.Contains(l.Id) && l.GetSplits(Book).Count > 0 && !l.GetBalance(Book).IsZero;
            for (int i = 0; i < list.Count; i++)
            {
                var left = list[i];
                if (!Usable(left)) continue;
                bool leftDoc = FindInvoiceForLot(left) is not null;
                for (int j = i + 1; j < list.Count; j++)
                {
                    var right = list[j];
                    if (!Usable(left)) break;
                    if (!Usable(right) || right.AccountId != left.AccountId) continue;
                    bool rightDoc = FindInvoiceForLot(right) is not null;
                    // a payment lot can hold several splits: keep going until one side is settled or nothing moves
                    for (int guard = 0; guard < 10_000 && Usable(left) && Usable(right); guard++)
                    {
                        var leftBalance = left.GetBalance(Book);
                        var rightBalance = right.GetBalance(Book);
                        if (leftBalance.IsPositive == rightBalance.IsPositive) break;
                        OffsetOutcome outcome;
                        if (leftDoc && rightDoc) { CreateLotLink(left, right, overrideReadOnly); break; }
                        else if (!leftDoc && !rightDoc)
                            outcome = leftBalance.Abs() >= rightBalance.Abs() ? OffsetLots(left, right, overrideReadOnly) : OffsetLots(right, left, overrideReadOnly);
                        else if (leftDoc) outcome = OffsetLots(right, left, overrideReadOnly);
                        else outcome = OffsetLots(left, right, overrideReadOnly);
                        if (outcome == OffsetOutcome.Skipped) skipped++;
                        if (outcome != OffsetOutcome.Moved) break;
                    }
                }
            }
            foreach (var l in list) DestroyLot(l);
        });
        return skipped;
    }

    private enum OffsetOutcome { Nothing, Moved, Skipped }

    private Split? FindOffsettingSplit(Lot lot, Rational target)
    {
        Split? best = null;
        int bestFlags = 0;
        var bestAmount = Rational.Zero;
        foreach (var split in lot.GetSplits(Book))
        {
            var amount = split.Amount;
            if (amount.IsZero || amount.IsPositive == target.IsPositive) continue;
            int cmp = amount.Abs().CompareTo(target.Abs());
            int flags = cmp == 0 ? 8 : cmp > 0 ? 4 : 2;
            if (GetTransactionType(split.Transaction) != BusinessTransactionType.Link) flags += 1;
            if (flags >= bestFlags && amount.Abs() > bestAmount.Abs()) { best = split; bestFlags = flags; bestAmount = amount; }
        }
        return best;
    }

    /// <summary>Moves a split of <paramref name="from"/> (never a document lot) into <paramref name="to"/>, splitting it when it is larger than needed.</summary>
    private OffsetOutcome OffsetLots(Lot from, Lot to, bool overrideReadOnly)
    {
        if (FindInvoiceForLot(from) is not null) return OffsetOutcome.Nothing;
        var target = to.GetBalance(Book);
        if (target.IsZero) return OffsetOutcome.Nothing;
        var split = FindOffsettingSplit(from, target);
        if (split is null) return OffsetOutcome.Nothing;
        if (split.Amount.Abs() > target.Abs())
        {
            // dividing the split is an ordinary edit: never done silently on a read-only transaction
            if (split.Transaction.IsReadOnly && !overrideReadOnly) return OffsetOutcome.Skipped;
            DivideSplit(split, target.Negate(), overrideReadOnly);
        }
        split.SetLot(to.Id);
        return OffsetOutcome.Moved;
    }

    /// <summary>Reduces a split to <paramref name="targetAmount"/>; the remainder goes to a new sibling split in the
    /// same lot, which is returned (null when nothing had to be divided).</summary>
    private Split? DivideSplit(Split split, Rational targetAmount, bool overrideReadOnly)
    {
        var amount = split.Amount;
        var value = split.Value;
        if (amount.IsZero || amount.IsPositive != targetAmount.IsPositive || amount == targetAmount) return null;
        var txn = split.Transaction;
        var targetValue = (targetAmount * value / amount).ConvertTo(txn.Currency.Fraction);
        var lotId = split.LotId;
        Split? rest = null;
        txn.Edit(t =>
        {
            split.Amount = targetAmount;
            split.Value = targetValue;
            rest = t.AddSplit(split.Account, amount - targetAmount, value - targetValue, split.Memo, split.Action);
            rest.LotId = lotId;
            if (split.ReconcileState != ReconcileState.NotReconciled) rest.SetReconcileState(split.ReconcileState, split.ReconciledDate);
        }, overrideReadOnly: overrideReadOnly && txn.IsReadOnly);
        return rest;
    }

    private string LinkMemo(Transaction link)
    {
        var titles = link.Splits.Select(s => s.LotId is { } id ? Book.Lots.Find(id)?.Title : null)
            .Where(x => !string.IsNullOrEmpty(x)).Distinct().OrderBy(x => x, StringComparer.Ordinal);
        return "Offset between business items: " + string.Join(" - ", titles);
    }

    /// <summary>Offsets two document lots of opposite sign with a lot-link transaction (re-using an existing one of either lot).</summary>
    private void CreateLotLink(Lot from, Lot to, bool overrideReadOnly)
    {
        if (FindInvoiceForLot(from) is not { } fromInvoice || FindInvoiceForLot(to) is null) return;
        var account = Book.FindAccount(from.AccountId);
        if (account is null) return;
        var fromBalance = from.GetBalance(Book);
        var toBalance = to.GetBalance(Book);
        if (fromBalance.IsZero || toBalance.IsZero) return;
        if (fromBalance.Abs() > toBalance.Abs()) fromBalance = toBalance.Negate(); else toBalance = fromBalance.Negate();
        var date = from.GetSplits(Book).Concat(to.GetSplits(Book)).Max(s => s.Transaction.PostedDate);
        // without an override the link must not land in the locked period: the offset then happens on the first open day
        if (!overrideReadOnly && Book.AutoReadOnlyThreshold() is { } threshold && date < threshold) date = threshold;

        // an existing link is re-used, unless that would mean rewriting a read-only transaction without permission
        Transaction? Existing(Lot l) => l.GetSplits(Book).Select(s => s.Transaction)
            .FirstOrDefault(t => GetTransactionType(t) == BusinessTransactionType.Link && (overrideReadOnly || !t.IsReadOnly));
        var link = Existing(from) ?? Existing(to);

        void Build(Transaction t)
        {
            if (date > t.PostedDate) t.PostedDate = date;
            t.AddSplit(account, fromBalance.Negate(), fromBalance.Negate(), "", BusinessModule.LotLinkAction).LotId = from.Id;
            t.AddSplit(account, toBalance.Negate(), toBalance.Negate(), "", BusinessModule.LotLinkAction).LotId = to.Id;
            // merge splits of this transaction that sit in the same lot
            foreach (var group in t.Splits.Where(s => s.LotId is not null).GroupBy(s => s.LotId).Where(g => g.Count() > 1).ToList())
            {
                var keep = group.First();
                foreach (var extra in group.Skip(1).ToList())
                {
                    keep.Amount = keep.Amount + extra.Amount;
                    keep.Value = keep.Value + extra.Value;
                    t.RemoveSplit(extra);
                }
            }
            string memo = LinkMemo(t);
            foreach (var s in t.Splits) s.Memo = memo;
        }

        if (link is null)
        {
            var end = EndOwnerOf(fromInvoice.Owner!);
            string name = NameOf(end);
            link = Book.NewTransaction(account.Commodity, date, name.Length > 0 ? name : "(Unknown)", overrideReadOnly);
            try
            {
                link.Slots.Set(WellKnownSlots.BusinessTransactionType, BusinessModule.TxnTypeLink);
                link.Slots.Set(WellKnownSlots.BusinessOwnerId, end.Id);
                Build(link);
                link.Commit();
            }
            catch { if (link.IsEditing) link.Rollback(); throw; }
        }
        else link.Edit(Build, overrideReadOnly: overrideReadOnly && link.IsReadOnly);
    }

    // ------------------------------------------------------------------ payments

    /// <summary>
    /// Records a payment, refund or write-off for an owner and applies it. Creates the payment transaction
    /// (description = owner name, action "Payment") with the transfer split and the receivable / payable split in a
    /// new payment lot, then balances that lot against the selected lots, or - when none are selected and auto-pay is
    /// on - against all open lots of the owner. Whatever is not applied remains as a pre-payment that later documents
    /// can use. With amount zero only the selected lots are balanced against each other.
    /// </summary>
    /// <exception cref="AccountingException">
    /// <see cref="ErrorCode.IncompatibleAccountType"/> for a wrong posting or transfer account;
    /// <see cref="ErrorCode.InvalidArgument"/> for a missing transfer account, a non-positive exchange rate or lots that
    /// are not the owner's; <see cref="ErrorCode.InvalidState"/> when <see cref="PaymentRequest.ExistingTransaction"/>
    /// already is a business transaction (posting, payment or lot link), has splits in lots, is voided or is being edited.
    /// </exception>
    public PaymentResult ApplyPayment(PaymentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var end = EndOwnerOf(request.Owner);
        var owner = GetOwner(end);
        var post = request.PostAccount ?? throw Error(ErrorCode.InvalidArgument, "A posting account is required.");
        CheckPostAccount(post, end);
        var selected = (request.Lots ?? Array.Empty<Lot>()).Distinct().ToList();
        foreach (var l in selected)
            if (!Book.Lots.Contains(l.Id) || l.AccountId != post.Id || GetLotOwner(l) != end)
                throw Error(ErrorCode.InvalidArgument, "The selected documents must belong to the owner and the posting account.");
        var amount = request.Amount.ConvertTo(post.Scu);
        if (!amount.IsZero && request.ExistingTransaction is { } candidate)
        {
            // only a plain ledger transaction may be taken over: everything but its transfer split is replaced
            if (candidate.IsDeleted || candidate.IsNew || candidate.IsEditing)
                throw Error(ErrorCode.InvalidState, "The existing transaction must be committed and not being edited.");
            if (candidate.IsVoided) throw Error(ErrorCode.InvalidState, "A voided transaction cannot become a payment.");
            if (GetTransactionType(candidate) != BusinessTransactionType.None || FindInvoiceForTransaction(candidate) is not null)
                throw Error(ErrorCode.InvalidState, "The existing transaction already is a business document posting, payment or lot link.");
            if (candidate.Splits.Any(x => x.LotId is not null))
                throw Error(ErrorCode.InvalidState, "The existing transaction has splits that belong to lots.");
        }

        Transaction? txn = null;
        Lot? paymentLot = null;
        if (!amount.IsZero)
        {
            var transfer = request.TransferAccount ?? throw Error(ErrorCode.InvalidArgument, "A transfer account is required.");
            if (transfer.Type is AccountType.Receivable or AccountType.Payable)
                throw Error(ErrorCode.IncompatibleAccountType, "The transfer account must not be a receivable or payable account.");
            var postCurrency = post.Commodity!;
            var transferCurrency = transfer.Commodity ?? throw Error(ErrorCode.InvalidArgument, "The transfer account has no commodity.");
            bool sameCurrency = transferCurrency.Equiv(postCurrency);
            if (!sameCurrency && !request.ExchangeRate.IsPositive) throw Error(ErrorCode.InvalidArgument, "A positive exchange rate is required.");
            var transferAmount = sameCurrency ? amount : (amount * request.ExchangeRate).ConvertTo(transfer.Scu);

            paymentLot = Book.CreateLot(post, "", BusinessModule.PaymentLotKind, end.Id);
            paymentLot.Slots.Set(BusinessModule.LotOwnerSlot, end);
            paymentLot.Slots.Set(WellKnownSlots.BusinessOwnerId, end.Id);
            var lotId = paymentLot.Id;

            void Build(Transaction t, Split? keep)
            {
                bool inTransferCurrency = t.Currency.Equiv(transferCurrency);
                var value = inTransferCurrency ? transferAmount : amount;
                t.Description = owner.Name;
                if (request.Num.Length > 0 || keep is null) t.Num = request.Num;
                if (keep is null) t.AddSplit(transfer, transferAmount, value, request.Memo, BusinessModule.PaymentAction);
                else if (keep.Amount != transferAmount || keep.Value != value)
                {
                    keep.Amount = transferAmount;
                    keep.Value = value;
                    keep.SetReconcileState(ReconcileState.NotReconciled);
                }
                t.AddSplit(post, amount.Negate(), value.Negate(), request.Memo, BusinessModule.PaymentAction).LotId = lotId;
            }

            try
            {
                if (request.ExistingTransaction is { } existing)
                {
                    txn = existing;
                    Internally(() => existing.Edit(t =>
                    {
                        var keep = t.Splits.FirstOrDefault(s => ReferenceEquals(s.Account, transfer));
                        foreach (var s in t.Splits.Where(s => !ReferenceEquals(s, keep)).ToList()) t.RemoveSplit(s);
                        if (!t.Currency.Equiv(transferCurrency) && !t.Currency.Equiv(postCurrency))
                            throw Error(ErrorCode.InvalidArgument, "The existing transaction is in neither the transfer nor the posting currency.");
                        t.PostedDate = request.Date;
                        Build(t, keep);
                    }, request.OverrideReadOnly));
                }
                else
                {
                    var currency = transferCurrency.IsCurrency ? transferCurrency : postCurrency;
                    txn = Book.NewTransaction(currency, request.Date, owner.Name, request.OverrideReadOnly);
                    try { Build(txn, null); txn.Commit(); }
                    catch { if (txn.IsEditing) txn.Rollback(); throw; }
                }
                txn.Slots.Set(WellKnownSlots.BusinessTransactionType, BusinessModule.TxnTypePayment);
                txn.Slots.Set(WellKnownSlots.BusinessOwnerId, end.Id);
            }
            catch
            {
                if (Book.Lots.Contains(lotId) && paymentLot.GetSplits(Book).Count == 0) Book.Lots.Remove(paymentLot);
                throw;
            }
            Book.Journal.RecordEvent("business.payment", $"Payment {amount} for {owner.Name}", txn.Id);
        }

        var lots = selected;
        bool autoPay = request.AutoPay ?? (end.Type == OwnerType.Customer ? Options.AutoPayInvoices : Options.AutoPayBills);
        if (lots.Count == 0 && autoPay) lots = GetOpenLots(end, post).ToList();
        if (paymentLot is not null) { lots.Remove(paymentLot); lots.Insert(0, paymentLot); }
        int skipped = 0;
        if (lots.Count > 1 || (lots.Count == 1 && paymentLot is null)) skipped = BalanceLots(lots, request.OverrideReadOnly);
        return new PaymentResult(txn, paymentLot is not null && Book.Lots.Contains(paymentLot.Id) ? paymentLot : null) { SkippedReadOnlySteps = skipped };
    }

    /// <summary>
    /// Pays (part of) one posted document. <paramref name="amount"/> is positive in the direction that reduces what
    /// is open on the document: money received for a customer invoice, money paid out for a bill or voucher, and
    /// the reverse for credit notes. An over-payment stays with the owner as a pre-payment.
    /// </summary>
    public PaymentResult PayInvoice(Invoice invoice, Account transferAccount, Rational amount, DateOnly date, string memo = "", string num = "", Rational? exchangeRate = null, bool overrideReadOnly = false)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        if (GetPostedLot(invoice) is not { } lot || Book.FindAccount(lot.AccountId) is not { } account) throw Error(ErrorCode.InvalidState, "The document is not posted.");
        return ApplyPayment(new PaymentRequest
        {
            Owner = invoice.Owner!, PostAccount = account, TransferAccount = transferAccount,
            Amount = IsAmountPositive(invoice) ? amount : amount.Negate(), ExchangeRate = exchangeRate ?? Rational.One,
            Date = date, Memo = memo, Num = num, Lots = new[] { lot }, AutoPay = false, OverrideReadOnly = overrideReadOnly,
        });
    }

    /// <summary>
    /// Writes off what is still open on a posted document against an expense (bad debt) or income account: a
    /// payment for the remaining amount whose transfer account is <paramref name="writeOffAccount"/>.
    /// </summary>
    /// <returns>The write-off transaction; null when nothing was open.</returns>
    public Transaction? WriteOff(Invoice invoice, Account writeOffAccount, DateOnly date, string memo = "Write-off")
    {
        var due = GetAmountDue(invoice);
        return due.IsZero ? null : PayInvoice(invoice, writeOffAccount, due, date, memo).Transaction;
    }

    /// <summary>
    /// What the owner owes (customers) or is owed (vendors, employees): the balances of the owner's open document
    /// lots in all receivable / payable accounts in the owner's currency. Unapplied pre-payments are not deducted
    /// unless <paramref name="includePrePayments"/> is set.
    /// </summary>
    /// <param name="owner">Customer, vendor, employee or job (a job reports its owner's balance).</param>
    /// <param name="reportCurrency">Convert at the latest price; zero when there is no price.</param>
    /// <param name="includePrePayments">Also count pre-payment lots.</param>
    public Rational GetOwnerBalance(OwnerRef owner, Commodity? reportCurrency = null, bool includePrePayments = false)
    {
        var end = EndOwnerOf(owner);
        var currency = CurrencyOf(end);
        var type = PostAccountTypeFor(end);
        var balance = new Rational(0, currency.Fraction);
        foreach (var account in Book.Accounts.Where(a => a.Type == type && a.Commodity is { } c && c.Equiv(currency)))
            foreach (var lot in GetOpenLots(end, account))
                if (includePrePayments || FindInvoiceForLot(lot) is not null) balance += lot.GetBalance(Book);
        if (end.Type != OwnerType.Customer) balance = balance.Negate();
        balance = balance.ConvertTo(currency.Fraction);
        return reportCurrency is null || reportCurrency.Equiv(currency) ? balance : Book.Prices.Convert(balance, currency, reportCurrency);
    }

    // ------------------------------------------------------------------ check and repair

    private OwnerRef? FindEndOwnerById(Guid id) =>
        Customers.Contains(id) ? new OwnerRef(OwnerType.Customer, id)
        : Vendors.Contains(id) ? new OwnerRef(OwnerType.Vendor, id)
        : Employees.Contains(id) ? new OwnerRef(OwnerType.Employee, id)
        : null;

    private Lot NewPaymentLot(Account account, OwnerRef end)
    {
        var lot = Book.CreateLot(account, "", BusinessModule.PaymentLotKind, end.Id);
        lot.Slots.Set(BusinessModule.LotOwnerSlot, end);
        lot.Slots.Set(WellKnownSlots.BusinessOwnerId, end.Id);
        return lot;
    }

    /// <summary>
    /// Check and repair of business lots (the business part of check &amp; repair). Repairs, in this order:
    /// <list type="number">
    /// <item>zero-amount splits are taken out of business lots;</item>
    /// <item>document lots whose document is gone become payment lots of their owner;</item>
    /// <item>receivable / payable splits of payment transactions that lost their lot (for example after the split
    /// was moved to another account and back) are put into a new payment lot of the transaction's owner;</item>
    /// <item>an over-applied document lot (its balance has the opposite sign of its posting, e.g. after a payment
    /// was edited upward) gives the excess back: payment splits are moved, the last one divided, into a new payment
    /// lot of the owner, so the document is exactly paid and the rest is an ordinary pre-payment;</item>
    /// <item>empty payment lots are removed;</item>
    /// <item>the memos of lot-link transactions are rewritten.</item>
    /// </list>
    /// An open document next to an open pre-payment is a valid state (the user chose not to apply it) and is left alone.
    /// </summary>
    /// <param name="overrideReadOnly">Allow repairs that rewrite read-only transactions (dividing a split, link
    /// memos); without it those repairs are skipped and not counted.</param>
    /// <returns>Number of repairs made.</returns>
    public int ScrubLots(bool overrideReadOnly = false)
    {
        int repairs = 0;
        Internally(() =>
        {
            // 1. zero-amount splits carry nothing and only keep lots alive
            foreach (var lot in Book.Lots.Where(IsBusinessLot).ToList())
                foreach (var split in lot.GetSplits(Book).Where(x => x.Amount.IsZero).ToList())
                {
                    split.SetLot(null);
                    repairs++;
                }

            // 2. orphaned document lots
            foreach (var lot in Book.Lots.Where(IsBusinessLot).ToList())
                if (lot.OwnerKind == BusinessModule.InvoiceLotKind && FindInvoiceForLot(lot) is null)
                {
                    lot.OwnerKind = BusinessModule.PaymentLotKind;
                    lot.OwnerId = lot.Slots.Get<OwnerRef>(BusinessModule.LotOwnerSlot)?.Id;
                    lot.Title = "";
                    Book.Lots.Update(lot);
                    repairs++;
                }

            // 3. payment splits without a lot
            foreach (var txn in Book.Transactions.Where(t => GetTransactionType(t) == BusinessTransactionType.Payment && !t.IsEditing).ToList())
            {
                if (txn.Slots.Get<Guid?>(WellKnownSlots.BusinessOwnerId) is not { } ownerId || FindEndOwnerById(ownerId) is not { } end) continue;
                var type = PostAccountTypeFor(end);
                var stray = txn.Splits.Where(x => x.Account is { } a && a.Type == type && !x.Amount.IsZero
                    && (x.LotId is not { } id || Book.Lots.Find(id) is null)).GroupBy(x => x.Account!).ToList();
                foreach (var group in stray)
                {
                    var lot = NewPaymentLot(group.Key, end);
                    foreach (var split in group) split.SetLot(lot.Id);
                    repairs++;
                }
            }

            // 4. over-applied document lots
            foreach (var lot in Book.Lots.Where(l => l.OwnerKind == BusinessModule.InvoiceLotKind).ToList())
            {
                if (FindInvoiceForLot(lot) is not { } inv || Book.FindAccount(lot.AccountId) is not { } account || GetLotOwner(lot) is not { } end) continue;
                var posting = lot.GetSplits(Book).Where(x => x.Transaction.Id == inv.PostedTransactionId).Aggregate(Rational.Zero, (sum, x) => sum + x.Amount);
                if (posting.IsZero) continue;
                Lot? target = null;
                bool repaired = false;
                for (int guard = 0; guard < 10_000; guard++)
                {
                    var balance = lot.GetBalance(Book);
                    if (balance.IsZero || balance.IsPositive == posting.IsPositive) break;
                    // the excess sits in the splits that are not the posting; prefer payments over lot links
                    var split = lot.GetSplits(Book)
                        .Where(x => x.Transaction.Id != inv.PostedTransactionId && !x.Amount.IsZero && x.Amount.IsPositive == balance.IsPositive
                            && GetTransactionType(x.Transaction) != BusinessTransactionType.Link)
                        .OrderByDescending(x => x.Transaction.PostedDate).ThenByDescending(x => x.Amount.Abs()).FirstOrDefault();
                    if (split is null) break;
                    Split moved = split;
                    if (split.Amount.Abs() > balance.Abs())
                    {
                        if (split.Transaction.IsReadOnly && !overrideReadOnly) break;
                        if (DivideSplit(split, split.Amount - balance, overrideReadOnly) is not { } rest) break;
                        moved = rest;
                    }
                    target ??= NewPaymentLot(account, end);
                    moved.SetLot(target.Id);
                    repaired = true;
                }
                if (repaired) repairs++;
            }

            // 5. empty payment lots
            foreach (var lot in Book.Lots.Where(l => l.OwnerKind == BusinessModule.PaymentLotKind).ToList())
                if (lot.GetSplits(Book).Count == 0) { Book.Lots.Remove(lot); repairs++; }

            // 6. link memos
            foreach (var link in Book.Transactions.Where(t => GetTransactionType(t) == BusinessTransactionType.Link && !t.IsEditing).ToList())
            {
                string memo = LinkMemo(link);
                if (link.Splits.All(s => s.Memo == memo)) continue;
                if (link.IsReadOnly && !overrideReadOnly) continue;
                link.Edit(t => { foreach (var s in t.Splits) s.Memo = memo; }, overrideReadOnly: link.IsReadOnly);
                repairs++;
            }
        });
        return repairs;
    }
}
