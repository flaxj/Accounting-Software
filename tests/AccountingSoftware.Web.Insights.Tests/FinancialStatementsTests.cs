using AccountingSoftware.Reports;
using AccountingSoftware.Web.Insights.Pages.Reports;

namespace AccountingSoftware.Web.Insights.Tests;

/// <summary>Options of the main statements, with the figures checked against the engine and the kernel.</summary>
public class FinancialStatementsTests : InsightsTest
{
    private static bool IsAsset(Account a) => a.Type is AccountType.Bank or AccountType.Cash or AccountType.Asset or AccountType.Stock or AccountType.Mutual or AccountType.Receivable or AccountType.Currency;
    private static bool IsLiability(Account a) => a.Type is AccountType.Liability or AccountType.Credit or AccountType.Payable;
    private static bool IsProfitAndLoss(Account a) => a.Type is AccountType.Income or AccountType.Expense;

    [Fact]
    public void Balance_sheet_at_a_chosen_date_balances_and_matches_the_ledger()
    {
        LoadDemoCompany(user: "manager");
        RenderPage<BalanceSheet>();
        Assert.Equal("Balanced", Tile("Check"));
        string assetsToday = Tile("Total assets");

        SetFixedDate("Balance Sheet Date", YearEnd);
        SelectOption("Price Source", "Average cost");

        var d = Read(book =>
        {
            var data = Registry.Run(book, "balance-sheet", o => o.Set("date", YearEnd).Set("priceSource", ExchangeSource.AverageCost)).GetData<BalanceSheetData>();
            return (data.TotalAssets, data.TotalLiabilities, data.TotalEquity, data.TotalLiabilitiesAndEquity, data.RetainedEarnings);
        });
        // the kernel's own figures: at average cost every holding is carried at what was posted to it
        Rational assets = PostedValue(IsAsset, null, YearEnd), liabilities = -PostedValue(IsLiability, null, YearEnd);
        Assert.Equal(assets, d.TotalAssets);
        Assert.Equal(liabilities, d.TotalLiabilities);
        Assert.Equal(assets - liabilities, d.TotalEquity);
        Assert.Equal(d.TotalAssets, d.TotalLiabilities + d.TotalEquity);

        Assert.Equal(Usd(assets), Tile("Total assets"));
        Assert.NotEqual(assetsToday, Tile("Total assets"));
        Assert.Equal(Usd(liabilities), Tile("Total liabilities"));
        Assert.Equal(Usd(assets - liabilities), Tile("Total equity"));
        Assert.Equal("At " + Money.Date(YearEnd), TileNote("Total assets"));
        Assert.Equal("Retained earnings " + Plain(d.RetainedEarnings), TileNote("Total equity"));
        Assert.Equal("Balanced", Tile("Check"));
        Assert.Equal("Assets equal liabilities plus equity.", TileNote("Check"));

        // the report itself prints the same totals
        Assert.Contains(Plain(assets), SectionRow("assets", "Total Assets")[^1]);
        Assert.Contains(Plain(liabilities), SectionRow("liabilities", "Total Liabilities")[^1]);
        Assert.Contains(Plain(assets - liabilities), SectionRow("equity", "Total Equity")[^1]);
        Assert.Contains(Money.Date(YearEnd), Find("article.report .report-subtitle").TextContent);
        AssertNoErrors();
    }

    [Fact]
    public void Balance_sheet_comparison_columns_add_earlier_dates_and_a_chart()
    {
        LoadDemoCompany(user: "manager");
        RenderPage<BalanceSheet>();
        SetFixedDate("Balance Sheet Date", YearEnd);
        Assert.False(Exists("svg[aria-label='Assets, liabilities and equity at the comparison dates']"));
        int rowsDeep = SectionRows("assets").Count;

        Fill("Comparison columns (earlier dates)", "1");

        var (now, before) = Read(book =>
        {
            var data = Registry.Run(book, "balance-sheet", o => o.Set("date", YearEnd).Set("compareColumns", 1)).GetData<BalanceSheetData>();
            return (data.TotalAssets, data.Comparatives.Single().TotalAssets);
        });
        Assert.True(Exists("svg[aria-label='Assets, liabilities and equity at the comparison dates']"));
        var total = SectionRow("assets", "Total Assets");
        Assert.Contains(total, c => c.Contains(Plain(now)));
        Assert.Contains(total, c => c.Contains(Plain(before)));
        Assert.NotEqual(now, before);
        var headings = FindAll("[data-section='assets'] thead th").Select(h => Norm(h.TextContent)).ToList();
        Assert.Contains(Money.Date(YearEnd), headings);
        Assert.Contains(Money.Date(YearEnd.AddYears(-1)), headings);
        Assert.Equal(Usd(now), Tile("Total assets"));

        Fill("Levels of Subaccounts (0 = all)", "1");
        Assert.True(SectionRows("assets").Count < rowsDeep, "Depth 1 shows as many asset rows as depth 3.");
        Assert.Equal(Usd(now), Tile("Total assets"));

        // an invalid value is refused under the field and the report keeps its figures
        Fill("Comparison columns (earlier dates)", "99");
        Assert.NotNull(FieldError("Comparison columns (earlier dates)"));
        Assert.Equal(Usd(now), Tile("Total assets"));
        AssertNoErrorPanel();
    }

    [Fact]
    public void Income_statement_of_the_financial_year_matches_the_ledger_and_its_own_total()
    {
        LoadDemoCompany(user: "manager");
        RenderPage<IncomeStatement>();

        SetFixedDate("Start Date", YearStart);
        SetFixedDate("End Date", YearEnd);

        var d = Read(book =>
        {
            var data = Registry.Run(book, "income-statement", o => o.Set("from", YearStart).Set("to", YearEnd)).GetData<IncomeStatementData>();
            return (data.TotalRevenue, data.TotalExpenses, data.TotalTrading, data.NetIncome);
        });
        // kernel: income is credit-normal, so the year's result is minus everything posted to income and expense accounts
        Rational revenue = -PostedValue(a => a.Type == AccountType.Income, YearStart, YearEnd);
        Rational expenses = PostedValue(a => a.Type == AccountType.Expense, YearStart, YearEnd);
        Assert.Equal(revenue, d.TotalRevenue);
        Assert.Equal(expenses, d.TotalExpenses);
        Assert.Equal(revenue - expenses, d.NetIncome);
        Assert.True(d.NetIncome.IsPositive);

        Assert.Equal(Usd(revenue), Tile("Revenue"));
        Assert.Equal(Usd(expenses), Tile("Expenses"));
        Assert.Equal(Usd(revenue - expenses), Tile("Net income"));
        Assert.Equal(Money.Date(YearStart) + " to " + Money.Date(YearEnd), TileNote("Revenue"));
        Assert.Equal(Ui.Percent(d.NetIncome / d.TotalRevenue, 1), Tile("Net margin"));

        // the statement's last line is the same net income, and the totals above it add up to it
        Assert.Contains(Plain(d.NetIncome), SectionRow("net", "Net income for Period")[^1]);
        Assert.Contains(Plain(revenue), SectionRow("revenue", "Total Revenue")[^1]);
        Assert.Contains(Plain(expenses), SectionRow("expenses", "Total Expenses")[^1]);

        // the balance sheet agrees: equity grew by the year's net income less what the owners took out or put in
        Rational equityAccounts = -PostedValue(a => a.Type == AccountType.Equity, YearStart, YearEnd);
        Rational netAssets = PostedValue(a => IsAsset(a) || IsLiability(a), YearStart, YearEnd);
        Assert.Equal(d.NetIncome + equityAccounts, netAssets);
        AssertNoErrors();
    }

    [Fact]
    public void Income_statement_period_presets_and_comparison_periods()
    {
        LoadDemoCompany(user: "manager");
        RenderPage<IncomeStatement>();

        SelectOption("Period preset", "Previous year");
        DateOnly from = new(Today.Year - 1, 1, 1), to = new(Today.Year - 1, 12, 31);
        Assert.Equal(Money.Date(from) + " to " + Money.Date(to), TileNote("Revenue"));
        Assert.Equal("StartPreviousYear", ValueOf("Start Date"));
        Assert.Equal("EndPreviousYear", ValueOf("End Date"));
        Rational net = Read(book => Registry.Run(book, "income-statement", o => o.Set("from", from).Set("to", to)).GetData<IncomeStatementData>().NetIncome);
        Assert.Equal(Usd(net), Tile(net.IsNegative ? "Net loss" : "Net income"));

        Fill("Comparison columns (earlier periods)", "1");
        var (current, earlier) = Read(book =>
        {
            var data = Registry.Run(book, "income-statement", o => o.Set("from", RelativeDate.StartPreviousYear).Set("to", RelativeDate.EndPreviousYear).Set("compareColumns", 1)).GetData<IncomeStatementData>();
            return (data.NetIncome, data.Comparatives.Single().NetIncome);
        });
        Assert.Equal(net, current);
        Assert.True(Exists("svg[aria-label='Revenue, expenses and net income by period']"));
        var row = SectionRow("net", "Net income for Period");
        Assert.Contains(row, c => c.Contains(Plain(current)));
        Assert.Contains(row, c => c.Contains(Plain(earlier)));

        Click("Defaults");
        Assert.False(Exists("svg[aria-label='Revenue, expenses and net income by period']"));
        Assert.Equal("StartAccountingPeriod", ValueOf("Start Date"));
        Assert.Equal("0", ValueOf("Comparison columns (earlier periods)"));
        AssertNoErrors();
    }

    [Fact]
    public void Trial_balance_debits_equal_credits_in_every_variant()
    {
        LoadDemoCompany(user: "manager");
        RenderPage<TrialBalance>();

        SetFixedDate("Start of Adjusting/Closing", YearStart);
        SetFixedDate("Date of Report", YearEnd);

        var d = Read(book =>
        {
            var data = Registry.Run(book, "trial-balance", o => o.Set("from", YearStart).Set("to", YearEnd)).GetData<TrialBalanceData>();
            return (Debit: data.Totals.Columns[0].Debit ?? Rational.Zero, Credit: data.Totals.Columns[0].Credit ?? Rational.Zero, Rows: data.Rows.Count);
        });
        // kernel: every account's balance at the date on its side
        var (debits, credits) = Read(book =>
        {
            Rational dr = Rational.Zero, cr = Rational.Zero;
            foreach (var a in book.Accounts)
            {
                var balance = a.Splits.Where(s => s.Transaction.PostedDate <= YearEnd).Aggregate(Rational.Zero, (sum, s) => sum + s.Value);
                if (balance.IsPositive) dr += balance; else cr -= balance;
            }
            return (dr, cr);
        });
        Assert.Equal(debits, credits);
        Assert.Equal(debits, d.Debit);
        Assert.Equal(credits, d.Credit);

        Assert.Equal(Usd(debits), Tile("Total debits"));
        Assert.Equal(Usd(credits), Tile("Total credits"));
        Assert.Equal(Tile("Total debits"), Tile("Total credits"));
        Assert.Equal("Balanced", Tile("Check"));
        Assert.Equal("Debits equal credits.", TileNote("Check"));
        Assert.Equal(d.Rows.ToString(), Tile("Accounts"));
        var totals = SectionRows("trial-balance").Last(r => r.Any(c => c.Contains(Plain(debits))));
        Assert.Equal(2, totals.Count(c => c.Contains(Plain(debits))));

        // work sheet: five debit/credit pairs, each balanced, and the income statement columns give the year's net income
        SelectOption("Report variation", "Work sheet");
        var sheet = Read(book =>
        {
            var data = Registry.Run(book, "trial-balance", o => o.Set("from", YearStart).Set("to", YearEnd).Set("variant", TrialBalanceVariant.WorkSheet)).GetData<TrialBalanceData>();
            var net = Registry.Run(book, "income-statement", o => o.Set("from", YearStart).Set("to", YearEnd)).GetData<IncomeStatementData>().NetIncome;
            return (Groups: data.ColumnGroups.ToList(), Balanced: data.BalancedTotals!.Columns.Select(c => (c.Debit, c.Credit)).ToList(),
                    NetIncome: data.NetIncome!.Columns.Select(c => (c.Debit, c.Credit)).ToList(), Net: net, Debit: data.Totals.Columns[0].Debit ?? Rational.Zero, Credit: data.Totals.Columns[0].Credit ?? Rational.Zero);
        });
        Assert.Equal(5, sheet.Groups.Count);
        foreach (string group in sheet.Groups) AssertText(group);
        Assert.All(sheet.Balanced, c => Assert.Equal(c.Debit ?? Rational.Zero, c.Credit ?? Rational.Zero));
        Assert.Contains(sheet.NetIncome, c => c.Debit == sheet.Net || c.Credit == sheet.Net);
        Assert.Equal(sheet.Debit, sheet.Credit);
        Assert.Equal(Usd(sheet.Debit), Tile("Total debits"));
        Assert.Equal("Balanced", Tile("Check"));
        Assert.Contains(SectionRows("trial-balance"), r => r.Count(c => c.Contains(Plain(sheet.Net))) >= 2);

        SelectOption("Report variation", "Pre adjusting");
        Assert.Equal("Balanced", Tile("Check"));
        AssertNoErrors();
    }

    [Fact]
    public void Cash_flow_of_the_year_explains_the_change_of_the_selected_accounts()
    {
        LoadDemoCompany(user: "manager");
        RenderPage<CashFlow>();

        SetFixedDate("Start Date", YearStart);
        SetFixedDate("End Date", YearEnd);

        var all = Read(book =>
        {
            var data = Registry.Run(book, "cash-flow", o => o.Set("from", YearStart).Set("to", YearEnd)).GetData<CashFlowData>();
            return (data.TotalIn, data.TotalOut, data.Difference, Accounts: data.Accounts.Select(a => a.Id).ToHashSet());
        });
        Assert.Equal(Usd(all.TotalIn), Tile("Money in"));
        Assert.Equal(Usd(all.TotalOut), Tile("Money out"));
        Assert.Equal(Usd(all.TotalIn - all.TotalOut), Tile("Difference"));
        Assert.Equal(all.Accounts.Count + " accounts selected", TileNote("Difference"));
        // kernel: money in less money out is what the selected accounts gained in the period
        Assert.Equal(PostedValue(a => all.Accounts.Contains(a.Id), YearStart, YearEnd), all.Difference);

        // only the checking account
        ChooseAccounts(".card.no-print", Checking);
        Guid checking = AccountId(Checking);
        var one = Read(book =>
        {
            var data = Registry.Run(book, "cash-flow", o => o.Set("from", YearStart).Set("to", YearEnd).Set("accounts", new[] { checking })).GetData<CashFlowData>();
            return (data.TotalIn, data.TotalOut, data.Difference);
        });
        Rational change = PostedValue(a => a.Id == checking, YearStart, YearEnd);
        Assert.Equal(change, one.Difference);
        Assert.NotEqual(all.TotalIn, one.TotalIn);
        Assert.Equal(Usd(one.TotalIn), Tile("Money in"));
        Assert.Equal(Usd(one.TotalOut), Tile("Money out"));
        Assert.Equal(Usd(change), Tile("Difference"));
        Assert.Equal("1 accounts selected", TileNote("Difference"));
        Assert.Contains(SectionRows("money-in"), r => r[^1].Contains(Plain(one.TotalIn)));
        Assert.Contains(SectionRows("money-out"), r => r[^1].Contains(Plain(one.TotalOut)));
        Assert.Contains(SectionRows("difference"), r => r[^1].Contains(Plain(change)));
        AssertNoErrors();
    }

    [Fact]
    public void Transaction_report_needs_accounts_then_lists_filters_and_totals_their_entries()
    {
        LoadDemoCompany(user: "manager");
        RenderPage<TransactionReport>();
        AssertText("No accounts selected. Choose accounts in the report options.");
        using (Within("[aria-label='Download the report']")) Assert.False(IsEnabled("Totals CSV"));

        ChooseAccounts(".card.no-print", Checking);
        SetFixedDate("Start Date", YearStart);
        SetFixedDate("End Date", YearEnd);

        Guid checking = AccountId(Checking);
        int entries = Read(book => book.FindAccount(checking)!.Splits.Count(s => s.Transaction.PostedDate >= YearStart && s.Transaction.PostedDate <= YearEnd && !s.Transaction.IsClosing));
        Assert.True(entries > 100);
        Assert.Equal(entries.ToString("#,0", System.Globalization.CultureInfo.InvariantCulture), Tile("Entries"));
        Assert.Equal(Money.Date(YearStart), Tile("From"));
        Assert.Equal(Money.Date(YearEnd), Tile("To"));
        AssertNoText("No accounts selected");

        // filter by text: the report keeps the entries whose transaction mentions the vendor
        Fill("Transaction Filter", "Paperclip");
        int filtered = Read(book => Registry.Run(book, "transaction-report", o => o.Set("from", YearStart).Set("to", YearEnd).Set("accounts", new[] { checking }).Set("transactionFilter", "Paperclip"))
            .GetData<TransactionReportData>().Splits.Count);
        int mentioning = Read(book => book.FindAccount(checking)!.Splits.Count(s => s.Transaction.PostedDate >= YearStart && s.Transaction.PostedDate <= YearEnd
            && s.Transaction.Description.Contains("Paperclip", StringComparison.Ordinal)));
        Assert.True(filtered > 0 && filtered < entries);
        Assert.Equal(mentioning, filtered);
        Assert.Equal(filtered.ToString(), Tile("Entries"));
        var dataRows = FindAll("[data-section='transactions'] tr.report-row-data");
        Assert.Equal(filtered, dataRows.Count);
        Assert.All(dataRows, r => Assert.Contains("Paperclip", r.TextContent));

        // a single amount column: the grand total is what these entries moved, and the totals CSV becomes available
        Click("All options");
        Click("Display");
        using (Within(".options-panel")) SelectOption("Amount", "Single");
        Rational moved = Read(book => book.FindAccount(checking)!.Splits.Where(s => s.Transaction.PostedDate >= YearStart && s.Transaction.PostedDate <= YearEnd
            && s.Transaction.Description.Contains("Paperclip", StringComparison.Ordinal)).Aggregate(Rational.Zero, (sum, s) => sum + s.Value));
        Assert.Contains(FindAll("[data-section='transactions'] tr.report-row-total"), r => r.TextContent.Contains(Plain(moved)));
        using (Within("[aria-label='Download the report']")) Click("Totals CSV");
        string totals = Downloads.Single().Text;
        Assert.Contains("from," + Money.Date(YearStart), totals);
        Assert.Contains("to," + Money.Date(YearEnd), totals);
        Assert.Contains(Money.Format(moved, null, group: false), totals);

        // sort by date with monthly subtotals
        Click("Hide options");
        SelectOption("Primary Key", "Date");
        int months = Read(book => book.FindAccount(checking)!.Splits.Where(s => s.Transaction.PostedDate >= YearStart && s.Transaction.PostedDate <= YearEnd
            && s.Transaction.Description.Contains("Paperclip", StringComparison.Ordinal)).Select(s => s.Transaction.PostedDate.Month).Distinct().Count());
        Assert.Equal(months, FindAll("[data-section='transactions'] tr.report-row-subtotal").Count);
        var dates = FindAll("[data-section='transactions'] tr.report-row-data td:first-child").Select(c => Norm(c.TextContent)).ToList();
        Assert.Equal(dates.OrderBy(x => x, StringComparer.Ordinal).ToList(), dates);
        AssertNoErrors();
    }

    [Fact]
    public void A_long_transaction_report_is_paged_and_an_entry_opens_its_transaction()
    {
        LoadDemoCompany(user: "manager");
        RenderPage<TransactionReport>();
        ChooseAccounts(".card.no-print", Checking);
        SetFixedDate("Start Date", YearStart.AddYears(-1));
        SetFixedDate("End Date", YearEnd);

        Guid checking = AccountId(Checking);
        int rows = Read(book => Registry.Run(book, "transaction-report", o => o.Set("from", YearStart.AddYears(-1)).Set("to", YearEnd).Set("accounts", new[] { checking })).FindSection("transactions")!.Rows.Count);
        Assert.True(rows > 250, $"The demo's checking account has only {rows} report rows in two years.");
        int pages = (rows + 249) / 250;
        AssertText($"Page 1 of {pages}");
        Assert.Equal(250, FindAll("[data-section='transactions'] tbody tr").Count);
        Assert.False(IsEnabled("Previous page"));

        Click("Last page");
        AssertText($"Page {pages} of {pages}");
        Assert.Equal(rows - 250 * (pages - 1), FindAll("[data-section='transactions'] tbody tr").Count);
        Assert.False(IsEnabled("Next page"));

        Check("All rows");
        Assert.Equal(rows, FindAll("[data-section='transactions'] tbody tr").Count);

        // print shows all rows first and then asks the browser to print
        Check("All rows", false);
        Click("Print");
        Assert.Equal(rows, FindAll("[data-section='transactions'] tbody tr").Count);
        Assert.Contains(JSInterop.Invocations, i => i.Identifier == "window.print");

        // drill-down: a linked cell opens the transaction in a dialog
        ClickSelector("[data-section='transactions'] tr.report-row-data button.link");
        Assert.NotNull(DialogTitle);
        Click("Close dialog");
        AssertNoDialog();
        AssertNoErrors();
    }
}
