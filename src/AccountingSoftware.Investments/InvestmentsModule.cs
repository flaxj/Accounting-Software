using AccountingSoftware.Core;

namespace AccountingSoftware.Investments;

/// <summary>
/// Entry point of the Investments module: security lots, lot policies, capital gains, stock transactions,
/// portfolio valuation, price editing and quote sources.
/// <para>The module stores everything in kernel structures that already round-trip in the book file: lots are
/// kernel <see cref="Lot"/> entities with <see cref="Lot.OwnerKind"/> = <see cref="LotOwnerKind"/>, and all policy
/// data lives in slots (see <see cref="InvestmentSlots"/>). Call <see cref="Register"/> once at start-up.</para>
/// </summary>
public static class InvestmentsModule
{
    /// <summary>Module display name.</summary>
    public const string Name = "Investments";
    /// <summary>Prefix of every slot key, journal category and owner kind written by this module.</summary>
    public const string Key = "invest";
    /// <summary><see cref="Lot.OwnerKind"/> of the lots managed by this module.</summary>
    public const string LotOwnerKind = "invest.lot";

    private static readonly object Gate = new();
    private static bool _registered;

    /// <summary>
    /// Registers the module with the kernel (idempotent). The per-book initializer keeps recorded gains consistent
    /// with their source splits:
    /// <list type="bullet">
    /// <item>when a split that had a recorded realized gain disappears (its transaction was deleted or the split was
    /// removed in an edit), leaves its lot or changes account outside <see cref="LotService"/>, the now stale
    /// "Realized Gain/Loss" transaction is deleted;</item>
    /// <item>when a transaction is voided, the gains transactions of its splits are deleted; when it is un-voided
    /// they are computed again (into the same income account);</item>
    /// <item>the balancing split of a hand-entered gain leaves the lot together with its trade split.</item>
    /// </list>
    /// These clean-ups follow a change the user already made to the source and therefore use the kernel's journaled
    /// read-only override; everything else in the module honours <see cref="LotService.OverrideReadOnly"/>.
    /// </summary>
    public static void Register()
    {
        lock (Gate)
        {
            if (_registered) return;
            BookSerializer.RegisterModuleInitializer(Key, Attach);
            _registered = true;
        }
    }

    private static void Attach(Book book)
    {
        book.TransactionDeleted += (_, e) => CleanLots(book, e.AffectedLotIds);
        book.TransactionCommitted += (_, e) =>
        {
            if (e.Operation == TransactionOperation.Void) OnVoided(book, e.Transaction);
            else if (e.Operation == TransactionOperation.Unvoid) OnUnvoided(book, e.Transaction);
            if (e.Operation != TransactionOperation.Create) CleanLots(book, e.AffectedLotIds);
        };
    }

    /// <summary>
    /// Removes stale gains records from the given lots: generated gains transactions whose source split no longer
    /// exists, is in another lot (or none) or in another account, and balancing splits of hand-entered gains whose
    /// trade split left the lot. Never throws.
    /// </summary>
    private static void CleanLots(Book book, IReadOnlyCollection<Guid> lotIds)
    {
        if (lotIds.Count == 0) return;
        try
        {
            foreach (var lotId in lotIds.ToList())
            {
                if (book.Lots.Find(lotId) is not { } lot || lot.OwnerKind != LotOwnerKind) continue;
                foreach (var s in book.SplitsInLot(lotId).ToList())
                {
                    var t = s.Transaction;
                    if (t.IsDeleted || t.IsEditing || s.LotId != lotId) continue;
                    if (Inv.GainsSourceId(s) is { } sourceId)
                    {
                        var src = book.FindSplit(sourceId);
                        if (src is not null && src.Transaction.IsEditing) continue;
                        if (src is not null && src.LotId == lotId && ReferenceEquals(src.Account, s.Account)) continue;
                        try { DropGainsSplit(s, src, overrideReadOnly: true); }
                        catch (AccountingException) { /* vetoed by another module: leave it for the scrubber */ }
                    }
                    else if (Inv.ManualGainsFor(s) is { } pieceId)
                    {
                        var piece = book.FindSplit(pieceId);
                        if (piece is not null && piece.Transaction.IsEditing) continue;
                        if (piece is not null && piece.LotId == lotId && ReferenceEquals(piece.Account, s.Account)) continue;
                        try { s.SetLot(null); } catch (AccountingException) { }
                    }
                }
            }
        }
        catch (AccountingException) { /* event handlers must not throw */ }
        catch (InvalidOperationException) { }
    }

    /// <summary>
    /// Removes one gains-recording split: a generated two-split gains transaction is deleted; anything else (edited
    /// by the user, voided) only loses its link and its lot. The source's back link is cleared.
    /// Returns true when a transaction was deleted.
    /// </summary>
    internal static bool DropGainsSplit(Split gainsSplit, Split? source, bool overrideReadOnly)
    {
        var t = gainsSplit.Transaction;
        bool deleted = false;
        if (!t.IsDeleted)
        {
            if (t.Slots.Get<bool>(InvestmentSlots.GainsTransaction) && Inv.CoreSplits(t).Count == 2 && !t.IsVoided)
            {
                t.Delete(overrideReadOnly);
                deleted = true;
            }
            else
            {
                gainsSplit.Slots.Remove(InvestmentSlots.GainsSourceSplitId);
                if (gainsSplit.LotId is not null) gainsSplit.SetLot(null);
            }
        }
        if (source is not null && Inv.GainsSplitId(source) == gainsSplit.Id) source.Slots.Remove(InvestmentSlots.GainsSplitId);
        return deleted;
    }

    private static void OnVoided(Book book, Transaction txn)
    {
        try
        {
            foreach (var s in txn.Splits.ToList())
            {
                if (Inv.GainsSplitId(s) is not { } gid) continue;
                var gs = book.FindSplit(gid);
                if (gs is null || Inv.GainsSourceId(gs) != s.Id) { s.Slots.Remove(InvestmentSlots.GainsSplitId); continue; }
                if (gs.Transaction.IsEditing) continue;
                // remember where the gain was posted, for Unvoid
                var other = Inv.CoreSplits(gs.Transaction).FirstOrDefault(x => !ReferenceEquals(x, gs));
                if (other?.Account is { } income) s.Slots.Set(InvestmentSlots.VoidedGainsAccount, income.Id);
                try { DropGainsSplit(gs, s, overrideReadOnly: true); }
                catch (AccountingException) { /* vetoed: the scrubber removes it */ }
            }
        }
        catch (AccountingException) { }
        catch (InvalidOperationException) { }
    }

    private static void OnUnvoided(Book book, Transaction txn)
    {
        try
        {
            var lots = new LotService(book);
            foreach (var s in txn.Splits.ToList())
            {
                Account? income = Inv.GetSplitRef(s, InvestmentSlots.VoidedGainsAccount) is { } id ? book.FindAccount(id) : null;
                if (s.Slots.Contains(InvestmentSlots.VoidedGainsAccount)) s.Slots.Remove(InvestmentSlots.VoidedGainsAccount);
                if (s.Amount.IsZero || s.IsStockSplit || Inv.IsGainsSplit(s) || lots.GetLot(s) is null) continue;
                try { lots.Gains.ComputeForSplit(s, income is { IsDeleted: false } ? income : null); }
                catch (AccountingException) { /* locked period or vetoed: the scrubber reports it */ }
            }
        }
        catch (AccountingException) { }
        catch (InvalidOperationException) { }
    }
}

/// <summary>Slot keys written by the Investments module. Other modules may read them; only this module writes them.</summary>
public static class InvestmentSlots
{
    /// <summary>Account or book slot: lot policy name ("fifo", "lifo", "manual").</summary>
    public const string LotPolicy = "invest.lotPolicy";
    /// <summary>Account slot: next number used for default lot titles ("Lot N").</summary>
    public const string LotNextId = "invest.lotNextId";
    /// <summary>Account slot prefix: id of the gains account per currency; the currency unique name is appended.</summary>
    public const string GainsAccountPrefix = "invest.gainsAccount.";
    /// <summary>Split slot on a source split: id of the split (in the stock account) that records its realized gain.</summary>
    public const string GainsSplitId = "invest.gainsSplitId";
    /// <summary>Split slot on the recording split: id of the source split (the kernel's well-known name).</summary>
    public const string GainsSourceSplitId = WellKnownSlots.InvestmentsGainsSourceSplitId;
    /// <summary>Transaction slot: true on a generated "Realized Gain/Loss" transaction.</summary>
    public const string GainsTransaction = WellKnownSlots.InvestmentsGainsTransaction;
    /// <summary>Split slot: true when the realized gain of the split was entered by the user in the same transaction; automatic gains are then not computed for it.</summary>
    public const string ManualGains = WellKnownSlots.InvestmentsManualGains;
    /// <summary>Split slot on the zero-unit balancing split of a hand-entered gain (in the stock account, same transaction): id of the trade split whose gain it records. The split is a member of the trade split's lot, so the lot's remaining basis is correct.</summary>
    public const string ManualGainsFor = WellKnownSlots.InvestmentsManualGainsFor;
    /// <summary>Split slot on a voided split: id of the income account its deleted gains transaction was posted to (used when the transaction is un-voided).</summary>
    public const string VoidedGainsAccount = "invest.voidedGainsAccount";
    /// <summary>Split slot: ids of the other pieces of a split that was divided across lots.</summary>
    public const string LotSplitPeers = "invest.lotSplitPeers";
    /// <summary>Transaction slot: the <see cref="StockTransactionKind"/> name of a transaction created by <see cref="StockTransactions"/>.</summary>
    public const string StockTransactionKind = WellKnownSlots.InvestmentsStockTransactionKind;
    /// <summary>Account slot: remembered cash/proceeds account id for stock transactions.</summary>
    public const string RememberedCashAccount = "invest.stock.cashAccount";
    /// <summary>Account slot: remembered fees account id.</summary>
    public const string RememberedFeesAccount = "invest.stock.feesAccount";
    /// <summary>Account slot: remembered dividend account id.</summary>
    public const string RememberedDividendAccount = "invest.stock.dividendAccount";
    /// <summary>Account slot: remembered capital gains account id.</summary>
    public const string RememberedGainsAccount = "invest.stock.gainsAccount";
}

internal static class Inv
{
    /// <summary>Amount restated for later stock splits (forces the account's running values to be current).</summary>
    public static Rational Adj(Split s)
    {
        if (s.Account is { } a) _ = a.Splits;
        return s.AdjustedAmount;
    }

    /// <summary>
    /// Amounts of an account's splits restated only for the stock splits posted on or before <paramref name="date"/>
    /// (the kernel's <see cref="Split.AdjustedAmount"/> restates for all stock splits, also later ones). Only
    /// meaningful for splits posted on or before the date.
    /// </summary>
    public static Func<Split, Rational> AdjusterAsOf(Account account, DateOnly date)
    {
        var splits = account.Splits;
        bool later = false;
        foreach (var s in splits)
            if (s.IsStockSplit && s.Transaction.PostedDate > date) { later = true; break; }
        if (!later) return s => s.AdjustedAmount;
        int scu = account.Scu;
        var order = new List<Split>();
        var adjusted = new List<Rational>();
        var balance = new Rational(0, scu);
        foreach (var s in splits)
        {
            if (s.Transaction.PostedDate > date) continue;
            var amount = s.Amount;
            if (s.IsStockSplit)
            {
                var after = balance + amount;
                if (!balance.IsZero && !after.IsZero)
                {
                    var ratio = after / balance;
                    for (int k = 0; k < adjusted.Count; k++) adjusted[k] = (adjusted[k] * ratio).ConvertTo(scu, RoundingMode.HalfUp);
                }
            }
            order.Add(s);
            adjusted.Add(amount);
            balance += amount;
        }
        var map = new Dictionary<Split, Rational>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < order.Count; i++) map[order[i]] = adjusted[i];
        return s => map.TryGetValue(s, out var v) ? v : s.Amount;
    }

    public static bool IsManualGainsSplit(Split s) => s.Slots.Contains(InvestmentSlots.ManualGainsFor);

    public static Guid? ManualGainsFor(Split s) =>
        s.Slots.TryGet<Guid>(InvestmentSlots.ManualGainsFor, out var id) ? id : null;

    /// <summary>True for a split that records a realized gain in a lot: generated or hand-entered.</summary>
    public static bool RecordsGain(Split s) => IsGainsSplit(s) || IsManualGainsSplit(s);

    public static Guid? GetSplitRef(Split s, string key) =>
        s.Slots.TryGet<Guid>(key, out var id) ? id : null;

    public static bool IsGainsSplit(Split s) => s.Slots.Contains(InvestmentSlots.GainsSourceSplitId);

    public static Guid? GainsSourceId(Split s) =>
        s.Slots.TryGet<Guid>(InvestmentSlots.GainsSourceSplitId, out var id) ? id : null;

    public static Guid? GainsSplitId(Split s) =>
        s.Slots.TryGet<Guid>(InvestmentSlots.GainsSplitId, out var id) ? id : null;

    public static bool HasManualGains(Split s) => s.Slots.Get<bool>(InvestmentSlots.ManualGains);

    public static Guid? GetAccountRef(Account a, string key) =>
        a.Slots.TryGet<Guid>(key, out var id) ? id : null;

    /// <summary>The splits of a transaction without the balancing splits in Trading accounts.</summary>
    public static List<Split> CoreSplits(Transaction t) => t.Splits.Where(s => s.Account?.Type != AccountType.Trading).ToList();

    public static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
}
