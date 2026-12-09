# Demo company

"Load demo company" on the Book page (or `BookHost.LoadDemoCompany()`) builds the books of **Harbor Lane Consulting
Ltd**, writes them to `demo-company.book` in the data directory and opens that file. The code is
`src/AccountingSoftware.Web.Shared/Demo/DemoData.cs`; `tests/AccountingSoftware.Web.Tests/DemoDataTests.cs` checks
everything stated here.

FY is the financial year (by default the last complete calendar year), P = FY - 1. The books cover P and FY in
full, plus the first weeks of FY + 1 (to 10 February) so that subsequent receipts, open items and upcoming
scheduled transactions exist. The demo is built with its own clock that moves day by day through that time, so
entry timestamps, approvals and the journal look as if the books had been kept as they went along; after loading,
the real clock applies.

## Content

| Module | What is in the demo |
|---|---|
| Kernel | About 620 balanced transactions, USD, account codes on the main accounts, document references and approvals |
| Reconciliation | Chart of accounts from the templates `business`, `fixedassets` and `brokerage`; opening balances on P-01-01; monthly reconciliation of the checking account and the credit card, quarterly of the savings account; fiscal year end 31 December; P closed with closing entries and a period lock on FY-01-12 |
| Business | 4 customers (Net 30, 5 % sales tax), 5 vendors (Net 15); four sales invoices a month collected 20 to 40 days later; vendor bills (office supplies, electricity, mobile; accountant quarterly; insurance yearly) paid by numbered cheque; company information; January invoices of FY + 1 still unpaid |
| Scheduling | "Office rent" (monthly, entered automatically) and "Software licences renewal" (yearly, first due FY+1-03-01, 14 days notice); "Budget FY" with monthly amounts, set as default |
| ImportExport | The monthly bank fee is imported as a statement line (with its online id) |
| Investments | Shares of ACME (NASDAQ): bought twice in P, 80 sold in FY with a realized gain, quarterly dividends, month-end prices |
| Fixed assets | Vehicle and office equipment with monthly depreciation; equipment bought in April FY |
| Accounts for a loan | `Liabilities:Bank Loan` (2300) and `Expenses:Interest Expense`, unused, so that the loan assistant can be tried at once |
| Other | Opening balance of the checking account 185,250.00 (the account is never overdrawn); payroll on the 25th, credit-card purchases settled the next month, quarterly transfers to savings, savings interest, quarterly sales-tax remittance |

Price list (also `DemoData.PriceList` and book slot `web.demo.priceList`): Consulting hour 120.00, Support plan
(monthly) 450.00, Workshop day 1,500.00, Site survey 780.00. Invoice lines use these names as their description.

## Users

| User | Role | In the demo |
|---|---|---|
| `admin` (Ada Admin) | Admin | Sets up the book, opening balances, budget |
| `clerk` (Carl Clerk) | Bookkeeper | Invoices, bills, payroll, journal entries, card purchases |
| `cashier` (Cora Cashier) | Bookkeeper | Receipts, payments, transfers |
| `manager` (Mia Manager) | Approver | Approves what others entered |
| `controller` (Connor Controller) | Approver | Reconciles, approves depreciation, closes the year |
| `auditor` (Sam Senior) | Auditor | Nothing yet: performs the audit |
| `partner` (Pat Partner) | Audit reviewer | Nothing yet: reviews the audit |

## Seeded audit defects

All in FY. Their ids are in the book slot `web.demo.defects` (`DemoData.DefectsOf(book)`, name to id). Apart from
these the books are clean: every other transaction of 1,000 or more is approved by someone other than the person
who entered it, has a supporting document or a business document behind it, and the scrubber reports nothing.

| # | Name | Defect | Found by (Audit module) |
|---|---|---|---|
| 1 | `unapprovedPayment` | FY-09-18: cheque of 18,750.00 to Harborview Fitouts, entered by `cashier`, never approved | Transaction authorization: "unapproved" |
| 2 | `selfApproved` | FY-06-27: cheque of 6,420.00 to Brightside Marketing, entered **and** approved by `clerk` | Transaction authorization: "self-approved"; segregation of duties: "enter-and-approve" |
| 3 | `unreconciledFinalMonth` | The checking account is reconciled to FY-11-30 only; December is open (id = the account) | Account reconciliations: "not-reconciled-to-period-end" |
| 4 | `offPriceInvoice` | FY-08-21: invoice to Cobalt Dental Group bills 4 "Workshop day" at 1,350.00 instead of 1,500.00 | Pricing accuracy: "price-deviation" (needs the price list loaded) |
| 5 | `duplicatePayment` | FY-10-24: the printer bill of Paperclip Office Supply (1,284.90) is paid twice on the same day with two cheques; the second payment is a credit with the vendor (id = the second payment) | Duplicate detection: "duplicate-transaction" |
| 6 | `invoiceNumberGap` | FY-05-13: an invoice was saved and deleted again, leaving one number missing in the customer invoice sequence (id = the deleted invoice) | Sequence completeness: "sequence-gap" |
| 7 | `cutoffInvoice` | An invoice to Dunmore Hotels dated (FY+1)-01-05 is posted on FY-12-30, pulling 9,639.00 into the audited year | Cutoff: "recorded-early" |
| 8 | `roundPeriodEndEntry` | FY-12-31: journal entry of exactly 25,000.00, Prepaid Expenses to Other Income, entered by `controller`, approved, without a supporting document | Vouching: "unsupported"; year-end scrutiny of round, period-end entries |

With an engagement for FY (authorization threshold 1,000, the price list loaded), the tests of controls and the
substantive tests of transactions over the whole population report exactly these exceptions (nine findings: defect
2 is reported by two tests).
