using System.Globalization;
using AccountingSoftware.Core;

namespace AccountingSoftware.Investments;

/// <summary>What a lot scrub found or did.</summary>
public enum LotFindingKind
{
    /// <summary>A split could not be divided across lots because its transaction is read-only (or the edit was vetoed).</summary>
    SplitNotDivisible,
    /// <summary>A closed lot whose split values do not sum to zero.</summary>
    DoubleBalance,
    /// <summary>A lot whose splits belong to transactions in different currencies; gains are not computed.</summary>
    MixedCurrencyLot,
    /// <summary>A closing split is larger than what the lot holds.</summary>
    LotTooThin,
    /// <summary>A lot whose balance flipped sign; its closing splits were taken out and re-matched.</summary>
    OverfullLotReset,
    /// <summary>The lot contains splits whose gain was entered by hand; automatic gains were skipped.</summary>
    ManualGains,
    /// <summary>An empty lot was removed.</summary>
    EmptyLotRemoved,
    /// <summary>A gains transaction could not be created or updated.</summary>
    GainsFailed,
    /// <summary>Splits of the account are in no lot (manual policy, or they could not be assigned).</summary>
    UnassignedSplits,
}

/// <summary>One finding of a lot scrub.</summary>
/// <param name="Kind">What was found.</param>
/// <param name="Message">Human readable, culture-invariant text.</param>
/// <param name="AccountId">The account concerned.</param>
/// <param name="LotId">The lot concerned, if any.</param>
/// <param name="SplitId">The split concerned, if any.</param>
public sealed record LotFinding(LotFindingKind Kind, string Message, Guid? AccountId = null, Guid? LotId = null, Guid? SplitId = null);

/// <summary>Outcome of <see cref="LotService.ScrubLot"/> / <see cref="LotService.ScrubAccount"/>.</summary>
public sealed class LotScrubReport
{
    /// <summary>Problems and notable repairs.</summary>
    public List<LotFinding> Findings { get; } = new();
    /// <summary>Number of splits put into a lot.</summary>
    public int SplitsAssigned { get; internal set; }
    /// <summary>Number of splits that had to be divided to fit lots.</summary>
    public int SplitsDivided { get; internal set; }
    /// <summary>Number of lots opened.</summary>
    public int LotsCreated { get; internal set; }
    /// <summary>Number of splits taken out of an over-full lot.</summary>
    public int SplitsRemovedFromLots { get; internal set; }
    /// <summary>Number of sub-splits merged back together.</summary>
    public int SplitsMerged { get; internal set; }
    /// <summary>Number of gains transactions created, updated or deleted.</summary>
    public int GainsTransactionsChanged { get; internal set; }
    /// <summary>True when the scrub changed the book.</summary>
    public bool Changed => SplitsAssigned + SplitsDivided + LotsCreated + SplitsRemovedFromLots + SplitsMerged + GainsTransactionsChanged > 0
                           || Findings.Any(f => f.Kind == LotFindingKind.EmptyLotRemoved);
}

/// <summary>A read-only summary of a lot for lists and the lot viewer.</summary>
public sealed class LotInfo
{
    /// <summary>The lot.</summary>
    public required Lot Lot { get; init; }
    /// <summary>The lot's account.</summary>
    public required Account Account { get; init; }
    /// <summary>Member splits in standard order (including the zero-amount splits that record realized gains).</summary>
    public required IReadOnlyList<Split> Splits { get; init; }
    /// <summary>The split that opened the lot; null for an empty lot.</summary>
    public Split? OpeningSplit { get; init; }
    /// <summary>Posted date of the opening split.</summary>
    public DateOnly? OpenedOn { get; init; }
    /// <summary>Posted date of the last split, when the lot is closed.</summary>
    public DateOnly? ClosedOn { get; init; }
    /// <summary>Units still in the lot (restated for stock splits).</summary>
    public Rational Balance { get; init; }
    /// <summary>Units that entered the lot in the opening direction (restated for stock splits).</summary>
    public Rational OpenedAmount { get; init; }
    /// <summary>Cost basis of the units still in the lot: the sum of all member split values.</summary>
    public Rational RemainingBasis { get; init; }
    /// <summary>Sum of the realized gains recorded in this lot, generated and hand-entered (positive = gain).</summary>
    public Rational RealizedGain { get; init; }
    /// <summary>Currency of the opening transaction; null for an empty lot.</summary>
    public Commodity? Currency { get; init; }
    /// <summary>True when the lot has splits and its balance is zero.</summary>
    public bool IsClosed { get; init; }
}

/// <summary>
/// Security lots on top of the kernel <see cref="Lot"/> entity: creation, balances restated for stock splits,
/// assignment of splits by policy (FIFO, LIFO, manual), dividing a split across lots, and lot scrubbing.
/// <para>Only lots with <see cref="Lot.OwnerKind"/> = <see cref="InvestmentsModule.LotOwnerKind"/> are managed; lots of
/// other modules in the same book are never touched. The service is stateless apart from <see cref="OverrideReadOnly"/>;
/// create one per unit of work (inside <c>book.Execute</c>).</para>
/// </summary>
public sealed class LotService
{
    private readonly Book _book;
    private LotScrubReport? _report;

    /// <summary>Creates the service for a book.</summary>
    public LotService(Book book)
    {
        _book = book ?? throw new ArgumentNullException(nameof(book));
        Gains = new CapitalGainsService(book, this);
    }

    /// <summary>The book.</summary>
    public Book Book => _book;

    /// <summary>The capital gains service that shares this service's settings.</summary>
    public CapitalGainsService Gains { get; }

    /// <summary>
    /// When true, operations that must change ledger content (dividing or merging splits, creating gains transactions
    /// in a locked period) open their edits with the read-only override, which the kernel journals. Default false:
    /// such transactions are skipped and reported. The same switch governs deleting or changing an existing gains
    /// transaction that is read-only or in a locked period: without it the operation is refused
    /// (<see cref="ErrorCode.ReadOnly"/>) and the recorded gain stays as it was.
    /// <para>"Locked period" here is the kernel's read-only threshold (<c>Book.AutoReadOnlyDays</c>). The switch does
    /// not lift a veto of another module, such as the period lock of the Reconciliation module: a caller that wants
    /// to work in a closed accounting period wraps the call in <c>PeriodLock.Override(book, reason)</c>. Operations
    /// that delete recorded gains ask for such vetoes first (<see cref="Book.GetDeleteVetoes"/>) and refuse with
    /// <see cref="ErrorCode.Vetoed"/> before anything changes.</para>
    /// </summary>
    public bool OverrideReadOnly { get; set; }

    // ------------------------------------------------------------------ lots: basic operations

    /// <summary>True when the lot is managed by this module.</summary>
    public static bool IsInvestmentLot(Lot lot) => lot.OwnerKind == InvestmentsModule.LotOwnerKind;

    /// <summary>The investment lots of an account in creation order.</summary>
    public IReadOnlyList<Lot> GetLots(Account account, bool includeClosed = true)
    {
        ArgumentNullException.ThrowIfNull(account);
        var list = new List<Lot>();
        foreach (var l in _book.Lots)
            if (l.AccountId == account.Id && IsInvestmentLot(l) && (includeClosed || !IsClosed(l))) list.Add(l);
        return list;
    }

    /// <summary>The lot a split belongs to, when it is an investment lot.</summary>
    public Lot? GetLot(Split split) =>
        split.LotId is { } id && _book.Lots.Find(id) is { } lot && IsInvestmentLot(lot) ? lot : null;

    /// <summary>
    /// Creates an empty lot. Without a title the lot is named "Lot N", N taken from a per-account counter that is
    /// then incremented.
    /// </summary>
    public Lot CreateLot(Account account, string? title = null, string notes = "")
    {
        ArgumentNullException.ThrowIfNull(account);
        if (string.IsNullOrWhiteSpace(title))
        {
            long n = account.Slots.Get<long>(InvestmentSlots.LotNextId, 0);
            title = "Lot " + n.ToString(CultureInfo.InvariantCulture);
            account.Slots.Set(InvestmentSlots.LotNextId, n + 1);
        }
        var lot = _book.CreateLot(account, title, InvestmentsModule.LotOwnerKind);
        if (!string.IsNullOrEmpty(notes)) { lot.Notes = notes; _book.Lots.Update(lot); }
        if (_report is not null) _report.LotsCreated++;
        return lot;
    }

    /// <summary>Changes title and notes of a lot (null leaves a value unchanged).</summary>
    public void UpdateLot(Lot lot, string? title = null, string? notes = null)
    {
        RequireOwn(lot);
        if (title is not null) lot.Title = title;
        if (notes is not null) lot.Notes = notes;
        _book.Lots.Update(lot);
    }

    /// <summary>
    /// Deletes a lot: its splits are released (their recorded gains are deleted) and the lot is removed.
    /// </summary>
    /// <exception cref="AccountingException"><see cref="ErrorCode.ReadOnly"/> when a recorded gain is read-only or in a locked period and <see cref="OverrideReadOnly"/> is off; nothing is changed then.</exception>
    public void DeleteLot(Lot lot)
    {
        RequireOwn(lot);
        foreach (var s in GetSplits(lot))
            if (!Inv.RecordsGain(s)) Gains.EnsureRemovable(s);
        foreach (var s in GetSplits(lot).ToList())
        {
            if (Inv.RecordsGain(s)) continue;           // goes away with (or is released with) its source
            RemoveSplit(s);
        }
        foreach (var s in GetSplits(lot)) s.SetLot(null);   // leftovers (orphaned or user-edited gains splits)
        _book.Lots.Remove(lot.Id);
    }

    /// <summary>Member splits in standard order, including the zero-amount splits that record gains.</summary>
    public IReadOnlyList<Split> GetSplits(Lot lot) => lot.GetSplits(_book);

    /// <summary>
    /// Units in the lot: the sum of the members' amounts restated for later stock splits. (The kernel's
    /// <see cref="Lot.GetBalance"/> sums raw amounts and is therefore wrong after a stock split.)
    /// </summary>
    public Rational GetBalance(Lot lot) => Balance(GetSplits(lot), _book.FindAccount(lot.AccountId));

    private static Rational Balance(IReadOnlyList<Split> splits, Account? account)
    {
        var sum = new Rational(0, account?.Scu ?? 1);
        foreach (var s in splits)
            if (!s.IsStockSplit) sum += Inv.Adj(s);
        return sum;
    }

    /// <summary>
    /// Units in the lot at the end of a day, restated for the stock splits posted up to that day (not for later
    /// ones), so the figure matches the account balance and the market price of that day.
    /// </summary>
    public Rational GetBalanceAsOf(Lot lot, DateOnly date)
    {
        var account = _book.FindAccount(lot.AccountId);
        var sum = new Rational(0, account?.Scu ?? 1);
        if (account is null) return sum;
        var adjust = Inv.AdjusterAsOf(account, date);
        foreach (var s in GetSplits(lot))
            if (!s.IsStockSplit && s.Transaction.PostedDate <= date) sum += adjust(s);
        return sum;
    }

    /// <summary>Sum of the member split values: the cost basis of what is still in the lot (zero for a correctly closed lot).</summary>
    public Rational GetRemainingBasis(Lot lot)
    {
        var sum = Rational.Zero;
        foreach (var s in GetSplits(lot)) sum += s.Value;
        return sum;
    }

    /// <summary>True when the lot has splits and its balance is zero. An empty lot is open.</summary>
    public bool IsClosed(Lot lot)
    {
        var splits = GetSplits(lot);
        return splits.Count > 0 && Balance(splits, _book.FindAccount(lot.AccountId)).IsZero;
    }

    /// <summary>The split that opened the lot: the earliest member with a non-zero amount; null for an empty lot.</summary>
    public Split? GetOpeningSplit(Lot lot) => Opening(GetSplits(lot));

    private static Split? Opening(IReadOnlyList<Split> splits)
    {
        foreach (var s in splits)
            if (!s.Amount.IsZero && !s.IsStockSplit && !Inv.IsGainsSplit(s)) return s;
        return null;
    }

    /// <summary>Earliest member split by transaction order; null for an empty lot.</summary>
    public Split? GetEarliestSplit(Lot lot) => GetSplits(lot).FirstOrDefault();

    /// <summary>Latest member split by transaction order; null for an empty lot.</summary>
    public Split? GetLatestSplit(Lot lot) => GetSplits(lot).LastOrDefault();

    /// <summary>True when <paramref name="split"/> is the lot's opening split.</summary>
    public bool IsOpeningSplit(Lot lot, Split split) => ReferenceEquals(GetOpeningSplit(lot), split);

    /// <summary>
    /// Units and value in the lot just before <paramref name="split"/>: the members whose transaction sorts earlier,
    /// plus members of the same transaction that precede the split. A gains-recording split (generated, or the
    /// balancing split of a hand-entered gain) counts at the position of its source split, so the returned value is
    /// the remaining cost basis before the split.
    /// </summary>
    public (Rational Amount, Rational Value) GetBalanceBefore(Lot lot, Split split)
    {
        ArgumentNullException.ThrowIfNull(split);
        var account = _book.FindAccount(lot.AccountId);
        var amount = new Rational(0, account?.Scu ?? 1);
        var value = Rational.Zero;
        var targetSplits = split.Transaction.Splits;
        int targetIndex = IndexOf(targetSplits, split);
        foreach (var s in GetSplits(lot))
        {
            if (ReferenceEquals(s, split)) continue;
            var position = s;
            if ((Inv.GainsSourceId(s) ?? Inv.ManualGainsFor(s)) is { } srcId)
            {
                var src = _book.FindSplit(srcId);
                if (src is not null) position = src;
            }
            bool before;
            if (ReferenceEquals(position, split)) before = false;
            else if (ReferenceEquals(position.Transaction, split.Transaction)) before = IndexOf(targetSplits, position) < targetIndex;
            else before = Ordering.CompareTransactions(position.Transaction, split.Transaction) < 0;
            if (!before) continue;
            if (!s.IsStockSplit) amount += Inv.Adj(s);
            value += s.Value;
        }
        return (amount, value);
    }

    private static int IndexOf(IReadOnlyList<Split> list, Split s)
    {
        for (int i = 0; i < list.Count; i++) if (ReferenceEquals(list[i], s)) return i;
        return -1;
    }

    /// <summary>Builds a summary of a lot.</summary>
    public LotInfo Describe(Lot lot)
    {
        var account = _book.GetAccount(lot.AccountId);
        var splits = GetSplits(lot);
        var opening = Opening(splits);
        var balance = Balance(splits, account);
        var opened = new Rational(0, account.Scu);
        var basis = Rational.Zero;
        var realized = Rational.Zero;
        int sign = opening is null ? 0 : opening.Amount.Sign;
        foreach (var s in splits)
        {
            basis += s.Value;
            if (Inv.RecordsGain(s)) realized += s.Value;
            else if (!s.IsStockSplit && s.Amount.Sign == sign && sign != 0) opened += Inv.Adj(s);
        }
        bool closed = splits.Count > 0 && balance.IsZero;
        return new LotInfo
        {
            Lot = lot, Account = account, Splits = splits, OpeningSplit = opening,
            OpenedOn = opening?.Transaction.PostedDate,
            ClosedOn = closed ? splits[^1].Transaction.PostedDate : null,
            Balance = balance, OpenedAmount = opened, RemainingBasis = basis, RealizedGain = realized,
            Currency = opening?.Transaction.Currency, IsClosed = closed,
        };
    }

    /// <summary>Summaries of all investment lots of an account.</summary>
    public IReadOnlyList<LotInfo> DescribeLots(Account account, bool includeClosed = true) =>
        GetLots(account, includeClosed).Select(Describe).ToList();

    /// <summary>The splits of an account that could be in a lot but are in none (stock splits, zero amounts and gains splits excluded).</summary>
    public IReadOnlyList<Split> GetUnassignedSplits(Account account) =>
        account.Splits.Where(s => s.LotId is null && !s.IsStockSplit && !s.Amount.IsZero && !Inv.IsGainsSplit(s)).ToList();

    /// <summary>
    /// True when the account trades: its type is Stock, Mutual or Currency, or one of its splits belongs to a
    /// transaction in another currency than the account's commodity. Only such accounts get lots automatically.
    /// </summary>
    public bool AccountHasTrades(Account account)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (AccountTypeRules.IsPriced(account.Type)) return true;
        if (AccountTypeRules.IsApAr(account.Type)) return false;      // Business owns the lots of A/R and A/P accounts
        var commodity = account.Commodity;
        foreach (var s in account.Splits)
            if (!Inv.IsGainsSplit(s) && !s.Transaction.Currency.Equiv(commodity)) return true;
        return false;
    }

    // ------------------------------------------------------------------ membership

    /// <summary>
    /// Puts a split into a lot without any policy check (manual assignment). The split must be in the lot's account;
    /// a split that is in another lot is moved (its recorded gain is deleted); adding it twice is a no-op.
    /// </summary>
    public void AddSplit(Lot lot, Split split)
    {
        RequireOwn(lot);
        ArgumentNullException.ThrowIfNull(split);
        if (split.Account is null || split.Account.Id != lot.AccountId)
            throw new AccountingException(ErrorCode.InvalidArgument, "The split does not belong to the lot's account.");
        if (split.LotId == lot.Id) return;
        if (split.LotId is not null) RemoveSplit(split);
        split.SetLot(lot.Id);
        if (_report is not null) _report.SplitsAssigned++;
        AfterMembershipChange(split);
    }

    /// <summary>
    /// Takes a split out of its lot and deletes the gains transaction recorded for it (the balancing split of a
    /// hand-entered gain leaves the lot with it). Returns false when it was in no lot.
    /// </summary>
    /// <exception cref="AccountingException"><see cref="ErrorCode.ReadOnly"/> when its gains transaction is read-only or in a
    /// locked period and <see cref="OverrideReadOnly"/> is off; the split then stays in its lot and the gain stays recorded.</exception>
    public bool RemoveSplit(Split split)
    {
        ArgumentNullException.ThrowIfNull(split);
        if (split.LotId is null) return false;
        if (Inv.IsGainsSplit(split))
            throw new AccountingException(ErrorCode.InvalidState, "A gains-recording split is removed together with its source split.");
        Gains.RemoveGains(split);
        split.SetLot(null);
        AfterMembershipChange(split);
        return true;
    }

    private void AfterMembershipChange(Split split)
    {
        if (Inv.HasManualGains(split) && split.Account is { } account) SyncManualGains(split.Transaction, account);
    }

    /// <summary>
    /// Keeps the balancing splits of a hand-entered gain in step with the trade splits of their transaction: every
    /// trade piece flagged <see cref="InvestmentSlots.ManualGains"/> gets one zero-unit balancing split in the stock
    /// account, tagged <see cref="InvestmentSlots.ManualGainsFor"/> and placed in the piece's lot, so the lot's
    /// remaining basis is reduced by the cost of what was sold (not by the proceeds). When the pieces changed
    /// (the trade split was divided across lots or merged again) the entered gain is redistributed in proportion to
    /// the units, the remainder going to the last piece; the total never changes.
    /// </summary>
    /// <exception cref="AccountingException">The balancing splits must be divided or merged and the transaction is read-only (see <see cref="OverrideReadOnly"/>).</exception>
    internal void SyncManualGains(Transaction txn, Account account)
    {
        if (txn.IsDeleted || txn.IsEditing || txn.IsVoided) return;
        var pieces = txn.Splits.Where(s => ReferenceEquals(s.Account, account) && !s.Amount.IsZero && !s.IsStockSplit && Inv.HasManualGains(s)).ToList();
        if (pieces.Count == 0) return;
        var kind = txn.Slots.GetString(InvestmentSlots.StockTransactionKind);
        bool adopt = kind is nameof(StockTransactionKind.Sell) or nameof(StockTransactionKind.BuyToCoverShort);
        var balancing = txn.Splits.Where(s => ReferenceEquals(s.Account, account) && s.Amount.IsZero && !s.IsStockSplit && !Inv.IsGainsSplit(s)
                                              && (Inv.IsManualGainsSplit(s) || (adopt && !s.Value.IsZero))).ToList();
        if (balancing.Count == 0) return;

        // target: the entered gain spread over the pieces by units
        var total = balancing.Aggregate(Rational.Zero, (a, b) => a + b.Value);
        var units = pieces.Aggregate(Rational.Zero, (a, p) => a + p.Amount);
        var target = new List<(Split Piece, Rational Value)>();
        var remaining = total;
        for (int i = 0; i < pieces.Count; i++)
        {
            var value = i == pieces.Count - 1 || units.IsZero ? remaining : txn.Currency.Round(total * pieces[i].Amount / units);
            remaining -= value;
            if (!value.IsZero) target.Add((pieces[i], value));
        }

        Split? BalancingOf(Split piece) => balancing.FirstOrDefault(b => Inv.ManualGainsFor(b) == piece.Id);
        bool tagged = balancing.All(b => Inv.ManualGainsFor(b) is { } id && pieces.Any(p => p.Id == id))
                      && balancing.Select(b => Inv.ManualGainsFor(b)).Distinct().Count() == balancing.Count;
        bool oneToOne = tagged && balancing.Count == pieces.Count;                            // values are the user's: keep
        bool onTarget = tagged && balancing.Count == target.Count && target.All(t => BalancingOf(t.Piece) is { } b && b.Value == t.Value);
        if (!oneToOne && !onTarget)
        {
            if (pieces.Count == 1 && balancing.Count == 1)
                balancing[0].Slots.Set(InvestmentSlots.ManualGainsFor, pieces[0].Id);
            else
            {
                var assigned = new List<(Split Balancing, Split Piece)>();
                txn.Edit(t =>
                {
                    for (int i = 0; i < target.Count; i++)
                    {
                        Split b;
                        if (i < balancing.Count) { b = balancing[i]; b.Value = target[i].Value; }
                        else b = t.AddSplit(account, new Rational(0, account.Scu), target[i].Value, CapitalGainsService.GainsDescription);
                        b.LotId = GetLot(target[i].Piece)?.Id;
                        assigned.Add((b, target[i].Piece));
                    }
                    for (int i = target.Count; i < balancing.Count; i++) t.RemoveSplit(balancing[i]);
                }, OverrideReadOnly);
                foreach (var (b, piece) in assigned) b.Slots.Set(InvestmentSlots.ManualGainsFor, piece.Id);
                return;
            }
        }
        foreach (var b in balancing)
        {
            var piece = pieces.First(p => p.Id == Inv.ManualGainsFor(b));
            var lotId = GetLot(piece)?.Id;
            if (b.LotId != lotId) b.SetLot(lotId);
        }
    }

    // ------------------------------------------------------------------ policy helpers

    /// <summary>
    /// The open lot a split would close into: the lot is open, was opened by a split of the opposite sign, is not
    /// over-full, was opened in the same currency as the split's transaction, and has the earliest
    /// (<paramref name="latest"/> = false) or latest opening transaction. Null when there is none.
    /// </summary>
    public Lot? FindOpenLotFor(Split split, bool latest)
    {
        ArgumentNullException.ThrowIfNull(split);
        if (split.Account is not { } account || split.Amount.IsZero) return null;
        Lot? best = null;
        Split? bestOpening = null;
        foreach (var lot in GetLots(account))
        {
            var splits = GetSplits(lot);
            if (splits.Count == 0) continue;
            var opening = Opening(splits);
            if (opening is null) continue;
            var balance = Balance(splits, account);
            if (balance.IsZero) continue;
            int openingSign = opening.Amount.Sign;
            if (openingSign == split.Amount.Sign) continue;
            if (balance.Sign != openingSign) continue;
            if (!opening.Transaction.Currency.Equiv(split.Transaction.Currency)) continue;
            if (bestOpening is null) { best = lot; bestOpening = opening; continue; }
            int c = Ordering.CompareSplits(opening, bestOpening);
            if (latest ? c > 0 : c < 0) { best = lot; bestOpening = opening; }
        }
        return best;
    }

    /// <summary>
    /// The earliest split of the lot's account that is in no lot, is posted on or after the lot's latest split, uses
    /// the lot's currency, and has the sign opposite to the lot balance. Null when there is none.
    /// </summary>
    public Split? FindEarliestFreeSplitFor(Lot lot)
    {
        var account = _book.FindAccount(lot.AccountId);
        if (account is null) return null;
        var splits = GetSplits(lot);
        var opening = Opening(splits);
        if (opening is null) return null;
        var balance = Balance(splits, account);
        if (balance.IsZero) return null;
        var latest = splits.Where(s => !Inv.IsGainsSplit(s)).LastOrDefault() ?? opening;
        foreach (var s in account.Splits)
        {
            if (s.LotId is not null || s.IsStockSplit || s.Amount.IsZero || Inv.IsGainsSplit(s)) continue;
            if (s.Amount.Sign == balance.Sign) continue;
            if (s.Transaction.PostedDate < latest.Transaction.PostedDate) continue;
            if (!s.Transaction.Currency.Equiv(opening.Transaction.Currency)) continue;
            return s;
        }
        return null;
    }

    // ------------------------------------------------------------------ assignment

    /// <summary>
    /// Assigns one split to lots following the account's policy, opening a new lot when no open lot fits and dividing
    /// the split when it is larger than the lot it closes. Does nothing when the split already has a lot, records a
    /// gain, has a zero amount, is a stock split, the account does not trade, or the policy is manual.
    /// </summary>
    /// <returns>True when the split had to be divided.</returns>
    /// <exception cref="AccountingException"><see cref="ErrorCode.ReadOnly"/> when the split must be divided and its transaction is read-only (see <see cref="OverrideReadOnly"/>).</exception>
    public bool AssignSplit(Split split)
    {
        ArgumentNullException.ThrowIfNull(split);
        if (split.LotId is not null || split.Amount.IsZero || split.IsStockSplit || Inv.IsGainsSplit(split)) return false;
        if (split.Account is not { } account || !AccountHasTrades(account)) return false;
        var policy = LotPolicies.Resolve(LotPolicies.Get(account));
        if (!policy.AssignsAutomatically) return false;
        bool divided = false;
        Split? current = split;
        while (current is not null)
        {
            var lot = policy.GetLot(this, current) ?? CreateLot(account);
            var rest = AssignToLot(current, lot);
            if (ReferenceEquals(rest, current)) break;      // defensive: the policy returned a closed lot
            if (rest is not null) divided = true;
            current = rest;
        }
        return divided;
    }

    /// <summary>
    /// Puts a split into a specific lot, dividing it when it is larger than what the lot still holds.
    /// </summary>
    /// <returns>
    /// Null when the whole split was placed (or nothing had to be done: it already has a lot or its amount is zero);
    /// the split itself, untouched, when the lot is closed; otherwise the new split holding the remainder that did not fit.
    /// </returns>
    /// <exception cref="AccountingException">The split is in another account; or it must be divided and its transaction is read-only.</exception>
    public Split? AssignToLot(Split split, Lot lot)
    {
        ArgumentNullException.ThrowIfNull(split);
        RequireOwn(lot);
        if (split.Account is not { } account || account.Id != lot.AccountId)
            throw new AccountingException(ErrorCode.InvalidArgument, "The split does not belong to the lot's account.");
        if (split.LotId is not null || split.Amount.IsZero) return null;
        if (split.IsStockSplit || Inv.IsGainsSplit(split))
            throw new AccountingException(ErrorCode.InvalidArgument, "Stock-split and gains-recording splits are never placed in lots.");

        var members = GetSplits(lot);
        var balance = Balance(members, account);
        if (members.Count > 0 && balance.IsZero) return split;                 // closed
        var adjusted = Inv.Adj(split);
        if (members.Count == 0 || balance.Sign == adjusted.Sign || adjusted.Abs() <= balance.Abs())
        {
            split.SetLot(lot.Id);
            if (_report is not null) _report.SplitsAssigned++;
            AfterMembershipChange(split);
            return null;
        }

        // the split is larger than the lot: divide it
        var amount = split.Amount;
        var value = split.Value;
        if (adjusted != amount) balance = (balance * amount / adjusted).ConvertTo(account.Scu, RoundingMode.HalfUp);
        var amountA = balance.Negate().ConvertTo(account.Scu, RoundingMode.HalfUp);
        var amountB = amount - amountA;
        var valueA = (value * amountA / amount).ConvertTo(value.Denominator, RoundingMode.HalfUp);
        var valueB = value - valueA;
        Split? remainder = null;
        var state = split.ReconcileState;
        var reconciled = split.ReconciledDate;
        bool manual = Inv.HasManualGains(split);
        Gains.EnsureRemovable(split);                   // refuse before anything changes
        split.Transaction.Edit(t =>
        {
            split.Amount = amountA;
            split.Value = valueA;
            split.LotId = lot.Id;
            remainder = t.AddSplit(account, amountB, valueB, split.Memo, split.Action);
            if (state != ReconcileState.NotReconciled) remainder.SetReconcileState(state, reconciled);
        }, OverrideReadOnly);
        Gains.RemoveGains(split);                       // the recorded gain (if any) no longer matches
        LinkPeers(split, remainder!);
        if (manual) remainder!.Slots.Set(InvestmentSlots.ManualGains, true);
        if (_report is not null) { _report.SplitsAssigned++; _report.SplitsDivided++; }
        if (manual) SyncManualGains(split.Transaction, account);    // divide the hand-entered gain with the split
        return remainder;
    }

    private static List<Guid> Peers(Split s) => s.Slots.Get<List<Guid>>(InvestmentSlots.LotSplitPeers) ?? new List<Guid>();

    private static void LinkPeers(Split a, Split b)
    {
        var pa = Peers(a); if (!pa.Contains(b.Id)) { pa.Add(b.Id); a.Slots.Set(InvestmentSlots.LotSplitPeers, pa); }
        var pb = Peers(b); if (!pb.Contains(a.Id)) { pb.Add(a.Id); b.Slots.Set(InvestmentSlots.LotSplitPeers, pb); }
    }

    /// <summary>
    /// Assigns every unassigned split of an account to lots (see <see cref="AssignSplit"/>), in standard order.
    /// Splits that cannot be divided because their transaction is read-only are left alone.
    /// </summary>
    /// <returns>True when at least one split was assigned.</returns>
    public bool AssignLots(Account account)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (!AccountHasTrades(account)) return false;
        if (!LotPolicies.Resolve(LotPolicies.Get(account)).AssignsAutomatically) return false;
        bool any = false;
        var skip = new HashSet<Guid>();
        bool restart = true;
        while (restart)
        {
            restart = false;
            foreach (var s in account.Splits.ToList())
            {
                if (s.LotId is not null || s.IsStockSplit || s.Amount.IsZero || Inv.IsGainsSplit(s) || skip.Contains(s.Id)) continue;
                try
                {
                    bool divided = AssignSplit(s);
                    any = true;
                    if (divided) { restart = true; break; }
                }
                catch (AccountingException e) when (e.Code is ErrorCode.ReadOnly or ErrorCode.Vetoed)
                {
                    skip.Add(s.Id);
                    _report?.Findings.Add(new LotFinding(LotFindingKind.SplitNotDivisible,
                        $"Split of {Inv.Iso(s.Transaction.PostedDate)} '{s.Transaction.Description}' could not be divided across lots: {e.Message}", account.Id, null, s.Id));
                    restart = true;
                    break;
                }
            }
        }
        return any;
    }

    /// <summary>
    /// Fills an open lot: while it is open, the policy's next unassigned split of the opposite sign is put into it
    /// (divided when necessary). Does nothing for an empty lot or under the manual policy.
    /// </summary>
    public void FillLot(Lot lot)
    {
        RequireOwn(lot);
        var account = _book.FindAccount(lot.AccountId);
        if (account is null) return;
        var policy = LotPolicies.Resolve(LotPolicies.Get(account));
        if (!policy.AssignsAutomatically) return;
        var skip = new HashSet<Guid>();
        while (true)
        {
            var members = GetSplits(lot);
            if (members.Count == 0 || Balance(members, account).IsZero) return;
            var candidate = policy.GetSplit(this, lot);
            if (candidate is null || skip.Contains(candidate.Id)) return;
            try
            {
                var rest = AssignToLot(candidate, lot);
                if (ReferenceEquals(rest, candidate)) return;
            }
            catch (AccountingException e) when (e.Code is ErrorCode.ReadOnly or ErrorCode.Vetoed)
            {
                skip.Add(candidate.Id);
                _report?.Findings.Add(new LotFinding(LotFindingKind.SplitNotDivisible,
                    $"Split of {Inv.Iso(candidate.Transaction.PostedDate)} could not be divided to fill lot '{lot.Title}': {e.Message}", account.Id, lot.Id, candidate.Id));
                return;
            }
        }
    }

    // ------------------------------------------------------------------ scrubbing

    /// <summary>
    /// Merges the pieces of a divided split that ended up in the same lot again: within one transaction, splits of
    /// this lot that are peers are combined (amounts and values added, reconcile state reset to not reconciled); the
    /// gains transactions of the merged pieces are deleted.
    /// </summary>
    /// <returns>True when something was merged.</returns>
    public bool MergeSubSplits(Lot lot)
    {
        RequireOwn(lot);
        bool merged = false;
        bool again = true;
        while (again)
        {
            again = false;
            var members = GetSplits(lot).Where(s => !Inv.IsGainsSplit(s)).ToList();
            foreach (var a in members)
            {
                var peers = Peers(a);
                if (peers.Count == 0) continue;
                var b = members.FirstOrDefault(x => !ReferenceEquals(x, a) && ReferenceEquals(x.Transaction, a.Transaction) && peers.Contains(x.Id));
                if (b is null) continue;
                try
                {
                    // refuse before anything changes: a merge that cannot be completed must leave the recorded gains alone
                    Gains.EnsureRemovable(a);
                    Gains.EnsureRemovable(b);
                    if (a.Transaction.IsReadOnly && !OverrideReadOnly)
                        throw new AccountingException(ErrorCode.ReadOnly, $"Transaction is read-only: {a.Transaction.EffectiveReadOnlyReason}");
                    Gains.RemoveGains(a);
                    Gains.RemoveGains(b);
                    var bPeers = Peers(b);
                    a.Transaction.Edit(t =>
                    {
                        a.Amount = a.Amount + b.Amount;
                        a.Value = a.Value + b.Value;
                        a.SetReconcileState(ReconcileState.NotReconciled);
                        t.RemoveSplit(b);
                    }, OverrideReadOnly);
                    var ap = Peers(a);
                    ap.Remove(b.Id);
                    foreach (var id in bPeers) if (id != a.Id && !ap.Contains(id)) ap.Add(id);
                    if (ap.Count == 0) a.Slots.Remove(InvestmentSlots.LotSplitPeers); else a.Slots.Set(InvestmentSlots.LotSplitPeers, ap);
                    merged = true; again = true;
                    if (_report is not null) _report.SplitsMerged++;
                    AfterMembershipChange(a);
                }
                catch (AccountingException e) when (e.Code is ErrorCode.ReadOnly or ErrorCode.Vetoed)
                {
                    _report?.Findings.Add(new LotFinding(LotFindingKind.SplitNotDivisible, $"Sub-splits in lot '{lot.Title}' could not be merged: {e.Message}", lot.AccountId, lot.Id, a.Id));
                    return merged;
                }
                break;
            }
        }
        return merged;
    }

    /// <summary>
    /// Checks a closed lot: when all its splits share one currency their values must sum to zero. Returns the finding,
    /// or null when the lot is fine or still open.
    /// </summary>
    public LotFinding? CheckDoubleBalance(Lot lot)
    {
        var members = GetSplits(lot);
        if (members.Count == 0) return null;
        var account = _book.FindAccount(lot.AccountId);
        if (!Balance(members, account).IsZero) return null;
        var currency = members[0].Transaction.Currency;
        var sum = Rational.Zero;
        bool manual = false;
        foreach (var s in members)
        {
            if (!s.Transaction.Currency.Equiv(currency))
                return new LotFinding(LotFindingKind.MixedCurrencyLot, $"Lot '{lot.Title}' has splits in more than one currency; its value balance cannot be checked.", lot.AccountId, lot.Id);
            sum += s.Value;
            manual |= Inv.HasManualGains(s);
        }
        if (sum.IsZero) return null;
        if (manual)
            return new LotFinding(LotFindingKind.ManualGains, $"Lot '{lot.Title}' is closed with gains entered by hand; its values sum to {sum.ToDecimalString(DecimalPlaces(currency))} {currency.Mnemonic}.", lot.AccountId, lot.Id);
        return new LotFinding(LotFindingKind.DoubleBalance, $"Closed lot '{lot.Title}' is out of balance by {sum.ToDecimalString(DecimalPlaces(currency))} {currency.Mnemonic}.", lot.AccountId, lot.Id);
    }

    private static int DecimalPlaces(Commodity c)
    {
        int places = 0;
        for (long f = c.Fraction; f > 1; f /= 10) places++;
        return places;
    }

    /// <summary>
    /// Repairs one lot: merges sub-splits; when the lot is over-full (its balance has the opposite sign of its opening
    /// split) releases every non-opening split; fills the lot from unassigned splits; then computes the capital gains
    /// of its closing splits and checks that a closed lot's values sum to zero.
    /// </summary>
    /// <param name="lot">The lot.</param>
    /// <param name="gainsAccount">Account for realized gains; null = the stock account's stored (or default) gains account.</param>
    public LotScrubReport ScrubLot(Lot lot, Account? gainsAccount = null)
    {
        RequireOwn(lot);
        return WithReport(report => ScrubLotCore(lot, gainsAccount, report));
    }

    private bool ScrubLotCore(Lot lot, Account? gainsAccount, LotScrubReport report)
    {
        bool released = false;
        var account = _book.FindAccount(lot.AccountId);
        if (account is null) return false;
        MergeSubSplits(lot);
        var members = GetSplits(lot);
        var opening = Opening(members);
        var balance = Balance(members, account);
        if (opening is not null && !balance.IsZero)
        {
            if (balance.Sign != opening.Amount.Sign)
            {
                var release = members.Where(s => !ReferenceEquals(s, opening) && !s.Amount.IsZero).ToList();   // gains and basis-adjustment splits stay
                try
                {
                    foreach (var s in release) Gains.EnsureRemovable(s);
                    foreach (var s in release)
                    {
                        RemoveSplit(s);
                        report.SplitsRemovedFromLots++;
                        released = true;
                    }
                    report.Findings.Add(new LotFinding(LotFindingKind.OverfullLotReset, $"Lot '{lot.Title}' held more closing than opening units; its closing splits were released and matched again.", account.Id, lot.Id));
                }
                catch (AccountingException e) when (e.Code is ErrorCode.ReadOnly or ErrorCode.Vetoed)
                {
                    report.Findings.Add(new LotFinding(LotFindingKind.GainsFailed, $"Lot '{lot.Title}' holds more closing than opening units but could not be reset: {e.Message}", account.Id, lot.Id));
                }
            }
            FillLot(lot);
            MergeSubSplits(lot);
        }
        opening = GetOpeningSplit(lot);
        if (opening is not null && !opening.Transaction.Currency.Equiv(account.Commodity))
        {
            Gains.ComputeForLotCore(lot, gainsAccount, report);
            if (CheckDoubleBalance(lot) is { } finding) report.Findings.Add(finding);
        }
        return released;
    }

    /// <summary>
    /// Check and repair for an account's lots: assigns unassigned splits by policy, scrubs every lot
    /// (see <see cref="ScrubLot"/>), removes empty lots and reports splits that remain unassigned.
    /// Accounts that do not trade are skipped.
    /// </summary>
    /// <param name="account">The account.</param>
    /// <param name="includeDescendants">Also scrub all sub-accounts.</param>
    /// <param name="gainsAccount">Account for realized gains; null = each account's stored (or default) gains account.</param>
    public LotScrubReport ScrubAccount(Account account, bool includeDescendants = false, Account? gainsAccount = null)
    {
        ArgumentNullException.ThrowIfNull(account);
        return WithReport(report =>
        {
            var accounts = includeDescendants ? account.SelfAndDescendants().ToList() : new List<Account> { account };
            foreach (var a in accounts)
            {
                if (a.IsRoot || !AccountHasTrades(a)) continue;
                for (int pass = 0; pass < 3; pass++)
                {
                    AssignLots(a);
                    bool released = false;
                    foreach (var lot in GetLots(a)) released |= ScrubLotCore(lot, gainsAccount, report);
                    if (!released) break;
                }
                foreach (var lot in GetLots(a))
                {
                    if (GetSplits(lot).Count > 0) continue;
                    _book.Lots.Remove(lot.Id);
                    report.Findings.Add(new LotFinding(LotFindingKind.EmptyLotRemoved, $"Empty lot '{lot.Title}' was removed.", a.Id, lot.Id));
                }
                int free = GetUnassignedSplits(a).Count;
                if (free > 0)
                    report.Findings.Add(new LotFinding(LotFindingKind.UnassignedSplits, $"{free.ToString(CultureInfo.InvariantCulture)} split(s) of '{a.FullName}' are in no lot.", a.Id));
            }
            if (report.Changed)
                _book.Journal.RecordEvent("invest.lots.scrubbed",
                    $"Lot scrub of '{account.FullName}': {report.SplitsAssigned} assigned, {report.SplitsDivided} divided, {report.LotsCreated} lot(s) created, {report.GainsTransactionsChanged} gains transaction(s) changed.", account.Id);
        });
    }

    private LotScrubReport WithReport(Action<LotScrubReport> work)
    {
        var outer = _report;
        var report = outer ?? new LotScrubReport();
        _report = report;
        try { work(report); }
        finally { _report = outer; }
        return report;
    }

    internal LotScrubReport? CurrentReport => _report;

    private static void RequireOwn(Lot lot)
    {
        ArgumentNullException.ThrowIfNull(lot);
        if (!IsInvestmentLot(lot))
            throw new AccountingException(ErrorCode.InvalidArgument, $"Lot '{lot.Title}' is owned by '{lot.OwnerKind}', not by the Investments module.");
    }
}
