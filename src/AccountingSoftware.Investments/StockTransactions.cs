using AccountingSoftware.Core;

namespace AccountingSoftware.Investments;

/// <summary>The kinds of stock transaction that <see cref="StockTransactions"/> can build.</summary>
public enum StockTransactionKind
{
    /// <summary>First purchase into an empty position.</summary>
    OpenBuy,
    /// <summary>First short sale from an empty position.</summary>
    OpenShort,
    /// <summary>Purchase adding to a long position.</summary>
    Buy,
    /// <summary>Sale from a long position.</summary>
    Sell,
    /// <summary>Cash dividend on a long position.</summary>
    Dividend,
    /// <summary>Return of capital paid in cash: reduces the cost basis, no units.</summary>
    ReturnOfCapital,
    /// <summary>Reclassification of an earlier dividend as return of capital.</summary>
    ReturnOfCapitalReclassification,
    /// <summary>Notional (non-cash) distribution treated as dividend: increases the cost basis.</summary>
    NotionalDistributionDividend,
    /// <summary>Notional (non-cash) distribution treated as capital gain: increases the cost basis.</summary>
    NotionalDistributionCapitalGain,
    /// <summary>Stock split: more units, same value.</summary>
    StockSplit,
    /// <summary>Reverse split: fewer units, same value.</summary>
    ReverseSplit,
    /// <summary>Short sale adding to a short position.</summary>
    ShortSell,
    /// <summary>Purchase covering a short position.</summary>
    BuyToCoverShort,
    /// <summary>Dividend paid to the lender of a short position.</summary>
    CompensatoryDividend,
    /// <summary>Return of capital paid on a short position.</summary>
    CompensatoryReturnOfCapital,
    /// <summary>Reclassification of a compensatory dividend as return of capital.</summary>
    CompensatoryReturnOfCapitalReclassification,
    /// <summary>Notional distribution (dividend) on a short position.</summary>
    CompensatoryNotionalDistributionDividend,
    /// <summary>Notional distribution (capital gain) on a short position.</summary>
    CompensatoryNotionalDistributionCapitalGain,
}

/// <summary>Sells (or covers) a given number of units out of a specific lot.</summary>
/// <param name="Lot">An open investment lot of the stock account.</param>
/// <param name="Shares">Units to take from the lot (positive).</param>
public sealed record LotSelection(Lot Lot, Rational Shares);

/// <summary>
/// Input of <see cref="StockTransactions.Create"/>. All values are non-negative magnitudes in the transaction
/// currency; the transaction kind decides which side each leg is posted on. Only
/// <see cref="CapitalGainsValue"/> may be negative (a loss).
/// </summary>
public sealed class StockTransactionRequest
{
    /// <summary>Kind of transaction.</summary>
    public required StockTransactionKind Kind { get; init; }
    /// <summary>The stock or fund account.</summary>
    public required Account StockAccount { get; init; }
    /// <summary>Posting date.</summary>
    public required DateOnly Date { get; init; }
    /// <summary>Description; null = a default text for the kind.</summary>
    public string? Description { get; init; }
    /// <summary>Transaction number.</summary>
    public string Num { get; init; } = "";
    /// <summary>Transaction notes.</summary>
    public string? Notes { get; init; }
    /// <summary>Transaction currency; null = the currency of the nearest ancestor account that is denominated in a currency, else the book default.</summary>
    public Commodity? Currency { get; init; }

    /// <summary>Units bought or sold. Not used for splits (see <see cref="NewShareBalance"/>) nor for kinds without units.</summary>
    public Rational Shares { get; init; }
    /// <summary>For stock splits and reverse splits: the share balance after the split.</summary>
    public Rational? NewShareBalance { get; init; }
    /// <summary>Value of the stock leg before fees (units x price, or the basis adjustment for value-only kinds).</summary>
    public Rational StockValue { get; init; }

    /// <summary>Cash / proceeds account.</summary>
    public Account? CashAccount { get; init; }
    /// <summary>Cash paid or received.</summary>
    public Rational CashValue { get; init; }
    /// <summary>Memo of the cash split.</summary>
    public string CashMemo { get; init; } = "";

    /// <summary>Expense account for fees; null with a non-zero <see cref="FeesValue"/> capitalises the fees into the stock leg (added to the cost of a purchase, deducted from the proceeds of a sale).</summary>
    public Account? FeesAccount { get; init; }
    /// <summary>Commission and fees.</summary>
    public Rational FeesValue { get; init; }

    /// <summary>Dividend income account.</summary>
    public Account? DividendAccount { get; init; }
    /// <summary>Dividend amount.</summary>
    public Rational DividendValue { get; init; }

    /// <summary>Capital gains account. For a sale it is also used for automatically computed gains.</summary>
    public Account? CapitalGainsAccount { get; init; }
    /// <summary>
    /// Realized gain entered by hand (negative = loss). For <see cref="StockTransactionKind.Sell"/> and
    /// <see cref="StockTransactionKind.BuyToCoverShort"/> leave it null to have the gain computed from the lots;
    /// when given, the gain is posted inside the transaction and the automatic computation is switched off for it.
    /// The zero-unit balancing split in the stock account is placed in the lot of the trade split (one per lot when
    /// the trade spans several lots, the gain divided in proportion to the units), so later sales from the same lot
    /// start from the correct remaining basis.
    /// </summary>
    public Rational? CapitalGainsValue { get; init; }

    /// <summary>For a sale or cover: the lots to take the units from (specific identification). Null = by the account's lot policy.</summary>
    public IReadOnlyList<LotSelection>? Lots { get; init; }
    /// <summary>Assign the stock splits to lots (and compute gains) after posting. Default true.</summary>
    public bool AssignLots { get; init; } = true;
    /// <summary>Add the implied share price to the price database (source "stock transaction"). Default true.</summary>
    public bool RecordPrice { get; init; } = true;
    /// <summary>For splits: an optional price per share after the split to record in the price database.</summary>
    public Rational? PricePerShare { get; init; }
    /// <summary>Remember the cash, fees, dividend and gains accounts on the stock account. Default true.</summary>
    public bool RememberAccounts { get; init; } = true;
    /// <summary>Skip the check that the kind is available for the share balance of the day.</summary>
    public bool SkipKindCheck { get; init; }
}

/// <summary>A validation message for a stock transaction request.</summary>
/// <param name="IsError">True for an error that prevents posting; false for a warning.</param>
/// <param name="Text">Message text.</param>
public sealed record StockTransactionMessage(bool IsError, string Text);

/// <summary>What <see cref="StockTransactions.Create"/> produced.</summary>
public sealed class StockTransactionResult
{
    /// <summary>The posted transaction.</summary>
    public required Transaction Transaction { get; init; }
    /// <summary>"Realized Gain/Loss" transactions generated for a sale or cover.</summary>
    public IReadOnlyList<Transaction> GainsTransactions { get; init; } = Array.Empty<Transaction>();
    /// <summary>Total realized gain (positive = gain): computed from the lots, or the hand-entered value.</summary>
    public Rational RealizedGain { get; init; }
    /// <summary>The price added to the price database, if any.</summary>
    public Price? Price { get; init; }
    /// <summary>Warnings from validation and from the follow-up steps (lot assignment, gains).</summary>
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}

/// <summary>The accounts last used with a stock account.</summary>
/// <param name="Cash">Cash / proceeds account.</param>
/// <param name="Fees">Fees account.</param>
/// <param name="Dividend">Dividend income account.</param>
/// <param name="CapitalGains">Capital gains account.</param>
public sealed record RememberedStockAccounts(Account? Cash, Account? Fees, Account? Dividend, Account? CapitalGains);

/// <summary>
/// Builds stock transactions: buy, sell, dividend, return of capital, notional distributions, splits and their
/// short-side mirrors, with commissions, lot assignment, capital gains and price recording.
/// </summary>
public sealed class StockTransactions
{
    private readonly Book _book;
    private readonly LotService _lots;

    /// <summary>Creates the builder for a book.</summary>
    public StockTransactions(Book book, LotService? lots = null)
    {
        _book = book ?? throw new ArgumentNullException(nameof(book));
        _lots = lots ?? new LotService(book);
    }

    /// <summary>The lot service used for assignment and gains.</summary>
    public LotService Lots => _lots;

    // amount sign, value sign, cash sign, dividend sign, capital-gain sign (+1 debit, -1 credit, 0 unused)
    private sealed record Spec(int Amt, int Val, int Cash, int Div, int Cg, bool Marker = false, bool IsSplit = false, bool CgInStock = false, string Action = "", string Text = "");

    private static readonly Dictionary<StockTransactionKind, Spec> Specs = new()
    {
        [StockTransactionKind.OpenBuy] = new(+1, +1, -1, 0, 0, Action: "Buy", Text: "Buy"),
        [StockTransactionKind.Buy] = new(+1, +1, -1, 0, 0, Action: "Buy", Text: "Buy"),
        [StockTransactionKind.Sell] = new(-1, -1, +1, 0, -1, CgInStock: true, Action: "Sell", Text: "Sell"),
        [StockTransactionKind.Dividend] = new(0, 0, +1, -1, 0, Marker: true, Action: "Div", Text: "Dividend"),
        [StockTransactionKind.ReturnOfCapital] = new(0, -1, +1, 0, 0, Action: "Dist", Text: "Return of capital"),
        [StockTransactionKind.ReturnOfCapitalReclassification] = new(0, -1, 0, +1, 0, Action: "Dist", Text: "Return of capital (reclassification)"),
        [StockTransactionKind.NotionalDistributionDividend] = new(0, +1, 0, -1, 0, Action: "Dist", Text: "Notional distribution (dividend)"),
        [StockTransactionKind.NotionalDistributionCapitalGain] = new(0, +1, 0, 0, -1, Action: "Dist", Text: "Notional distribution (capital gain)"),
        [StockTransactionKind.StockSplit] = new(+1, 0, +1, 0, -1, IsSplit: true, Action: "Split", Text: "Stock split"),
        [StockTransactionKind.ReverseSplit] = new(-1, 0, +1, 0, -1, IsSplit: true, Action: "Split", Text: "Reverse split"),
        [StockTransactionKind.OpenShort] = new(-1, -1, +1, 0, 0, Action: "Sell", Text: "Short sell"),
        [StockTransactionKind.ShortSell] = new(-1, -1, +1, 0, 0, Action: "Sell", Text: "Short sell"),
        [StockTransactionKind.BuyToCoverShort] = new(+1, +1, -1, 0, -1, CgInStock: true, Action: "Buy", Text: "Buy to cover short"),
        [StockTransactionKind.CompensatoryDividend] = new(0, 0, -1, +1, 0, Marker: true, Action: "Div", Text: "Compensatory dividend"),
        [StockTransactionKind.CompensatoryReturnOfCapital] = new(0, +1, -1, 0, 0, Action: "Dist", Text: "Compensatory return of capital"),
        [StockTransactionKind.CompensatoryReturnOfCapitalReclassification] = new(0, +1, 0, -1, 0, Action: "Dist", Text: "Compensatory return of capital (reclassification)"),
        [StockTransactionKind.CompensatoryNotionalDistributionDividend] = new(0, -1, 0, +1, 0, Action: "Dist", Text: "Compensatory notional distribution (dividend)"),
        [StockTransactionKind.CompensatoryNotionalDistributionCapitalGain] = new(0, -1, 0, 0, +1, Action: "Dist", Text: "Compensatory notional distribution (capital gain)"),
    };

    private static readonly StockTransactionKind[] FlatKinds = { StockTransactionKind.OpenBuy, StockTransactionKind.OpenShort };
    private static readonly StockTransactionKind[] LongKinds =
    {
        StockTransactionKind.Buy, StockTransactionKind.Sell, StockTransactionKind.Dividend, StockTransactionKind.ReturnOfCapital,
        StockTransactionKind.ReturnOfCapitalReclassification, StockTransactionKind.NotionalDistributionDividend,
        StockTransactionKind.NotionalDistributionCapitalGain, StockTransactionKind.StockSplit, StockTransactionKind.ReverseSplit,
    };
    private static readonly StockTransactionKind[] ShortKinds =
    {
        StockTransactionKind.ShortSell, StockTransactionKind.BuyToCoverShort, StockTransactionKind.CompensatoryDividend,
        StockTransactionKind.CompensatoryReturnOfCapital, StockTransactionKind.CompensatoryReturnOfCapitalReclassification,
        StockTransactionKind.CompensatoryNotionalDistributionDividend, StockTransactionKind.CompensatoryNotionalDistributionCapitalGain,
        StockTransactionKind.StockSplit, StockTransactionKind.ReverseSplit,
    };

    /// <summary>Display text of a kind ("Buy", "Return of capital", ...).</summary>
    public static string DisplayName(StockTransactionKind kind) => Specs[kind].Text;

    /// <summary>
    /// The kinds that make sense on a day, chosen by the account's share balance at the end of that day:
    /// zero = opening kinds, positive = long-side kinds, negative = short-side kinds.
    /// </summary>
    public IReadOnlyList<StockTransactionKind> AvailableKinds(Account stockAccount, DateOnly date)
    {
        ArgumentNullException.ThrowIfNull(stockAccount);
        var balance = stockAccount.GetBalanceAsOf(date);
        return balance.IsZero ? FlatKinds : balance.IsPositive ? LongKinds : ShortKinds;
    }

    /// <summary>The currency a stock transaction of this account is posted in: that of the nearest ancestor denominated in a currency, else the book default.</summary>
    public Commodity GetTransactionCurrency(Account stockAccount)
    {
        ArgumentNullException.ThrowIfNull(stockAccount);
        if (stockAccount.Commodity is { IsCurrency: true } own) return own;
        foreach (var a in stockAccount.Ancestors())
            if (!a.IsRoot && a.Commodity is { IsCurrency: true } c) return c;
        return _book.DefaultCurrency;
    }

    /// <summary>The cash, fees, dividend and gains accounts last used with a stock account.</summary>
    public RememberedStockAccounts GetRememberedAccounts(Account stockAccount)
    {
        Account? Find(string key) => Inv.GetAccountRef(stockAccount, key) is { } id && _book.FindAccount(id) is { IsDeleted: false } a ? a : null;
        return new RememberedStockAccounts(Find(InvestmentSlots.RememberedCashAccount), Find(InvestmentSlots.RememberedFeesAccount),
            Find(InvestmentSlots.RememberedDividendAccount), Find(InvestmentSlots.RememberedGainsAccount));
    }

    private static int Places(int scu)
    {
        int places = 0;
        for (long f = 1; f < scu && places < 9; f *= 10) places++;
        return places;
    }

    private sealed class Plan
    {
        public Spec Spec = null!;
        public Commodity Currency = null!;
        public Rational StockAmount, StockValue, Cash, Fees, Dividend, Gain;
        public bool FeesCapitalised, HasGain;
    }

    /// <summary>
    /// Checks a request without posting anything. Errors prevent posting; warnings do not (for example a date on or
    /// before the latest existing transaction of the account).
    /// </summary>
    public IReadOnlyList<StockTransactionMessage> Validate(StockTransactionRequest request) => Analyse(request, out _);

    private IReadOnlyList<StockTransactionMessage> Analyse(StockTransactionRequest r, out Plan plan)
    {
        ArgumentNullException.ThrowIfNull(r);
        var msgs = new List<StockTransactionMessage>();
        void Error(string text) => msgs.Add(new StockTransactionMessage(true, text));
        void Warn(string text) => msgs.Add(new StockTransactionMessage(false, text));

        plan = new Plan();
        var stock = r.StockAccount;
        if (stock is null || !ReferenceEquals(stock.Book, _book) || stock.IsDeleted || stock.IsRoot) { Error("A stock account of this book is required."); return msgs; }
        if (stock.Placeholder) Error($"The account {stock.FullName} does not allow transactions.");
        var spec = plan.Spec = Specs[r.Kind];
        var currency = plan.Currency = r.Currency ?? GetTransactionCurrency(stock);
        if (!_book.Commodities.IsRegistered(currency)) { Error("The transaction currency is not registered in this book."); return msgs; }
        if (currency.Equiv(stock.Commodity)) Error("The stock account must hold a security, not the transaction currency.");

        if (!r.SkipKindCheck && !AvailableKinds(stock, r.Date).Contains(r.Kind))
            Error($"'{spec.Text}' is not available for the share balance of {Inv.Iso(r.Date)}.");
        var last = stock.Splits.LastOrDefault();
        if (last is not null && r.Date <= last.Transaction.PostedDate)
            Warn($"The date is on or before the account's latest transaction ({Inv.Iso(last.Transaction.PostedDate)}); later transactions and lots may need to be reviewed.");

        foreach (var (value, name) in new[] { (r.Shares, "Shares"), (r.StockValue, "Stock value"), (r.CashValue, "Cash"), (r.FeesValue, "Fees"), (r.DividendValue, "Dividend") })
            if (value.IsNegative) Error($"{name} must not be negative.");
        if (msgs.Any(m => m.IsError)) return msgs;

        var scu = stock.Scu;
        // stock leg
        if (spec.IsSplit)
        {
            if (r.NewShareBalance is not { } target) Error("The share balance after the split is required.");
            else
            {
                var balance = stock.GetBalanceAsOf(r.Date);
                var delta = target.ConvertTo(scu, RoundingMode.HalfUp) - balance;
                if (balance.IsZero) Error("There are no shares to split.");
                else if (target.IsZero || target.Sign != balance.Sign) Error("A split cannot bring the share balance to zero or change its sign.");
                else if (delta.IsZero) Error("The new share balance equals the current one.");
                else if (r.Kind == StockTransactionKind.StockSplit && delta.Sign != balance.Sign) Error("A stock split must increase the number of shares; use a reverse split.");
                else if (r.Kind == StockTransactionKind.ReverseSplit && delta.Sign == balance.Sign) Error("A reverse split must reduce the number of shares; use a stock split.");
                plan.StockAmount = delta;
            }
        }
        else if (spec.Amt != 0)
        {
            if (!r.Shares.IsPositive) Error("The number of shares must be positive.");
            plan.StockAmount = (spec.Amt > 0 ? r.Shares : r.Shares.Negate()).ConvertTo(scu, RoundingMode.HalfUp);
            if (r.Shares.IsPositive && plan.StockAmount.IsZero) Error("The number of shares rounds to zero for this account.");
            // closing kinds cannot take the position through zero: that would silently open the opposite position
            if (!r.SkipKindCheck && r.Kind is StockTransactionKind.Sell or StockTransactionKind.BuyToCoverShort)
            {
                var held = stock.GetBalanceAsOf(r.Date).Abs();
                if (plan.StockAmount.Abs() > held)
                    Error(r.Kind == StockTransactionKind.Sell
                        ? $"Cannot sell more shares than are held on {Inv.Iso(r.Date)} ({held.ToDecimalString(Places(scu))})."
                        : $"Cannot buy back more shares than are sold short on {Inv.Iso(r.Date)} ({held.ToDecimalString(Places(scu))}).");
            }
        }
        else if (spec.Val != 0 && !r.StockValue.IsPositive) Error("The stock value must be positive.");
        if (spec.Val == 0 && !r.StockValue.IsZero) Error($"'{spec.Text}' has no stock value.");

        // fees
        var fees = currency.Round(r.FeesValue);
        plan.FeesCapitalised = !fees.IsZero && r.FeesAccount is null;
        if (plan.FeesCapitalised && spec.Val == 0) Error("A fees account is required for this kind of transaction.");
        plan.Fees = fees;
        plan.StockValue = currency.Round(spec.Val > 0 ? r.StockValue : spec.Val < 0 ? r.StockValue.Negate() : Rational.Zero);
        if (plan.FeesCapitalised) plan.StockValue += fees;

        // cash
        var cash = currency.Round(r.CashValue);
        if (!cash.IsZero && spec.Cash == 0) Error($"'{spec.Text}' has no cash leg.");
        if (!cash.IsZero && r.CashAccount is null) Error("A cash account is required.");
        plan.Cash = spec.Cash > 0 ? cash : cash.Negate();

        // dividend
        var dividend = currency.Round(r.DividendValue);
        if (spec.Div == 0 && !dividend.IsZero) Error($"'{spec.Text}' has no dividend leg.");
        if (spec.Div != 0)
        {
            if (!dividend.IsPositive) Error("The dividend amount must be positive.");
            if (r.DividendAccount is null) Error("A dividend account is required.");
        }
        plan.Dividend = spec.Div > 0 ? dividend : dividend.Negate();

        // capital gains
        if (r.CapitalGainsValue is { } gainInput)
        {
            if (spec.Cg == 0) Error($"'{spec.Text}' has no capital gains leg.");
            else
            {
                if (r.CapitalGainsAccount is null) Error("A capital gains account is required.");
                var g = currency.Round(gainInput);
                plan.Gain = spec.Cg > 0 ? g : g.Negate();
                plan.HasGain = !g.IsZero;
            }
        }
        else if (spec.Cg != 0 && !spec.CgInStock && !spec.IsSplit) Error("The capital gain amount is required.");

        foreach (var (account, what) in new[] { (r.CashAccount, "cash"), (r.FeesAccount, "fees"), (r.DividendAccount, "dividend"), (r.CapitalGainsAccount, "capital gains") })
        {
            if (account is null) continue;
            if (!ReferenceEquals(account.Book, _book) || account.IsDeleted) Error($"The {what} account is not in this book.");
            else if (account.Placeholder) Error($"The account {account.FullName} does not allow transactions.");
            else if (!currency.Equiv(account.Commodity)) Error($"The {what} account must be denominated in {currency.Mnemonic}.");
        }

        // lot selections
        if (r.Lots is { Count: > 0 } selections)
        {
            if (!spec.CgInStock) Error("Lots can only be chosen for a sale or a cover.");
            else
            {
                var total = Rational.Zero;
                foreach (var sel in selections)
                {
                    total += sel.Shares;
                    if (!sel.Shares.IsPositive) { Error("Each lot selection needs a positive number of shares."); continue; }
                    if (!LotService.IsInvestmentLot(sel.Lot) || sel.Lot.AccountId != stock.Id || _book.Lots.Find(sel.Lot.Id) is null) { Error($"Lot '{sel.Lot.Title}' does not belong to the stock account."); continue; }
                    var lotBalance = _lots.GetBalance(sel.Lot);
                    if (lotBalance.IsZero || lotBalance.Sign == spec.Amt) Error($"Lot '{sel.Lot.Title}' has no units to close.");
                    else if (lotBalance.Abs() < sel.Shares) Error($"Lot '{sel.Lot.Title}' holds only {lotBalance.Abs()} units.");
                }
                if (selections.Select(s => s.Lot.Id).Distinct().Count() != selections.Count) Error("A lot is selected more than once.");
                if (total != r.Shares) Error("The shares of the selected lots do not add up to the shares of the transaction.");
            }
        }

        // debits must equal credits
        var sum = plan.StockValue + plan.Cash + plan.Dividend;
        if (!plan.FeesCapitalised) sum += fees;
        if (plan.HasGain && !spec.CgInStock) sum += plan.Gain;
        if (!sum.IsZero && !msgs.Any(m => m.IsError))
            Error($"Total debits do not equal total credits (difference {sum.ToDecimalString(2)} {currency.Mnemonic}).");
        return msgs;
    }

    /// <summary>
    /// Validates and posts a stock transaction, then (unless switched off in the request) assigns its stock splits to
    /// lots, computes the capital gains of a sale, records the implied price and remembers the accounts used.
    /// </summary>
    /// <exception cref="AccountingException"><see cref="ErrorCode.InvalidArgument"/> with all validation errors when the request is invalid.</exception>
    public StockTransactionResult Create(StockTransactionRequest request)
    {
        var messages = Analyse(request, out var plan);
        var errors = messages.Where(m => m.IsError).Select(m => m.Text).ToList();
        if (errors.Count > 0) throw new AccountingException(ErrorCode.InvalidArgument, string.Join(" ", errors));
        var warnings = messages.Where(m => !m.IsError).Select(m => m.Text).ToList();

        var r = request;
        var spec = plan.Spec;
        var stock = r.StockAccount;
        var currency = plan.Currency;
        var tradeSplits = new List<Split>();
        var txn = _book.NewTransaction(currency, r.Date, r.Description ?? spec.Text);
        try
        {
            txn.Num = r.Num;
            if (r.Notes is not null) txn.Notes = r.Notes;
            if (spec.IsSplit)
            {
                var s = txn.AddSplit(stock, plan.StockAmount, Rational.Zero, "", spec.Action);
                s.IsStockSplit = true;
            }
            else if (spec.Amt != 0)
            {
                if (r.Lots is { Count: > 0 } selections)
                {
                    var remainingValue = plan.StockValue;
                    for (int i = 0; i < selections.Count; i++)
                    {
                        var sel = selections[i];
                        var amount = (spec.Amt > 0 ? sel.Shares : sel.Shares.Negate()).ConvertTo(stock.Scu, RoundingMode.HalfUp);
                        var value = i == selections.Count - 1 ? remainingValue : currency.Round(plan.StockValue * sel.Shares / r.Shares);
                        remainingValue -= value;
                        var s = txn.AddSplit(stock, amount, value, "", spec.Action);
                        s.LotId = sel.Lot.Id;
                        tradeSplits.Add(s);
                    }
                }
                else tradeSplits.Add(txn.AddSplit(stock, plan.StockAmount, plan.StockValue, "", spec.Action));
            }
            else
            {
                // value-only leg (basis adjustment) or dividend marker. A basis adjustment is spread over the lots
                // that are open on the day, in proportion to their units, so each lot's basis follows.
                var zero = new Rational(0, stock.Scu);
                var open = new List<(Lot Lot, Rational Units)>();
                if (r.AssignLots && !plan.StockValue.IsZero)
                    foreach (var lot in _lots.GetLots(stock))
                    {
                        var units = _lots.GetBalanceAsOf(lot, r.Date);
                        if (!units.IsZero && _lots.GetOpeningSplit(lot) is { } o && o.Transaction.Currency.Equiv(currency)) open.Add((lot, units.Abs()));
                    }
                if (open.Count == 0) txn.AddSplit(stock, zero, plan.StockValue, "", spec.Action);
                else
                {
                    var totalUnits = open.Aggregate(Rational.Zero, (a, x) => a + x.Units);
                    var remaining = plan.StockValue;
                    for (int i = 0; i < open.Count; i++)
                    {
                        var value = i == open.Count - 1 ? remaining : currency.Round(plan.StockValue * open[i].Units / totalUnits);
                        remaining -= value;
                        if (value.IsZero) continue;
                        txn.AddSplit(stock, zero, value, "", spec.Action).LotId = open[i].Lot.Id;
                    }
                }
            }

            if (!plan.Cash.IsZero) txn.AddSplit(r.CashAccount, plan.Cash, r.CashMemo);
            if (!plan.Fees.IsZero && !plan.FeesCapitalised)
            {
                var f = txn.AddSplit(r.FeesAccount, plan.Fees);
                f.Action = "Fee";
            }
            if (spec.Div != 0) txn.AddSplit(r.DividendAccount, plan.Dividend);
            if (plan.HasGain)
            {
                txn.AddSplit(r.CapitalGainsAccount, plan.Gain);
                if (spec.CgInStock) txn.AddSplit(stock, new Rational(0, stock.Scu), plan.Gain.Negate(), CapitalGainsService.GainsDescription);
            }
            txn.Commit();
        }
        catch { if (txn.IsEditing) txn.Rollback(); throw; }

        txn.Slots.Set(InvestmentSlots.StockTransactionKind, r.Kind.ToString());
        bool manualGain = spec.CgInStock && r.CapitalGainsValue is not null;
        if (manualGain) foreach (var s in tradeSplits) s.Slots.Set(InvestmentSlots.ManualGains, true);

        // lots and gains
        var gainsTxns = new List<Transaction>();
        var realized = manualGain ? plan.Gain.Negate() : Rational.Zero;
        if (r.AssignLots && tradeSplits.Count > 0)
        {
            try
            {
                foreach (var s in tradeSplits)
                {
                    if (s.LotId is not null) continue;
                    if (LotPolicies.Resolve(LotPolicies.Get(stock)).AssignsAutomatically) _lots.AssignSplit(s);
                    else if (!spec.CgInStock) _lots.AssignToLot(s, _lots.CreateLot(stock));
                    else warnings.Add("The lot policy is manual: choose the lots for this transaction.");
                }
                if (spec.CgInStock && !manualGain)
                    foreach (var s in txn.Splits.Where(x => ReferenceEquals(x.Account, stock) && x.LotId is not null && !x.Amount.IsZero).ToList())
                    {
                        var result = _lots.Gains.ComputeForSplit(s, r.CapitalGainsAccount);
                        if (result.Outcome == GainsOutcome.LotTooThin) warnings.Add("A lot holds fewer units than were sold; run the lot scrub.");
                        realized += result.Gain;
                        if (result.GainsTransaction is { } g && !gainsTxns.Contains(g)) gainsTxns.Add(g);
                    }
            }
            catch (AccountingException e) { warnings.Add("Lots or gains could not be completed: " + e.Message); }
        }
        if (manualGain && plan.HasGain)
        {
            // the hand-entered gain goes into the lot(s) of the trade, so the remaining basis of each lot is right
            try { _lots.SyncManualGains(txn, stock); }
            catch (AccountingException e) { warnings.Add("The hand-entered gain could not be placed in the lots: " + e.Message); }
        }

        // price
        Price? price = null;
        if (r.RecordPrice && stock.Commodity is { } security)
        {
            try
            {
                if (spec.IsSplit)
                {
                    if (r.PricePerShare is { IsPositive: true } p) price = _book.Prices.Add(security, currency, r.Date, PriceEditor.NormalizeValue(p, security, currency), PriceSource.StockSplit, "unknown");
                }
                else if (spec.Amt != 0 && r.Shares.IsPositive && r.StockValue.IsPositive)
                    price = _book.Prices.Add(security, currency, r.Date, PriceEditor.NormalizeValue(r.StockValue / r.Shares, security, currency), PriceSource.StockTransaction, "unknown");
            }
            catch (AccountingException e) { warnings.Add("The price could not be recorded: " + e.Message); }
        }

        if (r.RememberAccounts)
        {
            if (r.CashAccount is not null) stock.Slots.Set(InvestmentSlots.RememberedCashAccount, r.CashAccount.Id);
            if (r.FeesAccount is not null) stock.Slots.Set(InvestmentSlots.RememberedFeesAccount, r.FeesAccount.Id);
            if (r.DividendAccount is not null) stock.Slots.Set(InvestmentSlots.RememberedDividendAccount, r.DividendAccount.Id);
            if (r.CapitalGainsAccount is not null) stock.Slots.Set(InvestmentSlots.RememberedGainsAccount, r.CapitalGainsAccount.Id);
        }

        return new StockTransactionResult { Transaction = txn, GainsTransactions = gainsTxns, RealizedGain = realized, Price = price, Warnings = warnings };
    }

    // ------------------------------------------------------------------ convenience helpers

    private StockTransactionKind Pick(Account stock, DateOnly date, StockTransactionKind flat, StockTransactionKind longKind, StockTransactionKind shortKind)
    {
        var balance = stock.GetBalanceAsOf(date);
        return balance.IsZero ? flat : balance.IsPositive ? longKind : shortKind;
    }

    /// <summary>
    /// Buys shares for cash. The commission is paid from the cash account; without a <paramref name="feesAccount"/> it
    /// is capitalised into the cost of the shares. On a short position this is a buy to cover and gains are computed.
    /// </summary>
    public StockTransactionResult Buy(Account stock, Account cash, DateOnly date, Rational shares, Rational pricePerShare,
        Rational? commission = null, Account? feesAccount = null, string? description = null, Account? gainsAccount = null)
    {
        var currency = GetTransactionCurrency(stock);
        var gross = currency.Round(shares * pricePerShare);
        var fee = currency.Round(commission ?? Rational.Zero);
        return Create(new StockTransactionRequest
        {
            Kind = Pick(stock, date, StockTransactionKind.OpenBuy, StockTransactionKind.Buy, StockTransactionKind.BuyToCoverShort),
            StockAccount = stock, Date = date, Description = description, Shares = shares, StockValue = gross,
            CashAccount = cash, CashValue = gross + fee, FeesAccount = feesAccount, FeesValue = fee, CapitalGainsAccount = gainsAccount,
        });
    }

    /// <summary>
    /// Sells shares for cash. The commission reduces the cash received; without a <paramref name="feesAccount"/> it
    /// is deducted from the proceeds (and so from the gain). The gain is computed from the lots by the account's
    /// policy, or from <paramref name="lots"/> when given. On an empty or short position this is a short sale.
    /// </summary>
    public StockTransactionResult Sell(Account stock, Account cash, DateOnly date, Rational shares, Rational pricePerShare,
        Rational? commission = null, Account? feesAccount = null, Account? gainsAccount = null, IReadOnlyList<LotSelection>? lots = null, string? description = null)
    {
        var currency = GetTransactionCurrency(stock);
        var gross = currency.Round(shares * pricePerShare);
        var fee = currency.Round(commission ?? Rational.Zero);
        return Create(new StockTransactionRequest
        {
            Kind = Pick(stock, date, StockTransactionKind.OpenShort, StockTransactionKind.Sell, StockTransactionKind.ShortSell),
            StockAccount = stock, Date = date, Description = description, Shares = shares, StockValue = gross,
            CashAccount = cash, CashValue = gross - fee, FeesAccount = feesAccount, FeesValue = fee, CapitalGainsAccount = gainsAccount, Lots = lots,
        });
    }

    /// <summary>
    /// Records a stock split or reverse split by ratio: every <paramref name="oldShares"/> shares become
    /// <paramref name="newShares"/> (2 for 1 = <c>StockSplit(account, date, 2, 1)</c>).
    /// </summary>
    public StockTransactionResult StockSplit(Account stock, DateOnly date, Rational newShares, Rational oldShares, Rational? pricePerShare = null, string? description = null)
    {
        if (!newShares.IsPositive || !oldShares.IsPositive) throw new AccountingException(ErrorCode.InvalidArgument, "Split ratio terms must be positive.");
        var balance = stock.GetBalanceAsOf(date);
        var target = (balance * newShares / oldShares).ConvertTo(stock.Scu, RoundingMode.HalfUp);
        return StockSplitTo(stock, date, target, pricePerShare, description);
    }

    /// <summary>Records a stock split or reverse split by giving the share balance after the split.</summary>
    public StockTransactionResult StockSplitTo(Account stock, DateOnly date, Rational newShareBalance, Rational? pricePerShare = null, string? description = null)
    {
        var balance = stock.GetBalanceAsOf(date);
        bool reverse = newShareBalance.Abs() < balance.Abs();
        return Create(new StockTransactionRequest
        {
            Kind = reverse ? StockTransactionKind.ReverseSplit : StockTransactionKind.StockSplit,
            StockAccount = stock, Date = date, Description = description, NewShareBalance = newShareBalance, PricePerShare = pricePerShare,
        });
    }

    /// <summary>Records a cash dividend (a compensatory dividend on a short position), optionally with fees or tax withheld.</summary>
    /// <param name="stock">The stock account (gets a zero marker split so the income is linked to the security).</param>
    /// <param name="cash">Account receiving the net cash.</param>
    /// <param name="income">Dividend income account.</param>
    /// <param name="date">Posting date.</param>
    /// <param name="amount">Gross dividend.</param>
    /// <param name="fees">Fees or withholding deducted from the cash.</param>
    /// <param name="feesAccount">Expense account for <paramref name="fees"/>.</param>
    /// <param name="description">Description.</param>
    public StockTransactionResult Dividend(Account stock, Account cash, Account income, DateOnly date, Rational amount,
        Rational? fees = null, Account? feesAccount = null, string? description = null)
    {
        var fee = fees ?? Rational.Zero;
        bool isShort = stock.GetBalanceAsOf(date).IsNegative;
        return Create(new StockTransactionRequest
        {
            Kind = isShort ? StockTransactionKind.CompensatoryDividend : StockTransactionKind.Dividend,
            StockAccount = stock, Date = date, Description = description, DividendAccount = income, DividendValue = amount,
            CashAccount = cash, CashValue = isShort ? amount + fee : amount - fee, FeesAccount = feesAccount, FeesValue = fee, SkipKindCheck = true,
        });
    }

    /// <summary>Records a return of capital paid in cash: the cost basis of the position is reduced, no units change.</summary>
    public StockTransactionResult ReturnOfCapital(Account stock, Account cash, DateOnly date, Rational amount, string? description = null)
    {
        bool isShort = stock.GetBalanceAsOf(date).IsNegative;
        return Create(new StockTransactionRequest
        {
            Kind = isShort ? StockTransactionKind.CompensatoryReturnOfCapital : StockTransactionKind.ReturnOfCapital,
            StockAccount = stock, Date = date, Description = description, StockValue = amount, CashAccount = cash, CashValue = amount,
        });
    }

    /// <summary>
    /// Records a reinvested dividend in one transaction: dividend income is credited and the same value buys
    /// <paramref name="shares"/> new shares (optionally with fees taken from the dividend). The purchase is assigned
    /// to a lot like any other buy.
    /// </summary>
    public StockTransactionResult ReinvestDividend(Account stock, Account income, DateOnly date, Rational amount, Rational shares,
        Rational? fees = null, Account? feesAccount = null, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(stock);
        ArgumentNullException.ThrowIfNull(income);
        var currency = GetTransactionCurrency(stock);
        var gross = currency.Round(amount);
        var fee = currency.Round(fees ?? Rational.Zero);
        if (!gross.IsPositive || !shares.IsPositive || fee.IsNegative || fee >= gross)
            throw new AccountingException(ErrorCode.InvalidArgument, "A reinvested dividend needs a positive amount, positive shares and fees below the amount.");
        if (!fee.IsZero && feesAccount is null) throw new AccountingException(ErrorCode.InvalidArgument, "A fees account is required.");
        if (!currency.Equiv(income.Commodity) || (feesAccount is not null && !currency.Equiv(feesAccount.Commodity)))
            throw new AccountingException(ErrorCode.InvalidArgument, $"The income and fees accounts must be denominated in {currency.Mnemonic}.");
        var txn = _book.NewTransaction(currency, date, description ?? "Dividend reinvestment");
        Split buy;
        try
        {
            buy = txn.AddSplit(stock, shares, gross - fee, "", "Buy");
            if (!fee.IsZero) txn.AddSplit(feesAccount, fee).Action = "Fee";
            txn.AddSplit(income, gross.Negate());
            txn.Commit();
        }
        catch { if (txn.IsEditing) txn.Rollback(); throw; }
        txn.Slots.Set(InvestmentSlots.StockTransactionKind, "DividendReinvestment");
        var warnings = new List<string>();
        try
        {
            if (LotPolicies.Resolve(LotPolicies.Get(stock)).AssignsAutomatically) _lots.AssignSplit(buy);
            else _lots.AssignToLot(buy, _lots.CreateLot(stock));
        }
        catch (AccountingException e) { warnings.Add("The purchase could not be assigned to a lot: " + e.Message); }
        Price? price = null;
        if (stock.Commodity is { } security)
            price = _book.Prices.Add(security, currency, date, PriceEditor.NormalizeValue((gross - fee) / shares, security, currency), PriceSource.StockTransaction, "unknown");
        return new StockTransactionResult { Transaction = txn, Price = price, Warnings = warnings };
    }
}
