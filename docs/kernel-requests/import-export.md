# Kernel requests: ImportExport

No blocking requests. The module is built entirely on the documented kernel API
(`Transaction.SetOriginalEntry`, `Split.SetOnlineId`, `Account.FindSplitByOnlineId`, slots, `Collection<T>`).

Two small conveniences would remove workarounds; neither is required:

## importexport: price lookup by calendar day
Need:        `PriceDb.LookupDay(commodity, currency, DateOnly)` (the existing overload takes a `DateTimeOffset`).
Why:         CSV and QIF price import treat "a price already exists on that day" as the duplicate key.
Workaround:  `book.Prices.GetPrices(commodity, currency).FirstOrDefault(p => p.Date == date)`.

## importexport: original-entry stamp without a time
Need:        a way to record "originally entered elsewhere by X" when the source gives no entry time.
Why:         QIF and CSV files carry no entry timestamp; `SetOriginalEntry` requires one.
Workaround:  the module stamps the start of the posting day plus the record's sequence in milliseconds (this also
             keeps file order within a day). Hosts can switch the stamp off with `ImportSettings.StampOriginalEntry`.

## Status (integration)
`PriceDb.LookupDay(commodity, currency, DateOnly)` was added to the kernel and the workaround removed. The original-entry request is open; see `docs/KERNEL-REQUESTS.md`.
