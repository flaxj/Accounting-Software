# Business module (`AccountingSoftware.Business`)

Customers, vendors, employees, jobs, invoices / bills / expense vouchers / credit notes, tax tables, billing
terms, posting and unposting, payments with lot matching, write-offs, aging, statements and printable-invoice
data. Depends on Core only. All money is `Rational`; nothing is rounded until a document total or a ledger
split needs the currency fraction (half-up).

Source: `src/AccountingSoftware.Business` (`Model.cs` entities and `EntryCalculator`, `BusinessModule.cs`
registration and constants, `BusinessService*.cs` operations). Tests: `tests/AccountingSoftware.Business.Tests`.

## 1. Start-up and access

```csharp
BusinessModule.Register();            // once at start-up, idempotent: entity types + book hooks
BusinessService biz = book.Business();  // one service per book; all operations live here
```

The service is not thread-safe by itself; call it inside `book.Execute(user, ...)` / `book.Read(...)` like the
kernel. The acting user is `book.CurrentUser`. Domain errors are `AccountingException` with an `ErrorCode`.

Entities are plain objects with public setters (`ModuleEntity`: `Id`, Entered/Modified stamps, `Slots`). The
pattern is always: create or change the object, then call `biz.Save(x)` (validates, assigns a number when
blank, adds or updates). `biz.Delete(x)` refuses while something still refers to it. Collections:
`biz.Customers`, `Vendors`, `Employees`, `Jobs`, `BillTerms`, `TaxTables`, `Invoices`
(`EntityCollection<T>`: `Find`, `Get`, enumerate).

Persisted collections: `business.customer`, `business.vendor`, `business.employee`, `business.job`,
`business.billterm`, `business.taxtable`, `business.invoice`. Lines (`InvoiceEntry`) are stored inside
their invoice. Company information and preferences are book slots (`business.*`).

## 2. Owners

```csharp
var customer = biz.Save(new Customer {
    Name = "Acme",                                   // required
    Address = new Address { Name = "Acme Inc", Line1 = "1 Road" },
    ShippingAddress = new Address { Name = "Depot" },
    Discount = 5,                                    // percent 0..100, default for new lines
    CreditLimit = 5000,                              // informational
    TaxIncluded = TaxIncluded.UseGlobal,
});                                                  // customer.Number == "000001"
var vendor   = biz.Save(new Vendor { Name = "Supplier" });
var employee = biz.Save(new Employee { Address = new Address { Name = "Eve" }, CreditCardAccountId = card.Id });
var job      = biz.Save(new Job { Name = "Roof", Owner = customer.Ref, Rate = 80 });
```

* `OwnerRef(OwnerType, Guid)` is how everything refers to an owner; every owner has `.Ref`. `IOwner` gives
  `Type`, `Number`, `Name`, `Active`.
* `biz.FindOwner(ref)`, `GetOwner`, `NameOf`, `CurrencyOf(ref)`, `JobsOf(ref)`.
* **End owner:** a job resolves to its customer / vendor (`biz.EndOwnerOf(ref)`); lots, balances, counters,
  aging and the posting account type always use the end owner. Customers post to `Receivable`, vendors and
  employees to `Payable` (`biz.PostAccountTypeFor(ref)`).
* `Currency` is a commodity unique name (`"CURRENCY::EUR"`); blank means the book default. It can be changed
  only while nothing of the owner is in the ledger: `Save` throws `InvalidState` when posted documents or
  payment lots exist in the previous currency. Likewise `Save(job)` refuses a different `Owner` while the job
  has posted documents (unpost them first). A posted document always reports the currency it was posted in
  (`biz.CurrencyOf(inv)`).
* An employee's name is `Address.Name`.
* Numbers come from counters (`BusinessModule.CustomerCounter`, `VendorCounter`, `EmployeeCounter`,
  `JobCounter`, `InvoiceCounter`, `BillCounter`, `VoucherCounter`); change the format with
  `book.SetCounterFormat(BusinessModule.InvoiceCounter, "INV-%05d")`. Uniqueness is not enforced.

## 3. Billing terms and tax tables

```csharp
var net30   = biz.Save(new BillTerm { Name = "Net 30", Description = "30 days net", DueDays = 30 });
var proximo = biz.Save(new BillTerm { Name = "20th", Type = BillTermType.Proximo, DueDays = 20, Cutoff = 19 });
DateOnly due = proximo.ComputeDueDate(new DateOnly(2026, 6, 22));     // 2026-08-20

var vat = biz.Save(new TaxTable { Name = "VAT 20", Entries = {
    new TaxTableEntry { AccountId = vatAccount.Id, Type = AmountType.Percent, Amount = 20 } } });
biz.Options.DefaultCustomerTaxTableId = vat.Id;
```

* Proximo: a cutoff of 0 or less counts back from the end of the posting month; posted on or before the
  cutoff day means due next month, otherwise the month after; the due day is clamped to the month length.
  `DiscountDays` / `Discount` are informational.
* A `Value` tax entry is added once per line (not per unit); a `Percent` entry applies to the tax base.
* **Frozen copies.** Posting replaces a document's terms and its lines' tax tables by an invisible copy
  (`Invisible`, `ParentId`), created once per live object (`ChildId`) by `biz.GetFrozenCopy(x)`. Saving a live
  object detaches the copy, so posted documents keep the rates in force when they were posted. Frozen copies
  cannot be saved. Use `biz.VisibleBillTerms` / `VisibleTaxTables` for pick lists and
  `biz.ReferenceCount(x)` to decide whether Delete can be offered.

## 4. Documents

One class, `Invoice`, covers six types; the type is derived from the end owner and `IsCreditNote`
(`biz.GetInvoiceType(inv)`, `biz.TypeString(inv)` = "Invoice" / "Bill" / "Expense" / "Credit Note").

```csharp
var inv = biz.NewInvoice(customer.Ref);              // unsaved; terms, currency from the owner, today's date
var line = biz.NewEntry(inv);                        // defaults: job rate, tax table, tax-included, discount
line.Description = "Widgets"; line.Quantity = 3; line.Price = 10; line.AccountId = sales.Id;
biz.AddEntry(inv, "Delivery", 1, 5, shipping);       // shortcut for the common fields
biz.Save(inv);                                       // number from the counter, lines sorted

InvoiceTotals t = biz.GetTotals(inv);                // Subtotal, Taxes (per account), TaxTotal, Total, Lines
```

Line fields: `Date`, `Description`, `Action`, `Notes`, `Quantity`, `Price`, `AccountId` (income account on
customer documents, expense / asset account otherwise), `Taxable`, `TaxIncluded`, `TaxTableId`, `Discount`,
`DiscountType` (percent / value), `DiscountHow` (PreTax / SameTime / PostTax), `Billable` + `BillTo`
(charge-back), `Payment` (Cash / Card, employee vouchers).

Rules worth knowing in the UI:

* Quantities and all totals are in **document sign**: positive on ordinary documents and on credit notes.
  The ledger sign is applied only at posting.
* Discounts apply to customer documents only. `Taxable = false` (or no table) ignores `TaxIncluded`.
* `EntryCalculator.Compute(...)` is the pure pricing function (exact, unrounded); `biz.ComputeEntry(inv, line)`
  applies it to a line. Totals round each line's net value to the currency fraction; tax is summed unrounded
  per tax account over the whole document and rounded once per account, so per-line tax shown
  (`EntryLineTotals.TaxRounded`) may differ from the document tax by a minor unit.
* `biz.GetTotals(inv, EntryPaymentType.Card)` gives the cash / card split of a voucher.
* `biz.Copy(inv, date, flipCreditNote)` returns an unsaved duplicate (no number, no posted state, live tax
  tables). `biz.Delete(inv)` works for unposted documents only.
* Charge-backs: mark a bill / voucher line `Billable` with `BillTo`; after posting,
  `biz.GetBillableEntries(customer.Ref)` lists them and `biz.ChargeBack(customerInvoice, billable, incomeAccount)`
  copies one to an unposted customer invoice at its net price. The source must be posted and billable to the
  invoice's customer (or one of its jobs); when the two documents are in different currencies pass
  `exchangeRate` (price of one source-currency unit in the invoice currency), otherwise `InvalidArgument`.
  The new line remembers its origin (`ChargedFromInvoiceId`, `ChargedFromEntryId`) and the source line is
  marked (`ChargedToInvoiceId`). Removing the line from the still unposted invoice and saving it, or deleting
  the invoice, clears the mark, so the line shows up in `GetBillableEntries` again.
* `biz.InvoicesOf(owner)` (jobs' documents included for an end owner), `BusinessService.CompareInvoices`.

### Posting

```csharp
Transaction txn = biz.Post(inv, new PostRequest {
    PostAccount = receivable,       // default: the account of the owner's previous document
    PostDate = new DateOnly(2026, 6, 10),   // default: today (customer) / latest line date (vendor, employee)
    DueDate = null,                 // default: from the billing terms, else the posting date
    Memo = "", AccumulateSplits = null, AutoPay = null,     // null = book options
});
```

Posting requires at least one line, an account on every line and a posting account of the right type in the
owner's currency. **Nothing is changed when it fails**, whether validation refuses it, the date lies in the
locked period (`ReadOnly`, checked up front), the book is read-only or another module vetoes the transaction:
the document keeps its blank number, the counter is not advanced (no gaps in the number sequence), and no lot,
transaction or frozen terms / tax-table copy is left behind. It creates

* a lot in the posting account, title `"<Type> <Number>"`, `OwnerKind = "business.invoice"`, `OwnerId` = invoice id;
* a transaction: description = end-owner name, num = document number, due date set, read-only reason
  `BusinessModule.PostedReadOnlyReason`, slots `business.txnType = "invoice"`, `business.invoiceId`,
  `business.ownerId`. Splits (action = type string): one per line (memo = line description) or, with
  `AccumulateSplits`, one per account (memo = request memo); one per tax account; for employee vouchers a credit
  to the employee's card account per `Card` line and for `ToChargeAmount` ("Extra to Charge Card"); and the
  receivable / payable split, which is the lot's first member.

| Document | Income / expense + tax | Receivable / payable |
|---|---|---|
| Customer invoice | credit | debit |
| Vendor bill, employee voucher | debit | credit |
| Credit notes | reversed | reversed |

Lines or taxes on accounts in another currency need a rate: `PostRequest.ExchangeRates[commodity]` = price of
one unit in the document currency, else the latest price in `book.Prices`, else `ErrorCode.NoPrice`.

After posting: `inv.IsPosted`, `inv.DatePosted`, `biz.GetPostedTransaction(inv)`, `GetPostedLot(inv)`,
`GetDueDate(inv)`, `IsPaid(inv)` (lot balance zero), `GetAmountDue(inv)` (positive while open). A posted
document can only change `Notes`, `Active`, `BillingId` and `DocumentLink`; `Save` throws `ReadOnly` when
anything financial changed. The posting transaction cannot be deleted, voided or reversed (`txn.Reverse()`)
directly: all three are vetoed (`ErrorCode.Vetoed`) - unpost the document instead.

`biz.Unpost(inv, resetTaxTables: false)` deletes the posting transaction and clears the posted state.
Payments already applied stay with the owner as a pre-payment lot; lot links to other documents are removed
and the remaining documents re-balanced. `resetTaxTables` points the lines back to the live tables.
Posting / unposting inside the book's read-only period needs `PostRequest.OverrideReadOnly` /
`overrideLockedPeriod`. `Unpost` also refuses (`ReadOnly`, nothing changed) when a lot-link transaction it
would have to delete is read-only, unless overridden. Both write a journal event
(`business.invoice.posted` / `.unposted`). See "Locked periods" in section 5 for what auto-pay does.

`biz.GetDocumentsDue(receivables, daysInAdvance)` lists posted unpaid documents due within the window
(reminder at start-up: `biz.Options.NotifyWhenDue`, `DueDaysInAdvance`).

## 5. Payments

```csharp
// pay one document; amount is positive in the direction that settles it
PaymentResult r = biz.PayInvoice(inv, bank, 150, new DateOnly(2026, 6, 20), memo: "cheque", num: "1234");
// r.Transaction: the payment; r.PrePaymentLot: what was not applied (here 50 if the invoice was 100)

// payment dialog: candidates, then pay a selection
IReadOnlyList<OpenDocument> open = biz.GetOpenDocuments(customer.Ref, receivable);
biz.ApplyPayment(new PaymentRequest {
    Owner = customer.Ref, PostAccount = receivable, TransferAccount = bank,
    Amount = 100,                              // + = money received, - = money paid out, in the A/R-A/P currency
    Date = today, Lots = open.Select(o => o.Lot).ToList(),
});

biz.WriteOff(inv, badDebtExpense, today);      // settle the remainder against an expense account
```

* `Amount` sign: positive for customer payments and vendor refunds, negative for vendor / employee payments
  and customer refunds. `PayInvoice` takes care of the sign.
* The payment transaction: description = owner name, both splits action "Payment", slot
  `business.txnType = "payment"`. It is an ordinary (editable) transaction. Its receivable / payable split
  starts in a new payment lot (`OwnerKind = "business.payment"`, `OwnerId` = end owner id) and is then moved
  into the lots it pays.
* No `Lots`: with auto-pay (`PaymentRequest.AutoPay`, default `biz.Options.AutoPayInvoices` / `AutoPayBills`)
  the owner's open lots are settled oldest due date first; without it the payment stays a pre-payment.
* `Amount = 0`: no transaction; the selected lots are balanced against each other. An invoice and a credit
  note are offset by a **lot-link** transaction (slot type "link", action "Lot Link", memo
  "Offset between business items: ..."), which nets to zero in the account.
* Over-payments: the split is divided; the rest stays in the payment lot as a pre-payment and is used by
  later documents (`PostRequest.AutoPay`, `biz.AutoApplyPayments(inv)`, or selecting it in a payment).
* `TransferAccount` may be any non-A/R-A/P account; in another currency pass `ExchangeRate`
  (transfer units per posting-currency unit).
* `ExistingTransaction`: turns an imported bank transaction into the payment (keeps its transfer split, replaces
  all other splits). Only a plain ledger transaction is accepted: `InvalidState` when it already is a posting,
  payment or lot-link transaction, has splits in any lot, is voided or is being edited.
* Lot balancing applies as many splits of a pre-payment lot as needed (a lot can hold several payments, e.g.
  after `Unpost`), dividing only the last one.
* `biz.GetOpenLots(owner, account)`, `biz.BalanceLots(lots, overrideReadOnly)`, `biz.GetLotOwner(lot)`,
  `biz.FindInvoiceForLot(lot)`, `biz.FindInvoiceForTransaction(txn)`, `biz.GetTransactionType(txn)`.
* `biz.GetOwnerBalance(owner, reportCurrency, includePrePayments)`: open document balances, positive when the
  customer owes / the vendor is owed. Pre-payments are not deducted unless asked.
* Deleting a payment transaction through the kernel re-opens the documents it paid; empty payment lots are
  removed automatically.
* Reversing a payment transaction through the kernel (`payment.Reverse(date)`, a bounced cheque) is supported:
  the reversal is tagged as a payment of the same owner and its receivable / payable split goes into a new
  payment lot, so the amount is open again for the owner (it appears in `GetOpenDocuments` as a "Pre-Payment"
  with the opposite sign, in the aging Pre-Payment bucket and on the statement) and can be paid or balanced
  like any other lot. The documents the original payment settled keep their history. Reversing a lot-link
  transaction is vetoed.

**Locked periods.** Moving a whole payment split into another lot is a metadata edit: it is allowed on
read-only transactions, keeps the approval and is not an override. Dividing a payment split is an ordinary
ledger edit of the payment transaction (it clears the approval and is journaled), so the module never does it
to a read-only transaction (locked period or read-only reason) on its own:

* Without `PostRequest.OverrideReadOnly` / `PaymentRequest.OverrideReadOnly` / `overrideReadOnly` such a step
  is skipped; the lots simply stay open. The number of skipped steps is returned by `BalanceLots` and
  `AutoApplyPayments` and reported in `PaymentResult.SkippedReadOnlySteps` - show a hint and offer to repeat
  with the override when it is not zero.
* A new lot-link transaction is dated on the later of the two documents, but never inside the locked period:
  without the override it is dated on the first open day. A read-only link transaction is not extended; a
  second link is created instead.
* With the override the edits are made and journaled as overrides by the kernel.

**Check and repair.** `int repairs = biz.ScrubLots(overrideReadOnly: false)` is the business part of check &
repair. It (1) takes zero-amount splits out of business lots, (2) turns document lots whose document is gone
into payment lots, (3) puts receivable / payable splits of payment transactions that lost their lot (the
kernel clears the lot when a split changes account) into a new payment lot of the owner, (4) repairs
over-applied document lots - when a payment was edited upward the excess is moved (divided if necessary) into a
new pre-payment lot, so the document is exactly paid, (5) removes empty payment lots and (6) rewrites lot-link
memos. Repairs that would rewrite a read-only transaction need `overrideReadOnly`. An open document next to an
unapplied pre-payment is a valid state (the user did not apply it) and is deliberately not "repaired"; use
`AutoApplyPayments` for that.

## 6. Reports data

```csharp
AgingReport aging = biz.GetAging(new AgingOptions { Receivable = true, ReportDate = today });
foreach (AgingRow row in aging.Rows) { /* row.OwnerName, row.Account, row.Buckets.Current, .Days0To30 ... .Total */ }

OwnerStatement st = biz.GetStatement(customer.Ref, from, to);     // optional: one account
PrintableInvoice doc = biz.GetPrintableInvoice(inv);
```

* **Aging** (`AgingBuckets`): `PrePayment`, `Current` (not yet due), `Days0To30`, `Days31To60`, `Days61To90`,
  `Days91Plus`, `Total`. A document's amount is its lot balance as of the report date (splits dated on or before
  it); a payment received before the report date but applied to a document posted after it counts as
  `PrePayment`, so an account's total always equals `account.GetBalanceAsOf(reportDate)` less the
  `Unprocessed` splits. The bucket follows the due date (or posting date with `ByDueDate = false`) against the report date T in
  30-day steps: before T-90 is 91+, before T-60 is 61-90, before T-30 is 31-60, before T is 0-30, otherwise
  Current. Amounts are positive when owed by the customer / to the vendor; pre-payments are negative. Rows are
  per account and owner; `AccountTotals` per account (accounts may differ in currency). Options: zero
  balances, inactive owners, account filter, single owner, sort (name / total / oldest bucket, descending).
  `Unprocessed` lists splits in the accounts that belong to no business lot.
* **Statement** (`OwnerStatement`): `OpeningBalance`, `Rows` (date, due date, reference, type, description,
  `Sale` / `Tax` for documents, signed `Amount`, `Charge`, `Credit`, running `Balance`, `Links` to the
  payments of a document or the documents of a payment, `Unpaid`), `TotalCharges`, `TotalCredits`,
  `ClosingBalance`, `Aging` as of the end date, company info and address. A job statement lists only the
  job's documents and what was applied to them.
* **Printable invoice** (`PrintableInvoice`): company info, owner number / name / addresses, job, dates, due
  date, terms description, billing id, notes, currency, `Lines` (quantity, unit price, discount, tax, net,
  total), `Subtotal`, `Taxes` by account name, `TaxTotal`, `Total`, `Payments`, `AmountPaid`, `AmountDue`.

## 7. Options (`biz.Options`)

Company: `CompanyName`, `CompanyAddress` (lines separated by `\n`), `CompanyContactPerson`, `CompanyPhone`,
`CompanyFax`, `CompanyEmail`, `CompanyWebsite`, `CompanyId`; `GetCompanyInfo()` for printing.
Preferences: `DefaultCustomerTaxTableId`, `DefaultVendorTaxTableId`, `InvoiceTaxIncluded`, `BillTaxIncluded`,
`AutoPayInvoices`, `AutoPayBills`, `AccumulateSplits` (default true), `NotifyWhenDue`, `DueDaysInAdvance`
(default 7). All are book slots named `business.<...>` (e.g. `business.company.name`) and are journaled by
the kernel as `slots.changed`.

## 8. Kernel integration

* Transaction slots (`WellKnownSlots`): `BusinessTransactionType` ("invoice" | "payment" | "link"),
  `BusinessInvoiceId`, `BusinessOwnerId` (end owner). Lot slots: `business.owner` (`OwnerRef`) and
  `BusinessOwnerId`.
* Vetoes: deleting, voiding or reversing a posting transaction; reversing a lot-link transaction; deleting or merging away a receivable / payable account
  that holds posted documents or business payments; deleting an account used by a tax table, a document line
  or as an employee card account. When duplicate accounts are merged, line, tax-table and card references
  are re-pointed to the surviving account.
* Other modules read business data without a reference through `book.FindEntityCollection("business.invoice")`
  and the slots above.

## 9. Deliberate differences from GnuCash

* A line has one set of price / tax fields instead of parallel "invoice" and "bill" sets; charge-backs copy
  the line to the customer invoice.
* Credit-note quantities are stored as displayed (positive), and the sign is applied at posting. Value-type
  discounts and value-type taxes therefore behave the same on credit notes as on invoices.
* Posting refuses a line without an account (GnuCash silently posts an unbalanced transaction).
* Lot balancing re-reads balances after every step, so no zero-amount link splits are created.
* A posted document is protected by a content checksum instead of UI conventions.
* Document numbers are unique among the documents that share a number counter (customer invoices, vendor bills,
  employee vouchers): `Save` (with a
  number given) and `Post` fail with `ErrorCode.Duplicate` when another document already has the number
  ("Another document already has the number X ..."). A blank number still takes the next counter value.
* The override flags of `Post`, `Unpost`, payments and `ScrubLots` concern the kernel's read-only threshold. They do
  not lift the Reconciliation period lock; a caller that must change a locked period wraps the call in
  `PeriodLock.Override(book, reason)` (the Business UI does, after asking for a reason).
