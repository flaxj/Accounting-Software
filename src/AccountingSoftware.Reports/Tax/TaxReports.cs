using System.Globalization;
using System.Text;
using AccountingSoftware.Core;

namespace AccountingSoftware.Reports;

/// <summary>Which name a tax code prints as the payer.</summary>
public enum PayerNameSource
{
    /// <summary>No payer.</summary>
    None,
    /// <summary>The account's own name.</summary>
    Current,
    /// <summary>The parent account's name.</summary>
    Parent,
}

/// <summary>Tax category group of an account type.</summary>
public enum TaxCategoryGroup
{
#pragma warning disable CS1591
    None, Income, Expense, Asset, LiabilityEquity,
#pragma warning restore CS1591
}

/// <summary>
/// One tax code of the tax table. <paramref name="Format"/> is the TXF record format 0-6 (1, 3, 4 and 6 are
/// exported). <paramref name="Lines"/> are (first tax year, line label) pairs in descending year order.
/// </summary>
public sealed record TaxCode(string EntityType, TaxCategoryGroup Group, string Code, string Form, string Description, int Format = 1,
    PayerNameSource Payer = PayerNameSource.None, bool Multiple = false, string CategoryKey = "",
    IReadOnlyList<(int FirstYear, string Line)>? Lines = null, int? LastYear = null, bool BeginningBalanceOnly = false)
{
    /// <summary>The form line label for a tax year ("" when unknown).</summary>
    public string LineFor(int taxYear) => Lines?.Where(l => l.FirstYear <= taxYear).Select(l => l.Line).FirstOrDefault() ?? "";
}

/// <summary>
/// The tax code table: category group -> entity type -> code. Ships a starter set of common US codes; the host
/// registers further codes (or a whole locale table) with <see cref="Register"/>.
/// </summary>
public sealed class TaxCodeTable
{
    /// <summary>The "Tax Report Only - No TXF Export" code, present in every group.</summary>
    public const string ReportOnlyCode = "N000";
    /// <summary>Entity type used when the book has none.</summary>
    public const string DefaultEntityType = "F1040";

    private readonly Dictionary<(string, TaxCategoryGroup, string), TaxCode> _codes = new();

    /// <summary>Entity types with their descriptions. "Other" has no income tax options and no export.</summary>
    public static IReadOnlyDictionary<string, string> EntityTypes { get; } = new Dictionary<string, string>
    {
        ["F1040"] = "Individual, Joint, etc.", ["F1065"] = "Partnership", ["F1120"] = "Corporation", ["F1120S"] = "S Corporation", ["Other"] = "None",
    };

    /// <summary>The shared table used by the tax report.</summary>
    public static TaxCodeTable Default { get; } = CreateStarter();

    /// <summary>Adds or replaces a code.</summary>
    public TaxCodeTable Register(TaxCode code)
    {
        ArgumentNullException.ThrowIfNull(code);
        if (string.IsNullOrWhiteSpace(code.Code)) throw new AccountingException(ErrorCode.InvalidArgument, "A tax code needs a code.");
        _codes[(code.EntityType, code.Group, code.Code)] = code;
        return this;
    }

    /// <summary>Finds a code; an empty entity type is looked up as F1040.</summary>
    public TaxCode? Find(string? entityType, TaxCategoryGroup group, string code) =>
        _codes.TryGetValue((string.IsNullOrEmpty(entityType) ? DefaultEntityType : entityType, group, code), out var c) ? c : null;

    /// <summary>The codes selectable for an entity type and group, by code.</summary>
    public IReadOnlyList<TaxCode> For(string? entityType, TaxCategoryGroup group) =>
        _codes.Values.Where(c => c.EntityType == (string.IsNullOrEmpty(entityType) ? DefaultEntityType : entityType) && c.Group == group).OrderBy(c => c.Code, StringComparer.Ordinal).ToList();

    /// <summary>The category group of an account type.</summary>
    public static TaxCategoryGroup GroupOf(AccountType type) => type switch
    {
        AccountType.Income => TaxCategoryGroup.Income,
        AccountType.Expense => TaxCategoryGroup.Expense,
        AccountType.Bank or AccountType.Cash or AccountType.Asset or AccountType.Stock or AccountType.Mutual or AccountType.Receivable => TaxCategoryGroup.Asset,
        AccountType.Credit or AccountType.Liability or AccountType.Equity or AccountType.Payable => TaxCategoryGroup.LiabilityEquity,
        _ => TaxCategoryGroup.None,
    };

    private static TaxCodeTable CreateStarter()
    {
        var t = new TaxCodeTable();
        const TaxCategoryGroup I = TaxCategoryGroup.Income, E = TaxCategoryGroup.Expense, A = TaxCategoryGroup.Asset, L = TaxCategoryGroup.LiabilityEquity;
        foreach (var entity in EntityTypes.Keys.Where(k => k != "Other"))
            foreach (var g in new[] { I, E, A, L })
                t.Register(new TaxCode(entity, g, ReportOnlyCode, "", "Tax Report Only - No TXF Export", 0));
        const string F = "F1040";
        // income
        t.Register(new TaxCode(F, I, "N256", "F1040", "Not reported on a form", 1, CategoryKey: "Other Inc"));
        t.Register(new TaxCode(F, I, "N460", "W-2", "Salary or wages, self", 1, PayerNameSource.Parent, true, "Salary"));
        t.Register(new TaxCode(F, I, "N506", "W-2", "Salary or wages, spouse", 1, PayerNameSource.Parent, true, "Salary Spouse"));
        t.Register(new TaxCode(F, I, "N286", "Sched B", "Dividend income, Ordinary", 3, PayerNameSource.Current, false, "Div Income"));
        t.Register(new TaxCode(F, I, "N287", "Sched B", "Interest income", 3, PayerNameSource.Current, false, "Int Inc"));
        t.Register(new TaxCode(F, I, "N488", "Sched B", "Div. income, cap gain distrib.", 3, PayerNameSource.Current, false, "Cap Gain Dist"));
        t.Register(new TaxCode(F, I, "N489", "Sched B", "Div. income, non-taxable", 3, PayerNameSource.Current, false, "Non-Tax Div"));
        t.Register(new TaxCode(F, I, "N321", "Sched D", "Short Term gain/loss - security", 4, CategoryKey: "ST Gain"));
        t.Register(new TaxCode(F, I, "N323", "Sched D", "Long Term gain/loss - security", 4, CategoryKey: "LT Gain"));
        t.Register(new TaxCode(F, I, "N293", "Sched C", "Gross receipts or sales", 1, Multiple: true, CategoryKey: "Gross Sales"));
        t.Register(new TaxCode(F, I, "N342", "Sched E", "Rents received", 1, Multiple: true, CategoryKey: "Rent Income"));
        // expense
        t.Register(new TaxCode(F, E, "N256", "F1040", "Not reported on a form", 1));
        t.Register(new TaxCode(F, E, "N521", "F1040", "Federal estimated tax, quarterly", 6, CategoryKey: "Fed Estimated"));
        t.Register(new TaxCode(F, E, "N522", "Sched A", "State estimated tax, quarterly", 6, CategoryKey: "State Estimated"));
        t.Register(new TaxCode(F, E, "N273", "Sched A", "Medicine and drugs", 1, CategoryKey: "Medical"));
        t.Register(new TaxCode(F, E, "N275", "Sched A", "State income taxes", 1, CategoryKey: "State Tax"));
        t.Register(new TaxCode(F, E, "N276", "Sched A", "Real estate taxes", 1, CategoryKey: "Property Tax"));
        t.Register(new TaxCode(F, E, "N280", "Sched A", "Cash charity contributions", 1, CategoryKey: "Charity"));
        t.Register(new TaxCode(F, E, "N283", "Sched A", "Home mortgage interest (1098)", 1, CategoryKey: "Mort Int"));
        t.Register(new TaxCode(F, E, "N461", "W-2", "Federal tax withheld, self", 1, PayerNameSource.Parent, true, "Tax Fed"));
        t.Register(new TaxCode(F, E, "N464", "W-2", "State tax withheld, self", 1, PayerNameSource.Parent, true, "Tax State"));
        // assets and liabilities
        t.Register(new TaxCode(F, A, "N440", "F8606", "IRA basis at beg of year", 1, BeginningBalanceOnly: true));
        foreach (var entity in new[] { "F1065", "F1120", "F1120S" })
        {
            t.Register(new TaxCode(entity, I, "N1616", entity, "Gross receipts or sales", 1));
            t.Register(new TaxCode(entity, E, "N1617", entity, "Returns and allowances", 1));
        }
        return t;
    }
}

/// <summary>
/// Tax information of a book and its accounts. The account's tax-related flag is the kernel's
/// <see cref="Account.TaxRelated"/>; the code lives in the <see cref="WellKnownSlots.TaxCode"/> account slot and the
/// payer name source and copy number in <c>reports.tax.*</c> account slots; the book's tax name and entity type in
/// <c>reports.tax.name</c> / <c>reports.tax.entityType</c> book slots. Everything round-trips in the book file.
/// </summary>
public static class TaxInfo
{
#pragma warning disable CS1591
    public const string PayerSlot = "reports.tax.payerNameSource", CopySlot = "reports.tax.copyNumber", NameSlot = "reports.tax.name", EntityTypeSlot = "reports.tax.entityType";
#pragma warning restore CS1591

    /// <summary>The book's tax-return name.</summary>
    public static string GetTaxName(Book book) => book.Slots.Get<string>(NameSlot) ?? "";
    /// <summary>Sets the book's tax-return name; empty removes it.</summary>
    public static void SetTaxName(Book book, string? name) { if (string.IsNullOrEmpty(name)) book.Slots.Remove(NameSlot); else book.Slots.Set(NameSlot, name); }
    /// <summary>The book's tax entity type code ("" = not specified).</summary>
    public static string GetEntityType(Book book) => book.Slots.Get<string>(EntityTypeSlot) ?? "";
    /// <summary>Sets the book's tax entity type; empty removes it.</summary>
    public static void SetEntityType(Book book, string? type) { if (string.IsNullOrEmpty(type)) book.Slots.Remove(EntityTypeSlot); else book.Slots.Set(EntityTypeSlot, type); }

    /// <summary>The account's tax code ("" when none).</summary>
    public static string GetCode(Account account) => account.Slots.Get<string>(WellKnownSlots.TaxCode) ?? "";
    /// <summary>Sets the account's tax code; empty removes it.</summary>
    public static void SetCode(Account account, string? code) { if (string.IsNullOrEmpty(code)) account.Slots.Remove(WellKnownSlots.TaxCode); else account.Slots.Set(WellKnownSlots.TaxCode, code); }

    /// <summary>The account's own payer name source; null = the tax code's default.</summary>
    public static PayerNameSource? GetPayerNameSource(Account account) =>
        Enum.TryParse<PayerNameSource>(account.Slots.Get<string>(PayerSlot), true, out var p) ? p : null;
    /// <summary>Sets the account's payer name source; null removes the override.</summary>
    public static void SetPayerNameSource(Account account, PayerNameSource? source)
    { if (source is null) account.Slots.Remove(PayerSlot); else account.Slots.Set(PayerSlot, source.Value.ToString().ToLowerInvariant()); }

    /// <summary>The form copy number; absent or below 1 reads as 1.</summary>
    public static int GetCopyNumber(Account account) => account.Slots.TryGet<int>(CopySlot, out var n) && n >= 1 ? n : 1;
    /// <summary>Sets the copy number; 0 or 1 removes the slot.</summary>
    public static void SetCopyNumber(Account account, int copy) { if (copy <= 1) account.Slots.Remove(CopySlot); else account.Slots.Set(CopySlot, copy); }

    /// <summary>Sets flag, code, payer source and copy number in one call.</summary>
    public static void Set(Account account, bool taxRelated, string? code, PayerNameSource? payer = null, int copy = 1)
    {
        account.TaxRelated = taxRelated;
        SetCode(account, code);
        SetPayerNameSource(account, payer);
        SetCopyNumber(account, copy);
    }

    /// <summary>The tax code record of an account, or null (no code, unknown code or account type without a group).</summary>
    public static TaxCode? Resolve(Account account, TaxCodeTable? table = null)
    {
        string code = GetCode(account);
        return code.Length == 0 ? null : (table ?? TaxCodeTable.Default).Find(GetEntityType(account.Book), TaxCodeTable.GroupOf(account.Type), code);
    }

    /// <summary>The payer name of an account for its code: own name, parent name or "".</summary>
    public static string PayerName(Account account, TaxCode? code) => (GetPayerNameSource(account) ?? code?.Payer ?? PayerNameSource.None) switch
    {
        PayerNameSource.Current => account.Name,
        PayerNameSource.Parent => account.Parent is { IsRoot: false } p ? p.Name : account.Name,
        _ => "",
    };

    /// <summary>The account's tax information as shown in the account list; "" when it has none.</summary>
    public static string Describe(Account account, TaxCodeTable? table = null)
    {
        string code = GetCode(account);
        if (code.Length == 0) return account.TaxRelated ? "Tax-related but has no tax code" : "";
        string prefix = account.TaxRelated ? "" : "Not tax-related; ";
        string type = GetEntityType(account.Book);
        if (type.Length == 0) return prefix + "Tax entity type not specified";
        string shown = code.StartsWith('N') ? code[1..] : code;
        var group = TaxCodeTable.GroupOf(account.Type);
        if (group == TaxCategoryGroup.None) return prefix + $"Tax type {type}: invalid code {shown} for account type";
        var record = (table ?? TaxCodeTable.Default).Find(type, group, code);
        if (record is null) return prefix + $"Invalid code {shown} for tax type {type}";
        if (record.Description.Length == 0) return prefix + $"No description: form {record.Form}, code {shown}, tax type {type}";
        if (record.Form.Length == 0) return prefix + record.Description;
        return prefix + record.Form + (record.Multiple ? $"({GetCopyNumber(account)})" : "") + ": " + record.Description;
    }
}

/// <summary>Period selector of the tax report.</summary>
public enum TaxPeriod
{
    /// <summary>Last year until 15 April of the current year, afterwards the From/To dates.</summary>
    Auto,
    /// <summary>Use the From/To dates.</summary>
    FromTo,
    /// <summary>Estimated-tax quarters of this year: 1 Jan-31 Mar, 1 Apr-31 May, 1 Jun-31 Aug, 1 Sep-31 Dec.</summary>
    FirstQuarter, SecondQuarter, ThirdQuarter, FourthQuarter,
    /// <summary>The previous calendar year.</summary>
    LastYear,
    /// <summary>The same four quarters of last year.</summary>
    LastYearFirstQuarter, LastYearSecondQuarter, LastYearThirdQuarter, LastYearFourthQuarter,
}

/// <summary>Which date's price converts foreign amounts in the tax report.</summary>
public enum TaxConversionDate
{
    /// <summary>The price nearest the transaction date.</summary>
    NearestTransactionDate,
    /// <summary>The price nearest the report end date.</summary>
    NearestReportDate,
}

/// <summary>One split of a tax line. <see cref="Amount"/> has the export sign.</summary>
public sealed record TaxDetail(Split Split, DateOnly Date, string Description, string Transfer, Rational Amount);

/// <summary>
/// One account of the tax report. <see cref="Amount"/> has the export sign (income and liabilities positive,
/// expenses and assets negative); <see cref="DisplayAmount"/> is the same figure in the account's natural sign.
/// </summary>
public sealed record TaxLine(Account Account, TaxCode Code, int Copy, string Line, string Payer, int PayerIndex, DateOnly From, DateOnly To,
    Rational Amount, Rational DisplayAmount, IReadOnlyList<TaxDetail> Details);

/// <summary>The tax report's data: the lines in form / copy / line / code / account order.</summary>
public sealed record TaxReportData(DateOnly From, DateOnly To, int TaxYear, string EntityType, string TaxName, Commodity Currency,
    IReadOnlyList<TaxLine> Lines, IReadOnlyList<Account> WithoutCode, DateOnly GeneratedOn, bool MissingPrices);

/// <summary>Tax Schedule Report and TXF export (<c>tax-schedule</c>, export type <c>txf</c>).</summary>
public static class TaxReports
{
    /// <summary>Report id.</summary>
    public const string Id = "tax-schedule";
    /// <summary>Export type of the TXF (V042) file.</summary>
    public const string TxfExport = "txf";
    /// <summary>Application name written in the TXF header.</summary>
    public static string TxfApplicationName { get; set; } = "AccountingSoftware 1.0";

    /// <summary>The period a selector stands for.</summary>
    public static (DateOnly From, DateOnly To) ResolvePeriod(TaxPeriod period, DateOnly today, DateOnly from, DateOnly to)
    {
        if (period == TaxPeriod.Auto) period = today < new DateOnly(today.Year, 4, 16) ? TaxPeriod.LastYear : TaxPeriod.FromTo;
        int y = period >= TaxPeriod.LastYear ? today.Year - 1 : today.Year;
        return period switch
        {
            TaxPeriod.FromTo => (from, to),
            TaxPeriod.FirstQuarter or TaxPeriod.LastYearFirstQuarter => (new(y, 1, 1), new(y, 3, 31)),
            TaxPeriod.SecondQuarter or TaxPeriod.LastYearSecondQuarter => (new(y, 4, 1), new(y, 5, 31)),
            TaxPeriod.ThirdQuarter or TaxPeriod.LastYearThirdQuarter => (new(y, 6, 1), new(y, 8, 31)),
            TaxPeriod.FourthQuarter or TaxPeriod.LastYearFourthQuarter => (new(y, 9, 1), new(y, 12, 31)),
            _ => (new(y, 1, 1), new(y, 12, 31)),
        };
    }

    /// <summary>
    /// Computes the tax lines. <paramref name="accounts"/> null or empty = every account; sub-accounts of the
    /// selected accounts are included. An account takes part when it is tax-related and has a code other than N000.
    /// </summary>
    public static TaxReportData Compute(Book book, DateOnly from, DateOnly to, IReadOnlyCollection<Account>? accounts = null, Commodity? currency = null,
        TaxConversionDate conversion = TaxConversionDate.NearestTransactionDate, bool specialDates = true, TaxCodeTable? table = null)
    {
        table ??= TaxCodeTable.Default;
        var rc = currency ?? book.DefaultCurrency;
        string entity = TaxInfo.GetEntityType(book);
        int year = from.Year;
        var selected = new List<Account>();
        if (accounts is null || accounts.Count == 0) selected.AddRange(Balances.TreeOrder(book));
        else
        {
            var set = new HashSet<Account>();
            foreach (var a in accounts) { set.Add(a); foreach (var d in a.Descendants()) set.Add(d); }
            selected.AddRange(Balances.TreeOrder(book).Where(set.Contains));
        }
        var ex = new ExchangeRates(book, ExchangeSource.PriceDbNearest, rc, to);
        bool missing = false;
        var withoutCode = new List<Account>();
        var raw = new List<(Account Account, TaxCode Code, int Copy, string Line)>();
        foreach (var a in selected)
        {
            if (!a.TaxRelated) continue;
            string code = TaxInfo.GetCode(a);
            if (code.Length == 0 || code == TaxCodeTable.ReportOnlyCode) { if (code.Length == 0) withoutCode.Add(a); continue; }
            var record = table.Find(entity, TaxCodeTable.GroupOf(a.Type), code);
            if (record is null) { withoutCode.Add(a); continue; }
            if (record.LastYear is { } last && year > last) continue;
            raw.Add((a, record, record.Multiple ? TaxInfo.GetCopyNumber(a) : 1, record.LineFor(year)));
        }
        raw.Sort((x, y) =>
        {
            int c = string.CompareOrdinal(x.Code.Form, y.Code.Form);
            if (c == 0) c = x.Copy.CompareTo(y.Copy);
            if (c == 0) c = string.CompareOrdinal(x.Line, y.Line);
            if (c == 0) c = string.CompareOrdinal(x.Code.Code, y.Code.Code);
            return c != 0 ? c : string.Compare(x.Account.FullName, y.Account.FullName, StringComparison.Ordinal);
        });

        Rational Convert(Rational amount, Split? split, Account a, DateOnly date)
        {
            var com = a.Commodity!;
            if (com.Equiv(rc)) return amount;
            if (split is not null && split.Transaction.Currency.Equiv(rc)) return split.Value; // the transaction's own rate
            var when = conversion == TaxConversionDate.NearestTransactionDate ? date : to;
            if (ex.Rate(com, rc, when).IsZero) { missing = true; return new Rational(0, rc.Fraction); }
            return ex.Convert(amount, com, rc, when);
        }

        var lines = new List<TaxLine>();
        string? lastCode = null, lastPayer = null; int payerIndex = 1;
        bool fullYear = from == new DateOnly(from.Year, 1, 1) && to == new DateOnly(from.Year, 12, 31);
        foreach (var (a, code, copy, line) in raw)
        {
            DateOnly f = from, t = to;
            if (specialDates && fullYear && code.Code == "N521") { f = new DateOnly(from.Year, 3, 1); t = new DateOnly(from.Year + 1, 1, 15); }
            bool creditNormal = a.Type is AccountType.Income or AccountType.Credit or AccountType.Liability or AccountType.Equity or AccountType.Payable;
            var details = new List<TaxDetail>();
            Rational total = new(0, rc.Fraction);
            if (code.BeginningBalanceOnly)
                total = Convert(a.GetBalanceAsOf(f.AddDays(-1), BalanceKind.Total), null, a, f.AddDays(-1));
            else
                foreach (var sp in a.Splits)
                {
                    var d = sp.Transaction.PostedDate;
                    if (d > t) break;
                    if (d < f || sp.Transaction.IsClosing) continue;
                    var v = Convert(sp.Amount, sp, a, d);
                    total += v;
                    var others = sp.Transaction.Splits.Where(o => !ReferenceEquals(o, sp)).Select(o => o.Account?.FullName ?? "").Distinct().ToList();
                    string num = book.UseSplitActionForNum ? sp.Transaction.Num : sp.Action;
                    string desc = string.Join(":", new[] { num, sp.Memo }.Where(x => x.Length > 0));
                    details.Add(new TaxDetail(sp, d, sp.Transaction.Description + (desc.Length > 0 ? " (" + desc + ")" : ""), others.Count == 1 ? others[0] : "Multiple transfer accounts", -v));
                }
            string payer = TaxInfo.PayerName(a, code);
            if (code.Code != lastCode) payerIndex = 1;
            else if (payer != lastPayer) payerIndex++;
            (lastCode, lastPayer) = (code.Code, payer);
            lines.Add(new TaxLine(a, code, copy, line, payer, payerIndex, f, t, -total, creditNormal ? -total : total, details));
        }
        return new TaxReportData(from, to, year, entity, TaxInfo.GetTaxName(book), rc, lines, withoutCode, book.Clock.Today(), missing);
    }

    internal static ReportDefinition Definition => new()
    {
        Id = Id, Name = "Tax Schedule Report & TXF Export", Category = ReportCategories.Taxes,
        Description = "Taxable income and deductible expenses by tax form line, with TXF export.",
        ExportTypes = new[] { TxfExport },
        Export = (result, type) => type == TxfExport ? ToTxf(result.GetData<TaxReportData>()) : throw new AccountingException(ErrorCode.InvalidArgument, $"Unknown export type '{type}'."),
        Options = b =>
        {
            b.Date("from", "From", "General", RelativeDate.StartThisYear);
            b.Date("to", "To", "General", RelativeDate.Today);
            b.Choice("period", "Alternate Period", "General", TaxPeriod.Auto);
            b.Accounts("accounts", "Select Accounts (none = all)", "Accounts", true);
            b.Commodity("currency", "Report's currency", "General");
            b.Flag("suppressZero", "Suppress $0.00 values", "Display", true);
            b.Flag("briefNames", "Do not print full account names", "Display", false);
            b.Flag("showTransfers", "Print all Transfer To/From Accounts", "Display", false);
            b.Flag("showTxfParameters", "Print TXF export parameters", "Display", false);
            b.Flag("suppressMemo", "Do not print Action:Memo data", "Display", false);
            b.Flag("suppressDetail", "Do not print transaction detail", "Display", false);
            b.Flag("disableSpecialDates", "Do not use special date processing", "Display", false);
            b.Choice("conversionDate", "Currency conversion date", "Display", TaxConversionDate.NearestTransactionDate);
        },
        Run = ctx =>
        {
            var (book, o) = (ctx.Book, ctx.Options);
            var (from, to) = ResolvePeriod(o.Choice<TaxPeriod>("period"), ctx.Today, o.Date(book, "from"), o.Date(book, "to"));
            var rc = o.Commodity(book, "currency");
            var data = Compute(book, from, to, o.Accounts(book, "accounts"), rc, o.Choice<TaxConversionDate>("conversionDate"), !o.Flag("disableSpecialDates"));
            var result = ctx.NewResult($"{Stmt.Iso(from)} to {Stmt.Iso(to)}");
            result.Currency = rc;
            result.Data = data;
            if (data.TaxName.Length > 0) result.Subtitle = data.TaxName + ": " + result.Subtitle;
            if (data.EntityType.Length == 0) result.Notices.Add("Tax entity type not specified: codes are looked up as F1040. Set the book's tax entity type to enable TXF export.");
            if (data.MissingPrices) result.Notices.Add("Some amounts could not be converted because no price was found; they are reported as zero.");
            foreach (var a in data.WithoutCode) result.Notices.Add($"{a.FullName}: {TaxInfo.Describe(a)}");
            bool suppressZero = o.Flag("suppressZero"), detail = !o.Flag("suppressDetail"), brief = o.Flag("briefNames"), txf = o.Flag("showTxfParameters");
            var shown = data.Lines.Where(l => !suppressZero || !l.DisplayAmount.IsZero).ToList();
            if (shown.Count == 0)
            {
                result.Notices.Add("No Tax Related accounts were found with your account selection. Mark accounts tax-related and assign tax codes in the account's tax information.");
                return result;
            }
            foreach (var form in shown.GroupBy(l => (l.Code.Form, l.Copy)))
            {
                string title = form.Key.Form.Length == 0 ? "No form" : form.Key.Form + (form.Any(l => l.Code.Multiple) ? $" ({form.Key.Copy})" : "");
                var s = result.AddSection($"form:{form.Key.Form}:{form.Key.Copy}", title, new ReportColumn("item", "Line / Account"), new ReportColumn("date", "Date"),
                    new ReportColumn("description", "Description"), new ReportColumn("transfer", "Transfer"), new ReportColumn("amount", "Amount", true));
                Rational formTotal = new(0, rc.Fraction);
                foreach (var code in form.GroupBy(l => l.Code))
                {
                    string head = (code.First().Line.Length > 0 ? "Line " + code.First().Line + ": " : "") + code.Key.Description + (txf ? $" [{code.Key.Code}, format {code.Key.Format}]" : "");
                    s.Add(RowKind.Header, 0, ReportCell.Label(head, null, 5));
                    Rational codeTotal = new(0, rc.Fraction);
                    foreach (var l in code)
                    {
                        string name = (brief ? l.Account.Name : l.Account.FullName) + (txf && l.Payer.Length > 0 ? $" [payer {l.PayerIndex}: {l.Payer}]" : "");
                        if (detail)
                            foreach (var d in l.Details)
                            {
                                var v = l.Amount == l.DisplayAmount ? d.Amount : -d.Amount;
                                string desc = o.Flag("suppressMemo") ? d.Split.Transaction.Description : d.Description;
                                string transfer = o.Flag("showTransfers") && d.Transfer == "Multiple transfer accounts"
                                    ? string.Join(", ", d.Split.Transaction.Splits.Where(x => !ReferenceEquals(x, d.Split)).Select(x => x.Account?.FullName).Distinct())
                                    : d.Transfer;
                                s.Rows.Add(new ReportRow
                                {
                                    Indent = 2, AccountId = l.Account.Id, TransactionId = d.Split.Transaction.Id, SplitId = d.Split.Id,
                                    Cells = { ReportCell.Blank, ReportCell.Day(d.Date), ReportCell.Label(desc, d.Split.Transaction.Id), ReportCell.Label(transfer), ReportCell.Amount(v, rc) },
                                });
                            }
                        s.Rows.Add(new ReportRow { Kind = detail ? RowKind.Subtotal : RowKind.Data, Indent = 1, AccountId = l.Account.Id, Cells = { ReportCell.Label(name, l.Account.Id, 4), ReportCell.Amount(l.DisplayAmount, rc) } });
                        codeTotal += l.DisplayAmount;
                    }
                    if (code.Count() > 1) s.Add(RowKind.Subtotal, 0, ReportCell.Label("Total " + code.Key.Description, null, 4), ReportCell.Amount(codeTotal, rc));
                    formTotal += codeTotal;
                }
                _ = formTotal; // forms mix income and deductions, so no form total is printed
            }
            return result;
        },
    };

    // ------------------------------------------------------------------ TXF

    private static string Clamp(string text, int width) => (text.Length > width ? text[..width] : text).PadRight(width);

    private static string Money(Rational amount) => "$" + amount.Round(2, RoundingMode.Bankers).ToDecimalString(2);

    /// <summary>
    /// The TXF (V042) file of a tax report: CRLF line endings, one record per non-zero line (per split for formats 4
    /// and 6 and for the estimated-tax codes N521 / N522). Empty when the book's entity type is missing, "Other" or
    /// unknown. Entity types other than F1040 export format 1 only.
    /// </summary>
    public static string ToTxf(TaxReportData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.EntityType.Length == 0 || data.EntityType == "Other" || !TaxCodeTable.EntityTypes.ContainsKey(data.EntityType)) return "";
        bool individual = data.EntityType == "F1040";
        var sb = new StringBuilder();
        void W(string line) => sb.Append(line).Append("\r\n");
        W("V042"); W("A" + TxfApplicationName); W("D" + data.GeneratedOn.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture)); W("^");
        string Extra(TaxLine l, DateOnly date, string valueName)
        {
            string name = l.Account.FullName;
            if (!individual) return ("X" + new string(' ', 47) + Clamp(name, 41)).TrimEnd();
            string action = l.Code.Code is "N286" or "N488" ? "ReinvD" : TaxCodeTable.GroupOf(l.Account.Type) switch
            {
                TaxCategoryGroup.Income => "Income", TaxCategoryGroup.Expense => "Expense", TaxCategoryGroup.Asset => "Asset",
                _ => l.Account.Type == AccountType.Equity ? "Equity" : "Liability",
            };
            return ("X" + date.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture) + " " + Clamp(name, 31) + Clamp(action, 7) + Clamp(valueName, 82) + Clamp(l.Code.CategoryKey, 15)).TrimEnd();
        }
        foreach (var l in data.Lines)
        {
            int format = l.Code.Format;
            if (format is not (1 or 3 or 4 or 6) || (!individual && format != 1)) continue;
            bool perSplit = format is 4 or 6 || l.Code.Code is "N521" or "N522";
            if (perSplit && l.Details.Count > 0)
            {
                foreach (var d in l.Details)
                {
                    if (d.Amount.IsZero) continue;
                    W("TD"); W(l.Code.Code); W("C" + l.Copy); W("L" + l.PayerIndex);
                    string date = d.Date.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture);
                    if (format == 4) { W("P" + d.Split.Transaction.Description); W("D"); W("D" + date); W("$"); }
                    if (format == 6) W("D" + date);
                    W(Money(d.Amount));
                    if (format == 6) W("P" + (l.Code.Code == "N521" ? "" : l.Account.Name));
                    W(Extra(l, d.Date, d.Split.Transaction.Description));
                    W("^");
                }
                continue;
            }
            if (l.Amount.IsZero) continue;
            W("TS"); W(l.Code.Code); W("C" + l.Copy); W("L" + l.PayerIndex);
            W(Money(l.Amount));
            if (format == 3) W("P" + (l.Payer.Length > 0 ? l.Payer : l.Account.Name));
            W("^");
        }
        return sb.ToString();
    }
}

/// <summary>
/// Container reports: Multicolumn View (<c>multicolumn-view</c>) lays out other reports in a grid; Dashboard
/// (<c>dashboard</c>) is the preset of four (account summary, income/expense chart, expense and income pie charts).
/// </summary>
public static class DashboardReports
{
#pragma warning disable CS1591
    public const string MulticolumnId = "multicolumn-view", DashboardId = "dashboard";
#pragma warning restore CS1591
    /// <summary>The dashboard's default children.</summary>
    public const string DashboardDefault = "account-summary:2, income-expense-barchart:2, expense-piechart, income-piechart";

    /// <summary>One child of a container: a report id or "saved:&lt;configuration name&gt;", with its column span.</summary>
    public sealed record Child(string Report, int ColumnSpan);

    /// <summary>Parses the "reports" option: comma-separated entries "id" or "id:span" ("saved:Name:span" for saved configurations).</summary>
    public static IReadOnlyList<Child> ParseChildren(string text)
    {
        var list = new List<Child>();
        foreach (var raw in (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string id = raw; int span = 1;
            int colon = raw.LastIndexOf(':');
            if (colon > 0 && int.TryParse(raw[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int n)) { id = raw[..colon].Trim(); span = Math.Max(1, n); }
            list.Add(new Child(id, span));
        }
        return list;
    }

    /// <summary>Formats children for the "reports" option.</summary>
    public static string FormatChildren(IEnumerable<Child> children) => string.Join(", ", children.Select(c => c.ColumnSpan > 1 ? $"{c.Report}:{c.ColumnSpan}" : c.Report));

    internal static ReportDefinition Container(string id, string name, string children) => new()
    {
        Id = id, Name = name, Category = ReportCategories.Multicolumn,
        Description = "Several reports laid out in a grid.",
        Options = b =>
        {
            b.Text("reports", "Reports (id or saved:Name, optional :span)", "Contents", children);
            b.Integer("columns", "Number of columns", "Contents", 2, 1, 6);
        },
        Run = ctx =>
        {
            var o = ctx.Options;
            var result = ctx.NewResult();
            var entries = ParseChildren(o.Text("reports"));
            if (entries.Count == 0) { result.Notices.Add("This view has no reports. Add report ids in the options."); return result; }
            int columns = o.Integer("columns");
            var grid = new ReportSection { Id = "grid", LayoutColumns = columns };
            var childResults = new List<ReportResult>();
            var store = new SavedReportStore(ctx.Book, ctx.Registry);
            foreach (var entry in entries)
            {
                ReportResult child;
                try
                {
                    if (entry.Report.StartsWith("saved:", StringComparison.OrdinalIgnoreCase))
                    {
                        var config = store.FindByName(entry.Report[6..].Trim());
                        if (config is null) { result.Notices.Add($"Saved report '{entry.Report[6..].Trim()}' was not found."); continue; }
                        if (ctx.Registry.Find(config.ReportId)?.Category == ReportCategories.Multicolumn) { result.Notices.Add($"'{config.Name}' is itself a multicolumn view and cannot be nested."); continue; }
                        child = store.Run(config);
                    }
                    else
                    {
                        var def = ctx.Registry.Find(entry.Report);
                        if (def is null) { result.Notices.Add($"Report '{entry.Report}' was not found."); continue; }
                        if (def.Category == ReportCategories.Multicolumn) { result.Notices.Add($"'{def.Name}' is itself a multicolumn view and cannot be nested."); continue; }
                        child = ctx.Registry.Run(ctx.Book, entry.Report);
                    }
                }
                catch (AccountingException e)
                {
                    result.Notices.Add($"{entry.Report}: {e.Message}");
                    continue;
                }
                childResults.Add(child);
                var cell = new ReportSection { Id = "child:" + childResults.Count + ":" + child.ReportId, Title = child.Title + (child.Subtitle.Length > 0 ? " - " + child.Subtitle : ""), ColumnSpan = Math.Min(entry.ColumnSpan, columns) };
                cell.Text.AddRange(child.Notices);
                cell.Children.AddRange(child.Sections);
                grid.Children.Add(cell);
            }
            result.Sections.Add(grid);
            result.Data = childResults;
            return result;
        },
    };
}
