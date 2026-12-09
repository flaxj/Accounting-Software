# Kernel change requests

Modules must not edit `src/AccountingSoftware.Core`. If a module needs something the kernel does not
offer, it records an entry in `docs/kernel-requests/<module>.md` and works around it with collections,
slots and events in the meantime.

Format:

```
## <module>: <short title>
Need:        what API or behaviour is missing
Why:         the feature that requires it
Workaround:  what the module does until the kernel changes
```

## Status after integration

Implemented in Core (tests: `tests/AccountingSoftware.Core.Tests/KernelRequestTests.cs`):

| Request | Kernel API | Workaround |
|---|---|---|
| importexport: price lookup by calendar day | `PriceDb.LookupDay(commodity, currency, DateOnly)` | removed (CSV and QIF price import call it) |
| investments: well-known slot names | `WellKnownSlots.InvestmentsGainsTransaction`, `InvestmentsStockTransactionKind`, `InvestmentsManualGains`, `InvestmentsManualGainsFor` | `InvestmentSlots` constants now alias them |
| reconciliation: well-known key for the auto-interest flag | `WellKnownSlots.ReconcileAutoInterest` | `ReconciliationModule.Slots.AutoInterest` now aliases it |
| investments: lot balance restated for stock splits | `Lot.GetAdjustedBalance(book)`, `Lot.IsClosedAdjusted(book)` (added next to the raw methods, which Business lots keep using) | `LotService` keeps its own calculation (it also offers as-of balances); both agree |

Open (not cheap, or a behaviour change that needs a design decision; the tested workarounds stay):

| Request | Why it is still open |
|---|---|
| business / investments: divide a split as a metadata-level operation | new transaction operation touching edit isolation, journal and approval rules |
| business: vetoable lot removal / lot-account deletion event | new event surface; the module's account veto and `ScrubLots` cover it |
| business: `slots.changed` journal records for module-entity slots | changes journal volume for every module; `collection.Update` already journals `entity.changed` |
| business: reserve / release a counter value | `GetCounter` + `SetCounter` already give the module a working, tested restore |
| importexport: original-entry stamp without a time | needs a nullable time through persistence and ordering |
| investments: slots of splits created inside an edit journaled with the commit | journal format change; the extra records are harmless |
| reconciliation: absolute lock date enforced by the kernel | second read-only mechanism next to `AutoReadOnlyDays`; the module's veto-based `PeriodLock` works for all modules |
| reconciliation: creatable `Currency`-type account | changes account-type rules shared by every module and by imports |
| scheduling: commit without the balancing scrub | deliberate kernel invariant (every committed transaction balances) |
