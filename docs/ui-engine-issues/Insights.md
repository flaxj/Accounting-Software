# Engine issues found by the interactive Insights tests

All fixed by the integrator; regression tests are in the owning engine test project (`IntegrationRegressionTests.cs`).

| Issue | Fix |
|---|---|
| `ChartReports.SeriesAccounts` dropped selected accounts deeper than `levels` (the securities pie showed "No data" at the default of two levels) | An account below the limit with no selected ancestor at the limit is its own series. `Charts.razor` still starts the securities pie at the depth of the deepest security, as a convenience. |
| A `Sell` of more shares than held was accepted and opened a short position | `StockTransactions` refuses it (also `BuyToCoverShort` beyond the short position) unless `SkipKindCheck`; the page's own check was removed. |
| `LotService.DeleteLot` was not atomic when a gains transaction lay in a locked period: members released, then the delete vetoed | Vetoes are asked for first (`Book.GetDeleteVetoes`); nothing changes when one objects. `OverrideReadOnly` does not lift the period lock, by contract: wrap the call in `PeriodLock.Override`. |
| Exports offered that cannot work (`totals-csv` on the reconciliation report or without subtotals) | The reconciliation report no longer lists `totals-csv`; `ReportRegistry.ExportUnavailableReason` tells the workspace when to disable a button. |

Left as is: `Ui.Shares` formatting (cosmetic).
