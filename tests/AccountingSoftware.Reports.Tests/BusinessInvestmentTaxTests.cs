using AccountingSoftware.Business;
using AccountingSoftware.Core;
using AccountingSoftware.Investments;
using static AccountingSoftware.Reports.Tests.SampleBook;

namespace AccountingSoftware.Reports.Tests;

public class BusinessReportTests
{
    private static Rational[] Values(ReportRow row, int skip = 1) => row.Cells.Skip(skip).Select(c => c.Value!.Value).ToArray();

    [Fact]
    public void Receivable_aging_buckets_open_items_by_due_date()
    {
        var b = new BusinessScenario();
        var r = b.S.Run("receivable-aging");
        var section = Assert.Single(r.Sections);
        Assert.Equal("Assets:Receivable", section.Title);
        Assert.Equal(new[] { "Customer", "Pre-Payment", "Current", "0-30 days", "31-60 days", "61-90 days", "91+ days", "Total" }, section.Columns.Select(c => c.Heading));
        // Acme: 260 left on the invoice due 31 March (76 days), 500 not yet due; Beta: 200 due 10 January (156 days)
        Assert.Equal(new[] { R(0), R(500), R(0), R(0), R(260), R(0), R(760) }, Values(section.FindRow("Acme Ltd")!));
        Assert.Equal(new[] { R(0), R(0), R(0), R(0), R(0), R(200), R(200) }, Values(section.FindRow("Beta Inc")!));
        Assert.Equal(new[] { R(0), R(500), R(0), R(0), R(260), R(200), R(960) }, Values(section.FindRow("Total")!));
        Assert.Equal(b.Acme.Id, section.FindRow("Acme Ltd")!.Cells[0].LinkId);
        Assert.Equal(2, r.GetData<AgingReport>().Rows.Count);
    }

    [Fact]
    public void Aging_by_post_date_at_an_earlier_date_and_sorted_by_total()
    {
        var b = new BusinessScenario();
        var byPost = Assert.Single(b.S.Run("receivable-aging", o => o.Set("byDueDate", false)).Sections);
        Assert.Equal(new[] { R(0), R(0), R(500), R(0), R(0), R(260), R(760) }, Values(byPost.FindRow("Acme Ltd")!));   // posted 14 and 106 days ago

        var march = Assert.Single(b.S.Run("receivable-aging", o => o.Set("date", D(3, 15))).Sections);
        Assert.Equal(new[] { R(0), R(360), R(0), R(0), R(0), R(0), R(360) }, Values(march.FindRow("Acme Ltd")!));      // before the payment and the second invoice
        Assert.Equal(R(200), Values(march.FindRow("Beta Inc")!)[4]);                                                    // 64 days

        var sorted = Assert.Single(b.S.Run("receivable-aging", o => { o.Set("sort", AgingSort.Total); o.Set("descending", false); }).Sections);
        Assert.Equal(new[] { "Beta Inc", "Acme Ltd", "Total" }, sorted.Rows.Select(x => x.Cells[0].Text));
        var withAddress = Assert.Single(b.S.Run("receivable-aging", o => o.Set("address", AgingAddress.Billing)).Sections);
        Assert.Equal(9, withAddress.Columns.Count);
    }

    [Fact]
    public void Payable_aging_lists_vendors()
    {
        var b = new BusinessScenario();
        var section = Assert.Single(b.S.Run("payable-aging").Sections);
        Assert.Equal("Liabilities:Payable", section.Title);
        Assert.Equal(new[] { R(0), R(0), R(50), R(0), R(0), R(0), R(50) }, Values(section.FindRow("Paper Co")!));       // 200 bill, 150 paid, due 26 days ago
        Assert.Empty(new SampleBook().Run("payable-aging").Sections);
    }

    [Fact]
    public void Customer_report_lists_documents_payments_and_running_balance()
    {
        var b = new BusinessScenario();
        var r = b.S.Run("customer-report", o => { o.Set("owner", b.Acme); o.Set("showSale", true); o.Set("showTax", true); o.Set("linkDetail", LinkDetail.Detailed); });
        Assert.Contains("Acme Ltd", r.Subtitle);
        var st = r.GetData<OwnerStatement>();
        Assert.Equal((R(0), R(860), R(100), R(760)), (st.OpeningBalance, st.TotalCharges, st.TotalCredits, st.ClosingBalance));
        var s = r.FindSection("statement")!;
        int Col(string heading) => s.Columns.FindIndex(c => c.Heading == heading);
        var rows = s.Rows.Where(x => x.Kind == RowKind.Data).ToList();
        Assert.Equal(3, rows.Count);
        Assert.Equal(D(3, 1), rows[0].Cells[Col("Date")].Date);
        Assert.Equal(D(3, 31), rows[0].Cells[Col("Due Date")].Date);
        Assert.Equal("Invoice", rows[0].Cells[Col("Type")].Text);
        Assert.Equal(R(300), rows[0].Cells[Col("Sale")].Value);
        Assert.Equal(R(60), rows[0].Cells[Col("Tax")].Value);
        Assert.Equal(R(360), rows[0].Cells[Col("Debits")].Value);
        Assert.Equal(CellKind.Blank, rows[0].Cells[Col("Credits")].Kind);
        Assert.Equal(R(360), rows[0].Cells[Col("Balance")].Value);
        Assert.Contains("UNPAID 260.00", rows[0].Cells[^1].Text);
        Assert.Equal("Payment", rows[1].Cells[Col("Type")].Text);
        Assert.Equal(R(100), rows[1].Cells[Col("Credits")].Value);
        Assert.Equal(R(260), rows[1].Cells[Col("Balance")].Value);
        Assert.Equal(R(760), rows[2].Cells[Col("Balance")].Value);
        Assert.Equal(R(760), s.FindRow("Total Due")!.Cells[^1].Value);
        Assert.Equal(R(860), s.FindRow("Period Totals")!.Cells.First(c => c.Kind == CellKind.Amount).Value);
        Assert.Equal(new[] { R(0), R(500), R(0), R(0), R(260), R(0), R(760) }, Values(r.FindSection("aging")!.Rows[0], 0));
    }

    [Fact]
    public void Customer_report_period_carries_the_opening_balance()
    {
        var b = new BusinessScenario();
        var r = b.S.Run("customer-report", o => { o.Set("owner", b.Acme); o.Set("from", D(4, 1)); o.Set("to", D(6, 15)); o.Set("showAging", false); });
        var st = r.GetData<OwnerStatement>();
        Assert.Equal(R(360), st.OpeningBalance);
        Assert.Equal(2, st.Rows.Count);
        Assert.Equal(R(360), r.FindSection("statement")!.FindRow("Balance")!.Cells.Last(c => c.Kind == CellKind.Amount).Value);
        Assert.Null(r.FindSection("aging"));
    }

    [Fact]
    public void Vendor_report_and_owner_validation()
    {
        var b = new BusinessScenario();
        var r = b.S.Run("vendor-report", o => { o.Set("owner", b.Paper); o.Set("linkDetail", LinkDetail.Simple); });
        var st = r.GetData<OwnerStatement>();
        Assert.Equal((R(200), R(150), R(50)), (st.TotalCharges, st.TotalCredits, st.ClosingBalance));
        Assert.Equal("Bill", r.FindSection("statement")!.Rows.First(x => x.Kind == RowKind.Data).Cells[3].Text);

        Assert.Contains("No valid vendor", Assert.Single(b.S.Run("vendor-report").Notices));
        Assert.Contains("No valid vendor", Assert.Single(b.S.Run("vendor-report", o => o.Set("owner", b.Acme)).Notices));     // a customer is not a vendor
        Assert.Contains("No valid employee", Assert.Single(b.S.Run("employee-report").Notices));
        Assert.Same(b.Paper, BusinessReports.FindOwner(b.Book, b.Paper.Id));
        Assert.Null(BusinessReports.FindOwner(b.Book, Guid.NewGuid()));
    }

    [Fact]
    public void Customer_summary_reports_sales_profit_and_markup()
    {
        var b = new BusinessScenario();
        var r = b.S.Run("customer-summary");
        var d = r.GetData<CustomerSummaryData>();
        Assert.Equal(new[] { "Acme Ltd", "Beta Inc", "No Customer" }, d.Lines.Select(l => l.Name));
        Assert.Equal((R(800), R(0), R(800)), (d.Lines[0].Sales, d.Lines[0].Expense, d.Lines[0].Profit));        // net of tax
        Assert.Equal(Rational.One, d.Lines[0].Markup);
        Assert.Equal((R(6025), R(1550)), (d.Lines[2].Sales, d.Lines[2].Expense));                                 // everything not invoiced to a customer
        Assert.Equal((R(7025), R(1550), R(5475)), (d.Total.Sales, d.Total.Expense, d.Total.Profit));
        Assert.Equal(new Rational(5475, 7025), d.Total.Markup);

        var sorted = b.S.Run("customer-summary", o => { o.Set("sort", CustomerSummarySort.Sales); o.Set("showNoCustomer", false); }).GetData<CustomerSummaryData>();
        Assert.Equal(new[] { "Beta Inc", "Acme Ltd" }, sorted.Lines.Select(l => l.Name));
        Assert.Equal(R(1000), sorted.Total.Sales);

        var q1 = b.S.Run("customer-summary", o => { o.Set("from", D(1, 1)); o.Set("to", D(3, 31)); o.Set("showNoCustomer", false); }).GetData<CustomerSummaryData>();
        Assert.Equal(R(300), q1.Lines.Single(l => l.Name == "Acme Ltd").Sales);

        b.Beta.Active = false;
        b.Book.Business().Save(b.Beta);
        var active = b.S.Run("customer-summary").GetData<CustomerSummaryData>();
        Assert.DoesNotContain(active.Lines, l => l.Name == "Beta Inc");
        Assert.Equal(R(6225), active.Lines.Single(l => l.Customer is null).Sales);                                // hidden customers stay in the totals
        Assert.Equal(R(7025), active.Total.Sales);
        Assert.Contains(b.S.Run("customer-summary", o => o.Set("showInactive", true)).GetData<CustomerSummaryData>().Lines, l => l.Name == "Beta Inc");
    }

    [Fact]
    public void Printable_invoice_lays_out_lines_taxes_and_payments()
    {
        var b = new BusinessScenario();
        var r = b.S.Run("printable-invoice", o => o.Set("invoice", b.Invoice1));
        var doc = r.GetData<PrintableInvoice>();
        Assert.StartsWith("Invoice", r.Title);
        Assert.Contains(doc.Number, r.Title);
        Assert.Equal("Example Ltd", r.Header!.Company);
        var lines = r.FindSection("lines")!;
        var line = lines.Rows[0];
        int Col(string heading) => lines.Columns.FindIndex(c => c.Heading == heading);
        Assert.Equal("Consulting", line.Cells[Col("Description")].Text);
        Assert.Equal(R(3), line.Cells[Col("Quantity")].Value);
        Assert.Equal(R(100), line.Cells[Col("Unit Price")].Value);
        Assert.Equal("T", line.Cells[Col("Taxable")].Text);
        Assert.Equal(R(360), line.Cells[Col("Total")].Value);
        Assert.Equal(R(300), lines.FindRow("Net Price")!.Cells[^1].Value);
        Assert.Equal(R(60), lines.FindRow("VAT")!.Cells[^1].Value);
        Assert.Equal(R(360), lines.FindRow("Total Price")!.Cells[^1].Value);
        Assert.Equal(R(260), lines.FindRow("Amount Due")!.Cells[^1].Value);
        Assert.Contains(lines.Rows, x => (x.Cells[0].Text ?? "").StartsWith("2026-04-10") && x.Cells[^1].Value == R(100));
        Assert.Equal("Acme Ltd", r.FindSection("owner")!.Title);
        Assert.Equal(D(3, 31), r.FindSection("details")!.FindRow("Due Date")!.Cells[1].Date);
        Assert.Contains("Thank you", r.FindSection("notes")!.Text[^1]);

        var plain = b.S.Run("printable-invoice", o => { o.Set("invoice", b.Invoice1); o.Set("showTaxable", false); o.Set("showPayments", false); o.Set("extraNotes", ""); });
        Assert.DoesNotContain(plain.FindSection("lines")!.Columns, c => c.Heading == "Taxable");
        Assert.Null(plain.FindSection("notes"));
        Assert.StartsWith("Bill", b.S.Run("printable-invoice", o => o.Set("invoice", b.Bill)).Title);
        Assert.Contains("No valid invoice", Assert.Single(b.S.Run("printable-invoice").Notices));
        Assert.Contains("<table", ReportRegistry.Default.Export(r, "html"));
    }
}

public class InvestmentReportTests
{
    [Fact]
    public void Portfolio_values_holdings_at_the_price_list()
    {
        var i = new InvestmentScenario();
        var r = i.S.Run("portfolio");
        var d = r.GetData<PortfolioReport>();
        Assert.Equal(R(720), d.TotalValue);                          // 60 shares x 12
        var s = r.FindSection("portfolio")!;
        var row = s.Rows[0];
        Assert.Equal("Assets:Broker:ACME", row.Cells[0].Text);
        Assert.Equal("ACME", row.Cells[1].Text);
        Assert.Equal("NASDAQ", row.Cells[2].Text);
        Assert.Equal(R(60), row.Cells[3].Value);
        Assert.Equal(R(12), row.Cells[4].Value);
        Assert.Equal(R(720), row.Cells[5].Value);
        Assert.Equal(R(720), s.FindRow("Total")!.Cells[^1].Value);
        Assert.Equal(i.Stock.Id, row.AccountId);

        var early = i.S.Run("portfolio", o => { o.Set("date", D(2, 1)); o.Set("priceSource", ReportPriceSource.PriceDbBefore); });
        Assert.Equal(R(1000), early.GetData<PortfolioReport>().TotalValue);       // 100 shares x 10

        // a holding without any price list entry is valued at its last transaction price and footnoted
        var beta = i.Book.Commodities.Add("NASDAQ", "BETA", "Beta Corp", 10000);
        var betaAccount = i.Book.CreateAccount("BETA", AccountType.Stock, beta, i.Broker);
        var buy = i.Book.NewTransaction(i.S.Usd, D(2, 1), "Buy BETA");
        buy.AddSplit(betaAccount, 10, 50);
        buy.AddSplit(i.S.Bank, -50);
        buy.Commit();
        foreach (var price in i.Book.Prices.GetPrices(beta).ToList()) i.Book.Prices.Remove(price);
        var both = i.S.Run("portfolio");
        var betaRow = both.FindSection("portfolio")!.Rows.Single(x => x.AccountId == betaAccount.Id);
        Assert.Equal(PriceOrigin.Transaction, both.GetData<PortfolioReport>().Rows.Single(x => x.Account == betaAccount).PriceOrigin);
        Assert.Equal(R(5), betaRow.Cells[4].Value);
        Assert.Equal("*", betaRow.Cells[4].Text);
        Assert.Equal(R(770), both.GetData<PortfolioReport>().TotalValue);
        Assert.Contains(both.Notices, n => n.StartsWith("* "));
        Assert.Contains("5.00*", SampleBook.Text(both));
    }

    [Fact]
    public void Advanced_portfolio_reports_basis_gains_and_returns()
    {
        var i = new InvestmentScenario();
        var r = i.S.Run("advanced-portfolio");
        var t = r.GetData<AdvancedPortfolioReport>().Totals;
        Assert.Equal((R(600), R(720)), (t.Basis, t.Value));                       // 60 shares at average cost 10
        Assert.Equal((R(1000), R(600)), (t.MoneyIn, t.MoneyOut));
        Assert.Equal((R(200), R(120), R(320)), (t.RealizedGain, t.UnrealizedGain, t.TotalGain));     // sold 40 at 15; 60 x (12 - 10)
        Assert.Equal(R(30), t.Income);
        Assert.Equal(R(350), t.TotalReturn);
        Assert.Equal(R(0.32m), t.RateOfGain);
        Assert.Equal(R(0.35m), t.RateOfReturn);
        var s = r.FindSection("portfolio")!;
        int Col(string heading) => s.Columns.FindIndex(c => c.Heading == heading);
        Assert.Equal(R(200), s.Rows[0].Cells[Col("Realized Gain")].Value);
        Assert.Equal(CellKind.Percent, s.Rows[0].Cells[Col("Rate of Return")].Kind);
        var total = s.FindRow("Total")!;
        Assert.Equal(R(350), total.Cells[^2].Value);

        var slim = i.S.Run("advanced-portfolio", o => { o.Set("showMoneyIn", false); o.Set("showMoneyOut", false); o.Set("showListing", false); });
        Assert.Equal(s.Columns.Count - 3, slim.FindSection("portfolio")!.Columns.Count);
    }

    [Fact]
    public void Investment_lots_report_gains_per_lot()
    {
        var i = new InvestmentScenario();
        var r = i.S.Run("investment-lots");
        var row = Assert.Single(r.GetData<InvestmentLotsReport>().Rows);
        Assert.Equal((R(100), R(40), R(60)), (row.OpenedAmount, row.ClosedAmount, row.EndAmount));
        Assert.Equal((R(600), R(200), R(0)), (row.EndBasis, row.ShortTermGain, row.LongTermGain));     // held two months: short term
        Assert.Equal(R(120), row.UnrealizedGain);
        var s = Assert.Single(r.Sections, x => x.Id.StartsWith("lots:"));
        Assert.Equal("Assets:Broker:ACME", s.Title);
        Assert.Equal(D(1, 5), s.Rows[0].Cells[1].Date);
        Assert.Equal(R(200), s.FindRow("Total")!.CellAt(9)!.Value);
        var chart = Assert.Single(r.Charts);
        Assert.Equal(new[] { "Unrealized Gain", "Short Term Gain", "Long Term Gain" }, chart.Series.Select(x => x.Name));
        Assert.Equal(R(120), chart.Series[0].Values[0]);

        // with a holding period of a tenth of a year the March sale is long term
        var lt = Assert.Single(i.S.Run("investment-lots", o => o.Set("longTermYears", new Rational(1, 10))).GetData<InvestmentLotsReport>().Rows);
        Assert.Equal((R(0), R(200)), (lt.ShortTermGain, lt.LongTermGain));
        Assert.Empty(i.S.Run("investment-lots", o => o.Set("showChart", false)).Charts);
    }
}

public class TaxReportTests
{
    private static SampleBook TaxBook()
    {
        var s = new SampleBook();
        TaxInfo.SetEntityType(s.Book, "F1040");
        TaxInfo.SetTaxName(s.Book, "Household return");
        TaxInfo.Set(s.Salary, true, "N460");
        TaxInfo.Set(s.Interest, true, "N287");
        return s;
    }

    [Fact]
    public void Tax_info_is_kept_in_slots_and_described()
    {
        var s = TaxBook();
        Assert.Equal("N460", TaxInfo.GetCode(s.Salary));
        Assert.Equal("N460", s.Salary.Slots.Get<string>(WellKnownSlots.TaxCode));
        Assert.Equal("W-2(1): Salary or wages, self", TaxInfo.Describe(s.Salary));
        Assert.Equal("Sched B: Interest income", TaxInfo.Describe(s.Interest));
        Assert.Equal("", TaxInfo.Describe(s.Bank));
        s.Food.TaxRelated = true;
        Assert.Equal("Tax-related but has no tax code", TaxInfo.Describe(s.Food));
        TaxInfo.Set(s.Rent, false, "N283");
        Assert.Equal("Not tax-related; Sched A: Home mortgage interest (1098)", TaxInfo.Describe(s.Rent));
        TaxInfo.SetCode(s.Food, "N999");
        Assert.Equal("Invalid code 999 for tax type F1040", TaxInfo.Describe(s.Food));
        TaxInfo.SetCopyNumber(s.Salary, 2);
        Assert.Equal(2, TaxInfo.GetCopyNumber(s.Salary));
        Assert.Equal("W-2(2): Salary or wages, self", TaxInfo.Describe(s.Salary));
        TaxInfo.SetCopyNumber(s.Salary, 0);
        Assert.False(s.Salary.Slots.Contains(TaxInfo.CopySlot));
        Assert.Equal(1, TaxInfo.GetCopyNumber(s.Salary));
        TaxInfo.SetEntityType(s.Book, "");
        Assert.Equal("Tax entity type not specified", TaxInfo.Describe(s.Salary));
        Assert.False(s.Book.Slots.Contains(TaxInfo.EntityTypeSlot));

        Assert.Equal("Income", TaxInfo.PayerName(s.Salary, TaxInfo.Resolve(s.Salary)));       // W-2 codes name the parent as payer
        Assert.Equal("Interest", TaxInfo.PayerName(s.Interest, TaxInfo.Resolve(s.Interest)));
        TaxInfo.SetPayerNameSource(s.Salary, PayerNameSource.Current);
        Assert.Equal("Salary", TaxInfo.PayerName(s.Salary, TaxInfo.Resolve(s.Salary)));
    }

    [Fact]
    public void Tax_code_table_is_grouped_by_entity_and_account_type()
    {
        Assert.Equal(TaxCategoryGroup.Asset, TaxCodeTable.GroupOf(AccountType.Stock));
        Assert.Equal(TaxCategoryGroup.LiabilityEquity, TaxCodeTable.GroupOf(AccountType.Equity));
        Assert.Equal(TaxCategoryGroup.None, TaxCodeTable.GroupOf(AccountType.Trading));
        Assert.NotNull(TaxCodeTable.Default.Find("", TaxCategoryGroup.Income, "N287"));           // empty entity type = F1040
        Assert.Null(TaxCodeTable.Default.Find("F1040", TaxCategoryGroup.Expense, "N287"));
        Assert.Contains(TaxCodeTable.Default.For("F1040", TaxCategoryGroup.Expense), c => c.Code == "N521");
        Assert.All(new[] { TaxCategoryGroup.Income, TaxCategoryGroup.Expense, TaxCategoryGroup.Asset, TaxCategoryGroup.LiabilityEquity },
            g => Assert.NotNull(TaxCodeTable.Default.Find("F1065", g, TaxCodeTable.ReportOnlyCode)));
        var table = new TaxCodeTable().Register(new TaxCode("F1040", TaxCategoryGroup.Income, "N900", "Form X", "Custom",
            Lines: new[] { (2025, "7b"), (2020, "7") }, LastYear: 2027));
        var code = table.Find("F1040", TaxCategoryGroup.Income, "N900")!;
        Assert.Equal("7b", code.LineFor(2026));
        Assert.Equal("7", code.LineFor(2021));
        Assert.Equal("", code.LineFor(2019));
    }

    [Fact]
    public void Tax_report_sums_tax_related_accounts_by_form()
    {
        var s = TaxBook();
        s.Food.TaxRelated = true;                                        // no code: reported as a notice, not as a line
        TaxInfo.Set(s.Rent, true, TaxCodeTable.ReportOnlyCode);         // N000 never takes part
        var r = s.Run("tax-schedule", o => { o.Set("period", TaxPeriod.FromTo); o.Set("from", D(1, 1)); o.Set("to", D(6, 15)); });
        var d = r.GetData<TaxReportData>();
        Assert.Equal(2026, d.TaxYear);
        Assert.Equal(new[] { "N287", "N460" }, d.Lines.Select(l => l.Code.Code));         // sorted by form: Sched B, W-2
        Assert.Equal((R(25), R(25)), (d.Lines[0].Amount, d.Lines[0].DisplayAmount));
        Assert.Equal(R(6000), d.Lines[1].Amount);                        // income exports positive
        Assert.Equal(2, d.Lines[1].Details.Count);
        Assert.Equal("Assets:Bank", d.Lines[1].Details[0].Transfer);
        Assert.Contains(r.Notices, n => n.Contains("Expenses:Food") && n.Contains("no tax code"));
        Assert.StartsWith("Household return", r.Subtitle);
        var w2 = r.Sections.Single(x => x.Title == "W-2 (1)");
        Assert.Equal(R(6000), w2.Rows.Last().Cells[^1].Value);
        Assert.Equal(2, w2.Rows.Count(x => x.SplitId is not null));

        var brief = s.Run("tax-schedule", o => { o.Set("period", TaxPeriod.FromTo); o.Set("suppressDetail", true); o.Set("briefNames", true); });
        var b = brief.Sections.Single(x => x.Title == "W-2 (1)");
        Assert.Equal(2, b.Rows.Count);                                   // heading and the account
        Assert.Equal("Salary", b.Rows[1].Cells[0].Text);

        var onlyInterest = s.Run("tax-schedule", o => { o.Set("period", TaxPeriod.FromTo); o.Set("accounts", new[] { s.Interest }); }).GetData<TaxReportData>();
        Assert.Equal("N287", Assert.Single(onlyInterest.Lines).Code.Code);
        var parent = s.Run("tax-schedule", o => { o.Set("period", TaxPeriod.FromTo); o.Set("accounts", new[] { s.Income }); }).GetData<TaxReportData>();
        Assert.Equal(2, parent.Lines.Count);                             // sub-accounts of the selection are included
    }

    [Fact]
    public void Tax_report_expenses_export_negative_and_estimated_tax_uses_special_dates()
    {
        var s = TaxBook();
        var fedTax = s.Book.CreateAccount("Federal Tax", AccountType.Expense, parent: s.Expenses);
        TaxInfo.Set(fedTax, true, "N521");
        s.Book.Post(D(1, 15), "Q4 2025 estimate", (fedTax, 400), (s.Bank, -400));
        s.Book.Post(D(4, 15), "Q1 estimate", (fedTax, 500), (s.Bank, -500));
        s.Book.Post(D(1, 10, 2027), "Q4 estimate", (fedTax, 700), (s.Bank, -700));

        var year = TaxReports.Compute(s.Book, D(1, 1), D(12, 31));
        var line = year.Lines.Single(l => l.Code.Code == "N521");
        Assert.Equal((D(3, 1), D(1, 15, 2027)), (line.From, line.To));     // the January payment belongs to the year before
        Assert.Equal(R(-1200), line.Amount);
        Assert.Equal(R(1200), line.DisplayAmount);
        Assert.Equal(new[] { R(-500), R(-700) }, line.Details.Select(x => x.Amount));

        var plain = TaxReports.Compute(s.Book, D(1, 1), D(12, 31), specialDates: false);
        Assert.Equal(R(-900), plain.Lines.Single(l => l.Code.Code == "N521").Amount);
        var partial = TaxReports.Compute(s.Book, D(1, 1), D(6, 30));       // not a full calendar year: no special dates
        Assert.Equal(R(-900), partial.Lines.Single(l => l.Code.Code == "N521").Amount);
    }

    [Fact]
    public void Tax_report_beginning_balance_codes_and_foreign_amounts()
    {
        var s = TaxBook();
        TaxInfo.Set(s.Cash, true, "N440");                               // beginning balance only
        s.Book.Post(D(12, 30, 2025), "Float", (s.Cash, 75), (s.Opening, -75));
        var d = TaxReports.Compute(s.Book, D(1, 1), D(6, 15));
        var cash = d.Lines.Single(l => l.Account == s.Cash);
        Assert.Equal(R(75), cash.DisplayAmount);                         // balance on 31 December, not the 100 added in April
        Assert.Equal(R(-75), cash.Amount);                               // assets export negative
        Assert.Empty(cash.Details);

        // a euro income account: converted with the price nearest the transaction, or the report date
        var euroInterest = s.Book.CreateAccount("Euro Interest", AccountType.Income, s.Eur, s.Income);
        TaxInfo.Set(euroInterest, true, "N287");
        var t = s.Book.NewTransaction(s.Eur, D(3, 2), "Zinsen");
        t.AddSplit(s.EuroBank, 10, 10);
        t.AddSplit(euroInterest, -10, -10);
        t.Commit();
        var near = TaxReports.Compute(s.Book, D(1, 1), D(6, 15)).Lines.Single(l => l.Account == euroInterest);
        Assert.Equal(R(11), near.Amount);                                // 10 EUR x 1.10
        var atEnd = TaxReports.Compute(s.Book, D(1, 1), D(6, 15), conversion: TaxConversionDate.NearestReportDate).Lines.Single(l => l.Account == euroInterest);
        Assert.Equal(R(12), atEnd.Amount);
        Assert.False(TaxReports.Compute(s.Book, D(1, 1), D(6, 15)).MissingPrices);
    }

    [Theory]
    [InlineData(TaxPeriod.FromTo, 2026, 2, 3, 2026, 4, 5)]
    [InlineData(TaxPeriod.FirstQuarter, 2026, 1, 1, 2026, 3, 31)]
    [InlineData(TaxPeriod.SecondQuarter, 2026, 4, 1, 2026, 5, 31)]
    [InlineData(TaxPeriod.ThirdQuarter, 2026, 6, 1, 2026, 8, 31)]
    [InlineData(TaxPeriod.FourthQuarter, 2026, 9, 1, 2026, 12, 31)]
    [InlineData(TaxPeriod.LastYear, 2025, 1, 1, 2025, 12, 31)]
    [InlineData(TaxPeriod.LastYearSecondQuarter, 2025, 4, 1, 2025, 5, 31)]
    [InlineData(TaxPeriod.LastYearFourthQuarter, 2025, 9, 1, 2025, 12, 31)]
    public void Tax_periods(TaxPeriod period, int y1, int m1, int d1, int y2, int m2, int d2) =>
        Assert.Equal((new DateOnly(y1, m1, d1), new DateOnly(y2, m2, d2)), TaxReports.ResolvePeriod(period, D(6, 15), D(2, 3), D(4, 5)));

    [Fact]
    public void Automatic_tax_period_is_last_year_until_mid_april()
    {
        Assert.Equal((D(1, 1, 2025), D(12, 31, 2025)), TaxReports.ResolvePeriod(TaxPeriod.Auto, D(4, 15), D(2, 3), D(4, 5)));
        Assert.Equal((D(2, 3), D(4, 5)), TaxReports.ResolvePeriod(TaxPeriod.Auto, D(4, 16), D(2, 3), D(4, 5)));
    }

    [Fact]
    public void Txf_export_writes_v042_records()
    {
        var s = TaxBook();
        var fedTax = s.Book.CreateAccount("Federal Tax", AccountType.Expense, parent: s.Expenses);
        TaxInfo.Set(fedTax, true, "N521");
        s.Book.Post(D(4, 15), "Q1 estimate", (fedTax, 500), (s.Bank, -500));
        var r = s.Run("tax-schedule", o => { o.Set("period", TaxPeriod.FromTo); o.Set("from", D(1, 1)); o.Set("to", D(6, 15)); });
        string txf = ReportRegistry.Default.Export(r, "txf");
        var lines = txf.Split("\r\n");
        Assert.Equal(new[] { "V042", "AAccountingSoftware 1.0", "D06/15/2026", "^" }, lines.Take(4));
        // forms sort F1040, Sched B, W-2
        Assert.Equal(new[] { "TD", "N521", "C1", "L1", "D04/15/2026", "$-500.00", "P" }, lines.Skip(4).Take(7));     // format 6 detail record; no payer line text for N521
        Assert.StartsWith("X04/15/2026 Expenses:Federal Tax", lines[11]);
        Assert.Equal("^", lines[12]);
        Assert.Equal(new[] { "TS", "N287", "C1", "L1", "$25.00", "PInterest", "^" }, lines.Skip(13).Take(7));          // format 3 carries the payer
        Assert.Equal(new[] { "TS", "N460", "C1", "L1", "$6000.00", "^" }, lines.Skip(20).Take(6));                      // format 1
        Assert.EndsWith("^\r\n", txf);
        Assert.DoesNotContain("\n", txf.Replace("\r\n", ""));
    }

    [Fact]
    public void Txf_payer_counter_and_missing_entity_type()
    {
        var s = TaxBook();
        var bondInterest = s.Book.CreateAccount("Bond Interest", AccountType.Income, parent: s.Income);
        TaxInfo.Set(bondInterest, true, "N287");
        s.Book.Post(D(2, 2), "Coupon", (s.Bank, 40), (bondInterest, -40));
        var d = TaxReports.Compute(s.Book, D(1, 1), D(6, 15));
        var interest = d.Lines.Where(l => l.Code.Code == "N287").ToList();
        Assert.Equal(new[] { ("Bond Interest", 1), ("Interest", 2) }, interest.Select(l => (l.Payer, l.PayerIndex)));     // a new payer of the same code increments L
        string txf = TaxReports.ToTxf(d);
        Assert.Contains("N287\r\nC1\r\nL2\r\n$25.00\r\nPInterest", txf);

        TaxInfo.SetEntityType(s.Book, "");
        Assert.Equal("", TaxReports.ToTxf(TaxReports.Compute(s.Book, D(1, 1), D(6, 15))));
        TaxInfo.SetEntityType(s.Book, "Other");
        Assert.Equal("", TaxReports.ToTxf(TaxReports.Compute(s.Book, D(1, 1), D(6, 15))));
        var none = new SampleBook().Run("tax-schedule");
        Assert.Contains(none.Notices, n => n.StartsWith("No Tax Related accounts"));
    }
}
