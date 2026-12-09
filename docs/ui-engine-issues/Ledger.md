# Engine issues found by the Ledger UI

None of these is a wrong result; each is a missing or non-atomic kernel operation that the Ledger UI works around.
The engine projects were not changed.

## 1. No public "merge account A into account B"

`Book.DeleteAccount(a, new AccountDeletion { MoveSplitsTo = b })` raises `AccountDeleting` / `AccountRemoved` with
`MergedInto = null`, so modules that hold references to the account veto it (Scheduling, Business) instead of
re-pointing them. The only path that passes `MergedInto` is `Account.MergeDuplicateChildren`, which merges only
siblings that are identical in name, code, description, colour, notes, type and commodity.

Reproduction (demo company, all modules registered):

```csharp
var book = DemoData.Build();
book.Execute("admin", b =>
{
    var a = b.Accounts.First(x => x.FullName == "Assets:Current Assets:Checking Account");
    var t = b.CreateAccount("Merge Target", a.Type, a.Commodity, a.Parent);
    b.DeleteAccount(a, new AccountDeletion { MoveSplitsTo = t, OverrideReadOnly = true });
    // AccountingException (Vetoed): "... is used by scheduled transaction(s): Office rent."
});
```

Wanted: `Account.MergeInto(Account target, bool overrideReadOnly = false)` (same type, equivalent commodity) that
raises the events with `MergedInto = target`.

Workaround (`Pages/Accounts.razor`, `MergeInto`): the doomed account is moved behind the target under the target's
parent, given the target's name, code, description, colour and notes, and `parent.MergeDuplicateChildren(...)` is
called; on failure the account is put back. Side effects: two extra "Parent" journal records and five property
records for the doomed account, and any other fully identical siblings below the target's parent are merged in the
same call.

## 2. `AccountTemplateService.Apply` and "create account + opening balance" are not atomic

`AccountTemplateService.Apply(plan, date)` creates every account and then posts the opening transactions with
`OpeningBalances.Post` (`Book.Post`, no override). When a post is refused (date before `Book.AutoReadOnlyThreshold()`,
closed period) the exception leaves all accounts created and none (or some) of the balances posted.

```csharp
var book = new Book(null, "USD");
book.Execute("clerk", b =>
{
    b.AutoReadOnlyDays = 10;
    var plan = AccountTemplateService.Merge(b, AccountTemplateService.DefaultSelection().ToList());
    static IEnumerable<HierarchyNode> All(IEnumerable<HierarchyNode> n) => n.SelectMany(x => new[] { x }.Concat(All(x.Children)));
    All(plan.Roots).First(n => n.CanHaveOpeningBalance && !n.Placeholder).OpeningBalance = new Rational(12345, 100);
    AccountTemplateService.Apply(plan, b.Clock.Today().AddDays(-100));
    // AccountingException (ReadOnly): "Posted date ... is before the read-only threshold ..."; 63 accounts exist now
});
```

Wanted: validate the opening date before creating anything (or roll back), and let opening balances be posted before
the read-only threshold when a book is set up.

Workaround: the setup wizard creates a new book with `AutoReadOnlyDays = 0` and sets the option after `Apply`; for
an existing book it checks the threshold and the period lock before `Apply`; a failed `Apply` is undone by deleting
the accounts it created. The new-account dialog checks the same conditions before `CreateAccount` and deletes the
account again if `OpeningBalances.Post` still fails.

## 3. `AccountDeletion` cannot treat the account and its sub-accounts differently when splits are removed

`MoveSplitsTo` applies to the deleted account only (sub-accounts need `MoveChildSplitsTo`), and
`DeleteWholeTransactions` is one switch for both. "Strip this account's splits but delete the sub-accounts' whole
transactions" needs two calls. The delete dialog therefore offers the same remove choice for both and defaults the
sub-accounts' target to the account's own target.

## Status (integration)

- 1 and 3 are requests for new kernel operations, not wrong results. Not changed; the UI workarounds stay.
- 2 is fixed for `AccountTemplateService.Apply`: an opening date before the read-only threshold is refused before
  any account is created, and when an opening transaction is refused for another reason (period lock, veto) the
  accounts and transactions created by the call are removed again before the exception is rethrown. Regression tests:
  `TemplateTests.Apply_creates_nothing_when_the_opening_date_is_before_the_read_only_threshold` and
  `TemplateTests.Apply_undoes_the_accounts_when_an_opening_balance_is_refused_by_the_period_lock`. Posting opening
  balances before the threshold is still not possible (by design: lower `AutoReadOnlyDays` first), and "create one
  account + opening balance" in the new-account dialog is still two kernel calls; the UI workarounds for both stay
  and remain harmless.
- Four-eyes rule (found by the interactive tests): the kernel offers the `TransactionApproving` veto but nothing
  registered one, so only the Ledger pages refused self-approval. `BookHost` now registers the veto for every book
  it opens (`BookHostRuleTests`); `LedgerMaps.Approve` keeps its check only for the plainer sentence.
