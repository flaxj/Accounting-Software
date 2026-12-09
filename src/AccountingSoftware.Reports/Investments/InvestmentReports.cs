using AccountingSoftware.Core;
using AccountingSoftware.Investments;

namespace AccountingSoftware.Reports;

/// <summary>
/// Investment reports: Investment Portfolio (<c>portfolio</c>), Advanced Portfolio (<c>advanced-portfolio</c>) and
/// Investment Lots (<c>investment-lots</c>). The figures come from the Investments module's
/// <see cref="PortfolioService"/>; its report object is the result's <see cref="ReportResult.Data"/>.
/// </summary>
public static class InvestmentReports
{
#pragma warning disable CS1591
    public const string PortfolioId = "portfolio", AdvancedPortfolioId = "advanced-portfolio", LotsId = "investment-lots";
#pragma warning restore CS1591

    private static string Marker(PriceOrigin origin) => origin switch { PriceOrigin.Transaction => "*", PriceOrigin.None => "**", _ => "" };

    private static void Footnotes(ReportResult result, IEnumerable<PriceOrigin> origins)
    {
        var set = origins.ToHashSet();
        if (set.Contains(PriceOrigin.Transaction)) result.Notices.Add("* this commodity data was built using transaction pricing instead of the price list.");
        if (set.Contains(PriceOrigin.None)) result.Notices.Add("** this commodity has no price and a price of 1 has been used.");
    }

    private static int PricePlaces(Rational price, Commodity currency) => Math.Max(Monetary.DecimalPlaces(currency), Math.Min(6, price.Reduce().ToDecimalString(6).TrimEnd('0').Split('.').ElementAtOrDefault(1)?.Length ?? 0));

    private static void CommonOptions(OptionSetBuilder b, ReportPriceSource source)
    {
        b.Date("date", "Date", "General", RelativeDate.Today);
        b.Commodity("currency", "Report's currency", "General");
        b.Choice("priceSource", "Price Source", "General", source);
        b.Accounts("accounts", "Accounts", "Accounts", false, AccountType.Stock, AccountType.Mutual);
        b.Flag("includeZeroShares", "Include accounts with no shares", "Accounts", false);
        b.Integer("sharePlaces", "Share decimal places", "General", 4, 0, 6);
    }

    internal static ReportDefinition Portfolio => new()
    {
        Id = PortfolioId, Name = "Investment Portfolio", Category = ReportCategories.AssetsAndLiabilities,
        Description = "Units, price and value of every investment account.",
        Options = b => CommonOptions(b, ReportPriceSource.PriceDbLatest),
        Run = ctx =>
        {
            var (book, o) = (ctx.Book, ctx.Options);
            var report = new PortfolioService(book).Portfolio(new PortfolioOptions
            {
                Date = o.Date(book, "date"), Currency = o.Commodity(book, "currency"), PriceSource = o.Choice<ReportPriceSource>("priceSource"),
                Accounts = o.Accounts(book, "accounts"), IncludeZeroShares = o.Flag("includeZeroShares"),
            });
            var rc = report.Currency;
            var result = ctx.NewResult(Stmt.Iso(report.Date));
            result.Currency = rc;
            result.Data = report;
            result.Notices.AddRange(report.Warnings);
            if (report.Rows.Count == 0) { result.Notices.Add("No stock or fund accounts with shares were found."); return result; }
            var s = result.AddSection("portfolio", null, new ReportColumn("account", "Account"), new ReportColumn("symbol", "Symbol"), new ReportColumn("listing", "Listing"),
                new ReportColumn("units", "Units", true), new ReportColumn("price", "Price", true), new ReportColumn("value", "Value", true));
            int places = o.Integer("sharePlaces");
            foreach (var r in report.Rows)
                s.Add(RowKind.Data, 0, r.Account, ReportCell.Label(r.Account.FullName, r.Account.Id), ReportCell.Label(r.Commodity.Mnemonic), ReportCell.Label(r.Commodity.Namespace),
                    ReportCell.Number(r.Units, places), ReportCell.Number(r.Price, PricePlaces(r.Price, rc), Marker(r.PriceOrigin)), ReportCell.Amount(r.Value, rc));
            s.Add(RowKind.Total, 0, ReportCell.Label("Total", null, 5), ReportCell.Amount(report.TotalValue, rc));
            Footnotes(result, report.Rows.Select(r => r.PriceOrigin));
            return result;
        },
    };

    internal static ReportDefinition AdvancedPortfolio => new()
    {
        Id = AdvancedPortfolioId, Name = "Advanced Portfolio", Category = ReportCategories.AssetsAndLiabilities,
        Description = "Basis, gains, income and rate of return of every investment account.",
        Options = b =>
        {
            CommonOptions(b, ReportPriceSource.PriceDbNearest);
            b.Choice("basisMethod", "Basis calculation method", "General", BasisMethod.Average);
            b.Flag("preferPriceList", "Set preference for price list data", "General", true);
            b.Choice("feeHandling", "How to report brokerage fees", "General", FeeHandling.IncludeInBasis);
            foreach (var (k, label, on) in new[] { ("Symbol", "Show ticker symbols", true), ("Listing", "Show listings", true), ("Units", "Show number of shares", true),
                ("Price", "Show prices", true), ("Basis", "Basis", true), ("Value", "Value", true), ("MoneyIn", "Money In", true), ("MoneyOut", "Money Out", true),
                ("RealizedGain", "Realized Gain", true), ("UnrealizedGain", "Unrealized Gain", true), ("TotalGain", "Total Gain", true), ("RateOfGain", "Rate of Gain", true),
                ("Income", "Income", true), ("BrokerageFees", "Brokerage Fees", true), ("TotalReturn", "Total Return", true), ("RateOfReturn", "Rate of Return", true) })
                b.Flag("show" + k, label, "Display", on);
        },
        Run = ctx =>
        {
            var (book, o) = (ctx.Book, ctx.Options);
            var report = new PortfolioService(book).AdvancedPortfolio(new AdvancedPortfolioOptions
            {
                Date = o.Date(book, "date"), Currency = o.Commodity(book, "currency"), PriceSource = o.Choice<ReportPriceSource>("priceSource"),
                BasisMethod = o.Choice<BasisMethod>("basisMethod"), PreferPriceList = o.Flag("preferPriceList"), FeeHandling = o.Choice<FeeHandling>("feeHandling"),
                Accounts = o.Accounts(book, "accounts"), IncludeZeroShares = o.Flag("includeZeroShares"),
            });
            var rc = report.Currency;
            var result = ctx.NewResult(Stmt.Iso(report.Date));
            result.Currency = rc;
            result.Data = report;
            result.Notices.AddRange(report.Warnings);
            foreach (var r in report.Rows) foreach (var w in r.Warnings) if (!result.Notices.Contains(w)) result.Notices.Add(w);
            if (report.Rows.Count == 0) { result.Notices.Add("No stock or fund accounts with shares were found."); return result; }
            int places = o.Integer("sharePlaces");
            var rowOnly = new List<(string Key, string Heading, bool Numeric, Func<AdvancedPortfolioRow, ReportCell> Cell)>
            {
                ("Symbol", "Symbol", false, r => ReportCell.Label(r.Commodity.Mnemonic)), ("Listing", "Listing", false, r => ReportCell.Label(r.Commodity.Namespace)),
                ("Units", "Shares", true, r => ReportCell.Number(r.Units, places)), ("Price", "Price", true, r => ReportCell.Number(r.Price, PricePlaces(r.Price, rc), Marker(r.PriceOrigin))),
            }.Where(d => o.Flag("show" + d.Key)).ToList();
            var figures = new List<(string Key, string Heading, Func<AdvancedPortfolioFigures, ReportCell> Cell)>
            {
                ("Basis", "Basis", f => ReportCell.Amount(f.Basis, rc)), ("Value", "Value", f => ReportCell.Amount(f.Value, rc)),
                ("MoneyIn", "Money In", f => ReportCell.Amount(f.MoneyIn, rc)), ("MoneyOut", "Money Out", f => ReportCell.Amount(f.MoneyOut, rc)),
                ("RealizedGain", "Realized Gain", f => ReportCell.Amount(f.RealizedGain, rc)), ("UnrealizedGain", "Unrealized Gain", f => ReportCell.Amount(f.UnrealizedGain, rc)),
                ("TotalGain", "Total Gain", f => ReportCell.Amount(f.TotalGain, rc)), ("RateOfGain", "Rate of Gain", f => ReportCell.Percent(f.RateOfGain)),
                ("Income", "Income", f => ReportCell.Amount(f.Income, rc)), ("BrokerageFees", "Brokerage Fees", f => ReportCell.Amount(f.BrokerageFees, rc)),
                ("TotalReturn", "Total Return", f => ReportCell.Amount(f.TotalReturn, rc)), ("RateOfReturn", "Rate of Return", f => ReportCell.Percent(f.RateOfReturn)),
            }.Where(d => o.Flag("show" + d.Key)).ToList();
            var cols = new List<ReportColumn> { new("account", "Account") };
            cols.AddRange(rowOnly.Select(d => new ReportColumn(d.Key.ToLowerInvariant(), d.Heading, d.Numeric)));
            cols.AddRange(figures.Select(d => new ReportColumn(d.Key.ToLowerInvariant(), d.Heading, true)));
            var s = result.AddSection("portfolio", null, cols.ToArray());
            foreach (var r in report.Rows)
            {
                var cells = new List<ReportCell> { ReportCell.Label(r.Account.FullName, r.Account.Id) };
                cells.AddRange(rowOnly.Select(d => d.Cell(r)));
                cells.AddRange(figures.Select(d => d.Cell(r)));
                s.Rows.Add(new ReportRow { AccountId = r.Account.Id, Cells = cells });
            }
            var total = new List<ReportCell> { ReportCell.Label("Total", null, 1 + rowOnly.Count) };
            total.AddRange(figures.Select(d => d.Cell(report.Totals)));
            s.Rows.Add(new ReportRow { Kind = RowKind.Total, Cells = total });
            Footnotes(result, report.Rows.Select(r => r.PriceOrigin));
            return result;
        },
    };

    internal static ReportDefinition Lots => new()
    {
        Id = LotsId, Name = "Investment Lots", Category = ReportCategories.AssetsAndLiabilities,
        Description = "Every investment lot: amounts bought and sold, basis, short and long term realized gains, unrealized gain and return.",
        Options = b =>
        {
            b.Date("from", "Start Date", "General", RelativeDate.StartAccountingPeriod);
            b.Date("to", "End Date", "General", RelativeDate.Today);
            b.Flag("wholeHistory", "Ignore the start date (report from the beginning)", "General", false);
            b.Choice("priceSource", "Price Source", "General", ReportPriceSource.PriceDbBefore);
            b.Accounts("accounts", "Accounts", "Accounts", false, AccountType.Stock, AccountType.Mutual);
            b.Flag("includeClosedLots", "Include closed lots", "Accounts", true);
            b.Number("longTermYears", "Years a lot must be held for a long term gain", "General", Rational.One);
            b.Integer("sharePlaces", "Share decimal places", "General", 4, 0, 6);
            b.Flag("showChart", "Show the gains chart", "Display", true);
        },
        Run = ctx =>
        {
            var (book, o) = (ctx.Book, ctx.Options);
            DateOnly from = o.Date(book, "from"), to = o.Date(book, "to");
            var report = new PortfolioService(book).InvestmentLots(new InvestmentLotsOptions
            {
                Accounts = o.Accounts(book, "accounts"), From = o.Flag("wholeHistory") ? null : from, To = to, IncludeClosedLots = o.Flag("includeClosedLots"),
                LongTermYears = o.Number("longTermYears"), PriceSource = o.Choice<ReportPriceSource>("priceSource"),
            });
            var result = ctx.NewResult(o.Flag("wholeHistory") ? "To " + Stmt.Iso(to) : $"{Stmt.Iso(from)} to {Stmt.Iso(to)}");
            result.Data = report;
            result.Notices.AddRange(report.Warnings);
            if (report.Rows.Count == 0) { result.Notices.Add("No investment lots were found. Lots are created by the lot scrub or by recording sales against lots."); return result; }
            int places = o.Integer("sharePlaces");
            foreach (var group in report.Rows.GroupBy(r => r.Account))
            {
                var rc = group.First().Currency;
                var s = result.AddSection("lots:" + group.Key.Id, group.Key.FullName, new ReportColumn("lot", "Lot"), new ReportColumn("opened", "Opened"), new ReportColumn("closed", "Closed"),
                    new ReportColumn("bought", "Bought", true), new ReportColumn("sold", "Sold", true), new ReportColumn("end", "End Amount", true), new ReportColumn("basis", "End Basis", true),
                    new ReportColumn("price", "End Price", true), new ReportColumn("unrealized", "Unrealized Gain", true), new ReportColumn("short", "Short Term Gain", true),
                    new ReportColumn("long", "Long Term Gain", true), new ReportColumn("roi", "ROI", true));
                Rational basis = Rational.Zero, unrealized = Rational.Zero, st = Rational.Zero, lt = Rational.Zero, end = Rational.Zero;
                foreach (var r in group)
                {
                    foreach (var w in r.Warnings) if (!result.Notices.Contains(w)) result.Notices.Add(w);
                    s.Rows.Add(new ReportRow
                    {
                        AccountId = r.Account.Id,
                        Cells =
                        {
                            ReportCell.Label(r.Lot.Title.Length > 0 ? r.Lot.Title : "(unnamed lot)", r.Lot.Id), ReportCell.Day(r.OpenedOn), ReportCell.Day(r.ClosedOn),
                            ReportCell.Number(r.OpenedAmount, places), ReportCell.Number(r.ClosedAmount, places), ReportCell.Number(r.EndAmount, places), ReportCell.Amount(r.EndBasis, rc),
                            r.EndPrice is { } p ? ReportCell.Number(p, PricePlaces(p, rc)) : ReportCell.Blank, ReportCell.AmountOrBlank(r.UnrealizedGain, rc),
                            ReportCell.Amount(r.ShortTermGain, rc), ReportCell.Amount(r.LongTermGain, rc), ReportCell.Percent(r.ReturnOnInvestment),
                        },
                    });
                    basis += r.EndBasis; unrealized += r.UnrealizedGain ?? Rational.Zero; st += r.ShortTermGain; lt += r.LongTermGain; end += r.EndAmount;
                }
                s.Add(RowKind.Total, 0, ReportCell.Label("Total", null, 5), ReportCell.Number(end, places), ReportCell.Amount(basis, rc), ReportCell.Blank,
                    ReportCell.Amount(unrealized, rc), ReportCell.Amount(st, rc), ReportCell.Amount(lt, rc), ReportCell.Blank);
            }
            if (o.Flag("showChart"))
            {
                var accounts = report.Rows.GroupBy(r => r.Account).ToList();
                Rational Sum(IEnumerable<InvestmentLotRow> rows, Func<InvestmentLotRow, Rational> f) => rows.Aggregate(Rational.Zero, (a, r) => a + f(r));
                result.AddSection("chart").Chart = new ChartData
                {
                    Kind = ChartKind.Bar, Title = "Gains by account", Categories = accounts.Select(g => g.Key.Name).ToList(), Currency = accounts[0].First().Currency,
                    Series = new[]
                    {
                        new ChartSeries("Unrealized Gain", accounts.Select(g => Sum(g, r => r.UnrealizedGain ?? Rational.Zero)).ToList()),
                        new ChartSeries("Short Term Gain", accounts.Select(g => Sum(g, r => r.ShortTermGain)).ToList()),
                        new ChartSeries("Long Term Gain", accounts.Select(g => Sum(g, r => r.LongTermGain)).ToList()),
                    },
                };
            }
            return result;
        },
    };
}
