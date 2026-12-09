# Kernel requests: Reconciliation

No blocking requests. Everything was built on the documented extension points (module entities, slots, the
vetoable commit/delete events, account events, `BookCloser`, `Scrubber`, `SplitQuery`, the clock and `Rational`).

Optional, low priority:

```
## reconciliation: absolute lock date for closed periods
Need:        a book-level "no changes on or before <date>" setting enforced by the kernel
Why:         the period-close assistant locks the closed period; the kernel only has AutoReadOnlyDays (relative to today)
Workaround:  book slot "reconciliation.period.lockDate" + veto in TransactionCommitting/TransactionDeleting
             (PeriodLock); PeriodLock.Override(book) opens a scope for deliberate corrections. Other modules that
             write into a closed period get ErrorCode.Vetoed.

## reconciliation: well-known slot key for the auto-interest flag
Need:        WellKnownSlots.ReconcileAutoInterest next to the other Reconcile* keys
Why:         per-account "open the interest dialog automatically" flag belongs to the same statement-info group
Workaround:  module-owned key "reconcile.autoInterest" (ReconciliationModule.Slots.AutoInterest)

## reconciliation: creatable Currency-type account
Need:        AccountTypeRules.IsValidForCreation to allow AccountType.Currency (or Trading under any parent)
Why:         the "Currency Trading" account of the brokerage/business templates
Workaround:  the template creates that account with type Asset
```

## Status (integration)
Implemented: `WellKnownSlots.ReconcileAutoInterest` (`ReconciliationModule.Slots.AutoInterest` aliases it). The other two requests are open; see `docs/KERNEL-REQUESTS.md`.
