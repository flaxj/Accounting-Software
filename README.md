# Accounting Software

A double-entry accounting application for personal and small-business books, written in C# on .NET 11. Its feature
set is modelled on GnuCash: accounts and transactions with exact arithmetic, multiple currencies and securities,
scheduled transactions and budgets, customers / vendors / invoices, reconciliation, bank-file import, and a library of
financial reports. On top of that it has a feature GnuCash does not have: a guided **financial audit** of a book that
follows the four phases of the Wikipedia article "Financial audit" and ends in an issued audit report.

The application is built as a UI-free engine (a kernel plus feature modules, all covered by tests) and a Blazor Server
web UI on top of it: a host, a shared component library and five area libraries (ledger, business, banking,
insights, audit), see "Web UI" below. **Status:** the engine and the web UI are complete; the test suite covers the
engine in depth, requests every page of the UI against a demo company, and operates the pages of every area
interactively (fill, pick, click, submit) in a test renderer: 1,583 tests in 15 test projects.

## Provenance: GnuCash-inspired, independently implemented

GnuCash was used as the reference for *what* an accounting program of this kind does: which features exist and how
they behave (how a transaction balances, how a lot closes, how a recurrence falls on a month end, what a reconcile
window computes, which reports exist). That behaviour was written down as specifications and re-implemented from them.

- No GnuCash source code is contained in this repository, and none was copied or translated.
- The design is its own: a C# kernel with module registration, an exact `Rational` number type, entity collections and
  slots, an append-only journal with user attribution, and its own JSON book file format. It does not read or write
  GnuCash files.
- Where this program deliberately behaves differently, `docs/ARCHITECTURE.md` (section 6) and each module guide
  ("Deliberate differences from GnuCash") say so.

GnuCash is a trademark of its project; this project is not affiliated with it.

## Features by module

| Module | Project | What it does |
|---|---|---|
| Kernel | `AccountingSoftware.Core` | Exact `Rational` arithmetic (no floating point for money); commodities with the ISO 4217 table and a price database; account tree with type rules; multi-currency transactions and splits with automatic balancing (imbalance / orphan / trading accounts); balances (cleared, reconciled, as-of, period, subtree, converted); void, reverse, read-only periods, approval; book closing; integrity scrubber; composable split queries; lots; append-only journal with per-user attribution (`Execute` / `ActAs`); events with vetoes; module registration; JSON persistence with file locking, atomic save and backups |
| Investments | `AccountingSoftware.Investments` | Stock transactions (buy, sell, split, dividends and the other assistant-style kinds), security lots with lot policies, lot assignment, check and repair, realised capital gains, portfolio valuation, price editing, quote sources |
| Scheduling | `AccountingSoftware.Scheduling` | Recurrences, scheduled transactions with formula templates, the "since last run" pass, upcoming calendar and cash-flow projection, budgets with actuals |
| Business | `AccountingSoftware.Business` | Customers, vendors, employees and jobs; billing terms and tax tables; invoices, bills and expense vouchers; posting to receivable / payable with lots; payments, pre-payments and credit notes |
| Reconciliation | `AccountingSoftware.Reconciliation` | Reconcile workflow with statement info, history and undo; auto-clear; register behaviour (entering transactions, auto-completion); find transactions; expression parser; new-book account templates; accounting periods and closing; financial calculator and loan / mortgage assistant |
| Import / Export | `AccountingSoftware.ImportExport` | OFX / QFX, QIF and CSV transaction import through one review pipeline with duplicate matching and learned account mappings; CSV price and account import; CSV export |
| Reports | `AccountingSoftware.Reports` | 47 standard reports in a registry (assets and liabilities, income and expense, transaction, tax, budget, business, multicolumn) with typed options, a neutral result model, charts, HTML / CSV / text rendering and saved configurations |
| Audit | `AccountingSoftware.Audit` | The financial audit feature, see below; plus audit-trail views over the kernel journal |
| Web | `AccountingSoftware.Web`, `AccountingSoftware.Web.Shared`, `AccountingSoftware.Web.<Area>` | Blazor Server web UI: host with dashboard and book management, shared services and components, and the five area libraries described under "Web UI" |

Documentation:

- `docs/ARCHITECTURE.md` - kernel API by example, conventions, module boundaries
- `docs/modules/<module>.md` - public API of each module with code examples
- `docs/ui/SHARED.md` - the web UI foundation (BookHost, user session, shared components, CSS variables);
  `docs/ui/<Area>.md` - routes and pages of each UI area; `docs/ui/demo-data.md` - the demo company
- `docs/ui-engine-issues/` - engine issues found while building the UI, with their status
- `docs/KERNEL-REQUESTS.md`, `docs/kernel-requests/` - kernel changes requested by modules and their status

## Build, test, run

Requires the .NET 11 SDK. There are no third-party dependencies in `src` (the web UI uses no NuGet packages, no CDN
and no external assets); the test projects use xunit, the host tests `Microsoft.AspNetCore.Mvc.Testing` and the
interactive UI tests bUnit.

```
dotnet build AccountingSoftware.sln
dotnet test  AccountingSoftware.sln
dotnet run --project src/AccountingSoftware.Web                   # http://localhost:5005
dotnet run --project src/AccountingSoftware.Web -- --demo true    # the same, starting with the demo company
```

A single module: `dotnet test tests/AccountingSoftware.Business.Tests`.

Each module has its own test project (`tests/AccountingSoftware.<Module>.Tests`). Two cross-module tests live in
`tests/AccountingSoftware.Reports.Tests`:

- `EndToEndBookTests.cs` - one book built with Business, Investments, Scheduling, ImportExport and Reconciliation,
  saved and reloaded through a `BookSession`, balances and module data compared.
- `EndToEndAuditTests.cs` - a company's year booked with all modules, reported on, saved and reloaded, then audited
  through `AuditService` from Phase I to the issued report; asserts that the report is produced, the engagement is
  locked, the ledger is untouched and everything survives another save and reload.

`tests/AccountingSoftware.Web.Tests` boots the real host in memory. `RouteSmokeTests.cs` finds every routed page by
reflection (108 routes) and requests each one with the demo company open, using real ids from the demo book for
parameterised routes (195 URLs: every report of the registry, every chart, all thirteen audit steps, ...), then with
ids that do not exist, then with no book open; a page must answer 200 with content and without an error panel, and
without a book it must show the "No book is open" state. `DemoDataTests.cs` checks the demo company and
`BookHostTests.cs` the book gate. These tests request the prerendered pages; they do not click through the
interactive circuit.

The **interactive UI tests** do. Each area library has a test project that renders its pages with bUnit through
`tests/AccountingSoftware.Web.TestKit` (`UiTestContext`: the services of the host without the host, the demo
company, a router over the area, helpers that find controls by their label and operate them like a user), and
asserts on what the page shows and on what ended up in the book. No browser, no server, no port.
`tests/AccountingSoftware.Web.Shared.Tests` does the same for the shared components and the rules of the book host.
How to write and run them, and what they cannot see (CSS, focus, real browser validation, JavaScript):
`docs/ui/TESTING.md`.

| Test project | Tests | Covers |
|---|---:|---|
| `AccountingSoftware.Core.Tests` | 194 | Kernel |
| `AccountingSoftware.Business.Tests` | 106 | Business module |
| `AccountingSoftware.Investments.Tests` | 94 | Investments module |
| `AccountingSoftware.Scheduling.Tests` | 167 | Scheduling module |
| `AccountingSoftware.Reconciliation.Tests` | 177 | Reconciliation module |
| `AccountingSoftware.ImportExport.Tests` | 177 | Import / export module |
| `AccountingSoftware.Reports.Tests` | 146 | Reports module, cross-module end-to-end tests |
| `AccountingSoftware.Audit.Tests` | 110 | Audit module |
| `AccountingSoftware.Web.Tests` | 25 | Host in memory: route smoke tests, demo data, book gate |
| `AccountingSoftware.Web.Shared.Tests` | 13 | Interactive: shared components, host rules, formatting, demo data |
| `AccountingSoftware.Web.Ledger.Tests` | 100 | Interactive: accounts, registers, transactions, approval, prices, period close |
| `AccountingSoftware.Web.BusinessUi.Tests` | 76 | Interactive: customers, vendors, invoices, bills, payments |
| `AccountingSoftware.Web.Banking.Tests` | 76 | Interactive: reconciliation, import and export, scheduled transactions, budgets, loans |
| `AccountingSoftware.Web.Insights.Tests` | 113 | Interactive: reports, charts, budgets, investments |
| `AccountingSoftware.Web.AuditUi.Tests` | 9 | Interactive: the audit from engagement to the issued report (long flows) |

While a host is running from `src/AccountingSoftware.Web/bin` the solution build cannot overwrite its files; build
and test the projects one by one and run the host tests from their own output directory
(`dotnet test tests/AccountingSoftware.Web.Tests -o <empty temp directory>`), see `docs/ui/TESTING.md`.

Using the engine from code:

```csharp
using AccountingSoftware.Core;

var book  = new Book(new SystemClock(), "USD");
var bank  = book.CreateAccount("Bank", AccountType.Bank);
var food  = book.CreateAccount("Food", AccountType.Expense);
book.Execute("alice", b => b.Post(new DateOnly(2026, 6, 1), "Groceries", (food, 45), (bank, -45)));
Rational balance = bank.Balance;                       // -45, exact
```

Modules are switched on once at start-up, before a book is loaded (`BusinessModule.Register()`,
`ReportsModule.Register()`, `AuditModule.Register()`, ...); books on disk are opened through `BookSession.Open`.

## Web UI

`dotnet run --project src/AccountingSoftware.Web` starts the application on **http://localhost:5005** (the `http`
launch profile; override with `--urls`). It is a Blazor Server application with interactive server components,
styled with its own CSS (light and dark through `prefers-color-scheme`) and inline SVG charts.

**Books.** Book files (`*.book`) live in the data directory, by default `src/AccountingSoftware.Web/data`
(`BookHost:DataDirectory` in `appsettings.json`). The **Book** page (`/book`) creates, opens, saves, copies, uploads,
downloads and deletes books; the book that was open last is reopened at start-up. One book is open at a time and is
shared by all browser sessions; every read and every change goes through the kernel's `Read` / `Execute` gate
(`BookHost`), and every change is attributed to the user selected in the session. Without an open book every page
shows a "No book is open" state with a link to the Book page.

**Demo company.** "Load demo company" on the Book page (or starting with `-- --demo true`, which loads it when no
book was reopened and keeps an existing demo file) builds the books of Harbor Lane Consulting Ltd: two years of
transactions with customers, vendors, invoices, bills, payroll, reconciliations, a budget, scheduled transactions,
investments and eight seeded audit defects for the audit feature to find. `docs/ui/demo-data.md` lists the content.

**User switcher.** There is no login. The selector in the top bar switches between the book's users; the choice is
kept in a cookie. The demo users are `admin` (Admin), `clerk` and `cashier` (Bookkeeper), `manager` and `controller`
(Approver), `auditor` (Auditor) and `partner` (Audit reviewer). The role enables or disables controls (entering
transactions, approving, closing periods, audit sign-off and review), and the user name is what the journal and the
audit trail record. An audit step has to be reviewed by a team member other than its preparer, so switch user to
work through sign-off and review. The roles are a convenience of the UI, not a security boundary.

| Area | Route | Library | Pages |
|---|---|---|---|
| Dashboard and books | `/`, `/book` | `AccountingSoftware.Web` | Key figures, income and expenses by month, recent transactions, quick links to every area; book management |
| Ledger | `/ledger` | `AccountingSoftware.Web.Ledger` | Chart of accounts, account registers, general journal, transaction detail with approval and documents, find transactions, commodities, price database, period close, integrity check, transaction journal (audit trail), book setup wizard |
| Business | `/business` | `AccountingSoftware.Web.BusinessUi` | Customers, vendors, employees, jobs; invoices, bills, expense vouchers and credit notes with a line editor and a printable view; payments; bills due; receivable and payable aging; statements; tax tables, billing terms, company information |
| Banking | `/banking` | `AccountingSoftware.Web.Banking` | Reconcile window with history and undo; OFX / QFX, QIF and CSV import, price and account import, learned mappings; CSV export; scheduled transactions, since-last-run, upcoming calendar; budgets with budget report; loans and mortgages; financial calculator |
| Insights | `/insights` | `AccountingSoftware.Web.Insights` | Reports centre with every report of the registry (options, print, HTML / CSV / text download, saved configurations), dedicated balance sheet, income statement, trial balance, cash flow, equity statement, general ledger, transaction, aging, budget and tax reports; charts; budgets; investments (portfolio, capital gains, stock transactions, lots, prices, quotes) |
| Financial audit | `/audit` | `AccountingSoftware.Web.AuditUi` | Engagements, engagement workspace by phase and step, the thirteen step pages, audit program, findings, misstatements, contraventions and other registers, audit report (issue and lock, downloads), engagement audit trail, settings and team, "About this audit process" |

`docs/ui/<Area>.md` lists every route of an area. Money is shown with the commodity's fraction and the sign
convention of the account type, dates are ISO in inputs, long tables are paged, and an error reported by the engine
appears as a message next to the form.

## Financial audit

`AccountingSoftware.Audit` performs a financial audit of a book. The workflow, its phase and step names and the
evidence methods are taken from the Wikipedia article "Financial audit"
(https://en.wikipedia.org/wiki/Financial_audit). One service, `AuditService` (`book.Audit()`), drives an
`AuditEngagement`, which is the complete working-paper file and is saved in the book file. The audit only reads the
ledger; it never changes it.

The thirteen steps are enforced in order (a step opens when its prerequisites are completed), every step is signed
off by a preparer and reviewed by a different team member, and issuing the report locks the engagement for good.

| Phase in the article | Steps | What the software does |
|---|---|---|
| **Phase I: plan and design an audit approach** | 1 Accept client and perform initial planning | Acceptance checklist, engagement letter, independence threats, safeguards and the lead auditor's independence declaration |
| | 2 Understand the client's business and industry | Documented understanding per area (external factors, reporting framework, nature of the entity, accounting policies, objectives and risks, performance measurement, internal control) |
| | 3 Assess client's business risk | Business-risk register with likelihood, impact, affected areas and assertions |
| | 4 Set materiality and assess accepted audit risk and inherent risk | Materiality from benchmarks computed from the ledger, performance materiality, clearly-trivial threshold; accepted audit risk; inherent risk per account area |
| | 5 Understand internal control and assess control risk | Control register, design evaluation, control risk per area |
| | 6 Develop overall audit plan and audit program | Generated plan and program of procedures; the audit risk model sets detection risk, extent of evidence and sample sizes |
| **Phase II: perform tests of controls and substantive tests of transactions** | 7 Tests of controls | Transaction authorization, account reconciliations, segregation of duties, IT general controls - evaluated per attribute against a tolerable deviation rate; skipped when control risk stays at maximum |
| | 8 Substantive tests of transactions | Posting check, casting check, recomputation, pricing accuracy, cutoff, duplicate detection, sequence completeness, vouching, tracing - on seeded samples or the whole population |
| | 9 Assess likelihood of misstatement in financial statements | Likelihood per area from the Phase II results, with auditor override |
| **Phase III: perform analytical procedures and tests of details of balances** | 10 Analytical procedures | Period and budget comparison, common-size and ratio analysis, monthly trend; flagged fluctuations must be explained |
| | 11 Tests of details of balances | Re-performed bank reconciliation, bank and receivable confirmations, aging and allowance, subsequent receipts, unrecorded liabilities, vendor statements, physical count, depreciation recomputation, investment valuation, monetary-unit detail samples, year-end scrutiny, hard-close roll-forward |
| **Phase IV: complete the audit and issue an audit report** | 12 Accumulate evidence and form an overall conclusion | Misstatements accumulated against materiality, scope limitations, suspected contraventions, control deficiencies; subsequent-events, going-concern and management-representation checklists; evidence sufficiency check; recommended and formed opinion |
| | 13 Issue audit report | Report (text and HTML) with opinion, basis, responsibilities, independence declaration and appendix of findings; management letter; SHA-256 hash; engagement locked |

Also from the article: the evidence-gathering methods (posting checking, testing of management controls, casting
checking, physical examination and count, confirmation, inquiry, observation, inspection, year-end scrutiny,
re-computation, tracing in subsequent period, bank reconciliation, vouching, verification of assets and liabilities),
each mapped to an engine or a working-paper evidence type; the four opinions (unqualified, qualified, adverse,
disclaimer); and the auditor's responsibilities it lists (opinion on a true and fair view, auditing standards,
independence declaration, reporting suspected contraventions to the regulator).

The article names the steps but not how to carry them out. The risk model, materiality percentages, sampling and
projection methods, thresholds and report wording follow common auditing practice and are this module's own design;
`docs/modules/audit.md` lists the full article-to-implementation mapping (section 6) and where the implementation
goes beyond the article (section 7).

The software supports an auditor's work and documents it. It does not replace the auditor: evidence from outside the
book (statement balances, confirmation replies, counts) and every judgement are entered by the people doing the
audit, and a report issued with it carries their responsibility, not the software's.

```csharp
AuditModule.Register();
var audit = book.Audit();
var e = book.Execute("partner", _ => audit.CreateEngagement("Widget Works Ltd", new DateOnly(2025, 1, 1), new DateOnly(2025, 12, 31)));
// ... Phases I to IV, see docs/modules/audit.md ...
IssuedReport report = book.Execute("partner", _ => audit.IssueReport(e));   // e.IsLocked is now true
```
