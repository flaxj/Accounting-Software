# Kernel requests: Investments

None of these blocks the module; each has a workaround in `src/AccountingSoftware.Investments`.

## investments: lot balance restated for stock splits
Need:        `Lot.GetBalance(book)` / `Lot.IsClosed(book)` that sum `Split.AdjustedAmount` and skip stock-split splits.
Why:         After a stock split the kernel's lot balance (raw amounts) no longer nets to zero when the shares are sold, so `Lot.IsClosed` is wrong for security lots.
Workaround:  `LotService.GetBalance` / `IsClosed` / `GetBalanceAsOf` compute the restated balance; the module and its docs never use the kernel methods for investment lots. Other modules reading security lots through the kernel see raw sums.

## investments: divide a split without a full edit
Need:        A system operation that divides one split into two in the same account with the same total amount and value (and merges them back), treated like a metadata edit: allowed on read-only transactions, approval kept, journaled with its own `TransactionOperation`.
Why:         A sale that spans several lots must be divided into one split per lot. Ledger totals do not change, yet today this needs `Transaction.Edit`, which clears the approval and is refused for read-only or period-locked transactions.
Workaround:  `LotService.AssignToLot` / `MergeSubSplits` use an ordinary edit; read-only transactions are skipped and reported (`LotFindingKind.SplitNotDivisible`) unless `LotService.OverrideReadOnly` is set, which uses the journaled override.

## investments: slots copied when a split is divided / link slots on new splits
Need:        Nothing mandatory; a `Transaction.AddSplit` overload (or documented guarantee) that slots set on a split created inside an edit are journaled with the commit rather than as separate `slots.changed` events.
Why:         Gains links and peer links are written as slots right after the commit, producing extra journal events per generated transaction.
Workaround:  Slots are written after the commit; the extra `slots.changed` records are harmless.

## investments: well-known slot names
Need:        `WellKnownSlots` entries for `invest.gainsTxn` (transaction is a generated gains transaction), `invest.kind` (stock transaction kind), `invest.manualGains` and `invest.manualGainsFor` (balancing split of a hand-entered gain), so Reports/Audit can read them without referencing Investments.
Why:         Only `InvestmentsGainsSourceSplitId` is shared today.
Workaround:  Constants live in `InvestmentSlots`; modules that may not reference Investments use the literal keys.

## Status (integration)
Implemented: `Lot.GetAdjustedBalance(book)` / `Lot.IsClosedAdjusted(book)` (other modules can now read security lots correctly; `LotService` keeps its own calculation) and the `WellKnownSlots.Investments*` names (`InvestmentSlots` aliases them). The other two requests are open; see `docs/KERNEL-REQUESTS.md`.
