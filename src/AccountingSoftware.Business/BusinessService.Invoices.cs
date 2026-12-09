using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using AccountingSoftware.Core;

namespace AccountingSoftware.Business;

/// <summary>Parameters of <see cref="BusinessService.Post"/>. Everything is optional; omitted values use the documented defaults.</summary>
public sealed class PostRequest
{
    /// <summary>The receivable (customers) or payable (vendors, employees) account, in the owner's currency.
    /// Default: the account the owner's previous document was posted to.</summary>
    public Account? PostAccount { get; init; }
    /// <summary>Posting date. Default: today for customer documents, the latest line date for vendor and employee documents.</summary>
    public DateOnly? PostDate { get; init; }
    /// <summary>Due date. Default: computed from the billing terms, else the posting date.</summary>
    public DateOnly? DueDate { get; init; }
    /// <summary>Memo of the receivable / payable split and of accumulated splits.</summary>
    public string Memo { get; init; } = "";
    /// <summary>One split per income / expense account instead of one per line. Default: <see cref="BusinessOptions.AccumulateSplits"/>.</summary>
    public bool? AccumulateSplits { get; init; }
    /// <summary>Apply the owner's open pre-payments and opposite documents right after posting.
    /// Default: <see cref="BusinessOptions.AutoPayInvoices"/> / <see cref="BusinessOptions.AutoPayBills"/>.</summary>
    public bool? AutoPay { get; init; }
    /// <summary>For line, tax or card accounts in another currency: the price of one unit of that currency in the
    /// document currency. Missing rates are taken from the price database (latest); posting fails with
    /// <see cref="ErrorCode.NoPrice"/> when there is none.</summary>
    public IReadOnlyDictionary<Commodity, Rational>? ExchangeRates { get; init; }
    /// <summary>Allow a posting date inside the book's read-only period, and let auto-pay divide read-only payment
    /// transactions (journaled as overrides). Without it auto-pay never rewrites a read-only transaction.</summary>
    public bool OverrideReadOnly { get; init; }
}

/// <summary>A billable line of a posted bill or voucher that has not been charged on yet.</summary>
/// <param name="Source">The bill or voucher.</param>
/// <param name="Entry">The line.</param>
public sealed record BillableEntry(Invoice Source, InvoiceEntry Entry);

public sealed partial class BusinessService
{
    // ------------------------------------------------------------------ classification

    /// <summary>The document type, derived from the end owner and the credit-note flag.</summary>
    public InvoiceType GetInvoiceType(Invoice invoice)
    {
        if (invoice.Owner is null) return InvoiceType.Undefined;
        return (EndOwnerOf(invoice.Owner).Type, invoice.IsCreditNote) switch
        {
            (OwnerType.Customer, false) => InvoiceType.CustomerInvoice,
            (OwnerType.Customer, true) => InvoiceType.CustomerCreditNote,
            (OwnerType.Vendor, false) => InvoiceType.VendorBill,
            (OwnerType.Vendor, true) => InvoiceType.VendorCreditNote,
            (OwnerType.Employee, false) => InvoiceType.EmployeeVoucher,
            (OwnerType.Employee, true) => InvoiceType.EmployeeCreditNote,
            _ => InvoiceType.Undefined,
        };
    }

    /// <summary>User-visible type name: "Invoice", "Bill", "Expense" or "Credit Note".</summary>
    public string TypeString(Invoice invoice) => GetInvoiceType(invoice) switch
    {
        InvoiceType.CustomerInvoice => "Invoice",
        InvoiceType.VendorBill => "Bill",
        InvoiceType.EmployeeVoucher => "Expense",
        InvoiceType.CustomerCreditNote or InvoiceType.VendorCreditNote or InvoiceType.EmployeeCreditNote => "Credit Note",
        _ => "Document",
    };

    /// <summary>True when the document increases the debit balance of its receivable / payable account
    /// (customer invoice, vendor or employee credit note).</summary>
    public bool IsAmountPositive(Invoice invoice) =>
        GetInvoiceType(invoice) is InvoiceType.CustomerInvoice or InvoiceType.VendorCreditNote or InvoiceType.EmployeeCreditNote;

    private bool IsCustomerDocument(Invoice invoice) => invoice.Owner is { } o && EndOwnerOf(o).Type == OwnerType.Customer;

    /// <summary>The document currency: the currency it was posted in, or the end owner's currency while unposted.</summary>
    public Commodity CurrencyOf(Invoice invoice)
    {
        var stored = invoice.Currency.Length > 0 ? Book.Commodities.LookupUnique(invoice.Currency) : null;
        if (invoice.IsPosted && stored is not null) return stored;
        return invoice.Owner is { } o && FindOwner(o) is not null ? CurrencyOf(o) : stored ?? Book.DefaultCurrency;
    }

    // ------------------------------------------------------------------ create / edit / save

    /// <summary>Creates a new, unsaved document for an owner with the owner's terms and currency and today's date.</summary>
    /// <param name="owner">Customer, vendor, employee or job.</param>
    /// <param name="creditNote">Create a credit note.</param>
    /// <param name="dateOpened">Document date; default today.</param>
    public Invoice NewInvoice(OwnerRef owner, bool creditNote = false, DateOnly? dateOpened = null)
    {
        GetOwner(owner);
        var end = EndOwnerOf(owner);
        return new Invoice
        {
            Owner = owner, IsCreditNote = creditNote, DateOpened = dateOpened ?? Book.Clock.Today(),
            Currency = CurrencyOf(owner).UniqueName,
            TermsId = FindOwner(end) switch { Customer c => c.TermsId, Vendor v => v.TermsId, _ => null },
        };
    }

    /// <summary>
    /// Adds a new line with the defaults for the document's owner: price = job rate, tax-included and tax table
    /// from the owner / book options, taxable when a tax table applies, the customer's discount. Expense vouchers get
    /// no tax or discount defaults.
    /// </summary>
    public InvoiceEntry NewEntry(Invoice invoice)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        var entry = new InvoiceEntry
        {
            Date = invoice.Entries.Count > 0 ? invoice.Entries.Max(e => e.Date) : invoice.DateOpened ?? Book.Clock.Today(),
            DateEntered = Book.Clock.Now,
            Taxable = false,
            BillTo = invoice.BillTo,
        };
        if (invoice.Owner is { } owner)
        {
            if (owner.Type == OwnerType.Job && Jobs.Find(owner.Id)?.Rate is { } rate) entry.Price = rate;
            var end = FindOwner(EndOwnerOf(owner));
            Guid? table = null;
            switch (end)
            {
                case Customer c:
                    entry.TaxIncluded = c.TaxIncluded == TaxIncluded.Yes || (c.TaxIncluded == TaxIncluded.UseGlobal && Options.InvoiceTaxIncluded);
                    table = c.TaxTableOverride ? c.TaxTableId : Options.DefaultCustomerTaxTableId;
                    entry.Discount = c.Discount;
                    break;
                case Vendor v:
                    entry.TaxIncluded = v.TaxIncluded == TaxIncluded.Yes || (v.TaxIncluded == TaxIncluded.UseGlobal && Options.BillTaxIncluded);
                    table = v.TaxTableOverride ? v.TaxTableId : Options.DefaultVendorTaxTableId;
                    break;
            }
            if (table is { } t && TaxTables.Contains(t)) { entry.TaxTableId = t; entry.Taxable = true; }
        }
        invoice.Entries.Add(entry);
        return entry;
    }

    /// <summary>Shortcut: <see cref="NewEntry"/> plus the usual fields.</summary>
    public InvoiceEntry AddEntry(Invoice invoice, string description, Rational quantity, Rational price, Account account, DateOnly? date = null)
    {
        ArgumentNullException.ThrowIfNull(account);
        var e = NewEntry(invoice);
        e.Description = description; e.Quantity = quantity; e.Price = price; e.AccountId = account.Id;
        if (date is { } d) e.Date = d;
        return e;
    }

    /// <summary>The counter a document number comes from, chosen by end-owner type.</summary>
    public string CounterFor(OwnerRef owner) => EndOwnerOf(owner).Type switch
    {
        OwnerType.Customer => BusinessModule.InvoiceCounter,
        OwnerType.Vendor => BusinessModule.BillCounter,
        OwnerType.Employee => BusinessModule.VoucherCounter,
        _ => BusinessModule.InvoiceCounter,
    };

    /// <summary>Takes the next document number for an owner from its counter.</summary>
    public string NextInvoiceNumber(OwnerRef owner) => Book.NextCounter(CounterFor(owner));

    /// <summary>
    /// Validates and stores a document (adds it when new): the owner must exist, the currency is set to the owner's,
    /// a blank number is assigned from the counter, lines are sorted, and billable lines whose charge-back line was
    /// removed from this document become billable again. A posted document can only change
    /// <see cref="Invoice.Notes"/>, <see cref="Invoice.Active"/>, <see cref="Invoice.BillingId"/> and
    /// <see cref="Invoice.DocumentLink"/>.
    /// </summary>
    /// <exception cref="AccountingException"><see cref="ErrorCode.ReadOnly"/> when the financial content of a posted document changed;
    /// <see cref="ErrorCode.Duplicate"/> when an unposted document carries a number that another document of the same number sequence already has.</exception>
    public Invoice Save(Invoice invoice)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        if (invoice.Owner is null || FindOwner(invoice.Owner) is null) throw Error(ErrorCode.InvalidArgument, "The document needs an existing owner.");
        if (EndOwnerOf(invoice.Owner).Type == OwnerType.Job) throw Error(ErrorCode.InvalidArgument, "The job has no owner.");
        if (invoice.IsPosted)
        {
            if (invoice.PostedFingerprint != Fingerprint(invoice))
                throw Error(ErrorCode.ReadOnly, "The document is posted; unpost it before changing its content.");
            AddOrUpdate(Invoices, invoice);
            return invoice;
        }
        CheckTerms(invoice.TermsId);
        foreach (var e in invoice.Entries)
        {
            if (e.AccountId is { } a && Book.FindAccount(a) is null) throw Error(ErrorCode.NotFound, "A line refers to an account that does not exist.");
            if (e.TaxTableId is { } t && !TaxTables.Contains(t)) throw Error(ErrorCode.NotFound, "A line refers to a tax table that does not exist.");
        }
        invoice.Currency = CurrencyOf(invoice.Owner).UniqueName;
        invoice.DateOpened ??= Book.Clock.Today();
        if (string.IsNullOrWhiteSpace(invoice.Number)) invoice.Number = NextInvoiceNumber(invoice.Owner);
        else EnsureNumberIsFree(invoice);
        SortEntries(invoice);
        AddOrUpdate(Invoices, invoice);
        ReleaseChargeBackMarkers(invoice, removed: false);
        return invoice;
    }

    /// <summary>
    /// A document number given by the caller must not repeat a number of the same sequence (customer documents,
    /// vendor documents, expense vouchers): two documents with one number cannot be told apart on statements or in
    /// the payment list.
    /// </summary>
    private void EnsureNumberIsFree(Invoice invoice)
    {
        string counter = CounterFor(invoice.Owner);
        foreach (var other in Invoices)
        {
            if (other.Id == invoice.Id || other.Number != invoice.Number || other.Owner is null || FindOwner(other.Owner) is null) continue;
            if (CounterFor(other.Owner) == counter)
                throw Error(ErrorCode.Duplicate, $"Another document already has the number {invoice.Number}. Give it a different number, or leave the number blank to assign the next one.");
        }
    }

    /// <summary>
    /// Makes billable source lines available again when the line that charged them on is no longer on
    /// <paramref name="target"/> (or <paramref name="target"/> is being deleted).
    /// </summary>
    private void ReleaseChargeBackMarkers(Invoice target, bool removed)
    {
        foreach (var source in Invoices.Where(i => i.Id != target.Id && i.Entries.Any(e => e.ChargedToInvoiceId == target.Id)).ToList())
        {
            // lines charged before the source line was tracked keep every marker of their source document
            bool legacy = !removed && target.Entries.Any(l => l.ChargedFromInvoiceId == source.Id && l.ChargedFromEntryId is null);
            bool changed = false;
            foreach (var e in source.Entries.Where(e => e.ChargedToInvoiceId == target.Id))
            {
                if (!removed && (legacy || target.Entries.Any(l => l.ChargedFromEntryId == e.Id))) continue;
                e.ChargedToInvoiceId = null;
                changed = true;
            }
            if (!changed) continue;
            if (source.IsPosted) source.PostedFingerprint = Fingerprint(source);
            Invoices.Update(source);
        }
    }

    /// <summary>Sorts the lines by date, entry time, description, action and id.</summary>
    public static void SortEntries(Invoice invoice) =>
        invoice.Entries = invoice.Entries
            .OrderBy(e => e.Date).ThenBy(e => e.DateEntered)
            .ThenBy(e => e.Description, StringComparer.Ordinal).ThenBy(e => e.Action, StringComparer.Ordinal).ThenBy(e => e.Id).ToList();

    /// <summary>Document ordering: number, date opened, date posted, id.</summary>
    public static int CompareInvoices(Invoice a, Invoice b)
    {
        int c = string.CompareOrdinal(a.Number, b.Number);
        if (c == 0) c = Nullable.Compare(a.DateOpened, b.DateOpened);
        if (c == 0) c = Nullable.Compare(a.DatePosted, b.DatePosted);
        return c != 0 ? c : a.Id.CompareTo(b.Id);
    }

    /// <summary>Deletes an unposted document.</summary>
    /// <exception cref="AccountingException"><see cref="ErrorCode.InvalidState"/> when posted.</exception>
    public void Delete(Invoice invoice)
    {
        if (invoice.IsPosted) throw Error(ErrorCode.InvalidState, "A posted document cannot be deleted; unpost it first.");
        ReleaseChargeBackMarkers(invoice, removed: true);
        Invoices.Remove(invoice);
    }

    /// <summary>
    /// Returns an unsaved copy: header fields and lines are copied, the number is blank and nothing of the posted
    /// state is carried over. With <paramref name="date"/> the document and all line dates are set to it.
    /// </summary>
    /// <param name="invoice">The document to copy.</param>
    /// <param name="date">New document date; default: keep the dates.</param>
    /// <param name="flipCreditNote">Turn an invoice into a credit note or back (quantities stay as displayed).</param>
    public Invoice Copy(Invoice invoice, DateOnly? date = null, bool flipCreditNote = false)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        var copy = new Invoice
        {
            Notes = invoice.Notes, BillingId = invoice.BillingId, Active = invoice.Active, IsCreditNote = invoice.IsCreditNote != flipCreditNote,
            TermsId = UnfreezeTerms(invoice.TermsId), Owner = invoice.Owner, BillTo = invoice.BillTo, ToChargeAmount = invoice.ToChargeAmount,
            DateOpened = date ?? invoice.DateOpened, Currency = invoice.Currency, DocumentLink = invoice.DocumentLink,
        };
        foreach (var e in invoice.Entries)
        {
            var c = e.Clone();
            c.ChargedToInvoiceId = null; c.ChargedFromInvoiceId = null; c.ChargedFromEntryId = null;
            c.TaxTableId = UnfreezeTaxTable(e.TaxTableId);
            if (date is { } d) c.Date = d;
            copy.Entries.Add(c);
        }
        return copy;
    }

    private Guid? UnfreezeTerms(Guid? id) =>
        id is { } t && BillTerms.Find(t) is { Invisible: true, ParentId: { } p } && BillTerms.Contains(p) ? p : id;

    private Guid? UnfreezeTaxTable(Guid? id) =>
        id is { } t && TaxTables.Find(t) is { Invisible: true, ParentId: { } p } && TaxTables.Contains(p) ? p : id;

    private string Fingerprint(Invoice invoice)
    {
        var sb = new StringBuilder();
        sb.Append(invoice.Owner).Append('|').Append(invoice.Currency).Append('|').Append(invoice.IsCreditNote).Append('|')
          .Append(invoice.ToChargeAmount.Reduce()).Append('|').Append(invoice.Number).Append('|').Append(invoice.TermsId)
          .Append('|').Append(invoice.DatePosted?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        foreach (var e in invoice.Entries.OrderBy(e => e.Id))
            sb.Append('\n').Append(e.Id).Append('|').Append(e.Quantity.Reduce()).Append('|').Append(e.Price.Reduce()).Append('|').Append(e.AccountId)
              .Append('|').Append(e.Taxable).Append('|').Append(e.TaxIncluded).Append('|').Append(e.TaxTableId).Append('|').Append(e.Discount.Reduce())
              .Append('|').Append(e.DiscountType).Append('|').Append(e.DiscountHow).Append('|').Append(e.Payment).Append('|').Append(e.Description);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    // ------------------------------------------------------------------ values and totals

    /// <summary>Prices one line of a document exactly (document sign, unrounded). Bills and vouchers ignore the discount.</summary>
    public EntryValues ComputeEntry(Invoice invoice, InvoiceEntry entry)
    {
        bool customer = IsCustomerDocument(invoice);
        IReadOnlyList<TaxTableEntry>? rates = entry.Taxable && entry.TaxTableId is { } id && TaxTables.Find(id) is { } table ? table.Entries : null;
        return customer
            ? EntryCalculator.Compute(entry.Quantity, entry.Price, rates, entry.TaxIncluded, entry.Discount, entry.DiscountType, entry.DiscountHow)
            : EntryCalculator.Compute(entry.Quantity, entry.Price, rates, entry.TaxIncluded, Rational.Zero, AmountType.Value, DiscountHow.PreTax);
    }

    /// <summary>
    /// Totals in document sign. Line values are rounded per line (half-up to the currency fraction); taxes are summed
    /// unrounded per tax account over all lines and rounded once per account, so the posting always balances.
    /// </summary>
    /// <param name="invoice">The document.</param>
    /// <param name="only">Restrict to lines paid this way (cash / card split of expense vouchers).</param>
    public InvoiceTotals GetTotals(Invoice invoice, EntryPaymentType? only = null)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        int fraction = CurrencyOf(invoice).Fraction;
        var subtotal = new Rational(0, fraction);
        var taxes = new List<AccountAmount>();
        var lines = new List<EntryLineTotals>();
        foreach (var entry in invoice.Entries)
        {
            if (only is { } p && entry.Payment != p) continue;
            var v = ComputeEntry(invoice, entry);
            var rounded = v.Value.ConvertTo(fraction);
            subtotal += rounded;
            foreach (var t in v.Taxes)
            {
                int i = taxes.FindIndex(x => x.AccountId == t.AccountId);
                if (i >= 0) taxes[i] = new AccountAmount(t.AccountId, taxes[i].Amount + t.Amount);
                else taxes.Add(t);
            }
            var tax = v.TaxTotal;
            lines.Add(new EntryLineTotals(entry, v.Value, rounded, v.DiscountValue.ConvertTo(fraction), tax, tax.ConvertTo(fraction), v.NetPrice, v.Taxes));
        }
        var taxTotal = new Rational(0, fraction);
        for (int i = 0; i < taxes.Count; i++)
        {
            taxes[i] = new AccountAmount(taxes[i].AccountId, taxes[i].Amount.ConvertTo(fraction));
            taxTotal += taxes[i].Amount;
        }
        return new InvoiceTotals(subtotal, taxTotal, subtotal + taxTotal, taxes, lines);
    }

    // ------------------------------------------------------------------ posted state

    /// <summary>The posting transaction; null while not posted.</summary>
    public Transaction? GetPostedTransaction(Invoice invoice) => invoice.PostedTransactionId is { } id ? Book.FindTransaction(id) : null;

    /// <summary>The document's lot; null while not posted.</summary>
    public Lot? GetPostedLot(Invoice invoice) => invoice.PostedLotId is { } id ? Book.Lots.Find(id) : null;

    /// <summary>True when the document is posted and its lot balance is zero.</summary>
    public bool IsPaid(Invoice invoice) => GetPostedLot(invoice) is { } lot && lot.IsClosed(Book);

    /// <summary>Due date of a posted document; null while not posted.</summary>
    public DateOnly? GetDueDate(Invoice invoice) => GetPostedTransaction(invoice)?.DueDate;

    /// <summary>What is still open on a posted document, positive while something is owed (in either direction);
    /// zero when unposted or paid.</summary>
    public Rational GetAmountDue(Invoice invoice)
    {
        if (GetPostedLot(invoice) is not { } lot) return Rational.Zero;
        var balance = lot.GetBalance(Book);
        return IsAmountPositive(invoice) ? balance : balance.Negate();
    }

    /// <summary>The document posted by a transaction; null when the transaction is not a posting.</summary>
    public Invoice? FindInvoiceForTransaction(Transaction transaction) =>
        transaction.Slots.Get<Guid?>(WellKnownSlots.BusinessInvoiceId) is { } id ? Invoices.Find(id) : null;

    private Invoice? PostedInvoiceOf(Transaction transaction) =>
        FindInvoiceForTransaction(transaction) is { } inv && inv.PostedTransactionId == transaction.Id ? inv : null;

    /// <summary>The document a lot belongs to; null for payment lots.</summary>
    public Invoice? FindInvoiceForLot(Lot lot) =>
        lot.OwnerKind == BusinessModule.InvoiceLotKind && lot.OwnerId is { } id && Invoices.Find(id) is { } inv && inv.PostedLotId == lot.Id ? inv : null;

    /// <summary>Documents of an owner. For a customer, vendor or employee the documents of their jobs are included.</summary>
    public IReadOnlyList<Invoice> InvoicesOf(OwnerRef owner)
    {
        var list = Invoices.Where(i => i.Owner is { } o && (o == owner || (owner.Type != OwnerType.Job && EndOwnerOf(o) == owner))).ToList();
        list.Sort(CompareInvoices);
        return list;
    }

    /// <summary>The business role of a transaction.</summary>
    public BusinessTransactionType GetTransactionType(Transaction transaction) =>
        transaction.Slots.GetString(WellKnownSlots.BusinessTransactionType) switch
        {
            BusinessModule.TxnTypeInvoice => BusinessTransactionType.Invoice,
            BusinessModule.TxnTypePayment => BusinessTransactionType.Payment,
            BusinessModule.TxnTypeLink => BusinessTransactionType.Link,
            _ => BusinessTransactionType.None,
        };

    /// <summary>The default posting account of an owner: where its previous document was posted.</summary>
    public Account? GetLastPostedAccount(OwnerRef owner) =>
        FindOwner(EndOwnerOf(owner)) is ModuleEntity e && e.Slots.Get<Guid?>(BusinessModule.LastPostedAccountSlot) is { } id ? Book.FindAccount(id) : null;

    /// <summary>The default posting date: today for customer documents, the latest line date (today without lines) otherwise.</summary>
    public DateOnly DefaultPostDate(Invoice invoice) =>
        IsCustomerDocument(invoice) || invoice.Entries.Count == 0 ? Book.Clock.Today() : invoice.Entries.Max(e => e.Date);

    private void CheckPostAccount(Account account, OwnerRef owner)
    {
        var expected = PostAccountTypeFor(owner);
        if (account.Type != expected)
            throw Error(ErrorCode.IncompatibleAccountType, $"'{account.FullName}' is not an {(expected == AccountType.Receivable ? "accounts receivable" : "accounts payable")} account.");
        var currency = CurrencyOf(owner);
        if (account.Commodity is null || !account.Commodity.Equiv(currency))
            throw Error(ErrorCode.InvalidArgument, $"'{account.FullName}' is not denominated in the owner's currency {currency.Mnemonic}.");
    }

    // ------------------------------------------------------------------ posting

    /// <summary>
    /// Posts a document to the ledger: creates its lot ("Invoice 000012") in the receivable / payable account and a
    /// read-only transaction dated <see cref="PostRequest.PostDate"/> with one split per line (or per account), one per
    /// tax account, card splits for employee card lines and the receivable / payable split in the lot. Billing terms
    /// and tax tables are frozen. With auto-pay the owner's open pre-payments and opposite documents are applied.
    /// </summary>
    /// <returns>The posting transaction.</returns>
    /// <exception cref="AccountingException">
    /// <see cref="ErrorCode.InvalidState"/>: already posted or no lines. <see cref="ErrorCode.InvalidArgument"/>: a line
    /// without account, no posting account. <see cref="ErrorCode.IncompatibleAccountType"/>: wrong posting account type.
    /// <see cref="ErrorCode.NoPrice"/>: missing exchange rate. <see cref="ErrorCode.ReadOnly"/>: read-only book, or a
    /// posting date in the locked period without <see cref="PostRequest.OverrideReadOnly"/>. Nothing is changed when
    /// posting fails, whatever the reason (validation, locked period, veto by another module): no document number is
    /// consumed, no lot, transaction or frozen copy is left behind.
    /// </exception>
    public Transaction Post(Invoice invoice, PostRequest? request = null)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        request ??= new PostRequest();
        if (invoice.IsPosted) throw Error(ErrorCode.InvalidState, "The document is already posted.");
        if (invoice.Entries.Count == 0) throw Error(ErrorCode.InvalidState, "The Invoice must have at least one Entry.");
        if (invoice.Owner is null || FindOwner(invoice.Owner) is null) throw Error(ErrorCode.InvalidArgument, "The document needs an existing owner.");
        if (!string.IsNullOrWhiteSpace(invoice.Number)) EnsureNumberIsFree(invoice);
        var end = EndOwnerOf(invoice.Owner);
        var endOwner = GetOwner(end);
        var currency = CurrencyOf(end);
        bool isCustomer = end.Type == OwnerType.Customer, isCreditNote = invoice.IsCreditNote;

        var accounts = new Dictionary<Guid, Account>();
        foreach (var e in invoice.Entries)
        {
            var account = e.AccountId is { } id ? Book.FindAccount(id) : null;
            if (account is null) throw Error(ErrorCode.InvalidArgument, $"Line '{e.Description}' has no account.");
            accounts[account.Id] = account;
        }
        var postAccount = request.PostAccount ?? GetLastPostedAccount(end) ?? throw Error(ErrorCode.InvalidArgument, "A posting account is required.");
        CheckPostAccount(postAccount, end);
        Account? card = null;
        if (endOwner is Employee { CreditCardAccountId: { } cardId }) card = Book.FindAccount(cardId);

        var totals = GetTotals(invoice);
        foreach (var t in totals.Taxes)
            accounts[t.AccountId] = Book.FindAccount(t.AccountId) ?? throw Error(ErrorCode.NotFound, "A tax table refers to an account that does not exist.");
        if (card is not null) accounts[card.Id] = card;

        var rates = new Dictionary<string, Rational>();
        foreach (var a in accounts.Values)
        {
            var c = a.Commodity ?? throw Error(ErrorCode.InvalidArgument, $"Account '{a.FullName}' has no commodity.");
            if (c.Equiv(currency) || rates.ContainsKey(c.UniqueName)) continue;
            var rate = request.ExchangeRates?.FirstOrDefault(kv => kv.Key.Equiv(c)).Value ?? Rational.Zero;
            if (rate.IsZero) rate = Book.Prices.GetRate(c, currency);
            if (!rate.IsPositive) throw Error(ErrorCode.NoPrice, $"An exchange rate from {c.Mnemonic} to {currency.Mnemonic} is required.");
            rates[c.UniqueName] = rate.Reduce();
        }

        var postDate = request.PostDate ?? DefaultPostDate(invoice);
        bool accumulate = request.AccumulateSplits ?? Options.AccumulateSplits;
        string typeString = TypeString(invoice);
        // refuse what the ledger would refuse before anything is touched
        Book.EnsureWritable();
        if (!request.OverrideReadOnly && Book.AutoReadOnlyThreshold() is { } threshold && postDate < threshold)
            throw Error(ErrorCode.ReadOnly, $"The posting date {postDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} lies in the book's read-only period.");

        // remember what to restore when the ledger still refuses the transaction (e.g. a veto by another module)
        var oldNumber = invoice.Number;
        string counter = CounterFor(invoice.Owner);
        long? counterBefore = null;
        var undoFrozen = new List<Action>();
        var oldTerms = invoice.TermsId;
        var oldTables = invoice.Entries.ToDictionary(e => e.Id, e => e.TaxTableId);
        var oldCurrency = invoice.Currency;
        Lot? lot = null;
        Transaction? txn = null;
        try
        {
            if (string.IsNullOrWhiteSpace(invoice.Number))
            {
                counterBefore = Book.GetCounter(counter);
                invoice.Number = NextInvoiceNumber(invoice.Owner);
            }
            invoice.Currency = currency.UniqueName;
            if (invoice.TermsId is { } termsId && BillTerms.Find(termsId) is { } terms)
            {
                bool creates = !terms.Invisible && terms.ParentId is null && !(terms.ChildId is { } c && BillTerms.Contains(c));
                var frozen = GetFrozenCopy(terms);
                if (creates) undoFrozen.Add(() => { BillTerms.Remove(frozen); terms.ChildId = null; if (BillTerms.Contains(terms.Id)) BillTerms.Update(terms); });
                invoice.TermsId = frozen.Id;
            }
            var dueDate = request.DueDate ?? ComputeDueDate(invoice.TermsId, postDate);
            foreach (var e in invoice.Entries)
                if (e.TaxTableId is { } tid && TaxTables.Find(tid) is { } table)
                {
                    bool creates = !table.Invisible && table.ParentId is null && !(table.ChildId is { } c && TaxTables.Contains(c));
                    var frozen = GetFrozenCopy(table);
                    if (creates) undoFrozen.Add(() => { TaxTables.Remove(frozen); table.ChildId = null; if (TaxTables.Contains(table.Id)) TaxTables.Update(table); });
                    e.TaxTableId = frozen.Id;
                }

            // document sign -> ledger sign of the income / expense side (debit positive)
            bool negate = isCustomer != isCreditNote;
            Rational Ledger(Rational v) => negate ? v.Negate() : v;
            var total = Ledger(totals.Total);

            var direct = new List<(Account Account, Rational Value, string Memo)>();
            var merged = new List<(Account Account, Rational Value)>();
            void Merge(Account account, Rational value)
            {
                int i = merged.FindIndex(m => ReferenceEquals(m.Account, account));
                if (i >= 0) merged[i] = (account, merged[i].Value + value); else merged.Add((account, value));
            }
            foreach (var line in totals.Lines)
            {
                var account = accounts[line.Entry.AccountId!.Value];
                var value = Ledger(line.ValueRounded);
                if (accumulate) Merge(account, value); else direct.Add((account, value, line.Entry.Description));
                if (card is not null && line.Entry.Payment == EntryPaymentType.Card)
                {
                    total -= value;
                    direct.Add((card, value.Negate(), line.Entry.Description));
                }
            }
            foreach (var t in totals.Taxes) Merge(accounts[t.AccountId], Ledger(t.Amount));
            var extra = new List<(Account Account, Rational Value, string Memo)>();
            if (card is not null && !invoice.ToChargeAmount.IsZero)
            {
                var charge = invoice.ToChargeAmount.ConvertTo(currency.Fraction);
                if (isCreditNote) charge = charge.Negate();
                extra.Add((card, charge.Negate(), "Extra to Charge Card"));
                total -= charge;
            }

            lot = Book.CreateLot(postAccount, $"{typeString} {invoice.Number}", BusinessModule.InvoiceLotKind, invoice.Id);
            lot.Slots.Set(BusinessModule.LotOwnerSlot, end);
            lot.Slots.Set(WellKnownSlots.BusinessOwnerId, end.Id);

            txn = Book.NewTransaction(currency, postDate, endOwner.Name, request.OverrideReadOnly);
            txn.Num = invoice.Number;
            txn.DueDate = dueDate;
            Split Add(Account account, Rational value, string memo)
            {
                var c = account.Commodity!;
                var amount = c.Equiv(currency) ? value : (value / rates[c.UniqueName]).ConvertTo(account.Scu);
                return txn.AddSplit(account, amount, value, memo, typeString);
            }
            foreach (var (account, value, memo) in direct) Add(account, value, memo);
            foreach (var (account, value) in merged) Add(account, value, request.Memo);
            foreach (var (account, value, memo) in extra) Add(account, value, memo);
            Add(postAccount, total.Negate(), request.Memo).LotId = lot.Id;
            txn.Slots.Set(WellKnownSlots.BusinessTransactionType, BusinessModule.TxnTypeInvoice);
            txn.Slots.Set(WellKnownSlots.BusinessInvoiceId, invoice.Id);
            txn.Slots.Set(WellKnownSlots.BusinessOwnerId, end.Id);
            txn.SetReadOnly(BusinessModule.PostedReadOnlyReason);
            txn.Commit();
        }
        catch
        {
            if (txn is { IsEditing: true }) txn.Rollback();
            if (lot is not null && Book.Lots.Contains(lot.Id)) Book.Lots.Remove(lot);
            // give the number back unless somebody else took a later one meanwhile
            if (counterBefore is { } before)
            {
                if (Book.GetCounter(counter) == before + 1) Book.SetCounter(counter, before);
                invoice.Number = oldNumber;
            }
            foreach (var undo in undoFrozen) undo();
            invoice.TermsId = oldTerms;
            invoice.Currency = oldCurrency;
            foreach (var e in invoice.Entries) e.TaxTableId = oldTables[e.Id];
            throw;
        }

        invoice.ExchangeRates = rates;
        invoice.DatePosted = postDate;
        invoice.PostedAccountId = postAccount.Id;
        invoice.PostedTransactionId = txn.Id;
        invoice.PostedLotId = lot.Id;
        SortEntries(invoice);
        invoice.PostedFingerprint = Fingerprint(invoice);
        AddOrUpdate(Invoices, invoice);
        if (endOwner is ModuleEntity ownerEntity)
        {
            ownerEntity.Slots.Set<Guid?>(BusinessModule.LastPostedAccountSlot, postAccount.Id);
            UpdateOwner(endOwner);
        }
        Book.Journal.RecordEvent("business.invoice.posted", $"{typeString} {invoice.Number} posted", invoice.Id, "postedTransaction", null, txn.Id.ToString());

        bool autoPay = request.AutoPay ?? (isCustomer ? Options.AutoPayInvoices : Options.AutoPayBills);
        if (autoPay) AutoApplyPayments(invoice, request.OverrideReadOnly);
        return txn;
    }

    private void UpdateOwner(IOwner owner)
    {
        switch (owner)
        {
            case Customer c: Customers.Update(c); break;
            case Vendor v: Vendors.Update(v); break;
            case Employee e: Employees.Update(e); break;
            case Job j: Jobs.Update(j); break;
        }
    }

    /// <summary>Applies the owner's open pre-payments and opposite-sign documents in the posting account to a posted document.</summary>
    /// <param name="invoice">A posted document.</param>
    /// <param name="overrideReadOnly">See <see cref="BalanceLots"/>.</param>
    /// <returns>Number of steps skipped because of read-only transactions.</returns>
    public int AutoApplyPayments(Invoice invoice, bool overrideReadOnly = false)
    {
        if (GetPostedLot(invoice) is not { } lot || invoice.Owner is null || Book.FindAccount(lot.AccountId) is not { } account) return 0;
        var balance = lot.GetBalance(Book);
        if (balance.IsZero) return 0;
        var lots = new List<Lot> { lot };
        lots.AddRange(GetOpenLots(invoice.Owner, account).Where(l => l.Id != lot.Id && l.GetBalance(Book).IsPositive != balance.IsPositive));
        return BalanceLots(lots, overrideReadOnly);
    }

    // ------------------------------------------------------------------ unposting

    /// <summary>
    /// Reverses <see cref="Post"/>: deletes the posting transaction, turns the document's lot into a pre-payment lot of
    /// the owner (payments already applied stay with the owner), removes lot links to other documents and re-balances
    /// those, and clears the posted state. Billing terms stay frozen.
    /// </summary>
    /// <param name="invoice">A posted document.</param>
    /// <param name="resetTaxTables">Point the lines back to the live tax tables instead of the frozen copies.</param>
    /// <param name="overrideLockedPeriod">Allow unposting although the posting transaction, or a lot-link transaction
    /// that has to be removed, lies in the book's read-only period (or carries a read-only reason); also lets the
    /// re-balancing of the remaining documents rewrite read-only transactions.</param>
    /// <exception cref="AccountingException"><see cref="ErrorCode.InvalidState"/> when not posted or a touched transaction
    /// is being edited; <see cref="ErrorCode.ReadOnly"/> for a locked period. Nothing is changed in either case.</exception>
    public void Unpost(Invoice invoice, bool resetTaxTables = false, bool overrideLockedPeriod = false)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        if (!invoice.IsPosted) throw Error(ErrorCode.InvalidState, "The document is not posted.");
        var txn = GetPostedTransaction(invoice);
        var lot = GetPostedLot(invoice);
        if (txn is not null && txn.IsReadOnlyByPostedDate && !overrideLockedPeriod)
            throw Error(ErrorCode.ReadOnly, "The document was posted in a closed period.");
        var links = lot is null ? new List<Transaction>()
            : lot.GetSplits(Book).Select(s => s.Transaction).Where(t => GetTransactionType(t) == BusinessTransactionType.Link).Distinct().ToList();
        if (!overrideLockedPeriod && links.Any(l => l.IsReadOnly))
            throw Error(ErrorCode.ReadOnly, "The document is offset against another document by a transaction in a closed period.");
        if (txn is { IsEditing: true } || links.Any(l => l.IsEditing))
            throw Error(ErrorCode.InvalidState, "A transaction of the document is being edited; commit or roll back first.");
        string title = $"{TypeString(invoice)} {invoice.Number}";
        var end = EndOwnerOf(invoice.Owner!);

        Internally(() =>
        {
            txn?.Delete(overrideReadOnly: true);

            invoice.PostedAccountId = null; invoice.PostedTransactionId = null; invoice.PostedLotId = null;
            invoice.DatePosted = null; invoice.PostedFingerprint = null;
            invoice.ExchangeRates = new Dictionary<string, Rational>();
            if (resetTaxTables)
                foreach (var e in invoice.Entries) e.TaxTableId = UnfreezeTaxTable(e.TaxTableId);
            Invoices.Update(invoice);

            if (lot is not null && Book.Lots.Contains(lot.Id))
            {
                // what is left in the lot now belongs to the owner as a pre-payment
                lot.OwnerKind = BusinessModule.PaymentLotKind;
                lot.OwnerId = end.Id;
                lot.Title = "";
                lot.Slots.Set(BusinessModule.LotOwnerSlot, end);
                lot.Slots.Set(WellKnownSlots.BusinessOwnerId, end.Id);
                Book.Lots.Update(lot);

                var others = new List<Lot>();
                foreach (var link in links)
                {
                    foreach (var s in link.Splits)
                        if (s.LotId is { } id && id != lot.Id && Book.Lots.Find(id) is { } other && !others.Contains(other)) others.Add(other);
                    link.Delete(overrideReadOnly: link.IsReadOnly);   // read-only links were refused above unless overridden
                }
                if (others.Count > 0) BalanceLots(others, overrideLockedPeriod);
                if (Book.Lots.Contains(lot.Id) && lot.GetSplits(Book).Count == 0) Book.Lots.Remove(lot);
            }
        });
        Book.Journal.RecordEvent("business.invoice.unposted", $"{title} unposted", invoice.Id);
    }

    // ------------------------------------------------------------------ reminders and charge-backs

    /// <summary>
    /// Posted, unpaid documents falling due on or before today plus <paramref name="daysInAdvance"/> (negative = 0),
    /// ordered by due date.
    /// </summary>
    /// <param name="receivables">True: customer documents; false: vendor and employee documents.</param>
    /// <param name="daysInAdvance">How far to look ahead.</param>
    public IReadOnlyList<Invoice> GetDocumentsDue(bool receivables, int daysInAdvance)
    {
        var limit = Book.Clock.Today().AddDays(Math.Max(0, daysInAdvance));
        return Invoices
            .Where(i => i.IsPosted && i.Owner is not null && IsCustomerDocument(i) == receivables && !IsPaid(i) && GetDueDate(i) is { } due && due <= limit)
            .OrderBy(i => GetDueDate(i)).ThenBy(i => i.Number, StringComparer.Ordinal).ToList();
    }

    /// <summary>Billable lines of posted bills and vouchers for a customer or job that were not charged on yet.</summary>
    public IReadOnlyList<BillableEntry> GetBillableEntries(OwnerRef billTo) =>
        Invoices.Where(i => i.IsPosted && !IsCustomerDocument(i))
            .SelectMany(i => i.Entries.Where(e => e.Billable && e.ChargedToInvoiceId is null && e.BillTo is { } b && (b == billTo || EndOwnerOf(b) == billTo))
                .Select(e => new BillableEntry(i, e)))
            .ToList();

    /// <summary>
    /// Charges a billable line of a posted bill or voucher on to an unposted customer invoice: the line is copied
    /// with the net unit price (rounded to the currency fraction), tax not included, no discount and the customer's
    /// default tax table, and the source line is marked as charged. Removing the new line from the invoice (and saving
    /// it) or deleting the invoice makes the source line billable again.
    /// </summary>
    /// <param name="customerInvoice">An unposted customer invoice of the customer (or job) the line is billable to.</param>
    /// <param name="billable">A line from <see cref="GetBillableEntries"/>.</param>
    /// <param name="incomeAccount">Income account of the new line.</param>
    /// <param name="exchangeRate">Required when the source document and the customer invoice are in different
    /// currencies: the price of one unit of the source currency in the invoice currency.</param>
    /// <returns>The new line on <paramref name="customerInvoice"/>.</returns>
    /// <exception cref="AccountingException">
    /// <see cref="ErrorCode.InvalidState"/>: the target is posted or not a customer document, the source is not posted,
    /// the line is not billable or already charged. <see cref="ErrorCode.InvalidArgument"/>: the line does not belong
    /// to the source, is billable to somebody else, or the currencies differ and no positive rate was given.
    /// </exception>
    public InvoiceEntry ChargeBack(Invoice customerInvoice, BillableEntry billable, Account incomeAccount, Rational? exchangeRate = null)
    {
        ArgumentNullException.ThrowIfNull(customerInvoice); ArgumentNullException.ThrowIfNull(billable); ArgumentNullException.ThrowIfNull(incomeAccount);
        if (customerInvoice.IsPosted || !IsCustomerDocument(customerInvoice)) throw Error(ErrorCode.InvalidState, "Charge-backs go on an unposted customer invoice.");
        var (source, entry) = billable;
        if (!source.Entries.Contains(entry)) throw Error(ErrorCode.InvalidArgument, "The line does not belong to the source document.");
        if (!source.IsPosted || IsCustomerDocument(source)) throw Error(ErrorCode.InvalidState, "Only lines of posted bills and expense vouchers can be charged on.");
        if (!entry.Billable || entry.ChargedToInvoiceId is not null) throw Error(ErrorCode.InvalidState, "The line is not billable or was already charged on.");
        if (entry.BillTo is not { } billTo || EndOwnerOf(billTo) != EndOwnerOf(customerInvoice.Owner!))
            throw Error(ErrorCode.InvalidArgument, "The line is billable to a different customer.");
        var sourceCurrency = CurrencyOf(source);
        var targetCurrency = CurrencyOf(customerInvoice);
        var net = ComputeEntry(source, entry).NetPrice;
        if (!sourceCurrency.Equiv(targetCurrency))
        {
            if (exchangeRate is not { IsPositive: true } rate)
                throw Error(ErrorCode.InvalidArgument, $"The line is in {sourceCurrency.Mnemonic} and the invoice in {targetCurrency.Mnemonic}: an exchange rate is required.");
            net *= rate;
        }
        net = net.ConvertTo(targetCurrency.Fraction);
        var line = NewEntry(customerInvoice);
        line.Description = entry.Description; line.Action = entry.Action; line.Notes = entry.Notes; line.Date = entry.Date;
        line.Quantity = entry.Quantity; line.Price = net; line.AccountId = incomeAccount.Id;
        line.TaxIncluded = false; line.Discount = Rational.Zero; line.ChargedFromInvoiceId = source.Id; line.ChargedFromEntryId = entry.Id;
        entry.ChargedToInvoiceId = customerInvoice.Id;
        try { Save(customerInvoice); }
        catch { entry.ChargedToInvoiceId = null; customerInvoice.Entries.Remove(line); throw; }
        Invoices.Update(source);
        return line;
    }
}
