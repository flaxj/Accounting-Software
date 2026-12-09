using AccountingSoftware.Core;

namespace AccountingSoftware.Reports;

/// <summary>
/// The transaction-report family: Transaction Report (<c>transaction-report</c>), General Ledger
/// (<c>general-ledger</c>), Reconciliation Report (<c>reconciliation-report</c>), Income &amp; GST Statement
/// (<c>income-gst-statement</c>) and General Journal (<c>general-journal</c>).
/// </summary>
public static class TransactionReports
{
#pragma warning disable CS1591
    public const string TransactionReportId = "transaction-report";
    public const string GeneralLedgerId = "general-ledger";
    public const string ReconciliationId = "reconciliation-report";
    public const string GstId = "income-gst-statement";
    public const string GeneralJournalId = "general-journal";
    /// <summary>Export format of the totals CSV (rows "from", "to", one row per column total).</summary>
    public const string TotalsCsvFormat = "totals-csv";
#pragma warning restore CS1591

    private static string Export(ReportResult r, string format) => TransactionReportEngine.TotalsCsv(r.GetData<TransactionReportData>());

    private static ReportResult RunEngine(ReportContext ctx, TransactionReportSettings q, string? emptyMessage = null)
    {
        if (TransactionReportEngine.EffectiveAccounts(q).Count == 0) return ctx.Notice(emptyMessage ?? Stmt.NoAccounts);
        var result = ctx.NewResult($"From {Stmt.Iso(q.From)} to {Stmt.Iso(q.To)}");
        result.Currency = q.CommonCurrency ? q.Currency : ctx.Book.DefaultCurrency;
        TransactionReportEngine.Run(ctx.Book, q, result);
        return result;
    }

    internal static ReportDefinition TransactionReport => new()
    {
        Id = TransactionReportId, Name = "Transaction Report", Category = ReportCategories.General,
        Description = "Transactions of the selected accounts with filtering, sorting, subtotals and totals.",
        Options = TransactionReportSettings.Define,
        ExportTypes = new[] { TotalsCsvFormat }, Export = Export,
        Run = ctx => RunEngine(ctx, TransactionReportSettings.FromOptions(ctx)),
    };

    internal static ReportDefinition GeneralLedger => new()
    {
        Id = GeneralLedgerId, Name = "General Ledger", Category = ReportCategories.AssetsAndLiabilities,
        Description = "Every account with its transactions, debit and credit columns and a running balance.",
        Options = b =>
        {
            TransactionReportSettings.Define(b);
            b.Accounts("accounts", "Accounts", "Accounts");          // null = every account
            b.Flag("showNum", "Num", "Display", false).Flag("showMemo", "Memo", "Display", false).Flag("showOtherAccountName", "Other Account Name", "Display", false);
            b.Flag("showAccountBalance", "Account Balance", "Display", true).Flag("showAccountCode", "Account Code", "Display", true);
            b.Flag("fullAccountName", "Use Full Account Name", "Display", false);
            b.Choice("signReverse", "Sign Reverses", "Display", SignReverse.CreditAccounts);
            b.Choice("primaryKey", "Primary Key", "Sorting", TrepSortKey.AccountCode);
            b.Choice("primaryDateSubtotal", "Primary Subtotal for Date Key", "Sorting", DateSubtotal.None);
        },
        ExportTypes = new[] { TotalsCsvFormat }, Export = Export,
        Run = ctx =>
        {
            var q = TransactionReportSettings.FromOptions(ctx);
            if (ctx.Options["accounts"] is null) q.Accounts = Balances.TreeOrder(ctx.Book);
            return RunEngine(ctx, q);
        },
    };

    internal static ReportDefinition Reconciliation => new()
    {
        Id = ReconciliationId, Name = "Reconciliation Report", Category = ReportCategories.General,
        Description = "Reconciled, cleared and outstanding items of an account, grouped by reconcile status.",
        Options = b =>
        {
            TransactionReportSettings.Define(b);
            b.Date("from", "Start Date", "General", RelativeDate.StartPreviousQuarter);
            b.Choice("dateSource", "Date Filter", "Filter", TrepDateSource.Reconciled);
            b.Choice("primaryKey", "Primary Key", "Sorting", TrepSortKey.ReconciledStatus);
            b.Choice("secondaryKey", "Secondary Key", "Sorting", TrepSortKey.Date);
            b.Choice("secondaryDateSubtotal", "Secondary Subtotal for Date Key", "Sorting", DateSubtotal.None);
            b.Flag("showReconciledDate", "Reconciled Date", "Display", true).Flag("showMemo", "Memo", "Display", false);
            b.Remove("showAccountBalance").Remove("amount");
        },
        // no totals CSV: the report always uses funds-in / funds-out columns, which that format does not support
        Run = ctx =>
        {
            var q = FromWithout(ctx);
            q.Amount = AmountDisplay.Double;
            q.ShowAccountBalance = false;
            q.DualHeadings = ("Funds In", "Funds Out");
            return RunEngine(ctx, q, "No accounts selected. Choose the account you reconciled, set the start date to the previous statement date and the end date to this statement's date: "
                + "reconciled items of the period are listed first, followed by cleared and outstanding items.");
        },
    };

    // the reconciliation report removes two options; read the rest through a widened option set
    private static TransactionReportSettings FromWithout(ReportContext ctx)
    {
        var b = new OptionSetBuilder();
        TransactionReportSettings.Define(b);
        var full = new ReportOptions(b.Definitions.Concat(ctx.Options.Definitions.Where(d => b.Definitions.All(x => x.Key != d.Key))));
        foreach (var d in ctx.Options.Definitions) if (full.Has(d.Key)) full.Set(d.Key, ctx.Options[d.Key]);
        return TransactionReportSettings.FromOptions(new ReportContext(ctx.Book, ctx.Definition, full, ctx.Registry));
    }

    // ------------------------------------------------------------------ Income & GST statement

    /// <summary>Column layout of the Income &amp; GST Statement.</summary>
    public enum GstFormat
    {
        /// <summary>Gross / net / tax for sales and purchases.</summary>
        Default,
        /// <summary>Australian BAS: G1, 1A, 1B.</summary>
        AuBas,
        /// <summary>UK VAT return boxes 1-9.</summary>
        UkVat,
    }

    internal static ReportDefinition Gst => new()
    {
        Id = GstId, Name = "Income and GST Statement", Category = ReportCategories.Taxes,
        Description = "Sales, purchases and the tax collected and paid on them, one line per transaction.",
        Options = b =>
        {
            b.Date("from", "Start Date", "General", RelativeDate.StartPreviousQuarter);
            b.Date("to", "End Date", "General", RelativeDate.EndPreviousQuarter);
            b.Accounts("salesAccounts", "Sales", "Accounts", false, AccountType.Income);
            b.Accounts("purchaseAccounts", "Purchases", "Accounts", false, AccountType.Expense);
            b.Accounts("taxAccounts", "Tax Accounts", "Accounts", true, AccountType.Asset, AccountType.Liability);
            b.Choice("format", "Report Format", "Format", GstFormat.Default);
            b.Flag("individualColumns", "Individual account columns", "Format", false);
            b.Flag("showGrossBalance", "Gross Balance", "Format", false);
            b.Flag("showNetBalance", "Net Balance", "Format", false);
            b.Flag("showTaxPayable", "Tax payable", "Format", false);
            b.Commodity("currency", "Report's currency", "Currency");
            b.Choice("primaryDateSubtotal", "Subtotal by date", "Sorting", DateSubtotal.None);
            b.Text("transactionFilter", "Transaction Filter", "Filter");
        },
        ExportTypes = new[] { TotalsCsvFormat }, Export = Export,
        Run = RunGst,
    };

    private static ReportResult RunGst(ReportContext ctx)
    {
        var (book, o) = (ctx.Book, ctx.Options);
        var sales = o.Accounts(book, "salesAccounts") ?? Balances.OfTypes(book, AccountType.Income);
        var purchases = o.Accounts(book, "purchaseAccounts") ?? Balances.OfTypes(book, AccountType.Expense);
        var tax = o.Accounts(book, "taxAccounts") ?? new List<Account>();
        if (tax.Count == 0)
            return ctx.Notice("No tax accounts selected. Choose the accounts that hold the tax: asset accounts for tax paid on purchases, liability accounts for tax collected on sales.");
        if (sales.Count + purchases.Count == 0) return ctx.Notice(Stmt.NoAccounts);
        var rc = o.Commodity(book, "currency");
        var ex = new ExchangeRates(book, ExchangeSource.PriceDbNearest, rc, o.Date(book, "to"));
        var salesTax = tax.Where(a => AccountClasses.Of(a) == AccountClass.Liability).ToList();
        var purchaseTax = tax.Where(a => AccountClasses.Of(a) == AccountClass.Asset).ToList();
        static bool Eu(Account a) => a.Description.Contains("*EUVAT*", StringComparison.Ordinal) || a.Description.Contains("*EUGOODS*", StringComparison.Ordinal);

        Rational Sum(Split s, IEnumerable<Account> set)
        {
            var hs = set as HashSet<Account> ?? new HashSet<Account>(set);
            var total = new Rational(0, rc.Fraction);
            foreach (var sp in s.Transaction.Splits)
                if (sp.Account is { } a && hs.Contains(a))
                    total += ex.Convert(TransactionReportEngine.AmountOf(sp), a.Commodity!, rc, s.Transaction.PostedDate);
            return total;
        }
        var cols = new List<TransactionReportColumn>();
        void Col(string key, string heading, Func<Split, Rational> f) => cols.Add(new(key, heading, (s, _) => new Monetary(rc, f(s))));
        Func<Split, Rational> Neg(IEnumerable<Account> set) { var hs = new HashSet<Account>(set); return s => -Sum(s, hs); }
        Func<Split, Rational> Pos(IEnumerable<Account> set) { var hs = new HashSet<Account>(set); return s => Sum(s, hs); }
        var netSales = Neg(sales); var taxSales = Neg(salesTax); var netPurch = Pos(purchases); var taxPurch = Pos(purchaseTax);
        bool individual = o.Flag("individualColumns");
        switch (o.Choice<GstFormat>("format"))
        {
            case GstFormat.AuBas:
                Col("g1", "G1 Total Sales inc GST", s => netSales(s) + taxSales(s));
                Col("1a", "1A GST on Sales", taxSales);
                Col("1b", "1B GST on Purchases", taxPurch);
                break;
            case GstFormat.UkVat:
                var box1 = Neg(salesTax.Where(a => !Eu(a))); var box2 = Neg(salesTax.Where(Eu)); var box4 = Pos(purchaseTax.Where(a => !Eu(a)));
                Col("box1", "Box 1 VAT on sales", box1);
                Col("box2", "Box 2 VAT on EU acquisitions", box2);
                Col("box3", "Box 3 Total VAT due", s => box1(s) + box2(s));
                Col("box4", "Box 4 VAT reclaimed on purchases", box4);
                Col("box5", "Box 5 Net VAT to pay", s => box1(s) + box2(s) - box4(s));
                Col("box6", "Box 6 Total sales ex VAT", netSales);
                Col("box7", "Box 7 Total purchases ex VAT", netPurch);
                Col("box8", "Box 8 EU goods sales", Neg(sales.Where(Eu)));
                Col("box9", "Box 9 EU goods purchases", Pos(purchases.Where(Eu)));
                break;
            default:
                Col("gross-sales", "Gross Sales", s => netSales(s) + taxSales(s));
                if (individual) foreach (var a in sales) Col("sales:" + a.Id, a.Name, Neg(new[] { a })); else Col("net-sales", "Net Sales", netSales);
                if (individual) foreach (var a in salesTax) Col("tax:" + a.Id, a.Name, Neg(new[] { a })); else Col("tax-sales", "Tax on Sales", taxSales);
                Col("gross-purchases", "Gross Purchases", s => netPurch(s) + taxPurch(s));
                if (individual) foreach (var a in purchases) Col("purchases:" + a.Id, a.Name, Pos(new[] { a })); else Col("net-purchases", "Net Purchases", netPurch);
                if (individual) foreach (var a in purchaseTax) Col("tax:" + a.Id, a.Name, Pos(new[] { a })); else Col("tax-purchases", "Tax on Purchases", taxPurch);
                if (o.Flag("showGrossBalance")) Col("gross-balance", "Gross Balance", s => netSales(s) + taxSales(s) - netPurch(s) - taxPurch(s));
                if (o.Flag("showNetBalance")) Col("net-balance", "Net Balance", s => netSales(s) - netPurch(s));
                if (o.Flag("showTaxPayable")) Col("tax-payable", "Tax payable", s => taxSales(s) - taxPurch(s));
                break;
        }
        var bucket = o.Choice<DateSubtotal>("primaryDateSubtotal");
        var q = new TransactionReportSettings
        {
            Accounts = sales.Concat(purchases).Distinct().ToList(), From = o.Date(book, "from"), To = o.Date(book, "to"),
            UniqueTransactions = true, CommonCurrency = true, Currency = rc, ClosingFilter = ClosingFilter.ExcludeClosing,
            PrimaryKey = TrepSortKey.Date, PrimaryDateSubtotal = bucket, PrimarySubtotal = bucket != DateSubtotal.None,
            SecondaryKey = TrepSortKey.None, ShowMemo = false, ShowOtherAccountName = false, Amount = AmountDisplay.Single,
            TransactionFilter = o.Text("transactionFilter"), TransactionFilterCaseInsensitive = true,
        };
        var result = ctx.NewResult($"From {Stmt.Iso(q.From)} to {Stmt.Iso(q.To)}");
        result.Currency = rc;
        // ordinary and invoice transactions only: payments and lot links carry no sales or purchases
        TransactionReportEngine.Run(book, q, result, cols, s => s.Transaction.Slots.Get<string>(WellKnownSlots.BusinessTransactionType) is null or "invoice");
        return result;
    }

    // ------------------------------------------------------------------ General Journal

    /// <summary>Totals of the general journal.</summary>
    public sealed record GeneralJournalData(IReadOnlyList<Transaction> Transactions, CommodityCollector TotalDebits, CommodityCollector TotalCredits,
        CommodityCollector TotalValueDebits, CommodityCollector TotalValueCredits);

    internal static ReportDefinition GeneralJournal => new()
    {
        Id = GeneralJournalId, Name = "General Journal", Category = ReportCategories.General,
        Description = "Every transaction in date order with each split on its own debit or credit line.",
        Options = b =>
        {
            b.Flag("limitDates", "Limit to a period", "General", false);
            b.Date("from", "Start Date", "General", RelativeDate.StartAccountingPeriod);
            b.Date("to", "End Date", "General", RelativeDate.Today);
            b.Accounts("accounts", "Accounts (default: all)", "Accounts");
            b.Flag("showNum", "Num", "Display", false);
            b.Flag("showMemo", "Memo", "Display", false);
            b.Flag("fullAccountName", "Use Full Account Name", "Display", true);
            b.Flag("showTotals", "Totals", "Display", false);
        },
        Run = RunJournal,
    };

    private static ReportResult RunJournal(ReportContext ctx)
    {
        var (book, o) = (ctx.Book, ctx.Options);
        var filter = o.Accounts(book, "accounts") is { } list ? new HashSet<Account>(list) : null;
        bool limit = o.Flag("limitDates");
        DateOnly from = o.Date(book, "from"), to = o.Date(book, "to");
        var txns = book.Transactions.Where(t => !t.IsVoided && (!limit || (t.PostedDate >= from && t.PostedDate <= to))
            && (filter is null || t.Splits.Any(s => s.Account is { } a && filter.Contains(a)))).ToList();
        txns.Sort((a, b) => Ordering.CompareTransactions(a, b));
        var result = ctx.NewResult(limit ? $"From {Stmt.Iso(from)} to {Stmt.Iso(to)}" : "");
        var cols = new List<ReportColumn> { new("date", "Date") };
        if (o.Flag("showNum")) cols.Add(new("num", "Num"));
        cols.Add(new("description", "Description"));
        cols.Add(new("account", "Account"));
        if (o.Flag("showMemo")) cols.Add(new("memo", "Memo"));
        cols.Add(new("debit", "Debit", true));
        cols.Add(new("credit", "Credit", true));
        var s = result.AddSection("journal", null, cols.ToArray());
        CommodityCollector dr = new(), cr = new(), vdr = new(), vcr = new();
        foreach (var t in txns)
        {
            bool first = true;
            foreach (var sp in t.Splits.OrderByDescending(x => x.Amount.Sign >= 0).ThenBy(x => 0))
            {
                if (sp.Account is not { } a) continue;
                var cells = new List<ReportCell> { first ? ReportCell.Day(t.PostedDate) : ReportCell.Blank };
                if (o.Flag("showNum")) cells.Add(ReportCell.Label(first ? t.Num : sp.Action));
                cells.Add(first ? ReportCell.Label(t.Description, t.Id) : ReportCell.Blank);
                cells.Add(ReportCell.Label(o.Flag("fullAccountName") ? a.FullName : a.Name, a.Id));
                if (o.Flag("showMemo")) cells.Add(ReportCell.Label(sp.Memo));
                var com = a.Commodity!;
                bool debit = sp.Amount.IsPositive || (sp.Amount.IsZero && sp.Value.IsPositive);
                cells.Add(debit ? ReportCell.Amount(sp.Amount, com) : ReportCell.Blank);
                cells.Add(debit ? ReportCell.Blank : ReportCell.Amount(-sp.Amount, com));
                if (debit) { dr.Add(com, sp.Amount); vdr.Add(t.Currency, sp.Value); } else { cr.Add(com, -sp.Amount); vcr.Add(t.Currency, -sp.Value); }
                s.Rows.Add(new ReportRow { Kind = RowKind.Data, Indent = debit ? 0 : 1, Cells = cells, TransactionId = t.Id, SplitId = sp.Id, AccountId = a.Id });
                first = false;
            }
            s.Rows.Add(new ReportRow { Kind = RowKind.Spacer, Cells = { ReportCell.Blank } });
        }
        if (txns.Count == 0) result.Notices.Add(TransactionReportEngine.NoMatches);
        if (o.Flag("showTotals"))
        {
            int span = cols.Count - 2;
            void Totals(string label, CommodityCollector c, bool debit)
            {
                foreach (var m in c.ToMonetaries())
                    s.Rows.Add(new ReportRow { Kind = RowKind.Total, Cells = { ReportCell.Label(label, null, span), debit ? ReportCell.Amount(m) : ReportCell.Blank, debit ? ReportCell.Blank : ReportCell.Amount(m) } });
            }
            Totals("Total Debits", dr, true); Totals("Total Credits", cr, false);
            Totals("Total Value Debits", vdr, true); Totals("Total Value Credits", vcr, false);
        }
        result.Data = new GeneralJournalData(txns, dr, cr, vdr, vcr);
        return result;
    }
}
