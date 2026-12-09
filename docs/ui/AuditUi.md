# Financial Audit UI (`AccountingSoftware.Web.AuditUi`)

Razor class library with the pages of the Financial Audit feature, over `AuditService` (`book.Audit()`).
Route prefix `/audit`. The layout follows the four phases and thirteen steps of
<https://en.wikipedia.org/wiki/Financial_audit>.

## Routes

Pages that show one engagement have two routes: a menu-level route without an id (shows the engagement worked on
most recently) and `/audit/engagements/{id}/...` for a specific engagement. Every engagement page carries an
engagement selector and the engagement's own sub-navigation.

| Route | Description |
|---|---|
| `/audit`, `/audit/engagements` | Engagement list (client, period, framework, lead, progress, open findings, opinion) and the "New engagement" dialog: client, period, interim date, comparative period, reporting basis and framework, auditing standards, firm, addressee, regulator, team and roles, authorization threshold, sampling seed. |
| `/audit/workspace`, `/audit/engagements/{id}` | Engagement workspace: the four phases with their steps as a checklist showing status, preparer and reviewer sign-off, blockers (why a step is blocked) and what is still missing; key figures; the figures under audit (current against comparative period). |
| `/audit/engagements/{id}/step/{1..13}` | One step: prerequisites, the work of the step (see below), its procedures of the audit program, its findings, working papers (notes, evidence items with evidence method, document references and links, conclusion) and sign-off (start, complete, review by another member, re-open). |
| `/audit/program`, `/audit/engagements/{id}/program` | Audit program: every planned procedure with nature, timing, extent, sample size, status, performer and reviewer; add, edit, remove, record performed or not performed, review one or all; the risk assessment behind it. |
| `/audit/findings`, `/audit/engagements/{id}/findings` | Findings register: every exception with drill-down to the transaction, split, invoice or account, disposition of one or many findings (explained, misstatement, control deficiency, dismissed), raise a suspected contravention. |
| `/audit/misstatements`, `/audit/engagements/{id}/misstatements` | Misstatement register and summary against materiality: accumulate from findings, add, assess (classification, cause, material by nature), mark corrected, remove. |
| `/audit/registers`, `/audit/engagements/{id}/registers` | Suspected-contraventions register (identify, assess, report to the regulator), limitations of scope (add, resolve), control deficiencies (add). |
| `/audit/report`, `/audit/engagements/{id}/report` | Audit report: readiness to issue, required paragraphs, preview (formatted and text), issue and lock (lead auditor only), verify hash, downloads: report as HTML and text, management letter, working-paper file (JSON). |
| `/audit/trail`, `/audit/engagements/{id}/trail` | Engagement audit trail (who, when, what, step) with filter, paging and CSV download. |
| `/audit/settings`, `/audit/engagements/{id}/settings` | Engagement settings: header (client, periods, framework, seed), team and roles (add, change role, remove, hand over lead), test parameters (thresholds, day windows, holidays, allowance rates, account lists), mapping of accounts to audit areas. |
| `/audit/about` | "About this audit process": what a financial audit is, the four phases and thirteen steps, the risk model, evidence methods, opinions and roles; cites the Wikipedia article. |

### Step panels (`/audit/engagements/{id}/step/{n}`)

| Step | Content |
|---|---|
| 1 Accept client and perform initial planning | Acceptance checklist, engagement letter, independence threats and safeguards, independence declaration, accept the client. |
| 2 Understand the client's business and industry | Questionnaire with the seven sub-areas. |
| 3 Assess client's business risk | Business-risk register (add, edit, remove). |
| 4 Set materiality, accepted audit risk, inherent risk | Materiality calculator with live benchmark figures and preview; accepted audit risk; inherent risk per area with planned detection risk. |
| 5 Understand internal control and assess control risk | Internal-control documentation, design evaluation, control risk per area. |
| 6 Develop overall audit plan and audit program | Generate the plan and program, plan text, program editor. |
| 7 Perform tests of controls | Decision: test the controls or keep control risk at maximum (skip with reason); run all or each test; results; deviation evaluation; revised control risk. |
| 8 Perform substantive tests of transactions | Approved price list (text, file, demo list); sample configuration (planned size, whole population or own size; method; seed); run all or each of the nine tests; exceptions with drill-down; interim balances for a hard close. |
| 9 Assess likelihood of misstatement | Assessment from the Phase II results per area; override with justification. |
| 10 Perform analytical procedures | Tables per procedure with thresholds and flagged fluctuations; explain one or many (corroborated or not); trend, comparison and ratio charts. |
| 11 Perform tests of details of balances | Bank reconciliation re-performance; confirmations log (select, add, reply, reconcile, no reply, alternative procedures, scope limitation); aging and allowance; subsequent receipts; unrecorded liabilities; vendor statements; physical counts; depreciation recomputation; additions and disposals; investment valuation; detail samples (select, record, accept, evaluate); year-end scrutiny; hard-close roll-forward. |
| 12 Accumulate evidence and form an overall conclusion | Misstatements against materiality, limitations of scope, the three completion checklists, evidence-sufficiency check, opinion recommendation with accept or override. |
| 13 Issue audit report | The report panel (same as `/audit/report`). |

## Navigation

`AreaNav.cs` registers ten entries in group "Audit", orders 500 to 590: Engagements, Audit workspace, Audit program,
Findings, Misstatements, Contraventions and registers, Audit report, Engagement audit trail, Engagement settings,
About this audit process.

## How it works

- **Snapshot.** A page (`AuditPageBase`) loads an `EngagementView` inside the read gate: a detached JSON clone of the
  engagement plus blockers, completion issues, the misstatement summary, issue blockers, sufficiency and the
  recommendation. It is rebuilt when `Host.Version` changes. Components never touch live book objects outside a gate.
- **Changes.** Parts receive an `AuditContext` as a cascading value. `Ctx.Act` runs a change through the page's
  `Try` (execute gate, attributed to the signed-in user); `Ctx.Query` reads live data. Engine `AccountingException`
  messages are shown inline in the form that caused them.
- **Where the error is.** The book notifies every page during an `Execute` (also a refused one), so the page
  replaces its `AuditContext` while a change is still running. The gate therefore returns the message:
  `Ctx.Act` stores it in `Error` of the instance that was called, and `Ctx.ActError` / `StepBase.Do` return it. A
  component must read the message from the context it called, never from a later one. The page also shows it at
  the top until its next reload or route change; it is not carried over to other steps or pages.
- **Roles.** Only team members whose application role allows audit work (auditor, audit reviewer, administrator;
  `AuditContext.CanEdit`) can change an engagement; the UI disables the forms and says why. Only such users are
  offered as team candidates. Review buttons are for a member other than the preparer; issuing is offered to the
  lead auditor only.
- **Signs.** The engine keeps sample items, roll-forward balances and bank re-performance values in raw
  debit/credit sign. Step 11 shows and takes them in the account's natural sign (`Ctx.Nat`, `Ctx.Sign`, from
  `FinancialData.NaturalSign`) and converts back before calling the engine.
- **Engine wording.** Outstanding matters that name engine methods are reworded with the UI's actions in `L.Issue`
  (applied to completion issues, issue blockers, the sufficiency list and refused-action messages).
- **Forms and refreshes.** The engagement settings forms are filled when the engagement changes and after their own
  save, never on a refresh; a change of the stored values made elsewhere is announced with a "load the stored
  values" button. A select whose change the engine refused is rebuilt (`@key` with a revision counter) so the browser
  shows the stored value again.
- **Accumulating misstatements.** `AuditService.AccumulateMisstatements` dispositions every open substantive finding
  with an amount as a misstatement. The register asks for confirmation with the count and total; when nothing is
  open the button only updates the summary. A finding without an amount that is dispositioned as a misstatement is
  quantified in the finding dialog (`AddMisstatement` with `SourceFindingId`, in the same change).

## Implemented locally (not in Web.Shared)

- `Components/AuditStyles.razor`: the area's CSS (stepper, result cards, meters, report frame) as an inline
  `<style>` using only the shared CSS variables, because the library must not edit the shared stylesheet.
- `LedgerLinks` (in `AuditModel.cs`): finds the ledger and business pages of the other areas by reflection over
  their `@page` routes, so drill-downs link to them only when such a page exists. The drill-down itself
  (`Components/SourceView.razor`: transaction with splits, document with lines, account) is shown inside the audit
  area, so it never depends on another area.
- `Parse` (decimal text to `Rational`) and `L` (labels for enums, the article's wording for evidence methods).
- `Components/TestRunner.razor`, `ResultCard`, `FindingsPanel`, `ProgramTable`, `WorkingPapers`, `SignOff`,
  `ChecklistEditor`, `RiskTable`, `FinancialsPanel`, the four registers and `ReportPanel` are area components.

## Notes

- The report preview is shown in a sandboxed `iframe` (`srcdoc`), so the report's own HTML cannot affect the app.
- No engine issue was found; there is no `docs/ui-engine-issues/AuditUi.md`.
- Step 10 computes the monthly chart series (one ledger pass per month of both periods) only when the charts tab is
  shown and again only when the periods change or the procedures are run again. The engagement snapshot itself is
  still rebuilt on every book change: the engine does not roll back a refused change, so a cache keyed on the audit
  trail could show stale data.
- Not exercised in a running host from this library (only this project is built here); see the hand-over report.
- Report, management letter, plan and analytics texts come from the engine with readable labels (`AuditText`); the
  report's "Addressee" element check compares against "To " + `AuditText.AfterTo(addressee)`.
