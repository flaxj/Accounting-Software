# Insights area (`src/AccountingSoftware.Web.Insights`)

Reports, charts, budgets and investments. Every route is below `/insights`; navigation orders 400-499.

## Routes

### Hub

| Route | Description |
| --- | --- |
| `/insights` | Overview: counts (reports, saved configurations, budgets, security accounts) and links to every page of the area. |

### Reports

| Route | Description |
| --- | --- |
| `/insights/reports` | Reports centre: the report registry by category with search, plus the saved report configurations of the book (open, rename, delete). |
| `/insights/reports/run/{ReportId}` | Generic runner for any registry report: options panel generated from the typed options, result, print and downloads. |
| `/insights/reports/balance-sheet` | Balance sheet with totals tiles and drill-down to the ledger. |
| `/insights/reports/income-statement` | Income statement (profit and loss) with net income tiles. |
| `/insights/reports/trial-balance` | Trial balance with debit/credit totals and balance check. |
| `/insights/reports/cash-flow` | Cash flow: money in, money out and the difference. |
| `/insights/reports/equity-statement` | Equity statement: opening capital, net income, investments, withdrawals, closing capital. |
| `/insights/reports/general-ledger` | General ledger for chosen accounts; rows open the transaction. |
| `/insights/reports/transactions` | Transaction report with filters, sorting and subtotals. |
| `/insights/reports/aging`, `/insights/reports/aging/{Kind}` | Receivable (`receivable`) and payable (`payable`) aging with bucket totals. |
| `/insights/reports/budget`, `/insights/reports/budget/{Id}` | Budget reports: budget report, budget flow, budget income statement, budget balance sheet, budget bar chart. |
| `/insights/reports/tax`, `/insights/reports/tax/{Id}` | Tax reports: tax schedule report and income/GST statement. |
| `/insights/reports/tax-setup` | Tax setup: tax identity of the book and the tax code of each account. |
| `/insights/reports/settings` | Report settings stored in the book (company name and report defaults). |
| `/insights/charts`, `/insights/charts/{Id}` | Charts: net worth / assets / liabilities over time, income and expense over time (bars, lines, by category, cash flow), category pie and bar charts. |

Every report page shares one workspace: quick options, "All options" panel (one tab per option page), period presets,
Defaults, Save as / Update saved configuration, Print, and one download button per export type the report supports
(HTML, CSV, text). Query parameters: `?saved={id}` loads a saved configuration, `?o=key=value` (repeatable) presets options.

### Budgets

| Route | Description |
| --- | --- |
| `/insights/budgets`, `/insights/budgets/{BudgetId}` | Budgets: create, properties, copy, delete, default budget; amounts per account and period, apply to all periods, estimate from history. |

### Investments

| Route | Description |
| --- | --- |
| `/insights/investments` | Portfolio: holdings, price, value per security account with price-source choice and totals. |
| `/insights/investments/advanced` | Advanced portfolio: basis, value, realized and unrealized gain, income, fees, rate of return. |
| `/insights/investments/gains` | Capital gains: lots report with realized gains per period. |
| `/insights/investments/security/{AccountId}` | Security detail: tiles, lots, transactions, price history chart; links to trade, lots, ledger and prices. |
| `/insights/investments/trade` | Stock transaction assistant: buy, sell, dividend, reinvested dividend, split, reverse split, return of capital and all other engine kinds, with lot selection and live validation. `?account={id}&kind={Kind}` preselects. |
| `/insights/investments/lots`, `/insights/investments/lots/{AccountId}` | Lot viewer: lot policy, gains account, lots and their entries, unassigned entries with what-if gain, assign / remove / fill / compute gains, scrub of lot and account with result report, journaled read-only override. |
| `/insights/investments/prices` | Price history: chart and table per commodity and currency, add / edit / delete price with same-day confirmation, remove old prices, delete commodity, CSV download. `?commodity={uniqueName}` preselects. |
| `/insights/investments/quotes` | Quote update via the CSV source: mark securities for quotes, paste or upload CSV, update marked securities, or import all rows as price history; result per quote. |

## Navigation

`AreaNav` registers, in groups "Reports", "Planning" and "Investments": reports centre, balance sheet, income statement,
trial balance, cash flow, equity statement, general ledger, transaction report, aging, tax reports, charts, report
settings, tax setup, budgets, budget reports, portfolio, advanced portfolio, capital gains, stock transaction, lots,
prices and quote update. The hub `/insights`, the generic runner and the security detail page have no menu entry of
their own: the hub is the first breadcrumb of every page, the other two are opened from the reports centre and the
portfolio.

## Local components (not in Web.Shared, implemented in this library)

| Component | Purpose |
| --- | --- |
| `Components/ReportWorkspace` | Options, run, saved configurations, print, downloads and drill-down for one report. |
| `Components/OptionsPanel`, `OptionEditor` | Options form generated from `ReportOptions.Definitions` (one editor per `OptionKind`). |
| `Components/AccountsPicker` | Multi-account selection (Web.Shared only has a single-account picker). |
| `Components/PagedReportView` | Wraps the shared `ReportView` and pages sections longer than 250 rows (the shared view renders every row). |
| `Components/PrintNotice` | Print-only notice above a paged table: the paper holds only the visible rows. |
| `Components/TransactionDetail` | Read-only transaction modal used for drill-down, so no link leaves the area. |
| `Components/StatTile`, `ReportSwitch`, `InvestNav` | Figure tile, link strip between sibling reports, link strip between investment pages. |
| `Ui.cs` | Route helpers, number formatting for shares/prices/percentages, security-account queries. |

## Notes

- Printing: the report workspace's Print button first shows every row of paged sections ("All rows") and then calls
  `window.print` through `IJSRuntime` in `OnAfterRenderAsync` (the only JS interop of the area; there is still no
  script file). When the browser's own print command is used on a paged report, a `print-only` notice says which rows
  are on paper. The investment tables (portfolio, advanced portfolio, capital gains) print the visible `DataTable`
  page through a plain `onclick="window.print()"`; `Components/PrintNotice` adds the same kind of notice and the CSV
  download is the complete output.
- Drill-down: an account link opens the general ledger with the period of the report it was clicked in (`from`/`to`,
  or everything up to `date` for position reports). On the general ledger itself, and from the transaction dialog, only
  the account filter changes in place, so dates, other options and a loaded saved configuration stay.
- A report is re-run when the book changes, but the page of rows is kept (`PagedReportView.ResetKey` goes back to page 1
  only when the options changed).
- Unsaved input survives book changes: the budget amount editor keeps typed amounts until they are saved or the account
  is closed; report settings and the tax entity form reload only when another book is opened (`BookIdentity` in `Ui.cs`,
  a weak reference compared inside the read gate; local because Web.Shared has no book identity).
- Amount boxes with a rejected entry (the shared `AmountInput` keeps the previous value) block saving: the pages listen
  to `ErrorChanged` and refuse to submit until the box is corrected or emptied.
- A reinvested dividend stores a description only (the engine call has no number or notes), so those two fields are
  hidden in that mode; its fees need a fees account.
- Drill-down targets stay inside the area: account -> general ledger, transaction/split -> modal, invoice and owner ->
  the matching registry report in the generic runner.
- The leg table of the stock transaction kinds (which amounts each kind uses) is private in the engine, so
  `TradePage` carries a copy to show the right fields; the engine's `Validate` remains the authority and its messages
  are shown under the form.
- All mutations run through `BookComponentBase.Try` (signed-in user, friendly `AccountingException` messages) and are
  disabled when the book is read-only or the role cannot edit the ledger.
- Charts on the price page are thinned to at most 240 points; tables page at 25-50 rows.
- Budgets: SHARED.md assigns budgets to this area, so a compact editor lives at `/insights/budgets`. Budget notes per
  cell are not editable there.
- Engine issues found by the interactive tests and their fixes: `docs/ui-engine-issues/Insights.md`.
- The export buttons of the report workspace are disabled, with the reason as tooltip, when
  `ReportRegistry.ExportUnavailableReason` says the result cannot be exported in that format.
- The trade assistant shows the engine's message when a sale exceeds the holding; it has no check of its own.
