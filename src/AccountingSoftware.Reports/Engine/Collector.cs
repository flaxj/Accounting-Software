using System.Text.RegularExpressions;
using AccountingSoftware.Core;

namespace AccountingSoftware.Reports;

/// <summary>An amount in one commodity.</summary>
public readonly record struct Monetary(Commodity Commodity, Rational Amount)
{
    /// <summary>The same amount with the opposite sign.</summary>
    public Monetary Negate() => new(Commodity, -Amount);
    /// <inheritdoc />
    public override string ToString() => $"{Amount.ToDecimalString(DecimalPlaces(Commodity))} {Commodity.Mnemonic}";

    internal static int DecimalPlaces(Commodity c)
    {
        int places = 0;
        for (long f = c.Fraction; f > 1; f /= 10) places++;
        return places;
    }
}

/// <summary>A multi-commodity sum: one exact total per commodity. All arithmetic is exact.</summary>
public sealed class CommodityCollector
{
    private readonly Dictionary<Commodity, Rational> _totals = new();

    /// <summary>Creates an empty collector.</summary>
    public CommodityCollector() { }

    /// <summary>Creates a collector holding one amount.</summary>
    public CommodityCollector(Commodity commodity, Rational amount) => Add(commodity, amount);

    /// <summary>Adds an amount of a commodity.</summary>
    public CommodityCollector Add(Commodity commodity, Rational amount)
    {
        _totals[commodity] = _totals.TryGetValue(commodity, out var t) ? t + amount : amount;
        return this;
    }

    /// <summary>Adds a monetary.</summary>
    public CommodityCollector Add(Monetary m) => Add(m.Commodity, m.Amount);

    /// <summary>Adds (or, with <paramref name="negate"/>, subtracts) every total of another collector.</summary>
    public CommodityCollector Merge(CommodityCollector other, bool negate = false)
    {
        foreach (var (c, a) in other._totals.ToList()) Add(c, negate ? -a : a);
        return this;
    }

    /// <summary>A new collector with every total negated.</summary>
    public CommodityCollector Negated() => new CommodityCollector().Merge(this, negate: true);

    /// <summary>A copy.</summary>
    public CommodityCollector Clone() => new CommodityCollector().Merge(this);

    /// <summary>Sum of collectors.</summary>
    public static CommodityCollector operator +(CommodityCollector a, CommodityCollector b) => a.Clone().Merge(b);
    /// <summary>Difference of collectors.</summary>
    public static CommodityCollector operator -(CommodityCollector a, CommodityCollector b) => a.Clone().Merge(b, negate: true);

    /// <summary>Removes every total.</summary>
    public void Reset() => _totals.Clear();

    /// <summary>Drops commodities whose total is zero.</summary>
    public CommodityCollector RemoveZeros()
    {
        foreach (var c in _totals.Where(kv => kv.Value.IsZero).Select(kv => kv.Key).ToList()) _totals.Remove(c);
        return this;
    }

    /// <summary>Total of one commodity (zero when absent).</summary>
    public Rational Get(Commodity commodity) => _totals.TryGetValue(commodity, out var t) ? t : Rational.Zero;

    /// <summary>True when every total is zero (or the collector is empty).</summary>
    public bool IsAllZero => _totals.Values.All(v => v.IsZero);

    /// <summary>True when the collector holds nothing but (possibly) the given commodity.</summary>
    public bool IsOnly(Commodity commodity) => _totals.All(kv => kv.Value.IsZero || kv.Key.Equiv(commodity));

    /// <summary>The totals, sorted by namespace then mnemonic.</summary>
    public IReadOnlyList<Monetary> ToMonetaries() => _totals
        .OrderBy(kv => kv.Key.Namespace, StringComparer.Ordinal).ThenBy(kv => kv.Key.Mnemonic, StringComparer.Ordinal)
        .Select(kv => new Monetary(kv.Key, kv.Value)).ToList();

    /// <summary>The commodities present.</summary>
    public IEnumerable<Commodity> Commodities => _totals.Keys;
}

/// <summary>Statement class of an account type.</summary>
public enum AccountClass
{
    /// <summary>Asset, bank, cash, receivable, stock, mutual fund, currency.</summary>
    Asset,
    /// <summary>Liability, payable, credit card.</summary>
    Liability,
    /// <summary>Equity.</summary>
    Equity,
    /// <summary>Income.</summary>
    Income,
    /// <summary>Expense.</summary>
    Expense,
    /// <summary>Trading.</summary>
    Trading,
}

/// <summary>Partitioning of accounts into statement classes.</summary>
public static class AccountClasses
{
    /// <summary>The class of an account type; null for root and unknown types.</summary>
    public static AccountClass? Of(AccountType type) => type switch
    {
        AccountType.Asset or AccountType.Bank or AccountType.Cash or AccountType.Receivable or AccountType.Stock
            or AccountType.Mutual or AccountType.Currency => AccountClass.Asset,
        AccountType.Liability or AccountType.Payable or AccountType.Credit => AccountClass.Liability,
        AccountType.Equity => AccountClass.Equity,
        AccountType.Income => AccountClass.Income,
        AccountType.Expense => AccountClass.Expense,
        AccountType.Trading => AccountClass.Trading,
        _ => null,
    };

    /// <summary>The class of an account.</summary>
    public static AccountClass? Of(Account account) => Of(account.Type);

    /// <summary>Accounts of the given classes, in input order.</summary>
    public static List<Account> Select(IEnumerable<Account> accounts, params AccountClass[] classes) =>
        accounts.Where(a => Of(a) is { } c && Array.IndexOf(classes, c) >= 0).ToList();

    /// <summary>Splits a list into its classes.</summary>
    public static IReadOnlyDictionary<AccountClass, IReadOnlyList<Account>> Classify(IEnumerable<Account> accounts)
    {
        var map = Enum.GetValues<AccountClass>().ToDictionary(c => c, _ => new List<Account>());
        foreach (var a in accounts) if (Of(a) is { } c) map[c].Add(a);
        return map.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<Account>)kv.Value);
    }

    /// <summary>Stock, mutual fund or currency-trading account.</summary>
    public static bool HasShares(Account a) => a.Type is AccountType.Stock or AccountType.Mutual or AccountType.Currency;
    /// <summary>Stock or mutual fund account.</summary>
    public static bool IsStock(Account a) => a.Type is AccountType.Stock or AccountType.Mutual;
}

/// <summary>
/// Selects transactions by description text and/or the book-closing flag. A transaction matches when its
/// description contains <see cref="Text"/> (substring or regular expression) OR, when <see cref="ClosingFlag"/> is
/// true, when it is flagged as a closing transaction.
/// </summary>
public sealed record TransactionPattern(string? Text, bool CaseSensitive = false, bool IsRegex = false, bool? ClosingFlag = null)
{
    /// <summary>"Closing Entries", case-insensitive, plus the closing flag.</summary>
    public static TransactionPattern DefaultClosing { get; } = new("Closing Entries", false, false, true);
    /// <summary>"Adjusting Entries", case-insensitive, description only.</summary>
    public static TransactionPattern DefaultAdjusting { get; } = new("Adjusting Entries");

    /// <summary>True when the transaction is selected.</summary>
    public bool Matches(Transaction txn)
    {
        if (ClosingFlag == true && txn.IsClosing) return true;
        if (string.IsNullOrEmpty(Text)) return false;
        if (IsRegex)
        {
            try { return Regex.IsMatch(txn.Description, Text, CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1)); }
            catch (ArgumentException) { return false; }
            catch (RegexMatchTimeoutException) { return false; }
        }
        return txn.Description.Contains(Text, CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>How report amounts are converted to the report currency.</summary>
public enum ExchangeSource
{
    /// <summary>
    /// Average cost: net value over net quantity of the ledger up to the date (signed, trading accounts ignored).
    /// Zero-quantity splits that book realized gains or losses count towards the value, so a holding converts to
    /// its book value.
    /// </summary>
    AverageCost,
    /// <summary>Weighted average of all past transactions (absolute quantities; zero-quantity gain/loss splits are not exchanges and are skipped).</summary>
    WeightedAverage,
    /// <summary>Last price-database price on or before the date.</summary>
    PriceDbBefore,
    /// <summary>Price-database price nearest in time to the date.</summary>
    PriceDbNearest,
    /// <summary>Most recent price-database price.</summary>
    PriceDbLatest,
}

/// <summary>What happens to accounts below the depth limit.</summary>
public enum DepthLimitBehavior
{
    /// <summary>The account at the limit shows its recursive balance.</summary>
    Summarize,
    /// <summary>Deeper accounts are raised to the limit.</summary>
    Flatten,
    /// <summary>Deeper accounts are omitted.</summary>
    Truncate,
}

/// <summary>Which balance a parent account row shows.</summary>
public enum ParentBalanceMode
{
    /// <summary>The account's own balance.</summary>
    Immediate,
    /// <summary>The balance including all sub-accounts.</summary>
    Recursive,
    /// <summary>Nothing.</summary>
    Omit,
}

/// <summary>Whether closing entries are part of account-table balances.</summary>
public enum BalanceMode
{
    /// <summary>Closing entries removed.</summary>
    PreClosing,
    /// <summary>Closing entries included.</summary>
    PostClosing,
}

/// <summary>Step between dates of a series.</summary>
public enum StepSize
{
    /// <summary>One day.</summary>
    Day,
    /// <summary>One week.</summary>
    Week,
    /// <summary>Two weeks.</summary>
    TwoWeek,
    /// <summary>One month.</summary>
    Month,
    /// <summary>Three months.</summary>
    Quarter,
    /// <summary>Six months.</summary>
    HalfYear,
    /// <summary>One year.</summary>
    Year,
}

/// <summary>Date arithmetic for report series.</summary>
public static class Steps
{
    /// <summary><paramref name="date"/> moved by <paramref name="count"/> steps (month steps clamp to the month end).</summary>
    public static DateOnly Add(DateOnly date, StepSize step, int count = 1) => step switch
    {
        StepSize.Day => date.AddDays(count),
        StepSize.Week => date.AddDays(7 * count),
        StepSize.TwoWeek => date.AddDays(14 * count),
        StepSize.Month => date.AddMonths(count),
        StepSize.Quarter => date.AddMonths(3 * count),
        StepSize.HalfYear => date.AddMonths(6 * count),
        _ => date.AddYears(count),
    };

    /// <summary>
    /// Dates from <paramref name="from"/> to <paramref name="to"/> by step (each computed from the start date so month
    /// ends do not drift); the end date is appended when the last step does not land on it.
    /// </summary>
    public static List<DateOnly> DateList(DateOnly from, DateOnly to, StepSize step)
    {
        var list = new List<DateOnly>();
        for (int i = 0; i < 100_000; i++)
        {
            var d = Add(from, step, i);
            if (d > to) break;
            list.Add(d);
        }
        if (list.Count == 0 || list[^1] < to) list.Add(to);
        return list;
    }

    /// <summary>Approximate length of a step in days (used for averaging).</summary>
    public static Rational Days(StepSize step) => step switch
    {
        StepSize.Day => 1,
        StepSize.Week => 7,
        StepSize.TwoWeek => 14,
        StepSize.Month => new Rational(36525, 1200),
        StepSize.Quarter => new Rational(36525, 400),
        StepSize.HalfYear => new Rational(36525, 200),
        _ => new Rational(36525, 100),
    };
}
