# Business area (`AccountingSoftware.Web.BusinessUi`)

Customers, vendors, employees, jobs, their documents (invoices, bills, expense vouchers, credit notes),
payments, tax tables, billing terms, aging, statements and company information. Route prefix `/business`.
Every page reads through `BookHost.Read` and changes the book through `BookHost.Execute` (via
`BookComponentBase.Read` / `Try`), so every mutation is attributed to the signed-in user.

## Routes

| Route | Page | Description |
|---|---|---|
| `/business`, `/business/overview` | `Pages/Overview.razor` | Receivable and payable totals, open/overdue/unposted counts, age chart, due reminder (when "notify when due" is on), next documents to pay and collect, links to every page. |
| `/business/customers` | `Pages/Customers.razor` (hosts `Components/OwnerList.razor`) | Customer list with search, inactive toggle, CSV download, create and edit (addresses, terms, tax table, currency, credit limit, discount, active flag). |
| `/business/vendors` | `Pages/Vendors.razor` (hosts `Components/OwnerList.razor`) | Vendor list with the same functions. |
| `/business/employees` | `Pages/Employees.razor` (hosts `Components/OwnerList.razor`) | Employee list with the same functions (username, rate, workday, credit card account). |
| `/business/jobs` | `Pages/Jobs.razor` (hosts `Components/OwnerList.razor`) | Job list with the same functions (owner customer or vendor, rate, active flag). |
| `/business/owner/{type}/{id}` | `Pages/OwnerPage.razor` | One customer, vendor, employee or job: details, balance, documents, jobs, billable expenses, edit, delete, process payment, statement link. `type` is `customer`, `vendor`, `employee` or `job`. |
| `/business/invoices` | `Pages/Invoices.razor` (hosts `Components/DocumentList.razor`) | Customer invoices with status filters (all, unposted, open, overdue, paid), search, CSV download, new invoice. |
| `/business/bills` | `Pages/Bills.razor` (hosts `Components/DocumentList.razor`) | Vendor bills with the same filters. |
| `/business/vouchers` | `Pages/Vouchers.razor` (hosts `Components/DocumentList.razor`) | Employee expense vouchers with the same filters. |
| `/business/credit-notes` | `Pages/CreditNotes.razor` (hosts `Components/DocumentList.razor`) | Credit notes of all three kinds with the same filters. |
| `/business/document/new` | `Pages/DocumentEditor.razor` | New document. Query: `owner=Type:guid`, `family=customer\|vendor\|employee`, `credit=true`, `copy={id}` (duplicate), `flip=true` (copy as credit note or back). |
| `/business/document/{id}` | `Pages/DocumentEditor.razor` | Document editor: header, line grid (date, description, action, account, quantity, price, discount type and how, taxable, tax included, tax table, billable/bill-to on bills), live totals, save, delete, duplicate, copy as credit note, post (date, due date, A/R-A/P account, memo, accumulate splits, auto-apply pre-payments, exchange rates), unpost (optionally reset tax tables), apply pre-payments, pay, write off, add billable expenses (charge back), print view. |
| `/business/document/{id}/print` | `Pages/DocumentPrint.razor` | Printable document with company header, addresses, lines, tax summary, totals and payments. |
| `/business/payments` | `Pages/Payments.razor` | Payments, offsets and write-offs with filters; process payment or refund (document/lot selection, auto-apply, pre-payment, offsetting, exchange rate, existing transaction), write off, reverse, delete. |
| `/business/due` | `Pages/Due.razor` | Due-bills reminder: documents due within a chosen number of days, payable and receivable, with a pay button. |
| `/business/aging/receivable` | `Pages/Aging.razor` | Receivable aging by customer with buckets, options (as-of date, age by due or post date, zero balances, inactive), chart, CSV, print, unprocessed splits. |
| `/business/aging/payable` | `Pages/Aging.razor` | Payable aging by vendor and employee with the same functions. |
| `/business/statements` | `Pages/Statements.razor` | Customer, vendor, employee or job statement for a period with opening and closing balance, optional account, CSV, print. Query: `owner=Type:guid`. |
| `/business/tax-tables` | `Pages/TaxTables.razor` | Tax tables: list, create, edit entries (account, percentage or value), delete when unused. |
| `/business/terms` | `Pages/Terms.razor` | Billing terms: days or proximo, due days, discount days and percentage, cutoff; delete when unused. |
| `/business/company` | `Pages/Company.razor` | Company information, business preferences (defaults, due reminder, tax settings), document and owner numbering, lot check and repair. |

All routes above except the detail, editor and print pages are registered in `AreaNav.cs` (groups
"Business" and "Business setup"); the others are reached from lists and buttons.

## Local helpers (nothing was needed from Web.Shared that is missing)

* `Biz.cs` - URLs, owner keys (`Type:guid`), labels, document status, view-model rows, CSV.
* `Components/BizStyles.razor` - a small `<style>` block built on the shared CSS variables (line grids,
  totals box, print layout, tiles). It also lets the account list of `AccountPicker` escape the sideways
  scrolling line grid (`.biz-grid-scroll .combo-list`), which would otherwise clip it.
* `Components/QtyInput.razor` - input for quantities, prices and rates (`Rational`, simple arithmetic, up to
  six decimals); `AmountInput` rounds to the commodity fraction and is used for money only.
* `Components/OwnerSelect.razor`, `IdSelect.razor`, `AddressFields.razor` - select boxes and the address form.
* `Components/OwnerEditor.razor` - create/edit dialog for customers, vendors, employees and jobs.
* `Components/PaymentDialog.razor` - process payment, refund, offset, pre-payment and write-off dialog.

## Notes

* Engine entities are live objects: editors copy them to view models inside a read gate, apply the changes
  inside one `Execute` and restore the previous field values when the engine rejects the change.
* Live totals and new-line defaults come from the engine (an unsaved document built from the form inside a
  read gate), so the form never re-implements tax or discount arithmetic.
* Posting and payment transactions are shown as number, date and amount; there are no links to the Ledger
  area's transaction pages because routes of other areas are not part of this library's contract.
* No engine defects were found; there is no `docs/ui-engine-issues/BusinessUi.md`.

## Review fixes

- **One routable component per list route.** The router reuses a component instance when two routes map to the same
  component type and it has no parameters, so `OnParametersSet` never ran on in-app navigation. The owner and document
  lists are now `Components/OwnerList.razor` (`Type`) and `Components/DocumentList.razor` (`Family`, `CreditNotes`),
  each hosted by four thin pages. Do not put several parameterless `@page` routes on one component.
- **`QtyInput.ErrorChanged`** (local component): raised with the message when the text is rejected and with null when
  it is valid again. The document editor tracks rejected grid cells and blocks Save / Post / Duplicate / Print with
  "Line n: the quantity is not valid ..."; the post-dialog and charge-back rate boxes block their dialogs the same
  way. `QtyInput` drops rejected text when its bound value is changed from outside, and the grid rows are re-keyed on
  every reload. The other forms using `QtyInput` (owner editor, payment dialog, tax tables, terms) show the inline
  message but do not yet block their save on it.
- **Record rows in `DataTable` need `Key`**: records compare by value, so two identical rows would give duplicate
  `@key`s. The unprocessed-entries table (split id) and the billable-expenses table (entry id) now pass one.
- **Document editor**: Print view, Duplicate and Copy as credit note save unsaved edits first (and stop when the save
  fails). Choosing the owner re-defaults the lines that still carry the previous owner's defaults (tax table, tax
  included, discount, job rate) and says so in a toast.
- **Company and preferences**: every field and counter remembers the value it was loaded with; saving writes only
  what this user changed, and unedited fields follow changes made by other users.
- **Payment dialog**: the owner list also offers inactive owners that still have open items.
- **Duplicate numbers and locked periods** (integration): the engine now refuses a document number that is already
  used (`ErrorCode.Duplicate`, shown as "Already exists: ..."). Changes in a closed period go through
  `LockOverride.Begin` (`PeriodLock.Override` with the reason the user gave); the engine's own override flags do not
  lift the period lock.
