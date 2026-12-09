using AccountingSoftware.Core;
using static AccountingSoftware.Reports.Tests.SampleBook;

namespace AccountingSoftware.Reports.Tests;

public class FrameworkTests
{
    private static ReportDefinition Tiny(string id) => new()
    {
        Id = id, Name = "Tiny", Category = ReportCategories.Custom,
        Options = b => b.Text("greeting", "Greeting", "General", "hello").Integer("count", "Count", "General", 2, 1, 5),
        Run = ctx =>
        {
            var r = ctx.NewResult();
            var s = r.AddSection("main", "Main", new ReportColumn("text", "Text"), new ReportColumn("n", "N", true));
            for (int i = 0; i < ctx.Options.Integer("count"); i++) s.Add(RowKind.Data, 0, ReportCell.Label(ctx.Options.Text("greeting")), ReportCell.Number(i));
            return r;
        },
    };

    [Fact]
    public void Standard_registry_has_every_standard_report()
    {
        var ids = ReportRegistry.Default.All.Select(d => d.Id).ToHashSet();
        foreach (var id in new[]
        {
            "balance-sheet", "income-statement", "profit-and-loss", "trial-balance", "cash-flow", "equity-statement", "account-summary", "sx-summary",
            "transaction-report", "general-ledger", "general-journal", "reconciliation-report", "income-gst-statement",
            "net-worth-barchart", "net-worth-linechart", "income-expense-barchart", "income-expense-linechart", "income-over-time", "expense-over-time",
            "assets-over-time", "liabilities-over-time", "income-piechart", "expense-piechart", "assets-piechart", "securities-piechart", "liabilities-piechart",
            "balance-forecast", "cash-flow-barchart", "budget-report", "budget-income-statement", "budget-balance-sheet", "budget-flow", "budget-barchart",
            "receivable-aging", "payable-aging", "customer-report", "vendor-report", "employee-report", "job-report", "customer-summary", "printable-invoice",
            "portfolio", "advanced-portfolio", "investment-lots", "tax-schedule", "multicolumn-view", "dashboard",
        })
            Assert.Contains(id, ids);
        Assert.Equal(ids.Count, ReportRegistry.Default.All.Count);
        Assert.All(ReportRegistry.Default.All, d => { Assert.NotEmpty(d.Name); Assert.NotEmpty(d.Category); Assert.NotEmpty(d.Description); });
        var categories = ReportRegistry.Default.ByCategory.Select(g => g.Key).ToList();
        Assert.Contains(ReportCategories.AssetsAndLiabilities, categories);
        Assert.Contains(ReportCategories.Business, categories);
        Assert.Contains(ReportCategories.Taxes, categories);
        Assert.Contains(ReportCategories.Budget, categories);
    }

    [Fact]
    public void Every_report_runs_on_an_empty_book_and_renders_in_every_format()
    {
        ReportsModule.Register();
        var book = new Book(new ManualClock(2026, 6, 15));
        foreach (var d in ReportRegistry.Default.All)
        {
            var r = ReportRegistry.Default.Run(book, d.Id);
            Assert.Equal(d.Id, r.ReportId);
            foreach (var format in ReportRegistry.StandardExportTypes) Assert.NotNull(ReportRegistry.Default.Export(r, format));
        }
    }

    [Fact]
    public void Every_report_runs_on_the_sample_book_and_survives_an_option_round_trip()
    {
        var s = new SampleBook();
        foreach (var d in ReportRegistry.Default.All)
        {
            var options = ReportRegistry.Default.CreateOptions(d.Id);
            var restored = ReportRegistry.Default.CreateOptions(d.Id).Load(options.ToStorage());
            Assert.Equal(options.Describe(), restored.Describe());
            var r = ReportRegistry.Default.Run(s.Book, d.Id, restored);
            Assert.StartsWith(d.Name, r.Title);
            Assert.StartsWith("<!DOCTYPE html>", ReportRegistry.Default.Export(r, "html"));
        }
    }

    [Fact]
    public void Registry_validates_definitions()
    {
        var reg = new ReportRegistry().Register(Tiny("tiny"));
        Assert.Equal(ErrorCode.Duplicate, Assert.Throws<AccountingException>(() => reg.Register(Tiny("tiny"))).Code);
        Assert.Equal(ErrorCode.InvalidArgument, Assert.Throws<AccountingException>(() => reg.Register(new ReportDefinition { Id = "", Run = c => c.NewResult() })).Code);
        Assert.Equal(ErrorCode.InvalidArgument, Assert.Throws<AccountingException>(() => reg.Register(new ReportDefinition { Id = "x" })).Code);
        Assert.Equal(ErrorCode.InvalidArgument, Assert.Throws<AccountingException>(() => reg.Register(new ReportDefinition { Id = "y", Run = c => c.NewResult(), ExportTypes = new[] { "z" } })).Code);
        Assert.Equal(ErrorCode.NotFound, Assert.Throws<AccountingException>(() => reg.Get("nope")).Code);
        Assert.Null(reg.Find("nope"));
    }

    [Fact]
    public void Custom_report_runs_with_typed_options()
    {
        var s = new SampleBook(false);
        var reg = new ReportRegistry().Register(Tiny("tiny"));
        var r = reg.Run(s.Book, "tiny", o => { o.Set("greeting", "hi"); o.Set("count", 3); o.Set(ReportRegistry.ReportNameOption, "My Tiny"); o.Set(ReportRegistry.OptionsSummaryOption, true); });
        Assert.Equal("My Tiny", r.Title);
        var section = r.FindSection("main")!;
        Assert.Equal(3, section.Rows.Count);
        Assert.Equal("hi", section.Rows[0].Cells[0].Text);
        Assert.Equal("3", r.OptionSummary["count"]);
        var options = reg.CreateOptions("tiny");
        Assert.Equal(ErrorCode.InvalidArgument, Assert.Throws<AccountingException>(() => options.Set("count", 9)).Code);       // out of range
        Assert.Equal(ErrorCode.InvalidArgument, Assert.Throws<AccountingException>(() => options.Set("count", "three")).Code); // wrong type
        Assert.Equal(ErrorCode.InvalidArgument, Assert.Throws<AccountingException>(() => options.Set("missing", 1)).Code);     // unknown key
        options.Set("count", 4);
        options.Reset("count");
        Assert.Equal(2, options.Integer("count"));
    }

    [Fact]
    public void Options_store_and_reload_every_kind()
    {
        var s = new SampleBook();
        var options = ReportRegistry.Default.CreateOptions("balance-sheet");
        options.Set("date", D(3, 31));
        options.Set("accounts", new[] { s.Bank, s.CreditCard });
        options.Set("currency", s.Eur);
        options.Set("priceSource", ExchangeSource.PriceDbLatest);
        options.Set("showForeign", false);
        options.Set("depth", 3);
        var stored = options.ToStorage();
        Assert.Equal("abs:2026-03-31", stored["date"]);
        Assert.DoesNotContain("showRates", stored.Keys);             // unset options are not stored
        var restored = ReportRegistry.Default.CreateOptions("balance-sheet").Load(stored);
        Assert.Equal(D(3, 31), restored.Date(s.Book, "date"));
        Assert.Equal(new[] { s.Bank, s.CreditCard }, restored.Accounts(s.Book, "accounts"));
        Assert.Same(s.Eur, restored.Commodity(s.Book, "currency"));
        Assert.Equal(ExchangeSource.PriceDbLatest, restored.Choice<ExchangeSource>("priceSource"));
        Assert.False(restored.Flag("showForeign"));
        Assert.Equal(3, restored.Integer("depth"));
        // unknown keys from a newer version are ignored
        stored["someFutureOption"] = "1";
        ReportRegistry.Default.CreateOptions("balance-sheet").Load(stored);
    }

    [Theory]
    [InlineData(RelativeDate.Today, 2026, 6, 15)]
    [InlineData(RelativeDate.StartThisMonth, 2026, 6, 1)]
    [InlineData(RelativeDate.EndThisMonth, 2026, 6, 30)]
    [InlineData(RelativeDate.StartPreviousMonth, 2026, 5, 1)]
    [InlineData(RelativeDate.EndPreviousMonth, 2026, 5, 31)]
    [InlineData(RelativeDate.StartThisQuarter, 2026, 4, 1)]
    [InlineData(RelativeDate.EndThisQuarter, 2026, 6, 30)]
    [InlineData(RelativeDate.StartPreviousQuarter, 2026, 1, 1)]
    [InlineData(RelativeDate.EndPreviousQuarter, 2026, 3, 31)]
    [InlineData(RelativeDate.StartThisYear, 2026, 1, 1)]
    [InlineData(RelativeDate.EndThisYear, 2026, 12, 31)]
    [InlineData(RelativeDate.StartPreviousYear, 2025, 1, 1)]
    [InlineData(RelativeDate.EndPreviousYear, 2025, 12, 31)]
    [InlineData(RelativeDate.OneMonthAgo, 2026, 5, 15)]
    [InlineData(RelativeDate.ThreeMonthsAgo, 2026, 3, 15)]
    [InlineData(RelativeDate.SixMonthsAhead, 2026, 12, 15)]
    [InlineData(RelativeDate.OneYearAgo, 2025, 6, 15)]
    [InlineData(RelativeDate.OneWeekAgo, 2026, 6, 8)]
    [InlineData(RelativeDate.StartAccountingPeriod, 2026, 1, 1)]
    [InlineData(RelativeDate.EndAccountingPeriod, 2026, 12, 31)]
    public void Relative_dates_resolve_against_today(RelativeDate relative, int y, int m, int d) =>
        Assert.Equal(new DateOnly(y, m, d), ReportDate.ResolveRelative(relative, new DateOnly(2026, 6, 15)));

    [Fact]
    public void Accounting_period_follows_the_book_setting()
    {
        var s = new SampleBook(false);
        ReportSettings.For(s.Book).PeriodStartMonth = 7;
        Assert.Equal(D(7, 1, 2025), ReportDate.ResolveRelative(RelativeDate.StartAccountingPeriod, D(6, 15), 7));
        Assert.Equal(D(6, 30), ReportDate.ResolveRelative(RelativeDate.EndAccountingPeriod, D(6, 15), 7));
        var options = ReportRegistry.Default.CreateOptions("income-statement");
        Assert.Equal(D(7, 1, 2025), options.Date(s.Book, "from"));
        Assert.Equal(RelativeDate.StartAccountingPeriod, ReportDate.Parse("rel:StartAccountingPeriod").Relative);
        Assert.Equal(D(2, 3), ReportDate.Parse("abs:2026-02-03").Absolute);
    }

    [Fact]
    public void Html_is_self_contained_and_escaped()
    {
        var s = new SampleBook(false);
        var reg = new ReportRegistry().Register(Tiny("tiny"));
        var r = reg.Run(s.Book, "tiny", o => o.Set("greeting", "<b>&\"x\"</b>"));
        string html = reg.Export(r, "html");
        Assert.StartsWith("<!DOCTYPE html>", html);
        Assert.Contains("<style>", html);
        Assert.Contains("&lt;b&gt;&amp;", html);
        Assert.DoesNotContain("<b>&", html);
        Assert.DoesNotContain("<link", html);
        Assert.DoesNotContain("<script src", html);
        Assert.DoesNotContain("http://", html);
        Assert.DoesNotContain("https://", html);
    }

    [Fact]
    public void Html_draws_charts_as_inline_svg()
    {
        var s = new SampleBook();
        string html = SampleBook.Text(s.Run("expense-piechart"));
        Assert.Contains("Rent", html);
        string page = ReportRegistry.Default.Export(s.Run("expense-piechart"), "html");
        Assert.Contains("<svg", page);
        Assert.Contains("<path", page);
        string bars = ReportRegistry.Default.Export(s.Run("net-worth-barchart"), "html");
        Assert.Contains("<rect", bars);
        string lines = ReportRegistry.Default.Export(s.Run("net-worth-linechart"), "html");
        Assert.Contains("<polyline", lines);
    }

    [Fact]
    public void Csv_quotes_fields_and_keeps_numbers_plain()
    {
        Assert.Equal("\"a,b\"", CsvReportRenderer.Quote("a,b"));
        Assert.Equal("\"say \"\"hi\"\"\"", CsvReportRenderer.Quote("say \"hi\""));
        Assert.Equal("plain", CsvReportRenderer.Quote("plain"));
        var s = new SampleBook();
        string csv = ReportRegistry.Default.Export(s.Run("income-statement"), "csv");
        Assert.Contains("Total Revenue,6025.00", csv);      // no thousands separator in CSV
        Assert.Contains("Net income for Period,4675.00", csv);
    }

    [Fact]
    public void Text_renderer_aligns_columns_and_formats_amounts()
    {
        var s = new SampleBook();
        string text = SampleBook.Text(s.Run("income-statement"));
        Assert.Contains("Income Statement", text);
        Assert.Contains("For Period Covering 2026-01-01 to 2026-06-15", text);
        Assert.Contains("Total Revenue  6,025.00", text);
        Assert.Contains("  Salary       6,000.00", text);
    }

    [Fact]
    public void Report_format_controls_numbers_and_dates()
    {
        var s = new SampleBook(false);
        var f = new ReportFormat { NegativeInParentheses = true, ShowCommodity = true, DateFormat = "dd/MM/yyyy" };
        Assert.Equal("(1,234.50) USD", f.Amount(R(-1234.5m), s.Usd));
        Assert.Equal("15/06/2026", f.Date(D(6, 15)));
        Assert.Equal("-1,234.50", ReportFormat.Default.Amount(R(-1234.5m), s.Usd));
        Assert.Equal("0.00", ReportFormat.Default.Amount(R(-0.001m), s.Usd));                       // no "-0.00"
        Assert.Equal("5.00 EUR", new ReportFormat { HomeCurrency = s.Usd }.Amount(5, s.Eur));      // foreign amounts carry their code
        Assert.Equal("25.50%", ReportCell.Percent(R(0.255m)).Format());
        Assert.Equal("", ReportCell.Percent(null).Format());
        Assert.Equal("1.5", ReportFormat.Default.Number(R(1.5m)));
    }

    [Fact]
    public void Header_carries_company_and_preparer()
    {
        var s = new SampleBook();
        s.Book.Slots.Set("business.company.name", "Example Ltd");
        var settings = ReportSettings.For(s.Book);
        settings.Preparer = "Pat";
        settings.PreparedFor = "The Board";
        var r = s.Run("balance-sheet");
        Assert.Equal(new ReportHeader("Example Ltd", "Pat", "The Board", ""), r.Header);
        Assert.Contains("Example Ltd", ReportRegistry.Default.Export(r, "html"));
        Assert.Contains("Pat", ReportRegistry.Default.Export(r, "html"));
        Assert.Equal(s.Book.Clock.Now, r.GeneratedAt);
    }

    [Fact]
    public void Unknown_export_format_is_rejected()
    {
        var s = new SampleBook();
        var r = s.Run("balance-sheet");
        Assert.Equal(ErrorCode.InvalidArgument, Assert.Throws<AccountingException>(() => ReportRegistry.Default.Export(r, "pdf")).Code);
        Assert.Equal(new[] { "html", "csv", "text", "txf" }, ReportRegistry.Default.ExportTypesOf("tax-schedule"));
    }
}
