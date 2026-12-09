using AccountingSoftware.Core;

namespace AccountingSoftware.Business;

/// <summary>Sort key of the aging report.</summary>
public enum AgingSort
{
    /// <summary>Owner name.</summary>
    Name,
    /// <summary>Total open amount.</summary>
    Total,
    /// <summary>Oldest bucket first (91+, then 61-90, ...).</summary>
    OldestBucket,
}

/// <summary>Options of <see cref="BusinessService.GetAging"/>.</summary>
public sealed class AgingOptions
{
    /// <summary>True: receivables (customers); false: payables (vendors and employees).</summary>
    public bool Receivable { get; init; } = true;
    /// <summary>Report date (inclusive); default today.</summary>
    public DateOnly? ReportDate { get; init; }
    /// <summary>Age by due date (default) or by posting date.</summary>
    public bool ByDueDate { get; init; } = true;
    /// <summary>Include owners whose total is zero. Default false.</summary>
    public bool ShowZeroBalances { get; init; }
    /// <summary>Include inactive owners. Default false.</summary>
    public bool IncludeInactive { get; init; }
    /// <summary>Restrict to these receivable / payable accounts; default all of the family.</summary>
    public IReadOnlyCollection<Account>? Accounts { get; init; }
    /// <summary>Restrict to one owner (a job reports its owner).</summary>
    public OwnerRef? Owner { get; init; }
    /// <summary>Sort key.</summary>
    public AgingSort Sort { get; init; } = AgingSort.Name;
    /// <summary>Sort descending.</summary>
    public bool Descending { get; init; }
}

/// <summary>The six aging buckets. Amounts are positive when owed by the customer / to the vendor; pre-payments are negative.</summary>
/// <param name="PrePayment">Unapplied payments (normally negative).</param>
/// <param name="Current">Not yet due.</param>
/// <param name="Days0To30">Up to 30 days overdue.</param>
/// <param name="Days31To60">31 to 60 days overdue.</param>
/// <param name="Days61To90">61 to 90 days overdue.</param>
/// <param name="Days91Plus">More than 90 days overdue.</param>
public sealed record AgingBuckets(Rational PrePayment, Rational Current, Rational Days0To30, Rational Days31To60, Rational Days61To90, Rational Days91Plus)
{
    /// <summary>All buckets zero.</summary>
    public static AgingBuckets Empty { get; } = new(Rational.Zero, Rational.Zero, Rational.Zero, Rational.Zero, Rational.Zero, Rational.Zero);
    /// <summary>Sum of all buckets.</summary>
    public Rational Total => PrePayment + Current + Days0To30 + Days31To60 + Days61To90 + Days91Plus;
    /// <summary>Bucket-wise sum.</summary>
    public AgingBuckets Add(AgingBuckets o) => new(PrePayment + o.PrePayment, Current + o.Current, Days0To30 + o.Days0To30,
        Days31To60 + o.Days31To60, Days61To90 + o.Days61To90, Days91Plus + o.Days91Plus);
}

/// <summary>One owner in one receivable / payable account.</summary>
/// <param name="Account">The account.</param>
/// <param name="Owner">Customer, vendor or employee.</param>
/// <param name="OwnerNumber">The owner's number.</param>
/// <param name="OwnerName">The owner's name.</param>
/// <param name="Address">Billing address.</param>
/// <param name="ShippingAddress">Shipping address (customers).</param>
/// <param name="Active">Whether the owner is active.</param>
/// <param name="Buckets">The amounts.</param>
public sealed record AgingRow(Account Account, OwnerRef Owner, string OwnerNumber, string OwnerName, Address? Address, Address? ShippingAddress, bool Active, AgingBuckets Buckets);

/// <summary>Totals of one account.</summary>
/// <param name="Account">The account.</param>
/// <param name="Buckets">The amounts.</param>
public sealed record AgingAccountTotal(Account Account, AgingBuckets Buckets);

/// <summary>Result of <see cref="BusinessService.GetAging"/>.</summary>
/// <param name="ReportDate">The report date.</param>
/// <param name="Receivable">Receivables or payables.</param>
/// <param name="Rows">One row per account and owner, grouped by account.</param>
/// <param name="AccountTotals">Totals per account (amounts of different accounts may be in different currencies).</param>
/// <param name="Unprocessed">Splits in the accounts that belong to no business document or payment and were skipped.</param>
public sealed record AgingReport(DateOnly ReportDate, bool Receivable, IReadOnlyList<AgingRow> Rows,
    IReadOnlyList<AgingAccountTotal> AccountTotals, IReadOnlyList<Split> Unprocessed);

/// <summary>A transaction linked to a statement row: a payment applied to a document, or a document paid by a payment.</summary>
/// <param name="Date">Date of the linked transaction.</param>
/// <param name="Type">"Invoice", "Bill", "Expense", "Credit Note", "Payment", "Refund", "Link" or "Pre-Payment".</param>
/// <param name="Reference">Document number or payment number.</param>
/// <param name="Amount">The part applied, positive.</param>
/// <param name="TransactionId">The linked transaction.</param>
/// <param name="InvoiceId">The linked document, if any.</param>
public sealed record StatementLink(DateOnly Date, string Type, string Reference, Rational Amount, Guid? TransactionId, Guid? InvoiceId);

/// <summary>One transaction on an owner statement.</summary>
public sealed class StatementRow
{
    /// <summary>The ledger transaction.</summary>
    public required Transaction Transaction { get; init; }
    /// <summary>Posting date.</summary>
    public DateOnly Date { get; init; }
    /// <summary>Due date (documents only).</summary>
    public DateOnly? DueDate { get; init; }
    /// <summary>Document number or payment number.</summary>
    public string Reference { get; init; } = "";
    /// <summary>"Invoice", "Bill", "Expense", "Credit Note", "Payment", "Refund" or "Link".</summary>
    public string Type { get; init; } = "";
    /// <summary>Document notes or payment memo.</summary>
    public string Description { get; init; } = "";
    /// <summary>The document (documents only).</summary>
    public Invoice? Invoice { get; init; }
    /// <summary>Net sale / purchase (documents only; negative for credit notes).</summary>
    public Rational? Sale { get; init; }
    /// <summary>Tax (documents only; negative for credit notes).</summary>
    public Rational? Tax { get; init; }
    /// <summary>Signed effect on the balance: positive increases what is owed.</summary>
    public Rational Amount { get; init; }
    /// <summary>The amount when it increases the balance (invoice, refund), else zero.</summary>
    public Rational Charge { get; init; }
    /// <summary>The amount when it reduces the balance (payment, credit note), else zero.</summary>
    public Rational Credit { get; init; }
    /// <summary>Running balance after this row.</summary>
    public Rational Balance { get; init; }
    /// <summary>Documents: the payments and credit notes applied. Payments: the documents paid, plus a "Pre-Payment" entry for the unapplied rest.</summary>
    public IReadOnlyList<StatementLink> Links { get; init; } = Array.Empty<StatementLink>();
    /// <summary>Documents: what is still open today (zero = "Paid").</summary>
    public Rational? Unpaid { get; init; }
}

/// <summary>Statement of one owner over a period (customer / vendor / employee / job report).</summary>
public sealed class OwnerStatement
{
    /// <summary>The owner the statement is for.</summary>
    public required OwnerRef Owner { get; init; }
    /// <summary>The owner's name.</summary>
    public string OwnerName { get; init; } = "";
    /// <summary>The owner's billing address (the job owner's for a job).</summary>
    public Address? Address { get; init; }
    /// <summary>Company details.</summary>
    public required CompanyInfo Company { get; init; }
    /// <summary>First day of the period.</summary>
    public DateOnly From { get; init; }
    /// <summary>Last day of the period.</summary>
    public DateOnly To { get; init; }
    /// <summary>Currency of the amounts.</summary>
    public required Commodity Currency { get; init; }
    /// <summary>Balance before <see cref="From"/>.</summary>
    public Rational OpeningBalance { get; init; }
    /// <summary>The transactions of the period in date order.</summary>
    public IReadOnlyList<StatementRow> Rows { get; init; } = Array.Empty<StatementRow>();
    /// <summary>Sum of <see cref="StatementRow.Charge"/>.</summary>
    public Rational TotalCharges { get; init; }
    /// <summary>Sum of <see cref="StatementRow.Credit"/>.</summary>
    public Rational TotalCredits { get; init; }
    /// <summary>Balance at <see cref="To"/>: positive = "Total Due", negative = "Total Credit".</summary>
    public Rational ClosingBalance { get; init; }
    /// <summary>Aging of the open amounts as of <see cref="To"/> (by due date).</summary>
    public AgingBuckets Aging { get; init; } = AgingBuckets.Empty;
}

/// <summary>One line of a printable document.</summary>
public sealed class PrintableLine
{
    /// <summary>Line date.</summary>
    public DateOnly Date { get; init; }
    /// <summary>Description.</summary>
    public string Description { get; init; } = "";
    /// <summary>Action.</summary>
    public string Action { get; init; } = "";
    /// <summary>Quantity.</summary>
    public Rational Quantity { get; init; }
    /// <summary>Unit price as entered.</summary>
    public Rational UnitPrice { get; init; }
    /// <summary>Discount as entered (percentage or value).</summary>
    public Rational Discount { get; init; }
    /// <summary>How to read <see cref="Discount"/>.</summary>
    public AmountType DiscountType { get; init; }
    /// <summary>Discount amount, rounded.</summary>
    public Rational DiscountValue { get; init; }
    /// <summary>Whether tax applies.</summary>
    public bool Taxable { get; init; }
    /// <summary>Tax of the line, rounded.</summary>
    public Rational Tax { get; init; }
    /// <summary>Net value of the line, rounded.</summary>
    public Rational Net { get; init; }
    /// <summary>Net plus tax.</summary>
    public Rational Total { get; init; }
}

/// <summary>A tax line of a printable document.</summary>
/// <param name="AccountName">Name of the tax account.</param>
/// <param name="Amount">Tax amount.</param>
public sealed record PrintableTax(string AccountName, Rational Amount);

/// <summary>A payment shown on a printable document.</summary>
/// <param name="Date">Payment date.</param>
/// <param name="Description">"Payment", "Credit Note 000003" (lot link) and the memo.</param>
/// <param name="Amount">Amount applied to the document, positive.</param>
public sealed record PrintablePayment(DateOnly Date, string Description, Rational Amount);

/// <summary>Everything needed to render an invoice, bill, voucher or credit note. Amounts are in document sign.</summary>
public sealed class PrintableInvoice
{
    /// <summary>Company details.</summary>
    public required CompanyInfo Company { get; init; }
    /// <summary>The document.</summary>
    public required Invoice Invoice { get; init; }
    /// <summary>"Invoice", "Bill", "Expense" or "Credit Note".</summary>
    public string Title { get; init; } = "";
    /// <summary>Document type.</summary>
    public InvoiceType Type { get; init; }
    /// <summary>Document number.</summary>
    public string Number { get; init; } = "";
    /// <summary>Number of the customer / vendor / employee.</summary>
    public string OwnerNumber { get; init; } = "";
    /// <summary>Name of the customer / vendor / employee.</summary>
    public string OwnerName { get; init; } = "";
    /// <summary>Billing address.</summary>
    public Address BillingAddress { get; init; } = new();
    /// <summary>Shipping address (customers).</summary>
    public Address? ShippingAddress { get; init; }
    /// <summary>Job number when the document belongs to a job.</summary>
    public string? JobNumber { get; init; }
    /// <summary>Job name when the document belongs to a job.</summary>
    public string? JobName { get; init; }
    /// <summary>Document date.</summary>
    public DateOnly? DateOpened { get; init; }
    /// <summary>Posting date.</summary>
    public DateOnly? DatePosted { get; init; }
    /// <summary>Due date.</summary>
    public DateOnly? DueDate { get; init; }
    /// <summary>Description of the billing terms.</summary>
    public string Terms { get; init; } = "";
    /// <summary>The customer's reference.</summary>
    public string BillingId { get; init; } = "";
    /// <summary>Notes.</summary>
    public string Notes { get; init; } = "";
    /// <summary>The document currency.</summary>
    public required Commodity Currency { get; init; }
    /// <summary>The lines.</summary>
    public IReadOnlyList<PrintableLine> Lines { get; init; } = Array.Empty<PrintableLine>();
    /// <summary>Net total.</summary>
    public Rational Subtotal { get; init; }
    /// <summary>Tax per tax account.</summary>
    public IReadOnlyList<PrintableTax> Taxes { get; init; } = Array.Empty<PrintableTax>();
    /// <summary>Tax total.</summary>
    public Rational TaxTotal { get; init; }
    /// <summary>Grand total.</summary>
    public Rational Total { get; init; }
    /// <summary>Payments and credits applied.</summary>
    public IReadOnlyList<PrintablePayment> Payments { get; init; } = Array.Empty<PrintablePayment>();
    /// <summary>Sum of <see cref="Payments"/>.</summary>
    public Rational AmountPaid { get; init; }
    /// <summary>Total minus payments (the total while unposted).</summary>
    public Rational AmountDue { get; init; }
    /// <summary>Whether the document is posted.</summary>
    public bool IsPosted { get; init; }
    /// <summary>Whether the document is fully paid.</summary>
    public bool IsPaid { get; init; }
}

public sealed partial class BusinessService
{
    // ------------------------------------------------------------------ aging

    private static Rational BalanceAsOf(Lot lot, Book book, DateOnly date)
    {
        var sum = Rational.Zero;
        foreach (var s in lot.GetSplits(book)) if (s.Transaction.PostedDate <= date) sum += s.Amount;
        return sum;
    }

    private AgingBuckets BucketsFor(IEnumerable<Lot> lots, DateOnly reportDate, bool byDueDate, bool negate)
    {
        Rational pre = Rational.Zero, current = Rational.Zero, d30 = Rational.Zero, d60 = Rational.Zero, d90 = Rational.Zero, d91 = Rational.Zero;
        foreach (var lot in lots)
        {
            var balance = BalanceAsOf(lot, Book, reportDate);
            if (negate) balance = balance.Negate();
            if (FindInvoiceForLot(lot) is not { } inv) { pre += balance; continue; }
            // a payment received before its document was posted was an unapplied payment on the report date
            if (inv.DatePosted is not { } posted || posted > reportDate) { pre += balance; continue; }
            var date = byDueDate ? GetDueDate(inv) ?? posted : posted;
            if (date < reportDate.AddDays(-90)) d91 += balance;
            else if (date < reportDate.AddDays(-60)) d90 += balance;
            else if (date < reportDate.AddDays(-30)) d60 += balance;
            else if (date < reportDate) d30 += balance;
            else current += balance;
        }
        return new AgingBuckets(pre, current, d30, d60, d90, d91);
    }

    /// <summary>
    /// Receivable or payable aging: per account and owner, the open amount of every document as of the report date
    /// (sum of its lot's splits dated on or before it) in the bucket given by its due (or posting) date - Current
    /// (not yet due), 0-30, 31-60, 61-90 and 91+ days - plus unapplied payments in Pre-Payment. A payment that was
    /// later applied to a document posted after the report date counts as Pre-Payment, so an account's total always
    /// equals its balance on the report date less the <see cref="AgingReport.Unprocessed"/> splits.
    /// </summary>
    public AgingReport GetAging(AgingOptions? options = null)
    {
        options ??= new AgingOptions();
        var reportDate = options.ReportDate ?? Book.Clock.Today();
        var type = options.Receivable ? AccountType.Receivable : AccountType.Payable;
        var accounts = (options.Accounts ?? Book.Accounts.Where(a => a.Type == type).ToList()).Where(a => a.Type == type).ToList();
        var only = options.Owner is { } o ? EndOwnerOf(o) : null;
        var rows = new List<AgingRow>();
        var totals = new List<AgingAccountTotal>();
        var unprocessed = new List<Split>();

        foreach (var account in accounts)
        {
            var byOwner = new Dictionary<OwnerRef, List<Lot>>();
            foreach (var split in account.Splits)
            {
                if (split.Transaction.PostedDate > reportDate) continue;
                var lot = split.LotId is { } id ? Book.Lots.Find(id) : null;
                var owner = lot is not null && IsBusinessLot(lot) ? GetLotOwner(lot) : null;
                if (lot is null || owner is null || FindOwner(owner) is null)
                {
                    if (!split.Amount.IsZero) unprocessed.Add(split);
                    continue;
                }
                if (!byOwner.TryGetValue(owner, out var list)) byOwner[owner] = list = new List<Lot>();
                if (!list.Contains(lot)) list.Add(lot);
            }
            // owners without any activity still appear when zero balances are requested
            if (options.ShowZeroBalances)
                foreach (var candidate in options.Receivable ? Customers.Select(c => c.Ref) : Vendors.Select(v => v.Ref).Concat(Employees.Select(e => e.Ref)))
                    if (CurrencyOf(candidate).Equiv(account.Commodity)) byOwner.TryAdd(candidate, new List<Lot>());

            var accountRows = new List<AgingRow>();
            foreach (var (ownerRef, lots) in byOwner)
            {
                if (only is not null && ownerRef != only) continue;
                var owner = FindOwner(ownerRef)!;
                if (!owner.Active && !options.IncludeInactive) continue;
                var buckets = BucketsFor(lots, reportDate, options.ByDueDate, negate: !options.Receivable);
                if (buckets.Total.IsZero && !options.ShowZeroBalances) continue;
                accountRows.Add(new AgingRow(account, ownerRef, owner.Number, owner.Name, AddressOf(owner), (owner as Customer)?.ShippingAddress, owner.Active, buckets));
            }
            Comparison<AgingRow> cmp = options.Sort switch
            {
                AgingSort.Total => (a, b) => a.Buckets.Total.CompareTo(b.Buckets.Total),
                AgingSort.OldestBucket => (a, b) =>
                {
                    int c = a.Buckets.Days91Plus.CompareTo(b.Buckets.Days91Plus);
                    if (c == 0) c = a.Buckets.Days61To90.CompareTo(b.Buckets.Days61To90);
                    if (c == 0) c = a.Buckets.Days31To60.CompareTo(b.Buckets.Days31To60);
                    if (c == 0) c = a.Buckets.Days0To30.CompareTo(b.Buckets.Days0To30);
                    return c != 0 ? c : a.Buckets.Current.CompareTo(b.Buckets.Current);
                },
                _ => (a, b) => string.Compare(a.OwnerName, b.OwnerName, StringComparison.CurrentCultureIgnoreCase),
            };
            accountRows.Sort((a, b) =>
            {
                int c = cmp(a, b);
                if (options.Descending) c = -c;
                return c != 0 ? c : string.CompareOrdinal(a.OwnerNumber, b.OwnerNumber);
            });
            rows.AddRange(accountRows);
            if (accountRows.Count > 0)
                totals.Add(new AgingAccountTotal(account, accountRows.Aggregate(AgingBuckets.Empty, (sum, r) => sum.Add(r.Buckets))));
        }
        return new AgingReport(reportDate, options.Receivable, rows, totals, unprocessed);
    }

    private static Address? AddressOf(IOwner? owner) => owner switch
    {
        Customer c => c.Address,
        Vendor v => v.Address,
        Employee e => e.Address,
        _ => null,
    };

    // ------------------------------------------------------------------ statements

    private string RowType(Transaction txn, Rational naturalAmount) => GetTransactionType(txn) switch
    {
        BusinessTransactionType.Invoice => FindInvoiceForTransaction(txn) is { } inv ? TypeString(inv) : "Invoice",
        BusinessTransactionType.Link => "Link",
        _ => naturalAmount.IsPositive ? "Refund" : "Payment",
    };

    /// <summary>
    /// Statement data for one owner: opening balance, one row per transaction in the owner's receivable / payable
    /// accounts with running balance and the linked payments / documents, period totals and an aging summary.
    /// Amounts are positive when they increase what the customer owes (or what is owed to the vendor / employee).
    /// For a job only the job's documents and the payments applied to them are listed.
    /// </summary>
    /// <param name="owner">Customer, vendor, employee or job.</param>
    /// <param name="from">First day of the period.</param>
    /// <param name="to">Last day of the period.</param>
    /// <param name="account">Restrict to one receivable / payable account; default all in the owner's currency.</param>
    public OwnerStatement GetStatement(OwnerRef owner, DateOnly from, DateOnly to, Account? account = null)
    {
        var entity = GetOwner(owner);
        var end = EndOwnerOf(owner);
        var currency = CurrencyOf(end);
        var type = PostAccountTypeFor(end);
        bool negate = end.Type != OwnerType.Customer;
        var accounts = account is not null ? new List<Account> { account }
            : Book.Accounts.Where(a => a.Type == type && a.Commodity is { } c && c.Equiv(currency)).ToList();

        // the owner's lots and their splits
        var lots = new List<Lot>();
        foreach (var a in accounts)
            foreach (var lot in a.LotIds().Select(id => Book.Lots.Find(id)).OfType<Lot>())
            {
                if (!IsBusinessLot(lot) || GetLotOwner(lot) != end) continue;
                if (owner.Type == OwnerType.Job && FindInvoiceForLot(lot)?.Owner != owner) continue;
                lots.Add(lot);
            }
        var splits = lots.SelectMany(l => l.GetSplits(Book)).ToList();
        Rational Natural(Rational v) => negate ? v.Negate() : v;

        var opening = new Rational(0, currency.Fraction);
        foreach (var s in splits.Where(s => s.Transaction.PostedDate < from)) opening += Natural(s.Amount);

        var rows = new List<StatementRow>();
        var balance = opening;
        Rational charges = new(0, currency.Fraction), credits = new(0, currency.Fraction);
        var groups = splits.Where(s => s.Transaction.PostedDate >= from && s.Transaction.PostedDate <= to)
            .GroupBy(s => s.Transaction)
            .OrderBy(g => g.Key.PostedDate).ThenBy(g => g.Key.EffectiveEnteredAt).ThenBy(g => g.Key.Num, StringComparer.Ordinal).ThenBy(g => g.Key.Id);
        foreach (var g in groups)
        {
            var txn = g.Key;
            var amount = g.Aggregate(new Rational(0, currency.Fraction), (sum, s) => sum + Natural(s.Amount));
            balance += amount;
            if (amount.IsPositive) charges += amount; else credits += amount.Negate();
            var kind = GetTransactionType(txn);
            var inv = kind == BusinessTransactionType.Invoice ? PostedInvoiceOf(txn) : null;
            var links = new List<StatementLink>();
            Rational? sale = null, tax = null, unpaid = null;
            if (inv is not null)
            {
                var totals = GetTotals(inv);
                sale = inv.IsCreditNote ? totals.Subtotal.Negate() : totals.Subtotal;
                tax = inv.IsCreditNote ? totals.TaxTotal.Negate() : totals.TaxTotal;
                unpaid = GetAmountDue(inv);
                if (GetPostedLot(inv) is { } lot)
                    foreach (var s in lot.GetSplits(Book).Where(s => !ReferenceEquals(s.Transaction, txn)))
                    {
                        var other = s.Transaction;
                        var applied = Natural(s.Amount);
                        string linkType = RowType(other, applied);
                        string reference = other.Num;
                        Guid? linkedInvoice = null;
                        if (GetTransactionType(other) == BusinessTransactionType.Link)
                        {
                            // name the documents on the other side of the link
                            var partners = other.Splits.Where(x => x.LotId is { } id && id != lot.Id).Select(x => Book.Lots.Find(x.LotId!.Value)).OfType<Lot>().Distinct().ToList();
                            reference = string.Join(", ", partners.Select(p => p.Title));
                            linkedInvoice = partners.Count == 1 ? FindInvoiceForLot(partners[0])?.Id : null;
                        }
                        links.Add(new StatementLink(other.PostedDate, linkType, reference, applied.Abs(), other.Id, linkedInvoice));
                    }
            }
            else if (kind != BusinessTransactionType.Link)
            {
                foreach (var s in g)
                {
                    var lot = Book.Lots.Find(s.LotId!.Value)!;
                    var doc = FindInvoiceForLot(lot);
                    links.Add(doc is not null
                        ? new StatementLink(doc.DatePosted ?? txn.PostedDate, TypeString(doc), doc.Number, s.Amount.Abs(), doc.PostedTransactionId, doc.Id)
                        : new StatementLink(txn.PostedDate, "Pre-Payment", "", s.Amount.Abs(), null, null));
                }
            }
            rows.Add(new StatementRow
            {
                Transaction = txn, Date = txn.PostedDate, DueDate = inv is not null ? txn.DueDate : null,
                Reference = txn.Num, Type = RowType(txn, amount),
                Description = inv is not null ? inv.Notes : g.Select(s => s.Memo).FirstOrDefault(m => m.Length > 0) ?? "",
                Invoice = inv, Sale = sale, Tax = tax, Amount = amount,
                Charge = amount.IsPositive ? amount : new Rational(0, currency.Fraction),
                Credit = amount.IsNegative ? amount.Negate() : new Rational(0, currency.Fraction),
                Balance = balance, Links = links, Unpaid = unpaid,
            });
        }

        return new OwnerStatement
        {
            Owner = owner, OwnerName = entity.Name, Address = AddressOf(FindOwner(end)), Company = Options.GetCompanyInfo(),
            From = from, To = to, Currency = currency, OpeningBalance = opening, Rows = rows,
            TotalCharges = charges, TotalCredits = credits, ClosingBalance = balance,
            Aging = BucketsFor(lots, to, byDueDate: true, negate),
        };
    }

    // ------------------------------------------------------------------ printable document

    /// <summary>The data of a printable invoice / bill / voucher / credit note: company and owner details, dates,
    /// terms, line table, subtotal, taxes, total, payments and amount due.</summary>
    public PrintableInvoice GetPrintableInvoice(Invoice invoice)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        var totals = GetTotals(invoice);
        var end = invoice.Owner is { } o ? FindOwner(EndOwnerOf(o)) : null;
        var job = invoice.Owner is { Type: OwnerType.Job } j ? Jobs.Find(j.Id) : null;
        var currency = CurrencyOf(invoice);
        var payments = new List<PrintablePayment>();
        var paid = new Rational(0, currency.Fraction);
        if (GetPostedLot(invoice) is { } lot)
        {
            bool positive = IsAmountPositive(invoice);
            foreach (var s in lot.GetSplits(Book).Where(s => s.Transaction.Id != invoice.PostedTransactionId))
            {
                var applied = positive ? s.Amount.Negate() : s.Amount;
                string description;
                if (GetTransactionType(s.Transaction) == BusinessTransactionType.Link)
                    description = string.Join(", ", s.Transaction.Splits.Where(x => x.LotId is { } id && id != lot.Id)
                        .Select(x => Book.Lots.Find(x.LotId!.Value)?.Title).Where(t => !string.IsNullOrEmpty(t)).Distinct());
                else description = s.Memo.Length > 0 ? $"{BusinessModule.PaymentAction}: {s.Memo}" : BusinessModule.PaymentAction;
                payments.Add(new PrintablePayment(s.Transaction.PostedDate, description, applied));
                paid += applied;
            }
        }
        return new PrintableInvoice
        {
            Company = Options.GetCompanyInfo(), Invoice = invoice, Title = TypeString(invoice), Type = GetInvoiceType(invoice),
            Number = invoice.Number, OwnerNumber = end?.Number ?? "", OwnerName = end?.Name ?? "",
            BillingAddress = AddressOf(end) ?? new Address(), ShippingAddress = (end as Customer)?.ShippingAddress,
            JobNumber = job?.Number, JobName = job?.Name,
            DateOpened = invoice.DateOpened, DatePosted = invoice.DatePosted, DueDate = GetDueDate(invoice),
            Terms = invoice.TermsId is { } t ? BillTerms.Find(t)?.Description ?? "" : "",
            BillingId = invoice.BillingId, Notes = invoice.Notes, Currency = currency,
            Lines = totals.Lines.Select(l => new PrintableLine
            {
                Date = l.Entry.Date, Description = l.Entry.Description, Action = l.Entry.Action, Quantity = l.Entry.Quantity,
                UnitPrice = l.Entry.Price, Discount = l.Entry.Discount, DiscountType = l.Entry.DiscountType, DiscountValue = l.DiscountRounded,
                Taxable = l.Entry.Taxable && l.Entry.TaxTableId is not null, Tax = l.TaxRounded, Net = l.ValueRounded, Total = l.ValueRounded + l.TaxRounded,
            }).ToList(),
            Subtotal = totals.Subtotal,
            Taxes = totals.Taxes.Select(x => new PrintableTax(Book.FindAccount(x.AccountId)?.Name ?? "", x.Amount)).ToList(),
            TaxTotal = totals.TaxTotal, Total = totals.Total,
            Payments = payments.OrderBy(p => p.Date).ToList(), AmountPaid = paid,
            AmountDue = invoice.IsPosted ? GetAmountDue(invoice) : totals.Total,
            IsPosted = invoice.IsPosted, IsPaid = IsPaid(invoice),
        };
    }
}
