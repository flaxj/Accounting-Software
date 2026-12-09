using AccountingSoftware.Core;

namespace AccountingSoftware.Reports;

/// <summary>
/// Converts amounts to a report currency by one of the <see cref="ExchangeSource"/> rules. A commodity without a
/// rate converts to zero (never an error). Create one per report run; ledger scans are cached inside.
/// </summary>
public sealed class ExchangeRates
{
    private static readonly Dictionary<string, Rational> EuroRates = new(StringComparer.Ordinal)
    {
        ["EUR"] = 1, ["ATS"] = 13.7603m, ["BEF"] = 40.3399m, ["CYP"] = 0.585274m, ["DEM"] = 1.95583m, ["EEK"] = 15.6466m,
        ["ESP"] = 166.386m, ["FIM"] = 5.94573m, ["FRF"] = 6.55957m, ["GRD"] = 340.750m, ["HRK"] = 7.53450m,
        ["IEP"] = 0.787564m, ["ITL"] = 1936.27m, ["LTL"] = 3.45280m, ["LUF"] = 40.3399m, ["LVL"] = 0.702804m,
        ["MTL"] = 0.429300m, ["NLG"] = 2.20371m, ["PTE"] = 200.482m, ["SIT"] = 239.640m, ["SKK"] = 30.1260m,
    };

    private readonly record struct Trade(DateOnly Date, Commodity Commodity, Commodity Currency, Rational Amount, Rational Value, bool Trading);

    private readonly Book _book;
    private List<Trade>? _trades;
    private readonly Dictionary<(Commodity, Commodity, DateOnly?), Rational> _memo = new();

    /// <summary>Creates a converter.</summary>
    /// <param name="book">The book.</param>
    /// <param name="source">Rate rule.</param>
    /// <param name="reportCurrency">Default target commodity.</param>
    /// <param name="reportDate">Date used when a call gives none.</param>
    public ExchangeRates(Book book, ExchangeSource source, Commodity reportCurrency, DateOnly reportDate)
    {
        _book = book ?? throw new ArgumentNullException(nameof(book));
        Source = source;
        ReportCurrency = reportCurrency ?? throw new ArgumentNullException(nameof(reportCurrency));
        ReportDate = reportDate;
    }

    /// <summary>Rate rule.</summary>
    public ExchangeSource Source { get; }
    /// <summary>Default target commodity.</summary>
    public Commodity ReportCurrency { get; }
    /// <summary>Default date.</summary>
    public DateOnly ReportDate { get; }

    /// <summary>A converter over the same book, currency and date with another rule.</summary>
    public ExchangeRates With(ExchangeSource source) => new(_book, source, ReportCurrency, ReportDate);

    /// <summary>
    /// Units of <paramref name="to"/> per one <paramref name="from"/>; zero when no rate is known. With a
    /// <paramref name="date"/> the time-varying form is used (rate as of that day); without, the rate at the report date.
    /// </summary>
    public Rational Rate(Commodity from, Commodity to, DateOnly? date = null)
    {
        if (from.Equiv(to)) return Rational.One;
        if (from.IsCurrency && to.IsCurrency && EuroRates.TryGetValue(from.Mnemonic, out var ef) && EuroRates.TryGetValue(to.Mnemonic, out var et))
            return (et / ef).Reduce();
        var key = (from, to, date);
        if (_memo.TryGetValue(key, out var cached)) return cached;
        Rational rate = Source switch
        {
            ExchangeSource.PriceDbLatest => _book.Prices.GetRate(from, to, PriceLookup.Latest),
            ExchangeSource.PriceDbBefore => _book.Prices.GetRate(from, to, PriceLookup.NearestBefore, _book.Clock.EndOfDay(date ?? ReportDate)),
            ExchangeSource.PriceDbNearest => _book.Prices.GetRate(from, to, PriceLookup.NearestInTime, _book.Clock.EndOfDay(date ?? ReportDate)),
            _ => LedgerRate(from, to, date),
        };
        return _memo[key] = rate;
    }

    /// <summary>Converts a monetary, rounding (banker's) to the target fraction. No rate gives zero.</summary>
    public Monetary Convert(Monetary amount, Commodity? to = null, DateOnly? date = null)
    {
        to ??= ReportCurrency;
        if (amount.Commodity.Equiv(to)) return new Monetary(to, amount.Amount);
        if (amount.Amount.IsZero) return new Monetary(to, new Rational(0, to.Fraction));
        return new Monetary(to, (amount.Amount * Rate(amount.Commodity, to, date)).ConvertTo(to.Fraction, RoundingMode.Bankers));
    }

    /// <summary>Converts one amount; see <see cref="Convert(Monetary, Commodity?, DateOnly?)"/>.</summary>
    public Rational Convert(Rational amount, Commodity from, Commodity? to = null, DateOnly? date = null) =>
        Convert(new Monetary(from, amount), to, date).Amount;

    /// <summary>
    /// Sums a collector in the target commodity: each commodity is converted and rounded to the target fraction
    /// separately, then added.
    /// </summary>
    public Rational Sum(CommodityCollector amounts, Commodity? to = null, DateOnly? date = null)
    {
        to ??= ReportCurrency;
        var total = new Rational(0, to.Fraction);
        foreach (var m in amounts.ToMonetaries()) total += Convert(m, to, date).Amount.ConvertTo(to.Fraction, RoundingMode.Bankers);
        return total;
    }

    /// <summary>True when a rate from the commodity to the report currency is known at the date.</summary>
    public bool HasRate(Commodity from, DateOnly? date = null) => !Rate(from, ReportCurrency, date).IsZero;

    // ------------------------------------------------------------------ ledger-derived rates

    private List<Trade> Trades()
    {
        if (_trades is not null) return _trades;
        var list = new List<Trade>();
        foreach (var t in _book.Transactions)
            foreach (var s in t.Splits)
            {
                var c = s.Account?.Commodity;
                // zero-quantity splits (booked gains and losses) are kept: they change the cost total of the average-cost rate
                if (c is null || c.Equiv(t.Currency) || (s.Amount.IsZero && s.Value.IsZero)) continue;
                list.Add(new Trade(t.PostedDate, c, t.Currency, s.Amount, s.Value, s.Account!.Type == AccountType.Trading));
            }
        return _trades = list;
    }

    private Rational LedgerRate(Commodity from, Commodity to, DateOnly? date)
    {
        var trades = Trades();
        bool Pair(Trade t, Commodity a, Commodity b) => (t.Commodity.Equiv(a) && t.Currency.Equiv(b)) || (t.Commodity.Equiv(b) && t.Currency.Equiv(a));
        if (trades.Any(t => Pair(t, from, to))) return PairRate(from, to, date);
        // one intermediate commodity
        var partners = trades.Where(t => t.Commodity.Equiv(from) || t.Currency.Equiv(from))
            .Select(t => t.Commodity.Equiv(from) ? t.Currency : t.Commodity).Distinct().ToList();
        foreach (var mid in partners)
        {
            if (!trades.Any(t => Pair(t, mid, to))) continue;
            var r = PairRate(from, mid, date) * PairRate(mid, to, date);
            if (!r.IsZero) return r.Reduce();
        }
        return Rational.Zero;
    }

    /// <summary>Rate x -> y from the trades between exactly these two commodities.</summary>
    private Rational PairRate(Commodity x, Commodity y, DateOnly? date)
    {
        bool signed = Source == ExchangeSource.AverageCost;
        var asOf = date ?? ReportDate;
        Rational qx = Rational.Zero, vy = Rational.Zero;
        var running = new List<(DateOnly Date, Rational Rate)>();
        foreach (var t in Trades())
        {
            Rational dq, dv;
            if (t.Commodity.Equiv(x) && t.Currency.Equiv(y)) { dq = t.Amount; dv = t.Value; }
            else if (t.Commodity.Equiv(y) && t.Currency.Equiv(x)) { dq = -t.Value; dv = -t.Amount; }
            else continue;
            if (signed)
            {
                if (t.Trading || t.Date > asOf) continue;
                qx += dq; vy += dv;
            }
            else
            {
                if (t.Amount.IsZero) continue; // a gain/loss split is not an exchange
                if (date is null && t.Date > asOf) continue;
                qx += dq.Abs(); vy += dv.Abs();
                if (date is not null && !qx.IsZero) running.Add((t.Date, (vy / qx).Abs()));
            }
        }
        if (!signed && date is not null)
        {
            // running weighted averages: the entry nearest in time, the later one on a tie
            if (running.Count == 0) return Rational.Zero;
            var best = running[0];
            int bestDist = Math.Abs(best.Date.DayNumber - asOf.DayNumber);
            foreach (var e in running.Skip(1))
            {
                int d = Math.Abs(e.Date.DayNumber - asOf.DayNumber);
                if (d <= bestDist) { best = e; bestDist = d; }
            }
            return best.Rate.Reduce();
        }
        return qx.IsZero ? Rational.Zero : (vy / qx).Abs().Reduce();
    }
}
