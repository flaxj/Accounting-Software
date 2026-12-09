using System.Globalization;
using System.Text;
using AccountingSoftware.Core;

namespace AccountingSoftware.Investments;

/// <summary>Asks for the price of one commodity in one currency.</summary>
/// <param name="Commodity">The security or currency to quote.</param>
/// <param name="Currency">The currency the quote is wanted in.</param>
public sealed record QuoteRequest(Commodity Commodity, Commodity Currency);

/// <summary>A quote returned by a source.</summary>
/// <param name="Commodity">The quoted commodity.</param>
/// <param name="Currency">The currency of <paramref name="Price"/> (a source may answer in another currency than requested).</param>
/// <param name="Price">Units of currency per unit of commodity.</param>
/// <param name="Time">When the price applied; its calendar day (in its own offset) is the price's day.</param>
/// <param name="Type">"last", "nav", "bid", "ask" or "unknown".</param>
public sealed record Quote(Commodity Commodity, Commodity Currency, Rational Price, DateTimeOffset Time, string Type = "last");

/// <summary>A request that could not be answered.</summary>
/// <param name="Request">The request.</param>
/// <param name="Reason">Why it failed.</param>
public sealed record QuoteFailure(QuoteRequest Request, string Reason);

/// <summary>The answer of a quote source to a batch of requests.</summary>
public sealed class QuoteBatch
{
    /// <summary>Quotes obtained.</summary>
    public List<Quote> Quotes { get; } = new();
    /// <summary>Requests without a quote.</summary>
    public List<QuoteFailure> Failures { get; } = new();
}

/// <summary>
/// A pluggable source of price quotes. A commodity selects its source by name through
/// <see cref="Commodity.QuoteSource"/>. Implementations must not touch the book: they receive requests and return
/// quotes, so they can run outside the book's gate (network sources). The module ships
/// <see cref="ManualQuoteSource"/> and <see cref="CsvQuoteSource"/>.
/// </summary>
public interface IQuoteSource
{
    /// <summary>Stable name stored in <see cref="Commodity.QuoteSource"/>.</summary>
    string Name { get; }
    /// <summary>Text for pickers.</summary>
    string DisplayName { get; }
    /// <summary>Fetches quotes for the requests. Unanswerable requests are reported as failures, not thrown.</summary>
    Task<QuoteBatch> GetQuotesAsync(IReadOnlyList<QuoteRequest> requests, CancellationToken cancellationToken = default);
}

/// <summary>A quote source fed by hand (or by tests): prices are set per symbol and returned on request.</summary>
public sealed class ManualQuoteSource : IQuoteSource
{
    private readonly Dictionary<(string Symbol, string Currency), (Rational Price, DateTimeOffset Time, string Type)> _quotes = new();
    private readonly object _gate = new();

    /// <summary>Creates the source.</summary>
    /// <param name="name">Source name (default "manual").</param>
    /// <param name="displayName">Display name.</param>
    public ManualQuoteSource(string name = "manual", string displayName = "Manual entry") { Name = name; DisplayName = displayName; }

    /// <inheritdoc/>
    public string Name { get; }
    /// <inheritdoc/>
    public string DisplayName { get; }

    /// <summary>Sets the quote returned for a symbol. The symbol is a mnemonic ("ACME") or a unique name ("NASDAQ::ACME").</summary>
    public void Set(string symbol, string currencyCode, Rational price, DateTimeOffset time, string type = "last")
    {
        if (string.IsNullOrWhiteSpace(symbol)) throw new AccountingException(ErrorCode.InvalidArgument, "A symbol is required.");
        lock (_gate) _quotes[(symbol.Trim(), (currencyCode ?? "").Trim())] = (price, time, type);
    }

    /// <summary>Sets the quote returned for a commodity.</summary>
    public void Set(Commodity commodity, Commodity currency, Rational price, DateTimeOffset time, string type = "last") =>
        Set(commodity.UniqueName, currency.Mnemonic, price, time, type);

    /// <summary>Forgets all quotes.</summary>
    public void Clear() { lock (_gate) _quotes.Clear(); }

    /// <inheritdoc/>
    public Task<QuoteBatch> GetQuotesAsync(IReadOnlyList<QuoteRequest> requests, CancellationToken cancellationToken = default)
    {
        var batch = new QuoteBatch();
        lock (_gate)
            foreach (var r in requests)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_quotes.TryGetValue((r.Commodity.UniqueName, r.Currency.Mnemonic), out var q) || _quotes.TryGetValue((r.Commodity.Mnemonic, r.Currency.Mnemonic), out q))
                    batch.Quotes.Add(new Quote(r.Commodity, r.Currency, q.Price, q.Time, q.Type));
                else batch.Failures.Add(new QuoteFailure(r, $"No manual quote for {r.Commodity.Mnemonic} in {r.Currency.Mnemonic}."));
            }
        return Task.FromResult(batch);
    }
}

/// <summary>One data row of a quote CSV.</summary>
/// <param name="Symbol">Mnemonic or unique name of the commodity.</param>
/// <param name="Time">Price time (noon UTC for a date-only cell).</param>
/// <param name="Price">The price.</param>
/// <param name="CurrencyCode">Currency mnemonic; empty = any / the requested currency.</param>
/// <param name="Type">Price type; empty = "last".</param>
/// <param name="Line">1-based line number in the text.</param>
public sealed record CsvQuoteRow(string Symbol, DateTimeOffset Time, Rational Price, string CurrencyCode, string Type, int Line);

/// <summary>
/// A quote source reading comma- or semicolon-separated text with the columns
/// <c>symbol,date,price[,currency[,type]]</c>. A header line is optional (recognised by a first cell "symbol").
/// Dates are ISO (<c>2026-06-30</c> or a full ISO 8601 timestamp); prices use a decimal point or <c>n/d</c>.
/// For each request the newest matching row is returned. The text is re-read on every fetch.
/// </summary>
public sealed class CsvQuoteSource : IQuoteSource
{
    private readonly Func<CancellationToken, Task<string>> _load;

    /// <summary>Creates a source over a text loader (file, download, clipboard...).</summary>
    public CsvQuoteSource(Func<CancellationToken, Task<string>> load, string name = "csv", string displayName = "CSV file")
    {
        _load = load ?? throw new ArgumentNullException(nameof(load));
        Name = name; DisplayName = displayName;
    }

    /// <summary>Creates a source over fixed text.</summary>
    public static CsvQuoteSource FromText(string csv, string name = "csv", string displayName = "CSV text") =>
        new(_ => Task.FromResult(csv ?? ""), name, displayName);

    /// <summary>Creates a source that reads a file on every fetch.</summary>
    public static CsvQuoteSource FromFile(string path, string name = "csv", string displayName = "CSV file") =>
        new(ct => File.ReadAllTextAsync(path, ct), name, displayName);

    /// <inheritdoc/>
    public string Name { get; }
    /// <inheritdoc/>
    public string DisplayName { get; }

    /// <summary>Parses quote CSV text. Malformed lines are reported in <paramref name="errors"/> and skipped.</summary>
    public static IReadOnlyList<CsvQuoteRow> Parse(string csv, out IReadOnlyList<string> errors)
    {
        var rows = new List<CsvQuoteRow>();
        var errs = new List<string>();
        errors = errs;
        if (string.IsNullOrEmpty(csv)) return rows;
        var lines = csv.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        char delimiter = lines.FirstOrDefault(l => l.Trim().Length > 0) is { } first && first.Count(c => c == ';') > first.Count(c => c == ',') ? ';' : ',';
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            var cells = SplitLine(line, delimiter);
            if (rows.Count == 0 && errs.Count == 0 && cells[0].Equals("symbol", StringComparison.OrdinalIgnoreCase)) continue;
            if (cells.Count < 3) { errs.Add($"Line {i + 1}: expected symbol, date and price."); continue; }
            string symbol = cells[0];
            if (symbol.Length == 0) { errs.Add($"Line {i + 1}: the symbol is empty."); continue; }
            if (!TryParseTime(cells[1], out var time)) { errs.Add($"Line {i + 1}: '{cells[1]}' is not an ISO date."); continue; }
            if (!Rational.TryParse(cells[2], out var price) || !price.IsPositive) { errs.Add($"Line {i + 1}: '{cells[2]}' is not a positive price."); continue; }
            rows.Add(new CsvQuoteRow(symbol, time, price, cells.Count > 3 ? cells[3] : "", cells.Count > 4 ? cells[4] : "", i + 1));
        }
        return rows;
    }

    private static bool TryParseTime(string text, out DateTimeOffset time)
    {
        if (DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
        {
            time = new DateTimeOffset(d.Year, d.Month, d.Day, 12, 0, 0, TimeSpan.Zero);
            return true;
        }
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out time);
    }

    private static List<string> SplitLine(string line, char delimiter)
    {
        var cells = new List<string>();
        var sb = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else sb.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == delimiter) { cells.Add(sb.ToString().Trim()); sb.Clear(); }
            else sb.Append(c);
        }
        cells.Add(sb.ToString().Trim());
        return cells;
    }

    private static bool Matches(CsvQuoteRow row, Commodity commodity) =>
        row.Symbol.Equals(commodity.UniqueName, StringComparison.Ordinal) || row.Symbol.Equals(commodity.Mnemonic, StringComparison.Ordinal);

    /// <inheritdoc/>
    public async Task<QuoteBatch> GetQuotesAsync(IReadOnlyList<QuoteRequest> requests, CancellationToken cancellationToken = default)
    {
        var batch = new QuoteBatch();
        IReadOnlyList<CsvQuoteRow> rows;
        try { rows = Parse(await _load(cancellationToken).ConfigureAwait(false), out _); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            foreach (var r in requests) batch.Failures.Add(new QuoteFailure(r, "The CSV could not be read: " + e.Message));
            return batch;
        }
        foreach (var r in requests)
        {
            var row = rows.Where(x => Matches(x, r.Commodity) && (x.CurrencyCode.Length == 0 || x.CurrencyCode == r.Currency.Mnemonic))
                .OrderByDescending(x => x.Time).FirstOrDefault();
            if (row is null) batch.Failures.Add(new QuoteFailure(r, $"No CSV row for {r.Commodity.Mnemonic} in {r.Currency.Mnemonic}."));
            else batch.Quotes.Add(new Quote(r.Commodity, r.Currency, row.Price, row.Time, row.Type.Length == 0 ? "last" : row.Type));
        }
        return batch;
    }

    /// <summary>
    /// Resolves every row of the CSV against a book (price history import): the symbol must be a unique name or the
    /// mnemonic of exactly one non-currency commodity (or an ISO code); rows without a currency use
    /// <paramref name="defaultCurrency"/>. Unresolvable rows are reported in <paramref name="errors"/>.
    /// </summary>
    public static IReadOnlyList<Quote> ResolveAll(Book book, string csv, Commodity defaultCurrency, out IReadOnlyList<string> errors)
    {
        ArgumentNullException.ThrowIfNull(book);
        ArgumentNullException.ThrowIfNull(defaultCurrency);
        var rows = Parse(csv, out var parseErrors);
        var errs = new List<string>(parseErrors);
        errors = errs;
        var quotes = new List<Quote>();
        foreach (var row in rows)
        {
            Commodity? commodity = book.Commodities.LookupUnique(row.Symbol);
            if (commodity is null)
            {
                var candidates = book.Commodities.NonCurrency.Where(c => c.Mnemonic == row.Symbol).ToList();
                if (candidates.Count == 1) commodity = candidates[0];
                else if (candidates.Count == 0) commodity = book.Commodities.Lookup(Commodity.CurrencyNamespace, row.Symbol);
            }
            if (commodity is null) { errs.Add($"Line {row.Line}: '{row.Symbol}' is not a known (or not a unique) commodity."); continue; }
            var currency = row.CurrencyCode.Length == 0 ? defaultCurrency : book.Commodities.Lookup(Commodity.CurrencyNamespace, row.CurrencyCode);
            if (currency is null) { errs.Add($"Line {row.Line}: unknown currency '{row.CurrencyCode}'."); continue; }
            if (commodity.Equiv(currency)) { errs.Add($"Line {row.Line}: commodity and currency are the same."); continue; }
            quotes.Add(new Quote(commodity, currency, row.Price, row.Time, row.Type.Length == 0 ? "last" : row.Type));
        }
        return quotes;
    }
}

/// <summary>The quote sources known to the host. Not persisted: the host registers its sources at start-up.</summary>
public sealed class QuoteSourceRegistry
{
    private readonly Dictionary<string, IQuoteSource> _sources = new(StringComparer.Ordinal);

    /// <summary>Registers (or replaces) a source under its name.</summary>
    public QuoteSourceRegistry Register(IQuoteSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (string.IsNullOrWhiteSpace(source.Name)) throw new AccountingException(ErrorCode.InvalidArgument, "A quote source needs a name.");
        _sources[source.Name] = source;
        return this;
    }

    /// <summary>Removes a source.</summary>
    public bool Unregister(string name) => _sources.Remove(name);

    /// <summary>Finds a source by name; null when unknown.</summary>
    public IQuoteSource? Find(string? name) => name is not null && _sources.TryGetValue(name, out var s) ? s : null;

    /// <summary>All registered sources ordered by name.</summary>
    public IReadOnlyList<IQuoteSource> All => _sources.Values.OrderBy(s => s.Name, StringComparer.Ordinal).ToList();
}

/// <summary>What happened to one quote when it was applied to the price database.</summary>
/// <param name="Quote">The quote.</param>
/// <param name="Price">The stored price; null when not stored.</param>
/// <param name="Reason">Why the quote was not stored; null when it was.</param>
public sealed record QuoteApplied(Quote Quote, Price? Price, string? Reason);

/// <summary>Result of a quote update.</summary>
public sealed class QuoteUpdateReport
{
    /// <summary>Per-quote outcome.</summary>
    public List<QuoteApplied> Applied { get; } = new();
    /// <summary>Requests the sources could not answer.</summary>
    public List<QuoteFailure> Failures { get; } = new();
    /// <summary>Number of prices added to the price database.</summary>
    public int PricesAdded => Applied.Count(a => a.Price is not null);
}

/// <summary>
/// Retrieves quotes for the book's quotable commodities and stores them as prices (source
/// <see cref="PriceSource.Quote"/>). Fetching and applying are separate so a multi-user host can build the requests
/// and apply the results inside <c>book.Execute</c>/<c>book.Read</c> while the (slow) fetch runs outside the gate.
/// </summary>
public sealed class QuoteService
{
    private readonly Book _book;
    private readonly QuoteSourceRegistry _registry;

    /// <summary>Creates the service.</summary>
    public QuoteService(Book book, QuoteSourceRegistry registry)
    {
        _book = book ?? throw new ArgumentNullException(nameof(book));
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
    }

    /// <summary>Commodities flagged for quotes whose quote source is registered.</summary>
    public IReadOnlyList<Commodity> GetQuotableCommodities() =>
        _book.Commodities.GetQuotable().Where(c => _registry.Find(c.QuoteSource) is not null).ToList();

    /// <summary>Flags a commodity for quotes from a registered source (or, with null, switches quotes off).</summary>
    public void SetQuoteSource(Commodity commodity, string? sourceName)
    {
        ArgumentNullException.ThrowIfNull(commodity);
        if (sourceName is null) { _book.Commodities.UserSetQuoteFlag(commodity, false); return; }
        if (_registry.Find(sourceName) is null) throw new AccountingException(ErrorCode.NotFound, $"Quote source '{sourceName}' is not registered.");
        commodity.QuoteSource = sourceName;
        _book.Commodities.UserSetQuoteFlag(commodity, true);
    }

    /// <summary>
    /// The currency a commodity is quoted in: for a security the transaction currency of the first account holding
    /// it (nearest ancestor denominated in a currency), else the book default; for a currency the book default.
    /// </summary>
    public Commodity GetQuoteCurrency(Commodity commodity)
    {
        if (!commodity.IsCurrency)
            foreach (var a in _book.Accounts)
                if (ReferenceEquals(a.Commodity, commodity))
                    foreach (var p in a.Ancestors())
                        if (!p.IsRoot && p.Commodity is { IsCurrency: true } c) return c;
        return _book.DefaultCurrency;
    }

    /// <summary>Builds the requests for the given commodities (default: all quotable ones). The book's default currency itself is skipped.</summary>
    public IReadOnlyList<QuoteRequest> BuildRequests(IEnumerable<Commodity>? commodities = null)
    {
        var list = new List<QuoteRequest>();
        foreach (var c in commodities ?? GetQuotableCommodities())
        {
            var currency = GetQuoteCurrency(c);
            if (!c.Equiv(currency)) list.Add(new QuoteRequest(c, currency));
        }
        return list;
    }

    /// <summary>
    /// Fetches quotes: each request goes to the source named by its commodity's <see cref="Commodity.QuoteSource"/>.
    /// Requests without a registered source, and sources that throw, are reported as failures. Does not touch the book.
    /// </summary>
    public async Task<QuoteBatch> FetchAsync(IReadOnlyList<QuoteRequest> requests, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requests);
        var batch = new QuoteBatch();
        foreach (var group in requests.GroupBy(r => r.Commodity.QuoteSource ?? ""))
        {
            var source = _registry.Find(group.Key);
            var items = group.ToList();
            if (source is null)
            {
                foreach (var r in items) batch.Failures.Add(new QuoteFailure(r, group.Key.Length == 0 ? "No quote source is set." : $"Quote source '{group.Key}' is not registered."));
                continue;
            }
            try
            {
                var answer = await source.GetQuotesAsync(items, cancellationToken).ConfigureAwait(false);
                batch.Quotes.AddRange(answer.Quotes);
                batch.Failures.AddRange(answer.Failures);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e)
            {
                foreach (var r in items) batch.Failures.Add(new QuoteFailure(r, $"Quote source '{source.Name}' failed: {e.Message}"));
            }
        }
        return batch;
    }

    /// <summary>
    /// Stores quotes as prices with source <see cref="PriceSource.Quote"/>. A quote is skipped when it is not positive,
    /// its commodities are not registered in the book, or the price database keeps a same-day price of a preferred source.
    /// </summary>
    public QuoteUpdateReport Apply(IEnumerable<Quote> quotes)
    {
        ArgumentNullException.ThrowIfNull(quotes);
        var report = new QuoteUpdateReport();
        foreach (var q in quotes)
        {
            if (!q.Price.IsPositive) { report.Applied.Add(new QuoteApplied(q, null, "The quoted price is not positive.")); continue; }
            if (!_book.Commodities.IsRegistered(q.Commodity) || !_book.Commodities.IsRegistered(q.Currency)) { report.Applied.Add(new QuoteApplied(q, null, "The commodity or currency is not registered in this book.")); continue; }
            if (q.Commodity.Equiv(q.Currency)) { report.Applied.Add(new QuoteApplied(q, null, "Commodity and currency are the same.")); continue; }
            var price = _book.Prices.Add(q.Commodity, q.Currency, q.Time, PriceEditor.NormalizeValue(q.Price, q.Commodity, q.Currency), PriceSource.Quote, string.IsNullOrEmpty(q.Type) ? "last" : q.Type);
            report.Applied.Add(new QuoteApplied(q, price, price is null ? "A price from a preferred source already exists for that day." : null));
        }
        return report;
    }

    /// <summary>
    /// Convenience for single-user hosts: builds the requests, fetches and applies in one call. A multi-user host
    /// calls <see cref="BuildRequests"/>, <see cref="FetchAsync"/> and <see cref="Apply"/> itself.
    /// </summary>
    public async Task<QuoteUpdateReport> UpdateAsync(IEnumerable<Commodity>? commodities = null, CancellationToken cancellationToken = default)
    {
        var requests = BuildRequests(commodities);
        var batch = await FetchAsync(requests, cancellationToken).ConfigureAwait(false);
        var report = Apply(batch.Quotes);
        report.Failures.AddRange(batch.Failures);
        return report;
    }
}
