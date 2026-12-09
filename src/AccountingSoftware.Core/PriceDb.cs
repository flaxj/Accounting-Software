using System.Globalization;

namespace AccountingSoftware.Core;

/// <summary>Origin of a price; a lower ordinal is preferred when two prices compete for the same day.</summary>
public enum PriceSource
{
    /// <summary>Entered in the price editor.</summary>
    EditDialog,
    /// <summary>Fetched from an online quote service.</summary>
    Quote,
    /// <summary>Entered by the user elsewhere.</summary>
    UserPrice,
    /// <summary>Derived from a transfer dialog exchange rate.</summary>
    TransferDialog,
    /// <summary>Derived from a register entry.</summary>
    SplitRegister,
    /// <summary>Derived from an imported split.</summary>
    SplitImport,
    /// <summary>Derived from a stock split.</summary>
    StockSplit,
    /// <summary>Derived from a stock transaction.</summary>
    StockTransaction,
    /// <summary>Derived from posting an invoice.</summary>
    Invoice,
    /// <summary>Computed on the fly (inverted price); never stored.</summary>
    Temporary,
    /// <summary>Unknown.</summary>
    Invalid,
}

/// <summary>Which price to pick for a conversion.</summary>
public enum PriceLookup
{
    /// <summary>The most recent price.</summary>
    Latest,
    /// <summary>The price nearest in time to the reference instant (ties prefer the older price).</summary>
    NearestInTime,
    /// <summary>The most recent price at or before the reference instant.</summary>
    NearestBefore,
}

/// <summary>Source categories for <see cref="PriceDb.RemoveOldPrices"/>.</summary>
[Flags]
public enum PriceRemoveSource
{
    /// <summary>Online quotes.</summary>
    Quote = 1,
    /// <summary>User-entered prices (<see cref="PriceSource.UserPrice"/>).</summary>
    User = 2,
    /// <summary>All other, application-generated prices.</summary>
    App = 4,
}

/// <summary>Thinning rule for <see cref="PriceDb.RemoveOldPrices"/>.</summary>
public enum PriceRemoveKeep
{
    /// <summary>Delete all candidates.</summary>
    None,
    /// <summary>Keep the last price of each ISO week.</summary>
    LastWeekly,
    /// <summary>Keep the last price of each calendar month.</summary>
    LastMonthly,
    /// <summary>Keep the last price of each fiscal quarter.</summary>
    LastQuarterly,
    /// <summary>Keep the last price of each fiscal year.</summary>
    LastPeriod,
    /// <summary>Weekly for candidates older than 6 months before the cutoff, monthly for those older than 12 months.</summary>
    Scaled,
}

/// <summary>An immutable quotation: <see cref="Value"/> units of <see cref="Currency"/> per one unit of <see cref="Commodity"/>.</summary>
public sealed class Price
{
    /// <summary>Creates a price.</summary>
    public Price(Commodity commodity, Commodity currency, DateTimeOffset time, Rational value,
        PriceSource source = PriceSource.UserPrice, string? type = null, Guid? id = null)
    {
        Commodity = commodity ?? throw new AccountingException(ErrorCode.InvalidArgument, "Price commodity is required.");
        Currency = currency ?? throw new AccountingException(ErrorCode.InvalidArgument, "Price currency is required.");
        Time = time; Value = value; Source = source; Type = string.IsNullOrEmpty(type) ? null : type; Id = id ?? Guid.NewGuid();
    }

    /// <summary>Identity.</summary>
    public Guid Id { get; }
    /// <summary>The thing being priced.</summary>
    public Commodity Commodity { get; }
    /// <summary>The denomination of the price.</summary>
    public Commodity Currency { get; }
    /// <summary>When the price applied.</summary>
    public DateTimeOffset Time { get; }
    /// <summary>
    /// The calendar day of the price, taken from <see cref="Time"/>'s own UTC offset - so it does not depend on the
    /// time zone of the machine that later opens the book. Same-day replacement, <see cref="PriceDb.LookupDay"/> and
    /// the pruning periods use this day.
    /// </summary>
    public DateOnly Date => DateOnly.FromDateTime(Time.DateTime);
    /// <summary>Origin.</summary>
    public PriceSource Source { get; }
    /// <summary>"bid", "ask", "last", "nav", "transaction", "unknown" or null.</summary>
    public string? Type { get; }
    /// <summary>Units of <see cref="Currency"/> per unit of <see cref="Commodity"/>.</summary>
    public Rational Value { get; }

    /// <summary>The reciprocal quotation (source <see cref="PriceSource.Temporary"/>; must not be stored).</summary>
    public Price Invert() => new(Currency, Commodity, Time, Value.Invert().Reduce(), PriceSource.Temporary, Type);

    /// <summary>The value oriented as "units of the other commodity per one <paramref name="from"/>".</summary>
    public Rational RateFrom(Commodity from) => Commodity.Equiv(from) ? Value : Value.IsZero ? Rational.Zero : Value.Invert();

    /// <summary>The commodity on the other side of the pair.</summary>
    public Commodity Other(Commodity c) => Commodity.Equiv(c) ? Currency : Commodity;
}

/// <summary>The per-book price database with bidirectional lookups and commodity conversion.</summary>
public sealed class PriceDb
{
    private readonly Book _book;
    private readonly Dictionary<(Commodity, Commodity), List<Price>> _prices = new();

    internal PriceDb(Book book) => _book = book;

    /// <summary>When true, the same-day replace / duplicate checks are skipped (bulk loading).</summary>
    public bool BulkUpdate { get; set; }

    /// <summary>Every stored price.</summary>
    public IEnumerable<Price> All => _prices.Values.SelectMany(l => l);

    private static int NewestFirst(Price a, Price b)
    {
        int c = b.Time.CompareTo(a.Time);
        return c != 0 ? c : a.Id.CompareTo(b.Id);
    }

    // the day is derived from the instant's own offset, never from the host's current zone
    private static DateOnly Day(DateTimeOffset t) => DateOnly.FromDateTime(t.DateTime);

    private List<Price> PairList(Commodity c, Commodity cur)
    {
        var list = new List<Price>();
        if (_prices.TryGetValue((c, cur), out var f)) list.AddRange(f);
        if (_prices.TryGetValue((cur, c), out var r)) list.AddRange(r);
        list.Sort(NewestFirst);
        return list;
    }

    /// <summary>
    /// Adds a price. Unless <see cref="BulkUpdate"/>: an existing price for the same pair (either direction) on the
    /// same calendar day is replaced when the new source is equally or more preferred; otherwise the new price is
    /// rejected (returns false). The calendar day is <see cref="Price.Date"/>. Both commodities must be registered in
    /// the book's commodity table. Additions and removals are journaled ("price.added" / "price.removed").
    /// </summary>
    public bool Add(Price price)
    {
        ArgumentNullException.ThrowIfNull(price);
        _book.EnsureWritable();
        if (price.Source == PriceSource.Temporary) throw new AccountingException(ErrorCode.InvalidArgument, "Temporary prices cannot be stored.");
        _book.RequireRegistered(price.Commodity, "price commodity");
        _book.RequireRegistered(price.Currency, "price currency");
        if (!BulkUpdate)
        {
            var day = Day(price.Time);
            var old = PairList(price.Commodity, price.Currency).FirstOrDefault(p => Day(p.Time) == day);
            if (old is not null)
            {
                if (price.Source > old.Source) return false;
                RemoveInternal(old);
                Journal("price.removed", old, "replaced");
            }
        }
        if (!_prices.TryGetValue((price.Commodity, price.Currency), out var list))
            _prices[(price.Commodity, price.Currency)] = list = new List<Price>();
        int idx = list.BinarySearch(price, Comparer<Price>.Create(NewestFirst));
        list.Insert(idx < 0 ? ~idx : idx, price);
        _book.MarkDirty();
        Journal("price.added", price, null);
        return true;
    }

    private void Journal(string category, Price p, string? note)
    {
        if (_book.IsLoading) return;
        string text = $"{p.Commodity.UniqueName}/{p.Currency.UniqueName} {p.Time.ToString("o", CultureInfo.InvariantCulture)} {p.Source}" + (note is null ? "" : " (" + note + ")");
        _book.Journal.RecordKernelEvent(category, text, p.Id, "Value", category == "price.removed" ? p.Value.ToString() : null, category == "price.added" ? p.Value.ToString() : null);
    }

    /// <summary>Convenience: creates and adds a price.</summary>
    public Price? Add(Commodity commodity, Commodity currency, DateTimeOffset time, Rational value, PriceSource source = PriceSource.UserPrice, string? type = null)
    {
        var p = new Price(commodity, currency, time, value, source, type);
        return Add(p) ? p : null;
    }

    /// <summary>Convenience: adds a price dated at noon (book clock zone) of a calendar day; its <see cref="Price.Date"/> is that day in every zone.</summary>
    public Price? Add(Commodity commodity, Commodity currency, DateOnly date, Rational value, PriceSource source = PriceSource.UserPrice, string? type = null) =>
        Add(commodity, currency, _book.Clock.StartOfDay(date).AddHours(12), value, source, type);

    private bool RemoveInternal(Price price) =>
        _prices.TryGetValue((price.Commodity, price.Currency), out var list) && list.Remove(price);

    /// <summary>Removes a price.</summary>
    public bool Remove(Price price)
    {
        _book.EnsureWritable();
        bool removed = RemoveInternal(price);
        if (removed) { _book.MarkDirty(); Journal("price.removed", price, null); }
        return removed;
    }

    /// <summary>Stored prices for a commodity (forward direction only), newest first; null currency = all currencies.</summary>
    public IReadOnlyList<Price> GetPrices(Commodity commodity, Commodity? currency = null)
    {
        if (currency is not null) return _prices.TryGetValue((commodity, currency), out var l) ? l.ToList() : new List<Price>();
        var all = _prices.Where(kv => kv.Key.Item1 == commodity).SelectMany(kv => kv.Value).ToList();
        all.Sort(NewestFirst);
        return all;
    }

    /// <summary>True when a forward-direction price exists.</summary>
    public bool HasPrices(Commodity commodity, Commodity? currency = null) => GetPrices(commodity, currency).Count > 0;

    /// <summary>Latest price for the pair in either direction (check <see cref="Price.Commodity"/>).</summary>
    public Price? LookupLatest(Commodity commodity, Commodity currency) => PairList(commodity, currency).FirstOrDefault();

    /// <summary>Latest price at or before <paramref name="time"/>, either direction; null when none.</summary>
    public Price? LookupNearestBefore(Commodity commodity, Commodity currency, DateTimeOffset time) =>
        PairList(commodity, currency).FirstOrDefault(p => p.Time <= time);

    /// <summary>
    /// Price nearest in time, either direction. Before the first recorded price the oldest price is returned;
    /// on an exact tie the older price wins.
    /// </summary>
    public Price? LookupNearestInTime(Commodity commodity, Commodity currency, DateTimeOffset time) =>
        Nearest(PairList(commodity, currency), time);

    private static Price? Nearest(List<Price> list, DateTimeOffset time)
    {
        if (list.Count == 0) return null;
        int i = list.FindIndex(p => p.Time <= time);
        if (i < 0) return list[^1];
        var next = list[i];
        var current = i == 0 ? next : list[i - 1];
        return (current.Time - time).Duration() < (time - next.Time).Duration() ? current : next;
    }

    /// <summary>Price nearest in time that falls on the same calendar day as <paramref name="time"/>; null when none.</summary>
    public Price? LookupDay(Commodity commodity, Commodity currency, DateTimeOffset time)
    {
        var day = Day(time);
        var sameDay = PairList(commodity, currency).Where(p => Day(p.Time) == day).ToList();
        return Nearest(sameDay, time);
    }

    /// <summary>
    /// The stored forward-direction price whose calendar day (<see cref="Price.Date"/>, in the price's own offset) is
    /// <paramref name="date"/>; null when none. At most one price per pair, day and direction is kept, so this is the
    /// duplicate key used by price imports.
    /// </summary>
    public Price? LookupDay(Commodity commodity, Commodity currency, DateOnly date) =>
        _prices.TryGetValue((commodity, currency), out var list) ? list.FirstOrDefault(p => p.Date == date) : null;

    /// <summary>For each counter-commodity, the selected price involving <paramref name="commodity"/> in either direction.</summary>
    public IReadOnlyList<Price> LookupAnyCurrency(Commodity commodity, PriceLookup lookup = PriceLookup.Latest, DateTimeOffset? time = null)
    {
        var result = new List<Price>();
        var counters = _prices.Keys.Where(k => k.Item1 == commodity || k.Item2 == commodity)
            .Select(k => k.Item1 == commodity ? k.Item2 : k.Item1).Distinct().ToList();
        foreach (var other in counters)
        {
            var p = Pick(commodity, other, lookup, time);
            if (p is not null) result.Add(p);
        }
        result.Sort(NewestFirst);
        return result;
    }

    private Price? Pick(Commodity a, Commodity b, PriceLookup lookup, DateTimeOffset? time) => lookup switch
    {
        _ when time is null => LookupLatest(a, b),
        PriceLookup.Latest => LookupLatest(a, b),
        PriceLookup.NearestBefore => LookupNearestBefore(a, b, time.Value),
        _ => LookupNearestInTime(a, b, time.Value),
    };

    /// <summary>
    /// Exchange rate "units of <paramref name="to"/> per one <paramref name="from"/>", reduced. Uses a direct price in
    /// either direction, else a single intermediate commodity. Zero means no price is available.
    /// </summary>
    public Rational GetRate(Commodity from, Commodity to, PriceLookup lookup = PriceLookup.Latest, DateTimeOffset? time = null)
    {
        if (from.Equiv(to)) return Rational.One;
        var direct = Pick(from, to, lookup, time);
        if (direct is not null && !direct.Value.IsZero) return direct.RateFrom(from).Reduce();
        var fromList = LookupAnyCurrency(from, lookup, time);
        if (fromList.Count == 0) return Rational.Zero;
        var toList = LookupAnyCurrency(to, lookup, time);
        foreach (var pf in fromList)
        {
            var mid = pf.Other(from);
            if (mid.Equiv(from) || mid.Equiv(to) || pf.Value.IsZero) continue;
            var pt = toList.FirstOrDefault(p => p.Other(to).Equiv(mid) && !p.Value.IsZero);
            if (pt is null) continue;
            return (pf.RateFrom(from) / pt.RateFrom(to)).Reduce();
        }
        return Rational.Zero;
    }

    /// <summary>
    /// Converts an amount between commodities, rounding (banker's) to the target fraction.
    /// Returns zero when no price exists (use <see cref="TryConvert"/> to distinguish).
    /// </summary>
    public Rational Convert(Rational amount, Commodity from, Commodity to, PriceLookup lookup = PriceLookup.Latest, DateTimeOffset? time = null) =>
        TryConvert(amount, from, to, out var r, lookup, time) ? r : Rational.Zero;

    /// <summary>Converts an amount; false when no price is available.</summary>
    public bool TryConvert(Rational amount, Commodity from, Commodity to, out Rational result, PriceLookup lookup = PriceLookup.Latest, DateTimeOffset? time = null)
    {
        result = amount;
        if (amount.IsZero || from.Equiv(to)) return true;
        var rate = GetRate(from, to, lookup, time);
        if (rate.IsZero) { result = Rational.Zero; return false; }
        result = (amount * rate).ConvertTo(to.Fraction, RoundingMode.Bankers);
        return true;
    }

    /// <summary>
    /// Deletes or thins old prices of the given commodities dated before <paramref name="cutoff"/>. With a
    /// "Last..." rule the <em>latest</em> candidate of each period (week, month, fiscal quarter, fiscal year) is kept
    /// and the earlier ones are deleted. Returns the number of prices removed.
    /// </summary>
    /// <param name="commodities">Commodities whose (forward) prices are candidates.</param>
    /// <param name="cutoff">Only prices strictly older than this are touched.</param>
    /// <param name="sources">Which price origins are candidates.</param>
    /// <param name="keep">Thinning rule.</param>
    /// <param name="fiscalYearEnd">Month/day of the fiscal year end (default 31 December).</param>
    public int RemoveOldPrices(IEnumerable<Commodity> commodities, DateTimeOffset cutoff, PriceRemoveSource sources, PriceRemoveKeep keep, DateOnly? fiscalYearEnd = null)
    {
        _book.EnsureWritable();
        if (keep == PriceRemoveKeep.Scaled)
        {
            var list = commodities.ToList();
            return RemoveOldPrices(list, cutoff.AddMonths(-6), sources, PriceRemoveKeep.LastWeekly, fiscalYearEnd)
                 + RemoveOldPrices(list, cutoff.AddMonths(-12), sources, PriceRemoveKeep.LastMonthly, fiscalYearEnd);
        }
        var set = new HashSet<Commodity>(commodities);
        var fye = fiscalYearEnd ?? new DateOnly(2000, 12, 31);
        int removed = 0;
        foreach (var kv in _prices.Where(kv => set.Contains(kv.Key.Item1)).ToList())
        {
            var candidates = kv.Value.Where(p => p.Time < cutoff && Matches(p.Source, sources)).OrderByDescending(p => p.Time).ThenBy(p => p.Id).ToList();   // newest first: the kept price is the period's last
            (int, int)? lastKey = null;
            foreach (var p in candidates)
            {
                if (keep != PriceRemoveKeep.None)
                {
                    var key = PeriodKey(Day(p.Time), keep, fye);
                    if (lastKey is null || lastKey.Value != key) { lastKey = key; continue; }
                }
                kv.Value.Remove(p);
                removed++;
            }
        }
        if (removed > 0)
        {
            _book.MarkDirty();
            _book.Journal.RecordEvent("prices.pruned", $"{removed} price(s) removed (cutoff {cutoff.ToString("u", CultureInfo.InvariantCulture)}, keep {keep}).");
        }
        return removed;
    }

    private static bool Matches(PriceSource s, PriceRemoveSource flags) => s switch
    {
        PriceSource.Quote => flags.HasFlag(PriceRemoveSource.Quote),
        PriceSource.UserPrice => flags.HasFlag(PriceRemoveSource.User),
        _ => flags.HasFlag(PriceRemoveSource.App),
    };

    private static (int, int) PeriodKey(DateOnly d, PriceRemoveKeep keep, DateOnly fye)
    {
        switch (keep)
        {
            case PriceRemoveKeep.LastWeekly:
                var dt = d.ToDateTime(TimeOnly.MinValue);
                return (ISOWeek.GetYear(dt), ISOWeek.GetWeekOfYear(dt));
            case PriceRemoveKeep.LastMonthly:
                return (d.Year, d.Month);
            default:
                // fiscal year = the year in which the fiscal period containing d ends
                bool after = d.Month > fye.Month || (d.Month == fye.Month && d.Day > fye.Day);
                int fy = after ? d.Year + 1 : d.Year;
                if (keep == PriceRemoveKeep.LastPeriod) return (fy, 0);
                int monthsIntoYear = ((d.Month - fye.Month - 1) % 12 + 12) % 12; // 0..11 from the first fiscal month
                return (fy, monthsIntoYear / 3);
        }
    }
}
