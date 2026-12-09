# Kernel requests: Business

Nothing blocks the module; these are conveniences. Workarounds are in place and tested.

## Business: dividing a split without an ordinary edit
Need:        a metadata-level "divide this split into two splits of the same account, memo and action whose
             amounts and values add up to the original" (for example `Transaction.DivideSplit(split, amount, value)`),
             allowed on read-only transactions and keeping the approval.
Why:         applying part of a payment to a document means dividing the payment's receivable / payable split so
             each part can sit in its own lot. Account balances do not change.
Workaround:  an ordinary `txn.Edit(...)`. Side effects: an approval on the payment transaction is cleared and
             `ModifiedBy/At` change. On a read-only transaction (locked period or read-only reason) the module
             divides only when the caller passed its explicit override (journaled as an override); otherwise
             the step is skipped and reported (`PaymentResult.SkippedReadOnlySteps`), so part of an old
             pre-payment cannot be applied to a new document without the override.

## Business: lot removal hook
Need:        a vetoable event (or an `OwnerKind` guard) for `book.Lots.Remove`, and an event when a lot's
             account is deleted.
Why:         a document lot must not disappear while its invoice is posted.
Workaround:  the module vetoes deletion of receivable / payable accounts that hold business lots, and
             `BusinessService.ScrubLots()` repairs lots whose document is gone.

## Business: slot writes on module entities are not journaled individually
Need:        `slots.changed` journal records for `ModuleEntity.Slots` (as for accounts and transactions).
Why:         the owner's "last posted account" and the lot owner reference live in entity slots.
Workaround:  the module calls `collection.Update(entity)` after writing such slots, which journals `entity.changed`.

## Business: reserve / release a counter value
Need:        `book.PeekCounter(name)` plus a commit step, or `book.ReleaseCounter(name, value)`.
Why:         a document number must only be consumed when the posting really commits (gap-free invoice numbers).
Workaround:  `Post` remembers `GetCounter` before `NextCounter` and, when the ledger refuses the transaction,
             restores it with `SetCounter` if no later number was taken meanwhile.

## Status (integration)
All four requests are open (none is cheap); see `docs/KERNEL-REQUESTS.md`. The workarounds stay.
