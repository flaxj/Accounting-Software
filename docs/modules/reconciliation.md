# AccountingSoftware.Reconciliation

Reconciliation, register helpers, book set-up, accounting periods, loans and the financial calculator.
Everything here is UI-free: services take a kernel `Book` and return plain records the Blazor UI can bind to.

```csharp
using AccountingSoftware.Core;
using AccountingSoftware.Reconciliation;

ReconciliationModule.Register();   // once at start-up, BEFORE loading any book (idempotent)
```

`Register()` registers the module's persisted entities (`ReconcileHistoryEntry`, `Loan`, `PeriodCloseRecord`) and a
book initializer that enforces the period lock. Without it a saved book cannot be loaded with its module data.

Conventions

- Money is `Rational` (exact). `double` appears only in `FinancialMath` / `FinancialCalculator`.
- Raw amounts: positive = debit. Members ending in `Display` are sign-flipped for reverse-balance accounts
  (credit cards, liabilities, income, equity) and are what the user should see and type.
- Errors are `AccountingException` with an `ErrorCode`; the `Message` is fit to show to the user.
- Services are cheap, stateless wrappers: create them per component (`new RegisterService(book)`).

| Area | Types |
|---|---|
| Reconcile | `ReconciliationService`, `ReconcileSession`, `ReconcileTotals`, `StatementInfoStore`, `ReconcilePreferences`, `AutoClear` |
| Register | `RegisterService`, `RegisterView`, `RegisterRow`, `RegisterOptions`, `TransferRequest` |
| Find | `TransactionSearch`, `FindCriterion`, `FindRequest` |
| Expressions | `ExpressionParser`, `ExpressionResult` |
| Set-up | `AccountTemplateService`, `HierarchyPlan`, `NewBookSetup`, `OpeningBalances`, `AccountRenumberer` |
| Periods | `AccountingPeriods`, `PeriodLock`, `PeriodCloseAssistant` |
| Loans / TVM | `LoanAssistant`, `Loan`, `FinancialCalculator`, `FinancialMath`, `Amortization` |

---

## 1. Reconciliation

### Start dialog

```csharp
var svc = new ReconciliationService(book);
ReconcileDefaults d = svc.GetDefaults(account);
// d.StatementDate, d.EndingBalanceDisplay  -> pre-fill the dialog
// d.CanIncludeChildren / d.IncludeChildren -> "Include sub-accounts" check box
// d.InterestKind (InterestEntryKind: None | Payment | Charge) -> show "Enter Interest Payment/Charge..." button
// d.FromPostponed                           -> values come from a postponed session

// when the user changes the date, refresh the suggested balance:
Rational shown = svc.SuggestedEndingBalanceDisplay(account, newDate, includeChildren);   // display sign -> ending-balance box
// svc.SuggestedEndingBalance(...) returns the same balance in RAW sign (negative for a credit card that owes money);
// only pass that one to Begin with balanceIsDisplaySign: false. Begin's default expects the display-sign value.
int daysAhead = svc.DaysAfterToday(newDate);     // > 0: warn "statement date is in the future"
```

Interest / bank charge helper (posts immediately, split in the reconciled account is created cleared-ready):

```csharp
svc.EnterInterest(account, interestIncomeAccount, Rational.Parse("1.25"), statementDate);
StatementInfoStore.SetAutoInterest(account, true);   // "open this dialog automatically next time"
```

### Reconcile window

```csharp
ReconcileSession s = svc.Begin(account, statementDate, endingBalanceAsTyped, includeChildren);

foreach (ReconcileRow row in s.Debits)  { /* row.Date, row.Num, row.Description, row.Amount, row.Marked */ }
foreach (ReconcileRow row in s.Credits) { ... }

svc.Toggle(s, row.Split.Id);                     // click on the R column
svc.SetMarked(s, selectedIds, marked: true);     // "Reconcile selection" / "Unreconcile selection"
svc.SetAllMarked(s, true, upToStatementDateOnly: true);

ReconcileTotals t = svc.GetTotals(s);
// t.StartingDisplay, t.EndingDisplay, t.ReconciledDisplay, t.DifferenceDisplay, t.IsBalanced
// t.Debits / t.Credits = totals of the marked rows per column
```

Nothing is written to the book while marking. Call `s.Refresh()` (or just `GetTotals`) after the user edited
transactions elsewhere; marks survive for rows that are still candidates. `s.HasChanges` drives the
"discard changes?" prompt; dropping the session is Cancel.

```csharp
svc.ChangeStatement(s, newDate, newEndingBalance, includeChildren);   // "Reconcile Information..."
svc.CreateBalancingEntry(s);              // "Balance": posts the difference against Orphan/Imbalance (or a given account)

if (!t.IsBalanced && !userConfirmedUnbalanced) return;
ReconcileFinishResult r = svc.Finish(s, allowUnbalanced: userConfirmedUnbalanced);
// r.ReconciledCount; r.PaymentSuggestion != null for a credit card with a balance owing:
//   offer the transfer dialog pre-filled with r.PaymentSuggestion (CreditCard, Amount, FromAccount)

svc.Postpone(s);                          // marked rows become cleared; date/balance remembered for next time
                                          // Begin with the same statement date marks them again, including rows
                                          // dated after the statement date
```

`Finish` throws an `AccountingException` (`ErrorCode.InvalidState`) when the difference is not zero and
`allowUnbalanced` is false.

### Auto-clear

```csharp
if (svc.Preferences.EnableAutoClear)
{
    AutoClearResult result = svc.SuggestAutoClear(s);
    if (result.Error == AutoClearError.None) svc.ApplyAutoClear(s, result);   // marks the rows in the session
    else ShowMessage(svc.DescribeAutoClear(s, result));                       // ambiguous / unreachable / timeout
}

// outside a session ("Auto-clear" from the register):
var r2 = AutoClear.FindSplits(account, targetClearedBalanceRaw, endDate);
if (r2.Error == AutoClearError.None) AutoClear.Apply(r2.Splits);              // sets them cleared
```

The search is bounded by `AutoClearOptions { TimeLimit, MaxNodes }` and never blocks longer than `TimeLimit`
(default 5 s); run it on a background task for large accounts.

### Statement info, history, undo

```csharp
StatementInfo info = StatementInfoStore.Read(account);
// info.LastDate, info.LastBalance (raw), info.PostponeDate, info.PostponeBalance,
// info.IncludeChildren, info.IntervalMonths/Days, info.AutoInterest   -- readable by any module

foreach (ReconcileHistoryEntry h in svc.GetHistory(account))       // oldest first; reverse for a "latest on top" list
{
    // h.Kind (Finished | Postponed | Undone - render undone entries as struck out), h.StatementDate, h.StartingBalance, h.EndingBalance, h.Difference
    var splits = svc.GetHistorySplits(h);
}
svc.UndoLast(account);      // un-reconciles the last finished statement and restores the previous statement info
                            // (last date, last balance and the statement interval as it was before that session started)
```

Preferences (book-wide): `ReconcilePreferences.Load(book)`, `(prefs with { CheckCleared = false }).Save(book)`.

---

## 2. Register

```csharp
var reg = new RegisterService(book);
RegisterOptions opts = reg.LoadOptions(account);                 // per-account saved filter/sort/style
RegisterView view = reg.Load(account, opts);

// header: view.DebitLabel / view.CreditLabel ("Deposit"/"Withdrawal", "Payment"/"Charge", ...), view.Actions
// footer: view.EndingBalance, view.PresentBalance, view.ClearedBalance, view.ReconciledBalance (raw; use account.ToDisplaySign)
// blank row: view.BlankTransactionDate, view.BlankTransactionCurrency
foreach (RegisterRow row in view.Rows)
{
    // row.Date, row.Num, row.Description, row.Transfer ("-- Split Transaction --" for multi-split),
    // row.ReconcileState, row.Debit, row.Credit, row.BalanceDisplay, row.IsFuture, row.IsReadOnly, row.ReadOnlyReason
    // row.Lines: every split (journal / expanded view): Account, Memo, Action, Debit, Credit
}
```

- `RegisterOptions`: `IncludeSubAccounts`, `Style` (Ledger / AutoLedger / Journal), `DoubleLine`, `Status`
  (reconcile flags), `From`/`To`, `Sort` (`RegisterSort`), `ReverseOrder`. Persist with `reg.SaveOptions(account, opts)`.
- `row.Balance` is the true account balance after the row (standard order); `row.RunningBalance` is the running
  total of the rows shown (differs when a filter hides rows). With mixed commodities in a sub-account view both are null.
- `reg.LoadGeneralJournal(opts)` lists every transaction; `reg.LoadSearchLedger(splits)` shows find results.
- `view.FirstFutureRowIndex` is where to draw the "today" divider (-1 when not date-sorted).

### Entering transactions

```csharp
// description field lost focus on the blank row:
QuickFillTransaction? q = reg.FindAutoCompleteTransaction(account, typedDescription);
if (q is not null)
{
    Transaction draft = reg.CreateFromQuickFill(q, date, num, account);   // OPEN transaction: edit, then Commit()/Rollback()
    // q.FocusCredit tells which amount cell to focus
}

IReadOnlyList<string> hints = reg.Complete(RegisterField.Description, "sup", account);   // type-ahead, most recent first
reg.Complete(RegisterField.Transfer, "Expenses:");                                       // account paths

// Num column
string? next = reg.NextNumber(account);                    // account's last number + 1, zero padding kept
if (RegisterService.IsNumAccelerator(key))                 // + - = _ ] } [ {
    numText = RegisterService.ApplyNumAccelerator(numText, key, next) ?? numText + key;
reg.RecordNumber(account, numText);                        // after commit: remembers a numeric Num as the last number
```

Amount cells accept arithmetic (see section 4): `ExpressionParser.ForBook(book).EvaluateAmount(text, account.Scu)`.

Unbalanced transaction on leaving the row:

```csharp
var (choices, @default) = reg.RebalanceOptions(openTxn, account);
if (choices.Count > 0)
{
    RebalanceChoice c = await AskUser(choices, @default);
    if (!reg.ApplyRebalance(openTxn, c, account)) return;   // Manual: stay on the transaction
}
openTxn.Commit();
```

`ApplyRebalance` throws `InvalidState` for `AdjustCurrentAccount` / `AdjustOtherAccount` when `RebalanceOptions` does not
offer them for that transaction and register account (multi-currency transactions, more than two splits, no register
account): always pass a choice taken from the list just returned, never a remembered one.

Before letting the user change a cell:

```csharp
EditGuard g = reg.CheckEdit(txn, split, RegisterField.Debit);
if (!g.Allowed) { Show(g.Message); return; }                       // read-only / closed period
if (g.Confirmation != EditConfirmation.None && !await Confirm(g.Message)) return;
// when confirmed and g.SplitToUnreconcile != null:
reg.EditAndUnreconcile(txn, t => { /* apply the edit */ }, new[] { g.SplitToUnreconcile });
```

Other helpers

```csharp
var check = reg.ValidateTransferAccount("Expenses:Nope");   // check.Account == null, check.Exists == false -> offer "create account?"
Transaction copy = reg.Duplicate(txn, newDate, reg.SuggestDuplicateNumber(txn, account), account);

reg.Transfer(new TransferRequest { From = bank, To = savings, Amount = Rational.Parse("250"), Description = "To savings" });
// different commodities: also give ToAmount or ExchangeRate (to-units per from-unit).
// The from account must be a currency account (InvalidArgument "You can't transfer from a non-currency account...");
// to sell a security, enter the transaction in the register instead.
// Price side effect: with different commodities the rate is stored in book.Prices for the transaction date
// (PriceSource.TransferDialog). A same-day price of the pair from a more preferred source (price editor, quote,
// user price) or one equal to six decimals is kept, otherwise it is replaced. Securities are priced in the
// currency; of two currencies the non-default one is priced in the book default currency.
// Not implemented: the euro-zone legacy-currency exception and the "Fetch Rate" online quote.

StockRecalc r = RegisterService.ResolveSharesPriceValue(shares, price, value,
    sharesChanged, priceChanged, valueChanged, shareFraction, valueFraction);
// r.NeedsChoice -> ask which of Shares/Price/Value to recalculate (r.DefaultChoice), then call again with that choice
```

---

## 3. Find transactions

```csharp
var find = new TransactionSearch(book);
FindResult res = find.Find(FindRequest.All(
    FindCriterion.Text(FindField.Description, "bakery"),
    FindCriterion.DateBetween(FindField.DatePosted, from, to),
    FindCriterion.Number(FindField.Value, CompareOp.GreaterOrEqual, Rational.Parse("50"), SignMatch.Credit)));

RegisterView ledger = new RegisterService(book).LoadSearchLedger(res.Splits);
```

- Criteria: `Text` (Description, Notes, Memo, DescriptionNotesOrMemo, Number, Action; contains / equals / regex,
  optional case sensitivity), `Date`, `DateBetween`, `Number` (Value, Shares, SharePrice), `Reconcile`,
  `ClosingEntries`, `Balanced`, `Account`, `AllAccounts`.
- `FindRequest.All(...)` = all criteria must match, `FindRequest.Any(...)` = any.
- Search modes for a second search in the same window: `request with { Mode = SearchMode.RefineCurrent }` etc.,
  passing the previous `res.Query` as `current`.
- Opened from a register: pass `scope: find.RegisterQuery(account)` so results stay inside that register.
- `find.NumberLabels` gives the right captions for the Number/Action fields ("Transaction Number" / "Number/Action"
  when the book uses the split action as number).

---

## 4. Expression parser

```csharp
var parser = ExpressionParser.ForBook(book);                 // loads saved variables
ExpressionResult r = parser.Evaluate("(12.50 + 3) * 2");
if (r.Error == ExpressionError.None) Use(r.Value);           // Rational, exact
else Show(r.Message, r.ErrorPosition);                       // caret position of the problem

Rational amount = parser.EvaluateAmount("100/3", 100);     // rounded half-up to the account fraction; invalid text gives 0
bool ok = parser.TryEvaluate(text, out Rational value);
parser.Evaluate("rate = 5/100"); parser.SaveVariables(book); // variables persist with the book
```

Operators `+ - * /`, parentheses, unary minus, variables and assignment, functions with `:` as the argument
separator: `pmt(rate : nper : pv : fv : type)`, `ipmt`, `ppmt`, `abs`, `min`, `max`, `round`. Pass
`ExpressionNumberFormat.FromCulture(culture)` for locale decimal/group separators. Your own functions:
`parser.RegisterFunction("name", args => ...)`.

---

## 5. New book and account templates

```csharp
IReadOnlyList<AccountTemplate> all = AccountTemplateService.List();      // Id, Title, ShortDescription, LongDescription, Roots
var selected = AccountTemplateService.DefaultSelection();                // pre-ticked ("Common Accounts")

HierarchyPlan plan = AccountTemplateService.Merge(book, selected);       // merged tree for the review page
foreach (HierarchyNode n in plan.AllNodes)
{
    // n.FullPath, n.Type, n.Placeholder (editable), n.Disposition (CreateNew | UseExisting),
    // n.CanHaveOpeningBalance, n.SetOpeningBalance("1,250.00") / n.OpeningBalance (display sign)
}
HierarchyResult result = AccountTemplateService.Apply(plan, openingDate);
// result.CreatedAccounts, result.ExistingAccounts, result.OpeningTransactions
```

One call for scripted set-up or tests:

```csharp
NewBookResult nb = NewBookSetup.Create(new NewBookOptions
{
    Currency = "EUR",
    TemplateIds = new[] { "common", "homeown" },
    OpeningBalances = new Dictionary<string, Rational> { ["Assets:Current Assets:Checking Account"] = Rational.Parse("1500") },
});
Book book = nb.Book;
```

Template ids: `common`, `checkbook`, `business`, `full`, `brokerage`, `retiremt`, `spouseretire`, `cdmoneymkt`,
`fixedassets`, `carloan`, `eduloan`, `homeloan`, `otherloan`, `homeown`, `renter`, `childcare`, `spouseinc`,
`nonprofit`, `vat`. `AccountTemplateService.Parse(text)` reads additional templates in the same text format.

Related helpers

```csharp
OpeningBalances.Post(account, Rational.Parse("500"), date);          // "Opening Balance" against Equity:Opening Balances
AccountRenumberer.Renumber(parent, prefix: "10", interval: 10);     // "Renumber sub-accounts": codes 10-10, 10-20, ...
```

---

## 6. Accounting periods and closing

```csharp
AccountingPeriods.SetFiscalYearEnd(book, new FiscalYearEnd(3, 31));
DateRange q = AccountingPeriods.Resolve(book, AccountingPeriodKind.QuarterPrev);   // q.Start, q.End
AccountingPeriods.SetWindow(book, new AccountingPeriodWindow(
    new PeriodBound(Relative: AccountingPeriodKind.FiscalYear), null));            // default report/summary-bar period
var (start, end) = AccountingPeriods.ResolveWindow(book);
```

Close assistant

```csharp
var closer = new PeriodCloseAssistant(book);
DateOnly suggested = closer.SuggestClosingDate(PeriodRecurrence.Yearly);   // last close + 1 period, or first transaction + 1 year
// a month-end close proposes the end of the target month (02-28 -> 03-31); PeriodRecurrence.OccurrenceKeepingMonthEnd
PeriodClosePreview p = closer.Preview(suggested);
// p.CanClose / p.Errors, p.TransactionsInPeriod, p.AccountCount, p.DefaultTitle, p.PreviousClosingDate -> summary page

PeriodCloseRecord rec = closer.Close(new PeriodCloseRequest
{
    ClosingDate = suggested, Title = "FY2026", Notes = "", LockPeriod = true,
    // IncomeEquity / ExpenseEquity default to Equity:Retained Earnings (created when missing)
});
closer.CloseAll(firstClosingDate, PeriodRecurrence.Quarterly);   // every outstanding period up to today
closer.Reopen(rec);                                              // latest close only: removes closing entries, restores the lock
```

Period lock: after a locked close, committing or deleting a transaction dated on or before the lock date fails
with `ErrorCode.Vetoed` (the message names the closed period). Registers show such rows as read-only.

```csharp
DateOnly? locked = PeriodLock.GetLockDate(book);
using (PeriodLock.Override(book, "auditor correction")) { /* edits in the closed period */ }
```

The lock is a veto, so it also holds against calls that pass the kernel's `overrideReadOnly: true` (modules do so
internally, for example when a document is unposted): the read-only override of another module's API never lifts
the period lock, only `PeriodLock.Override` does. `Book.GetDeleteVetoes(txn)` tells in advance whether a delete
would be refused.

The override is journaled in, and applies to, the given book only (for the current async flow); other books open in
the same flow stay locked.

---

## 7. Loans and the financial calculator

### Calculator (five TVM variables)

```csharp
var calc = new FinancialCalculator          // defaults: 12 payments/year, 8.5 %, PV 15000, PMT -400
{
    Periods = 360, Rate = 6.0, PresentValue = 100000, FutureValue = 0, Payment = null,
    CompoundingFrequency = 12, PaymentFrequency = 12, DiscreteCompounding = true, BeginningOfPeriod = false,
};
IReadOnlyList<string> problems = calc.Validate(TvmVariable.Payment);
if (problems.Count == 0) { double pmt = calc.Calculate(TvmVariable.Payment); }   // -599.55; also stored in calc.Payment
AmortizationSchedule sched = calc.Amortize(firstPayment);
// sched.Rows: Period, Date, Payment, Interest, Principal, Balance; sched.TotalPayments, sched.TotalInterest
```

`FinancialFrequency.All` lists the frequency choices for the two combo boxes. Exact schedules without the
calculator object: `Amortization.Build(principal, annualRatePct, periods, ...)`. Raw functions: `FinancialMath`.

### Loan / mortgage assistant

```csharp
var loans = new LoanAssistant(book);
Loan loan = loans.NewLoan();                 // pre-filled defaults incl. the four escrow-style options
loan.Name = "House";
loan.PrimaryAccountId = mortgage.Id;
loan.Principal = Rational.Parse("100000");
loan.InterestRate = Rational.Parse("6");
loan.NumPeriods = 30; loan.PeriodSize = LoanPeriodSize.Years;
loan.RepayFromAccountId = bank.Id;
loan.RepayInterestAccountId = interestExpense.Id;

IReadOnlyList<string> errors = loans.Validate(loan);          // show per page; empty = OK
IReadOnlyList<LoanScheduleRow> preview = loans.Preview(loan); // review page: Date, Payment, Principal, Interest, Options, Total
loans.Save(loan);                                             // persisted with the book

// Scheduled transactions: this module does not reference Scheduling. Hand the plans to the Scheduling module:
foreach (LoanScheduledTransactionPlan plan in loans.BuildPlans(loan))
{
    // plan.Name, plan.Recurrence, plan.StartDate, plan.LastOccurrence, plan.RemainingOccurrences,
    // plan.EndDate, plan.InstanceCounter,
    // plan.Transactions[n].Splits: AccountId, Memo, DebitFormula / CreditFormula (expression-parser formulas using i = instance number)
}

// or post a payment directly (exact amounts for that instalment):
IReadOnlyList<Transaction> posted = loans.PostPayment(loan);  // next instalment; advances loan.LastPostedInstance
```

Final instalment: `ComputePayment`, `Preview` and `PostPayment` true up the last payment (principal = loan amount minus
all earlier principal parts, payment = that principal + interest), so the principal column adds up to
`loan.Principal` and the loan account ends at exactly zero; the last payment therefore differs from the regular one
by a few cents (100000 at 6 % over 360 months: 599.78 instead of 599.55). Limitation: the formula texts in
`BuildPlans` (`pmt`/`ppmt`/`ipmt`) are per-instance closed forms and cannot express this correction, so scheduled
transactions created from the plans leave a rounding residual of a few cents on the loan account after the last
occurrence. The Scheduling UI should post the last occurrence through `PostPayment` (or let the user correct it).

---

## Persistence summary

| Data | Where |
|---|---|
| Last statement date/balance, postponed statement, include-children, interval | account slots (`WellKnownSlots.Reconcile*`) |
| Auto-interest flag, register options | account slots (`ReconciliationModule.Slots`) |
| Preferences, expression variables, fiscal year end, period window, lock date | book slots |
| Reconcile history, loans, period-close records | module entities (`book.Collection<T>()`) |

All of it round-trips through `BookSerializer` as long as `ReconciliationModule.Register()` ran before loading.
