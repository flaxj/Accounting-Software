# Architecture

A double-entry accounting application in C# (.NET 11, nullable enabled). The feature set is modelled on
GnuCash, but this is an independent implementation with its own design and its own JSON file format.

The code examples in this document are compiled and executed by
`tests/AccountingSoftware.Core.Tests/ArchitectureExamplesTests.cs`. Change them together. The API added
after the kernel review (sections marked *review*) is exercised by `KernelReviewTests.cs` in the same project;
the additions made at integration time (marked *integration*) by `KernelRequestTests.cs`.

**The kernel is frozen.** Modules build against the API described here; gaps go to `docs/KERNEL-REQUESTS.md`
(index) and `docs/kernel-requests/<module>.md` (the requests, each with its status).

A cross-module end-to-end test (Business, Investments, Scheduling, ImportExport and Reconciliation on one book,
saved and reloaded through `BookSession`) lives in `tests/AccountingSoftware.Reports.Tests/EndToEndBookTests.cs`.
A second one, `EndToEndAuditTests.cs` in the same project, books a company's year with all modules and runs a
complete financial-audit engagement on the reloaded file through `AuditService`, up to the issued report.

## 1. Solution layout

```
AccountingSoftware.sln
Directory.Build.props              LangVersion latest, Nullable enable, TreatWarningsAsErrors false
docs/
  ARCHITECTURE.md                  this file
  KERNEL-REQUESTS.md               requested kernel changes (written by module authors)
src/
  AccountingSoftware.Core/             the kernel (no project references, System.Text.Json only)
  AccountingSoftware.Investments/      -> Core
  AccountingSoftware.Scheduling/       -> Core
  AccountingSoftware.Business/         -> Core
  AccountingSoftware.Reconciliation/   -> Core
  AccountingSoftware.ImportExport/     -> Core
  AccountingSoftware.Audit/            -> Core
  AccountingSoftware.Reports/          -> Core, Business, Investments, Scheduling
  AccountingSoftware.Web/              host / UI
tests/
  AccountingSoftware.<Module>.Tests/   one xunit project per module (Core, Investments, Scheduling,
                                       Business, Reports, Reconciliation, ImportExport, Audit)
```

Build and test:

```
dotnet build AccountingSoftware.sln
dotnet test  tests/AccountingSoftware.Core.Tests
```

## 2. Module boundaries and ownership

Each module owns exactly one source folder and one test folder. A module edits only its own folders.

| Module | Owns | Responsibility |
|---|---|---|
| Core (kernel) | `src/AccountingSoftware.Core`, `tests/AccountingSoftware.Core.Tests` | Numeric type, commodities, prices, accounts, transactions/splits, balances, book closing, scrub, query, journal, attribution, extensibility, persistence |
| Investments | `src/AccountingSoftware.Investments`, `tests/AccountingSoftware.Investments.Tests` | Lots, cost basis/capital gains, stock transactions, quote sources, advanced portfolio maths |
| Scheduling | `src/AccountingSoftware.Scheduling`, `tests/AccountingSoftware.Scheduling.Tests` | Recurrences, scheduled transactions, since-last-run, budgets |
| Business | `src/AccountingSoftware.Business`, `tests/AccountingSoftware.Business.Tests` | Customers, vendors, employees, jobs, invoices/bills/vouchers, payments, tax tables, billing terms |
| Reconciliation | `src/AccountingSoftware.Reconciliation`, `tests/AccountingSoftware.Reconciliation.Tests` | Reconcile workflow, statement info, auto-clear, register behaviours, account-hierarchy setup |
| ImportExport | `src/AccountingSoftware.ImportExport`, `tests/AccountingSoftware.ImportExport.Tests` | QIF/OFX/CSV import, matching, export |
| Audit | `src/AccountingSoftware.Audit`, `tests/AccountingSoftware.Audit.Tests` | Audit-trail views and checks on top of the kernel journal and attribution |
| Reports | `src/AccountingSoftware.Reports`, `tests/AccountingSoftware.Reports.Tests` | Balance sheet, income statement, cash flow, business and investment reports |
| Web | `src/AccountingSoftware.Web` | Host application |

Rules:

* Dependencies point towards Core. Only Reports may reference other feature modules (Business,
  Investments, Scheduling - the last one for budget reports). Every other module reads foreign data through
  the untyped view (`book.EntityCollections`, `book.FindEntity`, section 4.4) and well-known slots.
* **Modules must not edit `src/AccountingSoftware.Core` or its tests.** If a module needs a kernel change,
  it appends an entry to `docs/KERNEL-REQUESTS.md` (what is needed, why, and the workaround used meanwhile)
  and works around the gap with the extension points in section 4.
* Modules store their own data through `book.Collection<T>()` and slot bags, never by adding fields to
  kernel types.

## 3. Kernel source map

All kernel types live in namespace `AccountingSoftware.Core`.

| File | Contents |
|---|---|
| `Foundations.cs` | `AccountingException`, `ErrorCode`, `IClock`, `SystemClock`, `ManualClock` |
| `Rational.cs` | `Rational`, `RoundingMode`, `DenominatorPolicy` |
| `Commodity.cs` | `Commodity`, `CommodityTable`, built-in ISO 4217 table |
| `PriceDb.cs` | `Price`, `PriceDb`, `PriceSource`, `PriceLookup` |
| `AccountTypes.cs` | `AccountType`, `ReconcileState`, `BalanceKind`, `AccountTypeRules`, `Ordering` |
| `Account.cs` | `Account`, `BalanceQuery` |
| `Split.cs`, `Transaction.cs` | `Split`, `Transaction` |
| `Lot.cs` | `Lot` (kernel lot primitive shared by Business and Investments) |
| `Book.cs` | `Book`, `AccountDeletion` |
| `Scrubber.cs` | `Scrubber`, `ScrubReport`, `ScrubFinding`, `BookCloser` |
| `Query.cs` | `SplitQuery` |
| `Journal.cs` | `TransactionJournal`, `JournalEntry`, `IJournalSink`, `TsvJournalSink` |
| `Extensibility.cs` | `SlotBag`, `IEntity`, `IAuditedEntity`, `ModuleEntity`, `EntityCollection<T>`, `EntityCollectionInfo`, `TransactionOperation`, `WellKnownSlots`, event args |
| `Persistence.cs` | `BookSerializer`, `BookSession`, `BookSessionOptions` |

## 4. Kernel public API by example

### 4.1 Create a book and accounts

```csharp
var clock = new ManualClock(2026, 6, 15);          // production code passes SystemClock or nothing
var book = new Book(clock, "USD") { CurrentUser = "alice" };

var assets   = book.CreateAccount("Assets", AccountType.Asset);
var bank     = book.CreateAccount("Bank", AccountType.Bank, parent: assets, code: "1010");
var expenses = book.CreateAccount("Expenses", AccountType.Expense);
var food     = book.CreateAccount("Food", AccountType.Expense, parent: expenses);
```

`CreateAccount` enforces the parent/child type compatibility rules (`AccountTypeRules.CanBeChildOf`).
Accounts are addressed by `Id`, by full name (`book.FindAccountByFullName("Assets:Bank")`, separator
`book.AccountSeparator`) or by code. `book.DeleteAccount(account, new AccountDeletion { ... })` decides
what happens to splits and children.

### 4.2 Post a transaction

```csharp
// one-liner: values in the transaction currency, positive = debit
book.Post(new DateOnly(2026, 6, 1), "Groceries", (food, 45), (bank, -45));

// full form: a new transaction is open for editing until Commit/Rollback
var txn = book.NewTransaction(book.DefaultCurrency, new DateOnly(2026, 6, 2), "Lunch");
txn.Num = "101";
txn.AddSplit(food, new Rational(1250, 100), "sandwich");
txn.AddSplit(bank, new Rational(-1250, 100));
txn.AddDocumentReference("receipts/2026-06-02.pdf");
txn.Commit();

// later changes need an edit scope; Edit commits on success and rolls back on exception
txn.Edit(t => t.Description = "Team lunch");
```

Commit behaviour:

* An unbalanced transaction is balanced automatically with a split to `Imbalance-<CUR>`; a split without
  an account goes to `Orphan-<CUR>` (both top-level, created on demand). With `book.UseTradingAccounts`
  multi-commodity transactions are balanced through `Trading:<NAMESPACE>:<MNEMONIC>` accounts instead.
* Multi-commodity splits use `AddSplit(account, amount, value)`: `Amount` is in the account commodity,
  `Value` in the transaction currency.
* A transaction is read-only when it has a read-only reason, is voided, or is posted before
  `book.AutoReadOnlyThreshold()`. Editing then requires `BeginEdit(overrideReadOnly: true)`; the override
  is recorded in the journal.
* `txn.Void(reason)`, `txn.Unvoid()`, `txn.Reverse(date)`, `txn.Delete()`, `txn.IsClosing` and
  `split.SetReconcileState(state, date)` cover the remaining life cycle. Reconcile, approval, read-only
  and void changes are *system edits*: they work on read-only transactions and do not clear approval.
* `BookCloser.Close(book, date, description, incomeEquity, expenseEquity)` posts closing entries.

Rules added by the kernel review (*review*):

* **Edit isolation.** While an edit of a committed transaction is open, everything derived from the book -
  balances, running balances, `book.Transactions` / `account.Splits` order, lot and online-id indexes, and
  `BookSerializer.Serialize` - uses the last committed state. Only the property getters of the transaction
  and its splits show the working state. `Rollback` leaves no trace. `book.OpenEdits` lists open edits.
* **Metadata edits.** A module that only attaches bookkeeping metadata uses
  `txn.EditMetadata(note, t => ...)`, or the shortcuts `split.SetLot(lotId)` / `split.SetOnlineId(id)`.
  Inside it only `Split.LotId` and `Split.OnlineId` may change (anything else throws `InvalidState` and
  rolls back). A metadata edit works on read-only transactions without an override, keeps the approval,
  does not change `ModifiedBy/At`, and writes one journal record with `Operation = Metadata`. Slots are
  written directly (`txn.Slots.Set`), outside any edit; they are journaled as `slots.changed`.
* **Read-only is never bypassed silently.** `txn.Unvoid(overrideReadOnly)`, `txn.Delete(overrideReadOnly)`,
  `account.MoveAllSplitsTo(target, overrideReadOnly)`, `parent.MergeDuplicateChildren(overrideReadOnly)` and
  `AccountDeletion.OverrideReadOnly` refuse (`ErrorCode.ReadOnly`, nothing changed) when a touched
  transaction is read-only or in a locked period, unless the override is given; the override is journaled.
  These operations also refuse while a touched transaction has an open edit.
* A commit that leaves a transaction without splits (after the balancing scrub) deletes it.
* `txn.Reverse()` copies ledger content only, **not slots**; a module that wants its slots on the reversal
  copies them in a `TransactionCommitted` handler (`e.Operation == TransactionOperation.Reverse`).
  Deleting a reversal clears `ReversedBy` on the original, which can then be reversed again.
* **Imports.** `txn.SetOriginalEntry(enteredAt, enteredBy)` (before the first commit) records when and by
  whom the transaction was originally entered elsewhere. `EnteredAt/By` still say who imported it;
  `OriginalEnteredAt/By` are persisted and `EffectiveEnteredAt` drives the same-day ordering.
* **Commodities must be registered.** Accounts, transactions and prices accept only commodity instances
  from `book.Commodities` (`Currency(code)`, `Add`, `Insert`, `Find`); anything else throws
  `InvalidArgument`. `Commodities.Remove` refuses a commodity that is still used.

### 4.3 Query balances

```csharp
Rational now     = bank.Balance;                                  // also ClearedBalance, ReconciledBalance,
                                                                  // NoClosingBalance, PresentBalance, FutureBalance
Rational asOf    = bank.GetBalanceAsOf(new DateOnly(2026, 6, 1)); // inclusive
Rational period  = food.GetBalanceChange(new DateOnly(2026, 6, 2), new DateOnly(2026, 6, 30));
Rational subtree = expenses.GetBalance(new BalanceQuery { IncludeDescendants = true });
```

`BalanceQuery` combines kind (`BalanceKind`), `AsOf`, `From`, `IncludeDescendants` and an optional
`ReportCurrency`, which converts through `book.Prices` using `PriceLookup` (set `ThrowOnMissingPrice`
to fail instead of skipping). Balances are raw (positive = debit); use `account.ToDisplaySign(value)`
for presentation according to `book.SignReversal`.

Searching splits:

```csharp
var hits = book.Query()
    .InAccount(expenses, includeDescendants: true)
    .PostedBetween(new DateOnly(2026, 6, 1), new DateOnly(2026, 6, 30))
    .DescriptionContains("lunch")
    .Run(book);                                   // IReadOnlyList<Split>; RunTransactions for transactions
```

Queries are immutable and compose with `And`, `Or`, `Not`, `Xor`, `Nand`, `Nor`, `Where`, `OrderBy`, `Take`.

### 4.4 Register and persist a module entity collection

```csharp
public sealed class Vendor : ModuleEntity          // Id, EnteredBy/At, ModifiedBy/At, Slots
{
    public string Name { get; set; } = "";
}

// once at start-up (see "Module registration" below)
BookSerializer.RegisterModule<Vendor>("docs.vendor");

var vendors = book.Collection<Vendor>();
var v = vendors.Add(new Vendor { Name = "Acme" }); // stamps EnteredBy/At from CurrentUser and the clock
v.Name = "Acme Ltd";
vendors.Update(v);                                 // stamps ModifiedBy/At, raises EntityChanged

string json = BookSerializer.Serialize(book);
Book loaded = BookSerializer.Deserialize(json, clock);
```

* Entities are serialised with System.Text.Json using public read/write properties. Reference kernel
  objects by `Guid` (account id, transaction id), not by object reference; implement `IBookLoadAware`
  to resolve them after loading.
* Use a stable, module-prefixed discriminator (`"business.invoice"`). Registering the same name for a
  different type throws `ErrorCode.Duplicate`.
* Saving a book that holds a non-empty collection of an unregistered type throws. Data of modules that
  are not loaded is preserved untouched across load/save.
* Small per-object extras go into `Slots` (`account.Slots.Set("reconcile.lastDate", date)`), available
  on `Book`, `Account`, `Transaction`, `Split` and `ModuleEntity`. Prefix keys with the module name.
* Document numbering uses `book.NextCounter("invoice")` with `SetCounterFormat`.

**Module registration (*review*).** Every module exposes one idempotent `XxxModule.Register()` which the
host and the module's tests call:

```csharp
public static class BusinessModule
{
    public static void Register()
    {
        BookSerializer.RegisterModule<Invoice>("business.invoice");
        BookSerializer.RegisterModuleInitializer("business", book =>
        {
            book.AccountDeleting     += (_, e) => { /* e.Veto(...) unless e.MergedInto is set, then re-point */ };
            book.TransactionDeleting += (_, e) => { /* veto deletion of a posted invoice's transaction */ };
        });
    }
}
```

* The initializer runs exactly once per book: when a book is constructed or loaded, and for books that
  already existed on their next `book.AttachModules()`, `book.Execute(...)` or `book.Collection<T>()`.
  `book.AttachedModules` lists what ran. The first registration of a module name wins.
* Registering late is safe: a module section loaded before its type was registered is parked as raw JSON
  (`book.UnloadedModuleData`) and is hydrated on first `Collection<T>()` access and before every save.
  Nothing is ever overwritten by an empty collection.
* `BookSerializer.GetDiscriminator(type)` / `GetModuleType(name)` expose the registry.

**Reading other modules' data without a reference (*review*).**

```csharp
foreach (EntityCollectionInfo c in book.EntityCollections)        // every registered, loaded collection
    foreach (IEntity e in c.Items) { /* c.Discriminator, c.EntityType, c.Count; e is IAuditedEntity */ }
IEntity? invoice = book.FindEntity(id);                            // any module entity by id
object?  target  = book.FindAny(id);                               // account, transaction, split or entity
var invoices = book.FindEntityCollection("business.invoice");      // null when that module is not loaded
```

**Well-known names (*review*).** `WellKnownSlots` holds the slot keys shared across modules
(`ReconcileLastDate`, `ReconcileLastBalance`, `ReconcilePostponeDate/Balance`, `ReconcileIncludeChildren`,
`ReconcileIntervalMonths/Days`, `BusinessTransactionType`, `BusinessInvoiceId`, `BusinessOwnerId`,
`ScheduledTransactionId`, `InvestmentsGainsSourceSplitId`, `ImportOnlineAccountId`, `TaxCode`; *integration:*
`ReconcileAutoInterest`, `InvestmentsGainsTransaction`, `InvestmentsStockTransactionKind`,
`InvestmentsManualGains`, `InvestmentsManualGainsFor`) and `LotDiscriminator`. The owning module writes them; everybody else only reads them. Use the constants.

**Lots (*review*).** A lot is a kernel entity so Business (invoice/payment lots) and Investments (security
lots) share one mechanism: `book.CreateLot(account, title, ownerKind, ownerId)` creates a `Lot`
(`book.Lots`, discriminator `core.lot`); membership is `Split.LotId` (set through `split.SetLot` or in an
edit). `lot.GetSplits(book)`, `GetBalance`, `GetValueBalance`, `IsClosed`, `book.SplitsInLot(id)`,
`account.SplitsInLot(id)` and `account.LotIds()` are index lookups over committed state. *Integration:*
`lot.GetAdjustedBalance(book)` / `lot.IsClosedAdjusted(book)` sum `Split.AdjustedAmount` and leave out
stock-split legs; use them for security lots (the raw `GetBalance` / `IsClosed` are wrong after a stock split). `OwnerKind`
(`"business.invoice"`, `"invest.lot"`) says which module owns a lot; a module only manages its own lots and
keeps lot policy (FIFO, gains, invoice links) in its own entities or in `lot.Slots`. The kernel clears
`LotId` when a split changes account and removes an account's lots when the account is deleted.

Indexed lookups: `book.FindSplit(id)`, `book.FindTransaction(id)`, `book.FindAccount(id)`,
`account.FindSplitByOnlineId(id)`, `book.Journal.ForTransaction(id)`. *Integration:*
`book.Prices.LookupDay(commodity, currency, DateOnly)` returns the stored forward-direction price of a calendar
day (`price.Date`), the duplicate key of price imports.

Files on disk go through a session, which takes the `.LCK` lock, writes atomically (temp file then
replace), keeps timestamped backups and prunes them by `RetentionPolicy`. The lock file is held open for
the life of the session and carries a session token: `BreakLock` only breaks a stale lock (never one held by
a live session), and `Save` fails with `Locked` if the lock is no longer this session's. Backups are named
`<file>.<UTC yyyyMMddHHmmss>[-N].bak` (never overwritten); `Save()` returns the backup path, or null when
none was made (`RetentionPolicy.None`). A malformed file always surfaces as `ErrorCode.DataCorrupt`.

```csharp
using var session = BookSession.Open(path, SessionOpenMode.Create, new BookSessionOptions { Clock = clock });
session.Book.CreateAccount("Assets", AccountType.Asset);
session.Save();
```

Open modes: `Normal`, `Create`, `Overwrite`, `ReadOnly`, `BreakLock`. A locked file throws
`ErrorCode.Locked`; a file written by a newer format version throws `ErrorCode.TooNew`.

### 4.5 Subscribe to events

```csharp
book.TransactionCommitted += (_, e) => Console.WriteLine($"{e.Kind} {e.Transaction.Description} by {e.User}");
book.TransactionDeleted   += (_, e) => { /* e.AffectedAccounts */ };
book.AccountChanged       += (_, e) => { };
book.AccountDeleting      += (_, e) => { /* e.Veto("still used by an invoice") */ };
book.EntityChanged        += (_, e) => { /* any module collection: Added / Modified / Removed */ };
book.DirtyChanged         += dirty => { };
```

Events are raised synchronously after the change has been applied (after commit, never during an edit).
Handlers must not throw; a handler that needs to prevent a change uses a veto.

*Review additions:*

```csharp
book.TransactionCommitting += (_, e) => { /* before a commit is applied: e.Transaction, e.Operation, e.Before; e.Veto(reason) */ };
book.TransactionDeleting   += (_, e) => { /* before any deletion, incl. account deletion and emptied edits; e.Veto(reason) */ };
book.TransactionApproving  += (_, e) => { /* e.Approver; e.Veto("four eyes") */ };
IReadOnlyList<string> why = book.GetDeleteVetoes(txn);   // asks the TransactionDeleting handlers without deleting: empty = nobody objects
book.SlotChanged           += (_, e) => { /* e.Owner, e.Key, old/new raw JSON */ };
```

* A veto throws `AccountingException(ErrorCode.Vetoed)` to the caller and nothing is changed (`Edit`,
  `Post`, `Void`, `Unvoid` roll back; `DeleteAccount` checks all vetoes before touching anything).
* `TransactionEventArgs` carries `Operation` (`TransactionOperation`: Create, Edit, Delete, Reconcile,
  Approve, ClearApproval, SetReadOnly, ClearReadOnly, Void, Unvoid, Reverse, ReversalLink, Metadata, Scrub,
  AccountMaintenance), `Before` (pre-image `JournalEntry`, null for a creation), `RemovedSplitIds`,
  `AddedSplitIds`, `AffectedAccounts` and `AffectedLotIds`. React to `Operation`, not to diffing.
* `AccountEventArgs` carries `Property`, `OldValue`, `NewValue`; for a removal caused by a merge
  `MergedInto` names the surviving account, as does `AccountDeletingEventArgs.MergedInto` (re-point
  references instead of vetoing).

### 4.6 Read the journal log

Every begin, commit, delete and rollback is appended to `book.Journal` with a before/after split image,
the acting user and the time. The journal is append-only and is saved with the book.

*Review additions.* Transaction records carry a structured `Operation` plus the approval, read-only, void,
closing, due-date, document-reference, reversal and original-entry fields, and per split `LotId`,
`OnlineId`, `IsStockSplit`. Single-field system edits (reconcile, approve, read-only, metadata) write only
the Commit record (handlers still get the pre-image in `e.Before`). Master data is journaled by the kernel
as event records (`Kind == Event`) with `Category`, `EntityId`, `Property`, `OldValue`, `NewValue`:
`account.added|changed|removed`, `commodity.added|changed|removed`, `price.added|removed`, `prices.pruned`,
`entity.added|changed|removed` (message = discriminator), `slots.changed` (message = `book`, `account`,
`transaction`, `split` or the discriminator), `journal.sink-failed`. Modules record their own field-level
changes with `RecordEvent(category, message, entityId, property, oldValue, newValue)`. A failing sink or
`Appended` handler never breaks a commit: the sink is detached, the failure is journaled and
`Journal.SinkFailed` is raised. All text written by the kernel is culture-invariant.

```csharp
foreach (var entry in book.Journal.ForTransaction(txn.Id))
    Console.WriteLine($"{entry.Sequence} {entry.Kind} {entry.Timestamp:u} {entry.User} {entry.Description}");

book.Journal.RecordEvent("docs", "example ran", v.Id);   // module-defined audit event
book.Journal.Appended += entry => { };                    // live feed
```

`TsvJournalSink` (attached by `BookSession` when `WriteJournalLog` is on) mirrors entries to a
tab-separated log file next to the book. Custom sinks implement `IJournalSink`.

### 4.7 User attribution

```csharp
book.CurrentUser = "alice";          // set by the host after sign-in; default "system"
// txn.EnteredBy / EnteredAt         set on first commit
// txn.ModifiedBy / ModifiedAt       set on every commit
book.CurrentUser = "bob";
txn.Approve();                       // ApprovedBy = "bob", ApprovedAt = clock.Now
```

**Multi-user hosts (*review*).** `book.CurrentUser` is only the default. A server never assigns it per
request; it runs every unit of work through the gate, which serialises access and scopes the user:

```csharp
book.Execute("alice", b => b.Post(date, "Groceries", (food, 45), (bank, -45)));   // write, attributed to alice
Rational balance = book.Read(b => bank.Balance);                                  // consistent read
using (book.ActAs("bob")) txn.Approve();                                          // scope only (caller already holds the gate)
```

`ActAs` is per async-flow and nests. The kernel is **not** thread-safe on its own: all access to a shared
book, reads included, goes through `Execute`/`Read` (or `lock (book.SyncRoot)`); open and close an edit
inside one `Execute` call. Module services take the acting user from `book.CurrentUser` and never set it.

Accounts and module entities carry the same Entered/Modified stamps. An ordinary edit of an approved
transaction clears the approval. `DocumentReferences` attach external evidence to a transaction.

### 4.8 Integrity checks

```csharp
ScrubReport report = Scrubber.Run(book, dryRun: true);   // findings only; dryRun: false repairs
```

Findings (`ScrubFinding`: kind, severity, message, entity ids) cover orphan splits, imbalances,
currency problems, placeholder accounts with splits, duplicate sibling names and similar.

## 5. Conventions

**Sign convention.** Amounts are stored raw: positive = debit, negative = credit. A transaction balances
when its split values sum to zero. Display reversal for credit-normal accounts is a presentation concern
(`Account.ToDisplaySign`, `Book.SignReversal`).

**Numbers.** All quantities are `Rational` (exact, `BigInteger` numerator/denominator, denominator
preserved). Never use `double` or `decimal` for stored amounts. Split values are rounded to the
transaction currency fraction and amounts to the account SCU, half-up, on assignment. Operations that
need a specific denominator take a `RoundingMode`; `RoundingMode.Never` throws `ErrorCode.Remainder`
when rounding would be required.

**Dates and time.** Posted dates are `DateOnly`; timestamps are `DateTimeOffset`. Nothing in the kernel
or in a module reads the system clock directly: take the time from `book.Clock` (`IClock`). Tests use
`ManualClock`. "As of" dates are inclusive. A price's calendar day is `price.Date`, taken from the price's
own offset, never from the host's time zone. Format dates and numbers for storage, logs and messages with
`CultureInfo.InvariantCulture` (ISO `yyyy-MM-dd`).

**Errors.** Rule violations throw `AccountingException` carrying an `ErrorCode` (`ReadOnly`,
`NotEditing`, `IncompatibleAccountType`, `Duplicate`, `Locked`, `TooNew`, `DataCorrupt`, ...). Modules
throw the same type for domain errors and reserve `ArgumentException` and friends for programming
mistakes. Callers switch on `Code`, never on message text.

**Editing.** Transaction and split setters require an open edit (`BeginEdit`/`Edit`); a failed commit
leaves the edit open so the caller can fix it or call `Rollback`, which restores the snapshot. The
convenience forms (`Edit`, `EditMetadata`, `Post`, `Void`, `Unvoid`, `Reverse`) roll back themselves.

**Naming.** Projects and namespaces are `AccountingSoftware.<Module>`; tests are
`AccountingSoftware.<Module>.Tests` with snake-cased sentence-style test names. Module discriminators,
slot keys, counters and journal categories are lower-case and prefixed with the module name
(`business.invoice`). Public kernel API carries XML documentation.

**Persistence.** JSON via System.Text.Json only. The file carries `format` and `formatVersion`
(`BookSerializer.FormatVersion`). Commodities are referenced by unique name `NAMESPACE::MNEMONIC`;
unmodified ISO currencies are not written (their ids are deterministic). `Serialize` writes committed state
only (open edits are saved as their pre-image). The audit journal is part of the book file by design.

**Dependencies.** No third-party packages in `src` beyond the framework; test projects use xunit.

## 6. Deliberate differences from GnuCash

* Account commodity and SCU cannot be changed once the account has splits (no silent re-rounding).
* Placeholder accounts and duplicate sibling names are reported by the scrubber rather than blocked.
* Read-only rules are enforced by the kernel with an explicit, journaled override rather than by the UI.
* Lots, scheduled-transaction templates, business documents, reconcile statement info and quote
  retrieval are module concerns and are stored through collections and slots.

*Integration addition:* `Book.GetDeleteVetoes(transaction)` raises `TransactionDeleting` for a transaction without
deleting it and returns the veto reasons (empty when nothing objects, when the book is loading or the transaction is
already deleted). A module that has to delete several transactions as one operation asks first and refuses up
front, instead of failing half-way (used by `Investments.LotService`). Test:
`KernelReviewTests.A_module_can_ask_in_advance_whether_a_delete_would_be_vetoed`.
