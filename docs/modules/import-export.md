# ImportExport module

`AccountingSoftware.ImportExport` (namespace `AccountingSoftware.ImportExport`, references Core only, no third-party
packages). It reads QIF, OFX/QFX and CSV files, runs imported transactions through a matcher and a review model, and
writes CSV exports. Tests: `tests/AccountingSoftware.ImportExport.Tests` (the examples below mirror those tests).

Call `ImportExportModule.Register()` once at start-up. It registers the saved-preset entity
(`importexport.csvpreset`) and a book hook for account merges: mappings that pointed to the removed account are
re-pointed to the survivor (`AccountImportMap.Repoint`), and the import data the removed account owned as import
account (learned destinations, online account id, append choice) is carried over (`AccountImportMap.MergeOwnData`).

Rules that hold everywhere in the module:

* **Nothing is written to the book until the final step** (`ImportSession.Apply`, `QifImporter.Commit`,
  `CsvPriceImporter.Import`, `CsvAccountImporter.Import`). Exceptions: `OfxImporter.AssignAccount/CreateAccount` and
  `CsvTransactionImporter.MapAccount` store the user's mapping choice immediately.
* All amounts are `Rational`. Dates are `DateOnly`. Text parsing never depends on the server culture unless the
  user picks a `Locale` format.
* Run every call inside `book.Execute(user, ...)` in the web host. Created transactions are attributed to
  `book.CurrentUser` (`EnteredBy`) and additionally carry **original-entry attribution**
  (`Transaction.OriginalEnteredAt/By`) and the slot `import.source` (`"ofx"`, `"qif"`, `"csv"`).
* Domain errors are `AccountingException` with an `ErrorCode`.

## 1. The pipeline

```
file --parser--> ImportDraft[] --ImportSession (match, review)--> Apply() --> book
```

QIF has its own plan/commit path (section 5) because it also creates accounts and securities.

### ImportDraft

A transaction that is not in the book yet. `Splits[0]` is the *source split* in the account being imported; only
it takes part in matching. A draft with one split is unbalanced and gets a *destination account* during review.

```csharp
var draft = new ImportDraft { PostedDate = new DateOnly(2026, 6, 1), Description = "SUPERMARKET 123",
                              Currency = book.DefaultCurrency, Source = "ofx" };
var split = draft.AddSplit(bank, amount: -45.10m, value: -45.10m, memo: "card");
split.OnlineId = "FITID-1";                    // bank's unique id, if any
```

Other fields: `Num`, `Notes`, `VoidReason` (voided right after adding), `OriginalEnteredAt/By`, `LastSplit`
(hints for the balancing split: account, price, amount, memo, action, reconcile state), `SourceLine`; per split
`Action`, `ReconcileState`, `ReconcileDate`, `IsStockSplit`.

## 2. ImportSession: matcher and review model

```csharp
var session = new ImportSession(book, ImportSettings.Default);
IReadOnlyList<ImportRow> rows = session.AddDrafts(drafts);      // may be called several times

foreach (var row in session.Rows) { /* show row.Draft, row.Action, row.Matches, row.DestAccount */ }

session.SetAction(row, ImportAction.Add);          // Skip | Add | Clear | Update
session.SelectMatch(row, existingSplit);           // any split of the source account; null = no match
session.SetDestination(row, foodAccount);          // optional amount: for a destination in another commodity
row.AppendText = true;                             // Update: append instead of overwrite description/notes

ImportResult result = session.Apply();             // Added, Cleared, Updated, Skipped, Failed, CreatedTransactions, Warnings
```

What `AddDrafts` does:

1. **Duplicate detection by online id.** A draft whose source split's `OnlineId` already exists on a split of
   the same account (or earlier in the same session) is dropped silently; `session.DuplicatesDropped` counts
   them ("N previously imported transactions"). Drafts without a source account count in `InvalidDropped`.
2. **Candidates.** Existing splits of the source account posted within
   `MatchDateHardLimitDays` (42) of the imported date range that have no online id yet.
3. **Scoring** (`session.Score(draft, split)`), per candidate:

   | Heuristic | Condition | Score |
   |---|---|---|
   | Amount | equal / within `FuzzyAmount` (2) / otherwise | +3 / +2 / -5 |
   | Date | same day / within `DateThresholdDays` (4) / more than `DateNotThresholdDays` (14) / between | +3 / +2 / -5 / 0 |
   | Number | both non-empty and equal (numerically or as text) / different | +4 / -2 |
   | Memo | equal ignoring case / first half equal | +2 / +1 |
   | Description | same rule as memo | +2 / +1 |

   Candidates below `DisplayThreshold` (1) are not listed. `MatchInfo.UpdateProposed` is true unless amount and
   date both matched exactly. "Number" is the split action when `book.UseSplitActionForNum` is set.
4. **Default action.** No match: Add. Best score >= `ClearThreshold` (6): Update when enabled and
   `UpdateProposed`, else Clear. Best score <= `AddThreshold` (3): Add. In between: Skip (or Update, or Add,
   depending on `SkipEnabled` / `UpdateEnabled`).
5. **Conflicts.** Two rows never keep the same existing split as top match: the higher score keeps it, ties go
   to the earlier row, the loser falls back to its next match or to Add.
6. **Destination guess** for unbalanced rows (section 3). A `LastSplit.Account` hint wins.

`row.Matches` is sorted best first; `row.SelectedMatch`, `row.MatchSelectedManually`, `row.PreviousAction`,
`row.NeedsDestination`, `row.DestValue`, `row.ComputeDestAmount()` and
`session.GetPendingMatch(existingSplit)` (`None | Auto | Manual`: is this split already claimed by a row?) are
there for the review grid.

What `Apply` does per row (rows are independent; a failing row gets `Status = Failed` and `Error`, e.g. when
the matched transaction is read-only):

* **Skip**: nothing.
* **Add**: creates the transaction. An unbalanced draft with a destination gets a balancing split (amount per
  `ComputeDestAmount`; unknown rate: rate 1 with a warning); without a destination the kernel balances to
  `Imbalance-CUR`. The source split is marked Cleared unless the file gave it a state
  (`ImportSettings.MarkAddedAsCleared`, switch off when restoring a backup). Original-entry stamp:
  `draft.OriginalEnteredAt` or, when the source has no time, the start of the posting day plus the file
  sequence in milliseconds (keeps file order within a day); `OriginalEnteredBy` defaults to `import:<source>`.
  `ImportSettings.StampOriginalEntry = false` turns the stamp off. A price (source `SplitImport`) is recorded
  for splits in another commodity.
* **Clear**: the matched split becomes Cleared if it was not reconciled and receives the draft's online id.
* **Update**: posting date, amount and value of the matched split are overwritten; when the matched
  transaction has exactly one other, unreconciled split it is re-balanced (a cleared/reconciled one is left
  alone, with a warning, and the kernel adds an imbalance split); the memo is copied when non-empty;
  description and notes are overwritten or, with `AppendText`, appended as `old|new` unless already contained.
  Then the Clear steps. The append choice is remembered per account (`AccountImportMap.GetAppendText`).
* After Add/Clear/Update the destination is learned (section 3).

`ImportSettings` is an immutable record: `ImportSettings.Default with { ClearThreshold = 7, UseBayes = false }`.

## 3. AccountImportMap: learned mappings

Stored in account slots (prefix `import.`), so they are saved with the book.

```csharp
IReadOnlyList<string> tokens = AccountImportMap.Tokenize(draft);         // description words, weekday name, memo words
Account? guess = AccountImportMap.FindBayes(bank, tokens, out int p);    // p in 1/100000; returned only when >= 90000
AccountImportMap.AddBayes(bank, tokens, fuel);                           // learn (the session does this itself)

AccountImportMap.Add(book, bank, AccountImportMap.DescriptionCategory, "City Parking", fuel);   // exact-text maps
Account? a = AccountImportMap.Find(book, bank, AccountImportMap.DescriptionCategory, "City Parking");
// categories: DescriptionCategory, MemoCategory (per base account), CsvAccountCategory (book-wide: pass null)

AccountImportMap.SetOnlineId(bank, "123456789 000111222");               // WellKnownSlots.ImportOnlineAccountId
Account? found = AccountImportMap.FindByOnlineId(book, "123456789 000111222");   // exact, else longest unique prefix

// import-map editor
foreach (ImportMapEntry e in AccountImportMap.List(book)) { /* e.BaseAccount, e.Category, e.Key, e.TargetAccount (null = gone), e.Count */ }
AccountImportMap.Remove(book, entry);
AccountImportMap.RemoveDangling(book);                                   // entries whose target account was deleted

// done automatically when accounts are merged; callable for a manual "move import data" action
AccountImportMap.MergeOwnData(from: oldBank, to: bank);   // adds Bayes counts, copies text mappings the target lacks,
                                                          // the online id if the target has none, and the append choice
```

Bayes: for each token the share of each account among that token's observations is multiplied up
(`product`, and `1 - share` into a second product); probability = `product / (product + productDiff)`;
accounts are not penalised for tokens they were never seen with. The weekday token is always English, so the
map does not depend on the UI language. Guesses pointing to deleted accounts are ignored.

## 4. OFX / QFX

```csharp
OfxDocument doc = OfxParser.Load(path);            // or Parse(string | byte[] | Stream); SGML (1.x) and XML (2.x)
var importer = new OfxImporter(book);
OfxImportBatch batch = importer.Prepare(new[] { doc });       // several files at once are fine

foreach (OfxStatementImport st in batch.Statements)
    if (st.Account is null)                         // not seen before: ask the user
        importer.AssignAccount(st, chosenAccount);  // or importer.CreateAccount(st, parent) from st.Default* values
                                                    // either one remembers the online id on the account
importer.CreateDrafts(batch);
session.AddDrafts(batch.Drafts);                    // review, Apply()
// then a second pass with batch.HeldBackDrafts (see below)
```

* Bank (`STMTRS`) and credit-card (`CCSTMTRS`) statements. `OfxStatement.OnlineAccountId` is
  `BANKID [BRANCHID] ACCTID` (just `ACCTID` for cards); accounts are found again through
  `AccountImportMap.FindByOnlineId`. Default new-account type: checking/savings/money market -> Bank, credit
  line and credit card -> Credit, CMA -> none (ask). A remembered account whose commodity differs from the
  statement currency (`CURDEF`) is **not** used: `st.Account` stays null and `batch.Warnings` says why, exactly
  as `AssignAccount` throws for such an account.
* Draft: posting date = `DTPOSTED`, else `DTUSER`, else today; description = `NAME` (or `PAYEE/NAME`), else
  `MEMO`; number = `CHECKNUM`, else `REFNUM` (a literal "null" is dropped); split memo = `MEMO`;
  **`OnlineId` = `FITID`**; amount = `TRNAMT` (times `CURRATE` if given), positive = money into the account;
  notes = `OFX ext. info: |Trans type:...|Memo:...|Date funds available:...|Server trans ID (conf. number):...|Standard Industrial Code:...|Payee ID:...`;
  `OriginalEnteredAt` = the posting timestamp, `OriginalEnteredBy` = `ofx:<BANKID>`.
* Transactions without an amount, or of a statement without an account, are skipped
  (`batch.SkippedTransactions`, `batch.Warnings`).
* **Held-back drafts.** When two accounts of the batch contain a transaction with the same absolute amount and
  date, the second one goes to `batch.HeldBackDrafts`. Review these in a second `ImportSession` *after*
  applying the first: the matcher then pairs the second leg of the transfer with the transaction just added.
* `st.EndingBalance` / `st.EndingBalanceDate` (from `LEDGERBAL`) can prefill the reconcile dialog.
* `OfxImporter.Read(text)` = parse + prepare + create drafts for statements whose account is already known.

## 5. QIF

```csharp
QifFile file = QifFile.Load(path);                 // or QifFile.Parse(text, defaultAccountName)
QifFormatChoices formats = file.DetectFormats();
if (formats.IsAmbiguous) { file.DateFormat = ...; file.NumberFormat = ...; }   // ask the user; defaults = first candidates

var importer = new QifImporter(book);
var options = new QifImportOptions { DefaultStatus = ReconcileState.NotReconciled };
QifMappings mappings = importer.ProposeMappings(new[] { file }, options);       // optional: let the user edit
mappings.Categories["Groceries"].Path = "Expenses:Food";
options.Mappings = mappings;

QifImportPlan plan = importer.Convert(new[] { file }, options);     // plan.Accounts, .Commodities, .Transactions, .Prices, .Warnings
if (plan.CommodityConflicts.Count > 0) { /* show them; remap or set options.Currency, Convert again - Commit would throw */ }
var duplicates = importer.FindDuplicates(plan);                     // show; the user confirms a subset
QifImportResult result = importer.Commit(plan, confirmedDuplicates);
```

* **Parsing.** Sections `!Account`, `!Type:Cat|Class|Security|Prices|Bank|Cash|CCard|Oth A|Oth L|Invst|Port`,
  `!Option:AutoSwitch` / `!Clear:AutoSwitch`; raw field texts are kept on `QifTransaction`. Transactions
  without a date are discarded with a warning (`file.Warnings`). `Invst` and `Port` sections hold investment
  records (`IsInvestment`, `N` is the action). `401(k)/403(b)` and `Mutual` sections are bank registers, except
  that a record carrying a security (`Y`) or quantity (`Q`) is read as an investment record.
* **Format detection.** Date formats d-m-y, m-d-y, y-m-d, y-d-m and number formats decimal/comma survive when
  every value in the file is valid under them. Dates accept `- / . '` separators and undelimited 8 digits;
  years `< 50` are 20xx, `50..1901` are 1900 + y, `> 19000` are 1900 + (y - 19000). Amounts ignore `$ ' +`, a
  minus anywhere negates, `12 1/2` style fractions are accepted.
* **Mappings.** QIF accounts go to remembered paths, existing accounts of the same name, or
  `Assets:<name>` / `Liabilities:<name>` (type from the QIF account type); categories to `Income:<cat>` /
  `Expenses:<cat>` (income flag from the category list, else from the sign of the first use); `/class` suffixes
  are dropped; no category goes to `Unspecified`. Mappings are remembered in the book at commit
  (`RememberMappings`).
* **Currency and commodity check.** The whole plan uses one currency: `options.Currency`, else the currency
  shared by the existing accounts the file's QIF accounts map to (noted in `plan.Warnings` when it is not the
  book default), else the book default. Every existing account the plan posts into must have the commodity the
  plan uses for it (the import currency; the security for `<brokerage>:<security>`). Mismatches are listed in
  `plan.CommodityConflicts` (`AccountPath`, `ExpectedCommodity`, `ActualCommodity`) and in `plan.Warnings`, and
  **`Commit` throws `AccountingException` (`InvalidState`) before writing anything** while one remains among the
  transactions to be committed. Let the user map to another account, set `options.Currency`, or exclude the
  transactions, then `Convert` again. QIF has no exchange rates, so nothing is ever posted at an assumed rate.
* **Bank transactions.** Description = payee (memo when there is no payee; otherwise memo goes to notes),
  number = `N`; one far split per `S` line (or one for `L`), the near split totals them; near reconcile state:
  `X`/`R` reconciled, `*`/`C` cleared, else `DefaultStatus`; a payee starting with `**VOID**` gives a voided
  transaction (reason "QIF"). `[Account]` categories are transfers.
* **Opening balance.** A first record with payee "Opening Balance" and category `[X]` in a file that names no
  account defines the account X; its other side goes to `options.EquityAccount`
  (`Equity:Retained Earnings`). Otherwise the account is `file.DefaultAccountName` (the file name).
* **Investments.** Actions (with aliases): buy/buyx, sell/sellx, shrsin/shrsout, reinv*, div/intinc/cg*/
  rtrncap/miscinc/miscexp/margint and their `x` variants, xin/xout, stksplit. Securities are matched to
  existing commodities by symbol or name, else planned as new ones; the security account is
  `<brokerage path>:<security>`; default income/expense accounts are `Income:Dividends:<brokerage>:<security>`,
  `Income:Interest:...`, `Income:Cap. gain (long|mid|short):...`, `Income:Cap Return:...`,
  `Expenses:Commissions:<brokerage>`, `Expenses:Margin Interest:<brokerage>`. A stock split (`Q` = ten times the
  ratio) becomes one stock-split leg that adds `balance * (ratio - 1)` shares at zero value. Unknown or missing
  actions are reported in `plan.Warnings` and skipped. Signs: the action gives the direction and `T`/`O` are
  used as written, so a negative `Div`, `IntInc`, `MiscInc`... record (a reversal) reduces the income. Only for
  trades and share movements (buy*, sell*, shrs*, reinv*) are `T` and `Q` read unsigned, with a warning in
  `plan.Warnings` when a negative number was normalised.
* **Transfers recorded twice.** A transfer that appears from both accounts in the import (same date, opposite
  amount) is imported once (`plan.TransferHalvesMerged`). This includes the cash side of investment records:
  `BuyX/SellX/DivX/IntIncX/CG*X/RtrnCapX/MargIntX/Misc*X ... L[Checking]` in the brokerage account pairs with
  the `L[Brokerage]` record in Checking; the investment transaction is kept and the bank-side half dropped
  (its number/payee are merged in). `QifPlannedTransaction.QifAccountPath` is the account the record was read
  from (the brokerage account for investment records); `NearAccountPath` is the account of the first split.
* **Duplicates against the book.** `FindDuplicates`: an existing split in the same account with the same amount
  within 7 days. Pass the confirmed ones to `Commit`, or set `plannedTransaction.Excluded = true`.
* **Prices** become user prices of type "unknown" unless a price exists for that day.
* `Commit` creates securities, accounts (with parents), transactions (attributed, original entry
  `import:qif`) and prices; `result.Warnings` lists records that could not be posted.

## 6. CSV transaction import

```csharp
var settings = new CsvTransactionImportSettings
{
    Separators = ";", SkipStartLines = 1, DateFormat = ImportDateFormat.DayMonthYear, NumberFormat = ImportNumberFormat.Comma,
    ColumnTypes = { TransPropType.Date, TransPropType.Description, TransPropType.Amount, TransPropType.AmountNeg, TransPropType.Memo },
};
settings.SetBaseAccount(bank);                     // or an Account column

var importer = new CsvTransactionImporter(book, settings);
importer.LoadFile(path);                           // or Load(text)
// preview grid: importer.ColumnCount, importer.Lines (Fields, Skipped, Errors, ErrorText)

IReadOnlyList<string> problems = importer.Verify();           // empty = ready
foreach (string name in importer.UnresolvedAccounts) importer.MapAccount(name, pickedAccount);   // remembered in the book
importer.SkipErrorLines = true;                    // optional: skip instead of block
session.AddDrafts(importer.CreateDrafts());
```

* **Tokenising** (`CsvTokenizer`): delimited (any character of `Separators`, `"` quotes with `""` escape, line
  breaks inside quotes, optional backslash escapes via `EnableEscape`, off by default) or fixed width
  (`ColumnWidths`). Empty lines are dropped; short lines are padded.
* **Skipping**: `SkipStartLines`, `SkipEndLines`, `SkipAltLines`, and error lines when `SkipErrorLines`.
* **Columns** (`TransPropType`): transaction level `UniqueId, Date, Num, Description, Notes, Commodity,
  VoidReason`; split level `Action, Account, Amount, AmountNeg, Value, ValueNeg, Price, Memo, RecState, RecDate`;
  transfer side (two-split mode only) `TAction, TAccount, TAmount, TAmountNeg, TMemo, TRecState, TRecDate`.
  Amount-like types may be assigned to several columns (summed). Required: Date, Description, Amount or
  Amount (Negated), and an Account column or a base account (multi-split: an Account column).
* **Two-split mode** (default): every line is a transaction; with a transfer account the second split is created,
  otherwise the matcher proposes a destination. **Multi-split mode** (`MultiSplit = true`): a line whose
  transaction-level fields are empty or equal to the previous transaction's joins it as another split.
* **Numbers are strict.** `ImportText.TryParseAmount(text, format, out value)` accepts only what fits the
  selected `NumberFormat`: digits, one decimal separator, group separators (the format's, `'` or a blank) between
  groups of exactly three digits; around the number a sign, parentheses, blanks and a currency symbol or code.
  `12,50` or `1.234,56` under `Period`, `1,234.56` under `Comma`, `1e3` are line errors ("could not be
  understood as a number") that block the import until the format is corrected or the lines are skipped - they
  are never silently misread. The price import uses the same parser.
* **Values.** `amount = sum(Amount) - sum(AmountNeg)`; value = Value column, else the amount (same commodity),
  else minus the transfer amount, else `amount * Price`, else the nearest price in the book, else an error.
  Transaction currency = Commodity column if it is a currency, else the account's currency (nearest ancestor's
  for a security account). Reconcile letters `n c y f v` (`y` needs a reconcile date; `v` reads as `n`).
* Accounts resolve through the saved CSV account map, then by full name.
* CSV drafts carry no online id, so duplicates are found by scoring only.

### Presets

```csharp
CsvPresets.Save(book, "My bank", importer.Settings);                       // CsvImportPreset entity, saved with the book
foreach (var p in CsvPresets.List(book, CsvPresetKind.Transactions)) { /* p.Name, p.IsBuiltIn */ }
importer.ApplyPreset(CsvPresets.Find(book, CsvPresetKind.Transactions, "My bank")!);
CsvPresets.Delete(book, CsvPresetKind.Transactions, "My bank");
```

Built-in, read-only: `CsvPresets.NoSettingsName` ("No Settings") and `CsvPresets.ExportFormatName`
("Export Format"), which reads the multi-line transaction export of section 8 (1 header line, multi-split).
A preset stores the base account by id and full name (`ResolveBaseAccount(book)`).

## 7. CSV price and account import

```csharp
var prices = new CsvPriceImporter(book, new CsvPriceImportSettings
{
    ColumnTypes = { PricePropType.Date, PricePropType.FromSymbol, PricePropType.FromNamespace, PricePropType.Amount, PricePropType.ToCurrency },
});
prices.LoadFile(path);
PriceImportSummary s = prices.Import(overwrite: false);       // Added, Duplicated, Replaced, Failed, Errors ("line N: ...")
```

The commodity and/or currency may be fixed in the settings (`FromCommodity = "NASDAQ::ACME"`, `ToCurrency = "USD"`)
instead of columns. One price per pair and day: an existing one is kept (`Duplicated`) or, with `overwrite`,
replaced. New prices: source user price, type "last", value rounded to currency fraction x 10000.

`CsvAccountImporter.Import(book, text)` reads the account-tree export (section 8): existing accounts (by full
name) only get non-empty code, description, notes and colour; new accounts are created under their parent
(top level with a warning when the parent is missing). Returns `AccountImportSummary`.

## 8. CSV export

```csharp
string tree = CsvExporter.ExportAccountTree(book);
string txns = CsvExporter.ExportTransactions(book, new[] { bank, visa }, from, to, simpleLayout: false,
                                             new CsvExportOptions { Separator = ";", QuoteAll = false, DateFormat = "yyyy-MM-dd" });
// both also have TextWriter overloads
```

Lines end with CRLF. A field is quoted when it contains the separator, a quote, CR or LF (or always with
`QuoteAll`); quotes are doubled.

**Account tree** (`CsvExporter.AccountTreeColumns`), all accounts depth-first:

`Type, Full Account Name, Account Name, Account Code, Description, Account Color, Notes, Symbol, Namespace, Hidden, Tax Info, Placeholder`

Type is the upper-case `AccountType` name (`BANK`, `EXPENSE`, `CREDIT`, ...); Symbol/Namespace are the account
commodity; the three flags are `T`/`F`.

**Transactions, multi-line** (`CsvExporter.TransactionColumns()`), one row per split, register order per account:

`Date, Transaction ID, Number, Description, Notes, Commodity/Currency, Void Reason, Action, Memo, Full Account Name, Account Name, Amount With Sym, Amount Num., Value With Sym, Value Num., Reconcile, Reconcile Date, Rate/Price`

With `book.UseSplitActionForNum` column 3 is headed `Transaction Number` and column 8 `Number/Action`.

**Transactions, simple** (`CsvExporter.SimpleTransactionColumns`), one row per transaction seen from the selected account:

`Date, Account Name, Number, Description, Full Category Path, Reconcile, Amount With Sym, Amount Num., Value With Sym, Value Num., Rate/Price`

Field rules: Date in `DateFormat`; Transaction ID = transaction Guid; Commodity/Currency = `NAMESPACE::MNEMONIC`;
"With Sym" = sign, commodity symbol, thousands separators (`-$1,234.50`, `ACME 3.0000`); "Num." = plain decimal
(`-1234.50`). Amounts are written at the precision of the split's account (`Account.Scu`, which may be finer
than the commodity fraction), values at the transaction currency's fraction; a fraction that is not a power of
ten (1/8) is written with as many places as the value needs (`0.125`). Helpers: `CsvExporter.Plain(value,
commodity)` / `Plain(value, fraction)` and `WithSymbol(value, commodity[, fraction])`; Reconcile = `n c y f v`; Reconcile Date only for `y`; Rate/Price =
value / amount to 6 significant figures (simple layout prints `0` for voided transactions); voided
transactions are written with their former amounts, former notes and void reason; category = the other
split's full account name or `-- Split Transaction --`. A transaction touching several selected accounts is
written once, the selected account's split first; trading-account splits are omitted unless a trading account
itself is exported.

Export -> import round trip: `ExportTransactions` (multi-line, default options) + preset "Export Format" +
`ImportSettings.Default with { MarkAddedAsCleared = false }` reproduces the transactions.

## 9. Slots and names owned by this module

| Where | Key | Content |
|---|---|---|
| account | `import.onlineAccountId` (`WellKnownSlots.ImportOnlineAccountId`) | bank's account identifier |
| account | `import.map.bayes` | token -> account id -> count |
| account / book | `import.map.desc`, `import.map.memo`, `import.map.csv-account-map` | text -> account id |
| account | `import.appendText` | remembered append choice |
| book | `import.qif.accountMap`, `import.qif.categoryMap` | QIF name -> account path |
| transaction | `import.source` | `ofx`, `qif`, `csv` |
| collection | `importexport.csvpreset` | `CsvImportPreset` |

## 10. Not in this module

OFX investment statements (reported in `batch.Warnings`), invoice/bill and customer/vendor CSV import (needs
Business types), online-banking transfer templates and live bank connectivity. See the module report for
reasons.
