using AccountingSoftware.Core;

namespace AccountingSoftware.Business;

/// <summary>
/// Entry point of the Business module: customers, vendors, employees, jobs, invoices / bills / vouchers,
/// payments, tax tables and billing terms. Call <see cref="Register"/> once at start-up, then use
/// <see cref="BusinessExtensions.Business"/> on a book.
/// </summary>
public static class BusinessModule
{
    /// <summary>Module name.</summary>
    public const string Name = "Business";

    /// <summary>Discriminator of the customer collection.</summary>
    public const string CustomerDiscriminator = "business.customer";
    /// <summary>Discriminator of the vendor collection.</summary>
    public const string VendorDiscriminator = "business.vendor";
    /// <summary>Discriminator of the employee collection.</summary>
    public const string EmployeeDiscriminator = "business.employee";
    /// <summary>Discriminator of the job collection.</summary>
    public const string JobDiscriminator = "business.job";
    /// <summary>Discriminator of the billing-term collection.</summary>
    public const string BillTermDiscriminator = "business.billterm";
    /// <summary>Discriminator of the tax-table collection.</summary>
    public const string TaxTableDiscriminator = "business.taxtable";
    /// <summary>Discriminator of the document collection.</summary>
    public const string InvoiceDiscriminator = "business.invoice";

    /// <summary><see cref="Lot.OwnerKind"/> of a document lot; <see cref="Lot.OwnerId"/> is the invoice id.</summary>
    public const string InvoiceLotKind = "business.invoice";
    /// <summary><see cref="Lot.OwnerKind"/> of a payment (pre-payment) lot; <see cref="Lot.OwnerId"/> is the end owner's id.</summary>
    public const string PaymentLotKind = "business.payment";
    /// <summary>Lot slot (<see cref="OwnerRef"/>): the end owner a business lot belongs to.</summary>
    public const string LotOwnerSlot = "business.owner";
    /// <summary>Owner slot (Guid): the receivable / payable account the owner's last document was posted to.</summary>
    public const string LastPostedAccountSlot = "business.lastPostedAccount";

    /// <summary>Value of <see cref="WellKnownSlots.BusinessTransactionType"/> for a document posting.</summary>
    public const string TxnTypeInvoice = "invoice";
    /// <summary>Value of <see cref="WellKnownSlots.BusinessTransactionType"/> for a payment.</summary>
    public const string TxnTypePayment = "payment";
    /// <summary>Value of <see cref="WellKnownSlots.BusinessTransactionType"/> for a lot link.</summary>
    public const string TxnTypeLink = "link";

    /// <summary>Counter for customer numbers.</summary>
    public const string CustomerCounter = "business.customer";
    /// <summary>Counter for vendor numbers.</summary>
    public const string VendorCounter = "business.vendor";
    /// <summary>Counter for employee numbers.</summary>
    public const string EmployeeCounter = "business.employee";
    /// <summary>Counter for job numbers.</summary>
    public const string JobCounter = "business.job";
    /// <summary>Counter for customer invoices and credit notes.</summary>
    public const string InvoiceCounter = "business.invoice";
    /// <summary>Counter for vendor bills and credit notes.</summary>
    public const string BillCounter = "business.bill";
    /// <summary>Counter for employee expense vouchers.</summary>
    public const string VoucherCounter = "business.expvoucher";

    /// <summary>Read-only reason set on posting transactions.</summary>
    public const string PostedReadOnlyReason = "Generated from an invoice. Try unposting the invoice.";
    /// <summary>Split action of payment splits.</summary>
    public const string PaymentAction = "Payment";
    /// <summary>Split action of lot-link splits.</summary>
    public const string LotLinkAction = "Lot Link";

    private static readonly object Gate = new();
    private static bool _registered;

    /// <summary>Registers the module's entity types and book hooks with the kernel. Idempotent.</summary>
    public static void Register()
    {
        lock (Gate)
        {
            if (_registered) return;
            BookSerializer.RegisterModule(CustomerDiscriminator, typeof(Customer));
            BookSerializer.RegisterModule(VendorDiscriminator, typeof(Vendor));
            BookSerializer.RegisterModule(EmployeeDiscriminator, typeof(Employee));
            BookSerializer.RegisterModule(JobDiscriminator, typeof(Job));
            BookSerializer.RegisterModule(BillTermDiscriminator, typeof(BillTerm));
            BookSerializer.RegisterModule(TaxTableDiscriminator, typeof(TaxTable));
            BookSerializer.RegisterModule(InvoiceDiscriminator, typeof(Invoice));
            BookSerializer.RegisterModuleInitializer("business", book => BusinessService.For(book).Attach());
            _registered = true;
        }
    }
}

/// <summary>Extension access to the module's service.</summary>
public static class BusinessExtensions
{
    /// <summary>The Business service of this book (one instance per book).</summary>
    public static BusinessService Business(this Book book) => BusinessService.For(book);
}
