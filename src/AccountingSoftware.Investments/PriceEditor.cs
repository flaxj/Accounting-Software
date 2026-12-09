using System.Numerics;
using AccountingSoftware.Core;

namespace AccountingSoftware.Investments;

/// <summary>A price as entered in the price editor.</summary>
/// <param name="Commodity">The security or currency being priced.</param>
/// <param name="Currency">The currency the price is expressed in.</param>
/// <param name="Date">Calendar day of the price.</param>
/// <param name="Value">Units of <paramref name="Currency"/> per unit of <paramref name="Commodity"/>.</param>
/// <param name="Source">Origin; the editor default has the highest precedence.</param>
/// <param name="Type">"bid", "ask", "last", "nav" or "unknown".</param>
public sealed record PriceEntry(Commodity? Commodity, Commodity? Currency, DateOnly Date, Rational Value,
    PriceSource Source = PriceSource.EditDialog, string? Type = "last");

/// <summary>Outcome of saving a price.</summary>
public enum PriceSaveStatus
{
    /// <summary>The price was stored.</summary>
    Saved,
    /// <summary>A price for the same pair and day exists; call again with <c>replaceExisting: true</c> after asking the user.</summary>
    NeedsConfirmation,
    /// <summary>The entry is invalid (see <see cref="PriceSaveResult.Errors"/>).</summary>
    Invalid,
    /// <summary>The price database kept an existing same-day price from a preferred source.</summary>
    Rejected,
}

/// <summary>Result of <see cref="PriceEditor.Save"/> / <see cref="PriceEditor.Replace"/>.</summary>
/// <param name="Status">Outcome.</param>
/// <param name="Price">The stored price.</param>
/// <param name="Existing">The conflicting price for the same pair and day.</param>
/// <param name="Errors">Validation errors.</param>
public sealed record PriceSaveResult(PriceSaveStatus Status, Price? Price = null, Price? Existing = null, IReadOnlyList<string>? Errors = null);

/// <summary>The prices of one commodity, for the price list.</summary>
/// <param name="Commodity">The commodity.</param>
/// <param name="Prices">Its prices in every currency, newest first.</param>
public sealed record CommodityPrices(Commodity Commodity, IReadOnlyList<Price> Prices);

/// <summary>The commodities of one namespace that have prices.</summary>
/// <param name="Namespace">Namespace name.</param>
/// <param name="Commodities">Commodities with their prices.</param>
public sealed record NamespacePrices(string Namespace, IReadOnlyList<CommodityPrices> Commodities);

/// <summary>Whether a commodity can be deleted.</summary>
/// <param name="CanDelete">False when accounts (or other uses) still reference it.</param>
/// <param name="UsedByAccounts">Accounts denominated in the commodity.</param>
/// <param name="PriceCount">Prices that involve the commodity; they are deleted with it after confirmation.</param>
/// <param name="Message">Explanation for the user; null when the commodity is unused.</param>
public sealed record CommodityDeletionCheck(bool CanDelete, IReadOnlyList<Account> UsedByAccounts, int PriceCount, string? Message)
{
    /// <summary>True when prices exist and the user has to confirm that they are deleted too.</summary>
    public bool NeedsConfirmation => CanDelete && PriceCount > 0;
}

/// <summary>
/// The operations behind a price editor and price list: validated add, edit and delete with the "replace the
/// existing price?" confirmation, pruning of old prices, the price tree, and the commodity deletion rules.
/// </summary>
public sealed class PriceEditor
{
    private readonly Book _book;

    /// <summary>Creates the editor for a book.</summary>
    public PriceEditor(Book book) => _book = book ?? throw new ArgumentNullException(nameof(book));

    /// <summary>The price types a user may choose.</summary>
    public static IReadOnlyList<string> PriceTypes { get; } = new[] { "bid", "ask", "last", "nav", "unknown" };

    /// <summary>
    /// Brings a price to the stored precision: the reduced value is kept when its denominator does not exceed the
    /// pricing currency's fraction x 10000, otherwise it is rounded half-up to that denominator.
    /// </summary>
    public static Rational NormalizeValue(Rational value, Commodity commodity, Commodity currency)
    {
        ArgumentNullException.ThrowIfNull(currency);
        var reduced = value.Reduce();
        var max = new BigInteger(currency.Fraction) * 10000;
        return reduced.Denominator <= max ? reduced : value.ConvertTo(max, RoundingMode.HalfUp);
    }

    private DateTimeOffset Noon(DateOnly date) => _book.Clock.StartOfDay(date).AddHours(12);

    /// <summary>The stored price for a pair (either direction) on a calendar day; null when none.</summary>
    public Price? FindSameDay(Commodity commodity, Commodity currency, DateOnly date) =>
        _book.Prices.LookupDay(commodity, currency, Noon(date));

    /// <summary>Validates an entry: security, currency and a positive amount are required and the two must differ.</summary>
    public IReadOnlyList<string> Validate(PriceEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var errors = new List<string>();
        if (entry.Commodity is null) errors.Add("You must select a Security.");
        else if (!_book.Commodities.IsRegistered(entry.Commodity)) errors.Add("The security is not registered in this book.");
        if (entry.Currency is null) errors.Add("You must select a Currency.");
        else if (!_book.Commodities.IsRegistered(entry.Currency)) errors.Add("The currency is not registered in this book.");
        else if (!entry.Currency.IsCurrency) errors.Add("Prices must be expressed in a currency.");
        if (entry.Commodity is not null && entry.Currency is not null && entry.Commodity.Equiv(entry.Currency)) errors.Add("Security and currency must differ.");
        if (!entry.Value.IsPositive) errors.Add("You must enter a valid amount.");
        if (entry.Source is PriceSource.Temporary or PriceSource.Invalid) errors.Add("The price source is not valid.");
        return errors;
    }

    /// <summary>
    /// Adds a price. When a price for the same pair and day exists the call returns
    /// <see cref="PriceSaveStatus.NeedsConfirmation"/> unless <paramref name="replaceExisting"/> is true, in which case
    /// the existing price is replaced.
    /// </summary>
    public PriceSaveResult Save(PriceEntry entry, bool replaceExisting = false) => SaveCore(entry, null, replaceExisting);

    /// <summary>
    /// Edits a price: <paramref name="existing"/> is replaced by <paramref name="entry"/>. When the edit moves the price
    /// onto a day (or pair) that already has another price, confirmation is required as in <see cref="Save"/>.
    /// </summary>
    public PriceSaveResult Replace(Price existing, PriceEntry entry, bool replaceExisting = false)
    {
        ArgumentNullException.ThrowIfNull(existing);
        return SaveCore(entry, existing, replaceExisting);
    }

    private PriceSaveResult SaveCore(PriceEntry entry, Price? edited, bool replaceExisting)
    {
        var errors = Validate(entry);
        if (errors.Count > 0) return new PriceSaveResult(PriceSaveStatus.Invalid, Errors: errors);
        var commodity = entry.Commodity!;
        var currency = entry.Currency!;
        var clash = FindSameDay(commodity, currency, entry.Date);
        if (clash is not null && edited is not null && clash.Id == edited.Id) clash = null;
        if (clash is not null && !replaceExisting) return new PriceSaveResult(PriceSaveStatus.NeedsConfirmation, Existing: clash);
        if (edited is not null) _book.Prices.Remove(edited);
        if (clash is not null) _book.Prices.Remove(clash);
        var added = _book.Prices.Add(commodity, currency, entry.Date, NormalizeValue(entry.Value, commodity, currency), entry.Source, entry.Type);
        return added is null ? new PriceSaveResult(PriceSaveStatus.Rejected) : new PriceSaveResult(PriceSaveStatus.Saved, added);
    }

    /// <summary>Deletes one price.</summary>
    public bool Delete(Price price) => _book.Prices.Remove(price);

    /// <summary>Deletes several prices; returns how many were removed.</summary>
    public int Delete(IEnumerable<Price> prices)
    {
        ArgumentNullException.ThrowIfNull(prices);
        int n = 0;
        foreach (var p in prices.ToList()) if (_book.Prices.Remove(p)) n++;
        return n;
    }

    /// <summary>
    /// Removes old prices ("Remove Old" in the price list): prices of the given commodities dated before
    /// <paramref name="before"/> whose origin matches <paramref name="sources"/> are deleted, or thinned to the last
    /// price per week / month / quarter / fiscal period. The kernel journals the pruning.
    /// </summary>
    /// <param name="commodities">Commodities to prune; null = every commodity that has prices.</param>
    /// <param name="before">Cut-off day; prices on or after it are kept.</param>
    /// <param name="sources">Which origins may be removed.</param>
    /// <param name="keep">Thinning rule.</param>
    /// <param name="fiscalYearEnd">Fiscal year end (month and day); default 31 December.</param>
    /// <returns>Number of prices removed.</returns>
    public int RemoveOld(IEnumerable<Commodity>? commodities, DateOnly before, PriceRemoveSource sources, PriceRemoveKeep keep, DateOnly? fiscalYearEnd = null)
    {
        var list = (commodities ?? _book.Prices.All.Select(p => p.Commodity).Distinct()).ToList();
        return _book.Prices.RemoveOldPrices(list, _book.Clock.StartOfDay(before), sources, keep, fiscalYearEnd);
    }

    /// <summary>All stored prices grouped by namespace and commodity, sorted by name; prices newest first.</summary>
    public IReadOnlyList<NamespacePrices> GetPriceTree()
    {
        var result = new List<NamespacePrices>();
        foreach (var ns in _book.Prices.All.GroupBy(p => p.Commodity.Namespace).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var commodities = ns.GroupBy(p => p.Commodity)
                .OrderBy(g => g.Key.Mnemonic, StringComparer.Ordinal)
                .Select(g => new CommodityPrices(g.Key, g.OrderByDescending(p => p.Time).ThenBy(p => p.Id).ToList()))
                .ToList();
            result.Add(new NamespacePrices(ns.Key, commodities));
        }
        return result;
    }

    /// <summary>
    /// Checks whether a commodity may be deleted: one used by an account cannot be; one that only has prices can,
    /// after the user confirms that its prices are deleted with it.
    /// </summary>
    public CommodityDeletionCheck CheckDeleteCommodity(Commodity commodity)
    {
        ArgumentNullException.ThrowIfNull(commodity);
        var accounts = _book.Accounts.Where(a => ReferenceEquals(a.Commodity, commodity)).ToList();
        int prices = _book.Prices.All.Count(p => ReferenceEquals(p.Commodity, commodity) || ReferenceEquals(p.Currency, commodity));
        if (accounts.Count > 0)
            return new CommodityDeletionCheck(false, accounts, prices,
                "That commodity is currently used by at least one of your accounts. You may not delete it: " + string.Join(", ", accounts.Select(a => a.FullName)));
        if (ReferenceEquals(_book.DefaultCurrency, commodity))
            return new CommodityDeletionCheck(false, accounts, prices, "The book's default currency cannot be deleted.");
        if (_book.Transactions.Any(t => ReferenceEquals(t.Currency, commodity)))
            return new CommodityDeletionCheck(false, accounts, prices, "That commodity is the currency of at least one transaction. You may not delete it.");
        return new CommodityDeletionCheck(true, accounts, prices,
            prices > 0 ? "This commodity has price quotes. Are you sure you want to delete the selected commodity and its price quotes?" : null);
    }

    /// <summary>
    /// Deletes a commodity following <see cref="CheckDeleteCommodity"/>. Prices that involve it are removed only when
    /// <paramref name="deletePrices"/> is true (the user confirmed).
    /// </summary>
    /// <exception cref="AccountingException"><see cref="ErrorCode.InvalidState"/> when the commodity is in use, or has prices and <paramref name="deletePrices"/> is false.</exception>
    public void DeleteCommodity(Commodity commodity, bool deletePrices = false)
    {
        var check = CheckDeleteCommodity(commodity);
        if (!check.CanDelete) throw new AccountingException(ErrorCode.InvalidState, check.Message ?? "The commodity is in use.");
        if (check.PriceCount > 0)
        {
            if (!deletePrices) throw new AccountingException(ErrorCode.InvalidState, "The commodity has prices; confirm that they are deleted with it.");
            Delete(_book.Prices.All.Where(p => ReferenceEquals(p.Commodity, commodity) || ReferenceEquals(p.Currency, commodity)));
        }
        _book.Commodities.Remove(commodity);
    }
}
