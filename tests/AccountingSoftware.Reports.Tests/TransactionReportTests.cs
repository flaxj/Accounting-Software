using AccountingSoftware.Core;
using static AccountingSoftware.Reports.Tests.SampleBook;

namespace AccountingSoftware.Reports.Tests;

public class TransactionReportTests
{
    private static List<string> Labels(ReportResult r) => r.Sections[0].Rows.Select(x => x.Cells[0].Text ?? "").ToList();
    private static List<ReportRow> Kind(ReportResult r, RowKind kind) => r.Sections[0].Rows.Where(x => x.Kind == kind).ToList();
    private static int Col(ReportResult r, string key) => r.Sections[0].Columns.FindIndex(c => c.Key == key || c.Heading == key);

    [Fact]
    public void Default_report_groups_by_account_with_debit_and_credit_columns()
    {
        var s = new SampleBook();
        var r = s.Run("transaction-report", o => o.Set("accounts", new[] { s.Bank }));
        var d = r.GetData<TransactionReportData>();
        Assert.Equal(7, d.Splits.Count);                                // the opening entry of 31 December is before the period
        Assert.All(d.Splits, x => Assert.Same(s.Bank, x.Account));
        Assert.Equal(new[] { "Debit", "Credit" }, r.Sections[0].Columns.TakeLast(2).Select(c => c.Heading));
        var first = Kind(r, RowKind.Data)[0];
        Assert.Equal(D(1, 15), first.Cells[0].Date);
        Assert.Equal("Salary January", first.Cells[Col(r, "Description")].Text);
        Assert.Equal("Salary", first.Cells[Col(r, "Transfer from/to")].Text);
        Assert.Equal(R(3000), first.Cells[Col(r, "Debit")].Value);
        Assert.Equal(first.SplitId, d.Splits[0].Id);
        Assert.Equal(first.TransactionId, d.Splits[0].Transaction.Id);
        // subtotal and grand total are the net of debits and credits, shown on the debit side
        var sub = Assert.Single(d.Subtotals);
        Assert.Equal("Assets:Bank", sub.Label);
        Assert.Equal(R(4175), d.GrandTotal.Columns[^2].Get(s.Usd) - d.GrandTotal.Columns[^1].Get(s.Usd));
        Assert.Contains("Total For Assets:Bank", Labels(r));
        Assert.Contains("Grand Total", Labels(r));
    }

    [Fact]
    public void Date_sort_with_monthly_subtotals_and_single_amount_column()
    {
        var s = new SampleBook();
        var r = s.Run("transaction-report", o =>
        {
            o.Set("accounts", new[] { s.Bank, s.Food }); o.Set("primaryKey", TrepSortKey.Date); o.Set("amount", AmountDisplay.Single);
        });
        var d = r.GetData<TransactionReportData>();
        Assert.Equal(new[] { "January 2026", "February 2026", "March 2026", "April 2026", "May 2026" }, d.Subtotals.Select(x => x.Label));
        // January: +3,000 salary, -200 bank, +200 food
        Assert.Equal(R(3000), d.Subtotals[0].Columns[0].Get(s.Usd));
        Assert.Equal(R(-850), d.Subtotals[1].Columns[0].Get(s.Usd));     // -1,000 rent, +150 restaurant (paid by card)
        Assert.Equal(R(4525), d.Total("amount", s.Usd));                 // bank +4,175 and food +350
        Assert.Equal(new[] { "January 2026", "February 2026", "March 2026", "April 2026", "May 2026" }, Kind(r, RowKind.Header).Select(x => x.Cells[0].Text));
        Assert.Equal("from,2026-01-01\nto,2026-06-15\nAmount,4525.00,USD\n", ReportRegistry.Default.Export(r, "totals-csv").Replace("\r\n", "\n"));
    }

    [Theory]
    [InlineData(DateSubtotal.Quarterly, "2026 Q1")]
    [InlineData(DateSubtotal.Yearly, "2026")]
    [InlineData(DateSubtotal.Daily, "2026-01-15")]
    public void Date_subtotal_buckets(DateSubtotal bucket, string firstLabel)
    {
        var s = new SampleBook();
        var d = s.Run("transaction-report", o =>
        {
            o.Set("accounts", new[] { s.Bank }); o.Set("primaryKey", TrepSortKey.Date); o.Set("primaryDateSubtotal", bucket);
        }).GetData<TransactionReportData>();
        Assert.Equal(firstLabel, d.Subtotals[0].Label);
    }

    [Fact]
    public void Sorting_by_amount_descending_and_secondary_key()
    {
        var s = new SampleBook();
        var d = s.Run("transaction-report", o =>
        {
            o.Set("accounts", new[] { s.Bank }); o.Set("primaryKey", TrepSortKey.Amount); o.Set("primaryOrder", SortDirection.Descending);
            o.Set("secondaryKey", TrepSortKey.Date); o.Set("secondaryOrder", SortDirection.Descending);
        }).GetData<TransactionReportData>();
        Assert.Equal(new[] { R(3000), R(3000), R(25), R(-100), R(-200), R(-550), R(-1000) }, d.Splits.Select(x => x.Amount));
        Assert.Equal(D(5, 5), d.Splits[0].Transaction.PostedDate);       // equal amounts: the later date first
        Assert.Empty(d.Subtotals);                                        // amount is not a grouping key

        var byDescription = s.Run("transaction-report", o => { o.Set("accounts", new[] { s.Bank }); o.Set("primaryKey", TrepSortKey.Description); })
            .GetData<TransactionReportData>();
        Assert.Equal("Bank interest", byDescription.Splits[0].Transaction.Description);
        Assert.Equal("Salary May", byDescription.Splits[^1].Transaction.Description);
    }

    [Fact]
    public void Secondary_subtotals_nest_inside_primary_groups()
    {
        var s = new SampleBook();
        var d = s.Run("transaction-report", o =>
        {
            o.Set("accounts", new[] { s.Bank, s.Food }); o.Set("secondaryKey", TrepSortKey.Date); o.Set("secondarySubtotal", true);
            o.Set("secondaryDateSubtotal", DateSubtotal.Quarterly); o.Set("amount", AmountDisplay.Single);
        }).GetData<TransactionReportData>();
        Assert.Equal(new[] { "2026 Q1", "2026 Q2", "Assets:Bank", "2026 Q1", "Expenses:Food" }, d.Subtotals.Select(x => x.Label));
        Assert.Equal(new[] { 2, 2, 1, 2, 1 }, d.Subtotals.Select(x => x.Level));
        Assert.Equal(R(1275), d.Subtotals[0].Columns[0].Get(s.Usd));      // 3,000 - 200 - 1,000 - 550 + 25
        Assert.Equal(R(2900), d.Subtotals[1].Columns[0].Get(s.Usd));
        Assert.Equal(R(4175), d.Subtotals[2].Columns[0].Get(s.Usd));
        Assert.Equal(R(350), d.Subtotals[4].Columns[0].Get(s.Usd));
    }

    [Fact]
    public void Filters_by_text_account_date_and_counterparty()
    {
        var s = new SampleBook();
        List<string> Run(Action<ReportOptions> configure) => s.Run("transaction-report", o => { o.Set("accounts", new[] { s.Bank }); configure(o); })
            .GetData<TransactionReportData>().Splits.Select(x => x.Transaction.Description).ToList();

        Assert.Equal(new[] { "Salary January", "Salary May" }, Run(o => o.Set("transactionFilter", "Salary")));
        Assert.Empty(Run(o => o.Set("transactionFilter", "salary")));                                             // case-sensitive by default
        Assert.Equal(2, Run(o => { o.Set("transactionFilter", "salary"); o.Set("transactionFilterCaseInsensitive", true); }).Count);
        Assert.Equal(5, Run(o => { o.Set("transactionFilter", "Salary"); o.Set("transactionFilterExclude", true); }).Count);
        Assert.Equal(new[] { "Groceries", "Rent February" }, Run(o => { o.Set("transactionFilter", "^(Gro|Rent)"); o.Set("transactionFilterRegex", true); }));
        Assert.Equal(new[] { "Rent February" }, Run(o => { o.Set("from", D(2, 1)); o.Set("to", D(2, 28)); }));
        Assert.Equal(new[] { "Groceries" }, Run(o => { o.Set("filterAccounts", new[] { s.Food }); o.Set("filterType", AccountFilterType.Include); }));
        Assert.Equal(6, Run(o => { o.Set("filterAccounts", new[] { s.Food }); o.Set("filterType", AccountFilterType.Exclude); }).Count);

        // the account name filter narrows the selected accounts
        var byName = s.Run("transaction-report", o => { o.Set("accounts", new[] { s.Bank, s.Food, s.Rent }); o.Set("accountNameFilter", "Food"); }).GetData<TransactionReportData>();
        Assert.Equal(2, byName.Splits.Count);
        Assert.All(byName.Splits, x => Assert.Same(s.Food, x.Account));
    }

    [Fact]
    public void Void_closing_and_reconcile_filters()
    {
        var s = new SampleBook();
        var voided = s.Book.Post(D(5, 10), "Mistake", (s.Food, 99), (s.Bank, -99));
        voided.Void("entered twice");
        var closing = s.Book.Post(D(6, 1), "Closing", (s.Food, -350), (s.Opening, 350));
        closing.Edit(t => t.IsClosing = true);
        s.Food.Splits[0].SetReconcileState(ReconcileState.Reconciled, D(1, 31));
        s.Food.Splits[1].SetReconcileState(ReconcileState.Cleared);
        TransactionReportData Run(Action<ReportOptions> configure) => s.Run("transaction-report", o => { o.Set("accounts", new[] { s.Food }); o.Set("amount", AmountDisplay.Single); configure(o); })
            .GetData<TransactionReportData>();

        Assert.Equal(new[] { "Groceries", "Restaurant" }, Run(_ => { }).Splits.Select(x => x.Transaction.Description));
        var onlyVoid = Run(o => o.Set("voidFilter", VoidFilter.VoidOnly));
        Assert.Equal("Mistake", Assert.Single(onlyVoid.Splits).Transaction.Description);
        Assert.Equal(R(99), onlyVoid.Total("amount", s.Usd));                // voided splits report their former amount
        Assert.Equal(3, Run(o => o.Set("voidFilter", VoidFilter.Both)).Splits.Count);
        Assert.Equal(3, Run(o => o.Set("closingFilter", ClosingFilter.IncludeBoth)).Splits.Count);
        Assert.Equal("Closing", Assert.Single(Run(o => o.Set("closingFilter", ClosingFilter.ClosingOnly)).Splits).Transaction.Description);
        Assert.Equal("Groceries", Assert.Single(Run(o => o.Set("reconcileFilter", ReconcileFilter.Reconciled)).Splits).Transaction.Description);
        Assert.Equal("Restaurant", Assert.Single(Run(o => o.Set("reconcileFilter", ReconcileFilter.Cleared)).Splits).Transaction.Description);
        Assert.Empty(Run(o => o.Set("reconcileFilter", ReconcileFilter.Unreconciled)).Splits);
    }

    [Fact]
    public void Sign_reversal_rules()
    {
        var s = new SampleBook();
        Rational Total(Account a, SignReverse rule) => s.Run("transaction-report", o =>
        {
            o.Set("accounts", new[] { a }); o.Set("amount", AmountDisplay.Single); o.Set("signReverse", rule);
        }).GetData<TransactionReportData>().Total("amount", s.Usd);
        Assert.Equal(R(-6000), Total(s.Salary, SignReverse.None));
        Assert.Equal(R(6000), Total(s.Salary, SignReverse.Global));           // book policy: credit accounts
        Assert.Equal(R(6000), Total(s.Salary, SignReverse.IncomeExpense));
        Assert.Equal(R(-350), Total(s.Food, SignReverse.IncomeExpense));
        Assert.Equal(R(350), Total(s.Food, SignReverse.CreditAccounts));
        Assert.Equal(R(150), Total(s.CreditCard, SignReverse.CreditAccounts));
        Assert.True(TransactionReportEngine.IsReversed(s.Salary, SignReverse.CreditAccounts));
        Assert.False(TransactionReportEngine.IsReversed(s.Bank, SignReverse.CreditAccounts));
    }

    [Fact]
    public void Multi_line_detail_lists_the_other_splits()
    {
        var s = new SampleBook();
        var r = s.Run("transaction-report", o => { o.Set("accounts", new[] { s.Food }); o.Set("detail", DetailLevel.MultiLine); o.Set("showAccountName", true); });
        var d = r.GetData<TransactionReportData>();
        Assert.Equal(2, d.Splits.Count);                                     // main rows only
        var data = r.Sections[0].Rows.Where(x => x.Kind == RowKind.Data).ToList();
        Assert.Equal(4, data.Count);
        Assert.Equal(s.Bank.Splits.First(x => x.Transaction.Description == "Groceries").Id, data[1].SplitId);
        Assert.Equal(R(350), d.GrandTotal.Columns[^2].Get(s.Usd));          // only the main splits are totalled
    }

    [Fact]
    public void Common_currency_converts_at_the_transaction_date()
    {
        var s = new SampleBook();
        var r = s.Run("transaction-report", o =>
        {
            o.Set("accounts", new[] { s.EuroBank }); o.Set("amount", AmountDisplay.Single); o.Set("commonCurrency", true); o.Set("showOriginalCurrency", true);
        });
        var d = r.GetData<TransactionReportData>();
        Assert.Equal(R(550), d.Total("amount", s.Usd));                      // 500 EUR at the 1 March price of 1.10
        Assert.Same(s.Usd, r.Currency);
        var raw = s.Run("transaction-report", o => { o.Set("accounts", new[] { s.EuroBank }); o.Set("amount", AmountDisplay.Single); });
        Assert.Equal(R(500), raw.GetData<TransactionReportData>().Total("amount", s.Eur));
        Assert.Contains("500.00 EUR", SampleBook.Text(raw));                 // foreign amounts carry their currency
    }

    [Fact]
    public void Running_balance_and_optional_columns()
    {
        var s = new SampleBook();
        var r = s.Run("transaction-report", o =>
        {
            o.Set("accounts", new[] { s.Bank }); o.Set("showAccountBalance", true); o.Set("showAccountCode", true); o.Set("showAccountName", true);
            o.Set("showNotes", true); o.Set("showEnteredDate", true); o.Set("showOtherAccountCode", true); o.Set("subtotalsOnly", false);
        });
        int balance = r.Sections[0].Columns.Count - 1;
        var rows = Kind(r, RowKind.Data);
        Assert.Equal(R(13000), rows[0].Cells[balance].Value);
        Assert.Equal(R(14175), rows[^1].Cells[balance].Value);

        var only = s.Run("transaction-report", o => { o.Set("accounts", new[] { s.Bank }); o.Set("subtotalsOnly", true); });
        Assert.Empty(Kind(only, RowKind.Data));
        Assert.NotEmpty(Kind(only, RowKind.Subtotal));
    }

    [Fact]
    public void Empty_selection_and_no_matches_explain_themselves()
    {
        var s = new SampleBook();
        Assert.Contains("No accounts selected", Assert.Single(s.Run("transaction-report").Notices));
        var none = s.Run("transaction-report", o => { o.Set("accounts", new[] { s.Bank }); o.Set("transactionFilter", "zzz"); });
        Assert.Contains(TransactionReportEngine.NoMatches, none.Notices);
    }

    // ------------------------------------------------------------------ general ledger, journal, reconciliation, GST

    [Fact]
    public void General_ledger_has_brought_forward_balances_and_running_balance()
    {
        var s = new SampleBook();
        var r = s.Run("general-ledger");
        var d = r.GetData<TransactionReportData>();
        Assert.True(d.LedgerShape);
        var rows = r.Sections[0].Rows;
        var header = rows.First(x => x.Kind == RowKind.Header);
        Assert.Equal("1010 Bank: Balance b/f", header.Cells[0].Text);
        Assert.Equal(R(10000), header.Cells[^1].Value);                      // balance before 1 January
        var data = Kind(r, RowKind.Data);
        Assert.Equal(R(13000), data[0].Cells[^1].Value);
        // credit accounts show their balance positive
        int salaryHeader = rows.FindIndex(x => x.Cells[0].Text == "4010 Salary: Balance b/f");
        Assert.Equal(R(3000), rows[salaryHeader + 1].Cells[^1].Value);
        Assert.Equal(R(6000), rows[salaryHeader + 2].Cells[^1].Value);
        // one group per account that has activity, in account-code order
        Assert.Equal(new[] { "1010 Bank", "1020 Cash", "1030 Euro Bank", "2010 Credit Card", "4010 Salary", "4020 Interest", "5010 Food", "5020 Rent" },
            d.Subtotals.Select(x => x.Label));
    }

    [Fact]
    public void General_journal_lists_every_transaction_with_its_splits()
    {
        var s = new SampleBook();
        var r = s.Run("general-journal", o => o.Set("showTotals", true));
        var d = r.GetData<TransactionReports.GeneralJournalData>();
        Assert.Equal(9, d.Transactions.Count);
        Assert.Equal(D(12, 31, 2025), d.Transactions[0].PostedDate);
        Assert.Equal(R(10000 + 3000 + 200 + 1000 + 150 + 25 + 100 + 3000), d.TotalDebits.Get(s.Usd));
        Assert.Equal(R(500), d.TotalDebits.Get(s.Eur));
        Assert.Equal(d.TotalDebits.Get(s.Usd) + 550, d.TotalCredits.Get(s.Usd));
        var rows = r.Sections[0].Rows.Where(x => x.Kind != RowKind.Spacer).ToList();
        Assert.Equal("Opening balance", rows[0].Cells[1].Text);
        Assert.Equal("Assets:Bank", rows[0].Cells[2].Text);
        Assert.Equal(R(10000), rows[0].Cells[3].Value);
        Assert.Equal("Equity:Opening Balances", rows[1].Cells[2].Text);
        Assert.Equal(R(10000), rows[1].Cells[4].Value);

        var limited = s.Run("general-journal", o => { o.Set("limitDates", true); o.Set("from", D(2, 1)); o.Set("to", D(2, 28)); });
        Assert.Equal(2, limited.GetData<TransactionReports.GeneralJournalData>().Transactions.Count);
        var filtered = s.Run("general-journal", o => o.Set("accounts", new[] { s.Salary }));
        Assert.Equal(2, filtered.GetData<TransactionReports.GeneralJournalData>().Transactions.Count);
    }

    [Fact]
    public void Reconciliation_report_groups_by_status_and_filters_by_reconcile_date()
    {
        var s = new SampleBook();
        var splits = s.Bank.Splits;                                  // opening, salary, groceries, rent, euros, interest, cash, salary
        splits[0].SetReconcileState(ReconcileState.Reconciled, D(12, 31, 2025));    // previous statement
        splits[1].SetReconcileState(ReconcileState.Reconciled, D(1, 31));
        splits[2].SetReconcileState(ReconcileState.Reconciled, D(1, 31));
        splits[3].SetReconcileState(ReconcileState.Cleared);
        var r = s.Run("reconciliation-report", o => { o.Set("accounts", new[] { s.Bank }); o.Set("from", D(1, 1)); o.Set("to", D(1, 31)); });
        var d = r.GetData<TransactionReportData>();
        Assert.Equal(new[] { "Reconciled", "Cleared", "Unreconciled" }, d.Subtotals.Select(x => x.Label));
        // reconciled items of the period only (the opening entry was reconciled before it); every open item is listed
        Assert.Equal(new[] { "Salary January", "Groceries", "Rent February", "Buy euros", "Bank interest", "Cash withdrawal", "Salary May" }, d.Splits.Select(x => x.Transaction.Description));
        Assert.Equal(new[] { "Funds In", "Funds Out" }, r.Sections[0].Columns.TakeLast(2).Select(c => c.Heading));
        Assert.Equal(R(2800), d.Subtotals[0].Columns[^2].Get(s.Usd) - d.Subtotals[0].Columns[^1].Get(s.Usd));
        Assert.Equal(R(-1000), d.Subtotals[1].Columns[^2].Get(s.Usd) - d.Subtotals[1].Columns[^1].Get(s.Usd));
        Assert.Contains(r.Sections[0].Columns, c => c.Heading == "Reconciled Date");
    }

    [Fact]
    public void Gst_statement_splits_gross_net_and_tax()
    {
        var b = new BusinessScenario();
        var r = b.S.Run("income-gst-statement", o => { o.Set("taxAccounts", new[] { b.Vat }); o.Set("from", D(1, 1)); o.Set("to", D(6, 15)); o.Set("showTaxPayable", true); o.Set("showNetBalance", true); });
        var d = r.GetData<TransactionReportData>();
        Assert.Equal(R(7025), d.Total("net-sales", b.S.Usd));               // 6,025 + 300 + 500 + 200
        Assert.Equal(R(60), d.Total("tax-sales", b.S.Usd));
        Assert.Equal(R(7085), d.Total("gross-sales", b.S.Usd));
        Assert.Equal(R(1550), d.Total("net-purchases", b.S.Usd));
        Assert.Equal(R(0), d.Total("tax-purchases", b.S.Usd));
        Assert.Equal(R(60), d.Total("tax-payable", b.S.Usd));
        Assert.Equal(R(7025 - 1550), d.Total("net-balance", b.S.Usd));
        Assert.Equal(10, d.Splits.Count);                                    // one row per transaction; payments are left out
        Assert.DoesNotContain(d.Splits, x => x.Transaction.Slots.Get<string>(WellKnownSlots.BusinessTransactionType) == "payment");
        Assert.Contains("Tax on Sales,60.00,USD", ReportRegistry.Default.Export(r, "totals-csv"));

        var setup = b.S.Run("income-gst-statement");
        Assert.Contains("No tax accounts selected", Assert.Single(setup.Notices));
    }

    [Fact]
    public void Gst_uk_vat_boxes()
    {
        var b = new BusinessScenario();
        var d = b.S.Run("income-gst-statement", o =>
        {
            o.Set("taxAccounts", new[] { b.Vat }); o.Set("from", D(1, 1)); o.Set("to", D(6, 15)); o.Set("format", TransactionReports.GstFormat.UkVat);
            o.Set("salesAccounts", new[] { b.Sales }); o.Set("purchaseAccounts", new[] { b.Supplies });
        }).GetData<TransactionReportData>();
        Assert.Equal(9, d.Columns.Count);
        Assert.Equal(new[] { R(60), R(0), R(60), R(0), R(60), R(1000), R(200), R(0), R(0) }, d.GrandTotal.Columns.Select(c => c.Get(b.S.Usd)));
    }
}
