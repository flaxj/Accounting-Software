using AccountingSoftware.Web.Insights.Pages.Investments;

namespace AccountingSoftware.Web.Insights.Tests;

/// <summary>Price update from CSV (quote update and history import) and the price list editor.</summary>
public class QuotesAndPricesTests : InsightsTest
{
    private const string AcmeUnique = "NASDAQ::ACME";

    private sealed record Stored(DateOnly Date, Rational Value, string Type, string Source);

    private List<Stored> AcmePrices() => Read(book =>
    {
        var acme = book.Commodities.LookupUnique(AcmeUnique)!;
        return book.Prices.GetPrices(acme).OrderBy(p => p.Time).Select(p => new Stored(p.Date, p.Value, p.Type ?? "", p.Source.ToString())).ToList();
    });

    private Stored Latest() => AcmePrices()[^1];

    private void Paste(string csv) => Fill("or paste the CSV text", csv);

    [Fact]
    public void The_quote_update_stores_the_newest_csv_row_of_every_marked_security()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<QuotesPage>();
        var before = AcmePrices();
        var securities = TableRows("Securities and whether they take quotes from the CSV source");
        var acme = securities.Single(r => r[1] == "ACME");
        Assert.Equal(new[] { "USD", Ui.Price(before[^1].Value), Money.Date(before[^1].Date) }, acme.Skip(3).Take(3));
        AssertText("0 marked");
        Assert.False(IsEnabled("Update marked securities"));                         // nothing to update from yet

        Paste("symbol,date,price,currency,type\nACME,2026-12-07,41.10,USD,last\nACME,2026-12-08,41.25,USD,last\nNOPE,2026-12-08,1.00,USD,last\nACME,not-a-date,5\n");
        AssertText("3 rows read");
        AssertText("1 lines skipped");
        Assert.Equal(3, TableRows("Rows read from the CSV").Count);
        Assert.Equal("41.25", TableRows("Rows read from the CSV").First(r => r[1] == "ACME")[3]);       // newest first

        // no security is marked: nothing is stored and the page says what to do
        Click("Update marked securities");
        AssertInlineError("No security is marked for quotes. Tick the securities in the list first, or import the rows as price history.");
        Assert.Equal(before, AcmePrices());

        Check("Take quotes for ACME");
        AssertSuccess("Security marked for quotes.");
        AssertText("1 marked");
        Assert.True(Read(book => book.Commodities.LookupUnique(AcmeUnique)!.QuoteFlag));
        Assert.Equal("Yes", TableRows("Securities and whether they take quotes from the CSV source").Single(r => r[1] == "ACME")[6]);

        ClearToasts();
        Click("Update marked securities");
        AssertSuccess("1 prices stored.");
        AssertText("Quote update");
        var result = TableRows("Result per quote").Single();
        Assert.Equal(new[] { "ACME", "2026-12-08", "41.25 USD" }, result.Take(3));
        Assert.StartsWith("Stored", result[3]);
        var after = AcmePrices();
        Assert.Equal(before.Count + 1, after.Count);
        Assert.Equal((new DateOnly(2026, 12, 8), new Rational(4125, 100)), (after[^1].Date, after[^1].Value));
        Assert.Equal(before, after.Take(before.Count));
        // the list of securities shows the new latest price
        Assert.Equal(new[] { "41.25", "2026-12-08" }, TableRows("Securities and whether they take quotes from the CSV source").Single(r => r[1] == "ACME").Skip(4).Take(2));

        // the new price values the holding
        RenderPage<PortfolioPage>();
        var shares = Read(book => book.Accounts.Single(a => a.FullName == AcmePath).Balance);
        using (Within(".card-flush")) Assert.Contains(TableRows("Holdings"), r => r.Contains(Plain(shares * new Rational(4125, 100))));
        AssertNoErrors();
    }

    [Fact]
    public void A_csv_without_a_quote_for_a_marked_security_reports_it_and_stores_nothing()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<QuotesPage>();
        var before = AcmePrices();
        Check("Take quotes for ACME");
        Paste("OTHER,2026-12-08,3.50,USD,last");
        AssertText("1 rows read");
        Assert.Equal("Missing", TableRows("Securities and whether they take quotes from the CSV source").Single(r => r[1] == "ACME")[6]);
        ClearToasts();

        Click("Update marked securities");

        Assert.Contains(Toasts, t => t.Level == ToastLevel.Warning && t.Message == "No price was stored.");
        AssertText("0 prices stored");
        AssertText("1 not stored");
        var row = TableRows("Result per quote").Single();
        Assert.Equal("ACME", row[0]);
        Assert.StartsWith("Not stored", row[3]);
        Assert.Equal(before, AcmePrices());

        // switching quotes off again
        Check("Take quotes for ACME", on: false);
        AssertSuccess("Quotes switched off for the security.");
        Assert.False(Read(book => book.Commodities.LookupUnique(AcmeUnique)!.QuoteFlag));

        Click("Clear");
        Assert.Equal("", ValueOf("or paste the CSV text"));
        AssertNoText("rows read");
        Assert.False(IsEnabled("Import all rows as price history"));
        AssertNoErrors();
    }

    [Fact]
    public void An_uploaded_csv_file_is_imported_as_price_history_for_unmarked_securities_too()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<QuotesPage>();
        var before = AcmePrices();

        Upload("acme-history.csv", "symbol,date,price\nACME,2026-10-30,38.40\nACME,2026-11-30,39.75\nNASDAQ::ACME,2026-12-04,40.05\nGHOST,2026-12-04,9.99\n");
        AssertText("4 rows read");
        Assert.Contains("ACME,2026-11-30,39.75", ValueOf("or paste the CSV text"));

        Click("Import all rows as price history");

        AssertSuccess("3 prices stored.");
        AssertText("Price history import");
        AssertText("3 prices stored");
        AssertText("1 not stored");
        AssertText("GHOST");                                                        // the unknown symbol is named
        var rows = TableRows("Result per quote");
        Assert.Equal(3, rows.Count);
        Assert.All(rows, r => Assert.StartsWith("Stored", r[3]));
        var after = AcmePrices();
        Assert.Equal(before.Count + 3, after.Count);
        foreach (var (date, value) in new[] { (new DateOnly(2026, 10, 30), new Rational(3840, 100)), (new DateOnly(2026, 11, 30), new Rational(3975, 100)), (new DateOnly(2026, 12, 4), new Rational(4005, 100)) })
            Assert.Contains(after, p => p.Date == date && p.Value == value);
        Assert.False(Read(book => book.Commodities.LookupUnique(AcmeUnique)!.QuoteFlag));

        // importing the same file again stores nothing new
        ClearToasts();
        Click("Dismiss");
        Click("Import all rows as price history");
        Assert.Equal(before.Count + 3, AcmePrices().Count);

        // the symbol links to the price history, which shows the imported prices
        Navigate($"{Ui.Invest}/prices?commodity={Uri.EscapeDataString(AcmeUnique)}");
        Page<PricesPage>();
        Assert.Equal("40.05 USD", Tile("Latest price"));
        Assert.Equal("2026-12-04", TileNote("Latest price"));
        Assert.Equal((before.Count + 3).ToString(), Tile("Prices stored"));
        AssertNoErrors();
    }

    [Fact]
    public void Quotes_cannot_be_stored_by_an_auditor_or_in_a_read_only_book()
    {
        LoadDemoCompany(user: "auditor");
        RenderPage<QuotesPage>();
        var before = AcmePrices();
        AssertText("Your role cannot store quotes.");
        Paste("ACME,2026-12-08,41.25,USD,last");
        AssertText("1 rows read");
        Assert.False(IsEnabled("Update marked securities"));
        Assert.False(IsEnabled("Import all rows as price history"));
        Assert.True(Find("input[aria-label='Take quotes for ACME']").HasAttribute("disabled"));
        Assert.Equal(before, AcmePrices());

        SignIn("clerk");
        ReopenReadOnly();
        RenderPage<QuotesPage>();
        AssertText("The book is open read-only; quotes cannot be stored.");
        Paste("ACME,2026-12-08,41.25,USD,last");
        Assert.False(IsEnabled("Import all rows as price history"));
        Assert.Equal(before, AcmePrices());
        AssertNoErrors();
    }

    [Fact]
    public void The_price_history_shows_the_stored_prices_with_chart_and_csv()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<PricesPage>();
        AssertText("Choose a security or currency");
        Assert.False(IsEnabled("Add price"));
        var prices = AcmePrices();

        SelectOption("Security or currency", OptionsOf("Security or currency").Single(o => o.StartsWith("ACME")));
        AssertUrl($"{Ui.Invest}/prices?commodity={Uri.EscapeDataString(AcmeUnique)}");
        Assert.Equal(Ui.Price(prices[^1].Value) + " USD", Tile("Latest price"));
        Assert.Equal(Money.Date(prices[^1].Date), TileNote("Latest price"));
        Assert.Equal(prices.Count.ToString(), Tile("Prices stored"));
        Assert.Equal(Ui.Price(prices.Max(p => p.Value)!), Tile("Highest"));
        Assert.Equal(Ui.Price(prices.Min(p => p.Value)!), Tile("Lowest"));
        var rows = TableRows("Stored prices, newest first");
        Assert.Equal(prices.Count, rows.Count);
        Assert.Equal(new[] { Money.Date(prices[^1].Date), Ui.Price(prices[^1].Value) }, rows[0].Take(2));
        Assert.Equal(new[] { Money.Date(prices[0].Date), Ui.Price(prices[0].Value) }, rows[^1].Take(2));
        Assert.True(Exists("section[aria-label='Price chart'] svg"));

        Click("CSV");
        var file = Downloads.Last();
        Assert.Equal("ACME-prices.csv", file.FileName);
        var lines = file.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("symbol,date,price,currency,type", lines[0]);
        Assert.Equal(prices.Count + 1, lines.Length);
        Assert.StartsWith($"ACME,{Money.Date(prices[^1].Date)},{prices[^1].Value.ToDouble().ToString("0.######", System.Globalization.CultureInfo.InvariantCulture)},USD,", lines[1]);

        // the downloaded file is accepted by the quote import as it is
        RenderPage<QuotesPage>();
        Paste(file.Text);
        AssertText(prices.Count + " rows read");
        AssertNoText("lines skipped");
        AssertNoErrors();
    }

    [Fact]
    public void A_price_is_added_replaced_after_confirmation_edited_and_deleted()
    {
        LoadDemoCompany(user: "clerk");
        RenderPageWith<PricesPage>(new { }, query: "commodity=" + Uri.EscapeDataString(AcmeUnique));
        var before = AcmePrices();

        Click("Add price");
        AssertDialog("Add price");
        Assert.Equal(Money.Date(Today), ValueOf("Date"));
        ClickSelector(".modal-footer .btn-primary");
        AssertInlineError("Enter a price greater than zero.");
        Fill("Price", "abc");
        ClickSelector(".modal-footer .btn-primary");
        AssertInlineError("Correct the price first; nothing was saved.");
        Assert.Equal(before, AcmePrices());
        Fill("Price", "42.5");
        ClickSelector(".modal-footer .btn-primary");
        AssertNoDialog();
        AssertSuccess("Price saved.");
        var added = AcmePrices();
        Assert.Equal(before.Count + 1, added.Count);
        Assert.Equal((Today, new Rational(425, 10), "last", "EditDialog"), (added[^1].Date, added[^1].Value, added[^1].Type, added[^1].Source));
        Assert.Equal("42.50 USD", Tile("Latest price"));
        Assert.Equal(new[] { Money.Date(Today), "42.50", "last" }, TableRows("Stored prices, newest first")[0].Take(3));

        // a second price for the same day asks before it replaces the first
        ClearToasts();
        Click("Add price");
        Fill("Price", "43");
        ClickSelector(".modal-footer .btn-primary");
        AssertDialog("Add price");
        AssertText("A price already exists for that day (42.50 USD");
        AssertText("Save again to replace it.");
        Assert.Equal(added, AcmePrices());
        Click("Replace existing price");
        AssertNoDialog();
        AssertSuccess("Price saved.");
        var replaced = AcmePrices();
        Assert.Equal(added.Count, replaced.Count);
        Assert.Equal(new Rational(43), replaced[^1].Value);

        // edit: value and type
        ClearToasts();
        Click("Edit the price of " + Money.Date(Today));
        AssertDialog("Edit price");
        Fill("Price", "43.75");
        SelectOption("Type", "nav");
        Submit(".modal form");
        AssertNoDialog();
        AssertSuccess("Price saved.");
        var edited = AcmePrices();
        Assert.Equal(added.Count, edited.Count);
        Assert.Equal((new Rational(4375, 100), "nav"), (edited[^1].Value, edited[^1].Type));
        Assert.Equal(new[] { Money.Date(Today), "43.75", "nav" }, TableRows("Stored prices, newest first")[0].Take(3));

        // delete: cancel keeps it, confirm removes it
        ClearToasts();
        Click("Delete the price of " + Money.Date(Today));
        AssertDialog("Delete this price?");
        Click("Cancel");
        AssertNoDialog();
        Assert.Equal(edited, AcmePrices());
        Click("Delete the price of " + Money.Date(Today));
        using (Within(".modal")) Click("Delete");
        AssertSuccess("Price deleted.");
        Assert.Equal(before, AcmePrices());
        Assert.Equal(Ui.Price(before[^1].Value) + " USD", Tile("Latest price"));
        AssertNoErrors();
    }

    [Fact]
    public void Old_prices_are_thinned_out_and_a_used_commodity_cannot_be_deleted()
    {
        LoadDemoCompany(user: "clerk");
        RenderPageWith<PricesPage>(new { }, query: "commodity=" + Uri.EscapeDataString(AcmeUnique));
        var before = AcmePrices();
        var cutoff = new DateOnly(2025, 7, 1);
        Assert.Contains(before, p => p.Date < cutoff);

        Click("Remove old prices");
        AssertDialog("Remove old prices");
        Assert.Equal(Money.Date(Today.AddYears(-1)), ValueOf("Remove prices dated before"));
        Check("Fetched quotes", on: false);
        ClickSelector(".modal-footer .btn-danger");
        AssertInlineError("Tick at least one kind of price.");
        Check("Fetched quotes");
        Check("Entered by the user");
        Check("Added by the program (from transactions)");
        Fill("Remove prices dated before", Money.Date(cutoff));
        SelectOption("Keep", "Nothing (delete all of them)");
        ClickSelector(".modal-footer .btn-danger");
        AssertNoDialog();
        var after = AcmePrices();
        int removed = before.Count(p => p.Date < cutoff);
        AssertSuccess(removed + " prices removed.");
        Assert.Equal(before.Where(p => p.Date >= cutoff), after);
        Assert.Equal(after.Count.ToString(), Tile("Prices stored"));

        // ACME is held in an account: the commodity stays
        Click("Delete commodity");
        AssertNoDialog();
        Assert.NotEmpty(InlineErrors);
        Assert.NotNull(Read(book => book.Commodities.LookupUnique(AcmeUnique)));
        Assert.Equal(after, AcmePrices());
    }

    [Fact]
    public void An_auditor_sees_the_prices_but_cannot_change_them()
    {
        LoadDemoCompany(user: "auditor");
        RenderPageWith<PricesPage>(new { }, query: "commodity=" + Uri.EscapeDataString(AcmeUnique));
        var before = AcmePrices();
        AssertText("Your role can view prices but not change them.");
        Assert.Equal(before.Count, TableRows("Stored prices, newest first").Count);
        Assert.False(IsEnabled("Add price"));
        Assert.False(IsEnabled("Remove old prices"));
        Assert.False(IsEnabled("Delete commodity"));
        Assert.False(IsEnabled("Edit the price of " + Money.Date(before[^1].Date)));
        Assert.False(IsEnabled("Delete the price of " + Money.Date(before[^1].Date)));
        Click("CSV");
        Assert.Equal("ACME-prices.csv", Downloads.Last().FileName);
        Assert.Equal(before, AcmePrices());
        AssertNoErrors();
    }
}
