# Interactive UI tests

The route smoke tests in `tests/AccountingSoftware.Web.Tests` request every page once and look at the prerendered
HTML. They never click anything. The interactive tests described here render a page in a test renderer, operate
it like a user (fill fields, pick options, click buttons, submit forms, follow links) and assert on what the page
shows and on what ended up in the book.

| Project | Content |
|---|---|
| `tests/AccountingSoftware.Web.TestKit` | Shared infrastructure: `UiTestContext` (class library, not a test project) |
| `tests/AccountingSoftware.Web.Ledger.Tests` | Tests of `src/AccountingSoftware.Web.Ledger` |
| `tests/AccountingSoftware.Web.BusinessUi.Tests` | Tests of `src/AccountingSoftware.Web.BusinessUi` |
| `tests/AccountingSoftware.Web.Banking.Tests` | Tests of `src/AccountingSoftware.Web.Banking` |
| `tests/AccountingSoftware.Web.Insights.Tests` | Tests of `src/AccountingSoftware.Web.Insights` |
| `tests/AccountingSoftware.Web.AuditUi.Tests` | Tests of `src/AccountingSoftware.Web.AuditUi` |
| `tests/AccountingSoftware.Web.Shared.Tests` | Tests of `src/AccountingSoftware.Web.Shared`: host rules (four-eyes veto), `Money.DateTime`, demo data, and the shared components (`DataTable`, `DateInput`, `AccountPicker`) inside harness pages of the test project (`Pages/*.razor`) |

The test renderer is **bUnit 2.15.2** (package `bunit`, the `net11.0` build, on `Microsoft.AspNetCore.Components`
11.0.0) with **xunit 2.9.3**. No browser, no web server, no port: a test project references the TestKit and one
area library, never the host. Each area project has a `SampleTests.cs` to copy from.

## Build and test commands

Several people work in parallel and a developer runs the host from `src/AccountingSoftware.Web/bin`. Use exactly
these commands for your area, in this order, and nothing wider:

```
dotnet build src/AccountingSoftware.Web.<Area> --no-dependencies
dotnet build tests/AccountingSoftware.Web.<Area>.Tests --no-dependencies
dotnet test  tests/AccountingSoftware.Web.<Area>.Tests --no-build
```

`<Area>` is `Ledger`, `BusinessUi`, `Banking`, `Insights` or `AuditUi`. One test: add
`--filter "FullyQualifiedName~Name_of_the_test"`. Output of a failing test in full: add
`--logger "console;verbosity=detailed"`.

- `--no-dependencies` compiles only the named project and copies the already built `Web.Shared`, engine and
  TestKit assemblies. Without it the build rewrites those shared outputs while somebody else's build reads them.
- `dotnet test` without `--no-build` builds with dependencies: always pass `--no-build`.
- Never build the solution, the host (`src/AccountingSoftware.Web`) or `tests/AccountingSoftware.Web.Tests` (it
  references the host). Never use port 5005.
- Do not change or rebuild the TestKit as part of area work. If a helper is missing, use the bUnit API directly in
  your test (below) and report what you needed.
- The first build of a fresh checkout needs the dependencies once:
  `dotnet build tests/AccountingSoftware.Web.<Area>.Tests` (this builds the engines, `Web.Shared`, the TestKit and
  your area, not the host).

Test data lives in `bin/Debug/net11.0/ui-test-data/<guid>` of the test project, one directory per test, deleted
when the test ends (leftovers of a killed run are removed an hour later by the next run).

### The whole suite

`dotnet test AccountingSoftware.sln` runs everything when no host is running. While a host runs from
`src/AccountingSoftware.Web/bin` its output is locked; then build and run the projects one by one and give the
host-dependent project its own output directory:

```
dotnet build tests/AccountingSoftware.<Project>.Tests -p:UseAppHost=false     # every project except Web.Tests
dotnet test  tests/AccountingSoftware.<Project>.Tests --no-build
dotnet test  tests/AccountingSoftware.Web.Tests -o <empty temp directory> -p:UseAppHost=false
```

## Writing a test

A test class inherits `UiTestContext`. xunit creates a new instance for every test, so every test gets its own
`BookHost` on its own data directory, its own user session, toasts and navigation.

```csharp
using AccountingSoftware.Web.Ledger;
using AccountingSoftware.Web.Ledger.Pages;

namespace AccountingSoftware.Web.Ledger.Tests;

public class AccountsTests : UiTestContext
{
    public AccountsTests() : base(typeof(AreaNav).Assembly) { }      // the area whose pages are routable

    [Fact]
    public void Creating_an_account_with_an_opening_balance_posts_it()
    {
        LoadDemoCompany(user: "clerk");                    // arrange: book and signed-in user
        RenderPage<Accounts>();                            // /ledger/accounts through the router

        Click("New account");                              // act: like a user
        AssertDialog("New account");
        Fill("Account name", "Petty cash 2");
        Fill("Account type", "Cash");                      // a select: by option text
        Fill("Parent account", "Current Assets");          // an AccountPicker: by name or full path
        Fill("Balance", "100/4");                          // an AmountInput: arithmetic allowed
        Fill("As of", DateOnly.FromDateTime(DateTime.Today)); // a DateInput
        Click("Create account");

        AssertNoDialog();                                  // assert: what the user sees ...
        AssertSuccess("Account created.");                 // success toast, and no error anywhere
        Fill("Filter accounts", "Petty cash 2");
        Assert.Single(TableRows("Chart of accounts"));

        var balance = Read(book => book.Accounts.Single(a => a.Name == "Petty cash 2").Balance);
        Assert.Equal(new Rational(25), balance);           // ... and what is in the book
    }

    [Fact]
    public void An_account_needs_a_name()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<Accounts>();

        Click("New account");
        Click("Create account");

        Assert.Equal("Enter a name.", FieldError("Account name"));
        AssertDialog("New account");                       // still open
        Assert.Empty(Toasts);
        AssertNoErrorPanel();
    }
}
```

The global usings of the test projects cover `Xunit`, `Bunit`, `AccountingSoftware.Core`,
`AccountingSoftware.Web.Shared.Services` and `AccountingSoftware.Web.TestKit`.

Every test should end with `AssertNoErrorPanel()` (or `AssertNoErrors()` / `AssertSuccess(...)`, which include
it): an exception that escapes an event handler does not fail the test by itself, it shows the error panel, as in
the application.

### Book and user

| Helper | What it does |
|---|---|
| `LoadDemoCompany(user: "clerk")` | Opens the demo company (`docs/ui/demo-data.md`). Built once per test process, then copied: about 0.3 s per test |
| `NewBook("name", "USD", "business")` | Creates and opens a book, optionally from account templates |
| `SignIn("manager")` | Switches the user, before or after rendering (the top bar's switcher is not rendered). Users: `admin`, `clerk`, `cashier` (bookkeepers), `manager`, `controller` (approvers), `auditor`, `partner` |
| `Host`, `User` | The `BookHost` and the `UserSession` of the test |
| `Read(book => ...)` | Reads engine state for assertions. Copy values out; never keep a `Book`, `Account`... |
| `ExecuteElsewhere(book => ..., "admin")` | Changes the book as another browser would, then lets the page react |
| `NewCircuit("manager")` | A second browser tab on the same book (own user, toasts, navigation); dispose it with `using` |

Without `LoadDemoCompany`/`NewBook` no book is open: that is how to test the `RequireBook` empty state. The demo's
financial year is the last complete calendar year, so do not hard-code years: read
`DemoData.FiscalYearOf(book)` or pick data through `Read`.

### Rendering and navigation

| Helper | What it does |
|---|---|
| `RenderPage<TPage>()` | Opens the page's parameterless route |
| `RenderPage<TPage>("/ledger/find?approval=no")` | Opens a URL: route **and** query-string parameters (`[SupplyParameterFromQuery]`) are bound as in the application |
| `RenderPageWith<TPage>(new { AccountId = id }, "?txn=...")` | Fills the route template from an object |
| `Navigate(url)` | Goes to another URL of the area (the old page is disposed, the new one initialised) |
| `Page<TPage>()` | The page now shown as `IRenderedComponent<TPage>` (`.Instance`, `.Markup`); fails with the reason when another page, the error panel or "not found" is shown |
| `Url`, `AssertUrl("/ledger/accounts")` | Current path and query |
| `IsNotFound` | The URL is not a page of this area |
| `FindComponent<T>()`, `FindComponents<T>()` | Rendered components by type |

Pages are rendered through a real `Router` over the area assembly inside a small root (`TestApp`): the layout's
`ErrorPanel` around the page and one `ToastHost`. A page that calls `Nav.NavigateTo(...)` or a link you click
therefore really renders the next page. The host's sidebar, top bar and user switcher are not there.

### Finding and operating controls

All helpers look controls up by what the user reads. They search the open modal dialog when there is one (a user
cannot reach anything behind it), otherwise the whole page; `using (Within("#some-card")) { ... }` narrows the
search to an element.

| Helper | Finds by | Notes |
|---|---|---|
| `Fill(label, value)` | `<label for>` (FormField), a label wrapped around the control, `aria-label`, placeholder | Text boxes, text areas, `DateInput` (`DateOnly` or `"2025-01-31"`), `AmountInput`, selects (option text or value), check boxes (`true`/`false`), `AccountPicker`. Raises `input` and `change`, whichever is bound |
| `SelectOption(label, option)`, `OptionsOf(label)` | same | |
| `Check(label, on)` | same | Check boxes and radio buttons |
| `PickAccount(label, account)` | same | Types into the picker and chooses the option; use the full path (`Assets:Current Assets:Checking Account`) when a name is ambiguous |
| `ValueOf(label)`, `Field(label)`, `HasField(label)` | same | `Field` returns the AngleSharp element |
| `Press(label, "Enter")` | same | A key in a field |
| `Click(text)` | Text, `aria-label` or `title` of a button, link or tab | Runs the click handlers, then submits the form of a submit button (also `form="id"` buttons in a modal footer) or follows the `href` of a link |
| `ClickRow(text)` | A table row containing the text | For `DataTable.OnRowClick` |
| `ClickInRow(rowText, text)` | A button or link inside that row | "Edit", "Delete"... |
| `ClickSelector(css)`, `Find(css)`, `FindAll(css)`, `Exists(css)` | CSS | When there is no text to go by |
| `Submit()` | The form of the scope | What Enter does |
| `PressEscape()` | The open dialog | |
| `Upload("statement.csv", text)` | The page's `InputFile` / `FileUpload` | |
| `IsEnabled(text)`, `HasButton(text)` | as `Click` | Role-dependent buttons |
| `TableRows(caption)`, `TableHeaders(caption)` | `DataTable.Caption` (or a table's `aria-label`); first table when omitted | Cell texts of the rendered rows |
| `Text`, `PageText`, `AssertText`, `AssertNoText` | | `Text` is the text of the search scope (the dialog while one is open); `PageText` is always the page |

Matching is exact first (ignoring case, surrounding whitespace and the required mark `*`); when nothing matches
exactly, a control whose name contains the text is used. When several controls match, the helper fails and tells
you to pass `nth:` (zero-based, document order) or to narrow the scope. It never guesses. Disabled controls
cannot be clicked or filled; the failure says so.

### What the page tells the user

| Helper | Content |
|---|---|
| `Toasts`, `ToastMessages`, `ErrorToasts` | Every toast since rendering, including dismissed ones (`Message`, `Level`) |
| `AssertToast(text, ToastLevel.Success)`, `AssertSuccess(text)`, `ClearToasts()` | |
| `InlineErrors`, `FormErrors`, `AssertInlineError(text)` | `FormError` summaries and field messages in the scope |
| `FieldError(label)` | The message under one field (`FormField.Error`, `AmountInput`) or null |
| `DialogTitle`, `AssertDialog(title)`, `AssertNoDialog()` | The open `Modal` / `ConfirmDialog` |
| `HasErrorPanel`, `BoundaryExceptions`, `AssertNoErrorPanel()` | The error panel; the failure message contains the exception with its stack trace |
| `AssertNoErrors()` | No error panel, no error toast, no inline error |
| `Downloads` | Files offered through `DownloadButton` / `DownloadService` (`FileName`, `ContentType`, `Text`, `Content`) |
| `EndpointNavigations` | Every `/api/...` navigation the page asked for |

`BookComponentBase.Try` reports a failure twice: as the inline `Error` and as an error toast. Assert on the one
the user is meant to read (`AssertInlineError`), and remember that `AssertNoErrors()` sees both.

### Waiting

The helpers act synchronously and let the renderer finish before they return, including the re-render caused by
`BookHost.Changed`. Only real background work needs waiting:

```csharp
Click("Fetch quotes");                                 // a handler that awaits something
WaitForText("quotes updated");                         // or WaitFor(() => ...), WaitForAssertion(() => ...)
```

The timeout is five seconds. Never `Thread.Sleep`.

### Using bUnit directly

`UiTestContext` is a bUnit `BunitContext`, and `App` is the rendered root (`IRenderedComponent<TestApp>`), so
everything in the bUnit documentation works: `App.Find("css").Click()`, `.Change(value)`, `.Input(text)`,
`.KeyDown(...)`, `App.FindComponent<DataTable<Row>>().Instance`, `JSInterop.Invocations`,
`Render<SomeComponent>(ps => ps.Add(c => c.Value, 1))` for a component on its own (services are available; the
toast host and error panel are not rendered around it).

## Pitfalls

**A page is initialised twice in the application, once in a test.** The server prerenders a page (instance one:
`OnInitialized`, render, dispose) and then starts the circuit (instance two). bUnit renders one instance. A page
whose `OnInitialized` creates a draft, numbers a document or writes to the book works in a test and misbehaves in
the browser. Prove it does not:

```csharp
LoadDemoCompany(user: "clerk");
long before = Host.Version;
string html = Prerender<ScheduledEditor>("/banking/scheduled/new");   // throw-away circuit: init, render, dispose
Assert.Equal(before, Host.Version);                    // rendering changed nothing
RenderPage<ScheduledEditor>("/banking/scheduled/new"); // the "real" second instance
```

`Prerender` also exercises `Dispose`: a page that forgets to unsubscribe keeps receiving change events on a
disposed component, which shows up as an exception in a later step.

**BookHost change events.** `Host.Changed` fires after every `Execute`, also a failed one, on the thread that made
the change; components re-read their view models in `OnBookChanged` and re-render. Consequences for tests:

- After any helper call the page has already processed the change. After changing the book yourself use
  `ExecuteElsewhere(...)` (or call `Settle()` after `Host.Execute`), otherwise the markup is stale.
- A reload replaces view models. Typical bugs to test for: an open dialog losing what the user typed when another
  circuit changes the book (`Fill`, then `ExecuteElsewhere`, then `ValueOf`), a selection pointing at a deleted
  row, a table jumping back to page one.
- Every circuit sees the same book. Use `NewCircuit(user)` for two-user flows (enter as `clerk`, approve as
  `manager`) without re-rendering: the first page updates by itself.
- `Host.Version` is a cheap "did anything change" probe; `Host.IsDirty` tells whether a mutation happened.

**Elements go stale.** bUnit re-parses the markup after each render. An `IElement` kept from before an action
refers to the old tree: its event handler ids are gone (`UnknownEventHandlerIdException`) and its text is old.
Keep labels and texts in variables, not elements, and look up again after every action; the helpers do.

**Modals.** `Modal` renders nothing while closed, so "the dialog is open" is `AssertDialog(title)`, not a CSS
class. While a dialog is open the helpers only see the dialog: `Click("Save")` is the dialog's Save even if the
page has one too, and `Text` is the dialog's text (`PageText` for the page). `ConfirmDialog` is a modal: click its
`ConfirmText`/`CancelText`. The close button is `Click("Close dialog")`. Footer buttons often are
`type="submit" form="some-id"`: `Click` submits that form. bUnit alone does not when the button is outside the
form, it throws `MissingEventHandlerException`; the modal stops click propagation, so there is no handler to
find. Focus handling (`FocusAsync`) is JavaScript and does nothing here. Nested dialogs: the helpers use the
topmost one.

**Paged tables (`DataTable`).** Only the current page exists in the markup (default 50 rows; the demo journal has
about 620 transactions). `TableRows()` and `ClickRow()` see that page only. Narrow first with the table's filter
box, `Fill("Filter rows", "Paperclip")` (page-specific filter inputs have their own labels), or go through the
pager (`Click("Next page")`). Sort by clicking the column title: `Click("Balance")` cycles ascending, descending,
original. A row found by text that is not unique fails; add a more specific text or `nth:`. For totals and counts
over all rows assert on the pager text (`"1-50 of 623"`) or on engine state through `Read`.

**Virtualized tables (`Virtualize`, the reconcile panes).** There is no viewport in a test. bUnit answers the
component's JavaScript with one huge viewport, and `Virtualize` then renders at most its `MaxItemCount` (100)
plus the overscan rows: measured 130 of 700 items with the default overscan. Lists up to that size are complete
(the demo's reconcile panes are), longer ones are cut off silently and cannot be scrolled. For a long list assert
on the pane's totals and on engine state rather than on row counts, or build a smaller scenario. The spacer rows
`Virtualize` adds are `tr` elements without cells: count `tbody tr td:first-child` or the check boxes, not `tr`.

**Links and navigation.** `Click` on an `<a href>` navigates like a browser. Inside the area the next page is
rendered; a link into another area or to the host (`/`, `/book`) ends on "not found" (`IsNotFound` is true,
`Url` is the target): assert the URL, that is all an area test can know. Navigations to `/api/...` (downloads,
`forceLoad` links) are recorded and the page stays: read `Downloads`. As in the application, going from one URL of a page class to
another (`/ledger/register/A` to `/ledger/register/B`, or a different query string) keeps the page instance and
only sets its parameters: `OnInitialized` does not run again. A page that loads its data only in `OnInitialized`
then shows the old account; `Navigate` between two such URLs to test it.

**JavaScript.** JS interop runs in loose mode: calls return defaults and are recorded in `JSInterop.Invocations`
(`window.print` of the report workspace, focus calls). Assert on the recorded call, not on an effect.

**Roles.** There is no user switcher in the test root; use `SignIn`. Pages gate actions by `User.CanEditLedger`,
`CanApprove`, `CanAudit`: test each important action once with a user who may (`IsEnabled`) and once with one who
may not (disabled, hidden, or an explanation shown). The engine enforces its own rules (period lock, read-only
book); provoke those through the UI and assert the inline error.

**Toasts disappear.** `ToastHost` dismisses success toasts after five seconds and the service keeps five at most.
`Toasts` is a log kept by the test context, so it is not affected; markup assertions on `.toast` are.

**Time and culture.** The demo is built relative to today's date and pages default many dates to today. Derive
expected dates from the book or from `DateOnly.FromDateTime(DateTime.Today)`, never from literals. Pages must
format with the invariant culture; a test that passes only on one machine's culture has found a real bug.

**Parallel runs.** xunit runs test classes of one project in parallel. Everything in `UiTestContext` is per
test; do not add static state to tests, and do not open the same data directory from two contexts except through
`NewCircuit`.

**What these tests cannot see.** CSS (visibility, layout, `:hover`), real focus and tab order, browser validation
(`required`, `min`, `maxlength` are attributes only; the server-side handler still runs with any value, which is
the right thing to test), reconnects, and the HTTP endpoints of the host. A control hidden only by CSS is
clickable here.
