# Ledger area (`/ledger`)

Library: `src/AccountingSoftware.Web.Ledger`. Navigation group "Bookkeeping" (Order 100-180), registered in `AreaNav.cs`.

## Routes

| Route | Page | What it does |
|---|---|---|
| `/ledger` | `Pages/Index.razor` | Hub: key figures, links to every Ledger page, recently used registers. |
| `/ledger/accounts` (`?edit={accountId}`) | `Pages/Accounts.razor` | Chart of accounts: tree with balances and totals by type, show/hide hidden and placeholder accounts, create (with an opening balance for currency accounts) / edit / re-parent / delete (own and sub-account transactions: move, delete whole transactions or remove the splits, with the number of affected transactions), merge an account into another of the same type and commodity (module references are re-pointed), merge duplicate siblings (identical ones, optionally also same-named ones after aligning code/description/colour/notes), renumber account codes, CSV export. |
| `/ledger/register/{accountId}` | `Pages/Register.razor` | Account register with running balance: basic, auto-split and journal styles, double line, saved view options, inline new-transaction entry (multi-split, quick-fill, foreign amount and rate, next number), reconcile-state column, transfer dialog, and per-transaction actions (edit, duplicate, reverse, void/unvoid, delete, approve, read-only override). |
| `/ledger/journal` | `Pages/Journal.razor` | General journal: all transactions of all accounts in journal form with a date range, new entry and the same transaction actions. |
| `/ledger/find` (`?account={accountId}`, `?approval=no|yes`) | `Pages/Find.razor` | Find transactions: every criterion of the query facade (description, memo, number, action, notes, date posted / reconciled, value, share price/quantity, account, all accounts, reconcile state, balanced, closing), an "include voided" switch, and local transaction filters for approval, document references and entering user (applied to the step's kernel query); match all/any, new search / refine / add / delete from results. `?approval=no` runs the "not approved" search of the hub tile on arrival. |
| `/ledger/transactions/{id}` | `Pages/Transaction.razor` | One transaction: details, splits, document references, approval, read-only state and all actions; link to its audit trail. |
| `/ledger/commodities` | `Pages/Commodities.razor` | Commodities: list currencies and securities (in-use filter, namespace filter), add / edit / remove, fraction, ISIN/CUSIP, display symbol, quote flag, source and time zone. |
| `/ledger/prices` (`?commodity={uniqueName}`) | `Pages/Prices.razor` | Price database editor: list with commodity and date filters, price-history chart, add / edit / remove prices, remove old prices (cut-off, sources, keep last weekly/monthly/quarterly/fiscal period/scaled). |
| `/ledger/close` | `Pages/PeriodClose.razor` | Period close assistant: preview, closing entries to chosen equity accounts, lock the period, close all outstanding periods, history with reopen of the latest close, manual period lock (administrator), fiscal year end. |
| `/ledger/integrity` | `Pages/Integrity.razor` | Integrity check: scrubber dry run for the whole book or one account subtree, findings with links to the account/transaction, repair of all fixable findings. |
| `/ledger/trail` (`?txn={transactionId}`) | `Pages/Trail.razor` | Transaction journal (audit trail): every journal record with filters for user, record kind, operation/category, date range, overrides and text; detail with split images and before/after values; TSV export. |
| `/ledger/setup` | `Pages/Setup.razor` | Book setup wizard: create a new book (currency, company, options, fiscal year end) or add to the open book; choose built-in or uploaded account templates with preview; review the merged hierarchy, placeholder flags and opening balances; apply. |

## Roles

- Viewing: every signed-in user.
- Entering and changing transactions, accounts, commodities, prices, integrity repair, adding accounts with the wizard: users with `CanEditLedger`.
- Approving, closing and reopening periods, fiscal year end: users with `CanApprove`.
- Moving or removing the period lock directly: administrators.
- A read-only book disables every mutating control.

## Implemented locally (not in Web.Shared)

All in `src/AccountingSoftware.Web.Ledger`:

- `Components/LedgerStyles.razor` - area CSS (`.lg-*` classes) built on the shared CSS variables; included by every page.
- `Components/EnterArea.razor` - wrapper that saves a form on Enter (the shared forms have no submit-on-Enter helper). Account pickers stay outside it because Enter picks an option there.
- `Components/RegisterTable.razor` - register/journal table with multi-line rows and its own pager (25/50/100/250 rows); the shared `DataTable` has one line per item.
- `Components/TxnEditor.razor` - transaction entry form (basic and split mode, quick-fill, foreign amounts, documents, rebalance and read-only override prompts).
- `Components/TxnPanel.razor` - transaction details and actions, used in the register, journal, find and transaction pages.
- `Models/LedgerModels.cs` - view models and `LedgerMaps` (mapping, save logic through the engine's register service, period-lock override), `InvalidInputs` (tracks amount boxes with invalid text; candidate for Web.Shared).

## Notes

- Editing a price removes the old price and adds the new one (the engine keeps one price per commodity pair and day).
- The setup wizard builds its review list for a new book against an in-memory scratch book; the real book is created by `BookHost.NewBook` only on "Create the book", then the templates and opening balances are applied and the book is saved.
- Manual changes of the period lock are recorded in the transaction journal as `ledger.period.lock` events.
- Engine issues and their workarounds (no public account merge, non-atomic template apply / opening balances, one remove switch in `AccountDeletion`) are in `docs/ui-engine-issues/Ledger.md`.
- Merge goes through `Account.MergeDuplicateChildren` (the only kernel path that tells modules which account takes over); see the engine-issues file for the side effects.
- Document references in the transaction panel are changed with `Transaction.EditMetadata` (keeps the approval, works on read-only transactions and in a closed period, no override). The transaction editor still saves them with the ordinary edit, together with the ledger content.
- Clearing or un-clearing a split from the R column sets no reconciled date; only a reconciliation does.
- A new book gets its "read-only after N days" option after the opening balances are posted; a failed wizard run is undone, so it can be repeated.
- Amount boxes: the shared `AmountInput` keeps its old value while its text is invalid. Every Ledger form listens to `ErrorChanged` through `InvalidInputs` (`Models/LedgerModels.cs`) and refuses to save until the box is corrected.
- Journal and search rows have no anchoring split; their collapsed line shows the transaction's debit and credit totals in the transaction currency and its accounts.
- Integrity repair runs on the scope of the dry run that was reviewed and is disabled when the book or the scope picker changed since.

## Behaviour settled by the interactive tests

- **Self-approval is refused.** A user cannot approve a transaction they entered (register, journal, find and
  transaction page): inline error "You (name) entered this transaction yourself; ...". The rule itself is enforced
  by `BookHost` for every book and every caller; `LedgerMaps.Approve` only supplies the plain sentence.
- **Account type and parent can be changed together** in the account editor (an Asset account moved below
  Expenses and made an Expense account in one save); the kernel checks each change against the other's old value,
  so the page applies them in the order that passes.
- **A voided transaction** shows "Voided by ... on ...: reason" as a warning banner in the transaction panel.
- **Period close** uses information notices (not errors) for "you may not close periods / the book is read-only"
  and for "the next closing date cannot be closed yet".
- Times (entered, approved, voided, journal records) are shown in local time (`Money.DateTime`), so their day
  agrees with the book dates.
