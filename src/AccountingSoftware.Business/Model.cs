using System.Text.Json.Serialization;
using AccountingSoftware.Core;

namespace AccountingSoftware.Business;

/// <summary>Kind of business partner an <see cref="OwnerRef"/> points to.</summary>
public enum OwnerType
{
    /// <summary>No owner.</summary>
    None = 0,
    /// <summary>Not yet decided.</summary>
    Undefined = 1,
    /// <summary>A customer (accounts receivable).</summary>
    Customer = 2,
    /// <summary>A job of a customer or vendor; resolves to that end owner.</summary>
    Job = 3,
    /// <summary>A vendor (accounts payable).</summary>
    Vendor = 4,
    /// <summary>An employee (expense vouchers, accounts payable).</summary>
    Employee = 5,
}

/// <summary>Document type; derived from the end owner type and the credit-note flag, never stored.</summary>
public enum InvoiceType
{
    /// <summary>The owner cannot be resolved.</summary>
    Undefined = 0,
    /// <summary>Customer invoice.</summary>
    CustomerInvoice = 1,
    /// <summary>Vendor bill.</summary>
    VendorBill = 2,
    /// <summary>Employee expense voucher.</summary>
    EmployeeVoucher = 3,
    /// <summary>Credit note to a customer.</summary>
    CustomerCreditNote = 4,
    /// <summary>Credit note from a vendor.</summary>
    VendorCreditNote = 5,
    /// <summary>Credit note for an employee voucher.</summary>
    EmployeeCreditNote = 6,
}

/// <summary>How an amount is to be read: absolute value or percentage.</summary>
public enum AmountType
{
    /// <summary>An absolute amount.</summary>
    Value = 1,
    /// <summary>A percentage.</summary>
    Percent = 2,
}

/// <summary>Whether an owner's prices include tax.</summary>
public enum TaxIncluded
{
    /// <summary>Prices include tax.</summary>
    Yes = 1,
    /// <summary>Prices exclude tax.</summary>
    No = 2,
    /// <summary>Use the book option for the document family.</summary>
    UseGlobal = 3,
}

/// <summary>When a line discount is applied relative to tax.</summary>
public enum DiscountHow
{
    /// <summary>Discount on the pre-tax amount; tax on the discounted amount.</summary>
    PreTax = 1,
    /// <summary>Discount and tax both on the pre-tax amount.</summary>
    SameTime = 2,
    /// <summary>Discount on the amount including tax; tax on the pre-tax amount.</summary>
    PostTax = 3,
}

/// <summary>How an employee paid a voucher line.</summary>
public enum EntryPaymentType
{
    /// <summary>Out of pocket; reimbursed through accounts payable.</summary>
    Cash = 1,
    /// <summary>With the company credit card; posted to the employee's credit-card account.</summary>
    Card = 2,
}

/// <summary>Kind of billing term.</summary>
public enum BillTermType
{
    /// <summary>Due a number of days after posting.</summary>
    Days = 1,
    /// <summary>Due on a fixed day of a following month.</summary>
    Proximo = 2,
}

/// <summary>Business role of a ledger transaction (stored in the <see cref="WellKnownSlots.BusinessTransactionType"/> slot).</summary>
public enum BusinessTransactionType
{
    /// <summary>Not a business transaction.</summary>
    None,
    /// <summary>Posting transaction of a document.</summary>
    Invoice,
    /// <summary>Payment, refund or write-off.</summary>
    Payment,
    /// <summary>Lot link offsetting documents of opposite sign (invoice against credit note).</summary>
    Link,
}

/// <summary>Reference to a customer, vendor, employee or job.</summary>
/// <param name="Type">Kind of owner.</param>
/// <param name="Id">Entity id.</param>
public sealed record OwnerRef(OwnerType Type, Guid Id);

/// <summary>Postal and contact details.</summary>
public sealed class Address
{
    /// <summary>Addressee (for employees: the employee's display name).</summary>
    public string Name { get; set; } = "";
    /// <summary>Address line 1.</summary>
    public string Line1 { get; set; } = "";
    /// <summary>Address line 2.</summary>
    public string Line2 { get; set; } = "";
    /// <summary>Address line 3.</summary>
    public string Line3 { get; set; } = "";
    /// <summary>Address line 4.</summary>
    public string Line4 { get; set; } = "";
    /// <summary>Phone.</summary>
    public string Phone { get; set; } = "";
    /// <summary>Fax.</summary>
    public string Fax { get; set; } = "";
    /// <summary>E-mail.</summary>
    public string Email { get; set; } = "";

    /// <summary>The non-empty lines (name first).</summary>
    [JsonIgnore]
    public IReadOnlyList<string> Lines => new[] { Name, Line1, Line2, Line3, Line4 }.Where(l => !string.IsNullOrWhiteSpace(l)).ToList();

    /// <summary>A deep copy.</summary>
    public Address Clone() => (Address)MemberwiseClone();
}

/// <summary>Common view of customers, vendors, employees and jobs.</summary>
public interface IOwner : IEntity
{
    /// <summary>Kind of owner.</summary>
    OwnerType Type { get; }
    /// <summary>User-visible number ("ID" on screen); assigned from a counter when blank on save.</summary>
    string Number { get; set; }
    /// <summary>Display name.</summary>
    string Name { get; }
    /// <summary>False when retired; inactive owners are hidden from pick lists and (by default) reports.</summary>
    bool Active { get; set; }
    /// <summary>A reference to this owner.</summary>
    OwnerRef Ref { get; }
}

/// <summary>A customer.</summary>
public sealed class Customer : ModuleEntity, IOwner
{
    /// <inheritdoc/>
    [JsonIgnore] public OwnerType Type => OwnerType.Customer;
    /// <inheritdoc/>
    [JsonIgnore] public OwnerRef Ref => new(OwnerType.Customer, Id);
    /// <inheritdoc/>
    public string Number { get; set; } = "";
    /// <summary>Company name (required).</summary>
    public string Name { get; set; } = "";
    /// <summary>Notes.</summary>
    public string Notes { get; set; } = "";
    /// <summary>Billing address.</summary>
    public Address Address { get; set; } = new();
    /// <summary>Shipping address.</summary>
    public Address ShippingAddress { get; set; } = new();
    /// <summary>Default billing terms.</summary>
    public Guid? TermsId { get; set; }
    /// <summary>Currency as commodity unique name ("CURRENCY::USD"); the book default when blank on save.</summary>
    public string Currency { get; set; } = "";
    /// <summary>Tax table used for new lines when <see cref="TaxTableOverride"/> is set.</summary>
    public Guid? TaxTableId { get; set; }
    /// <summary>Use <see cref="TaxTableId"/> instead of the book default customer tax table.</summary>
    public bool TaxTableOverride { get; set; }
    /// <summary>Whether prices include tax.</summary>
    public TaxIncluded TaxIncluded { get; set; } = TaxIncluded.UseGlobal;
    /// <inheritdoc/>
    public bool Active { get; set; } = true;
    /// <summary>Default line discount in percent (0..100).</summary>
    public Rational Discount { get; set; }
    /// <summary>Credit limit (not enforced; informational).</summary>
    public Rational CreditLimit { get; set; }
}

/// <summary>A vendor.</summary>
public sealed class Vendor : ModuleEntity, IOwner
{
    /// <inheritdoc/>
    [JsonIgnore] public OwnerType Type => OwnerType.Vendor;
    /// <inheritdoc/>
    [JsonIgnore] public OwnerRef Ref => new(OwnerType.Vendor, Id);
    /// <inheritdoc/>
    public string Number { get; set; } = "";
    /// <summary>Company name (required).</summary>
    public string Name { get; set; } = "";
    /// <summary>Notes.</summary>
    public string Notes { get; set; } = "";
    /// <summary>Address.</summary>
    public Address Address { get; set; } = new();
    /// <summary>Default billing terms.</summary>
    public Guid? TermsId { get; set; }
    /// <summary>Currency as commodity unique name; the book default when blank on save.</summary>
    public string Currency { get; set; } = "";
    /// <summary>Tax table used for new lines when <see cref="TaxTableOverride"/> is set.</summary>
    public Guid? TaxTableId { get; set; }
    /// <summary>Use <see cref="TaxTableId"/> instead of the book default vendor tax table.</summary>
    public bool TaxTableOverride { get; set; }
    /// <summary>Whether prices include tax.</summary>
    public TaxIncluded TaxIncluded { get; set; } = TaxIncluded.UseGlobal;
    /// <inheritdoc/>
    public bool Active { get; set; } = true;
}

/// <summary>An employee.</summary>
public sealed class Employee : ModuleEntity, IOwner
{
    /// <inheritdoc/>
    [JsonIgnore] public OwnerType Type => OwnerType.Employee;
    /// <inheritdoc/>
    [JsonIgnore] public OwnerRef Ref => new(OwnerType.Employee, Id);
    /// <inheritdoc/>
    public string Number { get; set; } = "";
    /// <summary>Login / user name.</summary>
    public string Username { get; set; } = "";
    /// <summary>Address; its <see cref="Address.Name"/> is the employee's name (required).</summary>
    public Address Address { get; set; } = new();
    /// <summary>The employee's name (the address name).</summary>
    [JsonIgnore] public string Name => Address.Name;
    /// <summary>Currency as commodity unique name; the book default when blank on save.</summary>
    public string Currency { get; set; } = "";
    /// <inheritdoc/>
    public bool Active { get; set; } = true;
    /// <summary>Language.</summary>
    public string Language { get; set; } = "";
    /// <summary>Access-control text (stored only).</summary>
    public string Acl { get; set; } = "";
    /// <summary>Default hours per day.</summary>
    public Rational Workday { get; set; }
    /// <summary>Default hourly rate.</summary>
    public Rational Rate { get; set; }
    /// <summary>Credit-card account charged by voucher lines paid by card.</summary>
    public Guid? CreditCardAccountId { get; set; }
}

/// <summary>A job (project) of a customer or vendor. Documents owned by a job are attributed to the job's owner.</summary>
public sealed class Job : ModuleEntity, IOwner
{
    /// <inheritdoc/>
    [JsonIgnore] public OwnerType Type => OwnerType.Job;
    /// <inheritdoc/>
    [JsonIgnore] public OwnerRef Ref => new(OwnerType.Job, Id);
    /// <inheritdoc/>
    public string Number { get; set; } = "";
    /// <summary>Job name (required).</summary>
    public string Name { get; set; } = "";
    /// <summary>Reference / description.</summary>
    public string Reference { get; set; } = "";
    /// <summary>The customer or vendor the job belongs to (required).</summary>
    public OwnerRef? Owner { get; set; }
    /// <inheritdoc/>
    public bool Active { get; set; } = true;
    /// <summary>Default unit price for new lines of documents owned by the job.</summary>
    public Rational? Rate { get; set; }
}

/// <summary>Billing terms: when a document falls due.</summary>
public sealed class BillTerm : ModuleEntity
{
    /// <summary>Name.</summary>
    public string Name { get; set; } = "";
    /// <summary>Description (printed on documents).</summary>
    public string Description { get; set; } = "";
    /// <summary>Kind of term.</summary>
    public BillTermType Type { get; set; } = BillTermType.Days;
    /// <summary>Days: number of days until due. Proximo: day of the month the document is due.</summary>
    public int DueDays { get; set; }
    /// <summary>Days (or day of month) until which the early-payment discount applies. Informational.</summary>
    public int DiscountDays { get; set; }
    /// <summary>Early-payment discount in percent. Informational.</summary>
    public Rational Discount { get; set; }
    /// <summary>Proximo only: documents posted after this day of the month fall due one month later.
    /// Zero or negative counts back from the end of the month (0 = last day).</summary>
    public int Cutoff { get; set; }
    /// <summary>For a frozen copy: the live term it was copied from.</summary>
    public Guid? ParentId { get; set; }
    /// <summary>For a live term: its current frozen copy, if any.</summary>
    public Guid? ChildId { get; set; }
    /// <summary>True for frozen copies kept for posted documents; hidden from pick lists.</summary>
    public bool Invisible { get; set; }

    /// <summary>The due date of a document posted on <paramref name="postDate"/>.</summary>
    public DateOnly ComputeDueDate(DateOnly postDate)
    {
        if (Type == BillTermType.Days) return postDate.AddDays(DueDays);
        int cutoff = Cutoff;
        if (cutoff <= 0) cutoff += DateTime.DaysInMonth(postDate.Year, postDate.Month);
        var month = new DateOnly(postDate.Year, postDate.Month, 1).AddMonths(postDate.Day <= cutoff ? 1 : 2);
        int day = Math.Max(1, Math.Min(DueDays, DateTime.DaysInMonth(month.Year, month.Month)));
        return new DateOnly(month.Year, month.Month, day);
    }
}

/// <summary>One rate of a tax table.</summary>
public sealed class TaxTableEntry
{
    /// <summary>The account the tax is posted to.</summary>
    public Guid AccountId { get; set; }
    /// <summary>Percentage of the tax base, or a fixed value per line.</summary>
    public AmountType Type { get; set; } = AmountType.Percent;
    /// <summary>The percentage or the value.</summary>
    public Rational Amount { get; set; }
}

/// <summary>A named set of tax rates.</summary>
public sealed class TaxTable : ModuleEntity
{
    /// <summary>Name.</summary>
    public string Name { get; set; } = "";
    /// <summary>The rates, kept sorted by account full name on save.</summary>
    public List<TaxTableEntry> Entries { get; set; } = new();
    /// <summary>For a frozen copy: the live table it was copied from.</summary>
    public Guid? ParentId { get; set; }
    /// <summary>For a live table: its current frozen copy, if any.</summary>
    public Guid? ChildId { get; set; }
    /// <summary>True for frozen copies kept for posted documents; hidden from pick lists.</summary>
    public bool Invisible { get; set; }
}

/// <summary>One line of a document.</summary>
public sealed class InvoiceEntry
{
    /// <summary>Identity of the line.</summary>
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>Line date.</summary>
    public DateOnly Date { get; set; }
    /// <summary>When the line was created (secondary sort key).</summary>
    public DateTimeOffset DateEntered { get; set; }
    /// <summary>Description; becomes the split memo when splits are not accumulated.</summary>
    public string Description { get; set; } = "";
    /// <summary>Action (e.g. "Hours", "Material").</summary>
    public string Action { get; set; } = "";
    /// <summary>Notes.</summary>
    public string Notes { get; set; } = "";
    /// <summary>Quantity as shown on the document (positive on credit notes too).</summary>
    public Rational Quantity { get; set; }
    /// <summary>Income account (customer documents) or expense / asset account (vendor and employee documents).</summary>
    public Guid? AccountId { get; set; }
    /// <summary>Unit price.</summary>
    public Rational Price { get; set; }
    /// <summary>Whether tax applies; when false the tax table and <see cref="TaxIncluded"/> are ignored.</summary>
    public bool Taxable { get; set; } = true;
    /// <summary>Whether <see cref="Price"/> includes tax.</summary>
    public bool TaxIncluded { get; set; }
    /// <summary>Tax table (replaced by its frozen copy at posting).</summary>
    public Guid? TaxTableId { get; set; }
    /// <summary>Discount (customer documents only; ignored on bills and vouchers).</summary>
    public Rational Discount { get; set; }
    /// <summary>Whether <see cref="Discount"/> is a percentage or a value.</summary>
    public AmountType DiscountType { get; set; } = AmountType.Percent;
    /// <summary>When the discount applies relative to tax.</summary>
    public DiscountHow DiscountHow { get; set; } = DiscountHow.PreTax;
    /// <summary>Vendor / employee documents: the line can be charged on to <see cref="BillTo"/>.</summary>
    public bool Billable { get; set; }
    /// <summary>The customer or job a billable line is charged on to.</summary>
    public OwnerRef? BillTo { get; set; }
    /// <summary>Employee vouchers: paid in cash or with the company card.</summary>
    public EntryPaymentType Payment { get; set; } = EntryPaymentType.Cash;
    /// <summary>For a billable line already charged on: the customer invoice it was copied to.</summary>
    public Guid? ChargedToInvoiceId { get; set; }
    /// <summary>For a line created by a charge-back: the bill or voucher it came from.</summary>
    public Guid? ChargedFromInvoiceId { get; set; }
    /// <summary>For a line created by a charge-back: the line of <see cref="ChargedFromInvoiceId"/> it was copied from.
    /// Removing this line from its (unposted) invoice makes the source line billable again.</summary>
    public Guid? ChargedFromEntryId { get; set; }

    /// <summary>A copy with a new identity.</summary>
    public InvoiceEntry Clone()
    {
        var c = (InvoiceEntry)MemberwiseClone();
        c.Id = Guid.NewGuid();
        return c;
    }
}

/// <summary>
/// A business document: customer invoice, vendor bill, employee expense voucher or a credit note for one of them.
/// Create with <see cref="BusinessService.NewInvoice"/>, store with <see cref="BusinessService.Save(Invoice)"/>,
/// post with <see cref="BusinessService.Post"/>.
/// </summary>
public sealed class Invoice : ModuleEntity
{
    /// <summary>Document number ("ID" on screen); assigned from a counter when blank on save.</summary>
    public string Number { get; set; } = "";
    /// <summary>Notes (editable after posting).</summary>
    public string Notes { get; set; } = "";
    /// <summary>The customer's reference (PO number).</summary>
    public string BillingId { get; set; } = "";
    /// <summary>False when archived (editable after posting).</summary>
    public bool Active { get; set; } = true;
    /// <summary>Billing terms (replaced by their frozen copy at posting).</summary>
    public Guid? TermsId { get; set; }
    /// <summary>Customer, vendor, employee or job the document is for.</summary>
    public OwnerRef? Owner { get; set; }
    /// <summary>Bills and vouchers: default customer / job to charge billable lines on to.</summary>
    public OwnerRef? BillTo { get; set; }
    /// <summary>Document date.</summary>
    public DateOnly? DateOpened { get; set; }
    /// <summary>Posting date; null while not posted.</summary>
    public DateOnly? DatePosted { get; set; }
    /// <summary>Currency (commodity unique name); always the end owner's currency, set on save and at posting.</summary>
    public string Currency { get; set; } = "";
    /// <summary>Employee vouchers: extra amount to charge to the employee's credit-card account (document sign).</summary>
    public Rational ToChargeAmount { get; set; }
    /// <summary>True for a credit note.</summary>
    public bool IsCreditNote { get; set; }
    /// <summary>URI or path of an attached document.</summary>
    public string? DocumentLink { get; set; }
    /// <summary>The lines.</summary>
    public List<InvoiceEntry> Entries { get; set; } = new();
    /// <summary>Exchange rates captured at posting: commodity unique name of a foreign account currency to the price
    /// of one unit of it in the document currency.</summary>
    public Dictionary<string, Rational> ExchangeRates { get; set; } = new();
    /// <summary>The receivable / payable account the document was posted to.</summary>
    public Guid? PostedAccountId { get; set; }
    /// <summary>The posting transaction.</summary>
    public Guid? PostedTransactionId { get; set; }
    /// <summary>The lot holding the posting split and the payments applied to the document.</summary>
    public Guid? PostedLotId { get; set; }
    /// <summary>Checksum of the financial content at posting; a posted document whose content no longer matches cannot be saved.</summary>
    public string? PostedFingerprint { get; set; }
    /// <summary>True when the document has been posted to the ledger.</summary>
    [JsonIgnore] public bool IsPosted => PostedTransactionId is not null;
}

/// <summary>An amount attributed to an account (a tax line).</summary>
/// <param name="AccountId">The account.</param>
/// <param name="Amount">The amount.</param>
public sealed record AccountAmount(Guid AccountId, Rational Amount);

/// <summary>Exact result of pricing one line (see <see cref="EntryCalculator"/>).</summary>
/// <param name="Value">Net value: what remains after discount, before tax.</param>
/// <param name="DiscountValue">The discount granted.</param>
/// <param name="Taxes">Tax per account.</param>
/// <param name="NetPrice">Unit price without tax.</param>
public sealed record EntryValues(Rational Value, Rational DiscountValue, IReadOnlyList<AccountAmount> Taxes, Rational NetPrice)
{
    /// <summary>Sum of <see cref="Taxes"/> (unrounded).</summary>
    public Rational TaxTotal => Taxes.Aggregate(Rational.Zero, (a, t) => a + t.Amount);
}

/// <summary>Computed figures of one document line, in document sign.</summary>
/// <param name="Entry">The line.</param>
/// <param name="Value">Net value, unrounded.</param>
/// <param name="ValueRounded">Net value rounded to the currency fraction; these add up to the subtotal.</param>
/// <param name="DiscountRounded">Discount, rounded.</param>
/// <param name="Tax">Tax, unrounded.</param>
/// <param name="TaxRounded">Tax, rounded per line (display only; the document rounds tax per tax account).</param>
/// <param name="NetPrice">Unit price without tax.</param>
/// <param name="Taxes">Unrounded tax per account.</param>
public sealed record EntryLineTotals(InvoiceEntry Entry, Rational Value, Rational ValueRounded, Rational DiscountRounded,
    Rational Tax, Rational TaxRounded, Rational NetPrice, IReadOnlyList<AccountAmount> Taxes);

/// <summary>Totals of a document, in document sign (positive on ordinary documents and on credit notes).</summary>
/// <param name="Subtotal">Sum of the rounded line values.</param>
/// <param name="TaxTotal">Sum of <paramref name="Taxes"/>.</param>
/// <param name="Total">Subtotal plus tax.</param>
/// <param name="Taxes">Tax per account, each rounded to the currency fraction.</param>
/// <param name="Lines">Per-line figures in document order.</param>
public sealed record InvoiceTotals(Rational Subtotal, Rational TaxTotal, Rational Total,
    IReadOnlyList<AccountAmount> Taxes, IReadOnlyList<EntryLineTotals> Lines);

/// <summary>Pure pricing of a document line with exact rational arithmetic (no rounding).</summary>
public static class EntryCalculator
{
    /// <summary>Computes net value, discount, taxes and net unit price of a line.</summary>
    /// <param name="quantity">Quantity.</param>
    /// <param name="price">Unit price.</param>
    /// <param name="taxEntries">The tax table's rates; null or empty when the line is not taxable.</param>
    /// <param name="taxIncluded">Whether <paramref name="price"/> includes tax (ignored without tax rates).</param>
    /// <param name="discount">Discount percentage or value.</param>
    /// <param name="discountType">How to read <paramref name="discount"/>.</param>
    /// <param name="discountHow">When the discount applies relative to tax.</param>
    public static EntryValues Compute(Rational quantity, Rational price, IReadOnlyList<TaxTableEntry>? taxEntries, bool taxIncluded,
        Rational discount, AmountType discountType, DiscountHow discountHow)
    {
        var hundred = new Rational(100);
        var aggregate = quantity * price;
        bool hasTable = taxEntries is not null;
        var tpercent = Rational.Zero;
        var tvalue = Rational.Zero;
        if (taxEntries is not null)
            foreach (var e in taxEntries)
            {
                if (e.Type == AmountType.Percent) tpercent += e.Amount / hundred;
                else tvalue += e.Amount;
            }

        Rational pretax = aggregate, netPrice = price;
        var divisor = Rational.One + tpercent;
        if (hasTable && taxIncluded && !divisor.IsZero)
        {
            pretax = (aggregate - tvalue) / divisor;
            if (!quantity.IsZero) netPrice = pretax / quantity;
        }

        var discountBase = discountHow == DiscountHow.PostTax ? pretax + pretax * tpercent + tvalue : pretax;
        var discountValue = discountType == AmountType.Percent ? discountBase * discount / hundred : discount;
        var value = pretax - discountValue;
        var taxBase = discountHow == DiscountHow.PreTax ? value : pretax;

        var taxes = new List<AccountAmount>();
        if (taxEntries is not null)
            foreach (var e in taxEntries)
            {
                var amount = e.Type == AmountType.Percent ? taxBase * e.Amount / hundred : e.Amount;
                int i = taxes.FindIndex(t => t.AccountId == e.AccountId);
                if (i >= 0) taxes[i] = new AccountAmount(e.AccountId, taxes[i].Amount + amount);
                else taxes.Add(new AccountAmount(e.AccountId, amount));
            }
        return new EntryValues(value.Reduce(), discountValue.Reduce(), taxes, netPrice.Reduce());
    }
}
