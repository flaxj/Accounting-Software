using AccountingSoftware.Core;
using static AccountingSoftware.Reports.Tests.SampleBook;

namespace AccountingSoftware.Reports.Tests;

public class EngineTests
{
    [Fact]
    public void Collector_keeps_one_total_per_commodity()
    {
        var s = new SampleBook(false);
        var c = new CommodityCollector().Add(s.Usd, 10).Add(s.Eur, 5).Add(s.Usd, R(2.50m));
        Assert.Equal(R(12.50m), c.Get(s.Usd));
        Assert.Equal(R(5), c.Get(s.Eur));
        Assert.False(c.IsOnly(s.Usd));
        var d = c - new CommodityCollector(s.Eur, 5);
        Assert.True(d.IsOnly(s.Usd));
        Assert.Equal(R(-12.50m), c.Negated().Get(s.Usd));
        Assert.Single(d.RemoveZeros().ToMonetaries());
        Assert.True((c - c).IsAllZero);
        Assert.Equal(R(12.50m), c.Get(s.Usd));   // operators do not mutate their operands
    }

    [Fact]
    public void Closing_pattern_matches_description_or_flag()
    {
        var s = new SampleBook(false);
        var byText = s.Book.Post(D(12, 31), "Year-end closing entries", (s.Salary, 10), (s.Opening, -10));
        var flagged = s.Book.Post(D(12, 31), "Books closed", (s.Salary, 10), (s.Opening, -10));
        flagged.Edit(t => t.IsClosing = true);
        var plain = s.Book.Post(D(12, 31), "Something else", (s.Salary, 10), (s.Opening, -10));
        var p = TransactionPattern.DefaultClosing;
        Assert.True(p.Matches(byText));      // case-insensitive substring
        Assert.True(p.Matches(flagged));     // closing flag
        Assert.False(p.Matches(plain));
        Assert.False(new TransactionPattern("Closing Entries", CaseSensitive: true).Matches(byText));
        Assert.True(new TransactionPattern("^Year.*entries$", IsRegex: true).Matches(byText));
        Assert.False(TransactionPattern.DefaultAdjusting.Matches(flagged));
    }

    [Fact]
    public void Steps_build_date_lists()
    {
        Assert.Equal(new[] { D(1, 31), D(2, 28), D(3, 31) }.Length, Steps.DateList(D(1, 31), D(3, 31), StepSize.Month).Count);
        Assert.Equal(D(4, 1), Steps.Add(D(1, 1), StepSize.Quarter));
        Assert.Equal(D(1, 15), Steps.Add(D(1, 1), StepSize.TwoWeek));
        var weekly = Steps.DateList(D(1, 1), D(1, 22), StepSize.Week);
        Assert.Equal(new[] { D(1, 1), D(1, 8), D(1, 15), D(1, 22) }, weekly);
    }

    [Fact]
    public void Price_database_sources_pick_the_documented_price()
    {
        var s = new SampleBook();
        var at = D(4, 1);
        Assert.Equal(R(1.10m), new ExchangeRates(s.Book, ExchangeSource.PriceDbBefore, s.Usd, D(5, 31)).Rate(s.Eur, s.Usd));
        Assert.Equal(R(1.20m), new ExchangeRates(s.Book, ExchangeSource.PriceDbNearest, s.Usd, D(5, 31)).Rate(s.Eur, s.Usd));
        Assert.Equal(R(1.10m), new ExchangeRates(s.Book, ExchangeSource.PriceDbNearest, s.Usd, D(5, 31)).Rate(s.Eur, s.Usd, at));
        Assert.Equal(R(1.20m), new ExchangeRates(s.Book, ExchangeSource.PriceDbLatest, s.Usd, D(1, 1)).Rate(s.Eur, s.Usd));
        Assert.Equal(Rational.One, new ExchangeRates(s.Book, ExchangeSource.PriceDbLatest, s.Usd, D(1, 1)).Rate(s.Usd, s.Usd));
    }

    [Fact]
    public void Cost_sources_use_the_books_own_exchanges()
    {
        var s = new SampleBook();
        // a second purchase at a different rate: 500 EUR for 650 USD -> 1000 EUR cost 1200 USD
        var t = s.Book.NewTransaction(s.Usd, D(5, 1), "More euros");
        t.AddSplit(s.EuroBank, 500, 650);
        t.AddSplit(s.Bank, -650);
        t.Commit();
        var avg = new ExchangeRates(s.Book, ExchangeSource.AverageCost, s.Usd, D(6, 15));
        var weighted = new ExchangeRates(s.Book, ExchangeSource.WeightedAverage, s.Usd, D(6, 15));
        Assert.Equal(R(1.2m), avg.Rate(s.Eur, s.Usd));
        Assert.Equal(R(1.2m), weighted.Rate(s.Eur, s.Usd));
        Assert.Equal(R(1.1m), weighted.Rate(s.Eur, s.Usd, D(3, 20)));     // time-varying: the running average nearest that day
        Assert.Equal(R(1200), avg.Convert(1000, s.Eur));
    }

    [Fact]
    public void Missing_rate_converts_to_zero_and_sum_rounds_each_commodity()
    {
        var s = new SampleBook(false);
        var gbp = s.Book.Commodities.Currency("GBP");
        var ex = new ExchangeRates(s.Book, ExchangeSource.PriceDbNearest, s.Usd, D(6, 15));
        Assert.False(ex.HasRate(gbp));
        Assert.Equal(Rational.Zero, ex.Convert(100, gbp));
        s.Book.Prices.Add(s.Eur, s.Usd, D(6, 1), new Rational(1, 3));
        var c = new CommodityCollector().Add(s.Usd, R(1.00m)).Add(s.Eur, R(0.05m)).Add(gbp, 77);
        // 0.05 / 3 = 0.01666.. -> 0.02; GBP has no rate -> 0
        Assert.Equal(R(1.02m), ex.Sum(c));
    }

    [Fact]
    public void Rate_through_one_intermediate_currency()
    {
        var s = new SampleBook(false);
        var gbp = s.Book.Commodities.Currency("GBP");
        s.Book.Prices.Add(gbp, s.Eur, D(6, 1), R(1.25m));
        s.Book.Prices.Add(s.Eur, s.Usd, D(6, 1), R(1.20m));
        var ex = new ExchangeRates(s.Book, ExchangeSource.PriceDbLatest, s.Usd, D(6, 15));
        Assert.Equal(R(1.5m), ex.Rate(gbp, s.Usd));
        Assert.Equal(R(150), ex.Convert(100, gbp));
    }

    [Fact]
    public void Balances_respect_dates_and_closing_entries()
    {
        var s = new SampleBook();
        Assert.Equal(R(12800), Balances.BalanceAt(s.Bank, D(1, 31)).Get(s.Usd));
        Assert.Equal(R(-3000), Balances.PeriodChange(s.Salary, D(1, 1), D(1, 31)).Get(s.Usd));
        var close = s.Book.Post(D(6, 10), "Closing entries", (s.Salary, 6000), (s.Opening, -6000));
        close.Edit(t => t.IsClosing = true);
        Assert.Equal(R(-6000), Balances.PeriodChange(s.Salary, D(1, 1), D(6, 15)).Get(s.Usd));                          // closing excluded
        Assert.Equal(R(0), Balances.PeriodChange(s.Salary, D(1, 1), D(6, 15), includeClosing: true).Get(s.Usd));
        Assert.Equal(R(6000), Balances.PeriodChange(s.Salary, D(1, 1), D(6, 15), onlyMatching: TransactionPattern.DefaultClosing).Get(s.Usd));
        Assert.Equal(R(550), Balances.CostValueAt(new[] { s.EuroBank }, D(6, 15)).Get(s.Usd));
        Assert.NotNull(close);
    }

    [Fact]
    public void Account_table_lists_the_hierarchy_with_recursive_balances()
    {
        var s = new SampleBook();
        var rows = AccountTable.Build(s.Book, Balances.OfClasses(s.Book, AccountClass.Asset), new AccountTableOptions { End = D(6, 15) });
        Assert.Equal(new[] { "Assets", "Bank", "Cash", "Euro Bank" }, rows.Select(r => r.Label));
        Assert.Equal(new[] { 0, 1, 1, 1 }, rows.Select(r => r.DisplayDepth));   // zero-based indent
        Assert.True(rows[0].OwnBalance.IsAllZero);
        Assert.Equal(R(14275), rows[0].RecursiveBalance.Get(s.Usd));
        Assert.Equal(R(500), rows[0].RecursiveBalance.Get(s.Eur));
    }

    [Fact]
    public void Account_table_depth_limit_summarizes_or_truncates()
    {
        var s = new SampleBook();
        var assets = Balances.OfClasses(s.Book, AccountClass.Asset);
        var summarized = AccountTable.Build(s.Book, assets, new AccountTableOptions { End = D(6, 15), DepthLimit = 1 });
        var row = Assert.Single(summarized);
        Assert.True(row.AtDepthLimit);
        Assert.Equal(R(14275), row.DisplayBalance(ParentBalanceMode.Immediate, DepthLimitBehavior.Summarize)!.Get(s.Usd));
        var truncated = AccountTable.Build(s.Book, assets, new AccountTableOptions { End = D(6, 15), DepthLimit = 1, LimitBehavior = DepthLimitBehavior.Truncate });
        Assert.True(Assert.Single(truncated).DisplayBalance(ParentBalanceMode.Immediate, DepthLimitBehavior.Truncate)!.IsAllZero);
        var flat = AccountTable.Build(s.Book, assets, new AccountTableOptions { End = D(6, 15), DepthLimit = 1, LimitBehavior = DepthLimitBehavior.Flatten });
        Assert.Equal(4, flat.Count);
        Assert.All(flat, r => Assert.Equal(0, r.DisplayDepth));
    }

    [Fact]
    public void Account_table_omits_zero_rows_and_adds_parent_subtotals()
    {
        var s = new SampleBook();
        var all = Balances.OfClasses(s.Book, AccountClass.Asset, AccountClass.Liability);
        var jan = AccountTable.Build(s.Book, all, new AccountTableOptions { End = D(1, 31), ShowZeroBalanceAccounts = false });
        Assert.Equal(new[] { "Assets", "Bank" }, jan.Select(r => r.Label));      // the parent stays because a child is shown
        var totals = AccountTable.Build(s.Book, Balances.OfClasses(s.Book, AccountClass.Asset), new AccountTableOptions { End = D(6, 15), ParentSubtotals = true });
        Assert.Equal(new[] { "Assets", "Bank", "Cash", "Euro Bank", "Total Assets" }, totals.Select(r => r.Label));
        Assert.True(totals[^1].IsSubtotal);
    }

    [Fact]
    public void Account_classes_group_account_types()
    {
        Assert.Equal(AccountClass.Asset, AccountClasses.Of(AccountType.Receivable));
        Assert.Equal(AccountClass.Liability, AccountClasses.Of(AccountType.Credit));
        Assert.Equal(AccountClass.Equity, AccountClasses.Of(AccountType.Equity));
        Assert.Null(AccountClasses.Of(AccountType.Root));
    }
}
