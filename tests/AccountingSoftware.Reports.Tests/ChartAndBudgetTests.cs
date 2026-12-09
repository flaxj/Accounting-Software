using AccountingSoftware.Core;
using AccountingSoftware.Scheduling;
using static AccountingSoftware.Reports.Tests.SampleBook;

namespace AccountingSoftware.Reports.Tests;

public class ChartTests
{
    [Fact]
    public void Net_worth_series_show_positions_at_each_point()
    {
        var s = new SampleBook();
        var r = s.Run("net-worth-barchart", o => o.Set("priceSource", ExchangeSource.PriceDbNearest));
        var d = r.GetData<TimeSeriesData>();
        Assert.Equal(new[] { D(1, 1), D(2, 1), D(3, 1), D(4, 1), D(5, 1), D(6, 1), D(6, 15) }, d.Dates);
        // each point is the position at the end of that day
        // 500 EUR are valued at the price nearest each point: 1.10 until mid-April, 1.20 afterwards
        Assert.Equal(new[] { R(10000), R(11800), R(11800), R(11825), R(11875), R(14875), R(14875) }, d["Assets"].Values);
        Assert.Equal(new[] { R(0), R(0), R(150), R(150), R(150), R(150), R(150) }, d["Liabilities"].Values);
        Assert.Equal(R(14725), d["Net Worth"].Values[^1]);
        var chart = Assert.Single(r.Charts);
        Assert.Equal(ChartKind.Bar, chart.Kind);
        Assert.Equal(3, chart.Series.Count);
        Assert.Equal(ChartKind.Line, Assert.Single(s.Run("net-worth-linechart").Charts).Kind);
    }

    [Fact]
    public void Income_expense_series_sum_each_interval()
    {
        var s = new SampleBook();
        var r = s.Run("income-expense-barchart", o => o.Set("showTable", true));
        var d = r.GetData<TimeSeriesData>();
        Assert.Equal(6, d.Dates.Count);                                       // January ... June (partial)
        Assert.Equal(new[] { R(3000), R(0), R(25), R(0), R(3000), R(0) }, d["Income"].Values);
        Assert.Equal(new[] { R(200), R(1150), R(0), R(0), R(0), R(0) }, d["Expense"].Values);
        Assert.Equal(new[] { R(2800), R(-1150), R(25), R(0), R(3000), R(0) }, d["Net Profit"].Values);
        Assert.Contains(r.Sections, x => x.Rows.Count == 6);                 // the data table

        var quarterly = s.Run("income-expense-barchart", o => o.Set("step", StepSize.Quarter)).GetData<TimeSeriesData>();
        Assert.Equal(new[] { R(3025), R(3000) }, quarterly["Income"].Values);

        var onlyNet = s.Run("income-expense-barchart", o => o.Set("showComponents", false));
        Assert.Equal("Net Profit", Assert.Single(Assert.Single(onlyNet.Charts).Series).Name);
    }

    [Fact]
    public void Chart_points_cover_the_period()
    {
        Assert.Equal(new[] { D(1, 15), D(2, 15), D(3, 10) }, ChartReports.Points(D(1, 15), D(3, 10), StepSize.Month));
        Assert.Equal(new[] { (D(1, 15), D(2, 14)), (D(2, 15), D(3, 10)) }, ChartReports.Intervals(D(1, 15), D(3, 10), StepSize.Month));
    }

    [Fact]
    public void Chart_dates_are_distinct_when_the_end_date_falls_on_a_step()
    {
        Assert.Equal(new[] { D(4, 1), D(5, 1), D(6, 1) }, ChartReports.Points(D(4, 1), D(6, 1), StepSize.Month));
        Assert.Equal(new[] { (D(4, 1), D(4, 30)), (D(5, 1), D(5, 31)), (D(6, 1), D(6, 1)) }, ChartReports.Intervals(D(4, 1), D(6, 1), StepSize.Month));

        var s = new SampleBook();
        void Range(ReportOptions o) { o.Set("from", D(1, 1)); o.Set("to", D(6, 1)); o.Set("priceSource", ExchangeSource.PriceDbNearest); }
        var net = s.Run("net-worth-barchart", Range).GetData<TimeSeriesData>();
        Assert.Equal(new[] { D(1, 1), D(2, 1), D(3, 1), D(4, 1), D(5, 1), D(6, 1) }, net.Dates);
        Assert.Equal(R(14875), net["Assets"].Values[^1]);                     // position at the end of 1 June
        Assert.Equal(R(11825), net["Assets"].Values[3]);                      // end of 1 April
        foreach (var id in new[] { "assets-over-time", "liabilities-over-time", "income-over-time", "expense-over-time", "income-expense-barchart", "cash-flow-barchart" })
        {
            var d = s.Run(id, Range).GetData<TimeSeriesData>();
            Assert.Equal(d.Dates.Distinct().Count(), d.Dates.Count);
            Assert.Equal(6, d.Dates.Count);
            Assert.All(d.Series, x => Assert.Equal(6, x.Values.Count));
        }
    }

    [Fact]
    public void Category_charts_have_one_series_per_account()
    {
        var s = new SampleBook();
        var expenses = s.Run("expense-over-time").GetData<TimeSeriesData>();
        Assert.Equal(new[] { "Rent", "Food" }, expenses.Series.Select(x => x.Name));      // sorted by total amount, largest first
        Assert.Equal(new[] { R(200), R(150), R(0), R(0), R(0), R(0) }, expenses["Food"].Values);
        Assert.Equal(s.Food.Id, expenses["Food"].AccountId);

        var income = s.Run("income-over-time", o => o.Set("sort", ChartSortMethod.Alphabetical)).GetData<TimeSeriesData>();
        Assert.Equal(new[] { "Interest", "Salary" }, income.Series.Select(x => x.Name));
        Assert.Equal(R(3000), income["Salary"].Values[0]);                    // income is plotted positive

        var topLevel = s.Run("expense-over-time", o => o.Set("levels", 1)).GetData<TimeSeriesData>();
        Assert.Equal(new[] { R(200), R(1150), R(0), R(0), R(0), R(0) }, Assert.Single(topLevel.Series).Values);

        var assets = s.Run("assets-over-time").GetData<TimeSeriesData>();
        Assert.Equal(R(14175), assets["Bank"].Values[^1]);                    // balances, not interval sums

        var capped = s.Run("assets-over-time", o => o.Set("maxSeries", 2)).GetData<TimeSeriesData>();
        Assert.Equal(new[] { "Bank", "Other" }, capped.Series.Select(x => x.Name));
        Assert.Equal(R(650), capped["Other"].Values[^1]);                     // euro bank at cost 550 + cash 100
    }

    [Fact]
    public void Pie_charts_break_a_total_into_slices()
    {
        var s = new SampleBook();
        var r = s.Run("expense-piechart");
        var d = r.GetData<ChartReports.PieData>();
        Assert.Equal(new[] { ("Rent", R(1000)), ("Food", R(350)) }, d.Slices.Select(x => (x.Name, x.Amount)));
        Assert.Equal(R(1350), d.Total);
        Assert.Equal(ChartKind.Pie, Assert.Single(r.Charts).Kind);
        var rent = r.Sections.SelectMany(x => x.Rows).First(x => x.Cells[0].Text == "Rent");
        Assert.Equal(new Rational(1000, 1350), rent.Cells[2].Value);

        var period = s.Run("expense-piechart", o => { o.Set("from", D(1, 1)); o.Set("to", D(1, 31)); }).GetData<ChartReports.PieData>();
        Assert.Equal(("Food", R(200)), Assert.Single(period.Slices.Select(x => (x.Name, x.Amount))));

        var assets = s.Run("assets-piechart").GetData<ChartReports.PieData>();
        Assert.Equal(new[] { "Bank", "Euro Bank", "Cash" }, assets.Slices.Select(x => x.Name));
        Assert.Equal(R(14875), assets.Total);

        var capped = s.Run("assets-piechart", o => o.Set("maxSlices", 2)).GetData<ChartReports.PieData>();
        Assert.Equal(new[] { ("Bank", R(14175)), ("Other", R(700)) }, capped.Slices.Select(x => (x.Name, x.Amount)));

        var monthly = s.Run("expense-piechart", o => { o.Set("from", D(1, 1)); o.Set("to", D(12, 31)); o.Set("averaging", Averaging.Monthly); }).GetData<ChartReports.PieData>();
        Assert.Equal(R(112.58m), monthly.Total);                             // 1,350 x (365.25 / 12) / 365 days
    }

    [Fact]
    public void Balance_forecast_adds_scheduled_transactions_to_the_balance()
    {
        var s = new SampleBook();
        var sx = new ScheduledTransactionService(s.Book);
        sx.Create("Rent", D(7, 1), Recurrence.Create(1, PeriodType.Month, D(7, 1)),
            new TemplateTransaction { Description = "Rent" }.Debit(s.Rent, "1000").Credit(s.Bank, "1000"));
        var r = s.Run("balance-forecast", o =>
        {
            o.Set("accounts", new[] { s.Bank }); o.Set("from", D(6, 15)); o.Set("to", D(9, 15)); o.Set("step", StepSize.Month);
            o.Set("showMinimum", true); o.Set("showReserve", true); o.Set("reserve", 5000);
        });
        var d = r.GetData<TimeSeriesData>();
        Assert.Equal(new[] { D(6, 15), D(7, 15), D(8, 15), D(9, 15) }, d.Dates);
        Assert.Equal(new[] { R(14175), R(13175), R(12175), R(11175) }, d["Balance"].Values);
        Assert.Equal(new[] { R(11175), R(11175), R(11175), R(11175) }, d["Minimum"].Values);
        Assert.Equal(R(5000), d["Reserve"].Values[0]);
        Assert.Equal(3, Assert.Single(r.Charts).Series.Count);
    }

    [Fact]
    public void Cash_flow_barchart_and_empty_charts()
    {
        var s = new SampleBook();
        var d = s.Run("cash-flow-barchart").GetData<TimeSeriesData>();
        Assert.Equal(new[] { R(3000), R(0), R(25), R(0), R(3000), R(0) }, d["Money In"].Values);
        Assert.Equal(new[] { R(200), R(1000), R(0), R(0), R(0), R(0) }, d["Money Out"].Values);
        Assert.Equal(R(-1000), d["Net Flow"].Values[1]);

        var empty = new SampleBook(false);
        Assert.Contains("No data", Assert.Single(empty.Run("expense-piechart").Notices));
        Assert.Empty(empty.Run("expense-over-time").Charts);
        var bad = s.Run("net-worth-barchart", o => { o.Set("from", D(6, 1)); o.Set("to", D(1, 1)); });
        Assert.NotEmpty(bad.Notices);
        Assert.Empty(bad.Charts);
    }
}

public class BudgetReportTests
{
    private static BudgetReportRow Row(BudgetReport r, Account a) => r.Rows.Single(x => x.Account == a);

    [Fact]
    public void Budget_report_compares_budget_and_actual_per_period()
    {
        var g = new BudgetScenario();
        var r = g.S.Run("budget-report", o => o.Set("showDifference", true));
        var d = r.GetData<BudgetReport>();
        Assert.Equal(12, d.Periods.Count);
        var food = Row(d, g.S.Food);
        Assert.Equal((R(300), R(200), R(100)), (food.Cells[0].Budget, food.Cells[0].Actual, food.Cells[0].Difference));     // difference = budget - actual
        Assert.Equal((R(300), R(150), R(150)), (food.Cells[1].Budget, food.Cells[1].Actual, food.Cells[1].Difference));
        Assert.Equal((R(1800), R(350)), (food.Total.Budget, food.Total.Actual));
        var salary = Row(d, g.S.Salary);
        Assert.Equal((R(3000), R(3000), R(0)), (salary.Cells[0].Budget, salary.Cells[0].Actual, salary.Cells[0].Difference));   // credit accounts sign-reversed
        Assert.Equal(R(3000), salary.Cells[1].Difference);
        var expenses = Row(d, g.S.Expenses);
        Assert.Equal((R(1300), R(1150)), (expenses.Cells[1].Budget, expenses.Cells[1].Actual));                             // parents roll their children up

        var section = r.Sections[0];
        Assert.Equal(1 + 12 * 3 + 3, section.Columns.Count);                                                               // account, Bgt/Act/Diff per period, total
        var foodRow = section.Rows.Single(x => x.AccountId == g.S.Food.Id);
        Assert.Equal(new[] { R(300), R(200), R(100) }, foodRow.Cells.Skip(1).Take(3).Select(c => c.Value!.Value));
        Assert.Equal(1, foodRow.Indent);
    }

    [Fact]
    public void Budget_report_period_range_accumulation_and_zero_rows()
    {
        var g = new BudgetScenario();
        var ranged = g.S.Run("budget-report", o =>
        {
            o.Set("rangeStart", BudgetPeriodSelector.Manual); o.Set("rangeStartManual", 2); o.Set("rangeEnd", BudgetPeriodSelector.Manual); o.Set("rangeEndManual", 3);
        }).GetData<BudgetReport>();
        Assert.Equal(new[] { 1, 2 }, ranged.Periods.Select(p => p.Period));         // manual periods are one-based in the options
        Assert.Equal(R(150), Row(ranged, g.S.Food).Cells[0].Actual);

        var accumulated = g.S.Run("budget-report", o => o.Set("accumulate", true)).GetData<BudgetReport>();
        Assert.Equal((R(900), R(350)), (Row(accumulated, g.S.Food).Cells[2].Budget, Row(accumulated, g.S.Food).Cells[2].Actual));

        var current = g.S.Run("budget-report", o => { o.Set("rangeStart", BudgetPeriodSelector.Current); o.Set("rangeEnd", BudgetPeriodSelector.Current); }).GetData<BudgetReport>();
        Assert.Equal(5, Assert.Single(current.Periods).Period);                     // June 2026

        var r = g.S.Run("budget-report");
        Assert.DoesNotContain(r.Sections[0].Rows, x => x.AccountId == g.S.Opening.Id);    // nothing budgeted, nothing booked in 2026
        var all = g.S.Run("budget-report", o => o.Set("showZeroRows", true));
        Assert.Contains(all.Sections[0].Rows, x => x.AccountId == g.S.Opening.Id);
    }

    [Fact]
    public void Budget_income_statement_totals_the_budget()
    {
        var g = new BudgetScenario();
        var d = g.S.Run("budget-income-statement").GetData<BudgetIncomeStatementData>();
        Assert.Equal(R(18000), d.TotalRevenue);
        Assert.Equal(R(7800), d.TotalExpenses);
        Assert.Equal(R(10200), d.NetIncome);
        var q1 = g.S.Run("budget-income-statement", o =>
        {
            o.Set("usePeriodRange", true); o.Set("rangeStart", BudgetPeriodSelector.First); o.Set("rangeEnd", BudgetPeriodSelector.Manual); o.Set("rangeEndManual", 3);
        }).GetData<BudgetIncomeStatementData>();
        Assert.Equal((0, 2), (q1.FromPeriod, q1.ToPeriod));
        Assert.Equal(R(9000 - 3900), q1.NetIncome);
    }

    [Fact]
    public void Budget_balance_sheet_adds_budgeted_income_to_the_opening_position()
    {
        var g = new BudgetScenario();
        g.Service.SetValue(g.Budget, g.S.Bank, 0, 10200);                 // where the budgeted surplus goes
        var d = g.S.Run("budget-balance-sheet").GetData<BudgetBalanceSheetData>();
        Assert.Equal(R(20200), d.TotalAssets);                            // 10,000 at the budget start + 10,200 budgeted
        Assert.Equal(R(0), d.TotalLiabilities);
        Assert.Equal(R(10000), d.Equity);
        Assert.Equal(R(0), d.ExistingRetainedEarnings);
        Assert.Equal(R(10200), d.NewRetainedEarnings);
        Assert.Equal(d.TotalAssets, d.TotalLiabilitiesAndEquity);
    }

    [Fact]
    public void Budget_flow_shows_one_period()
    {
        var g = new BudgetScenario();
        var d = g.S.Run("budget-flow", o => { o.Set("period", BudgetPeriodSelector.Manual); o.Set("periodManual", 2); }).GetData<BudgetFlowData>();
        Assert.Equal(1, d.Period);                                         // February
        Assert.Equal((R(3000), R(0)), (d.Income.Single().Budgeted, d.Income.Single().Actual));
        Assert.Equal(new[] { ("Food", R(300), R(150)), ("Rent", R(1000), R(1000)) }, d.Expenses.Select(l => (l.Account.Name, l.Budgeted, l.Actual)));
        Assert.Empty(d.Transfers);
        Assert.Equal(R(1700), d.RemainingBudgeted);
    }

    [Fact]
    public void Budget_chart_runs_budget_against_actual()
    {
        var g = new BudgetScenario();
        var d = g.S.Run("budget-barchart", o => o.Set("account", g.S.Food)).GetData<TimeSeriesData>();
        Assert.Equal(R(900), d["Budget"].Values[2]);                      // running sums
        Assert.Equal(R(350), d["Actual"].Values[2]);
        var perPeriod = g.S.Run("budget-barchart", o => { o.Set("account", g.S.Food); o.Set("runningSum", false); }).GetData<TimeSeriesData>();
        Assert.Equal(new[] { R(200), R(150), R(0) }, perPeriod["Actual"].Values.Take(3));
    }

    [Fact]
    public void Budget_option_selects_a_budget_and_defaults_to_the_books_default()
    {
        var g = new BudgetScenario();
        var other = g.Service.Create("Lean", Recurrence.Create(1, PeriodType.Month, D(1, 1)), numPeriods: 12);
        g.Service.SetValue(other, g.S.Food, 0, 50);
        g.Service.SetDefault(g.Budget);
        Assert.Same(g.Budget, g.S.Run("budget-report").GetData<BudgetReport>().Budget);
        var lean = g.S.Run("budget-report", o => o.Set("budget", other)).GetData<BudgetReport>();
        Assert.Same(other, lean.Budget);
        Assert.Equal(R(50), Row(lean, g.S.Food).Cells[0].Budget);
        Assert.Contains("No budget", Assert.Single(new SampleBook().Run("budget-report").Notices));
    }
}
