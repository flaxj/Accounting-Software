# Banking area (`AccountingSoftware.Web.Banking`)

Reconciliation, import and export, scheduled transactions, budgets, loans and the financial calculator.
Everything lives in `src/AccountingSoftware.Web.Banking`; the area only references `Web.Shared`.

## Routes

| Route | Page | What it does |
|---|---|---|
| `/banking`, `/banking/overview` | `Pages/Index.razor` | Overview with key figures and links to every page of the area. |
| `/banking/reconcile` | `Pages/ReconcileAccounts.razor` | Accounts that can be reconciled (last reconcile, postponed marker), reconcile preferences, stand-alone auto-clear. |
| `/banking/reconcile/{AccountId}` | `Pages/ReconcileWindow.razor` | Reconcile one account: start dialog (statement date, ending balance, sub-accounts, interest/charge entry), two-pane debit/credit marking with live difference, auto-clear, balancing entry, finish, postpone, cancel; credit-card payment offer after finishing. |
| `/banking/reconcile/{AccountId}/history` | `Pages/ReconcileHistory.razor` | Reconcile history of an account with the splits of each statement and "undo last reconciliation". |
| `/banking/import` | `Pages/Import.razor` | Import wizard for OFX/QFX, QIF and CSV: upload, format detection, matcher settings, then the format's steps and the result. |
| `/banking/import-prices` | `Pages/ImportPrices.razor` | CSV price import: format fields, column mapping on a preview, fixed commodity/currency, saved presets, overwrite option. |
| `/banking/import-accounts` | `Pages/ImportAccounts.razor` | Account-tree import from the CSV layout of the account export, with a preview (new / existing). |
| `/banking/import-mappings` | `Pages/ImportMappings.razor` | Editor of what the importer learned: destination mappings (Bayes words, description, memo, CSV account names) and the bank account ids of accounts. |
| `/banking/export` | `Pages/Export.razor` | CSV download of the account tree and of the transactions of selected accounts (date range, simple or multi-line layout, separator, date format, quoting). |
| `/banking/scheduled` | `Pages/Scheduled.razor` | Scheduled transactions: list, enable/disable, delete, defaults for new ones, "schedule an existing transaction". |
| `/banking/scheduled/new`, `/banking/scheduled/{Id}` | `Pages/ScheduledEditor.razor` | Editor: general settings, recurrence builder (several recurrences, weekend rule, end by date or count, preview of next dates), template transactions with debit/credit formulas and variables, engine validation with "save anyway" confirmations, list of created transactions. |
| `/banking/since-last-run` | `Pages/SinceLastRun.razor` | Review of due instances: state per instance (to create, postponed, ignored, reminder), variable values, apply; "run automatic creation now"; stale lists are refreshed. |
| `/banking/calendar` | `Pages/Calendar.razor` | Month calendar of upcoming occurrences (postponed and disabled marked), list of the month and projected effect on accounts. |
| `/banking/budgets` | `Pages/Budgets.razor` | Budgets: list, new, copy, make default, delete. |
| `/banking/budgets/{Id}` | `Pages/BudgetEditor.razor` | Budget grid accounts x periods with inline editing, notes, rolled-up figures of parent accounts, totals, estimate from history, change all periods, budget options. |
| `/banking/budgets/{Id}/report` | `Pages/BudgetReport.razor` | Budget vs actual per account and period (range, accumulate, hide empty rows), charts for income and expenses, CSV download, print. |
| `/banking/loans` | `Pages/Loans.razor` | Loans and mortgages: list with payment and remaining payments, delete. |
| `/banking/loans/new`, `/banking/loans/{Id}` | `Pages/LoanEditor.razor` | Loan setup (loan, repayment, escrow, additional payments), repayment schedule with CSV download, create the scheduled transactions, post single payments. |
| `/banking/calculator` | `Pages/Calculator.razor` | Financial calculator (periods, rate, present value, payment, future value; compounding and payment frequency; begin/end; discrete/continuous) with amortization schedule, chart and CSV download. Works without an open book. |

Navigation (`AreaNav.cs`, orders 300 to 380): Banking overview, Reconcile, Import, Export (group "Banking");
Scheduled transactions, Since last run, Upcoming calendar, Budgets, Loans and mortgages, Financial calculator
(group "Planning"). Price import, account import and learned mappings are reached from the Import page and the
overview.

## Components and helpers local to the area

| File | Purpose |
|---|---|
| `BankingPage.cs` | `BankingPage` base class (edit permission, `Exec`/`Peek` gate helpers returning an inline message, book identity token) and `Bk` helpers (invariant number formatting and parsing, enum labels, CSV escaping, recurrence and loan-formula conversion). |
| `ViewModels.cs` | View models shared by several files (`ReconcileRowVm`, `ImportOutcome`, `ImportLink`). |
| `CsvDetect.cs` | Detection of the file kind (OFX/QIF/CSV) and of CSV separator, header line, column meaning, date and number format. |
| `Components/BankingStyles.razor` | The area's own CSS (classes prefixed `bk-`), emitted as a `<style>` element by every page. |
| `Components/ReconcilePane.razor` | One virtualized pane of the reconcile window. |
| `Components/ImportReview.razor` | Matcher review of an `ImportSession`: action per row (add, clear, update, skip), match with score and confidence, match picker, destination account, apply, result. |
| `Components/ImportOfxSteps.razor` | OFX steps: statements and their accounts (assign or create), review, second review pass for transfers between accounts of the same file. |
| `Components/ImportCsvSteps.razor` | CSV steps: presets, format, base account, column mapping on a paged preview, mapping of unknown account names, review. |
| `Components/ImportQifSteps.razor` | QIF steps: formats and options, account and category mapping, preview with duplicates and currency conflicts, commit. |
| `Components/CsvFormatFields.razor` | The file-format fields shared by the CSV transaction and price import. |

## Design notes

- Engine objects that live across several requests (reconcile session, import session, QIF plan, since-last-run
  model) are kept in the component but only touched inside the `BookHost` gate; they are discarded when another
  book instance is opened (`BankingPage.IsCurrentBook`).
- Review-model changes that do not write the book (marking, matcher decisions, instance states) run in the read
  gate; everything that writes runs as the signed-in user through `UserSession.Execute`.
- Things implemented locally because `Web.Shared` has no equivalent: the `bk-` styles (inline `<style>` component
  instead of scoped CSS, so the host bundle is not involved), the editable budget grid, the month calendar and the
  CSV preview table with one selector per column.

## Known limits

- The import wizard takes one file at a time (the engine can combine several OFX or QIF files in one batch).
- QIF import goes through the engine's own plan/commit (it creates accounts and securities), so it shows a
  preview with duplicate candidates instead of the matcher review used by OFX and CSV.
- Scheduled transactions created from a loan use formulas rewritten for the Scheduling formula syntax
  (`round(abs(pmt(...)); 2)`, principal = payment - interest). They reproduce the loan assistant's schedule to
  the cent except for the very last instalment, which the assistant trues up; post that one with "Post the next
  payment" on the loan page.
- "Schedule an existing transaction" offers the 100 most recent transactions of a chosen account.
- The budget grid shows 12 periods and 40 accounts at a time (paged in both directions); the budget report shows
  4 periods at a time.

## Verification

Besides the clean build, every page was rendered statically against the demo company (and without a book), the
import step components were rendered with sample CSV, QIF and OFX files, and the CSV detection, QIF plan, OFX
session and loan-to-scheduled-transaction paths were run against the engine in a scratch project outside the
repository. Interactive behaviour in a browser was not exercised from this area (the host is built separately).

## Review fixes (second pass)

- **Reconcile window**: every mutation that hands the session to the engine (finish, postpone, interest, statement
  change, balancing entry) runs through `SessionExec`, which holds `OnBookChanged` off. The book notifies
  synchronously from inside the engine call (first change of a clean book, and after the gate), and refreshing the
  session there would rebuild the row list the engine is enumerating. The "book was reopened" branch is taken only
  when the book instance changed. While auto-clear searches, marking, finish, postpone and the dialogs are disabled.
- **Loan to scheduled transactions**: instalments already posted with "Post the next payment" are left out
  (`PlanPosition`: last occurrence, instance counter and remaining occurrences are moved on). All plans are built
  and validated before any is added; plans whose name exists already are skipped. The loan page warns when a
  scheduled transaction with the repayment name exists. Formulas round to the decimals of the loan account's
  commodity (`Bk.ToSchedulingFormula(formula, places)`), and the amount inputs use that commodity.
- **Scheduled transaction editor**: the instance counter, remaining occurrences and last occurrence follow the book
  while the form is open (`FollowPosition`, also re-checked inside the gate on save) unless the user changed the
  field, so saving does not rewind a schedule that advanced meanwhile.
- **Since last run**: "Review up to" is limited to one year ahead; the table pages by instance (50 rows), not by
  schedule.
- **QIF import**: mappings the user edited survive going back to the format step; untouched entries follow the new
  proposal. They are reset for another file or another default account name.
- **Budget bulk change**: "set to" and "add" store the amount as typed (12 significant figures); the rounding
  control is shown for "multiply" only.
