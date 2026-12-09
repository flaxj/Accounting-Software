using AccountingSoftware.Business;
using AccountingSoftware.Core;

namespace AccountingSoftware.Reports;

/// <summary>How much of the linked payments / documents the owner report lists.</summary>
public enum LinkDetail
{
    /// <summary>No link information.</summary>
    None,
    /// <summary>A "Paid" marker on settled documents.</summary>
    Simple,
    /// <summary>The payments of each document and the documents of each payment, with the unpaid remainder.</summary>
    Detailed,
}

/// <summary>Address columns of the aging report.</summary>
public enum AgingAddress
{
    /// <summary>No address.</summary>
    None,
    /// <summary>Billing address.</summary>
    Billing,
    /// <summary>Shipping address (customers).</summary>
    Shipping,
}

/// <summary>Sort key of the customer summary.</summary>
public enum CustomerSummarySort
{
#pragma warning disable CS1591
    Name, Profit, Markup, Sales, Expense,
#pragma warning restore CS1591
}

/// <summary>One line of the customer summary. <see cref="Customer"/> is null on the "No Customer" line.</summary>
public sealed record CustomerSummaryLine(Customer? Customer, string Name, Rational Sales, Rational Expense)
{
    /// <summary>Sales minus expense.</summary>
    public Rational Profit => Sales - Expense;
    /// <summary>Profit / sales as a ratio (0.25 = 25 %); null when there are no sales.</summary>
    public Rational? Markup => Sales.IsZero ? null : (Profit / Sales).Reduce();
}

/// <summary>Customer summary: one line per customer plus totals, in the report currency.</summary>
public sealed record CustomerSummaryData(DateOnly From, DateOnly To, Commodity Currency, IReadOnlyList<CustomerSummaryLine> Lines, CustomerSummaryLine Total);

/// <summary>
/// Business reports: Receivable Aging (<c>receivable-aging</c>), Payable Aging (<c>payable-aging</c>), Customer /
/// Vendor / Employee / Job Report (<c>customer-report</c>, <c>vendor-report</c>, <c>employee-report</c>,
/// <c>job-report</c>), Customer Summary (<c>customer-summary</c>) and Printable Invoice (<c>printable-invoice</c>).
/// </summary>
public static class BusinessReports
{
#pragma warning disable CS1591
    public const string ReceivableAgingId = "receivable-aging", PayableAgingId = "payable-aging";
    public const string CustomerReportId = "customer-report", VendorReportId = "vendor-report", EmployeeReportId = "employee-report", JobReportId = "job-report";
    public const string CustomerSummaryId = "customer-summary", InvoiceId = "printable-invoice";
#pragma warning restore CS1591
    /// <summary>Entity kind of owner options: the id of a customer, vendor, employee or job.</summary>
    public const string OwnerEntityKind = "business.owner";

    // ------------------------------------------------------------------ aging

    internal static ReportDefinition Aging(bool receivable) => new()
    {
        Id = receivable ? ReceivableAgingId : PayableAgingId, Name = receivable ? "Receivable Aging" : "Payable Aging", Category = ReportCategories.Business,
        Description = receivable ? "What customers owe, by how long it has been due." : "What is owed to vendors and employees, by how long it has been due.",
        Options = b =>
        {
            b.Date("date", "To", "General", RelativeDate.Today);
            b.Flag("byDueDate", "Age by due date (otherwise by post date)", "General", true);
            b.Accounts("accounts", "Accounts", "Accounts", false, receivable ? AccountType.Receivable : AccountType.Payable);
            b.Choice("sort", "Sort By", "General", AgingSort.Name);
            b.Flag("descending", "Sort descending", "General", false);
            b.Flag("showZeroBalances", "Show zero balance items", "General", false);
            b.Flag("includeInactive", "Include inactive owners", "General", false);
            b.Choice("address", "Address", "Display", AgingAddress.None);
        },
        Run = ctx =>
        {
            var (book, o) = (ctx.Book, ctx.Options);
            var date = o.Date(book, "date");
            var report = book.Business().GetAging(new AgingOptions
            {
                Receivable = receivable, ReportDate = date, ByDueDate = o.Flag("byDueDate"), ShowZeroBalances = o.Flag("showZeroBalances"),
                IncludeInactive = o.Flag("includeInactive"), Accounts = o.Accounts(book, "accounts"), Sort = o.Choice<AgingSort>("sort"), Descending = o.Flag("descending"),
            });
            var result = ctx.NewResult(Stmt.Iso(date));
            result.Data = report;
            if (report.Rows.Count == 0) result.Notices.Add("No valid A/Receivable or A/Payable account found, or no open items at the report date.");
            var address = o.Choice<AgingAddress>("address");
            foreach (var group in report.Rows.GroupBy(r => r.Account))
            {
                var com = group.Key.Commodity!;
                var cols = new List<ReportColumn> { new("owner", receivable ? "Customer" : "Vendor / Employee") };
                if (address != AgingAddress.None) cols.Add(new("address", "Address"));
                cols.AddRange(BucketColumns());
                var s = result.AddSection("aging:" + group.Key.Id, group.Key.FullName, cols.ToArray());
                foreach (var row in group)
                {
                    var cells = new List<ReportCell> { ReportCell.Label(row.OwnerName, row.Owner.Id) };
                    if (address != AgingAddress.None)
                        cells.Add(ReportCell.Label(string.Join(", ", ((address == AgingAddress.Shipping ? row.ShippingAddress : row.Address) ?? row.Address)?.Lines ?? Array.Empty<string>())));
                    cells.AddRange(BucketCells(row.Buckets, com));
                    s.Rows.Add(new ReportRow { Cells = cells });
                }
                if (report.AccountTotals.FirstOrDefault(t => ReferenceEquals(t.Account, group.Key)) is { } total)
                {
                    var cells = new List<ReportCell> { ReportCell.Label("Total", null, address != AgingAddress.None ? 2 : 1) };
                    cells.AddRange(BucketCells(total.Buckets, com));
                    s.Rows.Add(new ReportRow { Kind = RowKind.Total, Cells = cells });
                }
            }
            if (report.Unprocessed.Count > 0)
            {
                var s = result.AddSection("unprocessed", "Transactions not processed", new ReportColumn("date", "Date"), new ReportColumn("description", "Description"),
                    new ReportColumn("account", "Account"), new ReportColumn("amount", "Amount", true));
                foreach (var sp in report.Unprocessed)
                    s.Rows.Add(new ReportRow
                    {
                        TransactionId = sp.Transaction.Id, SplitId = sp.Id,
                        Cells = { ReportCell.Day(sp.Transaction.PostedDate), ReportCell.Label(sp.Transaction.Description, sp.Transaction.Id), ReportCell.Label(sp.Account?.FullName), ReportCell.Amount(sp.Amount, sp.Account!.Commodity!) },
                    });
            }
            return result;
        },
    };

    private static IEnumerable<ReportColumn> BucketColumns() => new ReportColumn[]
    {
        new("prepayment", "Pre-Payment", true), new("current", "Current", true), new("0-30", "0-30 days", true), new("31-60", "31-60 days", true),
        new("61-90", "61-90 days", true), new("91+", "91+ days", true), new("total", "Total", true),
    };

    private static IEnumerable<ReportCell> BucketCells(AgingBuckets b, Commodity com) =>
        new[] { b.PrePayment, b.Current, b.Days0To30, b.Days31To60, b.Days61To90, b.Days91Plus, b.Total }.Select(v => ReportCell.Amount(v, com));

    // ------------------------------------------------------------------ owner report

    /// <summary>Finds a customer, vendor, employee or job by id; null when unknown.</summary>
    public static IOwner? FindOwner(Book book, Guid id)
    {
        var biz = book.Business();
        return (IOwner?)biz.Customers.Find(id) ?? (IOwner?)biz.Vendors.Find(id) ?? (IOwner?)biz.Employees.Find(id) ?? biz.Jobs.Find(id);
    }

    internal static ReportDefinition OwnerReport(string id, string name, OwnerType type) => new()
    {
        Id = id, Name = name, Category = ReportCategories.Business,
        Description = "Statement of one " + type.ToString().ToLowerInvariant() + ": documents, payments, running balance and aging.",
        Options = b =>
        {
            b.Entity("owner", type.ToString(), "General", OwnerEntityKind);
            b.Account("account", "Account", "General", AccountType.Receivable, AccountType.Payable);
            b.Date("from", "From", "General", RelativeDate.StartAccountingPeriod);
            b.Date("to", "To", "General", RelativeDate.Today);
            foreach (var (k, label, on) in new[] { ("Date", "Date", true), ("DueDate", "Due Date", true), ("Reference", "Reference", true), ("Type", "Type", true),
                ("Description", "Description", true), ("Sale", "Sale", false), ("Tax", "Tax", false), ("Debits", "Debits", true), ("Credits", "Credits", true), ("Balance", "Balance", true) })
                b.Flag("show" + k, label, "Display", on);
            b.Choice("linkDetail", "Linked details", "Display", LinkDetail.None);
            b.Flag("showAging", "Show aging table", "Display", true);
        },
        Run = ctx =>
        {
            var (book, o) = (ctx.Book, ctx.Options);
            var owner = o.Entity("owner") is { } oid ? FindOwner(book, oid) : null;
            if (owner is null || owner.Type != type) return ctx.Notice($"No valid {type.ToString().ToLowerInvariant()} selected. Choose one in the report options.");
            DateOnly from = o.Date(book, "from"), to = o.Date(book, "to");
            var biz = book.Business();
            var st = biz.GetStatement(new OwnerRef(owner.Type, owner.Id), from, to, o.Account(book, "account"));
            var rc = st.Currency;
            var result = ctx.NewResult($"{st.OwnerName}: {Stmt.Iso(from)} to {Stmt.Iso(to)}");
            result.Currency = rc;
            result.Data = st;
            if (st.Address is { } addr && addr.Lines.Count > 0) result.AddSection("address").Text.AddRange(addr.Lines);
            var link = o.Choice<LinkDetail>("linkDetail");
            var defs = new List<(string Key, string Heading, bool Numeric, Func<StatementRow, ReportCell> Cell)>
            {
                ("Date", "Date", false, r => ReportCell.Day(r.Date)), ("DueDate", "Due Date", false, r => ReportCell.Day(r.DueDate)),
                ("Reference", "Reference", false, r => ReportCell.Label(r.Reference, r.Invoice?.Id)), ("Type", "Type", false, r => ReportCell.Label(r.Type)),
                ("Description", "Description", false, r => ReportCell.Label(r.Description, r.Transaction.Id)),
                ("Sale", "Sale", true, r => ReportCell.AmountOrBlank(r.Sale, rc)), ("Tax", "Tax", true, r => ReportCell.AmountOrBlank(r.Tax, rc)),
                ("Debits", "Debits", true, r => r.Charge.IsZero ? ReportCell.Blank : ReportCell.Amount(r.Charge, rc)),
                ("Credits", "Credits", true, r => r.Credit.IsZero ? ReportCell.Blank : ReportCell.Amount(r.Credit, rc)),
                ("Balance", "Balance", true, r => ReportCell.Amount(r.Balance, rc)),
            }.Where(d => o.Flag("show" + d.Key)).ToList();
            var cols = defs.Select(d => new ReportColumn(d.Key.ToLowerInvariant(), d.Heading, d.Numeric)).ToList();
            if (link != LinkDetail.None) cols.Add(new ReportColumn("links", link == LinkDetail.Simple ? "Status" : "Linked transactions"));
            var s = result.AddSection("statement", null, cols.ToArray());
            int textCols = Math.Max(1, defs.Count(d => !d.Numeric)), numCols = defs.Count(d => d.Numeric);
            ReportRow Summary(RowKind kind, string label, Rational? debit, Rational? credit, Rational? balance)
            {
                var cells = new List<ReportCell> { ReportCell.Label(label, null, textCols) };
                foreach (var d in defs.Where(d => d.Numeric))
                    cells.Add(d.Key switch { "Debits" => ReportCell.AmountOrBlank(debit, rc), "Credits" => ReportCell.AmountOrBlank(credit, rc), "Balance" => ReportCell.AmountOrBlank(balance, rc), _ => ReportCell.Blank });
                var row = new ReportRow { Kind = kind, Cells = cells };
                s.Rows.Add(row);
                return row;
            }
            Summary(RowKind.Header, "Balance", null, null, st.OpeningBalance);
            foreach (var r in st.Rows)
            {
                var cells = defs.Select(d => d.Cell(r)).ToList();
                if (link == LinkDetail.Simple) cells.Add(ReportCell.Label(r.Invoice is not null && r.Unpaid is { IsZero: true } ? "Paid" : ""));
                else if (link == LinkDetail.Detailed)
                {
                    var parts = r.Links.Select(l => $"{Stmt.Iso(l.Date)} {l.Type} {l.Reference} {ReportFormat.Default.Amount(l.Amount, rc)}".Replace("  ", " ")).ToList();
                    if (r.Unpaid is { IsZero: false } unpaid) parts.Add("UNPAID " + ReportFormat.Default.Amount(unpaid, rc));
                    cells.Add(ReportCell.Label(string.Join("; ", parts)));
                }
                s.Rows.Add(new ReportRow { Cells = cells, TransactionId = r.Transaction.Id });
            }
            Summary(RowKind.Subtotal, "Period Totals", st.TotalCharges, st.TotalCredits, null);
            Summary(RowKind.Total, st.ClosingBalance.IsNegative ? "Total Credit" : "Total Due", null, null, st.ClosingBalance);
            if (o.Flag("showAging"))
            {
                var aging = result.AddSection("aging", "Aging", BucketColumns().ToArray());
                aging.Rows.Add(new ReportRow { Cells = BucketCells(st.Aging, rc).ToList() });
            }
            return result;
        },
    };

    // ------------------------------------------------------------------ customer summary

    internal static ReportDefinition CustomerSummary => new()
    {
        Id = CustomerSummaryId, Name = "Customer Summary", Category = ReportCategories.Business,
        Description = "Sales, expenses, profit and markup per customer.",
        Options = b =>
        {
            b.Date("from", "From", "General", RelativeDate.StartAccountingPeriod);
            b.Date("to", "To", "General", RelativeDate.Today);
            b.Accounts("incomeAccounts", "Income Accounts", "Accounts", false, AccountType.Income);
            b.Accounts("expenseAccounts", "Expense Accounts", "Accounts", false, AccountType.Expense);
            b.Commodity("currency", "Report's currency", "General");
            b.Choice("sort", "Sort Column", "Display", CustomerSummarySort.Name);
            b.Flag("descending", "Sort descending", "Display", false);
            b.Flag("showZeroRows", "Show Lines with All Zeros", "Display", false);
            b.Flag("showInactive", "Show Inactive Customers", "Display", false);
            b.Flag("showNoCustomer", "Show the \"No Customer\" line", "Display", true);
        },
        Run = ctx =>
        {
            var (book, o) = (ctx.Book, ctx.Options);
            DateOnly from = o.Date(book, "from"), to = o.Date(book, "to");
            var rc = o.Commodity(book, "currency");
            var data = SummarizeCustomers(book, from, to, o.Accounts(book, "incomeAccounts"), o.Accounts(book, "expenseAccounts"), rc,
                o.Choice<CustomerSummarySort>("sort"), o.Flag("descending"), o.Flag("showZeroRows"), o.Flag("showInactive"), o.Flag("showNoCustomer"));
            var result = ctx.NewResult($"{Stmt.Iso(from)} to {Stmt.Iso(to)}");
            result.Currency = rc;
            result.Data = data;
            var s = result.AddSection("customers", null, new ReportColumn("customer", "Customer"), new ReportColumn("profit", "Profit", true),
                new ReportColumn("markup", "Markup", true), new ReportColumn("sales", "Sales", true), new ReportColumn("expense", "Expense", true));
            void Add(CustomerSummaryLine l, RowKind kind) => s.Rows.Add(new ReportRow
            {
                Kind = kind,
                Cells = { ReportCell.Label(l.Name, l.Customer?.Id), ReportCell.Amount(l.Profit, rc), ReportCell.Percent(l.Markup), ReportCell.Amount(l.Sales, rc), ReportCell.Amount(l.Expense, rc) },
            });
            foreach (var l in data.Lines) Add(l, RowKind.Data);
            Add(data.Total, RowKind.Total);
            return result;
        },
    };

    /// <summary>
    /// Customer summary. Sales are the credits to the income accounts, expense the debits to the expense accounts,
    /// of each customer's posted documents in the period (jobs count for their customer). Everything else in those
    /// accounts is the "No Customer" line. Amounts are converted at the transaction date (nearest price).
    /// </summary>
    public static CustomerSummaryData SummarizeCustomers(Book book, DateOnly from, DateOnly to, IReadOnlyCollection<Account>? incomeAccounts = null,
        IReadOnlyCollection<Account>? expenseAccounts = null, Commodity? currency = null, CustomerSummarySort sort = CustomerSummarySort.Name,
        bool descending = false, bool showZeroRows = false, bool showInactive = false, bool showNoCustomer = true)
    {
        var rc = currency ?? book.DefaultCurrency;
        var income = new HashSet<Account>(incomeAccounts ?? Balances.OfTypes(book, AccountType.Income));
        var expense = new HashSet<Account>(expenseAccounts ?? Balances.OfTypes(book, AccountType.Expense));
        var ex = new ExchangeRates(book, ExchangeSource.PriceDbNearest, rc, to);
        var biz = book.Business();
        var zero = new Rational(0, rc.Fraction);
        var sales = new Dictionary<Guid, Rational>(); var costs = new Dictionary<Guid, Rational>();
        Rational otherSales = zero, otherCosts = zero;
        foreach (var a in income.Concat(expense).Distinct())
            foreach (var sp in a.Splits)
            {
                var t = sp.Transaction;
                if (t.PostedDate > to) break;
                if (t.PostedDate < from || t.IsClosing) continue;
                bool isIncome = income.Contains(a);
                var amount = ex.Convert(isIncome ? -sp.Amount : sp.Amount, a.Commodity!, rc, t.PostedDate);
                Guid? owner = t.Slots.Get<string>(WellKnownSlots.BusinessTransactionType) == "invoice" ? t.Slots.Get<Guid?>(WellKnownSlots.BusinessOwnerId) : null;
                if (owner is { } id && biz.Customers.Find(id) is not null)
                {
                    var map = isIncome ? sales : costs;
                    map[id] = (map.TryGetValue(id, out var v) ? v : zero) + amount;
                }
                else if (isIncome) otherSales += amount; else otherCosts += amount;
            }
        var lines = new List<CustomerSummaryLine>();
        foreach (var c in biz.Customers)
        {
            if (!c.Active && !showInactive) continue;
            var line = new CustomerSummaryLine(c, c.Name, sales.TryGetValue(c.Id, out var s) ? s : zero, costs.TryGetValue(c.Id, out var e) ? e : zero);
            if (!showZeroRows && line.Sales.IsZero && line.Expense.IsZero) continue;
            lines.Add(line);
        }
        Comparison<CustomerSummaryLine> cmp = sort switch
        {
            CustomerSummarySort.Profit => (x, y) => x.Profit.CompareTo(y.Profit),
            CustomerSummarySort.Markup => (x, y) => (x.Markup ?? Rational.Zero).CompareTo(y.Markup ?? Rational.Zero),
            CustomerSummarySort.Sales => (x, y) => x.Sales.CompareTo(y.Sales),
            CustomerSummarySort.Expense => (x, y) => x.Expense.CompareTo(y.Expense),
            _ => (x, y) => string.Compare(x.Name, y.Name, StringComparison.CurrentCultureIgnoreCase),
        };
        lines.Sort((x, y) => (descending ? cmp(y, x) : cmp(x, y)) is var r && r != 0 ? r : string.Compare(x.Name, y.Name, StringComparison.CurrentCultureIgnoreCase));
        // inactive customers that are hidden still count in the totals through the "No Customer" line
        var shown = new HashSet<Guid>(lines.Select(l => l.Customer!.Id));
        foreach (var (id, v) in sales) if (!shown.Contains(id)) otherSales += v;
        foreach (var (id, v) in costs) if (!shown.Contains(id)) otherCosts += v;
        if (showNoCustomer && (showZeroRows || !otherSales.IsZero || !otherCosts.IsZero)) lines.Add(new CustomerSummaryLine(null, "No Customer", otherSales, otherCosts));
        var total = new CustomerSummaryLine(null, "Total", lines.Aggregate(zero, (x, l) => x + l.Sales), lines.Aggregate(zero, (x, l) => x + l.Expense));
        return new CustomerSummaryData(from, to, rc, lines, total);
    }

    // ------------------------------------------------------------------ printable invoice

    internal static ReportDefinition PrintableInvoiceReport => new()
    {
        Id = InvoiceId, Name = "Printable Invoice", Category = ReportCategories.Business,
        Description = "One invoice, bill, voucher or credit note laid out for printing.",
        Options = b =>
        {
            b.Entity("invoice", "Invoice Number", "General", BusinessModule.InvoiceDiscriminator);
            foreach (var (k, label, on) in new[] { ("Date", "Date", true), ("Description", "Description", true), ("Action", "Action", true), ("Quantity", "Quantity", true),
                ("Price", "Price", true), ("Discount", "Discount", true), ("Taxable", "Taxable", true), ("TaxAmount", "Tax Amount", false), ("Total", "Total", true) })
                b.Flag("show" + k, label, "Display Columns", on);
            b.Flag("showPayments", "Payments", "Display", true);
            b.Flag("showNotes", "Invoice Notes", "Display", true);
            b.Flag("showTerms", "Billing Terms", "Display", true);
            b.Flag("showBillingId", "Billing ID", "Display", true);
            b.Flag("showJob", "Job Details", "Display", true);
            b.Text("extraNotes", "Extra Notes", "Display", "Thank you for your patronage!");
        },
        Run = ctx =>
        {
            var (book, o) = (ctx.Book, ctx.Options);
            var biz = book.Business();
            var invoice = o.Entity("invoice") is { } id ? biz.Invoices.Find(id) : null;
            if (invoice is null) return ctx.Notice("No valid invoice selected. Choose an invoice in the report options.");
            var doc = biz.GetPrintableInvoice(invoice);
            var rc = doc.Currency;
            var result = ctx.NewResult();
            result.Title = $"{doc.Title} {doc.Number}".Trim();
            result.Currency = rc;
            result.Data = doc;
            result.Header = (result.Header ?? new ReportHeader("", "", "", "")) with { Company = doc.Company.Name };
            var top = new ReportSection { Id = "parties", LayoutColumns = 2 };
            var company = new ReportSection { Id = "company", Title = doc.Company.Name };
            company.Text.AddRange(doc.Company.Address.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            foreach (var extra in new[] { doc.Company.Phone, doc.Company.Email, doc.Company.Website, doc.Company.Id }) if (extra.Length > 0) company.Text.Add(extra);
            var billTo = new ReportSection { Id = "owner", Title = doc.OwnerName };
            billTo.Text.AddRange(doc.BillingAddress.Lines.Where(l => l != doc.OwnerName));
            top.Children.Add(company); top.Children.Add(billTo);
            result.Sections.Add(top);
            var details = result.AddSection("details", null, new ReportColumn("label", ""), new ReportColumn("value", ""));
            void Detail(string label, ReportCell cell) => details.Rows.Add(new ReportRow { Cells = { ReportCell.Label(label), cell } });
            if (doc.DatePosted is not null) Detail("Date", ReportCell.Day(doc.DatePosted)); else Detail("Date", ReportCell.Day(doc.DateOpened));
            if (doc.DueDate is not null) Detail("Due Date", ReportCell.Day(doc.DueDate));
            if (o.Flag("showTerms") && doc.Terms.Length > 0) Detail("Terms", ReportCell.Label(doc.Terms));
            if (o.Flag("showBillingId") && doc.BillingId.Length > 0) Detail("Reference", ReportCell.Label(doc.BillingId));
            if (o.Flag("showJob") && doc.JobName is { Length: > 0 }) Detail("Job", ReportCell.Label($"{doc.JobNumber} {doc.JobName}".Trim()));
            if (!doc.IsPosted) result.Notices.Add("This document has not been posted.");

            var defs = new List<(string Key, string Heading, bool Numeric, Func<PrintableLine, ReportCell> Cell)>
            {
                ("Date", "Date", false, l => ReportCell.Day(l.Date)), ("Description", "Description", false, l => ReportCell.Label(l.Description)),
                ("Action", "Action", false, l => ReportCell.Label(l.Action)), ("Quantity", "Quantity", true, l => ReportCell.Number(l.Quantity.Reduce())),
                ("Price", "Unit Price", true, l => ReportCell.Number(l.UnitPrice.Reduce(), Math.Max(2, Monetary.DecimalPlaces(rc)))),
                ("Discount", "Discount", true, l => l.Discount.IsZero ? ReportCell.Blank : l.DiscountType == AmountType.Percent ? ReportCell.Percent(l.Discount / 100) : ReportCell.Amount(l.Discount, rc)),
                ("Taxable", "Taxable", false, l => ReportCell.Label(l.Taxable ? "T" : "")), ("TaxAmount", "Tax Amount", true, l => ReportCell.Amount(l.Tax, rc)),
                ("Total", "Total", true, l => ReportCell.Amount(l.Total, rc)),
            }.Where(d => o.Flag("show" + d.Key)).ToList();
            var lines = result.AddSection("lines", null, defs.Select(d => new ReportColumn(d.Key.ToLowerInvariant(), d.Heading, d.Numeric)).ToArray());
            foreach (var l in doc.Lines) lines.Rows.Add(new ReportRow { Cells = defs.Select(d => d.Cell(l)).ToList() });
            int span = Math.Max(1, defs.Count - 1);
            void Sum(RowKind kind, string label, Rational amount) => lines.Rows.Add(new ReportRow { Kind = kind, Cells = { ReportCell.Label(label, null, span), ReportCell.Amount(amount, rc) } });
            Sum(RowKind.Subtotal, "Net Price", doc.Subtotal);
            foreach (var t in doc.Taxes) Sum(RowKind.Data, t.AccountName, t.Amount);
            if (doc.Taxes.Count != 1) Sum(RowKind.Data, "Tax", doc.TaxTotal);
            Sum(RowKind.Total, "Total Price", doc.Total);
            if (o.Flag("showPayments") && doc.Payments.Count > 0)
            {
                foreach (var p in doc.Payments) lines.Rows.Add(new ReportRow { Cells = { ReportCell.Label($"{Stmt.Iso(p.Date)} {p.Description}".Trim(), null, span), ReportCell.Amount(p.Amount, rc) } });
                Sum(RowKind.Total, "Amount Due", doc.AmountDue);
            }
            else if (doc.IsPosted) Sum(RowKind.Total, "Amount Due", doc.AmountDue);
            var notes = new List<string>();
            if (o.Flag("showNotes") && doc.Notes.Length > 0) notes.AddRange(doc.Notes.Split('\n'));
            if (o.Text("extraNotes").Length > 0) notes.Add(o.Text("extraNotes"));
            if (notes.Count > 0) result.AddSection("notes").Text.AddRange(notes);
            return result;
        },
    };
}
