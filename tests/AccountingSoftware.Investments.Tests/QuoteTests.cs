using AccountingSoftware.Core;

namespace AccountingSoftware.Investments.Tests;

public class QuoteTests : InvestTestBase
{
    [Fact]
    public async Task manual_quote_source_feeds_the_price_database()
    {
        var manual = new ManualQuoteSource();
        var registry = new QuoteSourceRegistry().Register(manual);
        var quotes = new QuoteService(Book, registry);
        Assert.DoesNotContain(Acme, quotes.GetQuotableCommodities());
        quotes.SetQuoteSource(Acme, "manual");
        Assert.Throws<AccountingException>(() => quotes.SetQuoteSource(Acme, "nowhere"));
        Assert.Contains(Acme, quotes.GetQuotableCommodities());
        Assert.Same(Usd, quotes.GetQuoteCurrency(Acme));

        var none = await quotes.UpdateAsync(new[] { Acme });
        Assert.Equal(0, none.PricesAdded);
        Assert.Single(none.Failures);

        var time = new DateTimeOffset(2026, 6, 12, 16, 0, 0, TimeSpan.FromHours(-4));
        manual.Set("ACME", "USD", R(17.25m), time, "nav");
        var report = await quotes.UpdateAsync(new[] { Acme });
        Assert.Equal(1, report.PricesAdded);
        Assert.Empty(report.Failures);
        var price = Assert.Single(Book.Prices.GetPrices(Acme, Usd));
        Assert.Equal(PriceSource.Quote, price.Source);
        Assert.Equal("nav", price.Type);
        Assert.Equal(R(17.25m), price.Value);
        Assert.Equal(time, price.Time);

        // a price entered by hand on the same day outranks a quote
        var editor = new PriceEditor(Book);
        Assert.Equal(PriceSaveStatus.Saved, editor.Save(new PriceEntry(Acme, Usd, new DateOnly(2026, 6, 12), 18), replaceExisting: true).Status);
        var rejected = await quotes.UpdateAsync(new[] { Acme });
        Assert.Equal(0, rejected.PricesAdded);
        Assert.NotNull(rejected.Applied.Single().Reason);
        Assert.Equal(R(18), Assert.Single(Book.Prices.GetPrices(Acme, Usd)).Value);

        quotes.SetQuoteSource(Acme, null);
        Assert.DoesNotContain(quotes.BuildRequests(), r => ReferenceEquals(r.Commodity, Acme));
    }

    [Fact]
    public async Task unknown_or_failing_sources_are_reported_not_thrown()
    {
        var registry = new QuoteSourceRegistry().Register(new ThrowingSource());
        var quotes = new QuoteService(Book, registry);
        Acme.QuoteSource = "boom";
        var beta = Book.Commodities.Add("NASDAQ", "BETA", "Beta", 100);
        beta.QuoteSource = "unregistered";
        var batch = await quotes.FetchAsync(new[] { new QuoteRequest(Acme, Usd), new QuoteRequest(beta, Usd) });
        Assert.Empty(batch.Quotes);
        Assert.Equal(2, batch.Failures.Count);
        Assert.Contains(batch.Failures, f => f.Reason.Contains("failed"));
        Assert.Contains(batch.Failures, f => f.Reason.Contains("not registered"));
        Assert.Single(registry.All);
        Assert.True(registry.Unregister("boom"));
        Assert.Null(registry.Find("boom"));

        var applied = quotes.Apply(new[] { new Quote(Acme, Usd, -1, Clock.Now), new Quote(Acme, Acme, 1, Clock.Now), new Quote(new Commodity("X", "Y"), Usd, 1, Clock.Now) });
        Assert.Equal(0, applied.PricesAdded);
        Assert.All(applied.Applied, a => Assert.NotNull(a.Reason));
    }

    private sealed class ThrowingSource : IQuoteSource
    {
        public string Name => "boom";
        public string DisplayName => "Boom";
        public Task<QuoteBatch> GetQuotesAsync(IReadOnlyList<QuoteRequest> requests, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("network down");
    }

    private const string Csv =
        "symbol,date,price,currency,type\n" +
        "ACME,2026-06-10,17.10,USD\n" +
        "ACME,2026-06-11,17.40,USD,nav\n" +
        "NASDAQ::ACME,2026-06-09,16.90\n" +
        "\"BETA\",2026-06-11T15:30:00+02:00,3/2,EUR\n" +
        "# comment\n" +
        "ACME,yesterday,1\n" +
        "ACME,2026-06-11,-4\n" +
        "NOPE,2026-06-11,1\n" +
        "short,row\n";

    [Fact]
    public void csv_is_parsed_with_errors_per_line()
    {
        var rows = CsvQuoteSource.Parse(Csv, out var errors);
        Assert.Equal(5, rows.Count);
        Assert.Equal(3, errors.Count);
        Assert.Equal("ACME", rows[0].Symbol);
        Assert.Equal(R(17.10m), rows[0].Price);
        Assert.Equal(new DateTimeOffset(2026, 6, 10, 12, 0, 0, TimeSpan.Zero), rows[0].Time);
        Assert.Equal("nav", rows[1].Type);
        Assert.Equal("", rows[2].CurrencyCode);
        Assert.Equal("BETA", rows[3].Symbol);
        Assert.Equal(new Rational(3, 2), rows[3].Price);
        Assert.Equal(TimeSpan.FromHours(2), rows[3].Time.Offset);

        var semicolon = CsvQuoteSource.Parse("ACME;2026-06-10;17.5;USD\n", out var none);
        Assert.Empty(none);
        Assert.Equal(R(17.5m), semicolon.Single().Price);
        Assert.Empty(CsvQuoteSource.Parse("", out _));
    }

    [Fact]
    public async Task csv_source_returns_the_newest_matching_row()
    {
        var source = CsvQuoteSource.FromText(Csv);
        var eur = Book.Commodities.Currency("EUR");
        var batch = await source.GetQuotesAsync(new[] { new QuoteRequest(Acme, Usd), new QuoteRequest(Acme, eur), new QuoteRequest(Usd, eur) });
        Assert.Equal(2, batch.Quotes.Count);
        Assert.Equal(R(17.40m), batch.Quotes[0].Price);           // newest USD row
        Assert.Equal("nav", batch.Quotes[0].Type);
        Assert.Equal(R(16.90m), batch.Quotes[1].Price);           // only the row without a currency matches EUR
        Assert.Single(batch.Failures);

        var registry = new QuoteSourceRegistry().Register(source);
        var quotes = new QuoteService(Book, registry);
        quotes.SetQuoteSource(Acme, "csv");
        var report = await quotes.UpdateAsync(new[] { Acme });
        Assert.Equal(1, report.PricesAdded);
        Assert.Equal(new DateOnly(2026, 6, 11), Book.Prices.LookupLatest(Acme, Usd)!.Date);
    }

    [Fact]
    public void csv_history_import_resolves_rows_against_the_book()
    {
        var eur = Book.Commodities.Currency("EUR");
        var beta = Book.Commodities.Add("XETRA", "BETA", "Beta", 100);
        var all = CsvQuoteSource.ResolveAll(Book, Csv, Usd, out var errors);
        Assert.Equal(4, all.Count);
        Assert.Equal(4, errors.Count);                            // 3 parse errors + unknown symbol NOPE
        Assert.Same(beta, all[3].Commodity);
        Assert.Same(eur, all[3].Currency);
        Assert.Same(Usd, all[2].Currency);                        // default currency

        var report = new QuoteService(Book, new QuoteSourceRegistry()).Apply(all);
        Assert.Equal(4, report.PricesAdded);
        Assert.Equal(3, Book.Prices.GetPrices(Acme, Usd).Count);
        Assert.Equal(new Rational(3, 2), Book.Prices.GetPrices(beta, eur).Single().Value);
    }

    [Fact]
    public async Task csv_file_source_reports_a_missing_file()
    {
        var source = CsvQuoteSource.FromFile(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".csv"));
        var batch = await source.GetQuotesAsync(new[] { new QuoteRequest(Acme, Usd) });
        Assert.Single(batch.Failures);
    }
}
