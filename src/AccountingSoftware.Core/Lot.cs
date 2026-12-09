namespace AccountingSoftware.Core;

/// <summary>
/// A lot: a named group of splits of one account that are tracked together until their amounts net to zero
/// (shares bought and later sold; an invoice and the payments applied to it). The kernel owns only the grouping:
/// membership is <see cref="Split.LotId"/>, and splits, balance and closed state are always computed from the
/// committed splits - a lot never caches split ids. Policies (FIFO assignment, capital gains, payment application,
/// splitting a split to fit a lot) belong to the Investments and Business modules, which share this type because
/// they may not reference each other.
/// <para>By convention Investments owns lots in Stock / Mutual accounts and Business owns lots in Receivable /
/// Payable accounts; <see cref="OwnerKind"/> says which module (and document kind) a lot belongs to.</para>
/// <para>Stored in <see cref="Book.Lots"/> (discriminator <see cref="WellKnownSlots.LotDiscriminator"/>). The kernel
/// removes the lots of a deleted account, clears <see cref="Split.LotId"/> when a split changes account, and reports
/// every lot touched by a commit or delete in <see cref="TransactionEventArgs.AffectedLotIds"/>.</para>
/// </summary>
public sealed class Lot : ModuleEntity
{
    /// <summary>The account all member splits belong to.</summary>
    public Guid AccountId { get; set; }
    /// <summary>Display title, e.g. "Lot 3" or "Invoice 000042".</summary>
    public string Title { get; set; } = "";
    /// <summary>Free-form notes.</summary>
    public string Notes { get; set; } = "";
    /// <summary>Module-prefixed kind of the owner, e.g. "invest.lot", "business.invoice", "business.payment".</summary>
    public string OwnerKind { get; set; } = "";
    /// <summary>Id of the owning module entity (invoice, customer...), if any.</summary>
    public Guid? OwnerId { get; set; }

    /// <summary>The committed member splits in standard order.</summary>
    public IReadOnlyList<Split> GetSplits(Book book) => book.FindAccount(AccountId)?.SplitsInLot(Id) ?? Array.Empty<Split>();

    /// <summary>Sum of the member splits' amounts (account commodity).</summary>
    public Rational GetBalance(Book book)
    {
        var account = book.FindAccount(AccountId);
        var sum = new Rational(0, account?.Scu ?? 1);
        foreach (var s in GetSplits(book)) sum += s.Amount;
        return sum;
    }

    /// <summary>
    /// Units in the lot restated for stock splits: the sum of the members' <see cref="Split.AdjustedAmount"/>, leaving
    /// out stock-split legs. Use this (not <see cref="GetBalance"/>) for security lots, where a stock split changes the
    /// number of units a later sale removes.
    /// </summary>
    public Rational GetAdjustedBalance(Book book)
    {
        var account = book.FindAccount(AccountId);
        var sum = new Rational(0, account?.Scu ?? 1);
        if (account is null) return sum;
        _ = account.Splits;                       // brings the running / adjusted figures up to date
        foreach (var s in account.SplitsInLot(Id))
            if (!s.IsStockSplit) sum += s.AdjustedAmount;
        return sum;
    }

    /// <summary>True when the lot has members and <see cref="GetAdjustedBalance"/> is zero.</summary>
    public bool IsClosedAdjusted(Book book) => GetSplits(book).Count > 0 && GetAdjustedBalance(book).IsZero;

    /// <summary>Sum of the member splits' values (each in its transaction's currency; meaningful when those agree).</summary>
    public Rational GetValueBalance(Book book)
    {
        var sum = Rational.Zero;
        foreach (var s in GetSplits(book)) sum += s.Value;
        return sum;
    }

    /// <summary>True when the lot has members and their amounts net to zero.</summary>
    public bool IsClosed(Book book)
    {
        var splits = GetSplits(book);
        return splits.Count > 0 && GetBalance(book).IsZero;
    }
}
