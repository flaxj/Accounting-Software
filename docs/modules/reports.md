# Reports module (`AccountingSoftware.Reports`)

Read-only reporting on top of the kernel and the Business, Investments and Scheduling modules. A report is a
registered definition (id, name, menu category, option set, run function). Running one gives a `ReportResult`:
a neutral model of sections, rows, typed cells and charts for the UI to render, plus a typed `Data` record with the
exact figures. Three renderers (HTML, CSV, plain text) work for every report; some reports add their own export type.

All money is exact `Rational`. Reports never modify the ledger. The only things this module stores in the book are
saved report configurations, the `reports.*` book slots and the tax slots described below.

Namespace for everything: `AccountingSoftware.Reports`.

## 1. Start-up

```csharp
ReportsModule.Register();   // once, before loading or saving a book; idempotent
```

`Register()` also registers Business, Investments and Scheduling (the reports read them) and the persisted entity
`SavedReportConfiguration` (discriminator `reports.savedConfig`).

## 2. Registry and running a report

```csharp
var registry = ReportRegistry.Default;                 // the 47 standard reports
foreach (var group in registry.ByCategory)             // menu: category -> definitions (InMenu only)
    foreach (var def in group) Console.WriteLine($"{group.Key}: {def.Id} - {def.Name}");

// run with defaults, or configure options in place
ReportResult bs = registry.Run(book, "balance-sheet", o =>
{
    o.Set("date", new DateOnly(2026, 6, 30));
    o.Set("compareColumns", 2);
    o.Set("compareStep", StepSize.Quarter);
});

// or build an option set first (this is what an options dialog edits)
ReportOptions options = registry.CreateOptions("income-statement");
options.Set("from", RelativeDate.StartThisYear).Set("to", RelativeDate.Today);
ReportResult result = registry.Run(book, "income-statement", options);
```

| Member | Purpose |
|---|---|
| `ReportRegistry.Default` | Shared registry with the standard reports. `StandardReports.CreateRegistry()` makes a fresh one. |
| `Register(ReportDefinition)` | Adds a custom report (see section 11). |
| `All`, `ByCategory`, `Find(id)`, `Get(id)` | Lookup. `Get` throws `AccountingException(NotFound)`. |
| `CreateOptions(id)` | A new `ReportOptions` with the report's defaults. |
| `Run(book, id, configure?)`, `Run(book, id, options)` | Runs a report. |
| `ExportTypesOf(id)` | `html`, `csv`, `text` plus the report's own types. |
| `Export(result, format, formatting?)` | Renders a result (section 6). |

Every report has two common options: `reportName` (the title; defaults to the report's name) and `optionsSummary`
(when on, the result's `OptionSummary` is printed by the renderers).

A report that cannot run with the given options (no accounts, no budget chosen, nothing matched) does not throw: it
returns a result with no sections and a message in `Notices`. Invalid option values throw
`AccountingException(InvalidArgument)` from `ReportOptions.Set`.

## 3. Options

`ReportOptions.Definitions` lists the `OptionDefinition`s of a report in dialog order:
`Key`, `Label`, `Page` (dialog tab), `Kind`, `Default`, and per kind `EnumType`, `EntityKind`, `Min`/`Max`,
`AccountTypes` (the account types the picker should offer), `Help`.

| `OptionKind` | Stored value | `Set` also accepts | Typed getter |
|---|---|---|---|
| `Text` | `string` | | `Text(key)` |
| `Flag` | `bool` | | `Flag(key)` |
| `Integer` | `int` (range checked) | `long` | `Integer(key)` |
| `Number` | `Rational` | `int`, `long`, `decimal` | `Number(key)` |
| `Date` | `ReportDate` | `DateOnly`, `RelativeDate` | `DateValue(key)`, `Date(book, key)` (resolved) |
| `Choice` | value of `EnumType` | | `Choice<TEnum>(key)` |
| `Account` | `Guid?` | `Account` | `Account(book, key)` |
| `Accounts` | list of ids; `null` = the report's default selection | `IEnumerable<Account>` | `Accounts(book, key)` |
| `Commodity` | unique name (`CURRENCY::USD`); `null` = book default currency | `Commodity` | `Commodity(book, key)` |
| `Entity` | `Guid?` of a module entity (`EntityKind`: `sched.budget`, `business.owner`, `business.invoice`) | `IEntity` | `Entity(key)` |

Other members: `Has(key)`, `IsSet(key)`, `Reset(key)`, the indexer (raw value), `Describe()` (key -> display text)
and `ToStorage()` / `Load(dictionary)` (string form of the option values, used by saved configurations).

**Dates.** A `ReportDate` is an absolute day or a `RelativeDate` (`Today`, `StartThisMonth`, `EndPreviousQuarter`,
`OneMonthAgo`, `StartAccountingPeriod`, ... 31 values). Relative dates resolve against the book clock when the report
runs, so a saved configuration stays "this year". `StartAccountingPeriod`/`EndAccountingPeriod` use
`ReportSettings.PeriodStartMonth/Day`.

**Option groups shared by many reports**

| Keys | Meaning |
|---|---|
| `currency`, `priceSource`, `showForeign`, `showRates` | Report currency, conversion rule (`ExchangeSource`), show original foreign amounts beside converted ones, add a `rates` section. |
| `accounts`, `depth` (0 = all levels), `flatten` / `depthBehavior`, `showZeroAccounts`, `omitZeroFigures`, `parentBalance` (`ParentBalanceMode`), `parentSubtotals` | Account tree selection and layout. |
| `from`, `to` (period reports) or `date` (position reports) | Dates, inclusive. |
| `closingPattern`, `closingCase`, `closingRegex` (and `adjusting...`) | How closing / adjusting entries are recognised by description. Transactions flagged as closing by the kernel always count as closing. |
| `step` (`StepSize`: `Day`, `Week`, `TwoWeek`, `Month`, `Quarter`, `HalfYear`, `Year`), `showTable` | Charts over time. |

`ExchangeSource`: `AverageCost` (net value / net quantity of the ledger, including booked gain and loss splits, so a
holding converts to its book value), `WeightedAverage` (gross volume-weighted ledger rate), `PriceDbBefore`,
`PriceDbNearest`, `PriceDbLatest`. A commodity without any rate converts to zero; it never throws.

## 4. Result model

```
ReportResult
  ReportId, Title, Subtitle, GeneratedAt, Currency, Header (company, preparer, prepared-for, comments)
  Notices        : messages to show above the report
  OptionSummary  : key -> text of the options used
  Data           : typed figures (GetData<T>())
  Sections[]     : ReportSection
      Id, Title
      Columns[]  : ReportColumn(Key, Heading, Numeric)
      Rows[]     : ReportRow(Kind, Indent, IndentColumn, Cells[], AccountId?, TransactionId?, SplitId?)
      Text[]     : free text lines
      Chart      : ChartData?
      Children[] : nested sections; LayoutColumns = grid width, ColumnSpan = width of a child in its parent's grid
```

- `RowKind`: `Header`, `Data`, `Subtotal`, `Total`, `Note`, `Spacer`. Indent the cell at `IndentColumn` by `Indent` levels.
- `ReportCell.Kind`: `Text`, `Amount` (`Value` + `Commodity`; optional `Detail` = the original per-commodity amounts
  when "show foreign" is on), `Number` (`Places`), `Percent` (ratio, 0.25 = 25 %), `Date`, `Blank`. `Span` is a column
  span; `LinkId` is the id of the account, transaction, invoice or owner to navigate to.
- `cell.Format(format)` gives display text; `ReportFormat` controls culture, date format, digit grouping, commodity
  suffix and negative style. `ReportFormat.Default` is invariant with ISO dates.
- `ChartData`: `Kind` (`Bar`, `StackedBar`, `Line`, `Pie`), `Title`, `Categories` or `Dates`, `Series`
  (`ChartSeries(Name, Values, AccountId?)`), `Currency`. `result.Charts` enumerates every chart in the result.
- Helpers: `result.FindSection(id)` (searches nested sections), `section.FindRow(label)` (first cell text),
  `row.CellAt(column)`, `result.GetData<T>()` (throws `InvalidState` if the data has another type).

```csharp
var r = registry.Run(book, "balance-sheet");
var total = r.FindSection("assets")!.FindRow("Total Assets")!;
string text = total.Cells[1].Format();
Rational exact = r.GetData<BalanceSheetData>().TotalAssets;
```

Use `Data` for logic and drill-down, the sections for display. Amounts in sections already carry display sign
(credit-normal accounts shown positive according to the report and the book's sign-reversal setting).

## 5. Standard reports

Defaults are shown after `=`. `tree` stands for `accounts, depth, flatten, showZeroAccounts, omitZeroFigures,
parentBalance=Immediate, parentSubtotals=false`; `cur` for `currency, priceSource, showForeign=true, showRates=false`.
Use `registry.CreateOptions(id).Definitions` for the authoritative list with labels and pages.

### 5.1 Assets & Liabilities

| Id | Options (beyond the common ones) | `Data` | Section ids |
|---|---|---|---|
| `balance-sheet` | `date=Today`, `compareColumns=0` (0..24), `compareStep=Year`, `singleColumn=true`, `standardOrder=true`, `tree` (`depth=3`), `cur` (`PriceDbNearest`), `labelAssets/Liabilities/Equity`, `totalAssets/Liabilities/Equity` | `BalanceSheetData` | `assets`, `liabilities`, `equity` (nested in `columns` when two-column), `rates` |
| `equity-statement` | `from=StartAccountingPeriod`, `to=Today`, `accounts`, `cur`, closing pattern | `EquityStatementData` | `equity` |
| `account-summary` | `date`, `tree` (`depthBehavior=Summarize` instead of `flatten`), `cur`, `showBalance=true`, `showCode=true`, `showDescription`, `showType`, `showNotes` | `AccountSummaryData` | `accounts` |
| `sx-summary` | as `account-summary` plus `from=Today`, `date=OneMonthAhead`: balances including scheduled transactions due in the window | `AccountSummaryData` | `accounts` |
| `general-ledger` | transaction-report options with ledger presets (section 5.3) | `TransactionReportData` | `transactions` |
| `net-worth-barchart`, `net-worth-linechart` | `from=StartThisYear`, `to=Today`, `step=Month`, `currency`, `priceSource=WeightedAverage`, `showTable`, `accounts`, `showComponents=true`, `showNet=true` | `TimeSeriesData` (series `Assets`, `Liabilities`, `Net Worth`) | `chart`, `table` |
| `assets-over-time`, `liabilities-over-time` | as above plus `levels=2`, `longNames`, `chartKind=Bar`, `stacked=true`, `maxSeries=8`, `percentage`, `sort=Amount` (`ChartSortMethod`) | `TimeSeriesData` (one series per account at `levels`; a selected account below `levels` with no selected ancestor at that level is a series of its own; the rest in `Other`) | `chart`, `table` |
| `assets-piechart`, `securities-piechart`, `liabilities-piechart` | `to=Today`, `currency`, `priceSource=PriceDbNearest`, `accounts`, `levels=2`, `longNames`, `showTotal=true`, `showPercent=true`, `maxSlices=7`, `sort=Amount` | `ChartReports.PieData(Slices, Total, Currency)` | `chart` |
| `balance-forecast` | `accounts` (bank/cash), `from=Today`, `to=SixMonthsAhead`, `step=Day`, `currency`, `priceSource`, `showReserve`/`reserve`, `showTarget`/`target`, `showMinimum`, `showTable` | `TimeSeriesData` (series `Balance`, `Minimum`, optional `Reserve`, `Target`) | `chart`, `table` |
| `portfolio` | `date`, `currency`, `priceSource` (Investments `ReportPriceSource`, `PriceDbLatest`), `accounts`, `includeZeroShares`, `sharePlaces=4` | Investments `PortfolioReport` | `portfolio` |
| `advanced-portfolio` | as `portfolio` plus `basisMethod=Average`, `preferPriceList=true`, `feeHandling=IncludeInBasis` and one `show...` flag per column | Investments `AdvancedPortfolioReport` | `portfolio` |
| `investment-lots` | `from`, `to`, `wholeHistory`, `priceSource=PriceDbBefore`, `accounts`, `includeClosedLots=true`, `longTermYears=1`, `sharePlaces=4`, `showChart=true` | Investments `InvestmentLotsReport` | `lots:<accountId>`, `chart` |

`BalanceSheetData(Date, Currency, Assets, Liabilities, EquityAccounts, TotalAssets, TotalLiabilities, Equity,
RetainedEarnings, TradingGains, UnrealizedGains, TotalEquity, TotalLiabilitiesAndEquity)` plus `Comparatives`
(earlier dates, most recent first). `TotalAssets == TotalLiabilitiesAndEquity` holds: retained earnings, trading
gains and unrealized gains are computed lines. With `priceSource=AverageCost` holdings are valued at book value, so
`UnrealizedGains` is zero.

`EquityStatementData(From, To, Currency, StartCapital, NetIncome, Investments, Withdrawals, UnrealizedGains,
CapitalIncrease, EndCapital)`; `EndCapital` equals the balance sheet's `TotalEquity` at `To` for the same price source.

### 5.2 Income & Expense

| Id | Options | `Data` | Section ids |
|---|---|---|---|
| `income-statement`, `profit-and-loss` (same report, other title) | `from=StartAccountingPeriod`, `to=Today`, `compareColumns=0`, `compareStep=Year`, `tree` (`depth=3`; default accounts: income and expense), `cur`, `labelRevenue/Trading/Expenses`, `totalRevenue/Trading/Expenses`, `twoColumn=false`, `standardOrder=true`, closing pattern | `IncomeStatementData` | `revenue`, `trading` (only when trading accounts are selected), `expenses`, `net` |
| `trial-balance` | `from`, `to`, `variant` (`TrialBalanceVariant`: `Current`, `PreAdjusting`, `WorkSheet`), `accounts`, `grossAccounts`, `incomeSummaryAccounts`, `currency`, `priceSource=AverageCost`, `showForeign=false`, `showRates`, adjusting and closing patterns | `TrialBalanceData` | `trial-balance` |
| `cash-flow` | `from`, `to`, `currency`, `priceSource`, `showRates`, `fullNames=true`, `showSelected=true`, `accounts` (default: bank, cash, asset, stock, mutual), `depth=2`, `includeSubaccounts`, `excludeTrading=false` | `CashFlowData` | `selected`, `money-in`, `money-out`, `difference` |
| `income-expense-barchart`, `income-expense-linechart` | as the net-worth charts | `TimeSeriesData` (series `Income`, `Expense`, `Net Profit`) | `chart`, `table` |
| `income-over-time`, `expense-over-time` | as `assets-over-time` plus `averaging=None` (`Averaging`) | `TimeSeriesData` | `chart`, `table` |
| `income-piechart`, `expense-piechart` | as the asset pie plus `from=StartThisYear`, `averaging` | `ChartReports.PieData` | `chart` |
| `cash-flow-barchart` | `from`, `to`, `step=Month`, `currency`, `priceSource`, `showTable`, `accounts`, `includeSubaccounts`, `excludeTrading` | `TimeSeriesData` (series `Money In`, `Money Out`, `Net Flow`) | `chart`, `table` |

`IncomeStatementData(From, To, Currency, Revenue, Trading, Expenses, TotalRevenue, TotalTrading, TotalExpenses,
NetIncome)` plus `Comparatives`. All three totals are positive in their normal direction and
`NetIncome = TotalRevenue + TotalTrading - TotalExpenses`. The `net` section's row is labelled
"Net income for Period" or "Net loss for Period".

`TrialBalanceData(Variant, From, To, Currency, ColumnGroups, Rows, Totals, NetIncome?, BalancedTotals?)`; each
`TrialBalanceRow(Account?, Label, Columns)` has one `DebitCredit(Debit?, Credit?)` per column group (one group for
`Current`/`PreAdjusting`, five for `WorkSheet`). Debit and credit totals are equal: at `AverageCost` every account
converts to its book value; with a price-database source an "Unrealized Gains" / "Unrealized Losses" row absorbs the
valuation difference.

`CashFlowData(From, To, Currency, Accounts, MoneyIn, MoneyOut, TotalIn, TotalOut)` with `Difference`.

### 5.3 Transaction reports (General)

`transaction-report`, `general-ledger` (in the Assets & Liabilities menu) and `reconciliation-report` share one
engine and one option set; they differ in defaults. `Data` is `TransactionReportData` (`Splits` in display order,
`Columns`, `Subtotals`, `GrandTotal`, `From`, `To`, `LedgerShape`, `Total(columnKey, commodity)`); rows carry
`SplitId`, `TransactionId` and `AccountId` for drill-down. Sections: `transactions`, optional `subtotal-table`. Extra
export type `totals-csv` (`TransactionReports.TotalsCsvFormat`): the subtotals and grand total only
(`transaction-report` and `general-ledger`; the reconciliation report has no subtotals and does not offer it).
`registry.ExportUnavailableReason(result, format)` returns null when a result can be exported in a format and
otherwise the sentence to show (for example a `totals-csv` of a run without subtotals); a UI disables the button
with it instead of offering an export that fails.

| Page | Keys |
|---|---|
| General | `from`, `to`, `detail` (`DetailLevel.Single`/`MultiLine`), `commonCurrency`, `showOriginalCurrency`, `currency`, `priceSource` |
| Accounts | `accounts` (empty by default, so the report shows a notice until accounts are chosen; `general-ledger` defaults to all accounts), `accountNameFilter` (+`Regex`, +`Exclude`), `filterAccounts` + `filterType` (`AccountFilterType`: counter-account filter) |
| Filter | `transactionFilter` (+`Regex`, +`CaseInsensitive`, +`Exclude`), `dateSource` (`TrepDateSource`), `reconcileFilter`, `voidFilter`, `closingFilter` |
| Sorting | `primaryKey`/`secondaryKey` (`TrepSortKey`), `primarySubtotal`/`secondarySubtotal`, `primaryDateSubtotal`/`secondaryDateSubtotal` (`DateSubtotal`), `primaryOrder`/`secondaryOrder` |
| Display | `showDate`, `showReconciledDate`, `showEnteredDate`, `showNum`, `showDescription`, `showMemo`, `showNotes`, `showAccountName`, `fullAccountName`, `showAccountCode`, `showOtherAccountName`, `fullOtherAccountName`, `showOtherAccountCode`, `showShares`, `showPrice`, `amount` (`AmountDisplay`: `None`, `Single`, `Double`), `showAccountBalance`, `showSubtotalTable`, `subtotalsOnly`, `showGrandTotal`, `runningTotals`, `signReverse` (`SignReverse`) |

The enum members are the choices: `TrepSortKey` = `None, AccountName, AccountCode, Date, ReconciledDate,
ReconciledStatus, RegisterOrder, CorrespondingAccountName, CorrespondingAccountCode, Amount, Description, Number,
TransactionNumber, Memo, Notes`; `DateSubtotal` = `None, Daily, Weekly, Monthly, Quarterly, Yearly`;
`ReconcileFilter` = `All, Unreconciled, Cleared, Reconciled`; `VoidFilter` = `NonVoidOnly, VoidOnly, Both`;
`ClosingFilter` = `ExcludeClosing, IncludeBoth, ClosingOnly`; `SignReverse` = `Global` (the book setting), `None`,
`IncomeExpense`, `CreditAccounts`; `RunningTotals` = `None, All, Grand, Sub`.

`reconciliation-report` has no `amount` / `showAccountBalance` options and defaults to `dateSource=Reconciled`,
`primaryKey=ReconciledStatus`, `from=StartPreviousQuarter`.

`general-journal`: `limitDates=false`, `from`, `to`, `accounts`, `showNum`, `showMemo`, `fullAccountName=true`,
`showTotals`. Data `TransactionReports.GeneralJournalData`; section `journal`.

### 5.4 Taxes

| Id | Options | `Data` |
|---|---|---|
| `income-gst-statement` | `from=StartPreviousQuarter`, `to=EndPreviousQuarter`, `salesAccounts`, `purchaseAccounts`, `taxAccounts`, `format` (`TransactionReports.GstFormat`: `Default`, `AuBas`, `UkVat`), `individualColumns`, `showGrossBalance`, `showNetBalance`, `showTaxPayable`, `currency`, `primaryDateSubtotal`, `transactionFilter` | `TransactionReportData`; export `totals-csv` |
| `tax-schedule` | `from`, `to`, `period` (`TaxPeriod`), `accounts` (empty = all tax-related), `currency`, `suppressZero=true`, `briefNames`, `showTransfers`, `showTxfParameters`, `suppressMemo`, `suppressDetail`, `disableSpecialDates`, `conversionDate` (`TaxConversionDate`) | `TaxReportData`; sections `form:<form>:<copy>`; export `txf` |

### 5.5 Budget

All take `budget` (an entity option of kind `sched.budget`; unset = the budget service's default budget). Without a
budget the report returns a notice. Period selectors are Scheduling's `BudgetPeriodSelector` with a `...Manual`
period number.

| Id | Options | `Data` |
|---|---|---|
| `budget-report` | `rangeStart=First`, `rangeEnd=Last`, `accumulate`, `accounts`, `depth=0`, `showBudget=true`, `showActual=true`, `showDifference`, `showNotes`, `showTotal=true`, `showZeroRows` | Scheduling `BudgetReport`; section `budget` |
| `budget-income-statement` | `usePeriodRange`, range, `tree`, `cur`, `standardOrder` | `BudgetIncomeStatementData`; section `net` among others |
| `budget-balance-sheet` | `tree`, `cur`, `splitRetained=true`, `standardOrder` | `BudgetBalanceSheetData` |
| `budget-flow` | `period=Current`, `periodManual`, `accounts`, `currency`, `priceSource` | `BudgetFlowData` (`Income`, `Expenses`, `Transfers`, `RemainingBudgeted`, `RemainingActual`); section `remaining` among others |
| `budget-barchart` | range, `account` (required), `runningSum=true`, `chartKind=Bar` | `TimeSeriesData` (series `Budget`, `Actual`); section `chart` |

### 5.6 Business

| Id | Options | `Data` |
|---|---|---|
| `receivable-aging`, `payable-aging` | `date`, `byDueDate=true`, `accounts`, `sort` (Business `AgingSort`), `descending`, `showZeroBalances`, `includeInactive`, `address` (`AgingAddress`) | Business `AgingReport`; sections `aging:<accountId>`, `unprocessed` |
| `customer-report`, `vendor-report`, `employee-report`, `job-report` | `owner` (entity `business.owner`, required and of the matching type), `account`, `from`, `to`, `showDate`, `showDueDate`, `showReference`, `showType`, `showDescription`, `showSale`, `showTax`, `showDebits`, `showCredits`, `showBalance`, `linkDetail` (`LinkDetail`), `showAging=true` | Business `OwnerStatement`; sections `address`, `statement`, `aging` |
| `customer-summary` | `from`, `to`, `incomeAccounts`, `expenseAccounts`, `currency`, `sort` (`CustomerSummarySort`), `descending`, `showZeroRows`, `showInactive`, `showNoCustomer=true` | `CustomerSummaryData(From, To, Currency, Lines, Total)`; section `customers` |
| `printable-invoice` | `invoice` (entity `business.invoice`, required), one `show...` flag per column and block, `extraNotes` | Business `PrintableInvoice`; sections `details`, `lines`, `notes` |

### 5.7 Multicolumn

`multicolumn-view` and `dashboard` lay other reports out in a grid. Options: `reports` (comma-separated
`id`, `id:span` or `saved:<configuration name>[:span]`) and `columns=2` (1..6). The dashboard preset is
`account-summary:2, income-expense-barchart:2, expense-piechart, income-piechart`. The result has one section `grid`
(`LayoutColumns` = columns) whose children `child:<n>:<reportId>` hold each child's sections with their
`ColumnSpan`; `Data` is `List<ReportResult>`. Containers cannot be nested; a child that fails or is unknown becomes a
notice. `DashboardReports.ParseChildren` / `FormatChildren` convert the `reports` text.

## 6. Rendering and export

```csharp
string html = registry.Export(result, "html");                       // self-contained page, inline CSS, SVG charts
string csv  = registry.Export(result, "csv");                        // RFC 4180, CRLF, plain numbers
string text = registry.Export(result, "text", new ReportFormat { NegativeInParentheses = true });
string txf  = registry.Export(taxResult, "txf");                     // tax-schedule only
```

`HtmlReportRenderer.Render`, `CsvReportRenderer.Render` and `TextReportRenderer.Render` can be called directly. The
HTML has no scripts; rows get the CSS classes `header`, `subtotal`, `total`, `note`, `spacer`, numeric cells `n` and
negative amounts `neg`. A Blazor UI will normally render `ReportResult` itself and use the renderers for
download/print. A format the report does not support throws `InvalidArgument`.

## 7. Charts over time: date convention

`TimeSeriesData(Dates, Series, Currency)`; `data["Assets"]` gets a series by name. Every series has one value per
date and the dates are distinct.

- **Balance series** (net worth, assets/liabilities over time, forecast): the dates are `from`, `from + step`, ...
  not after `to`, plus `to` itself when the last step falls before it (`ChartReports.Points`). The value at date D is
  the position at the end of day D.
- **Flow series** (income/expense, category flows, cash-flow chart): one interval per stepped date
  (`ChartReports.Intervals`), running to the day before the next step and the last one to `to`. A point is labelled
  with the first day of its interval and holds the flow over the interval; the last interval may be shorter.

Month-based steps are computed from the start date, so a series starting on the 31st does not drift.

## 8. Saved configurations

```csharp
var store = new SavedReportStore(book);
var options = registry.CreateOptions("income-statement").Set("from", RelativeDate.StartThisQuarter);
SavedReportConfiguration cfg = store.Save("Quarterly P&L", "income-statement", options);   // name made unique
ReportResult r = store.Run(cfg);
ReportOptions edit = store.LoadOptions(cfg);   // edit, then:
store.Update(cfg, edit);
store.Rename(cfg, "P&L (quarter)");            // AccountingException(Duplicate) if taken
store.Delete(cfg);
```

Also `List()`, `Find(id)`, `FindByName(name)`, `MakeUniqueName(name)`. Configurations are module entities
(`Name`, `ReportId`, `Options` as strings) and round-trip in the book file. Writes require a writable book. A saved
configuration appears in a multicolumn view as `saved:<name>`.

## 9. Book-level settings

`ReportSettings.For(book)`: `Preparer`, `PreparedFor`, `Comments` (book slots `reports.preparer`,
`reports.preparedFor`, `reports.comments`; shown in `ReportResult.Header`), `PeriodStartMonth` / `PeriodStartDay`
(`reports.period.startMonth` / `reports.period.startDay`, default 1 January; used by the accounting-period relative
dates) and the read-only `CompanyName` (the Business module's `business.company.name` slot).

## 10. Tax information

`TaxInfo` reads and writes what the tax report uses. Storage: the kernel's `Account.TaxRelated` flag, the
`WellKnownSlots.TaxCode` account slot, account slots `reports.tax.payerNameSource` and `reports.tax.copyNumber`, book
slots `reports.tax.name` and `reports.tax.entityType`.

```csharp
TaxInfo.SetEntityType(book, "F1040");
TaxInfo.SetTaxName(book, "J. Doe");
TaxInfo.Set(salary, taxRelated: true, code: "N261", payer: PayerNameSource.Parent, copy: 1);
string shown = TaxInfo.Describe(salary);                 // text for an account-list column
TaxCode? code = TaxInfo.Resolve(salary);
```

Also `GetCode/SetCode`, `GetPayerNameSource/SetPayerNameSource`, `GetCopyNumber/SetCopyNumber`, `GetTaxName`,
`GetEntityType`, `PayerName(account, code)`.

`TaxCodeTable.Default` holds the codes per (entity type, `TaxCategoryGroup`, code). It ships a starter set of common
US codes plus `N000` ("Tax Report Only - No TXF Export") in every group; the host adds more with `Register`.
`TaxCodeTable.EntityTypes` lists the entity types; `TaxCodeTable.GroupOf(accountType)` gives the group whose codes an
account may use. `TaxReports.Compute(book, from, to, ...)` returns `TaxReportData` (lines with `TaxDetail` splits)
without going through the registry; `TaxReports.ResolvePeriod` maps a `TaxPeriod` to dates;
`TaxReports.TxfApplicationName` is the name written in the TXF header.

## 11. Computing without the registry, and custom reports

Each statement exposes its calculation: `BalanceSheetReport.Compute`, `IncomeStatementReport.Compute`,
`TrialBalanceReport.Compute`, `CashFlowReport.Compute`, `EquityStatementReport.Compute`,
`ChartReports.NetWorth / IncomeExpense / CategorySeries / Breakdown / Forecast`,
`BusinessReports.SummarizeCustomers`. Building blocks:

- `ExchangeRates(book, source, reportCurrency, reportDate)`: `Rate`, `Convert`, `Sum(collector)`, `HasRate`, `With(source)`.
- `CommodityCollector`: per-commodity totals (`Add`, `Merge`, `+`, `-`, `Get`, `ToMonetaries`).
- `Balances`: `BalanceAt`, `PeriodChange`, `ValueChange`, `CostValueAt`, `TreeOrder`, `OfTypes`, `OfClasses`.
- `AccountTable.Build(book, accounts, AccountTableOptions)`: the account tree rows used by the statements.
- `Steps.Add / DateList / Days`, `AccountClasses`, `TransactionPattern`.

```csharp
var ex = new ExchangeRates(book, ExchangeSource.PriceDbNearest, book.DefaultCurrency, today);
BalanceSheetData d = BalanceSheetReport.Compute(book, Balances.TreeOrder(book), today, ex);

registry.Register(new ReportDefinition
{
    Id = "cash-position", Name = "Cash Position", Category = ReportCategories.Custom,
    Options = b => b.Date("date", "Date", "General", RelativeDate.Today),
    Run = ctx =>
    {
        var result = ctx.NewResult();
        var date = ctx.Options.Date(ctx.Book, "date");
        var s = result.AddSection("cash", null, new ReportColumn("account", "Account"), new ReportColumn("balance", "Balance", true));
        foreach (var a in Balances.OfTypes(ctx.Book, AccountType.Bank, AccountType.Cash))
            s.Add(RowKind.Data, 0, a, ReportCell.Label(a.FullName, a.Id), ReportCell.Amount(Balances.BalanceAt(a, date).Get(a.Commodity), a.Commodity));
        return result;
    },
});
```

A definition may add `ExportTypes` and an `Export(result, type)` function. `ctx.Notice(message)` returns the
"cannot run" result.

## 12. Deliberate differences from GnuCash

- **Comparison columns.** Balance sheet and income statement have `compareColumns` / `compareStep` instead of a
  separate multicolumn statement. Earlier columns step the day *after* the period end, so month ends stay month ends:
  30 June -> 31 March -> 31 December; 1 April..30 June -> 1 January..31 March; 28 February 2025 -> 29 February 2024.
- **Trading accounts in the income statement.** A trading gain is shown positive and adds to net income, so the
  income statement, equity statement and balance sheet agree on a book that uses trading accounts. (The reference
  behaviour applies the raw sign there, which turns a trading gain into a loss.) Trading accounts are only part of
  the income statement when they are selected in `accounts`.
- **Average cost includes booked gains.** The `AverageCost` rate counts zero-quantity gain/loss splits towards the
  cost total, so the default trial balance balances after securities have been sold at a gain. `WeightedAverage`
  ignores those splits.
- **Cash flow** has an `excludeTrading` option to leave trading accounts out as counter-accounts.
- **Chart points** follow section 7: no duplicate end point; balance points are end-of-day positions on their date.
- **Renderers** produce plain HTML/CSV/text without style sheets; charts are data for the UI (SVG in the HTML export).
- **Tax table.** Only a starter set of US tax codes ships with the module; a full locale table is registered by the
  host through `TaxCodeTable.Register`.
