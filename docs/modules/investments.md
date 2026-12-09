# Investments module

`AccountingSoftware.Investments` (namespace of the same name, references Core only): security lots, lot
policies, capital gains, stock transactions, portfolio valuation, price editing and quote sources.

Written for the engineer building the UI. Everything here is synchronous except quote fetching, and - like
the kernel - not thread-safe: call it inside `book.Execute(user, b => ...)` / `book.Read(...)`. The acting
user is taken from `book.CurrentUser`; the module never sets it.

## 1. Start-up and storage

```csharp
InvestmentsModule.Register();      // once, idempotent; the host and the tests call it
```

`Register()` installs a per-book initializer (module name `invest`) that keeps gains consistent: when a
split with a recorded gain disappears (its transaction is deleted, or the split is removed in an edit),
leaves its lot or account outside `LotService`, or its transaction is voided, the stale "Realized Gain/Loss"
transaction is deleted too; un-voiding computes it again (details in section 4).

The module has no entity collection of its own. It uses kernel structures that already round-trip:

| Data | Where |
|---|---|
| Lots | kernel `Lot` entities with `OwnerKind == InvestmentsModule.LotOwnerKind` (`"invest.lot"`); membership is `Split.LotId` |
| Lot policy | account slot / book slot `invest.lotPolicy` (`fifo`, `lifo`, `manual`) |
| Default lot numbering | account slot `invest.lotNextId` |
| Gains account per currency | account slot `invest.gainsAccount.<NAMESPACE::MNEMONIC>` |
| Gain links | split slots `invest.gainsSplitId` (source -> recording split) and `WellKnownSlots.InvestmentsGainsSourceSplitId` (recording split -> source); transaction slot `invest.gainsTxn` |
| Hand-entered gain marker | split slot `invest.manualGains` on the trade split; `invest.manualGainsFor` (id of the trade split) on its zero-unit balancing split |
| Gains account of a voided sale | split slot `invest.voidedGainsAccount` (used by Unvoid) |
| Pieces of a divided split | split slot `invest.lotSplitPeers` |
| Kind of a stock transaction | transaction slot `invest.kind` |
| Remembered accounts | account slots `invest.stock.cashAccount`, `.feesAccount`, `.dividendAccount`, `.gainsAccount` |

All keys are constants in `InvestmentSlots`. Lots of other modules (e.g. `business.invoice`) are never
listed or touched; passing one to `LotService` throws `InvalidArgument`.

Services are cheap, stateless objects; create them per unit of work:

```csharp
var lots      = new LotService(book);          // lots.Gains is the CapitalGainsService
var trades    = new StockTransactions(book, lots);
var portfolio = new PortfolioService(book);
var prices    = new PriceEditor(book);
```

## 2. Entering stock transactions

The usual path. Each helper validates, posts one transaction, assigns the stock split to lots, computes
gains for sales, records the implied price (`PriceSource.StockTransaction`, type `unknown`) and remembers
the accounts used.

```csharp
var buy  = trades.Buy(stock, bank, new DateOnly(2026, 1, 5), shares: 100, pricePerShare: 10.50m, commission: 9.95m);
var sell = trades.Sell(stock, bank, new DateOnly(2026, 3, 5), 40, 15, commission: 9.95m, feesAccount: fees, gainsAccount: capitalGains);
Rational gain = sell.RealizedGain;                       // from the lots, by the account's policy
IReadOnlyList<Transaction> gainsTxns = sell.GainsTransactions;

trades.Dividend(stock, bank, dividendIncome, date, 50);                       // zero marker split in the stock account
trades.ReinvestDividend(stock, dividendIncome, date, amount: 50, shares: 4.5m);
trades.ReturnOfCapital(stock, bank, date, 200);                              // reduces the basis of the open lots
trades.StockSplit(stock, date, newShares: 2, oldShares: 1);                  // 2 for 1; reverse split: (1, 10)
trades.StockSplitTo(stock, date, newShareBalance: 300);
```

* Commission: without a `feesAccount` it is capitalised - added to the cost of a purchase, deducted from the
  proceeds of a sale (and so from the gain). With a fees account it is expensed (split action `Fee`).
* `Buy` on a short position is a buy-to-cover; `Sell` on an empty or short position is a short sale.
* Transaction currency: the nearest ancestor of the stock account that is denominated in a currency, else
  the book default (`trades.GetTransactionCurrency(stock)`). Cash, fees, dividend and gains accounts must be
  in that currency.
* Specific identification: `trades.Sell(..., lots: new[] { new LotSelection(lotB, 60), new LotSelection(lotA, 30) })`
  posts one stock split per chosen lot.
* `result.Warnings` carries non-fatal notes (date on or before the latest transaction, manual policy, ...).
  `result.Price` is the price added to the price database (null if a better same-day price was kept).

### The full form (assistant-style UI)

```csharp
IReadOnlyList<StockTransactionKind> kinds = trades.AvailableKinds(stock, date);   // by share balance of the day
RememberedStockAccounts last = trades.GetRememberedAccounts(stock);              // pre-fill the pickers

var request = new StockTransactionRequest
{
    Kind = StockTransactionKind.Sell, StockAccount = stock, Date = date,
    Shares = 100, StockValue = 1500,                  // magnitudes, never negative
    CashAccount = bank, CashValue = 1490,
    FeesAccount = fees, FeesValue = 10,
    CapitalGainsAccount = capitalGains,               // CapitalGainsValue null = compute from lots
};
IReadOnlyList<StockTransactionMessage> messages = trades.Validate(request);      // IsError / Text
if (!messages.Any(m => m.IsError)) { var result = trades.Create(request); }
```

`Create` throws `AccountingException(InvalidArgument)` listing every error. Rules: total debits must equal
total credits; every leg that is used needs its account; the kind must be available for the day's share
balance (`SkipKindCheck` turns that off, e.g. when back-filling history).

Legs per kind (`+` debit, `-` credit, blank = not used):

| Kind | units | stock value | cash | dividend | capital gain |
|---|---|---|---|---|---|
| OpenBuy, Buy | + | + | - | | |
| Sell | - | - | + | | - (optional) |
| Dividend | marker | | + | - | |
| ReturnOfCapital | | - | + | | |
| ReturnOfCapitalReclassification | | - | | + | |
| NotionalDistributionDividend | | + | | - | |
| NotionalDistributionCapitalGain | | + | | | - |
| StockSplit / ReverseSplit | +/- (`NewShareBalance`) | | + (cash in lieu) | | - |
| OpenShort, ShortSell | - | - | + | | |
| BuyToCoverShort | + | + | - | | - (optional) |
| CompensatoryDividend | marker | | - | + | |
| CompensatoryReturnOfCapital | | + | - | | |
| CompensatoryReturnOfCapitalReclassification | | + | | - | |
| CompensatoryNotionalDistributionDividend | | - | | + | |
| CompensatoryNotionalDistributionCapitalGain | | - | | | + |

Fees are always a debit. `StockTransactions.DisplayName(kind)` gives the label.

Hand-entered gain: set `CapitalGainsValue` on a Sell / BuyToCoverShort. The gain is posted inside the
transaction (gain account credit plus a zero-unit balancing split in the stock account), the stock split is
flagged `invest.manualGains` and the automatic computation skips it. The balancing split is a member of the
trade split's lot (tagged `invest.manualGainsFor`), exactly like a generated gains split, so the lot's
remaining basis - and every later automatic gain from that lot - is right. When the sale spans several lots
there is one balancing split per lot and the entered gain is divided in proportion to the units (remainder to
the last piece; the total never changes), so enter the gain per lot (`Lots = ...`, one transaction per lot)
when the per-lot figures matter. The balancing splits follow their trade split through `AddSplit`,
`RemoveSplit`, dividing and merging. Recognise them with `lots.Gains.IsManualGainsSplit(split)` /
`GetManualGainsSource(split)`; `GetRecordedGain(tradeSplit)` returns the hand-entered gain. If the entered
gain differs from what the lot implies, the difference surfaces when the lot closes (`ManualGains` finding,
"recorded differs from computed" warning in the lots report). Prefer leaving it null.

Value-only kinds (return of capital, notional distributions) are spread over the lots open on that day in
proportion to their units, as zero-unit splits inside those lots, so each lot's basis - and every later
gain - follows automatically.

## 3. Lots

```csharp
IReadOnlyList<LotInfo> infos = lots.DescribeLots(stock, includeClosed: true);
// LotInfo: Lot (Title, Notes), OpenedOn, ClosedOn, Balance, OpenedAmount, RemainingBasis, RealizedGain,
//          Currency, IsClosed, Splits, OpeningSplit
IReadOnlyList<Split> free = lots.GetUnassignedSplits(stock);

Lot lot = lots.CreateLot(stock);                 // titled "Lot N" from a per-account counter
lots.UpdateLot(lot, title: "2026 purchase", notes: "...");
lots.AddSplit(lot, split);                       // manual assignment, no policy check; moves it out of another lot
lots.RemoveSplit(split);                         // also deletes the gain recorded for it
lots.DeleteLot(lot);                             // releases all members, deletes their gains
```

**Selling through zero is refused.** `StockTransactions.Validate` / `Record` report an error when a `Sell` takes more
shares than are held on the transaction date ("Cannot sell more shares than are held on ...") and when a
`BuyToCoverShort` buys back more than is sold short; before, the rest silently opened the opposite position.
`SkipKindCheck` (history entry) still allows it.

**`OverrideReadOnly` is the kernel's read-only threshold, not the period lock.** Module vetoes (the Reconciliation
period lock, the Business posted-document veto) are not lifted by it. `DeleteLot` and `RemoveSplit` ask
`Book.GetDeleteVetoes` for every gains transaction first and fail with `ErrorCode.Vetoed` before anything is
changed, so a lot is never left half released. To work in a locked period wrap the call in
`PeriodLock.Override(book, reason)`.

**Read-only is never bypassed.** `lots.OverrideReadOnly` (default false) governs every ledger change the
service makes: dividing or merging splits, and creating, changing or deleting a "Realized Gain/Loss"
transaction that is read-only or in a locked period. Without it `RemoveSplit`, `DeleteLot`, `AddSplit` (when
moving), `AssignToLot`, `ComputeForSplit` and `RemoveGains` throw `ErrorCode.ReadOnly` *before* changing
anything (the split stays in its lot, the gain stays recorded); the scrub reports `GainsFailed` /
`SplitNotDivisible` instead and leaves the recorded gains alone. Offer the user "repeat with override" and
set the property; the kernel journals the override. Only the automatic clean-up after the user deleted,
voided or re-homed the source itself (section 1 / 4) always uses the override.

Always use `lots.GetBalance(lot)` / `lots.IsClosed(lot)` rather than the kernel's `lot.GetBalance(book)`:
the module's balance is restated for stock splits (a lot bought as 100 shares shows 200 after a 2-for-1
split, with unchanged basis). Stock-split splits are never members of a lot. `GetRemainingBasis(lot)` is the
sum of the member values; `GetBalanceBefore(lot, split)` gives units and remaining basis just before a split.
`GetBalanceAsOf(lot, date)` is restated only for the stock splits up to `date` (100 before the split day, 200
after), so it matches `account.GetBalanceAsOf(date)` and the market price of that day.
Modules that cannot reference Investments read the same restated figure through the kernel's
`lot.GetAdjustedBalance(book)` / `lot.IsClosedAdjusted(book)`.

### Policies

```csharp
LotPolicies.Set(stock, LotPolicyKind.Lifo);            // per account; null clears
LotPolicies.SetBookDefault(book, LotPolicyKind.Fifo);
LotPolicyKind effective = LotPolicies.Get(stock);      // own -> ancestors -> book default -> FIFO
foreach (ILotPolicy p in LotPolicies.All) { /* p.Name, p.DisplayName for a picker */ }
```

* **FIFO / LIFO**: a closing split goes to the open lot opened earliest / latest (same sign rules and same
  transaction currency as the lot's opening); a split that opens goes to a new lot.
* **Manual**: nothing is matched automatically; the user assigns with `AssignToLot` / `AddSplit`, or picks
  lots when selling. Purchases entered through `StockTransactions` still open a lot each.

Changing the policy never re-assigns existing splits.

### Assignment

```csharp
bool divided = lots.AssignSplit(split);          // by policy; opens lots, divides the split if needed
Split? rest  = lots.AssignToLot(split, lot);     // null = placed; the split itself = lot is closed;
                                                 // another split = the remainder that did not fit
lots.AssignLots(stock);                          // every unassigned split of the account
lots.FillLot(lot);                               // pull later unassigned closing splits into an open lot
```

A sale larger than the lot it closes is **divided**: the original split keeps the part that closes the lot,
a new split in the same transaction (same memo, action, reconcile state) carries the rest. This is an
ordinary transaction edit: it clears the approval and is refused for read-only transactions unless
`lots.OverrideReadOnly = true` (the kernel journals the override). Plain assignment is a metadata edit and
works on read-only transactions.

### Check and repair

```csharp
LotScrubReport report = lots.ScrubAccount(stock, includeDescendants: false, gainsAccount: capitalGains);
// report.Changed, SplitsAssigned, SplitsDivided, LotsCreated, SplitsMerged, SplitsRemovedFromLots,
// GainsTransactionsChanged, Findings (Kind, Message, AccountId, LotId, SplitId)
```

Assigns unassigned splits, merges sub-splits that ended up in one lot again, resets over-full lots, fills
open lots, computes all gains, removes empty lots and reports what it could not fix
(`LotFindingKind`: `SplitNotDivisible`, `DoubleBalance`, `MixedCurrencyLot`, `LotTooThin`,
`OverfullLotReset`, `ManualGains`, `EmptyLotRemoved`, `GainsFailed`, `UnassignedSplits`). It is idempotent;
a second run reports `Changed == false`. A scrub that changed something writes one journal event
`invest.lots.scrubbed`. `ScrubLot(lot)` does the same for one lot.

## 4. Capital gains

```csharp
GainsResult r = lots.Gains.ComputeForSplit(sellSplit, gainsAccount: null);   // Outcome, Gain, GainsTransaction
lots.Gains.ComputeForLot(lot);
Rational recorded = lots.Gains.GetRecordedGain(sellSplit);                   // pure read
Rational? preview = lots.Gains.CalculateGain(sellSplit);                     // pure, null when not applicable
Rational whatIf   = lots.Gains.WhatIfGain(unassignedSplit, lot);             // 0 when it cannot be computed
lots.Gains.SetGainsAccount(stock, capitalGains);                             // per stock account and currency
```

Gain of a closing split = its share of the lot's remaining basis minus the split value, rounded half-up to
the currency fraction (for a sale from a long lot: proceeds minus cost; positive = gain). It is recorded as
a separate transaction "Realized Gain/Loss" dated like the sale:

* a split in the stock account with **zero units** and value `+gain`, member of the same lot - so the values
  of a closed lot sum to exactly zero (rounding residue lands in the last sale);
* a split of `-gain` in the gains account: the one passed in (if in the right currency), else the stored
  account, else a top-level Income account `Orphaned Gains-<CUR>` created on demand.

Register UIs should recognise these splits with `lots.Gains.IsGainsSplit(split)` /
`IsGainsTransaction(txn)` and show the source via `GetSourceSplit`. The computation is idempotent
(`GainsOutcome.Unchanged`), updates the transaction after the sale was edited, deletes it when the gain
becomes zero, and leaves it alone (`UserEdited`) once the user changed it to anything but two splits.
No gain exists when the transaction currency equals the account commodity or differs from the lot's
opening currency. Gains are **not** recomputed automatically when a transaction is edited: call
`ComputeForSplit` or the scrub afterwards. What the module does automatically (per-book initializer):

* the source split is deleted (transaction deleted, or split removed in an edit): its gains transaction is
  deleted;
* the source split leaves its lot or changes account outside `LotService` (the kernel clears `LotId` on an
  account change; `split.SetLot(null)` called directly): its gains transaction is deleted;
* the sale is **voided**: its gains transaction is deleted (a voided sale keeps its lot membership with zero
  units); **un-voided**: the gain is computed again and posted to the same income account. If that falls in
  a locked period it is left to the scrub (`GainsFailed` until `OverrideReadOnly` is set). Voiding or
  un-voiding a *purchase* changes the basis of the later sales of its lot - run the scrub afterwards.

The scrub (and `ComputeForLot`) additionally validates every gains split of a lot
(`lots.Gains.RemoveStaleGains(lot)`): one whose source is missing, in another lot or account, or no longer
linked to it is removed, so stale gains can never inflate a lot's remaining basis. A gains transaction the
user voided is treated like a user-edited one (`UserEdited`, left alone).

## 5. Portfolio

```csharp
PortfolioReport simple = portfolio.Portfolio(new PortfolioOptions { Date = date, PriceSource = ReportPriceSource.PriceDbLatest });
// rows: Account, Commodity, Units, Price, PriceOrigin, Value; TotalValue; Warnings

AdvancedPortfolioReport adv = portfolio.AdvancedPortfolio(new AdvancedPortfolioOptions
{
    Date = date, Currency = book.DefaultCurrency,
    BasisMethod = BasisMethod.Average,            // Average (default), Fifo, Lifo
    FeeHandling = FeeHandling.IncludeInBasis,     // IncludeInBasis (default), IncludeInGain, Ignore
    PriceSource = ReportPriceSource.PriceDbNearest, PreferPriceList = true,
});
// rows + Totals: Basis, Value, MoneyIn, MoneyOut, RealizedGain, UnrealizedGain, TotalGain, RateOfGain,
//                Income, BrokerageFees, TotalReturn, RateOfReturn

InvestmentLotsReport lotReport = portfolio.InvestmentLots(new InvestmentLotsOptions { From = yearStart, To = date, LongTermYears = 1 });
// per lot: OpenedOn, ClosedOn, OpenedAmount, ClosedAmount, EndAmount, EndBasis, ShortTermGain, LongTermGain,
//          RecordedGain vs ComputedGainToDate, EndPrice, UnrealizedGain, ReturnOnInvestment, Cagr, Warnings
```

* `InvestmentLotsOptions.From` is the **inclusive** first day of the period (like `PostedBetween` and
  `GetBalanceChange`): sales posted on or after it count in `ShortTermGain`, `LongTermGain` and
  `ReturnOnInvestment`; null = from the beginning. Balances, basis and `ComputedGainToDate` always run from
  the lot's opening to `To`.
* `InvestmentLotRow.Cagr` (`double?`, inherently floating-point) = `(end value / basis)^(1/years) - 1`:
  basis = cost of everything that entered the lot (incl. basis adjustments), end value = proceeds of the
  units sold up to the report day + market value of the units still held, years = opening day to closing day
  (or report day) / 365.25. Null when undefined: basis <= 0, end value < 0, years <= 0, or units are held
  and there is no price.
* **Report dates before a stock split.** All three reports use units as of the report day: amounts are
  restated for the stock splits posted up to that day only, so they match the pre-split balance and the
  pre-split market price (100 shares at 10 in March, 200 at 5 after a 2-for-1 split in May). This applies to
  transaction-derived prices (`PriceOrigin.Transaction`, `WeightedAverage`, `AverageCost`) and to
  `EndAmount` / `OpenedAmount` / `ClosedAmount` of the lots report.

* Default accounts: all Stock and Mutual accounts; accounts with zero units are omitted unless
  `IncludeZeroShares`.
* Rates are exact ratios (`0.25` = 25 %), `null` when no money went in. Format them in the UI
  (`rate.Value.ToDecimal()`).
* `PriceOrigin`: `PriceDb`, `Transaction` (derived from the account's own trades - mark with `*`), `None`
  (price 1 assumed - mark with `**`, also listed in `Warnings`). `ReportPriceSource.WeightedAverage` and
  `AverageCost` derive the price from the account's transactions.
* The advanced portfolio recomputes realized gains with the chosen basis method from the raw trades; it does
  not depend on lots or on recorded gains. With `BasisMethod.Fifo` and FIFO lots the two agree.
  Recorded "Realized Gain/Loss" income is not counted as `Income`. Reinvested income is not counted as
  `MoneyIn`. Short positions are supported (negative units, basis and value).
* The lots report is in each lot's own transaction currency and validates the book: unassigned splits,
  account balance vs. lot balances, recorded vs. computed gains.

## 6. Prices

```csharp
var result = prices.Save(new PriceEntry(acme, usd, date, 10.25m));          // Source EditDialog, Type "last"
if (result.Status == PriceSaveStatus.NeedsConfirmation)                      // "replace the existing price?"
    result = prices.Save(entry, replaceExisting: true);
prices.Replace(existingPrice, editedEntry);                                  // edit; same confirmation rule
prices.Delete(price);  prices.Delete(selectedPrices);
int removed = prices.RemoveOld(commodities: null, before: cutoff, PriceRemoveSource.Quote | PriceRemoveSource.App, PriceRemoveKeep.LastMonthly);
IReadOnlyList<NamespacePrices> tree = prices.GetPriceTree();                 // namespace -> commodity -> prices (newest first)

CommodityDeletionCheck check = prices.CheckDeleteCommodity(commodity);       // CanDelete, UsedByAccounts, PriceCount, NeedsConfirmation, Message
prices.DeleteCommodity(commodity, deletePrices: true);
```

`PriceSaveStatus`: `Saved`, `NeedsConfirmation` (see `Existing`), `Invalid` (see `Errors`: security,
currency and a positive amount are required), `Rejected`. `PriceEditor.PriceTypes` lists the selectable
types. Stored values keep at most (currency fraction x 10000) as denominator
(`PriceEditor.NormalizeValue`). A commodity used by an account cannot be deleted; one that only has prices
can after confirmation, and its prices go with it.

## 7. Quotes

```csharp
public interface IQuoteSource
{
    string Name { get; }             // stored in Commodity.QuoteSource
    string DisplayName { get; }
    Task<QuoteBatch> GetQuotesAsync(IReadOnlyList<QuoteRequest> requests, CancellationToken ct = default);
}
```

Sources never touch the book. Shipped: `ManualQuoteSource` (`Set(symbol, currencyCode, price, time)`) and
`CsvQuoteSource` (`FromText`, `FromFile`, or any loader delegate). No network source is included - implement
`IQuoteSource` for one. CSV format: `symbol,date,price[,currency[,type]]`, comma or semicolon separated,
optional header, `#` comments, ISO dates, symbol = mnemonic or `NAMESPACE::MNEMONIC`.

```csharp
var registry = new QuoteSourceRegistry().Register(new ManualQuoteSource()).Register(CsvQuoteSource.FromFile(path));
var quotes = new QuoteService(book, registry);
quotes.SetQuoteSource(acme, "csv");                                   // flags the commodity for quotes

// single-user host
QuoteUpdateReport report = await quotes.UpdateAsync();

// multi-user host: only the slow part runs outside the gate
var requests = book.Read(_ => quotes.BuildRequests());
QuoteBatch batch = await quotes.FetchAsync(requests, ct);
var applied = book.Execute(user, _ => quotes.Apply(batch.Quotes));
```

Quotes are stored with `PriceSource.Quote`; a same-day price from a preferred source (e.g. the price
editor) is kept and the quote is reported with a `Reason`. Unknown or failing sources end up in
`Failures`, never as exceptions. `CsvQuoteSource.ResolveAll(book, csv, defaultCurrency, out errors)` turns a
whole CSV into quotes for a price-history import (`quotes.Apply(...)`).

## 8. Deliberate differences from GnuCash

* LIFO and manual policies are implemented in the engine (GnuCash: FIFO only).
* Capitalised fees are folded into the stock split's value so the lot basis includes them (GnuCash posts a
  separate zero-unit fee split that is in no lot).
* Return of capital and notional distributions are distributed over the open lots (GnuCash leaves the split
  outside lots, so lot gains ignore it).
* A hand-entered gain disables the automatic one for that split (GnuCash would record both after a scrub).
* No dirty flags: gains are recomputed on demand and the computation is idempotent.
* The advanced portfolio handles short positions and positions crossing zero instead of aborting; a return
  of capital larger than the basis is reported as realized gain.
* The balancing split of a hand-entered gain is a lot member (GnuCash leaves it outside the lot).
* Voiding a sale removes its gains transaction; un-voiding restores it.

## 9. Not implemented (on purpose)

* **Weighted-average (IFRS) cost-basis report** (spec commodities-lots 3.11, `WeightedAverageCostBasis`):
  the per-transaction classification table with running average-cost basis, pre/post-commission gain and
  the variance column against recorded gains is a presentation report and belongs to the Reports module.
  Everything it needs is public here: `StockTransactions` kinds (`invest.kind` slot),
  `lots.Gains.IsGainsSplit` / `IsManualGainsSplit` / `GetRecordedGain`, and the average-cost figures of
  `portfolio.AdvancedPortfolio(new AdvancedPortfolioOptions { BasisMethod = BasisMethod.Average })`
  (Basis, RealizedGain per account as of any date).
* **Network quote sources** (Finance::Quote): only the `IQuoteSource` contract, the manual and the CSV
  source are shipped.
