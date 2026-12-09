# Scheduling module

`AccountingSoftware.Scheduling` (namespace of the same name, depends on Core only): recurrences, scheduled
transactions with the "since last run" workflow, and budgets. Tests: `tests/AccountingSoftware.Scheduling.Tests`.

| File | Contents |
|---|---|
| `SchedulingModule.cs` | `Register()`, discriminators, slot names, account hooks |
| `Recurrence.cs` | `Recurrence`, `PeriodType`, `WeekendAdjust` |
| `Formula.cs` | `Formula` (amount expressions) |
| `ScheduledTransaction.cs` | `ScheduledTransaction`, `TemplateTransaction`, `TemplateSplit`, `SxTemporalState`, `SxEndType`, `QuickFrequency` |
| `SxInstanceModel.cs` | `SxInstanceModel`, `SxInstances`, `SxInstance`, `SxVariable`, `SxInstanceState`, `SxSummary`, `SxApplyResult`, `SxCreationError` |
| `ScheduledTransactionService.cs` | `ScheduledTransactionService`, validation types, `SxDefaults`, `UpcomingOccurrence`, `CashFlowProjection`, `SinceLastRunResult` |
| `Budget.cs`, `BudgetService.cs` | `Budget`, `BudgetEntry`, `BudgetService`, totals and report records |

## Start-up, threading, attribution

```csharp
SchedulingModule.Register();                       // once at start-up, idempotent (the services call it too)
var sx      = new ScheduledTransactionService(book);   // cheap, stateless: create per request
var budgets = new BudgetService(book);
```

* Entities are stored in `book.Collection<ScheduledTransaction>()` (`sched.sx`) and `book.Collection<Budget>()`
  (`sched.budget`) and are saved with the book file.
* The services never set the user. Run every call through `book.Execute(user, b => ...)` / `book.Read(...)`.
* **After changing properties of an entity directly, call `sx.Update(entity)` / `budgets.Update(budget)`**:
  that stamps `ModifiedBy/At`, marks the book dirty and raises `EntityChanged`. Service methods that change
  data do this themselves.
* Domain errors are `AccountingException` (mostly `InvalidArgument`, `InvalidState`, `NotFound`, `Vetoed`).
* All money is `Rational`. Dates are `DateOnly`; "today" comes from `book.Clock`.

Module hooks installed on every book: deleting an account that a scheduled-transaction template posts to is
vetoed (`ErrorCode.Vetoed`; list the users with `sx.GetReferencing(account)`); budget amounts of a deleted
account are removed; when duplicate accounts are merged, template splits and budget amounts move to the survivor.

## Recurrences

```csharp
var monthly   = Recurrence.Create(1, PeriodType.Month, new DateOnly(2024, 1, 31));           // 31st, or last day
var quarterly = Recurrence.Create(3, PeriodType.Month, new DateOnly(2024, 1, 15));
var payday    = Recurrence.Create(1, PeriodType.EndOfMonth, new DateOnly(2024, 1, 31), WeekendAdjust.Back);

DateOnly? next = monthly.NextInstance(new DateOnly(2024, 1, 31));    // 2024-02-29; null only for Once after its date
DateOnly third = monthly.NthInstance(3);                              // 2024-04-30 (0 = the start date)
var (from, to) = quarterly.PeriodBounds(0);                           // 2024-01-15 .. 2024-04-14, both inclusive
string text    = Recurrence.ToCompactString(new[] { monthly });       // "Monthly: 31"
DateOnly? first = Recurrence.NextInstance(new[] { monthly, quarterly }, reference);   // composite: earliest member
```

* `PeriodType`: `Once, Day, Week, Month, EndOfMonth, NthWeekday, LastWeekday, Year`. `WeekendAdjust`: `None, Back`
  (previous Friday), `Forward` (next Monday).
* `Create` normalises: `Once` gets multiplier 0, everything else at least 1; `EndOfMonth` moves the start to the
  last day of its month; `LastWeekday` moves it to the last such weekday; an `NthWeekday` start in the fifth week
  becomes `LastWeekday`; weekend adjustment survives only on `Month`, `EndOfMonth`, `Year`.
* `Recurrence` is an immutable record (value equality). If you build one with an object initializer, call
  `Normalize()`; the services do that when a scheduled transaction or budget is saved.
* `NextInstance(reference)` is strictly after the reference. `Recurrence.Compare` sorts by frequency.
* Compact strings are English ("None", "Once", "Daily", "Weekly: -M-W-F-", "Monthly: 15", "Monthly: last Fri",
  "Monthly: 2nd Tue", "Monthly: last day", "Semi-monthly: 1, 15", "Yearly", suffix " (xN)"). Build localised
  text from the fields if needed.

## Formulas

Template split amounts are expressions evaluated exactly:

```csharp
var f = Formula.Parse("hours * 20 + 2.50");
f.Variables;                                                         // ["hours"]
Rational v = f.Evaluate(new Dictionary<string, Rational> { ["hours"] = 8 });   // 162.5
bool ok = Formula.TryParse(userInput, out var formula, out string? error);    // for editor validation
```

Syntax: numbers with `.` as decimal separator (parse localised input in the UI), `+ - * / ^`, parentheses,
identifiers (letters, digits, `_`), functions `abs(x) min(a,b,..) max(a,b,..) round(x[,places]) floor(x) ceil(x)`
and the loan functions `pmt(rate, nper, pv[, fv])`, `ipmt(rate, per, nper, pv[, fv])`, `ppmt(...)` (spreadsheet
sign convention, payments at period end, exact). Arguments are separated by `,` or `;`. An empty formula is 0.
A fractional exponent is the only floating-point operation. The predefined variable `i` is the instance number.

## Scheduled transactions

### Create and edit

```csharp
var rent = sx.Create("Rent", new DateOnly(2024, 1, 1),
    Recurrence.Create(1, PeriodType.Month, new DateOnly(2024, 1, 1)),
    new TemplateTransaction { Description = "Rent", Num = "", Notes = null }
        .Debit(rentAccount, "1000", memo: "flat")
        .Credit(bank, "1000"));

rent.AutoCreate = true;            // create without asking
rent.AutoCreateNotify = true;      // ...but show the result (cleared automatically when AutoCreate is off)
rent.AdvanceCreateDays = 3;        // create 3 days before the due date
rent.AdvanceRemindDays = 7;        // remind 7 further days ahead
rent.EndAfter(24);                 // or EndOnDate(date) / EndNever(); read back with EndType
sx.Update(rent);
```

`ScheduledTransaction` fields: `Name`, `Schedule` (list of recurrences, earliest wins, empty = never),
`StartDate`, `EndDate`, `LastOccurrence`, `TotalOccurrences`/`RemainingOccurrences` (0 = no cap), `InstanceCount`,
`Enabled`, `AutoCreate`, `AutoCreateNotify`, `AdvanceCreateDays`, `AdvanceRemindDays`, `Templates`, `Deferred`
(postponed instances), `ScheduleSummary`, `EndType`. Setters validate (remaining above total, negative days throw
`InvalidArgument`). `StartDate` and `EndDate` can be set in any order; an end date before the start date is
rejected by `EndOnDate(date)` and by the service's `Add`/`Update` (`InvalidArgument`) and reported by `Validate`
(`InvalidEnd`), never by the property setter, so a book file always loads. With an end date the occurrence cap is
not consulted.

When the start date is a Saturday or Sunday and a recurrence uses `WeekendAdjust.Back`, the first occurrence is the
Friday before the start date (start Saturday 15 June, monthly: 14 June, then 15 July). It is the only case in which
an occurrence is dated before `StartDate`.

Every mutating service method (`ScheduledTransactionService.Add/Update/Delete/Defaults`, `BudgetService.SetValue/
SetDisplayValue/SetNote/EstimateFromHistory/ApplyToAllPeriods/SetDefault/Delete`) throws `ErrorCode.ReadOnly` on a
read-only book before touching the entity, so the in-memory objects keep showing what is in the file.

A `TemplateTransaction` has `Description`, `Num`, `Notes`, `Currency` (unique name such as `CURRENCY::USD`, null =
book default) and `Splits`; a `TemplateSplit` has `AccountId`, `Memo`, `Action`, `DebitFormula`, `CreditFormula`.
A scheduled transaction may have several templates: each instance creates one transaction per template.
Templates are plain data inside the entity (there are no hidden template accounts).

Service members: `All`, `Find(id)`, `FindByName`, `Add`, `Create`, `Update`, `Delete`, `NewWithDefaults(name)`,
`Defaults` (book-wide `SxDefaults`: auto-create, notify, advance days), `GetReferencing(account)`,
`GetCreatedTransactions(sx)`, `GetVariableNames(sx)`.

### Editor validation

```csharp
foreach (var issue in sx.Validate(draft))
    if (issue.Severity == SxIssueSeverity.Error) ShowError(issue.Message);      // must fix
    else AskUser(issue.Message);                                                // "save anyway?"
```

`SxIssueCode`: `InvalidAccount`, `InvalidFormula`, `NameRequired`, `AutoCreateWithVariables`,
`AutoCreateMultiCommodity`, `AutoCreateWithoutSplits`, `InvalidEnd` (errors); `Unbalanced`, `DuplicateName`,
`NeverRuns` (confirmations). The balance check sums debit and credit formulas per template, with five rounds of
random values when variables are present. `Validate` works on entities that are not yet added.

### From an existing transaction

```csharp
var gym = sx.CreateFromTransaction(txn, QuickFrequency.Monthly, startDate: new DateOnly(2024, 4, 1),
                                   end: SxEndType.AfterOccurrences, occurrences: 12);
```

Name and description come from the transaction, each split becomes a template split (positive value = debit
formula), `InstanceCount` starts at 1 and the book `Defaults` apply. Refused (`InvalidState`) while the
transaction is open for editing. `QuickFrequency`: `Daily, Weekly, BiWeekly, Monthly, Quarterly, Annually`.

### Since last run

```csharp
var run = sx.RunSinceLastRun();                 // on book open (if the user wants) or on demand
// run.AutoCreatedCount / run.NotifyCount / run.AutoCreated.Errors / run.SkippedReadOnly
if (run.NeedsReview)
{
    SxInstanceModel model = run.Model;          // show model.Groups -> group.Instances
    model.ChangeState(instance, SxInstanceState.Postponed);
    instance.SetVariable("hours", 8);
    if (model.FindUnboundVariables().Count == 0)        // otherwise block OK
    {
        SxApplyResult result = model.Apply();
        // result.CreatedTransactionIds (offer "review created transactions"), result.Errors
    }
}
else if (run.AutoCreatedCount == 0) Say("There are no Scheduled Transactions to be entered at this time.");
```

* `GenerateInstances(rangeEnd = today)` builds the model without changing anything: per enabled scheduled
  transaction the postponed instances, then `ToCreate` instances up to `rangeEnd + AdvanceCreateDays`, then
  `Reminder` instances for `AdvanceRemindDays` more. `GenerateInstances(selected, rangeEnd)` is the "selected"
  variant: disabled ones included, and one without pending instances gets its next occurrence as a reminder.
* `SxInstance`: `Sx`, `Date`, `State`, `OriginalState`, `SequenceNumber` (the value of `i`), `Variables`
  (`SxVariable`: `Name`, `Value` (null = unbound), `Editable`, `IsExchangeRate`), `UnboundVariables`,
  `IsApplied`, `CreatedTransactionIds`. `SxInstances`: `Sx`, `NextInstanceDate`, `VariableNames`, `Instances`.
* `ChangeState` keeps reminders last: moving an instance out of `Reminder` turns earlier reminders of the same
  scheduled transaction into `Postponed`; moving one to `Reminder` turns all later ones into reminders.
  `Created` cannot be set by hand and applied instances are frozen (`InvalidState`).
* `Apply(autoCreateOnly)`:
  * `ToCreate`: evaluates all formulas first, then posts one transaction per template dated on the instance
    date, entered by the current user. Value = debit - credit (positive = debit). On success the instance becomes
    `Created`. On any error (unbound variable, formula error, unknown account, kernel refusal such as a locked
    period) nothing is posted for that instance, it stays `ToCreate`, and an `SxCreationError` is returned.
  * `Ignored`: consumes the occurrence without a transaction. `Postponed`: stored on the scheduled transaction
    (`Deferred`) and offered again on every later run with its own sequence number. `Reminder`: nothing.
  * Advances `LastOccurrence`, `InstanceCount`, `RemainingOccurrences` and updates the entity.
  * Does nothing on a read-only book (`SkippedReadOnly`). Calling it twice on the same model is harmless, and a
    model may be applied in steps (fix the errors, apply again).
  * Stale models: each group remembers the scheduled transaction's position (`LastOccurrence`, `InstanceCount`,
    `RemainingOccurrences`) as this model last saw or wrote it. If another model was applied in between (a second
    tab, or the open-book review list left open while "since last run" is run again), `group.IsStale` is true and
    `Apply` refuses that group's unprocessed instances: nothing is posted or consumed twice, the instances are
    listed in `SxApplyResult.StaleInstances` with one `Errors` entry each. A postponed instance is likewise
    refused when it is no longer in `Deferred`. Show "the list is out of date" and call `GenerateInstances` again.
* `Summarize()` gives `SxSummary` (`InstanceCount`, `ToCreateCount`, `AutoCreateCount`,
  `AutoCreateNoNotifyCount`, `NeedsReview`).
* Multi-commodity: a split whose account commodity differs from the transaction currency gets an optional
  variable named `"EUR -> USD"` (split mnemonic, transaction mnemonic); unbound means rate 1. Currency splits:
  amount = value x rate; other commodities (shares): amount = value / rate.
* Generated transactions carry `WellKnownSlots.ScheduledTransactionId` (the id) and
  `SchedulingModule.InstanceDateSlot` (ISO date). The kernel balances an unbalanced result into
  `Imbalance-<CUR>` like any other transaction.

### Upcoming calendar and cash-flow projection

```csharp
foreach (UpcomingOccurrence o in sx.GetUpcoming(from, to))          // sorted by date; o.Sx, o.SequenceNumber, o.IsPostponed
    Mark(o.Date, o.Sx.Name);

CashFlowProjection p = sx.ProjectCashFlow(from, to);                // enabled scheduled transactions only
Rational bankChange = p.For(bank);                                  // p.ByAccount, p.Errors
```

`ScheduledTransaction.GetOccurrences(from, to)` / `CountOccurrences` list one schedule's future dates. Only
occurrences after `LastOccurrence` count. The projection evaluates formulas without variables; formulas that
need one and splits in a second commodity contribute nothing and are listed in `Errors`.

## Budgets

```csharp
var b = budgets.Create("Household 2024", Recurrence.Create(1, PeriodType.Month, new DateOnly(2024, 1, 1)), numPeriods: 12);
// defaults: "Unnamed Budget", 12 monthly periods from the first day of the current month

budgets.SetValue(b, food, period: 0, 400);            // natural sign, account commodity; null unsets
budgets.SetDisplayValue(b, salary, 0, 5000);          // as typed on screen: stored as -5000 for credit accounts
budgets.SetNote(b, food, 0, "holiday month");

Rational shown   = budgets.GetDisplayValue(b, expenses, 0);     // roll-up, display sign
Rational budget  = budgets.GetRolledUpValue(b, expenses, 0);    // natural sign
Rational actual  = budgets.GetActual(b, expenses, 0);           // natural sign
BudgetTotals tot = budgets.GetTotals(b, period: 0);             // or GetTotals(b) over all periods
```

* **Sign and unit.** Amounts are stored per (account, zero-based period) in the account's commodity and in natural
  debit/credit sign: expenses positive, income negative. `SetDisplayValue`/`GetDisplayValue` apply
  `book.SignReversal` through `account.ToDisplaySign`.
* **Set versus unset.** `b.IsValueSet(accountId, period)`, `b.GetValueOrNull`, `b.GetValue` (0 when unset). An
  explicit 0 on a parent suppresses the roll-up; unset does not. Notes (`b.GetNote`) are independent of amounts.
  A period outside the budget throws. Shrinking `NumPeriods` (1..999) drops the tail.
* **Roll-up.** `GetRolledUpValue`: the account's own amount if set (it is inclusive of sub-accounts); otherwise the
  sum of the children's rolled-up amounts, converted to the parent's commodity at the price nearest the period
  start (no price: that child counts as 0); a leaf without an amount is 0. Show a roll-up dimmed when
  `!b.IsValueSet(...)`. `GetAccountTotal` is the row total over all periods.
* **Actual.** Balance change over the period including all descendants (converted to the account's commodity),
  excluding closing entries.
* **Periods.** `b.GetPeriodStart(p)`, `GetPeriodEnd(p)` (inclusive), `GetPeriodBounds(p)`, `FindPeriod(date)`;
  `budgets.ResolvePeriod(b, BudgetPeriodSelector.Current|Previous|Next|First|Last|Manual, manualOneBased)`.
* **Totals** (`BudgetTotals`, book default currency, already negated for display): `Income`, `Expenses`,
  `Transfer` (assets + liabilities + equity), `Remaining` (income minus expenses minus transfers).
* **Maintenance.** `All`, `Find`, `Add`, `Update`, `Delete`, `Clone(b, name?)` (amounts, not notes; "Copy of ..."),
  `GetDefault()` (the chosen one, else any, else null), `SetDefault(b)`.

Bulk operations (the result is rounded half-up to the given significant figures; digits before the decimal point
are never rounded away, so 1 keeps whole units):

```csharp
budgets.EstimateFromHistory(b, selectedAccounts, historyStart: new DateOnly(2023, 1, 1), average: false, significantFigures: 2);
budgets.ApplyToAllPeriods(b, selectedAccounts, BudgetBulkAction.Replace, 100);    // Add, Multiply, Unset
```

`EstimateFromHistory`: history periods have the budget's period type and multiplier but start at `historyStart`;
per-period mode copies history period i into budget period i, average mode spreads the whole history evenly.
`ApplyToAllPeriods`: the amount is as typed (sign-reversed for credit accounts on Replace/Add; a plain factor on
Multiply, which leaves unset periods unset); Replace with `null` unsets. Both need at least one account.

Budget versus actual (used by the budget screen and by the Reports module):

```csharp
BudgetReport r = budgets.BuildReport(b, new BudgetReportOptions
{
    Accounts = accountsInDisplayOrder,      // null = all accounts in tree order
    FromPeriod = 0, ToPeriod = 5,           // zero-based, inclusive
    Accumulate = false,                     // true: every column covers period 0..n
    DisplaySign = true,                     // false: natural sign
    OmitZeroRows = false,
});
foreach (var row in r.Rows)
    foreach (var cell in row.Cells) { /* cell.Budget, cell.Actual, cell.Difference (budget - actual), cell.Note, cell.IsExplicit */ }
```

`r.Periods` gives the column bounds; `row.Total` covers the listed periods (with `Accumulate`, the last column).

## Deliberate differences from GnuCash

* Templates are data on the scheduled transaction, not transactions in hidden template accounts; there is no
  numeric cache for formulas because parsing is culture-invariant.
* A postponed instance consumed its occurrence when it was postponed. Creating or ignoring it later does not
  consume another one, and later instances are not regenerated behind it (GnuCash restarts the sequence after
  the last postponed instance and decrements the remaining count again).
* An instance is created completely or not at all, also with several templates.
* `Forward` weekend adjustment never skips the occurrence when the reference date is the weekend in question.
* A scheduled transaction starting on a weekend with `Back` adjustment fires on the Friday before its start date
  instead of losing its first occurrence.
* Applying an out-of-date instance list is refused per scheduled transaction instead of posting occurrences twice.
* Setters throw instead of silently ignoring invalid values; a budget amount for a period outside the budget throws.
* Budget amounts of a deleted account are deleted; a merge moves them.
* Multiply in "all periods" leaves unset cells unset.
