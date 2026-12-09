# Engine issues found from the Banking UI

## LoanAssistant.BuildPlans writes option amounts with two decimals whatever the commodity

Found by reading the code; not run.

`LoanAssistant.BuildPlans` (`src/AccountingSoftware.Reconciliation/LoanAssistant.cs`) formats the amount of every
additional payment with a local `Money(Rational r) => r.ToDecimalString(2)`. `Preview` uses `o.Amount` itself.

Minimal reproduction: a loan whose primary account has a commodity with fraction 1000, with one enabled option of
amount 1.234. `Preview(loan)` shows 1.234 for the option, while `BuildPlans(loan)[0]` carries the formula text
`1.23`, and `PostPayment` posts 1.23 (it evaluates that text).

UI workaround: none needed for commodities with up to two decimals. The UI only passes the engine's text on
(`Bk.ToSchedulingFormula`); the loan formulas themselves are rounded to the commodity's decimals by the UI.

**Status: fixed by the integrator.** `BuildPlans` now writes option amounts with the decimals of the loan account's
commodity. Regression test: `LoanTests.Plan_writes_option_amounts_with_the_decimals_of_the_loan_commodity`.

## Found by the interactive Banking tests (integration status)

- `ReconcileSession.Load` lost the marks of a postponed reconciliation for rows dated after the statement date:
  **fixed**; `Begin` restores them from the postponed history entry. Test:
  `Reconciliation.Tests/IntegrationRegressionTests.cs`.
- `DateInput` dropped an out-of-range date silently: **fixed** in Web.Shared (message below the box).
- The demo checking account was overdrawn and the demo had no loan liability / interest expense account:
  **fixed** in `DemoData` (opening balance 185,250.00; `Liabilities:Bank Loan`, `Expenses:Interest Expense`).
- Budget tile sign on the hub: a display decision of the area, not changed.
