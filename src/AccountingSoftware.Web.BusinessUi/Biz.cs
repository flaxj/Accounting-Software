using System.Globalization;
using AccountingSoftware.Business;
using AccountingSoftware.Core;
using AccountingSoftware.Web.Shared.Services;

namespace AccountingSoftware.Web.BusinessUi;

/// <summary>Life-cycle state of a document as shown in lists.</summary>
public enum DocStatus { Draft, Open, Overdue, Paid }

/// <summary>An entry of an owner pick list (key = "Type:guid").</summary>
public sealed record OwnerOption(string Key, string Label, OwnerType Type, bool Active);

/// <summary>A simple id / name pair for pick lists.</summary>
public sealed record NamedId(Guid Id, string Name);

/// <summary>A row of a document list, copied out of the book inside a read gate.</summary>
public sealed record DocRow(Guid Id, string Number, string Type, OwnerType Family, bool CreditNote, string OwnerKey, string OwnerName,
    DateOnly? Opened, DateOnly? Posted, DateOnly? Due, Rational Total, Rational AmountDue, Commodity Currency, DocStatus Status,
    bool Active, string Notes, string BillingId)
{
    public string StatusText => Status switch { DocStatus.Draft => "Unposted", DocStatus.Open => "Open", DocStatus.Overdue => "Overdue", _ => "Paid" };
    public string StatusKind => Status switch { DocStatus.Draft => "neutral", DocStatus.Open => "info", DocStatus.Overdue => "danger", _ => "success" };
}

/// <summary>Helpers shared by the Business pages. Methods taking a <see cref="Book"/> must be called inside a gate.</summary>
public static class Biz
{
    public const string Prefix = "/business";

    public static string Key(OwnerRef owner) => owner.Type + ":" + owner.Id.ToString("N");

    public static OwnerRef? ParseOwner(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        int colon = key.IndexOf(':');
        if (colon <= 0) return null;
        if (!Enum.TryParse<OwnerType>(key[..colon], ignoreCase: true, out var type)) return null;
        return System.Guid.TryParse(key[(colon + 1)..], out var id) ? new OwnerRef(type, id) : null;
    }

    public static string OwnerUrl(OwnerRef owner) => $"{Prefix}/owner/{owner.Type.ToString().ToLowerInvariant()}/{owner.Id:N}";
    public static string OwnerUrl(string key) => ParseOwner(key) is { } o ? OwnerUrl(o) : Prefix;
    public static string DocUrl(Guid id) => $"{Prefix}/document/{id:N}";
    public static string PrintUrl(Guid id) => $"{Prefix}/document/{id:N}/print";
    public static string NewDocUrl(OwnerRef owner, bool creditNote = false) =>
        $"{Prefix}/document/new?owner={Uri.EscapeDataString(Key(owner))}" + (creditNote ? "&credit=true" : "");
    public static string StatementUrl(OwnerRef owner) => $"{Prefix}/statements?owner={Uri.EscapeDataString(Key(owner))}";

    public static string TypeLabel(OwnerType type) => type switch
    {
        OwnerType.Customer => "Customer", OwnerType.Vendor => "Vendor", OwnerType.Employee => "Employee", OwnerType.Job => "Job", _ => "Owner",
    };

    public static string TypePlural(OwnerType type) => type switch
    {
        OwnerType.Customer => "Customers", OwnerType.Vendor => "Vendors", OwnerType.Employee => "Employees", OwnerType.Job => "Jobs", _ => "Owners",
    };

    public static string ListUrl(OwnerType type) => Prefix + "/" + TypePlural(type).ToLowerInvariant();

    public static string DocListUrl(OwnerType family) => Prefix + family switch
    {
        OwnerType.Vendor => "/bills", OwnerType.Employee => "/vouchers", _ => "/invoices",
    };

    public static string DocNoun(OwnerType family, bool creditNote) => creditNote ? "Credit note" : family switch
    {
        OwnerType.Vendor => "Bill", OwnerType.Employee => "Expense voucher", _ => "Invoice",
    };

    public static string DocPlural(OwnerType family) => family switch
    {
        OwnerType.Vendor => "Bills", OwnerType.Employee => "Expense vouchers", _ => "Invoices",
    };

    /// <summary>Owners for a pick list. Jobs are labelled with their owner.</summary>
    public static List<OwnerOption> OwnerOptions(Book book, IReadOnlyCollection<OwnerType> types, bool activeOnly = true, string? keep = null,
        Func<Job, bool>? jobFilter = null)
    {
        var biz = book.Business();
        var list = new List<OwnerOption>();
        void Add(IOwner o, string label)
        {
            string key = Key(o.Ref);
            if (activeOnly && !o.Active && key != keep) return;
            list.Add(new OwnerOption(key, label + (o.Active ? "" : " (inactive)"), o.Type, o.Active));
        }
        if (types.Contains(OwnerType.Customer)) foreach (var c in biz.Customers) Add(c, Label(c));
        if (types.Contains(OwnerType.Vendor)) foreach (var v in biz.Vendors) Add(v, Label(v));
        if (types.Contains(OwnerType.Employee)) foreach (var e in biz.Employees) Add(e, Label(e));
        if (types.Contains(OwnerType.Job))
            foreach (var j in biz.Jobs)
                if (jobFilter is null || jobFilter(j))
                    Add(j, "Job " + Label(j) + (j.Owner is { } o && biz.FindOwner(o) is { } parent ? " - " + parent.Name : ""));
        return list.OrderBy(o => o.Type).ThenBy(o => o.Label, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static string Label(IOwner owner) => string.IsNullOrWhiteSpace(owner.Number) ? owner.Name : owner.Name + " (" + owner.Number + ")";

    public static OwnerType FamilyOf(BusinessService biz, Invoice invoice) =>
        invoice.Owner is { } o && biz.FindOwner(o) is not null ? biz.EndOwnerOf(o).Type : OwnerType.Customer;

    public static DocStatus StatusOf(BusinessService biz, Invoice invoice, DateOnly today)
    {
        if (!invoice.IsPosted) return DocStatus.Draft;
        if (biz.IsPaid(invoice)) return DocStatus.Paid;
        return biz.GetDueDate(invoice) is { } due && due < today ? DocStatus.Overdue : DocStatus.Open;
    }

    public static DocRow Row(BusinessService biz, Invoice inv, DateOnly today)
    {
        var owner = inv.Owner;
        var status = StatusOf(biz, inv, today);
        Rational total;
        try { total = biz.GetTotals(inv).Total; } catch (AccountingException) { total = Rational.Zero; }
        return new DocRow(inv.Id, inv.Number, biz.TypeString(inv), FamilyOf(biz, inv), inv.IsCreditNote,
            owner is null ? "" : Key(owner), OwnerPath(biz, owner), inv.DateOpened, inv.DatePosted, biz.GetDueDate(inv), total,
            inv.IsPosted ? biz.GetAmountDue(inv) : Rational.Zero, biz.CurrencyOf(inv), status, inv.Active, inv.Notes, inv.BillingId);
    }

    /// <summary>"Customer" or "Customer / Job" for a document owner.</summary>
    public static string OwnerPath(BusinessService biz, OwnerRef? owner)
    {
        if (owner is null || biz.FindOwner(owner) is not { } o) return "(unknown)";
        if (o is Job j && j.Owner is { } parent && biz.FindOwner(parent) is { } p) return p.Name + " / " + j.Name;
        return o.Name;
    }

    public static List<NamedId> TaxTables(Book book, Guid? keep = null)
    {
        var biz = book.Business();
        var list = biz.VisibleTaxTables.Select(t => new NamedId(t.Id, t.Name)).ToList();
        if (keep is { } k && list.All(t => t.Id != k) && biz.TaxTables.Find(k) is { } frozen)
            list.Add(new NamedId(frozen.Id, frozen.Name + " (as posted)"));
        return list;
    }

    public static List<NamedId> Terms(Book book, Guid? keep = null)
    {
        var biz = book.Business();
        var list = biz.VisibleBillTerms.Select(t => new NamedId(t.Id, t.Name)).ToList();
        if (keep is { } k && list.All(t => t.Id != k) && biz.BillTerms.Find(k) is { } frozen)
            list.Add(new NamedId(frozen.Id, frozen.Name + " (as posted)"));
        return list;
    }

    /// <summary>A quantity, price or percentage with up to six decimals and no trailing zeros ("2.5", "1,200").</summary>
    public static string Qty(Rational value, bool group = false)
    {
        string text = Money.Number(value, 6, group);
        if (text.Contains('.')) text = text.TrimEnd('0').TrimEnd('.');
        return text is "-0" or "" ? "0" : text;
    }

    /// <summary>A unit price: at least the currency's decimals, more when the price needs them.</summary>
    public static string Price(Rational value, Commodity? currency)
    {
        int places = Money.Places(currency);
        string full = Qty(value, group: true);
        int dot = full.IndexOf('.');
        int have = dot < 0 ? 0 : full.Length - dot - 1;
        return have >= places ? full : Money.Number(value, places);
    }

    public static string Guid(Guid? id) => id is { } g ? g.ToString("N") : "";
    public static Guid? ParseGuid(string? text) => System.Guid.TryParse(text, out var g) ? g : null;
    public static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);

    public static string AddressText(Address? address) => address is null ? "" : string.Join("\n", address.Lines);

    public static readonly AccountType[] ReceivableTypes = { AccountType.Receivable };
    public static readonly AccountType[] PayableTypes = { AccountType.Payable };

    public static AccountType[] PostTypes(OwnerType endOwner) => endOwner == OwnerType.Customer ? ReceivableTypes : PayableTypes;

    /// <summary>The single receivable / payable account in a currency, when there is exactly one.</summary>
    public static Account? OnlyPostAccount(Book book, AccountType type, Commodity currency)
    {
        var list = book.Accounts.Where(a => a.Type == type && !a.Placeholder && a.Commodity is { } c && c.Equiv(currency)).Take(2).ToList();
        return list.Count == 1 ? list[0] : null;
    }

    public static string Csv(IEnumerable<IEnumerable<string>> rows) =>
        string.Join("\r\n", rows.Select(r => string.Join(",", r.Select(CsvCell)))) + "\r\n";

    private static string CsvCell(string? text)
    {
        text ??= "";
        if (text.Length > 0 && text[0] is '=' or '+' or '-' or '@' && !Rational.TryParse(text, out _)) text = "'" + text;
        return text.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + text.Replace("\"", "\"\"") + "\"" : text;
    }
}

/// <summary>The "Override the locked period" tick of the business dialogs.</summary>
public static class LockOverride
{
    private sealed class None : IDisposable { public void Dispose() { } }

    /// <summary>
    /// Suspends the accounting-period lock for the work of one ticked override (inside Execute) until disposed. The
    /// engine's own override flags only lift the read-only state of transactions; the period lock of the
    /// reconciliation module vetoes the commit unless it is suspended as well. Does nothing when the tick is off or
    /// no period is closed, so an unticked dialog is refused exactly as before.
    /// </summary>
    public static IDisposable Begin(Book book, bool ticked, string reason) =>
        ticked && AccountingSoftware.Reconciliation.PeriodLock.GetLockDate(book) is not null
            ? AccountingSoftware.Reconciliation.PeriodLock.Override(book, reason)
            : new None();
}

/// <summary>Editable copy of an <see cref="Address"/>.</summary>
public sealed class AddressVm
{
    public string Name { get; set; } = "";
    public string Line1 { get; set; } = "";
    public string Line2 { get; set; } = "";
    public string Line3 { get; set; } = "";
    public string Line4 { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Fax { get; set; } = "";
    public string Email { get; set; } = "";

    public static AddressVm From(Address? a) => a is null ? new AddressVm() : new AddressVm
    {
        Name = a.Name, Line1 = a.Line1, Line2 = a.Line2, Line3 = a.Line3, Line4 = a.Line4, Phone = a.Phone, Fax = a.Fax, Email = a.Email,
    };

    public Address ToAddress() => new()
    {
        Name = T(Name), Line1 = T(Line1), Line2 = T(Line2), Line3 = T(Line3), Line4 = T(Line4), Phone = T(Phone), Fax = T(Fax), Email = T(Email),
    };

    public string? EmailError => string.IsNullOrWhiteSpace(Email) || (Email.Contains('@') && !Email.Trim().Contains(' ')) ? null : "Enter a valid e-mail address.";

    private static string T(string? s) => (s ?? "").Trim();
}
