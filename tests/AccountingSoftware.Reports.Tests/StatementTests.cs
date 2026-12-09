using AccountingSoftware.Core;
using static AccountingSoftware.Reports.Tests.SampleBook;

namespace AccountingSoftware.Reports.Tests;

public class StatementTests
{
    private static Rational Amount(ReportResult r, string section, string label, int column = 1) =>
        r.FindSection(section)!.FindRow(label)!.Cells[column].Value!.Value;

    /// <summary>Accrues 500 rent as an adjusting entry and closes income and expenses into equity.</summary>
    private static SampleBook YearEnd()
    {
        var s = new SampleBook();
        s.Book.Post(D(6, 10), "Adjusting entries: accrued rent", (s.Rent, 500), (s.CreditCard, -500));
        s.Book.Post(D(6, 12), "Closing entries", (s.Salary, 6000), (s.Interest, 25), (s.Opening, -6025));
        s.Book.Post(D(6, 12), "Closing Entries", (s.Opening, 1850), (s.Food, -350), (s.Rent, -1500));
        return s;
    }

    // ------------------------------------------------------------------ balance sheet

    [Fact]
    public void Balance_sheet_totals_retained_earnings_and_unrealized_gains()
    {
        var s = new SampleBook();
        var r = s.Run("balance-sheet", o => o.Set("priceSource", ExchangeSource.PriceDbNearest));
        var d = r.GetData<BalanceSheetData>();
        Assert.Equal(R(14875), d.TotalAssets);              // 14,175 + 100 + 500 EUR x 1.20
        Assert.Equal(R(150), d.TotalLiabilities);
        Assert.Equal(R(10000), d.Equity);
        Assert.Equal(R(4675), d.RetainedEarnings);          // 6,025 income - 1,350 expenses
        Assert.Equal(R(50), d.UnrealizedGains);             // 600 value - 550 cost
        Assert.Equal(R(0), d.TradingGains);
        Assert.Equal(R(14725), d.TotalEquity);
        Assert.Equal(d.TotalAssets, d.TotalLiabilitiesAndEquity);

        Assert.Equal(R(14175), Amount(r, "assets", "Bank"));
        Assert.Equal(R(600), Amount(r, "assets", "Euro Bank"));
        Assert.Equal(R(14875), Amount(r, "assets", "Total Assets"));
        Assert.Equal(R(150), Amount(r, "liabilities", "Credit Card"));      // credit balance shown positive
        Assert.Equal(R(4675), Amount(r, "equity", "Retained Earnings"));
        Assert.Equal(R(50), Amount(r, "equity", "Unrealized Gains"));
        Assert.Equal(R(14725), Amount(r, "equity", "Total Equity"));
        Assert.Equal(R(14875), Amount(r, "equity", "Total Liabilities & Equity"));
        // the foreign balance is shown beside the converted amount
        var euro = r.FindSection("assets")!.FindRow("Euro Bank")!.Cells[1];
        Assert.Equal(new Monetary(s.Eur, 500), Assert.Single(euro.Detail!));
        Assert.Equal(RowKind.Total, r.FindSection("assets")!.FindRow("Total Assets")!.Kind);
        Assert.Equal(s.Bank.Id, r.FindSection("assets")!.FindRow("Bank")!.AccountId);
    }

    [Fact]
    public void Balance_sheet_at_an_earlier_date_uses_that_dates_position_and_rate()
    {
        var s = new SampleBook();
        var r = s.Run("balance-sheet", o => { o.Set("date", D(3, 31)); o.Set("priceSource", ExchangeSource.PriceDbNearest); });
        var d = r.GetData<BalanceSheetData>();
        Assert.Equal(R(11275 + 550), d.TotalAssets);        // bank 11,275 + 500 EUR x 1.10
        Assert.Equal(R(0), d.UnrealizedGains);
        Assert.Equal(R(3025 - 1350), d.RetainedEarnings);
        Assert.Equal(d.TotalAssets, d.TotalLiabilitiesAndEquity);
    }

    [Fact]
    public void Balance_sheet_shows_losses_with_the_loss_label()
    {
        var s = new SampleBook(false);
        s.Book.Post(D(1, 1), "Opening", (s.Bank, 100), (s.Opening, -100));
        s.Book.Post(D(1, 2), "Dinner", (s.Food, 30), (s.Bank, -30));
        var r = s.Run("balance-sheet");
        Assert.Equal(R(-30), r.GetData<BalanceSheetData>().RetainedEarnings);
        Assert.Equal(R(30), Amount(r, "equity", "Retained Losses"));
        Assert.Null(r.FindSection("equity")!.FindRow("Retained Earnings"));
        Assert.Null(r.FindSection("equity")!.FindRow("Unrealized Gains"));    // zero lines are left out
    }

    [Fact]
    public void Balance_sheet_after_closing_entries_moves_income_into_equity()
    {
        var s = YearEnd();
        var d = s.Run("balance-sheet", o => o.Set("priceSource", ExchangeSource.PriceDbNearest)).GetData<BalanceSheetData>();
        Assert.Equal(R(0), d.RetainedEarnings);
        Assert.Equal(R(14175), d.Equity);                   // 10,000 + 6,025 - 1,850
        Assert.Equal(R(650), d.TotalLiabilities);
        Assert.Equal(R(14875), d.TotalLiabilitiesAndEquity);
    }

    [Fact]
    public void Balance_sheet_with_trading_accounts_reports_trading_gains()
    {
        var s = new SampleBook(false);
        s.Book.UseTradingAccounts = true;
        var trading = s.Book.CreateAccount("Trading", AccountType.Trading);
        var tEur = s.Book.CreateAccount("EUR", AccountType.Trading, s.Eur, trading);
        var tUsd = s.Book.CreateAccount("USD", AccountType.Trading, parent: trading);
        s.Book.Post(D(1, 1), "Opening", (s.Bank, 1000), (s.Opening, -1000));
        var t = s.Book.NewTransaction(s.Usd, D(3, 1), "Buy euros");
        t.AddSplit(s.EuroBank, 500, 550);
        t.AddSplit(s.Bank, -550);
        t.AddSplit(tEur, -500, -550);
        t.AddSplit(tUsd, 550);
        t.Commit();
        s.Book.Prices.Add(s.Eur, s.Usd, D(6, 1), R(1.20m));
        var d = s.Run("balance-sheet", o => o.Set("priceSource", ExchangeSource.PriceDbNearest)).GetData<BalanceSheetData>();
        Assert.Equal(R(1050), d.TotalAssets);               // 450 + 600
        Assert.Equal(R(50), d.TradingGains);                // -( -500 EUR x 1.2 + 550 )
        Assert.Equal(R(0), d.UnrealizedGains);
        Assert.Equal(d.TotalAssets, d.TotalLiabilitiesAndEquity);
    }

    [Fact]
    public void Balance_sheet_comparative_columns_step_back_in_time()
    {
        var s = new SampleBook();
        var r = s.Run("balance-sheet", o =>
        {
            o.Set("date", D(6, 30)); o.Set("compareColumns", 2); o.Set("compareStep", StepSize.Quarter); o.Set("priceSource", ExchangeSource.PriceDbNearest);
        });
        var d = r.GetData<BalanceSheetData>();
        Assert.Equal(new[] { D(3, 31), D(12, 31, 2025) }, d.Comparatives.Select(c => c.Date));   // month ends stay month ends
        Assert.Equal(R(11825), d.Comparatives[0].TotalAssets);
        Assert.Equal(R(10000), d.Comparatives[1].TotalAssets);         // the opening entry is dated 31 December
        var total = r.FindSection("assets")!.FindRow("Total Assets")!;
        Assert.Equal(new[] { R(14875), R(11825), R(10000) }, total.Cells.Skip(1).Select(c => c.Value!.Value));
        Assert.Equal(3, r.FindSection("assets")!.Columns.Count(c => c.Numeric));
    }

    [Fact]
    public void Balance_sheet_depth_limit_and_zero_accounts()
    {
        var s = new SampleBook();
        var r = s.Run("balance-sheet", o => { o.Set("depth", 1); o.Set("priceSource", ExchangeSource.PriceDbNearest); });
        var assets = r.FindSection("assets")!;
        Assert.Equal(new[] { "Assets", "Total Assets" }, assets.Rows.Select(x => x.Cells[0].Text));
        Assert.Equal(R(14875), Amount(r, "assets", "Assets"));        // children summarized into the parent

        var jan = s.Run("balance-sheet", o => { o.Set("date", D(1, 31)); o.Set("showZeroAccounts", false); });
        Assert.Null(jan.FindSection("assets")!.FindRow("Cash"));
        Assert.NotNull(jan.FindSection("assets")!.FindRow("Bank"));
    }

    [Fact]
    public void Balance_sheet_in_another_currency_and_two_column_layout()
    {
        var s = new SampleBook();
        var r = s.Run("balance-sheet", o => { o.Set("currency", s.Eur); o.Set("priceSource", ExchangeSource.PriceDbLatest); o.Set("singleColumn", false); });
        var d = r.GetData<BalanceSheetData>();
        Assert.Same(s.Eur, r.Currency);
        // 14,275 USD / 1.2 = 11,895.83 (banker's rounding per commodity) + 500 EUR
        Assert.Equal(R(11895.83m + 500), d.TotalAssets);
        var grid = Assert.Single(r.Sections);
        Assert.Equal(2, grid.LayoutColumns);
        Assert.NotNull(r.FindSection("assets"));
        Assert.NotNull(r.FindSection("equity"));
    }

    [Fact]
    public void Balance_sheet_with_no_accounts_selected_explains()
    {
        var s = new SampleBook();
        var r = s.Run("balance-sheet", o => o.Set("accounts", Array.Empty<Account>()));
        Assert.Empty(r.Sections);
        Assert.Contains("No accounts selected", Assert.Single(r.Notices));
    }

    [Fact]
    public void Balance_sheet_exchange_rate_table_lists_rates_used()
    {
        var s = new SampleBook();
        var r = s.Run("balance-sheet", o => { o.Set("showRates", true); o.Set("priceSource", ExchangeSource.PriceDbNearest); });
        string text = SampleBook.Text(r);
        Assert.Contains("EUR", text);
        Assert.Contains("1.2", text);
    }

    // ------------------------------------------------------------------ income statement

    [Fact]
    public void Income_statement_totals_and_sign_reversal()
    {
        var s = new SampleBook();
        var r = s.Run("income-statement");
        var d = r.GetData<IncomeStatementData>();
        Assert.Equal((D(1, 1), D(6, 15)), (d.From, d.To));
        Assert.Equal(R(6025), d.TotalRevenue);
        Assert.Equal(R(1350), d.TotalExpenses);
        Assert.Equal(R(4675), d.NetIncome);
        Assert.Equal(R(6000), Amount(r, "revenue", "Salary"));        // income shown positive
        Assert.Equal(R(350), Amount(r, "expenses", "Food"));
        Assert.Equal(R(4675), r.Sections.SelectMany(x => x.Rows).First(x => x.Cells[0].Text == "Net income for Period").Cells[1].Value);
    }

    [Fact]
    public void Income_statement_period_is_inclusive_on_both_ends()
    {
        var s = new SampleBook();
        var d = s.Run("income-statement", o => { o.Set("from", D(1, 20)); o.Set("to", D(2, 10)); }).GetData<IncomeStatementData>();
        Assert.Equal(R(0), d.TotalRevenue);                 // salary of 15 January is before the period
        Assert.Equal(R(1350), d.TotalExpenses);             // 20 January and 10 February both count
        Assert.Equal(R(-1350), d.NetIncome);
        var r = s.Run("income-statement", o => { o.Set("from", D(1, 20)); o.Set("to", D(2, 10)); });
        Assert.Contains(r.Sections.SelectMany(x => x.Rows), x => x.Cells[0].Text == "Net loss for Period" && x.Cells[1].Value == R(1350));
    }

    [Fact]
    public void Income_statement_ignores_closing_entries_by_description_or_flag()
    {
        var s = YearEnd();
        var d = s.Run("income-statement").GetData<IncomeStatementData>();
        Assert.Equal(R(6025), d.TotalRevenue);
        Assert.Equal(R(1850), d.TotalExpenses);             // includes the 500 adjusting accrual
        Assert.Equal(R(4175), d.NetIncome);

        // with a pattern that matches nothing the closing entries count and the statement nets to zero
        var raw = s.Run("income-statement", o => o.Set("closingPattern", "no such text")).GetData<IncomeStatementData>();
        Assert.Equal(R(0), raw.NetIncome);

        // the closing flag alone is enough
        var f = new SampleBook();
        var close = f.Book.Post(D(6, 12), "Year end", (f.Salary, 6000), (f.Opening, -6000));
        close.Edit(t => t.IsClosing = true);
        Assert.Equal(R(6025), f.Run("income-statement").GetData<IncomeStatementData>().TotalRevenue);
    }

    [Fact]
    public void Income_statement_comparative_periods()
    {
        var s = new SampleBook();
        var d = s.Run("income-statement", o =>
        {
            o.Set("from", D(4, 1)); o.Set("to", D(6, 30)); o.Set("compareColumns", 1); o.Set("compareStep", StepSize.Quarter);
        }).GetData<IncomeStatementData>();
        Assert.Equal(R(3000), d.NetIncome);                           // Q2: salary May
        var q1 = Assert.Single(d.Comparatives);
        Assert.Equal((D(1, 1), D(3, 31)), (q1.From, q1.To));
        Assert.Equal(R(3025 - 1350), q1.NetIncome);
    }

    [Fact]
    public void Comparative_periods_keep_month_ends_and_include_the_last_day()
    {
        var s = new SampleBook();
        s.Book.Post(D(3, 31), "Late March bonus", (s.Bank, 700), (s.Salary, -700));
        var d = s.Run("income-statement", o =>
        {
            o.Set("from", D(4, 1)); o.Set("to", D(6, 30)); o.Set("compareColumns", 1); o.Set("compareStep", StepSize.Quarter);
        }).GetData<IncomeStatementData>();
        Assert.Equal(R(3725), d.Comparatives[0].TotalRevenue);         // 3,025 + the 700 posted on 31 March

        DateOnly[] Dates(DateOnly date, StepSize step) => s.Run("balance-sheet", o =>
        {
            o.Set("date", date); o.Set("compareColumns", 1); o.Set("compareStep", step);
        }).GetData<BalanceSheetData>().Comparatives.Select(c => c.Date).ToArray();
        Assert.Equal(new[] { D(1, 31) }, Dates(D(2, 28), StepSize.Month));
        Assert.Equal(new[] { D(2, 29, 2024) }, Dates(D(2, 28, 2025), StepSize.Year));
        Assert.Equal(new[] { D(6, 8) }, Dates(D(6, 15), StepSize.Week));
        Assert.Equal(new[] { D(5, 15) }, Dates(D(6, 15), StepSize.Month));
    }

    [Fact]
    public void Profit_and_loss_is_the_income_statement_under_another_name()
    {
        var s = new SampleBook();
        var r = s.Run("profit-and-loss");
        Assert.Equal("Profit & Loss", r.Title);
        Assert.Equal(R(4675), r.GetData<IncomeStatementData>().NetIncome);
    }

    // ------------------------------------------------------------------ trial balance

    [Fact]
    public void Trial_balance_current_balances_debits_and_credits()
    {
        var s = new SampleBook();
        var r = s.Run("trial-balance", o => o.Set("priceSource", ExchangeSource.PriceDbNearest));
        var d = r.GetData<TrialBalanceData>();
        Assert.Equal(TrialBalanceVariant.Current, d.Variant);
        DebitCredit Of(string label) => d.Rows.Single(x => x.Label == label).Columns[0];
        Assert.Equal(new DebitCredit(R(14175), null), Of("Assets:Bank"));
        Assert.Equal(new DebitCredit(R(600), null), Of("Assets:Euro Bank"));
        Assert.Equal(new DebitCredit(null, R(150)), Of("Liabilities:Credit Card"));
        Assert.Equal(new DebitCredit(null, R(6000)), Of("Income:Salary"));
        Assert.Equal(new DebitCredit(R(1000), null), Of("Expenses:Rent"));
        Assert.Equal(DebitCredit.Empty, Of("Assets"));
        Assert.Equal(new DebitCredit(null, R(50)), Of("Unrealized Gains"));    // keeps the columns in balance
        Assert.Equal(new DebitCredit(R(16225), R(16225)), d.Totals.Columns[0]);
    }

    [Fact]
    public void Trial_balance_at_average_cost_has_no_unrealized_line()
    {
        var s = new SampleBook();
        var d = s.Run("trial-balance", o => o.Set("priceSource", ExchangeSource.AverageCost)).GetData<TrialBalanceData>();
        Assert.DoesNotContain(d.Rows, x => x.Label.StartsWith("Unrealized"));
        Assert.Equal(new DebitCredit(R(550), null), d.Rows.Single(x => x.Label == "Assets:Euro Bank").Columns[0]);
        Assert.Equal(new DebitCredit(R(16175), R(16175)), d.Totals.Columns[0]);
    }

    [Fact]
    public void Trial_balance_after_closing_and_pre_adjusting_variant()
    {
        var s = YearEnd();
        var current = s.Run("trial-balance", o => o.Set("priceSource", ExchangeSource.PriceDbNearest)).GetData<TrialBalanceData>();
        Assert.Equal(DebitCredit.Empty, current.Rows.Single(x => x.Label == "Income:Salary").Columns[0]);       // closed out
        Assert.Equal(new DebitCredit(null, R(14175)), current.Rows.Single(x => x.Label == "Equity:Opening Balances").Columns[0]);
        Assert.Equal(new DebitCredit(R(14875), R(14875)), current.Totals.Columns[0]);

        var pre = s.Run("trial-balance", o => { o.Set("variant", TrialBalanceVariant.PreAdjusting); o.Set("priceSource", ExchangeSource.PriceDbNearest); }).GetData<TrialBalanceData>();
        Assert.Equal(new DebitCredit(null, R(6000)), pre.Rows.Single(x => x.Label == "Income:Salary").Columns[0]);
        Assert.Equal(new DebitCredit(R(1000), null), pre.Rows.Single(x => x.Label == "Expenses:Rent").Columns[0]);    // before the 500 accrual
        Assert.Equal(new DebitCredit(null, R(150)), pre.Rows.Single(x => x.Label == "Liabilities:Credit Card").Columns[0]);
        Assert.Equal(new DebitCredit(R(16225), R(16225)), pre.Totals.Columns[0]);
    }

    [Fact]
    public void Trial_balance_work_sheet_has_five_balanced_column_groups()
    {
        var s = YearEnd();
        var r = s.Run("trial-balance", o => { o.Set("variant", TrialBalanceVariant.WorkSheet); o.Set("priceSource", ExchangeSource.PriceDbNearest); });
        var d = r.GetData<TrialBalanceData>();
        Assert.Equal(new[] { "Trial Balance", "Adjustments", "Adjusted Trial Balance", "Income Statement", "Balance Sheet" }, d.ColumnGroups);
        var rent = d.Rows.Single(x => x.Label == "Expenses:Rent").Columns;
        Assert.Equal(new DebitCredit(R(1000), null), rent[0]);
        Assert.Equal(new DebitCredit(R(500), null), rent[1]);
        Assert.Equal(new DebitCredit(R(1500), null), rent[2]);
        Assert.Equal(new DebitCredit(R(1500), null), rent[3]);
        Assert.Equal(DebitCredit.Empty, rent[4]);
        var card = d.Rows.Single(x => x.Label == "Liabilities:Credit Card").Columns;
        Assert.Equal(new DebitCredit(null, R(500)), card[1]);
        Assert.Equal(new DebitCredit(null, R(650)), card[4]);
        Assert.Equal(DebitCredit.Empty, card[3]);

        Assert.Equal(new DebitCredit(R(16225), R(16225)), d.Totals.Columns[0]);
        Assert.Equal(new DebitCredit(R(500), R(500)), d.Totals.Columns[1]);
        Assert.Equal(new DebitCredit(R(16725), R(16725)), d.Totals.Columns[2]);
        Assert.Equal(new DebitCredit(R(1850), R(6025)), d.Totals.Columns[3]);
        Assert.Equal(new DebitCredit(R(14875), R(10700)), d.Totals.Columns[4]);
        Assert.Equal("Net Income", d.NetIncome!.Label);
        Assert.Equal(new DebitCredit(R(4175), null), d.NetIncome.Columns[3]);
        Assert.Equal(new DebitCredit(null, R(4175)), d.NetIncome.Columns[4]);
        Assert.Equal(new DebitCredit(R(6025), R(6025)), d.BalancedTotals!.Columns[3]);
        Assert.Equal(new DebitCredit(R(14875), R(14875)), d.BalancedTotals.Columns[4]);
        Assert.Equal(11, r.Sections[0].Columns.Count);     // account + five debit/credit pairs
    }

    // ------------------------------------------------------------------ cash flow

    [Fact]
    public void Cash_flow_lists_counterparties_of_the_selected_accounts()
    {
        var s = new SampleBook();
        var r = s.Run("cash-flow");
        var d = r.GetData<CashFlowData>();
        Assert.Equal(new[] { ("Income:Interest", R(25)), ("Income:Salary", R(6000)) }, d.MoneyIn.Select(l => (l.Account.FullName, l.Amount)));
        Assert.Equal(new[] { ("Expenses:Food", R(200)), ("Expenses:Rent", R(1000)) }, d.MoneyOut.Select(l => (l.Account.FullName, l.Amount)));
        Assert.Equal(R(6025), d.TotalIn);
        Assert.Equal(R(1200), d.TotalOut);                  // the card-paid restaurant bill and internal transfers are not cash flows
        Assert.Equal(R(4825), d.Difference);
    }

    [Fact]
    public void Cash_flow_of_one_account_treats_other_asset_accounts_as_counterparties()
    {
        var s = new SampleBook();
        var d = s.Run("cash-flow", o => o.Set("accounts", new[] { s.Bank })).GetData<CashFlowData>();
        Assert.Equal(R(6025), d.TotalIn);
        Assert.Equal(R(200 + 1000 + 550 + 100), d.TotalOut);
        Assert.Contains(d.MoneyOut, l => l.Account == s.EuroBank && l.Amount == R(550));
        Assert.Contains(d.MoneyOut, l => l.Account == s.Cash && l.Amount == R(100));
        // period filter
        var feb = s.Run("cash-flow", o => { o.Set("accounts", new[] { s.Bank }); o.Set("from", D(2, 1)); o.Set("to", D(2, 28)); }).GetData<CashFlowData>();
        Assert.Equal(R(0), feb.TotalIn);
        Assert.Equal(R(1000), feb.TotalOut);
    }

    // ------------------------------------------------------------------ equity statement

    [Fact]
    public void Equity_statement_reconciles_opening_and_closing_capital()
    {
        var s = new SampleBook();
        s.Book.Post(D(5, 20), "Owner contribution", (s.Bank, 1000), (s.Opening, -1000));
        s.Book.Post(D(5, 25), "Owner drawing", (s.Opening, 300), (s.Bank, -300));
        var r = s.Run("equity-statement");
        var d = r.GetData<EquityStatementData>();
        Assert.Equal(R(10000), d.StartCapital);
        Assert.Equal(R(4675), d.NetIncome);
        Assert.Equal(R(1000), d.Investments);
        Assert.Equal(R(300), d.Withdrawals);
        Assert.Equal(R(50), d.UnrealizedGains);
        Assert.Equal(R(5425), d.CapitalIncrease);
        Assert.Equal(R(15425), d.EndCapital);               // = assets 15,575 - liabilities 150
        Assert.Equal(R(15425), r.Sections[0].FindRow("Capital, 2026-06-15")!.Cells[1].Value);
    }

    // ------------------------------------------------------------------ account summary

    [Fact]
    public void Account_summary_lists_every_account_with_display_sign()
    {
        var s = new SampleBook();
        var r = s.Run("account-summary", o => o.Set("priceSource", ExchangeSource.PriceDbNearest));
        var rows = r.Sections[0].Rows;
        Assert.Equal(14, rows.Count);
        var bank = rows.Single(x => x.AccountId == s.Bank.Id);
        Assert.Equal("1010", bank.Cells[0].Text);
        Assert.Equal(1, bank.Indent);
        Assert.Equal(R(14175), bank.Cells[2].Value);
        Assert.Equal(R(6000), rows.Single(x => x.AccountId == s.Salary.Id).Cells[2].Value);
        Assert.Equal(R(150), rows.Single(x => x.AccountId == s.CreditCard.Id).Cells[2].Value);

        var limited = s.Run("account-summary", o => { o.Set("depth", 1); o.Set("priceSource", ExchangeSource.PriceDbNearest); });
        Assert.Equal(5, limited.Sections[0].Rows.Count);
        Assert.Equal(R(14875), limited.Sections[0].Rows.Single(x => x.AccountId == s.Assets.Id).Cells[2].Value);
    }

    [Fact]
    public void Scheduled_transaction_summary_projects_future_amounts()
    {
        var s = new SampleBook();
        var sx = new AccountingSoftware.Scheduling.ScheduledTransactionService(s.Book);
        sx.Create("Rent", D(7, 1), AccountingSoftware.Scheduling.Recurrence.Create(1, AccountingSoftware.Scheduling.PeriodType.Month, D(7, 1)),
            new AccountingSoftware.Scheduling.TemplateTransaction { Description = "Rent" }.Debit(s.Rent, "1000").Credit(s.Bank, "1000"));
        var r = s.Run("sx-summary", o => { o.Set("from", D(6, 15)); o.Set("date", D(8, 15)); });
        var rows = r.Sections[0].Rows;
        Assert.Equal(R(2000), rows.Single(x => x.AccountId == s.Rent.Id).Cells[2].Value);          // 1 July and 1 August
        Assert.Equal(R(-2000), rows.Single(x => x.AccountId == s.Bank.Id).Cells[2].Value);
        Assert.Equal(R(0), rows.Single(x => x.AccountId == s.Food.Id).Cells[2].Value);
    }

    [Fact]
    public void Two_column_balance_sheet_renders_side_by_side_in_html()
    {
        var s = new SampleBook();
        var r = s.Run("balance-sheet", o => o.Set("singleColumn", false));
        string html = ReportRegistry.Default.Export(r, "html");
        Assert.Contains("grid-template-columns:repeat(2", html.Replace(" ", ""));
        Assert.Contains("Total Liabilities &amp; Equity", html);
        Assert.Contains("class=\"total\"", html);
    }

    // ------------------------------------------------------------------ review regressions

    [Fact]
    public void Average_cost_statements_balance_on_a_book_with_a_realized_gain()
    {
        var i = new InvestmentScenario();                     // buy 100 @ 10, sell 40 @ 15: book value of the stock is 600
        var ex = new ExchangeRates(i.Book, ExchangeSource.AverageCost, i.S.Usd, D(6, 15));
        Assert.Equal(R(10), ex.Rate(i.Acme, i.S.Usd));       // (1,000 + 200 gain - 600) / 60 shares
        Assert.Equal(new Rational(80, 7), ex.With(ExchangeSource.WeightedAverage).Rate(i.Acme, i.S.Usd));   // (1,000 + 600) / 140: gain split ignored

        var tb = i.S.Run("trial-balance").GetData<TrialBalanceData>();   // default price source: average cost
        Assert.NotNull(tb.Totals.Columns[0].Debit);
        Assert.Equal(tb.Totals.Columns[0].Debit, tb.Totals.Columns[0].Credit);
        var stock = tb.Rows.Single(r => r.Account == i.Stock);
        Assert.Equal(R(600), stock.Columns[0].Debit);

        var bs = i.S.Run("balance-sheet", o => o.Set("priceSource", ExchangeSource.AverageCost)).GetData<BalanceSheetData>();
        Assert.Equal(R(0), bs.UnrealizedGains);
        Assert.Equal(bs.TotalAssets, bs.TotalLiabilitiesAndEquity);

        var eq = i.S.Run("equity-statement", o => o.Set("priceSource", ExchangeSource.AverageCost)).GetData<EquityStatementData>();
        Assert.Equal(bs.TotalEquity, eq.EndCapital);
    }

    [Fact]
    public void Income_statement_counts_a_trading_gain_as_income()
    {
        var s = new SampleBook(false);
        s.Book.UseTradingAccounts = true;
        var trading = s.Book.CreateAccount("Trading", AccountType.Trading);
        var tEur = s.Book.CreateAccount("EUR", AccountType.Trading, s.Eur, trading);
        var tUsd = s.Book.CreateAccount("USD", AccountType.Trading, parent: trading);
        s.Book.Post(D(1, 1), "Opening", (s.Bank, 1000), (s.Opening, -1000));
        var t = s.Book.NewTransaction(s.Usd, D(3, 1), "Buy euros");
        t.AddSplit(s.EuroBank, 500, 550);
        t.AddSplit(s.Bank, -550);
        t.AddSplit(tEur, -500, -550);
        t.AddSplit(tUsd, 550);
        t.Commit();
        s.Book.Prices.Add(s.Eur, s.Usd, D(6, 1), R(1.20m));
        var r = s.Run("income-statement", o =>
        {
            o.Set("accounts", new[] { s.Salary, s.Food, trading, tEur, tUsd }); o.Set("from", D(1, 1)); o.Set("priceSource", ExchangeSource.PriceDbNearest);
        });
        var d = r.GetData<IncomeStatementData>();
        Assert.Equal(R(50), d.TotalTrading);                  // a gain is positive
        Assert.Equal(R(50), d.NetIncome);
        Assert.NotNull(r.FindSection("net")!.FindRow("Net income for Period"));
        Assert.Equal(R(50), r.FindSection("trading")!.FindRow("Total Trading")!.Cells[1].Value);
        var eq = s.Run("equity-statement", o => { o.Set("from", D(1, 1)); o.Set("priceSource", ExchangeSource.PriceDbNearest); }).GetData<EquityStatementData>();
        var bs = s.Run("balance-sheet", o => o.Set("priceSource", ExchangeSource.PriceDbNearest)).GetData<BalanceSheetData>();
        Assert.Equal(eq.NetIncome, d.NetIncome);
        Assert.Equal(bs.TradingGains, d.TotalTrading);
    }
}
