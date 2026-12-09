using System.Runtime.CompilerServices;
using AccountingSoftware.Core;

namespace AccountingSoftware.Business;

/// <summary>Company information and business preferences, stored as book slots (<c>business.*</c>).</summary>
public sealed class BusinessOptions
{
    private readonly Book _book;
    internal BusinessOptions(Book book) => _book = book;

    private string Str(string key) => _book.Slots.GetString("business." + key) ?? "";
    private void Str(string key, string? value) => _book.Slots.Set("business." + key, string.IsNullOrEmpty(value) ? null : value);
    private bool Flag(string key, bool fallback) => _book.Slots.TryGet<bool>("business." + key, out var v) ? v : fallback;
    private void SetFlag(string key, bool value) => _book.Slots.Set("business." + key, value);

    /// <summary>Company name (slot <c>business.company.name</c>).</summary>
    public string CompanyName { get => Str("company.name"); set => Str("company.name", value); }
    /// <summary>Company address, lines separated by line feeds (slot <c>business.company.address</c>).</summary>
    public string CompanyAddress { get => Str("company.address"); set => Str("company.address", value); }
    /// <summary>Contact person.</summary>
    public string CompanyContactPerson { get => Str("company.contact"); set => Str("company.contact", value); }
    /// <summary>Phone number.</summary>
    public string CompanyPhone { get => Str("company.phone"); set => Str("company.phone", value); }
    /// <summary>Fax number.</summary>
    public string CompanyFax { get => Str("company.fax"); set => Str("company.fax", value); }
    /// <summary>E-mail address.</summary>
    public string CompanyEmail { get => Str("company.email"); set => Str("company.email", value); }
    /// <summary>Web site.</summary>
    public string CompanyWebsite { get => Str("company.website"); set => Str("company.website", value); }
    /// <summary>Company / tax registration number.</summary>
    public string CompanyId { get => Str("company.id"); set => Str("company.id", value); }

    /// <summary>Default tax table for new lines of customer documents.</summary>
    public Guid? DefaultCustomerTaxTableId { get => _book.Slots.Get<Guid?>("business.defaultCustomerTaxTable"); set => _book.Slots.Set("business.defaultCustomerTaxTable", value); }
    /// <summary>Default tax table for new lines of vendor documents.</summary>
    public Guid? DefaultVendorTaxTableId { get => _book.Slots.Get<Guid?>("business.defaultVendorTaxTable"); set => _book.Slots.Set("business.defaultVendorTaxTable", value); }
    /// <summary>Customer documents: prices include tax when the customer says "use global". Default false.</summary>
    public bool InvoiceTaxIncluded { get => Flag("invoice.taxIncluded", false); set => SetFlag("invoice.taxIncluded", value); }
    /// <summary>Vendor documents: prices include tax when the vendor says "use global". Default false.</summary>
    public bool BillTaxIncluded { get => Flag("bill.taxIncluded", false); set => SetFlag("bill.taxIncluded", value); }
    /// <summary>Customer documents: apply open pre-payments and credit notes automatically at posting and payment. Default false.</summary>
    public bool AutoPayInvoices { get => Flag("invoice.autoPay", false); set => SetFlag("invoice.autoPay", value); }
    /// <summary>Vendor and employee documents: apply open pre-payments and credit notes automatically. Default false.</summary>
    public bool AutoPayBills { get => Flag("bill.autoPay", false); set => SetFlag("bill.autoPay", value); }
    /// <summary>Default for <see cref="PostRequest.AccumulateSplits"/>. Default true.</summary>
    public bool AccumulateSplits { get => Flag("accumulateSplits", true); set => SetFlag("accumulateSplits", value); }
    /// <summary>Whether the host should show the documents-due reminder at start-up. Default false.</summary>
    public bool NotifyWhenDue { get => Flag("notifyWhenDue", false); set => SetFlag("notifyWhenDue", value); }
    /// <summary>Days in advance for the documents-due reminder. Default 7.</summary>
    public int DueDaysInAdvance { get => _book.Slots.TryGet<int>("business.dueDaysInAdvance", out var v) ? v : 7; set => _book.Slots.Set("business.dueDaysInAdvance", value); }

    /// <summary>Snapshot of the company fields for printing.</summary>
    public CompanyInfo GetCompanyInfo() => new()
    {
        Name = CompanyName, Address = CompanyAddress, ContactPerson = CompanyContactPerson, Phone = CompanyPhone,
        Fax = CompanyFax, Email = CompanyEmail, Website = CompanyWebsite, Id = CompanyId,
    };
}

/// <summary>Company details printed on documents and statements.</summary>
public sealed class CompanyInfo
{
    /// <summary>Company name.</summary>
    public string Name { get; init; } = "";
    /// <summary>Address, lines separated by line feeds.</summary>
    public string Address { get; init; } = "";
    /// <summary>Contact person.</summary>
    public string ContactPerson { get; init; } = "";
    /// <summary>Phone.</summary>
    public string Phone { get; init; } = "";
    /// <summary>Fax.</summary>
    public string Fax { get; init; } = "";
    /// <summary>E-mail.</summary>
    public string Email { get; init; } = "";
    /// <summary>Web site.</summary>
    public string Website { get; init; } = "";
    /// <summary>Company / tax registration number.</summary>
    public string Id { get; init; } = "";
}

/// <summary>
/// All operations of the Business module for one book. Obtain it with <c>book.Business()</c>. The service is
/// not thread-safe on its own: call it inside <see cref="Book.Execute(string, Action{Book})"/> like the kernel.
/// The acting user is always <see cref="Book.CurrentUser"/>.
/// </summary>
public sealed partial class BusinessService
{
    private static readonly ConditionalWeakTable<Book, BusinessService> Services = new();

    /// <summary>The service of <paramref name="book"/>.</summary>
    public static BusinessService For(Book book)
    {
        ArgumentNullException.ThrowIfNull(book);
        return Services.GetValue(book, b => new BusinessService(b));
    }

    private bool _attached;
    private int _internal;   // > 0 while the module itself deletes or rewrites business transactions

    private BusinessService(Book book)
    {
        Book = book;
        Options = new BusinessOptions(book);
    }

    /// <summary>The book.</summary>
    public Book Book { get; }
    /// <summary>Company information and preferences.</summary>
    public BusinessOptions Options { get; }

    /// <summary>All customers.</summary>
    public EntityCollection<Customer> Customers => Book.Collection<Customer>();
    /// <summary>All vendors.</summary>
    public EntityCollection<Vendor> Vendors => Book.Collection<Vendor>();
    /// <summary>All employees.</summary>
    public EntityCollection<Employee> Employees => Book.Collection<Employee>();
    /// <summary>All jobs.</summary>
    public EntityCollection<Job> Jobs => Book.Collection<Job>();
    /// <summary>All billing terms, frozen copies included (see <see cref="VisibleBillTerms"/>).</summary>
    public EntityCollection<BillTerm> BillTerms => Book.Collection<BillTerm>();
    /// <summary>All tax tables, frozen copies included (see <see cref="VisibleTaxTables"/>).</summary>
    public EntityCollection<TaxTable> TaxTables => Book.Collection<TaxTable>();
    /// <summary>All documents.</summary>
    public EntityCollection<Invoice> Invoices => Book.Collection<Invoice>();

    /// <summary>Billing terms offered in pick lists (no frozen copies), by name.</summary>
    public IReadOnlyList<BillTerm> VisibleBillTerms => BillTerms.Where(t => !t.Invisible).OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    /// <summary>Tax tables offered in pick lists (no frozen copies), by name.</summary>
    public IReadOnlyList<TaxTable> VisibleTaxTables => TaxTables.Where(t => !t.Invisible).OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    private static AccountingException Error(ErrorCode code, string message) => new(code, message);

    // ------------------------------------------------------------------ owners

    /// <summary>Resolves an owner reference; null when it does not exist.</summary>
    public IOwner? FindOwner(OwnerRef? owner) => owner?.Type switch
    {
        OwnerType.Customer => Customers.Find(owner.Id),
        OwnerType.Vendor => Vendors.Find(owner.Id),
        OwnerType.Employee => Employees.Find(owner.Id),
        OwnerType.Job => Jobs.Find(owner.Id),
        _ => null,
    };

    /// <summary>Resolves an owner reference.</summary>
    /// <exception cref="AccountingException"><see cref="ErrorCode.NotFound"/>.</exception>
    public IOwner GetOwner(OwnerRef? owner) => FindOwner(owner) ?? throw Error(ErrorCode.NotFound, "The owner does not exist.");

    /// <summary>The customer, vendor or employee behind an owner: a job resolves to its owner, everything else to itself.</summary>
    public OwnerRef EndOwnerOf(OwnerRef owner)
    {
        if (owner.Type == OwnerType.Job && Jobs.Find(owner.Id)?.Owner is { } parent && parent.Type != OwnerType.Job) return parent;
        return owner;
    }

    /// <summary>Display name of an owner ("" when unknown).</summary>
    public string NameOf(OwnerRef? owner) => FindOwner(owner)?.Name ?? "";

    /// <summary>The currency of an owner (a job uses its owner's currency).</summary>
    public Commodity CurrencyOf(OwnerRef owner)
    {
        string name = FindOwner(EndOwnerOf(owner)) switch
        {
            Customer c => c.Currency,
            Vendor v => v.Currency,
            Employee e => e.Currency,
            _ => "",
        };
        return (name.Length > 0 ? Book.Commodities.LookupUnique(name) : null) ?? Book.DefaultCurrency;
    }

    /// <summary>The account type documents of an owner post to: Receivable for customers, Payable for vendors and employees.</summary>
    public AccountType PostAccountTypeFor(OwnerRef owner) =>
        EndOwnerOf(owner).Type == OwnerType.Customer ? AccountType.Receivable : AccountType.Payable;

    /// <summary>The jobs of a customer or vendor.</summary>
    public IReadOnlyList<Job> JobsOf(OwnerRef owner, bool activeOnly = false) =>
        Jobs.Where(j => j.Owner == owner && (!activeOnly || j.Active)).ToList();

    private string CheckCurrency(string currency)
    {
        if (string.IsNullOrEmpty(currency)) return Book.DefaultCurrency.UniqueName;
        if (Book.Commodities.LookupUnique(currency) is null) throw Error(ErrorCode.InvalidArgument, $"Unknown currency '{currency}'.");
        return currency;
    }

    /// <summary>
    /// An owner's currency is fixed once the ledger holds something of theirs: posted documents and business lots
    /// stay in the currency they were posted in, and balances, statements and payments look only at accounts in the
    /// owner's currency.
    /// </summary>
    private void CheckOwnerCurrencyUnchanged(OwnerRef owner, string currency, string name)
    {
        var commodity = Book.Commodities.LookupUnique(currency);
        if (commodity is null) return;
        bool Differs(Commodity? c) => c is not null && !c.Equiv(commodity);
        bool stranded =
            Invoices.Any(i => i.IsPosted && i.Owner is { } o && EndOwnerOf(o) == owner
                && Differs(i.Currency.Length > 0 ? Book.Commodities.LookupUnique(i.Currency) : null))
            || Book.Lots.Any(l => IsBusinessLot(l)
                && (l.Slots.Get<OwnerRef>(BusinessModule.LotOwnerSlot) == owner || (l.OwnerKind == BusinessModule.PaymentLotKind && l.OwnerId == owner.Id))
                && l.GetSplits(Book).Count > 0 && Differs(Book.FindAccount(l.AccountId)?.Commodity));
        if (stranded)
            throw Error(ErrorCode.InvalidState, $"The currency of '{name}' cannot be changed: posted documents or payments exist in the previous currency.");
    }

    private void CheckTerms(Guid? id) { if (id is { } t && !BillTerms.Contains(t)) throw Error(ErrorCode.NotFound, "The billing terms do not exist."); }
    private void CheckTaxTable(Guid? id) { if (id is { } t && !TaxTables.Contains(t)) throw Error(ErrorCode.NotFound, "The tax table does not exist."); }

    private static void AddOrUpdate<T>(EntityCollection<T> collection, T entity) where T : class, IEntity
    {
        if (collection.Contains(entity.Id)) collection.Update(entity); else collection.Add(entity);
    }

    /// <summary>Validates and stores a customer (adds it when new). A blank number is assigned from the customer counter.
    /// The currency of a customer, vendor or employee cannot be changed while posted documents or payments of theirs
    /// exist in the previous currency.</summary>
    /// <exception cref="AccountingException"><see cref="ErrorCode.InvalidArgument"/> for a blank name, a discount outside 0..100 or a negative credit limit;
    /// <see cref="ErrorCode.InvalidState"/> for a currency change with posted documents or payments.</exception>
    public Customer Save(Customer customer)
    {
        ArgumentNullException.ThrowIfNull(customer);
        if (string.IsNullOrWhiteSpace(customer.Name)) throw Error(ErrorCode.InvalidArgument, "The company name cannot be left blank.");
        if (customer.Discount.IsNegative || customer.Discount > new Rational(100)) throw Error(ErrorCode.InvalidArgument, "The discount percentage must be between 0 and 100.");
        if (customer.CreditLimit.IsNegative) throw Error(ErrorCode.InvalidArgument, "The credit limit must not be negative.");
        customer.Currency = CheckCurrency(customer.Currency);
        CheckTerms(customer.TermsId); CheckTaxTable(customer.TaxTableId);
        if (Customers.Contains(customer.Id)) CheckOwnerCurrencyUnchanged(customer.Ref, customer.Currency, customer.Name);
        if (string.IsNullOrWhiteSpace(customer.Number)) customer.Number = Book.NextCounter(BusinessModule.CustomerCounter);
        AddOrUpdate(Customers, customer);
        return customer;
    }

    /// <summary>Validates and stores a vendor (adds it when new). A blank number is assigned from the vendor counter.</summary>
    public Vendor Save(Vendor vendor)
    {
        ArgumentNullException.ThrowIfNull(vendor);
        if (string.IsNullOrWhiteSpace(vendor.Name)) throw Error(ErrorCode.InvalidArgument, "The company name cannot be left blank.");
        vendor.Currency = CheckCurrency(vendor.Currency);
        CheckTerms(vendor.TermsId); CheckTaxTable(vendor.TaxTableId);
        if (Vendors.Contains(vendor.Id)) CheckOwnerCurrencyUnchanged(vendor.Ref, vendor.Currency, vendor.Name);
        if (string.IsNullOrWhiteSpace(vendor.Number)) vendor.Number = Book.NextCounter(BusinessModule.VendorCounter);
        AddOrUpdate(Vendors, vendor);
        return vendor;
    }

    /// <summary>Validates and stores an employee (adds it when new). A blank number is assigned from the employee counter.</summary>
    public Employee Save(Employee employee)
    {
        ArgumentNullException.ThrowIfNull(employee);
        if (string.IsNullOrWhiteSpace(employee.Name)) throw Error(ErrorCode.InvalidArgument, "The employee name (address name) cannot be left blank.");
        employee.Currency = CheckCurrency(employee.Currency);
        if (employee.CreditCardAccountId is { } cc && Book.FindAccount(cc) is null) throw Error(ErrorCode.NotFound, "The credit-card account does not exist.");
        if (Employees.Contains(employee.Id)) CheckOwnerCurrencyUnchanged(employee.Ref, employee.Currency, employee.Name);
        if (string.IsNullOrWhiteSpace(employee.Number)) employee.Number = Book.NextCounter(BusinessModule.EmployeeCounter);
        AddOrUpdate(Employees, employee);
        return employee;
    }

    /// <summary>Validates and stores a job (adds it when new). A blank number is assigned from the job counter.
    /// The owner of a job cannot be changed while the job has posted documents (<see cref="ErrorCode.InvalidState"/>).</summary>
    public Job Save(Job job)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (string.IsNullOrWhiteSpace(job.Name)) throw Error(ErrorCode.InvalidArgument, "The job must be given a name.");
        if (job.Owner is null || job.Owner.Type is not (OwnerType.Customer or OwnerType.Vendor) || FindOwner(job.Owner) is null)
            throw Error(ErrorCode.InvalidArgument, "The job needs an existing customer or vendor as its owner.");
        if (job.Rate is { IsNegative: true }) throw Error(ErrorCode.InvalidArgument, "The job rate must not be negative.");
        // a posted document of the job sits in a lot of the owner it was posted for; the job cannot move away from it
        if (Jobs.Contains(job.Id) && Invoices.Any(i => i.IsPosted && i.Owner == job.Ref
                && GetPostedLot(i)?.Slots.Get<OwnerRef>(BusinessModule.LotOwnerSlot) is { } postedFor && postedFor != job.Owner))
            throw Error(ErrorCode.InvalidState, "The owner of a job cannot be changed while the job has posted documents; unpost them first.");
        if (string.IsNullOrWhiteSpace(job.Number)) job.Number = Book.NextCounter(BusinessModule.JobCounter);
        AddOrUpdate(Jobs, job);
        return job;
    }

    /// <summary>True when documents, jobs or lots still refer to the owner.</summary>
    public bool IsOwnerReferenced(OwnerRef owner) =>
        Invoices.Any(i => i.Owner == owner || i.BillTo == owner || i.Entries.Any(e => e.BillTo == owner))
        || Jobs.Any(j => j.Owner == owner)
        || Book.Lots.Any(l => l.OwnerKind == BusinessModule.PaymentLotKind && l.OwnerId == owner.Id);

    /// <summary>Deletes a customer, vendor, employee or job that nothing refers to.</summary>
    /// <exception cref="AccountingException"><see cref="ErrorCode.InvalidState"/> when it is still referenced.</exception>
    public void Delete(IOwner owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (IsOwnerReferenced(owner.Ref)) throw Error(ErrorCode.InvalidState, $"'{owner.Name}' is still used by documents, jobs or payments; mark it inactive instead.");
        switch (owner)
        {
            case Customer c: Customers.Remove(c); break;
            case Vendor v: Vendors.Remove(v); break;
            case Employee e: Employees.Remove(e); break;
            case Job j: Jobs.Remove(j); break;
        }
    }

    // ------------------------------------------------------------------ billing terms

    /// <summary>Validates and stores a billing term. Editing a live term detaches its frozen copy, so documents
    /// posted earlier keep the old terms and the next posting freezes a new copy.</summary>
    /// <exception cref="AccountingException">Blank name, invalid numbers, or the term is a frozen copy.</exception>
    public BillTerm Save(BillTerm term)
    {
        ArgumentNullException.ThrowIfNull(term);
        bool exists = BillTerms.Contains(term.Id);
        if (term.Invisible && exists) throw Error(ErrorCode.ReadOnly, "Frozen billing terms of posted documents cannot be changed.");
        if (string.IsNullOrWhiteSpace(term.Name)) throw Error(ErrorCode.InvalidArgument, "The billing term needs a name.");
        if (BillTerms.Any(t => !t.Invisible && t.Id != term.Id && t.Name == term.Name)) throw Error(ErrorCode.Duplicate, $"Billing terms named '{term.Name}' already exist.");
        if (term.DueDays < 0 || term.DiscountDays < 0 || term.Discount.IsNegative || term.Discount > new Rational(100))
            throw Error(ErrorCode.InvalidArgument, "Days must not be negative and the discount must be between 0 and 100.");
        if (term.Type == BillTermType.Proximo && (term.DueDays is < 1 or > 31 || term.Cutoff is < -30 or > 31))
            throw Error(ErrorCode.InvalidArgument, "Proximo terms need a due day between 1 and 31 and a cutoff between -30 and 31.");
        term.ChildId = null;
        AddOrUpdate(BillTerms, term);
        return term;
    }

    /// <summary>The immutable copy of a term used by posted documents: an existing one, the term itself when it
    /// already is a copy, otherwise a new invisible copy.</summary>
    public BillTerm GetFrozenCopy(BillTerm term)
    {
        ArgumentNullException.ThrowIfNull(term);
        if (term.ChildId is { } childId && BillTerms.Find(childId) is { } child) return child;
        if (term.Invisible || term.ParentId is not null) return term;
        var copy = new BillTerm
        {
            Name = term.Name, Description = term.Description, Type = term.Type, DueDays = term.DueDays, DiscountDays = term.DiscountDays,
            Discount = term.Discount, Cutoff = term.Cutoff, ParentId = term.Id, Invisible = true,
        };
        BillTerms.Add(copy);
        term.ChildId = copy.Id;
        if (BillTerms.Contains(term.Id)) BillTerms.Update(term);
        return copy;
    }

    /// <summary>Number of owners and documents referring to a billing term.</summary>
    public int ReferenceCount(BillTerm term) =>
        Customers.Count(c => c.TermsId == term.Id) + Vendors.Count(v => v.TermsId == term.Id) + Invoices.Count(i => i.TermsId == term.Id)
        + (term.ChildId is { } child ? Invoices.Count(i => i.TermsId == child) : 0);

    /// <summary>Deletes a billing term nothing refers to.</summary>
    /// <exception cref="AccountingException"><see cref="ErrorCode.InvalidState"/> when still referenced.</exception>
    public void Delete(BillTerm term)
    {
        if (ReferenceCount(term) > 0) throw Error(ErrorCode.InvalidState, $"Billing terms '{term.Name}' are still in use.");
        BillTerms.Remove(term);
    }

    /// <summary>The due date for a document posted on <paramref name="postDate"/> under the given terms (the post date without terms).</summary>
    public DateOnly ComputeDueDate(Guid? termsId, DateOnly postDate) =>
        termsId is { } id && BillTerms.Find(id) is { } t ? t.ComputeDueDate(postDate) : postDate;

    // ------------------------------------------------------------------ tax tables

    /// <summary>Validates and stores a tax table; entries are sorted by account name. Editing a live table
    /// detaches its frozen copy, so posted documents keep the old rates.</summary>
    /// <exception cref="AccountingException">Blank or duplicate name, missing account, negative rate, or the table is a frozen copy.</exception>
    public TaxTable Save(TaxTable table)
    {
        ArgumentNullException.ThrowIfNull(table);
        bool exists = TaxTables.Contains(table.Id);
        if (table.Invisible && exists) throw Error(ErrorCode.ReadOnly, "Frozen tax tables of posted documents cannot be changed.");
        if (string.IsNullOrWhiteSpace(table.Name)) throw Error(ErrorCode.InvalidArgument, "The tax table needs a name.");
        if (TaxTables.Any(t => !t.Invisible && t.Id != table.Id && t.Name == table.Name)) throw Error(ErrorCode.Duplicate, $"A tax table named '{table.Name}' already exists.");
        foreach (var e in table.Entries)
        {
            if (Book.FindAccount(e.AccountId) is null) throw Error(ErrorCode.InvalidArgument, "Every tax table entry needs an account.");
            if (e.Amount.IsNegative) throw Error(ErrorCode.InvalidArgument, "Tax rates must not be negative.");
            if (e.Type == AmountType.Percent && e.Amount > new Rational(100)) throw Error(ErrorCode.InvalidArgument, "A percentage must be between 0 and 100.");
        }
        table.Entries = table.Entries.OrderBy(e => Book.FindAccount(e.AccountId)!.FullName, StringComparer.Ordinal).ToList();
        table.ChildId = null;
        AddOrUpdate(TaxTables, table);
        return table;
    }

    /// <summary>The immutable copy of a tax table used by posted documents (see <see cref="GetFrozenCopy(BillTerm)"/>).</summary>
    public TaxTable GetFrozenCopy(TaxTable table)
    {
        ArgumentNullException.ThrowIfNull(table);
        if (table.ChildId is { } childId && TaxTables.Find(childId) is { } child) return child;
        if (table.Invisible || table.ParentId is not null) return table;
        var copy = new TaxTable
        {
            Name = table.Name, ParentId = table.Id, Invisible = true,
            Entries = table.Entries.Select(e => new TaxTableEntry { AccountId = e.AccountId, Type = e.Type, Amount = e.Amount }).ToList(),
        };
        TaxTables.Add(copy);
        table.ChildId = copy.Id;
        if (TaxTables.Contains(table.Id)) TaxTables.Update(table);
        return copy;
    }

    /// <summary>Number of owners, document lines and book defaults referring to a tax table (or to its current frozen copy).</summary>
    public int ReferenceCount(TaxTable table)
    {
        bool Is(Guid? id) => id is not null && (id == table.Id || id == table.ChildId);
        return Customers.Count(c => Is(c.TaxTableId)) + Vendors.Count(v => Is(v.TaxTableId))
            + Invoices.Sum(i => i.Entries.Count(e => Is(e.TaxTableId)))
            + (Is(Options.DefaultCustomerTaxTableId) ? 1 : 0) + (Is(Options.DefaultVendorTaxTableId) ? 1 : 0);
    }

    /// <summary>Deletes a tax table nothing refers to.</summary>
    /// <exception cref="AccountingException"><see cref="ErrorCode.InvalidState"/> when still referenced.</exception>
    public void Delete(TaxTable table)
    {
        if (ReferenceCount(table) > 0) throw Error(ErrorCode.InvalidState, $"Tax table '{table.Name}' is still in use.");
        TaxTables.Remove(table);
    }

    // ------------------------------------------------------------------ kernel hooks

    internal void Attach()
    {
        if (_attached) return;
        _attached = true;
        Book.TransactionDeleting += (_, e) =>
        {
            if (_internal == 0 && PostedInvoiceOf(e.Transaction) is { } inv)
                e.Veto($"The transaction posts {TypeString(inv)} {inv.Number}; unpost the document instead.");
        };
        Book.TransactionCommitting += (_, e) =>
        {
            if (_internal != 0) return;
            if (e.Operation == TransactionOperation.Void && PostedInvoiceOf(e.Transaction) is { } inv)
                e.Veto($"The transaction posts {TypeString(inv)} {inv.Number}; unpost the document instead of voiding it.");
            else if (e.Operation == TransactionOperation.Reverse && e.Transaction.ReversalOf is { } originalId && Book.FindTransaction(originalId) is { } original)
            {
                // a reversal carries neither lots nor slots: the ledger would be undone while the document stays posted
                if (PostedInvoiceOf(original) is { } posted)
                    e.Veto($"The transaction posts {TypeString(posted)} {posted.Number}; unpost the document instead of reversing it.");
                else if (GetTransactionType(original) == BusinessTransactionType.Link)
                    e.Veto("The transaction offsets business documents against each other; it cannot be reversed.");
            }
        };
        Book.TransactionCommitted += (_, e) =>
        {
            RemoveEmptyPaymentLots(e.AffectedLotIds);
            if (e.Operation == TransactionOperation.Reverse && e.Transaction.ReversalOf is { } originalId && Book.FindTransaction(originalId) is { } original
                && GetTransactionType(original) == BusinessTransactionType.Payment)
            {
                try { AdoptPaymentReversal(e.Transaction, original); } catch (AccountingException) { /* handlers must not throw */ }
            }
        };
        Book.TransactionDeleted += (_, e) => RemoveEmptyPaymentLots(e.AffectedLotIds);
        Book.AccountDeleting += (_, e) =>
        {
            var a = e.Account;
            if (a.Type is AccountType.Receivable or AccountType.Payable)
            {
                if (Invoices.Any(i => i.PostedAccountId == a.Id)) { e.Veto($"Account '{a.FullName}' holds posted business documents."); return; }
                if (a.LotIds().Any(id => Book.Lots.Find(id) is { } l && IsBusinessLot(l))) { e.Veto($"Account '{a.FullName}' holds business payments."); return; }
            }
            if (e.MergedInto is not null) return;   // references are re-pointed when the merge completes
            if (TaxTables.Any(t => t.Entries.Any(x => x.AccountId == a.Id))) e.Veto($"Account '{a.FullName}' is used by a tax table.");
            else if (Invoices.Any(i => i.Entries.Any(x => x.AccountId == a.Id))) e.Veto($"Account '{a.FullName}' is used by a business document.");
            else if (Employees.Any(x => x.CreditCardAccountId == a.Id)) e.Veto($"Account '{a.FullName}' is an employee's credit-card account.");
        };
        Book.AccountChanged += (_, e) =>
        {
            if (e.Kind != ChangeKind.Removed || e.MergedInto is not { } target) return;
            try { Repoint(e.Account.Id, target.Id); } catch (AccountingException) { /* handlers must not throw */ }
        };
    }

    private void Repoint(Guid from, Guid to)
    {
        foreach (var t in TaxTables.Where(t => t.Entries.Any(x => x.AccountId == from)))
        {
            foreach (var x in t.Entries.Where(x => x.AccountId == from)) x.AccountId = to;
            TaxTables.Update(t);
        }
        foreach (var i in Invoices.Where(i => i.Entries.Any(x => x.AccountId == from)))
        {
            foreach (var x in i.Entries.Where(x => x.AccountId == from)) x.AccountId = to;
            if (i.IsPosted) i.PostedFingerprint = Fingerprint(i);
            Invoices.Update(i);
        }
        foreach (var e in Employees.Where(x => x.CreditCardAccountId == from)) { e.CreditCardAccountId = to; Employees.Update(e); }
        foreach (var o in Customers.Cast<ModuleEntity>().Concat(Vendors).Concat(Employees))
            if (o.Slots.Get<Guid?>(BusinessModule.LastPostedAccountSlot) == from) o.Slots.Set<Guid?>(BusinessModule.LastPostedAccountSlot, to);
    }

    /// <summary>
    /// Keeps the sub-ledger in step when a payment is reversed through the kernel (a bounced cheque): the reversal
    /// becomes a payment transaction of the same owner and its receivable / payable splits go into a new payment lot,
    /// so the owner shows the amount as open again (a negative pre-payment) while the documents the original payment
    /// settled keep their history. The open amount can then be paid or balanced like any other lot.
    /// </summary>
    private void AdoptPaymentReversal(Transaction reversal, Transaction original)
    {
        if (original.Slots.Get<Guid?>(WellKnownSlots.BusinessOwnerId) is not { } ownerId || FindEndOwnerById(ownerId) is not { } end) return;
        reversal.Slots.Set(WellKnownSlots.BusinessTransactionType, BusinessModule.TxnTypePayment);
        reversal.Slots.Set(WellKnownSlots.BusinessOwnerId, end.Id);
        var type = PostAccountTypeFor(end);
        foreach (var group in reversal.Splits.Where(s => s.Account is { } a && a.Type == type && !s.Amount.IsZero && s.LotId is null).GroupBy(s => s.Account!).ToList())
        {
            var lot = NewPaymentLot(group.Key, end);
            foreach (var split in group) split.SetLot(lot.Id);
        }
    }

    private void RemoveEmptyPaymentLots(IReadOnlyCollection<Guid> lotIds)
    {
        if (lotIds.Count == 0 || Book.IsReadOnly) return;
        foreach (var id in lotIds)
            if (Book.Lots.Find(id) is { OwnerKind: BusinessModule.PaymentLotKind } lot && lot.GetSplits(Book).Count == 0)
            {
                try { Book.Lots.Remove(lot); } catch (AccountingException) { /* handlers must not throw */ }
            }
    }

    private T Internally<T>(Func<T> work)
    {
        _internal++;
        try { return work(); }
        finally { _internal--; }
    }

    private void Internally(Action work) => Internally(() => { work(); return 0; });
}
