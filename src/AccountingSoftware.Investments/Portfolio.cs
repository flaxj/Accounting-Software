using AccountingSoftware.Core;

namespace AccountingSoftware.Investments;

/// <summary>How the cost basis is carried in the advanced portfolio.</summary>
public enum BasisMethod
{
    /// <summary>Average cost: one pool with a mean unit cost.</summary>
    Average,
    /// <summary>First in, first out.</summary>
    Fifo,
    /// <summary>Last in, first out.</summary>
    Lifo,
}

/// <summary>What happens to brokerage fees in the advanced portfolio.</summary>
public enum FeeHandling
{
    /// <summary>Fees are added to the cost of purchases and deducted from the proceeds of sales.</summary>
    IncludeInBasis,
    /// <summary>Fees are deducted from the realized gain.</summary>
    IncludeInGain,
    /// <summary>Fees are only listed.</summary>
    Ignore,
}

/// <summary>Where a valuation price comes from.</summary>
public enum ReportPriceSource
{
    /// <summary>The most recent price in the price database.</summary>
    PriceDbLatest,
    /// <summary>The price nearest in time to the end of the report day.</summary>
    PriceDbNearest,
    /// <summary>The latest price at or before the end of the report day.</summary>
    PriceDbBefore,
    /// <summary>Volume-weighted average of all purchase and sale prices of the account up to the report day.</summary>
    WeightedAverage,
    /// <summary>Average cost of the units held on the report day.</summary>
    AverageCost,
}

/// <summary>How the price of a report row was found.</summary>
public enum PriceOrigin
{
    /// <summary>From the price database.</summary>
    PriceDb,
    /// <summary>Derived from the account's own transactions (shown with one asterisk in GnuCash-style reports).</summary>
    Transaction,
    /// <summary>No price was found; a price of 1 was assumed (two asterisks).</summary>
    None,
}

/// <summary>Options of <see cref="PortfolioService.Portfolio"/>.</summary>
public sealed class PortfolioOptions
{
    /// <summary>Report day (inclusive); null = today.</summary>
    public DateOnly? Date { get; init; }
    /// <summary>Report currency; null = the book default.</summary>
    public Commodity? Currency { get; init; }
    /// <summary>Price source. Default: latest price in the database.</summary>
    public ReportPriceSource PriceSource { get; init; } = ReportPriceSource.PriceDbLatest;
    /// <summary>Accounts to report; null = all Stock and Mutual accounts.</summary>
    public IReadOnlyList<Account>? Accounts { get; init; }
    /// <summary>Also list accounts holding no units. Default false.</summary>
    public bool IncludeZeroShares { get; init; }
}

/// <summary>One account of the investment portfolio.</summary>
public sealed class PortfolioRow
{
    /// <summary>The account.</summary>
    public required Account Account { get; init; }
    /// <summary>The security held.</summary>
    public required Commodity Commodity { get; init; }
    /// <summary>Units held at the end of the report day.</summary>
    public Rational Units { get; init; }
    /// <summary>Price per unit in the report currency (1 when <see cref="PriceOrigin"/> is None).</summary>
    public Rational Price { get; init; }
    /// <summary>How the price was found.</summary>
    public PriceOrigin PriceOrigin { get; init; }
    /// <summary>Units x price, rounded to the report currency.</summary>
    public Rational Value { get; init; }
}

/// <summary>The investment portfolio: units, price and value per account.</summary>
public sealed class PortfolioReport
{
    /// <summary>Report day.</summary>
    public DateOnly Date { get; init; }
    /// <summary>Report currency.</summary>
    public required Commodity Currency { get; init; }
    /// <summary>One row per account.</summary>
    public required IReadOnlyList<PortfolioRow> Rows { get; init; }
    /// <summary>Sum of the row values.</summary>
    public Rational TotalValue { get; init; }
    /// <summary>Notes about missing prices.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}

/// <summary>Options of <see cref="PortfolioService.AdvancedPortfolio"/>.</summary>
public sealed class AdvancedPortfolioOptions
{
    /// <summary>Report day (inclusive); null = today.</summary>
    public DateOnly? Date { get; init; }
    /// <summary>Report currency; null = the book default.</summary>
    public Commodity? Currency { get; init; }
    /// <summary>Database price lookup: <see cref="ReportPriceSource.PriceDbLatest"/>, <see cref="ReportPriceSource.PriceDbNearest"/> (default) or <see cref="ReportPriceSource.PriceDbBefore"/>.</summary>
    public ReportPriceSource PriceSource { get; init; } = ReportPriceSource.PriceDbNearest;
    /// <summary>Basis method. Default average cost.</summary>
    public BasisMethod BasisMethod { get; init; } = BasisMethod.Average;
    /// <summary>Use the price database before falling back to transaction prices. Default true.</summary>
    public bool PreferPriceList { get; init; } = true;
    /// <summary>Brokerage fee handling. Default: include in basis.</summary>
    public FeeHandling FeeHandling { get; init; } = FeeHandling.IncludeInBasis;
    /// <summary>Accounts to report; null = all Stock and Mutual accounts.</summary>
    public IReadOnlyList<Account>? Accounts { get; init; }
    /// <summary>Also list accounts holding no units on the report day. Default false.</summary>
    public bool IncludeZeroShares { get; init; }
}

/// <summary>The money figures of an advanced portfolio row or of the totals line; all in the report currency.</summary>
public class AdvancedPortfolioFigures
{
    /// <summary>Cost basis of the units held.</summary>
    public Rational Basis { get; init; }
    /// <summary>Market value of the units held.</summary>
    public Rational Value { get; init; }
    /// <summary>Money put into the position (purchases; reinvested income is not counted).</summary>
    public Rational MoneyIn { get; init; }
    /// <summary>Money taken out of the position (sales, returns of capital).</summary>
    public Rational MoneyOut { get; init; }
    /// <summary>Realized gain by the chosen basis method.</summary>
    public Rational RealizedGain { get; init; }
    /// <summary>Value minus basis.</summary>
    public Rational UnrealizedGain { get; init; }
    /// <summary>Realized plus unrealized gain.</summary>
    public Rational TotalGain { get; init; }
    /// <summary>Total gain / money in, as a ratio (0.25 = 25 %); null when no money went in.</summary>
    public Rational? RateOfGain { get; init; }
    /// <summary>Dividends and other income attributed to the position (realized gains excluded).</summary>
    public Rational Income { get; init; }
    /// <summary>Brokerage fees and other expenses attributed to the position.</summary>
    public Rational BrokerageFees { get; init; }
    /// <summary>Total gain plus income.</summary>
    public Rational TotalReturn { get; init; }
    /// <summary>Total return / money in, as a ratio; null when no money went in.</summary>
    public Rational? RateOfReturn { get; init; }
}

/// <summary>One account of the advanced portfolio.</summary>
public sealed class AdvancedPortfolioRow : AdvancedPortfolioFigures
{
    /// <summary>The account.</summary>
    public required Account Account { get; init; }
    /// <summary>The security held.</summary>
    public required Commodity Commodity { get; init; }
    /// <summary>Units held at the end of the report day.</summary>
    public Rational Units { get; init; }
    /// <summary>Price per unit in the report currency.</summary>
    public Rational Price { get; init; }
    /// <summary>How the price was found.</summary>
    public PriceOrigin PriceOrigin { get; init; }
    /// <summary>Problems met while walking the account's transactions.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}

/// <summary>The advanced portfolio: basis, value, gains, income and returns per account.</summary>
public sealed class AdvancedPortfolioReport
{
    /// <summary>Report day.</summary>
    public DateOnly Date { get; init; }
    /// <summary>Report currency.</summary>
    public required Commodity Currency { get; init; }
    /// <summary>One row per account.</summary>
    public required IReadOnlyList<AdvancedPortfolioRow> Rows { get; init; }
    /// <summary>Totals over all rows (rates recomputed from the totals).</summary>
    public required AdvancedPortfolioFigures Totals { get; init; }
    /// <summary>All row warnings, prefixed with the account name.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}

/// <summary>Options of <see cref="PortfolioService.InvestmentLots"/>.</summary>
public sealed class InvestmentLotsOptions
{
    /// <summary>Accounts to report; null = all Stock and Mutual accounts.</summary>
    public IReadOnlyList<Account>? Accounts { get; init; }
    /// <summary>
    /// First day of the period (inclusive, like every other period start): sales posted on or after this day count
    /// in <see cref="InvestmentLotRow.ShortTermGain"/>, <see cref="InvestmentLotRow.LongTermGain"/> and
    /// <see cref="InvestmentLotRow.ReturnOnInvestment"/>; null = from the beginning. Balances, basis and
    /// <see cref="InvestmentLotRow.ComputedGainToDate"/> always cover everything up to <see cref="To"/>.
    /// </summary>
    public DateOnly? From { get; init; }
    /// <summary>Report day (inclusive); null = today.</summary>
    public DateOnly? To { get; init; }
    /// <summary>Include lots that are closed on the report day. Default true.</summary>
    public bool IncludeClosedLots { get; init; } = true;
    /// <summary>A sale is long-term when the units were held at least this many years (365.25 days each). Default 1.</summary>
    public Rational LongTermYears { get; init; } = Rational.One;
    /// <summary>Price lookup for the unrealized gain. Default: latest price at or before the report day.</summary>
    public ReportPriceSource PriceSource { get; init; } = ReportPriceSource.PriceDbBefore;
}

/// <summary>One lot in the investment lots report. Amounts are in the lot's own transaction currency.</summary>
public sealed class InvestmentLotRow
{
    /// <summary>The lot.</summary>
    public required Lot Lot { get; init; }
    /// <summary>The account.</summary>
    public required Account Account { get; init; }
    /// <summary>Currency of the lot's transactions.</summary>
    public required Commodity Currency { get; init; }
    /// <summary>Day the lot was opened.</summary>
    public DateOnly OpenedOn { get; init; }
    /// <summary>Day of the last split when the lot is closed on the report day.</summary>
    public DateOnly? ClosedOn { get; init; }
    /// <summary>Units that entered the lot (restated for the stock splits up to the report day).</summary>
    public Rational OpenedAmount { get; init; }
    /// <summary>Units that left the lot.</summary>
    public Rational ClosedAmount { get; init; }
    /// <summary>Units in the lot on the report day (negative for a short lot).</summary>
    public Rational EndAmount { get; init; }
    /// <summary>Cost basis of the units in the lot on the report day.</summary>
    public Rational EndBasis { get; init; }
    /// <summary>Realized gain of sales within the period, held shorter than the long-term threshold.</summary>
    public Rational ShortTermGain { get; init; }
    /// <summary>Realized gain of sales within the period, held at least the long-term threshold.</summary>
    public Rational LongTermGain { get; init; }
    /// <summary>Short-term plus long-term gain.</summary>
    public Rational RealizedGain => ShortTermGain + LongTermGain;
    /// <summary>Gains recorded in the lot up to the report day, by "Realized Gain/Loss" splits and by hand-entered gains (for validation against <see cref="ComputedGainToDate"/>).</summary>
    public Rational RecordedGain { get; init; }
    /// <summary>Gain computed from the lot's splits from its opening up to the report day.</summary>
    public Rational ComputedGainToDate { get; init; }
    /// <summary>Price per unit used for the unrealized gain, in the lot currency; null when no price is available.</summary>
    public Rational? EndPrice { get; init; }
    /// <summary>End amount x end price - end basis; null without a price.</summary>
    public Rational? UnrealizedGain { get; init; }
    /// <summary>Realized gain / basis of the units sold, as a ratio; null when nothing was sold.</summary>
    public Rational? ReturnOnInvestment { get; init; }
    /// <summary>
    /// Compound annual growth rate of the lot: <c>(end value / basis)^(1 / years) - 1</c>, where basis is the cost of
    /// everything that entered the lot (including basis adjustments), end value is the proceeds of the units sold up
    /// to the report day plus the market value of the units still held, and years runs from the opening day to the
    /// day the lot was closed (or the report day), 365.25 days each. Inherently floating-point. Null when it is
    /// undefined: basis &lt;= 0, end value &lt; 0, years &lt;= 0, or units are held and no price is available.
    /// </summary>
    public double? Cagr { get; init; }
    /// <summary>Validation warnings (several opening splits, blank title, recorded and computed gains differ, negative balance).</summary>
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}

/// <summary>The investment lots report.</summary>
public sealed class InvestmentLotsReport
{
    /// <summary>One row per lot, grouped by account in account order.</summary>
    public required IReadOnlyList<InvestmentLotRow> Rows { get; init; }
    /// <summary>Account-level warnings: splits in no lot, account balance differing from the sum of the lot balances.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}

/// <summary>
/// Portfolio valuation: the simple investment portfolio (units x price), the advanced portfolio (basis by average
/// cost / FIFO / LIFO, realized and unrealized gain, income, fees, returns) and a per-lot report. All figures are
/// exact rationals; nothing here changes the book.
/// </summary>
public sealed class PortfolioService
{
    private readonly Book _book;

    /// <summary>Creates the service for a book.</summary>
    public PortfolioService(Book book) => _book = book ?? throw new ArgumentNullException(nameof(book));

    /// <summary>All Stock and Mutual accounts of the book in tree order.</summary>
    public IReadOnlyList<Account> GetInvestmentAccounts() =>
        _book.Accounts.Where(a => a.Type is AccountType.Stock or AccountType.Mutual).ToList();

    // ------------------------------------------------------------------ prices

    private Rational DbRate(Commodity from, Commodity to, ReportPriceSource source, DateOnly date)
    {
        var time = _book.Clock.EndOfDay(date);
        return source switch
        {
            ReportPriceSource.PriceDbLatest => _book.Prices.GetRate(from, to, PriceLookup.Latest),
            ReportPriceSource.PriceDbBefore => _book.Prices.GetRate(from, to, PriceLookup.NearestBefore, time),
            _ => _book.Prices.GetRate(from, to, PriceLookup.NearestInTime, time),
        };
    }

    /// <summary>Rate from a transaction currency to the report currency on a day (nearest price); null when unknown.</summary>
    private Rational? CurrencyRate(Commodity from, Commodity to, DateOnly date)
    {
        if (from.Equiv(to)) return Rational.One;
        var rate = _book.Prices.GetRate(from, to, PriceLookup.NearestInTime, _book.Clock.EndOfDay(date));
        return rate.IsZero ? null : rate;
    }

    /// <summary>
    /// Price implied by the most recent trade of the account on or before <paramref name="date"/>, per unit as of
    /// that day (restated for the stock splits up to the date, not for later ones); null when none converts.
    /// </summary>
    private Rational? LastTransactionPrice(Account account, Commodity currency, DateOnly date)
    {
        var splits = account.Splits;
        var adjust = Inv.AdjusterAsOf(account, date);
        for (int i = splits.Count - 1; i >= 0; i--)
        {
            var s = splits[i];
            if (s.Transaction.PostedDate > date || s.IsStockSplit || s.Amount.IsZero || s.Value.IsZero) continue;
            var adjusted = adjust(s);
            if (adjusted.IsZero) continue;
            if (CurrencyRate(s.Transaction.Currency, currency, s.Transaction.PostedDate) is not { } rate) continue;
            return (s.Value / adjusted).Abs() * rate;
        }
        return null;
    }

    private (Rational? Weighted, Rational? AverageCost) TransactionAverages(Account account, Commodity currency, DateOnly date)
    {
        Rational totalValue = Rational.Zero, totalUnits = Rational.Zero, heldUnits = Rational.Zero, heldCost = Rational.Zero;
        var adjust = Inv.AdjusterAsOf(account, date);      // units as of the report day, not restated for later stock splits
        foreach (var s in account.Splits)
        {
            if (s.Transaction.PostedDate > date) break;
            if (s.IsStockSplit || s.Amount.IsZero || s.Value.IsZero) continue;
            if (CurrencyRate(s.Transaction.Currency, currency, s.Transaction.PostedDate) is not { } rate) continue;
            var units = adjust(s);
            var value = s.Value * rate;
            totalValue += value.Abs();
            totalUnits += units.Abs();
            if (units.IsPositive) { heldUnits += units; heldCost += value; }
            else if (heldUnits.IsPositive)
            {
                var sold = units.Abs() > heldUnits ? heldUnits : units.Abs();
                heldCost -= heldCost * sold / heldUnits;
                heldUnits -= sold;
            }
        }
        return (totalUnits.IsZero ? null : totalValue / totalUnits, heldUnits.IsPositive ? heldCost / heldUnits : null);
    }

    /// <summary>
    /// The valuation price of an account's security in a currency on a day, by price source. Falls back to the last
    /// transaction price and finally to 1 (<see cref="PriceOrigin.None"/>).
    /// </summary>
    public (Rational Price, PriceOrigin Origin) GetPrice(Account account, Commodity currency, DateOnly date, ReportPriceSource source = ReportPriceSource.PriceDbNearest)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(currency);
        if (account.Commodity is not { } commodity) return (Rational.One, PriceOrigin.None);
        if (commodity.Equiv(currency)) return (Rational.One, PriceOrigin.PriceDb);
        if (source is ReportPriceSource.WeightedAverage or ReportPriceSource.AverageCost)
        {
            var (weighted, average) = TransactionAverages(account, currency, date);
            var p = source == ReportPriceSource.WeightedAverage ? weighted : average;
            if (p is { } tp) return (tp, PriceOrigin.Transaction);
        }
        else
        {
            var rate = DbRate(commodity, currency, source, date);
            if (!rate.IsZero) return (rate, PriceOrigin.PriceDb);
        }
        if (LastTransactionPrice(account, currency, date) is { } last) return (last, PriceOrigin.Transaction);
        return (Rational.One, PriceOrigin.None);
    }

    // ------------------------------------------------------------------ simple portfolio

    /// <summary>The investment portfolio: for each account the units held on the report day, their price and value.</summary>
    public PortfolioReport Portfolio(PortfolioOptions? options = null)
    {
        options ??= new PortfolioOptions();
        var date = options.Date ?? _book.Clock.Today();
        var currency = options.Currency ?? _book.DefaultCurrency;
        var rows = new List<PortfolioRow>();
        var warnings = new List<string>();
        var total = new Rational(0, currency.Fraction);
        foreach (var account in options.Accounts ?? GetInvestmentAccounts())
        {
            if (account.Commodity is not { } commodity) continue;
            var units = account.GetBalanceAsOf(date);
            if (units.IsZero && !options.IncludeZeroShares) continue;
            var (price, origin) = GetPrice(account, currency, date, options.PriceSource);
            if (origin == PriceOrigin.None) warnings.Add($"No price for {commodity.Mnemonic} in {currency.Mnemonic}; a price of 1 was assumed.");
            var value = (units * price).ConvertTo(currency.Fraction, RoundingMode.Bankers);
            total += value;
            rows.Add(new PortfolioRow { Account = account, Commodity = commodity, Units = units, Price = price, PriceOrigin = origin, Value = value });
        }
        return new PortfolioReport { Date = date, Currency = currency, Rows = rows, TotalValue = total, Warnings = warnings };
    }

    // ------------------------------------------------------------------ advanced portfolio

    private sealed class Position
    {
        private readonly BasisMethod _method;
        public readonly List<(Rational Units, Rational UnitCost)> Entries = new();   // units are always positive
        public int Sign;                                                             // +1 long, -1 short, 0 flat
        public Position(BasisMethod method) => _method = method;

        public Rational Units => Entries.Aggregate(Rational.Zero, (a, e) => a + e.Units);
        public Rational Cost => Entries.Aggregate(Rational.Zero, (a, e) => a + e.Units * e.UnitCost);

        public void Open(Rational units, Rational cost, int sign)
        {
            if (!units.IsPositive) return;
            Sign = sign;
            if (_method == BasisMethod.Average && Entries.Count > 0)
            {
                var totalUnits = Units + units;
                var totalCost = Cost + cost;
                Entries.Clear();
                Entries.Add((totalUnits, totalCost / totalUnits));
            }
            else Entries.Add((units, cost / units));
        }

        /// <summary>Removes units and returns their cost.</summary>
        public Rational Close(Rational units)
        {
            var removed = Rational.Zero;
            while (units.IsPositive && Entries.Count > 0)
            {
                int i = _method == BasisMethod.Lifo ? Entries.Count - 1 : 0;
                var e = Entries[i];
                if (e.Units <= units)
                {
                    removed += e.Units * e.UnitCost;
                    units -= e.Units;
                    Entries.RemoveAt(i);
                }
                else
                {
                    removed += units * e.UnitCost;
                    Entries[i] = (e.Units - units, e.UnitCost);
                    units = Rational.Zero;
                }
            }
            if (Entries.Count == 0) Sign = 0;
            return removed;
        }

        public void ScaleUnits(Rational ratio)
        {
            for (int i = 0; i < Entries.Count; i++) Entries[i] = (Entries[i].Units * ratio, Entries[i].UnitCost / ratio);
        }

        public void ScaleCost(Rational factor)
        {
            for (int i = 0; i < Entries.Count; i++) Entries[i] = (Entries[i].Units, Entries[i].UnitCost * factor);
        }
    }

    private static bool IsBasisAdjustment(Split s, Transaction txn)
    {
        if (Inv.IsGainsSplit(s)) return false;
        var kind = txn.Slots.GetString(InvestmentSlots.StockTransactionKind);
        if (kind is not null)
            return kind is not (nameof(StockTransactionKind.Sell) or nameof(StockTransactionKind.BuyToCoverShort));
        var core = Inv.CoreSplits(txn);
        if (core.Count != 2) return false;
        var other = core.First(x => !ReferenceEquals(x, s));
        return other.Account is null || !AccountTypeRules.IsIncomeOrExpense(other.Account.Type);
    }

    /// <summary>
    /// The advanced portfolio. Each transaction touching an account (up to the report day) is classified: expense
    /// splits are brokerage fees, income splits are income, stock splits with units and a positive value are
    /// purchases, with a negative value sales, units without value are stock splits, value without units either
    /// adjusts the basis (return of capital, notional distribution, spin-off) or marks a recorded realized gain, whose
    /// paired income is not counted as income. Realized gains are recomputed with the chosen basis method, independent
    /// of the gains recorded in the book.
    /// </summary>
    public AdvancedPortfolioReport AdvancedPortfolio(AdvancedPortfolioOptions? options = null)
    {
        options ??= new AdvancedPortfolioOptions();
        var date = options.Date ?? _book.Clock.Today();
        var currency = options.Currency ?? _book.DefaultCurrency;
        var rows = new List<AdvancedPortfolioRow>();
        var allWarnings = new List<string>();
        foreach (var account in options.Accounts ?? GetInvestmentAccounts())
        {
            if (account.Commodity is null) continue;
            var units = account.GetBalanceAsOf(date);
            if (units.IsZero && !options.IncludeZeroShares) continue;
            var row = BuildAdvancedRow(account, units, date, currency, options);
            rows.Add(row);
            foreach (var w in row.Warnings) allWarnings.Add($"{account.FullName}: {w}");
        }
        Rational Sum(Func<AdvancedPortfolioRow, Rational> f) => rows.Aggregate(new Rational(0, currency.Fraction), (a, r) => a + f(r));
        var moneyIn = Sum(r => r.MoneyIn);
        var totalGain = Sum(r => r.TotalGain);
        var totalReturn = Sum(r => r.TotalReturn);
        var totals = new AdvancedPortfolioFigures
        {
            Basis = Sum(r => r.Basis), Value = Sum(r => r.Value), MoneyIn = moneyIn, MoneyOut = Sum(r => r.MoneyOut),
            RealizedGain = Sum(r => r.RealizedGain), UnrealizedGain = Sum(r => r.UnrealizedGain), TotalGain = totalGain,
            RateOfGain = moneyIn.IsZero ? null : totalGain / moneyIn, Income = Sum(r => r.Income), BrokerageFees = Sum(r => r.BrokerageFees),
            TotalReturn = totalReturn, RateOfReturn = moneyIn.IsZero ? null : totalReturn / moneyIn,
        };
        return new AdvancedPortfolioReport { Date = date, Currency = currency, Rows = rows, Totals = totals, Warnings = allWarnings };
    }

    private AdvancedPortfolioRow BuildAdvancedRow(Account account, Rational units, DateOnly date, Commodity currency, AdvancedPortfolioOptions options)
    {
        var warnings = new List<string>();
        var commodity = account.Commodity!;

        // price
        Rational price; PriceOrigin origin;
        var dbSource = options.PriceSource is ReportPriceSource.PriceDbLatest or ReportPriceSource.PriceDbBefore ? options.PriceSource : ReportPriceSource.PriceDbNearest;
        var db = commodity.Equiv(currency) ? Rational.One : DbRate(commodity, currency, dbSource, date);
        var fromTxn = LastTransactionPrice(account, currency, date);
        if (options.PreferPriceList && !db.IsZero) { price = db; origin = PriceOrigin.PriceDb; }
        else if (fromTxn is { } tp) { price = tp; origin = PriceOrigin.Transaction; }
        else if (!db.IsZero) { price = db; origin = PriceOrigin.PriceDb; }
        else { price = Rational.One; origin = PriceOrigin.None; warnings.Add($"No price for {commodity.Mnemonic} in {currency.Mnemonic}; a price of 1 was assumed."); }

        var position = new Position(options.BasisMethod);
        Rational moneyIn = Rational.Zero, moneyOut = Rational.Zero, realized = Rational.Zero, income = Rational.Zero, feesTotal = Rational.Zero;
        var seen = new HashSet<Transaction>();

        foreach (var first in account.Splits)
        {
            var txn = first.Transaction;
            if (txn.PostedDate > date) break;
            if (!seen.Add(txn)) continue;
            if (CurrencyRate(txn.Currency, currency, txn.PostedDate) is not { } rate)
            {
                warnings.Add($"Transaction of {Inv.Iso(txn.PostedDate)} in {txn.Currency.Mnemonic} cannot be converted to {currency.Mnemonic} and was skipped.");
                continue;
            }
            var core = Inv.CoreSplits(txn);
            var own = core.Where(s => ReferenceEquals(s.Account, account)).ToList();
            var others = core.Where(s => !ReferenceEquals(s.Account, account)).ToList();
            bool donation = core.Count == 2 && others.Count == 1 && others[0].Account?.Type == AccountType.Expense && !own[0].Amount.IsZero;
            var fees = Rational.Zero;
            var txnIncome = Rational.Zero;
            foreach (var o in others)
            {
                if (o.Account is null) continue;
                if (o.Account.Type == AccountType.Expense && !donation) fees += o.Value * rate;
                else if (o.Account.Type == AccountType.Income) txnIncome -= o.Value * rate;
            }
            // recorded realized gains are not income
            foreach (var s in own)
                if (s.Amount.IsZero && !s.IsStockSplit && !s.Value.IsZero && !IsBasisAdjustment(s, txn)) txnIncome -= s.Value * rate;

            var tradeUnits = Rational.Zero;
            foreach (var s in own)
                if (!s.IsStockSplit && !s.Amount.IsZero && !s.Value.IsZero) tradeUnits += s.Amount.Abs();
            feesTotal += fees;
            income += txnIncome;
            var incomePool = txnIncome.IsPositive ? txnIncome : Rational.Zero;          // income reinvested in this transaction
            var negativeIncomePool = txnIncome.IsNegative ? txnIncome.Negate() : Rational.Zero;

            foreach (var s in own)
            {
                if (s.IsStockSplit || (!s.Amount.IsZero && s.Value.IsZero))
                {
                    // stock split / merger: units change, value does not
                    var held = position.Units;
                    if (held.IsZero)
                    {
                        if (s.Amount.IsPositive) position.Open(s.Amount, Rational.Zero, +1);
                        else warnings.Add($"Units without value on {Inv.Iso(txn.PostedDate)} while nothing was held; ignored.");
                        continue;
                    }
                    var signedHeld = position.Sign < 0 ? held.Negate() : held;
                    var after = signedHeld + s.Amount;
                    if (after.IsZero || after.Sign != signedHeld.Sign)
                    {
                        warnings.Add($"The split of {Inv.Iso(txn.PostedDate)} removes the whole position; its basis was written off.");
                        realized -= position.Sign * position.Close(held);
                        continue;
                    }
                    position.ScaleUnits(after / signedHeld);
                }
                else if (!s.Amount.IsZero)
                {
                    bool isBuy = s.Value.IsPositive;
                    var tradeSize = s.Amount.Abs();
                    var value = s.Value.Abs() * rate;
                    var feeShare = tradeUnits.IsZero ? Rational.Zero : fees * tradeSize / tradeUnits;
                    if (options.FeeHandling == FeeHandling.IncludeInBasis) value = isBuy ? value + feeShare : value - feeShare;
                    else if (options.FeeHandling == FeeHandling.IncludeInGain) realized -= feeShare;
                    if (isBuy)
                    {
                        var funded = value < incomePool ? value : incomePool;
                        incomePool -= funded;
                        moneyIn += value - funded;
                    }
                    else moneyOut += value;

                    int direction = s.Amount.Sign;
                    if (position.Sign == 0 || position.Sign == direction) position.Open(tradeSize, value, direction);
                    else
                    {
                        var held = position.Units;
                        var closing = tradeSize <= held ? tradeSize : held;
                        var closingValue = value * closing / tradeSize;
                        int sign = position.Sign;
                        var cost = position.Close(closing);
                        realized += sign > 0 ? closingValue - cost : cost - closingValue;
                        if (tradeSize > held) position.Open(tradeSize - held, value - closingValue, direction);   // crossed through zero
                    }
                }
                else if (!s.Value.IsZero && IsBasisAdjustment(s, txn))
                {
                    var delta = s.Value * rate;
                    if (delta.IsPositive)
                    {
                        var funded = delta < incomePool ? delta : incomePool;
                        incomePool -= funded;
                        moneyIn += delta - funded;
                    }
                    else
                    {
                        var absorbed = delta.Negate() < negativeIncomePool ? delta.Negate() : negativeIncomePool;
                        negativeIncomePool -= absorbed;
                        moneyOut += delta.Negate() - absorbed;
                    }
                    var basis = position.Sign * position.Cost;            // signed
                    if (position.Sign == 0 || basis.IsZero)
                    {
                        if (position.Sign == 0) warnings.Add($"Basis adjustment of {Inv.Iso(txn.PostedDate)} while nothing was held; ignored.");
                        else if (delta.IsNegative == (position.Sign > 0)) realized += position.Sign > 0 ? delta.Negate() : delta;   // nothing left to reduce
                        else
                        {
                            // a zero-cost position gets a basis: spread it over the units
                            var u = position.Units;
                            var per = delta.Abs() / u;
                            for (int i = 0; i < position.Entries.Count; i++) position.Entries[i] = (position.Entries[i].Units, per);
                        }
                        continue;
                    }
                    var after = basis + delta;
                    if (after.IsZero || after.Sign != basis.Sign)
                    {
                        // more capital returned than the basis: the excess is a gain
                        position.ScaleCost(Rational.Zero);
                        realized += position.Sign > 0 ? after.Negate() : after;
                    }
                    else position.ScaleCost(after / basis);
                }
            }
        }

        // income and expenses booked beside the stock account: two-split transactions between the parent account and
        // an income/expense account named like the stock account
        if (account.Parent is { IsRoot: false } parent && parent.Commodity is { IsCurrency: true })
            foreach (var s in parent.Splits)
            {
                var txn = s.Transaction;
                if (txn.PostedDate > date) break;
                var core = Inv.CoreSplits(txn);
                if (core.Count != 2 || seen.Contains(txn)) continue;
                var other = core.First(x => !ReferenceEquals(x, s));
                if (other.Account is not { } oa || oa.Name != account.Name || !AccountTypeRules.IsIncomeOrExpense(oa.Type)) continue;
                if (CurrencyRate(txn.Currency, currency, txn.PostedDate) is not { } rate) continue;
                if (oa.Type == AccountType.Income) income -= other.Value * rate;
                else feesTotal += other.Value * rate;
            }

        Rational R(Rational v) => v.ConvertTo(currency.Fraction, RoundingMode.HalfUp);
        var basisOut = R(position.Sign * position.Cost);
        var valueOut = (units * price).ConvertTo(currency.Fraction, RoundingMode.Bankers);
        var realizedOut = R(realized);
        var unrealized = valueOut - basisOut;
        var totalGain = realizedOut + unrealized;
        var incomeOut = R(income);
        var moneyInOut = R(moneyIn);
        var totalReturn = totalGain + incomeOut;
        return new AdvancedPortfolioRow
        {
            Account = account, Commodity = commodity, Units = units, Price = price, PriceOrigin = origin,
            Basis = basisOut, Value = valueOut, MoneyIn = moneyInOut, MoneyOut = R(moneyOut), RealizedGain = realizedOut,
            UnrealizedGain = unrealized, TotalGain = totalGain, RateOfGain = moneyInOut.IsZero ? null : totalGain / moneyInOut,
            Income = incomeOut, BrokerageFees = R(feesTotal), TotalReturn = totalReturn,
            RateOfReturn = moneyInOut.IsZero ? null : totalReturn / moneyInOut, Warnings = warnings,
        };
    }

    // ------------------------------------------------------------------ lots report

    /// <summary>
    /// The investment lots report: per lot the units opened and closed, the remaining basis, realized gains split
    /// into short-term and long-term, the unrealized gain at the report-day price and validation warnings.
    /// </summary>
    public InvestmentLotsReport InvestmentLots(InvestmentLotsOptions? options = null)
    {
        options ??= new InvestmentLotsOptions();
        var to = options.To ?? _book.Clock.Today();
        var lots = new LotService(_book);
        var rows = new List<InvestmentLotRow>();
        var warnings = new List<string>();
        var thresholdDays = options.LongTermYears * new Rational(36525, 100);
        foreach (var account in options.Accounts ?? GetInvestmentAccounts())
        {
            var lotBalanceSum = new Rational(0, account.Scu);
            bool any = false;
            foreach (var lot in lots.GetLots(account))
            {
                var row = BuildLotRow(lots, lot, account, options, to, thresholdDays);
                if (row is null) continue;
                any = true;
                lotBalanceSum += row.EndAmount;
                if (row.EndAmount.IsZero && !options.IncludeClosedLots) continue;
                rows.Add(row);
            }
            int free = account.Splits.Count(s => s.Transaction.PostedDate <= to && s.LotId is null && !s.IsStockSplit && !s.Amount.IsZero);
            if (free > 0) warnings.Add($"{account.FullName}: {free} split(s) are not in any lot.");
            // lot amounts are restated for the stock splits up to the report day, so compare with the equally restated account balance
            var restated = new Rational(0, account.Scu);
            var adjust = Inv.AdjusterAsOf(account, to);
            foreach (var s in account.Splits)
                if (s.Transaction.PostedDate <= to && !s.IsStockSplit) restated += adjust(s);
            if ((any || free > 0) && restated != lotBalanceSum)
                warnings.Add($"{account.FullName}: the account balance ({restated}) differs from the sum of the lot balances ({lotBalanceSum}).");
        }
        return new InvestmentLotsReport { Rows = rows, Warnings = warnings };
    }

    private InvestmentLotRow? BuildLotRow(LotService lots, Lot lot, Account account, InvestmentLotsOptions options, DateOnly to, Rational thresholdDays)
    {
        var all = lots.GetSplits(lot);
        var opening = lots.GetOpeningSplit(lot);
        if (opening is null || opening.Transaction.PostedDate > to) return null;
        int sign = opening.Amount.Sign;
        var currency = opening.Transaction.Currency;
        // up to the report day; on one day openings sort before closings
        var splits = all.Where(s => s.Transaction.PostedDate <= to && !s.IsStockSplit)
            .Select((s, i) => (Split: s, Index: i))
            .OrderBy(x => x.Split.Transaction.PostedDate)
            .ThenBy(x => x.Split.Amount.IsZero ? 2 : x.Split.Amount.Sign == sign ? 0 : 1)
            .ThenBy(x => x.Index)
            .Select(x => x.Split).ToList();

        var warnings = new List<string>();
        Rational endAmount = new(0, account.Scu), endBasis = Rational.Zero, opened = new(0, account.Scu), closed = new(0, account.Scu);
        Rational shortTerm = Rational.Zero, longTerm = Rational.Zero, recorded = Rational.Zero, computed = Rational.Zero, soldBasis = Rational.Zero;
        Rational totalCost = Rational.Zero, proceeds = Rational.Zero;
        var adjust = Inv.AdjusterAsOf(account, to);      // units as of the report day, to match the price of that day
        DateOnly latestOpening = opening.Transaction.PostedDate;
        DateOnly lastDate = latestOpening;
        int openings = 0;
        foreach (var s in splits)
        {
            var d = s.Transaction.PostedDate;
            var amount = adjust(s) * sign;             // normalised: openings positive
            var value = s.Value * sign;
            if (s.Amount.IsZero)
            {
                if (Inv.RecordsGain(s)) recorded += s.Value;
                else { endBasis += value; totalCost += value; }   // basis adjustment (return of capital, notional distribution)
                continue;
            }
            lastDate = d;
            if (amount.IsPositive)
            {
                endAmount += amount; endBasis += value; opened += amount; latestOpening = d; openings++;
                totalCost += value;
            }
            else
            {
                var sold = amount.Negate();
                proceeds += value.Negate();
                if (endAmount.IsZero) { warnings.Add("The lot balance falls below zero."); endAmount -= sold; closed += sold; continue; }
                var basis = (endBasis * sold / endAmount).ConvertTo(currency.Fraction, RoundingMode.HalfUp);
                var gain = (value.Negate() - basis) * sign;
                endAmount -= sold; endBasis -= basis; closed += sold;
                computed += gain;
                if (options.From is { } from && d < from) continue;
                soldBasis += basis;
                var heldDays = new Rational(d.DayNumber - latestOpening.DayNumber);
                if (heldDays >= thresholdDays) longTerm += gain; else shortTerm += gain;
            }
        }
        if (endAmount.IsNegative && !warnings.Contains("The lot balance falls below zero.")) warnings.Add("The lot balance falls below zero.");
        if (openings > 1) warnings.Add("The lot has more than one opening split.");
        if (string.IsNullOrWhiteSpace(lot.Title)) warnings.Add("The lot has no title.");
        if (recorded != computed) warnings.Add($"Recorded gains ({recorded}) differ from the computed gains ({computed}).");

        Rational? endPrice = null, unrealized = null;
        if (!endAmount.IsZero && account.Commodity is { } commodity)
        {
            var rate = commodity.Equiv(currency) ? Rational.One : DbRate(commodity, currency, options.PriceSource is ReportPriceSource.WeightedAverage or ReportPriceSource.AverageCost ? ReportPriceSource.PriceDbBefore : options.PriceSource, to);
            if (!rate.IsZero)
            {
                endPrice = rate;
                unrealized = ((endAmount * rate).ConvertTo(currency.Fraction, RoundingMode.Bankers) - endBasis) * sign;
            }
        }
        var realizedTotal = shortTerm + longTerm;

        // CAGR over the life of the lot (floating-point by nature)
        double? cagr = null;
        Rational? endValue = endAmount.IsZero ? proceeds : endPrice is { } p ? proceeds + (endAmount * p).ConvertTo(currency.Fraction, RoundingMode.Bankers) : null;
        int days = (endAmount.IsZero ? lastDate : to).DayNumber - opening.Transaction.PostedDate.DayNumber;
        if (endValue is { } ev && totalCost.IsPositive && !ev.IsNegative && days > 0)
            cagr = Math.Pow((ev / totalCost).ToDouble(), 365.25 / days) - 1.0;

        return new InvestmentLotRow
        {
            Lot = lot, Account = account, Currency = currency, OpenedOn = opening.Transaction.PostedDate,
            ClosedOn = endAmount.IsZero ? lastDate : null, OpenedAmount = opened, ClosedAmount = closed,
            EndAmount = endAmount * sign, EndBasis = endBasis * sign, ShortTermGain = shortTerm, LongTermGain = longTerm,
            RecordedGain = recorded, ComputedGainToDate = computed, EndPrice = endPrice, UnrealizedGain = unrealized,
            ReturnOnInvestment = soldBasis.IsZero ? null : realizedTotal / soldBasis, Cagr = cagr, Warnings = warnings,
        };
    }
}
