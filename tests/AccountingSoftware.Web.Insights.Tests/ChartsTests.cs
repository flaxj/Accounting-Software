using AccountingSoftware.Reports;
using AccountingSoftware.Web.Insights.Pages;

namespace AccountingSoftware.Web.Insights.Tests;

public class ChartsTests : InsightsTest
{
    public static IEnumerable<object[]> ChartIds() => Ui.ChartReports.Select(c => new object[] { c.Id, c.Label });

    private const string Marks = "svg.chart-svg rect.chart-bar, svg.chart-svg polyline.chart-line, svg.chart-svg path.chart-slice";

    [Theory]
    [MemberData(nameof(ChartIds))]
    public void Every_chart_of_the_charts_page_draws_marks_for_the_demo(string id, string label)
    {
        LoadDemoCompany(user: "manager");
        RenderPageWith<Charts>(new { Id = id });

        AssertNoErrors();
        AssertText("Charts: " + label);
        Assert.Equal(id, Find("a[aria-current='page']").GetAttribute("href")!.Split('/')[^1]);
        Assert.True(FindAll(Marks).Count > 0, $"The chart '{id}' draws nothing: {Norm(Find("article.report").TextContent)}");
        Assert.NotEmpty(FindAll("svg.chart-svg[role='img'][aria-label]"));
        AssertNoErrorPanel();
    }

    [Fact]
    public void The_switch_strip_moves_between_charts_and_starts_each_with_its_own_defaults()
    {
        LoadDemoCompany(user: "manager");
        RenderPage<Charts>();
        AssertText("Charts: Net worth (line)");
        Assert.NotEmpty(FindAll("polyline.chart-line"));
        SelectOption("Step Size", "Quarter");

        Click("Net worth (bars)");
        AssertUrl("/insights/charts/net-worth-barchart");
        AssertText("Charts: Net worth (bars)");
        Assert.NotEmpty(FindAll("rect.chart-bar"));
        Assert.Empty(FindAll("polyline.chart-line"));
        Assert.Equal("Month", ValueOf("Step Size"));

        using (Within("nav[aria-label='Category pie charts']")) Click("Expenses");
        AssertUrl("/insights/charts/expense-piechart");
        Assert.NotEmpty(FindAll("path.chart-slice"));
        Assert.False(HasField("Step Size"));
        AssertNoErrors();
    }

    [Fact]
    public void Net_worth_over_the_year_by_quarter_matches_the_engine_and_the_table_option_adds_the_figures()
    {
        LoadDemoCompany(user: "manager");
        RenderPage<Charts>();
        SetFixedDate("Start Date", YearStart);
        SetFixedDate("End Date", YearEnd);
        int monthly = FindAll("circle.chart-point").Count;

        SelectOption("Step Size", "Quarter");

        var d = Read(book =>
        {
            var data = Registry.Run(book, "net-worth-linechart", o => o.Set("from", YearStart).Set("to", YearEnd).Set("step", StepSize.Quarter)).GetData<TimeSeriesData>();
            return (Dates: data.Dates.ToList(), Series: data.Series.Select(s => (s.Name, Last: s.Values[^1])).ToList());
        });
        Assert.Equal(3, d.Series.Count);
        Assert.Equal(d.Series.Count, FindAll("polyline.chart-line").Count);
        Assert.Equal(d.Series.Count * d.Dates.Count, FindAll("circle.chart-point").Count);
        Assert.True(FindAll("circle.chart-point").Count < monthly);
        foreach (var (name, last) in d.Series)
        {
            Assert.Equal(Usd(last), Tile(name + " (last point)"));
            Assert.Equal("At " + Money.Date(d.Dates[^1]), TileNote(name + " (last point)"));
        }
        Rational assets = d.Series.Single(s => s.Name == "Assets").Last, liabilities = d.Series.Single(s => s.Name == "Liabilities").Last, net = d.Series.Single(s => s.Name == "Net Worth").Last;
        Assert.Equal(net, assets - liabilities.Abs());

        Assert.False(Exists("[data-section='table']"));
        Check("Show table");
        Assert.Equal(d.Dates.Count, SectionRows("table").Count);
        Assert.Contains(SectionRows("table")[^1], c => c.Contains(Plain(net)));

        Check("Show Net Worth", false);
        Assert.Equal(2, FindAll("polyline.chart-line").Count);
        AssertNoErrors();
    }

    [Fact]
    public void Expense_pie_of_the_year_adds_up_to_the_ledger_and_follows_the_slice_limit()
    {
        LoadDemoCompany(user: "manager");
        RenderPageWith<Charts>(new { Id = "expense-piechart" });
        SetFixedDate("Start Date", YearStart);
        SetFixedDate("End Date", YearEnd);

        var d = Read(book =>
        {
            var data = Registry.Run(book, "expense-piechart", o => o.Set("from", YearStart).Set("to", YearEnd)).GetData<ChartReports.PieData>();
            return (data.Total, Slices: data.Slices.Select(s => (s.Name, s.Amount)).ToList());
        });
        Rational expenses = PostedValue(a => a.Type == AccountType.Expense, YearStart, YearEnd);
        Assert.Equal(expenses, d.Total);
        Assert.Equal(Usd(expenses), Tile("Total"));
        Assert.Equal(d.Slices.Count.ToString(), Tile("Categories"));
        Assert.Equal(d.Slices.Count, FindAll("path.chart-slice").Count);
        foreach (var (name, amount) in d.Slices)
            Assert.Contains(SectionRows("chart"), r => r[0] == name && r[1].Contains(Plain(amount)));
        Assert.Contains(Plain(expenses), SectionRow("chart", "Total")[1]);

        Fill("Maximum Slices", "3");
        Assert.Equal(3, FindAll("path.chart-slice").Count);
        Assert.Equal("3", Tile("Categories"));
        Assert.Contains(SectionRows("chart"), r => r[0] == "Other");
        Assert.Equal(Usd(expenses), Tile("Total"));
        AssertNoErrors();
    }

    [Fact]
    public void Security_pie_shows_the_demo_holding_at_its_market_value()
    {
        LoadDemoCompany(user: "manager");
        RenderPageWith<Charts>(new { Id = "securities-piechart" });

        var (units, price) = Read(book =>
        {
            var acme = book.Accounts.Single(a => a.FullName == AcmePath);
            return (acme.Balance, book.Prices.LookupLatest(acme.Commodity!, book.DefaultCurrency)!.Value);
        });
        Rational value = units * price;
        Assert.True(value.IsPositive);
        AssertNoText("No data");
        Assert.Single(FindAll("path.chart-slice, svg.chart-svg circle.chart-slice"));
        Assert.Equal(Usd(value), Tile("Total"));
        Assert.Contains(Plain(value), SectionRow("chart", "ACME")[1]);

        // a level limit above the holdings no longer empties the pie: an account below the limit with no selected
        // ancestor at the limit is its own slice
        Fill("Show Accounts until level", "1");
        AssertNoText("No data");
        Assert.Equal(Usd(value), Tile("Total"));
        Assert.Contains(Plain(value), SectionRow("chart", "ACME")[1]);
        Click("Defaults");
        Assert.Equal(Usd(value), Tile("Total"));
        AssertNoErrors();
    }
}
