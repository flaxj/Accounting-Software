using AccountingSoftware.Investments;
using AccountingSoftware.Web.Insights.Pages.Investments;
using AccountingSoftware.Web.Insights.Pages.Reports;

namespace AccountingSoftware.Web.Insights.Tests;

public class PortfolioTests : InsightsTest
{
    private (Rational Units, Rational LatestPrice, DateOnly PriceDate, Rational LotBasis, Rational LotGain) Acme() => Read(book =>
    {
        var acme = book.Accounts.Single(a => a.FullName == AcmePath);
        var price = book.Prices.LookupLatest(acme.Commodity!, book.DefaultCurrency)!;
        var lots = new LotService(book).DescribeLots(acme, includeClosed: true);
        return (acme.Balance, price.Value, price.Date, lots.Aggregate(Rational.Zero, (s, l) => s + l.RemainingBasis), lots.Aggregate(Rational.Zero, (s, l) => s + l.RealizedGain));
    });

    [Fact]
    public void Portfolio_shows_the_demo_holding_with_the_engines_price_and_value()
    {
        LoadDemoCompany(user: "manager");
        RenderPage<PortfolioPage>();

        var acme = Acme();
        var engine = Read(book =>
        {
            var r = new PortfolioService(book).Portfolio(new PortfolioOptions());
            var row = r.Rows.Single();
            return (r.TotalValue, r.Date, row.Units, row.Price, row.Value);
        });
        Assert.Equal(acme.Units, engine.Units);
        Assert.Equal(acme.LatestPrice, engine.Price);
        Assert.Equal(acme.Units * acme.LatestPrice, engine.Value);
        Assert.Equal(engine.Value, engine.TotalValue);
        Assert.True(acme.Units.IsPositive);

        var row = TableRows("Holdings").Single();
        Assert.Equal(new[] { AcmePath, "ACME", Ui.Shares(acme.Units), Ui.Price(acme.LatestPrice), Plain(engine.Value), "100.0 %" }, row);
        Assert.Equal(Usd(engine.TotalValue), Tile("Portfolio value"));
        Assert.Equal("At " + Money.Date(engine.Date), TileNote("Portfolio value"));
        Assert.Equal("1", Tile("Holdings"));
        Assert.Equal("ACME", Tile("Largest position"));
        Assert.Equal("100.00 % of the portfolio", TileNote("Largest position"));
        Assert.Contains(Usd(engine.TotalValue), Norm(Find("table tfoot").TextContent));
        Assert.Single(FindAll("svg[aria-label='Portfolio allocation by security'] .chart-slice"));
        AssertNoErrors();
    }

    [Fact]
    public void Portfolio_options_revalue_the_holding_and_the_csv_has_the_same_figures()
    {
        LoadDemoCompany(user: "manager");
        RenderPage<PortfolioPage>();
        var acme = Acme();

        // at average cost the holding is worth what its open lots cost
        SelectOption("Price source", "Average cost");
        var cost = Read(book => new PortfolioService(book).Portfolio(new PortfolioOptions { PriceSource = ReportPriceSource.AverageCost }).TotalValue);
        Assert.Equal(Usd(cost), Tile("Portfolio value"));
        Assert.Equal(Plain(cost), TableRows("Holdings").Single()[4]);
        Assert.NotEqual(acme.Units * acme.LatestPrice, cost);

        // an earlier date: the shares held then, at the last price up to that day
        DateOnly earlier = YearStart.AddDays(-1);
        SelectOption("Price source", "Last price up to the date");
        Fill("Valuation date", earlier);
        var then = Read(book =>
        {
            var account = book.Accounts.Single(a => a.FullName == AcmePath);
            var price = book.Prices.GetPrices(account.Commodity!, book.DefaultCurrency).Where(p => p.Date <= earlier).OrderBy(p => p.Time).Last();
            return (Units: account.GetBalanceAsOf(earlier), Price: price.Value);
        });
        Assert.NotEqual(acme.Units, then.Units);
        var row = TableRows("Holdings").Single();
        Assert.Equal(Ui.Shares(then.Units), row[2]);
        Assert.Equal(Ui.Price(then.Price), row[3]);
        Assert.Equal(Plain(then.Units * then.Price), row[4]);
        Assert.Equal(Usd(then.Units * then.Price), Tile("Portfolio value"));
        Assert.Equal("At " + Money.Date(earlier), TileNote("Portfolio value"));

        Click("CSV");
        var file = Downloads.Single();
        Assert.Equal("portfolio.csv", file.FileName);
        var lines = file.Text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("Account,Symbol,Shares,Price,Value,Currency", lines[0].TrimStart('\uFEFF'));
        Assert.Equal($"\"{AcmePath}\",ACME,{Money.Number(then.Units, 4, group: false)},{Money.Number(then.Price, 6, group: false)},{Money.Format(then.Units * then.Price, null, group: false)},USD", lines[1]);
        Assert.Equal(2, lines.Length);

        // before the first purchase there is nothing to show
        Fill("Valuation date", new DateOnly(FiscalYear - 2, 1, 1));
        AssertText("No holdings");
        Assert.Equal("0", Tile("Holdings"));
        Check("Include accounts without shares");
        Assert.Equal(Ui.Shares(Rational.Zero), TableRows("Holdings").Single()[2]);
        AssertNoErrors();
    }

    [Fact]
    public void A_holding_opens_its_security_page_with_lots_transactions_prices_and_trade_links()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<PortfolioPage>();
        var acme = Acme();

        using (Within(".card-flush")) ClickRow("ACME");
        AssertUrl("/insights/investments/security/" + AcmeId.ToString("D"));
        Page<SecurityPage>();
        AssertText("ACME - Acme Industries Inc.");
        Assert.Equal(Ui.Shares(acme.Units), Tile("Shares held"));
        Assert.Equal("2 open lots, policy " + Read(book => LotPolicies.Resolve(LotPolicies.Get(book.Accounts.Single(a => a.FullName == AcmePath))).DisplayName), TileNote("Shares held"));
        var adv = Read(book =>
        {
            var account = book.Accounts.Single(a => a.FullName == AcmePath);
            var r = new PortfolioService(book).AdvancedPortfolio(new AdvancedPortfolioOptions { Accounts = new[] { account }, IncludeZeroShares = true }).Rows.Single();
            return (r.Value, r.Basis, r.RealizedGain, r.UnrealizedGain, r.Income, Entries: account.Splits.Count, Prices: book.Prices.GetPrices(account.Commodity!, book.DefaultCurrency).Count());
        });
        Assert.Equal(Usd(adv.Value), Tile("Market value"));
        Assert.Equal(Usd(adv.Basis), Tile("Cost basis"));
        Assert.Equal(Usd(adv.RealizedGain), Tile("Realized gain"));
        Assert.Equal(Usd(adv.UnrealizedGain), Tile("Unrealized gain"));
        Assert.Equal(Usd(adv.Income), Tile("Income"));
        Assert.True(adv.Income.IsPositive, "The demo pays quarterly dividends.");
        Assert.Equal("Latest stored price " + Money.Date(acme.PriceDate), TileNote("Price"));

        var lots = TableRows("Lots of the account");
        Assert.Equal(2, lots.Count);
        Assert.Equal(Plain(acme.LotBasis), Plain(Read(book => new LotService(book).DescribeLots(book.Accounts.Single(a => a.FullName == AcmePath), true).Aggregate(Rational.Zero, (s, l) => s + l.RemainingBasis))));
        Assert.All(lots, l => Assert.Equal("Open", l[^1]));

        Click("Transactions");
        Assert.Equal(adv.Entries, TableRows("Transactions of the account").Count);
        ClickRow("Sell", nth: 0);
        AssertDialog("Transaction");
        Assert.Contains(AcmePath, Text);
        Click("Close dialog");

        Click("Price history");
        Assert.NotEmpty(FindAll("svg[aria-label='Price history'] polyline.chart-line"));
        AssertText($"1-25 of {adv.Prices}");

        Click("Sell");
        AssertUrl($"/insights/investments/trade?account={AcmeId:D}&kind=Sell");
        Page<TradePage>();
        Assert.Equal(AcmeId.ToString(), ValueOf("Stock or fund account"));
        Assert.Equal("Sell", ValueOf("All kinds"));
        AssertNoErrors();
    }

    [Fact]
    public void An_unknown_security_account_is_explained()
    {
        LoadDemoCompany(user: "clerk");
        RenderPageWith<SecurityPage>(new { AccountId = AccountId(Checking) });
        AssertText("Security account not found");
        Click("Back to the portfolio");
        Page<PortfolioPage>();
        AssertNoErrors();
    }

    [Fact]
    public void Advanced_portfolio_figures_match_the_engine_and_fifo_basis_matches_the_lots()
    {
        LoadDemoCompany(user: "manager");
        RenderPage<AdvancedPortfolioPage>();
        var acme = Acme();

        var avg = Read(book =>
        {
            var t = new PortfolioService(book).AdvancedPortfolio(new AdvancedPortfolioOptions { PriceSource = ReportPriceSource.PriceDbNearest }).Totals;
            return (t.Value, t.Basis, t.RealizedGain, t.UnrealizedGain, t.TotalGain, t.Income, t.BrokerageFees, t.TotalReturn, t.RateOfReturn);
        });
        Assert.Equal(acme.Units * acme.LatestPrice, avg.Value);
        Assert.Equal(avg.RealizedGain + avg.UnrealizedGain, avg.TotalGain);
        Assert.Equal(avg.Value - avg.Basis, avg.UnrealizedGain);
        Assert.Equal(Usd(avg.Value), Tile("Market value"));
        Assert.Equal(Usd(avg.Basis), Tile("Cost basis"));
        Assert.Equal(Usd(avg.UnrealizedGain), Tile("Unrealized gain"));
        Assert.Equal(Usd(avg.RealizedGain), Tile("Realized gain"));
        Assert.Equal(Usd(avg.TotalGain), Tile("Total gain"));
        Assert.Equal(Usd(avg.Income), Tile("Income"));
        Assert.Equal(Usd(avg.BrokerageFees), Tile("Brokerage fees"));
        Assert.Equal(Usd(avg.TotalReturn), Tile("Total return"));
        Assert.Equal("Rate of return " + Ui.Percent(avg.RateOfReturn), TileNote("Total return"));
        // income: the dividends the demo posted against the security
        Assert.True(avg.Income.IsPositive);

        // first in, first out is the demo's lot policy: basis and realized gain are those of the lots
        // (the lots carry the purchase price; commissions were posted to an expense account, so they are left out here)
        SelectOption("Basis method", "First in, first out");
        Assert.NotEqual(Usd(acme.LotBasis), Tile("Cost basis"));
        SelectOption("Brokerage fees", "Ignore");
        var fifo = Read(book =>
        {
            var t = new PortfolioService(book).AdvancedPortfolio(new AdvancedPortfolioOptions { PriceSource = ReportPriceSource.PriceDbNearest, BasisMethod = BasisMethod.Fifo, FeeHandling = FeeHandling.Ignore }).Totals;
            return (t.Basis, t.RealizedGain);
        });
        Assert.Equal(acme.LotBasis, fifo.Basis);
        Assert.Equal(acme.LotGain, fifo.RealizedGain);
        Assert.True(acme.LotGain.IsPositive);
        Assert.Equal(Usd(acme.LotBasis), Tile("Cost basis"));
        Assert.Equal(Usd(acme.LotGain), Tile("Realized gain"));
        var row = TableRows("Advanced portfolio").Single();
        var headers = TableHeaders("Advanced portfolio").ToList();
        Assert.Equal(Plain(acme.LotBasis), row[headers.IndexOf("Basis")]);
        Assert.Equal(Plain(acme.LotGain), row[headers.IndexOf("Realized")]);
        Assert.Equal(Ui.Shares(acme.Units), row[headers.IndexOf("Shares")]);
        Assert.NotEmpty(FindAll("svg[aria-label='Realized and unrealized gain by security'] rect.chart-bar"));

        Click("CSV");
        var lines = Downloads.Single().Text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);
        Assert.StartsWith($"\"{AcmePath}\",ACME,", lines[1]);
        Assert.Contains("," + Money.Format(acme.LotGain, null, group: false) + ",", lines[1]);
        Assert.StartsWith("\"Total\"", lines[2]);
        AssertNoErrors();
    }

    [Fact]
    public void Capital_gains_of_a_year_are_those_realized_by_the_sale_of_that_year()
    {
        LoadDemoCompany(user: "manager");
        RenderPage<GainsPage>();
        var acme = Acme();
        Assert.Equal(2, TableRows("Capital gains by lot").Count);
        Assert.Equal(Usd(acme.LotGain), Tile("Realized in the period"));

        SelectOption("Period", "Year " + FiscalYear);
        Assert.Equal(Money.Date(YearStart), ValueOf("From"));
        Assert.Equal(Money.Date(YearEnd), ValueOf("To"));
        var year = Read(book =>
        {
            var r = new PortfolioService(book).InvestmentLots(new InvestmentLotsOptions { From = YearStart, To = YearEnd, PriceSource = ReportPriceSource.PriceDbBefore });
            return (Short: r.Rows.Aggregate(Rational.Zero, (s, x) => s + x.ShortTermGain), Long: r.Rows.Aggregate(Rational.Zero, (s, x) => s + x.LongTermGain));
        });
        Assert.Equal(acme.LotGain, year.Short + year.Long);      // the demo's only sale is in the financial year
        Assert.Equal(Usd(year.Short), Tile("Short-term gain (USD)"));
        Assert.Equal(Usd(year.Long), Tile("Long-term gain (USD)"));
        Assert.Equal(Usd(acme.LotGain), Tile("Realized in the period"));
        // the gain posted to the capital gains account in the year is the same amount
        Assert.Equal(acme.LotGain, -PostedValue(a => a.FullName == "Income:Capital Gains", YearStart, YearEnd));

        // the holding period decides: with a ten-year limit the whole gain is short-term
        Fill("Long-term after (years)", "10");
        Assert.Equal(Usd(acme.LotGain), Tile("Short-term gain (USD)"));
        Assert.Equal(Usd(Rational.Zero), Tile("Long-term gain (USD)"));
        Fill("Long-term after (years)", "soon");
        Assert.Equal("Enter a number of years, for example 1.", FieldError("Long-term after (years)"));

        SelectOption("Period", "Year " + (FiscalYear - 1));
        Assert.Equal(Usd(Rational.Zero), Tile("Realized in the period"));

        Click("CSV");
        var lines = Downloads.Single().Text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);
        Assert.All(lines.Skip(1), l => Assert.StartsWith($"\"{AcmePath}\",\"Lot ", l));

        Click(AcmePath, nth: 0);
        Page<LotsPage>();
        AssertUrl("/insights/investments/lots/" + AcmeId.ToString("D"));
        AssertNoErrorPanel();
    }

    [Fact]
    public void The_investment_strip_links_every_investment_page()
    {
        LoadDemoCompany(user: "manager");
        RenderPage<PortfolioPage>();
        foreach (var (label, check) in new (string, Action)[]
                 {
                     ("Advanced portfolio", () => Page<AdvancedPortfolioPage>()), ("Capital gains", () => Page<GainsPage>()), ("Stock transaction", () => Page<TradePage>()),
                     ("Lots", () => Page<LotsPage>()), ("Prices", () => Page<PricesPage>()), ("Quotes", () => Page<QuotesPage>()), ("Portfolio", () => Page<PortfolioPage>()),
                 })
        {
            using (Within("nav[aria-label='Investment pages']")) Click(label);
            check();
            AssertNoErrors();
        }
    }
}
