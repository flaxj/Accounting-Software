# Web UI: shared foundation (for area engineers)

The web UI is a Blazor Server application (.NET 11, interactive server components, no third-party packages, no CDN
assets). It is split into a host, one shared library and five area libraries:

| Project | Role | Routes |
|---|---|---|
| `src/AccountingSoftware.Web` | Host: `Program.cs`, layout, dashboard (`/`), book management (`/book`) | `/`, `/book` |
| `src/AccountingSoftware.Web.Shared` | BookHost, UserSession, DemoData, components, CSS, endpoints | `/api/...` |
| `src/AccountingSoftware.Web.Ledger` | Accounts, registers, transactions, journal | `/ledger/...` |
| `src/AccountingSoftware.Web.BusinessUi` | Customers, vendors, invoices, bills, payments | `/business/...` |
| `src/AccountingSoftware.Web.Banking` | Reconciliation, import/export, scheduled transactions | `/banking/...` |
| `src/AccountingSoftware.Web.Insights` | Reports, budgets, investments | `/insights/...` |
| `src/AccountingSoftware.Web.AuditUi` | Financial audit engagement | `/audit/...` |

Every area library references `Web.Shared` (and through it all engine modules). Areas do not reference each other
or the host; link to another area with a plain `href`.

## Build commands

Build **only your own library**, without its dependencies:

```
dotnet build src/AccountingSoftware.Web.<Area> --no-dependencies
```

for example `dotnet build src/AccountingSoftware.Web.Ledger --no-dependencies`. Never build the solution and never
build the host (other engineers are working in parallel; building shared outputs breaks their builds). Do not edit
`Web.Shared`, the host or the engine projects. If you find an engine bug, work around it in your UI and record it in
`docs/ui-engine-issues/<your-area>.md` with a minimal reproduction.

## Adding pages and navigation entries

A page is a routable component in your library's `Pages` folder. The host already lists your assembly in the router
(`HostNav.AreaAssemblies`), so a new `@page` works without touching the host. Keep every route below your prefix.

```razor
@page "/ledger/accounts"
@inherits BookComponentBase

<PageTitle>Accounts</PageTitle>
<PageHeader Title="Accounts" Breadcrumbs="@(new[] { new Crumb("Ledger", "/ledger"), new Crumb("Accounts", null) })">
    <Actions><button type="button" class="btn btn-primary" @onclick="New"><Icon Name="plus" /> New account</button></Actions>
</PageHeader>

<RequireBook>
    ... page content, rendered only while a book is open ...
</RequireBook>
```

`_Imports.razor` of each area already imports the engine namespaces, `AccountingSoftware.Web.Shared.Services` and
`AccountingSoftware.Web.Shared.Components`. The render mode is interactive server for every page (set once in the
host); do not add `@rendermode`. Pages are prerendered, so `OnInitialized` runs twice (prerender and circuit): keep
it free of side effects.

Navigation entries come from `AreaNav.cs` in your library (already registered in the host as an `INavContributor`):

```csharp
public sealed class AreaNav : INavContributor
{
    public const string Prefix = "/ledger";

    public IEnumerable<NavEntry> GetEntries() => new[]
    {
        new NavEntry("Accounts", Prefix + "/accounts", "accounts", "Bookkeeping", Order: 100),
        new NavEntry("Journal", Prefix + "/journal", "ledger", "Bookkeeping", Order: 110),
    };
}
```

`NavEntry(Title, Href, Icon = "dot", Group = "", Order = 0, Prominent = false)`. Entries are sorted by `Order`
and grouped by `Group` in the left navigation; the dashboard shows them as quick links. Order ranges: Ledger
100-199, Business 200-299, Banking 300-399, Insights 400-499, Audit 500-599. A nav link is highlighted when the
current URL starts with its `Href`, so give the area's index entry the bare prefix only if it is the only entry, or
accept that it stays highlighted on sub-pages.

## BookHost and UserSession

`BookHost` is a singleton holding the one open book (`BookSession` + `Book`). **Never keep or touch a `Book`,
`Account`, `Transaction`... outside its gates**: `Host.Read(...)` for queries and `User.Execute(...)` (or
`Host.Execute(user, ...)`) for mutations. Both take the book's lock; `Execute` also sets the acting user (the
kernel's `ActAs` contract), so entered-by, approved-by, reconciled-by and the journal carry the signed-in user.
Copy what you need into view models (records, strings, `Rational`s, ids) inside the gate and render from those.

`UserSession` is scoped (one per circuit): `User.Name`, `DisplayName`, `Role`, `RoleLabel`, `Users`,
`IsInRole(...)`, `CanEditLedger` (Bookkeeper, Approver, Admin), `CanApprove` (Approver, Admin), `CanAudit`
(Auditor, Audit reviewer, Admin), `IsAdmin`. There are no passwords; the top-bar switcher changes the user. Users
live in the book (slot `web.users`); defaults: `admin` (Admin), `clerk` and `cashier` (Bookkeeper), `manager` and
`controller` (Approver), `auditor` (Auditor), `partner` (Audit reviewer). Roles are for the UI to enable or hide
actions; the engine enforces its own rules (e.g. period locks).

Inherit `BookComponentBase` (it injects `Host`, `User`, `Toasts`, re-renders on book or user changes, and has the
error-handling helpers). If you override `OnInitialized` or `Dispose`, call the base.

### Read

```csharp
private sealed record Row(Guid Id, string Name, Rational Balance, Commodity Commodity);
private List<Row> _rows = new();

protected override void OnInitialized() { base.OnInitialized(); Load(); }
protected override void OnBookChanged() => Load();       // called after any change, before the re-render

private void Load() =>
    _rows = ReadOr(new List<Row>(), book => book.Accounts
        .Select(a => new Row(a.Id, a.FullName, a.ToDisplaySign(a.Balance), a.Commodity)).ToList());
```

`Read(query)` throws when no book is open; `ReadOr(fallback, query)` returns the fallback instead. Wrap content in
`<RequireBook>` so users without a book are sent to `/book`.

### Mutate (with friendly errors)

```csharp
private void Save()
{
    _nameError = string.IsNullOrWhiteSpace(_name) ? "Enter a name." : null;      // validate input first
    if (_nameError is not null) return;

    // Try: runs as the current user; an AccountingException (or bad input) becomes the inline Error, never a crash
    if (Try(book => book.CreateAccount(_name.Trim(), _type, null, book.FindAccount(_parentId!.Value)), "Account created."))
        _dialogOpen = false;
}
```

```razor
<FormError Message="@Error" />
```

- `bool Try(Action<Book> work, string? successMessage = null)` - executes as the current user; on an expected
  exception sets `Error` (shown by `<FormError Message="@Error" />`) and returns false; on success clears `Error`
  and shows the success toast.
- `bool Try<T>(Func<Book, T> work, out T? result, string? successMessage = null)` - same, with a result.
- `bool TryRun(Action work, string? successMessage = null)` - same for host operations (`Host.Save`, `Host.Open`).
- `Errors.Friendly(ex)` turns any exception into a sentence; `Errors.Try(() => ...)` returns the message or null
  (use it for a per-dialog error field); `Errors.IsExpected(ex)` is the filter for your own `catch ... when`.
- Lower level: `User.Execute(book => ...)`, `User.Execute<T>(...)`, `User.Read<T>(...)`,
  `Host.Execute(userName, ...)`.

Every form must validate its input and show engine errors inline; do not let exceptions escape from event
handlers. As a safety net the layout wraps each page in `<ErrorPanel>` (an error boundary), so a bug shows a
friendly panel instead of killing the circuit.

### Subscribe

`BookComponentBase` already subscribes to `Host.Changed` (raised after every `Execute`, open, close, save) and
`User.Changed`, calls `OnBookChanged()` and re-renders. For a service or a non-component:

```csharp
Host.Changed += OnChanged;                                   // may fire on any thread
private void OnChanged() => _ = InvokeAsync(() => { Load(); StateHasChanged(); });
public void Dispose() => Host.Changed -= OnChanged;         // always unsubscribe
```

Because every circuit sees the same book, a change made by one browser appears in the others. Reload your view
models in `OnBookChanged`, but do not overwrite a form the user is typing in.

### Other BookHost members

`IsOpen`, `BookName`, `FilePath`, `IsDirty`, `IsReadOnly` (disable editing when true), `Version` (increments on
every change), `DataDirectory`, `AutoSave`, `ListBooks()`, `NewBook(request, user)`, `Open(name, mode)`,
`Save(user)`, `SaveAs(name, user)`, `Close()`, `Delete(name)`, `LoadDemoCompany()`, `Export()`, `Import(...)`,
`NotifyChanged()`. Changes stay in memory until the user saves (top bar) unless auto-save is on. The data
directory comes from `BookHost:DataDirectory` in appsettings (default `data` under the content root).

### Rules the host enforces

`BookHost` registers a veto on `Book.TransactionApproving` for every book it opens (new, opened, demo, imported):
nobody approves a transaction they entered themselves, whatever page or module calls `Approve`. The exception
is `ErrorCode.Vetoed`; `BookHost.SelfApprovalMessage(user)` is the sentence. The demo company's seeded
self-approved payment is created by `DemoData` before the host opens the book.

### Demo company

`/book` > "Load demo company" (or `Host.LoadDemoCompany()`) builds `DemoData` and opens `demo-company.book`. See
`docs/ui/demo-data.md` for its content, users and the seeded audit defects. `DemoData.IsDemo(book)`,
`DemoData.FiscalYearOf(book)`, `DemoData.DefectsOf(book)`, `DemoData.PriceList` (also in the book slot
`web.demo.priceList`; the audit area can offer it to `AuditService.LoadPriceList`).

## Formatting rules

- Money: `Money.Format(value, commodity, showCommodity: false)` or `<MoneyText>`; decimals follow the commodity's
  fraction, grouping and decimal point are culture-invariant (`1,234.56`), negatives are `-1,234.56` and get the
  `neg` class. Engine balances are in raw debit/credit sign: convert with `account.ToDisplaySign(raw)` /
  `Money.DisplaySign(account, raw)` / `Money.FormatFor(account, raw)` or pass `Account` to `<MoneyText>`.
- Dates: `Money.Date(date)` gives ISO `yyyy-MM-dd`; inputs use `<DateInput>` (ISO value, culture-safe). Never call
  `ToString()` on dates or numbers without `CultureInfo.InvariantCulture`.
- Instants (entered at, approved at, journal time): `Money.DateTime(instant)` shows `yyyy-MM-dd HH:mm` in the local
  time zone, the zone the clock derives "today" from (instants are stored in UTC); `Money.DateTime(instant, zone)`
  for another zone.
- `Rational` implements only `IComparable<Rational>`; `DataTable` sorts it correctly through `SortBy`.

## Shared components

All are in `AccountingSoftware.Web.Shared.Components`.

### PageHeader
`Title` (required), `Subtitle`, `Breadcrumbs` (`IReadOnlyList<Crumb>`; `Crumb(Title, Href?)`), `Actions`
(fragment, right side), `ChildContent` (below the title row). See the page example above.

### RequireBook
Renders `ChildContent` only while a book is open; otherwise an empty state linking to `/book`.

### DataTable and Column
Sortable, paged table. `DataTable<TItem>`: `Items` (required, `IReadOnlyList<TItem>`), `PageSize` (default 50; 0 =
no paging, only for short lists), `SearchText` (`Func<TItem,string>`; shows a filter box), `SearchPlaceholder`,
`Toolbar`, `Selectable`, `SelectedItems` / `SelectedItemsChanged` (use `@bind-SelectedItems`), `OnRowClick`,
`RowClass`, `Key` (stable row id), `EmptyText`, `Caption` (accessible name), `Dense` (default true), `Class`;
method `Refresh()`. `Column<TItem>`: `Title` (required), `Value` (text and default sort key), `Template`
(`RenderFragment<TItem>`), `SortBy`, `Sortable`, `Numeric`, `Align`, `Width`, `Class`, `Footer`,
`InitialSort` ("asc"/"desc"). Clicking a header cycles ascending, descending, original order. The pager offers
25/50/100/250 rows; hundreds or thousands of rows are fine because only one page is rendered.

```razor
<DataTable Items="_rows" PageSize="50" Caption="Accounts" SearchText="r => r.Name" OnRowClick="Open" Key="r => r.Id">
    <Column TItem="Row" Title="Account" Value="r => r.Name" InitialSort="asc" />
    <Column TItem="Row" Title="Balance" Numeric SortBy="r => r.Balance">
        <Template Context="r"><MoneyText Value="r.Balance" Commodity="r.Commodity" /></Template>
    </Column>
</DataTable>
```

Give every `Column` the `TItem` attribute explicitly when the compiler cannot infer it.

The table body is rendered through `Deferred` (a component that only renders its content), i.e. after the `Column`
children received the parameters of the current render: a template, title or footer that depends on page state
shows in the same render. (Before, it appeared one render late.)

### MoneyText
`Value` (`Rational`), `Commodity`, `Account` (applies the account's sign convention and commodity), `ShowCommodity`,
`Parentheses` (negatives as `(1.00)`), `BlankZero`, `Class`.
`<MoneyText Value="split.Value" Account="account" />`

### AccountPicker
Searchable combobox over the account tree (type to filter by name, path or code; Up/Down/Enter/Escape; on focus
the whole tree is offered, and whatever is typed filters, also when it spells the selected account again). `Value`
(`Guid?`) / `ValueChanged` (`@bind-Value`), `Types` (allowed `AccountType`s), `Filter` (`Func<Account,bool>`),
`AllowPlaceholder`, `IncludeHidden`, `AllowClear`, `ShowCode`, `MaxItems`, `Id`, `Placeholder`, `Disabled`,
`AriaLabel`.
`<AccountPicker Id="acct" @bind-Value="_accountId" Types="@(new[] { AccountType.Bank, AccountType.Cash })" />`

### CommodityPicker
Select of the book's commodities. `Value` (unique name such as `CURRENCY::USD`) / `ValueChanged`, `Kind`
(`CommodityKind.All | Currencies | Securities`, default Currencies), `AllowEmpty`, `EmptyText`, `Id`, `Disabled`,
`AriaLabel`. `<CommodityPicker Id="cur" @bind-Value="_currency" />`

### DateInput
`Value` (`DateOnly?`) / `ValueChanged`, `Id`, `Min`, `Max`, `Required`, `Disabled`, `AriaLabel`. Uses the browser
date control with ISO values. `<DateInput Id="date" @bind-Value="_date" Required />` A date outside `Min`..`Max` (the
browser's `min`/`max` do not stop typed dates) is not passed on: the bound value stays, the box gets
`aria-invalid` and a `.field-error` message below it ("Choose a date from ... to ..."), until a valid date is entered
or the owner sets another value.

### AmountInput
Text box that accepts numbers and arithmetic (`12.50*3`, `(100+20)/4`) through the Reconciliation expression
parser and rounds to the fraction. `Value` (`Rational?`) / `ValueChanged`, `Fraction` (default 100) or `Commodity`,
`AllowNegative`, `Id`, `Placeholder`, `Disabled`, `AriaLabel`, `ShowError` (inline message, default true),
`ErrorChanged`. An invalid expression keeps the text, shows the message and leaves `Value` unchanged.
`<AmountInput Id="amount" @bind-Value="_amount" Commodity="_currency" />`

### FormField and FormError
`FormField`: `Label` and `For` (the control's id; required), `Error`, `Hint`, `Required`, `Class`, `ChildContent`.
`FormError`: `Message` (renders an alert when not null).

```razor
<form class="form" @onsubmit="Save" @onsubmit:preventDefault novalidate>
    <FormError Message="@Error" />
    <div class="form-grid">
        <FormField Label="Name" For="name" Required Error="@_nameError">
            <input id="name" class="input" @bind="_name" maxlength="80" />
        </FormField>
        <FormField Label="Amount" For="amount" Hint="Arithmetic is allowed."><AmountInput Id="amount" @bind-Value="_amount" /></FormField>
    </div>
    <div class="form-actions"><button type="submit" class="btn btn-primary">Save</button></div>
</form>
```

Use real `<form>` elements so Enter submits, give every control a label (`FormField`, or `aria-label`), and keep
the tab order natural.

### Modal and ConfirmDialog
`Modal`: `Visible`, `Title` (required), `Size` (`sm|md|lg|xl`), `OnClose`, `CloseOnBackdrop`, `ChildContent`,
`Footer`. Escape closes. `ConfirmDialog`: `Visible`, `Title`, `Message`, `ConfirmText`, `CancelText`, `Danger`,
`OnConfirm`, `OnCancel`, `ChildContent`.

```razor
<Modal Visible="_open" Title="New account" OnClose="() => _open = false">
    <ChildContent>...form...</ChildContent>
    <Footer><button class="btn" @onclick="() => _open = false">Cancel</button><button class="btn btn-primary" @onclick="Save">Save</button></Footer>
</Modal>
<ConfirmDialog Visible="_confirm" Title="Delete account?" Message="This cannot be undone." Danger ConfirmText="Delete"
               OnConfirm="Delete" OnCancel="() => _confirm = false" />
```

### Toasts
Inject `ToastService` (already available as `Toasts` in `BookComponentBase`): `Toasts.Success("Saved.")`, `Info`,
`Warning`, `Error(message | exception)`. Errors stay until dismissed. The layout renders `<ToastHost />` once.

### Tabs and Tab
`Tabs`: `Active` / `ActiveChanged` (`@bind-Active`, the tab id), `AriaLabel`, `Class`. `Tab`: `Id`, `Title`,
`Badge`, `Disabled`, `ChildContent`. Only the active tab is rendered; arrow keys move between tabs.

```razor
<Tabs @bind-Active="_tab"><Tab Id="open" Title="Open" Badge="3">...</Tab><Tab Id="paid" Title="Paid">...</Tab></Tabs>
```

### ErrorPanel
Error boundary with a friendly panel (`Title`). The layout has one around every page; wrap a risky part of a page
in its own to keep the rest alive: `<ErrorPanel Title="The chart could not be drawn">...</ErrorPanel>`.

### Badge, EmptyState, Icon
`Badge`: `Text` (or `ChildContent`), `Kind` (`neutral|info|success|warning|danger`), `Icon`, `Title`. Status is
never shown by colour alone: always give the text. `EmptyState`: `Icon`, `Title`, `Text`, `ChildContent` (action
buttons). `Icon`: `Name`, `Size` (default 16), `Title` (accessible name; decorative when omitted), `Class`. Icon
names: dot, home, book, ledger, accounts, invoice, people, bank, reconcile, import, export, download, upload, chart,
line, pie, report, budget, calendar, schedule, invest, shield, audit, trail, settings, user, save, plus, edit, trash,
check, close, warning, info, search, lock, print, folder, calculator, tag, chevron-right, chevron-down, refresh,
empty.

### Charts (inline SVG)
`BarChart`: `Categories` (`IReadOnlyList<string>`), `Series` (`IReadOnlyList<ChartSeriesModel>`;
`ChartSeriesModel(Name, IReadOnlyList<double> Values)`), `Stacked`, `Title`, `AriaLabel`, `Height`,
`ValueFormat`. `LineChart`: same parameters without `Stacked`. `PieChart`: `Slices` (`IReadOnlyList<PieSlice>`;
`PieSlice(Label, Value)`), `Title`, `ShowTotal`, `ValueFormat`. `ReportChart`: `Chart` (a Reports `ChartData`),
`Height`. At most eight series or slices are drawn (the rest is folded into "Other"); colours are the fixed
`--series-1..8` palette, with a legend and native tooltips. Convert amounts with `Money.ToChartValue(rational)`.

```razor
<BarChart Categories="_months" Series="@(new[] { new ChartSeriesModel("Income", _income), new ChartSeriesModel("Expenses", _expenses) })"
          AriaLabel="Income and expenses by month" />
```

### ReportView
Renders a `ReportResult` of the Reports module (notices, nested sections, typed cells, text, charts). `Result`
(required), `OnLink` (`EventCallback<Guid>` with the clicked cell's `LinkId`), `ShowHeader`, `ShowFooter`,
`ShowOptions`, `ShowCharts`, `Format` (`ReportFormat`), `Class`.

```csharp
_result = Read(book => ReportRegistry.Default.Run(book, "balance-sheet", o => o.Set("date", _asOf)));
```
```razor
<ReportView Result="_result" OnLink="OpenAccount" />
```

### File download and upload
- `DownloadButton`: `Label`, `Icon`, `FileName` (required), `ContentType`, `Text` (`Func<string>`) or `Bytes`
  (`Func<byte[]>`), `Disabled`, `Class`. The content is produced on click and served once by
  `GET /api/files/download/{token}`.
  `<DownloadButton Label="Export CSV" FileName="accounts.csv" Text="@(() => Read(book => BuildCsv(book)))" />`
- In code: inject `DownloadService`, `string url = Downloads.RegisterText(text, "file.csv", "text/csv")` (or
  `Register(bytes, name, contentType)`), then `Nav.NavigateTo(url, forceLoad: true)`. Links expire after ten
  minutes.
- `FileUpload`: `OnUpload` (`EventCallback<UploadedFile>`; required), `Label`, `Accept`, `MaxSize` (default 20 MB),
  `Id`, `Disabled`. `UploadedFile(Name, ContentType, Content)` has `Size` and `Text` (UTF-8 without BOM).
  `<FileUpload Accept=".ofx,.qif,.csv" Label="Choose statement file..." OnUpload="Import" />`
- Endpoints (mapped by the host): `GET /api/files/download/{token}`, `POST /api/files/upload` (multipart; returns
  `{ token, name, size }`, fetch the file with `UploadStore.Take(token)`), `GET /api/book/download` (the open
  book), `GET /api/session/user?name=&returnUrl=` (user switcher). No JavaScript interop is needed.

## CSS

One stylesheet, `src/AccountingSoftware.Web.Shared/wwwroot/css/app.css`, linked by the host. Light and dark themes
follow `prefers-color-scheme` through CSS variables; always use the variables, never literal colours. Area
libraries may add scoped `.razor.css` files for layout details but should not restyle shared classes.

- Tokens: `--bg`, `--surface`, `--surface-2`, `--surface-3`, `--border`, `--border-strong`, `--text`, `--text-muted`,
  `--text-faint`, `--accent`, `--accent-soft`, `--success`, `--warning`, `--danger`, `--info` (each with `-soft`),
  `--negative`, `--series-1` to `--series-8`, spacing `--sp-1` (4px) to `--sp-6` (32px), `--radius`, `--fs`,
  `--fs-sm`, `--font-mono`.
- Buttons: `btn`, `btn-primary`, `btn-danger`, `btn-ghost`, `btn-sm`, `btn-lg`, `btn-icon`, `btn-group` (+ `active`),
  `link` (button that looks like a link).
- Forms: `form`, `form-grid`, `form-row`, `form-actions`, `field`, `input`, `input-select`, `input-amount`,
  `input-date`, `checkbox`, `fieldset`/`legend`.
- Tables: `table`, `table-dense`, `table-clickable`, `table-wrap`, `table-scroll`, `table-toolbar`, `num`
  (right-aligned tabular figures), `neg`, `money`.
- Layout: `card`, `card-header`, `card-flush` (card with a table edge to edge), `grid` + `grid-2|3|4|auto`,
  `tile` (`tile-label`, `tile-value`, `tile-note`), `callout`, `kv` (definition list), `stack`, `stack-lg`, `row`,
  `spacer`, `quick-links`.
- Feedback: `badge badge-{kind}`, `alert alert-{info|success|warning|danger}`, `empty-state`, `error-panel`.
- Utilities: `muted`, `small`, `strong`, `nowrap`, `mono`, `right`, `center`, `mt-0|2|4`, `mb-0|2|4`, `hidden`,
  `sr-only`, `no-print`, `print-only`.
- Print: navigation, top bar, toolbars, pagers and anything `no-print` are hidden; tables repeat their header;
  colours switch to black on white. Use the browser's print for reports.

## Checklist for a page

1. `@inherits BookComponentBase`, content inside `<RequireBook>`.
2. Read through `Read`/`ReadOr` into view models; mutate through `Try` so the current user is recorded.
3. Validate input; show `Error` with `<FormError>` and field errors with `FormField.Error`.
4. Money through `MoneyText`/`Money.Format`, dates through `Money.Date`/`DateInput`.
5. Lists through `DataTable` with paging.
6. Labels on every control, keyboard operable, disable editing when `Host.IsReadOnly` or the role does not allow it.
7. Build with `dotnet build src/AccountingSoftware.Web.<Area> --no-dependencies`.
8. Cover forms, dialogs and mutations with interactive tests in `tests/AccountingSoftware.Web.<Area>.Tests`: see
   `docs/ui/TESTING.md`.
