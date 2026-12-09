using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using AccountingSoftware.Core;

namespace AccountingSoftware.Core.Tests;

/// <summary>Regression tests for the kernel review findings (isolation, attribution, audit trail, module API, persistence).</summary>
public class KernelReviewTests
{
    public sealed class KrWidget : ModuleEntity { public string Name { get; set; } = ""; }
    public sealed class KrLate : ModuleEntity { public string Name { get; set; } = ""; }
    public sealed class KrLate2 : ModuleEntity { public string Name { get; set; } = ""; }

    static KernelReviewTests() => BookSerializer.RegisterModule<KrWidget>("test.kr-widget");

    private static DateOnly D(int m, int d, int y = 2026) => new(y, m, d);
    private static Rational R(decimal v) => v;
    private static DateTimeOffset Noon(int m, int d, int y = 2026) => new(y, m, d, 12, 0, 0, TimeSpan.Zero);

    private static string TempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "acct-kr-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    // ------------------------------------------------------------------ edit isolation

    [Fact]
    public void Open_edit_does_not_leak_into_balances_and_rollback_leaves_them_right()
    {
        var f = new Fx();
        var t1 = f.Book.Post(D(6, 1), "a", (f.Bank, 100), (f.Salary, -100));
        t1.BeginEdit();
        var bankSplit = t1.FindSplit(f.Bank)!;
        bankSplit.Amount = 500; bankSplit.Value = 500;
        t1.PostedDate = D(1, 1);
        bankSplit.SetReconcileState(ReconcileState.Reconciled, D(6, 30));

        f.Book.Post(D(6, 2), "b", (f.Bank, 1), (f.Salary, -1));          // forces a recomputation while the edit is open
        void AssertCommittedView()
        {
            Assert.Equal(R(101), f.Bank.Balance);
            Assert.Equal(R(100), f.Bank.GetBalanceAsOf(D(6, 1)));
            Assert.Equal(R(0), f.Bank.GetBalanceAsOf(D(1, 1)));
            Assert.Equal(R(0), f.Bank.ReconciledBalance);
            Assert.Equal(new[] { "a", "b" }, f.Book.Transactions.Select(t => t.Description));
            Assert.Equal(new[] { R(100), R(101) }, f.Bank.Splits.Select(s => s.RunningBalance));
        }
        AssertCommittedView();
        Assert.Same(t1, Assert.Single(f.Book.OpenEdits));

        t1.Rollback();
        AssertCommittedView();
        Assert.Empty(f.Book.OpenEdits);
        Assert.Equal(R(100), bankSplit.Amount);

        // and a committed edit does arrive
        t1.Edit(t => { var s = t.FindSplit(f.Bank)!; s.Amount = 500; s.Value = 500; t.FindSplit(f.Salary)!.Value = -500; t.FindSplit(f.Salary)!.Amount = -500; t.PostedDate = D(1, 1); });
        Assert.Equal(R(501), f.Bank.Balance);
        Assert.Equal(R(500), f.Bank.GetBalanceAsOf(D(1, 1)));
    }

    [Fact]
    public void Rollback_alone_recomputes_balances_read_during_the_edit()
    {
        var f = new Fx();
        var t1 = f.Book.Post(D(6, 1), "a", (f.Bank, 100), (f.Salary, -100));
        f.Book.Post(D(6, 2), "b", (f.Bank, 1), (f.Salary, -1));
        t1.BeginEdit();
        t1.PostedDate = D(7, 1);
        t1.FindSplit(f.Bank)!.Amount = 999;
        Assert.Equal(R(101), f.Bank.Balance);
        t1.Rollback();
        Assert.Equal(R(101), f.Bank.Balance);
        Assert.Equal(R(100), f.Bank.GetBalanceAsOf(D(6, 1)));
    }

    [Fact]
    public void Saving_while_an_edit_is_open_persists_only_committed_state()
    {
        var f = new Fx();
        var t = f.Book.Post(D(6, 1), "Groceries", (f.Food, 40), (f.Bank, -40));
        t.BeginEdit();
        t.Description = "half-typed";
        t.PostedDate = D(6, 9);
        t.FindSplit(f.Food)!.Amount = 999; t.FindSplit(f.Food)!.Value = 999;
        t.AddSplit(f.Cash, 5);
        t.RemoveSplit(t.FindSplit(f.Bank)!);

        var loaded = BookSerializer.Deserialize(BookSerializer.Serialize(f.Book), f.Clock);
        var lt = loaded.FindTransaction(t.Id)!;
        Assert.Equal("Groceries", lt.Description);
        Assert.Equal(D(6, 1), lt.PostedDate);
        Assert.Equal(2, lt.Splits.Count);
        Assert.True(lt.IsBalanced);
        Assert.Equal(R(40), loaded.GetAccount(f.Food.Id).Balance);
        Assert.Equal(R(-40), loaded.GetAccount(f.Bank.Id).Balance);
        Assert.Equal(R(0), loaded.GetAccount(f.Cash.Id).Balance);

        t.Rollback();
        Assert.Equal(R(40), f.Food.Balance);
    }

    // ------------------------------------------------------------------ price pruning

    [Theory]
    [InlineData(PriceRemoveKeep.LastWeekly)]
    [InlineData(PriceRemoveKeep.LastMonthly)]
    [InlineData(PriceRemoveKeep.LastQuarterly)]
    [InlineData(PriceRemoveKeep.LastPeriod)]
    public void Price_pruning_keeps_the_last_price_of_each_period(PriceRemoveKeep keep)
    {
        var book = new Book(new ManualClock(2026, 6, 15));
        var usd = book.Commodities.Currency("USD"); var eur = book.Commodities.Currency("EUR");
        // Mon 5 Jan, Tue 6 Jan, Tue 20 Jan, Fri 30 Jan, Mon 2 Feb, Fri 27 Feb 2026
        foreach (var (m, d, v) in new[] { (1, 5, 1.10m), (1, 6, 1.11m), (1, 20, 1.20m), (1, 30, 1.30m), (2, 2, 1.40m), (2, 27, 1.50m) })
            book.Prices.Add(eur, usd, Noon(m, d), v, PriceSource.Quote);
        book.Prices.RemoveOldPrices(new[] { eur }, Noon(6, 1), PriceRemoveSource.Quote, keep);
        var kept = book.Prices.GetPrices(eur, usd).Select(p => (p.Date.Month, p.Date.Day)).OrderBy(x => x).ToList();
        var expected = keep switch
        {
            PriceRemoveKeep.LastWeekly => new[] { (1, 6), (1, 20), (1, 30), (2, 2), (2, 27) },
            PriceRemoveKeep.LastMonthly => new[] { (1, 30), (2, 27) },
            _ => new[] { (2, 27) },                                     // one calendar quarter / fiscal year
        };
        Assert.Equal(expected, kept);
    }

    // ------------------------------------------------------------------ commit / void / reverse rules

    [Fact]
    public void Transaction_emptied_by_the_commit_scrub_is_deleted()
    {
        var f = new Fx();
        var t = f.Book.NewTransaction(description: "one-sided");
        t.AddSplit(f.Bank, 10);
        t.Commit();                                                      // balanced through Imbalance-USD
        Assert.Equal(2, t.Splits.Count);
        var imbalance = f.Book.FindAccountByFullName("Imbalance-USD")!;

        t.Edit(x => x.RemoveSplit(x.FindSplit(f.Bank)!));                // the balancing split nets to zero and goes too
        Assert.True(t.IsDeleted);
        Assert.Null(f.Book.FindTransaction(t.Id));
        Assert.DoesNotContain(t, f.Book.Transactions);
        Assert.True(f.Bank.Balance.IsZero);
        Assert.False(imbalance.HasSplits);
        Assert.Equal(JournalKind.Delete, f.Book.Journal.Entries.Last(e => e.TransactionId == t.Id).Kind);
        Assert.True(Scrubber.Run(f.Book).IsClean);
    }

    [Fact]
    public void Unvoid_in_a_locked_period_needs_an_explicit_override()
    {
        var f = new Fx();
        f.Book.AutoReadOnlyDays = 30;
        var t = f.Book.Post(D(6, 1), "x", (f.Food, 10), (f.Bank, -10));
        t.Void("mistake");
        f.Clock.Advance(TimeSpan.FromDays(60));
        Assert.True(t.IsReadOnlyByPostedDate);

        Fx.Throws(ErrorCode.ReadOnly, () => t.Unvoid());
        Assert.True(t.IsVoided);
        Assert.False(t.IsEditing);
        Assert.True(f.Food.Balance.IsZero);

        t.Unvoid(overrideReadOnly: true);
        Assert.False(t.IsVoided);
        Assert.Equal(R(10), f.Food.Balance);
        var commit = f.Book.Journal.Entries.Last(e => e.Kind == JournalKind.Commit);
        Assert.True(commit.OverrodeReadOnly);
        Assert.Equal(TransactionOperation.Unvoid, commit.Operation);
    }

    [Fact]
    public void Moving_splits_of_read_only_transactions_needs_an_explicit_override()
    {
        var f = new Fx();
        var t = f.Book.Post(D(6, 1), "invoice", (f.Food, 10), (f.Bank, -10));
        t.SetReadOnly("posted invoice");

        Fx.Throws(ErrorCode.ReadOnly, () => f.Food.MoveAllSplitsTo(f.Expenses));
        Fx.Throws(ErrorCode.ReadOnly, () => f.Book.DeleteAccount(f.Food, new AccountDeletion { MoveSplitsTo = f.Expenses }));
        Assert.False(f.Food.IsDeleted);
        Assert.Equal(R(10), f.Food.Balance);
        Assert.True(f.Expenses.Balance.IsZero);

        f.Book.DeleteAccount(f.Food, new AccountDeletion { MoveSplitsTo = f.Expenses, OverrideReadOnly = true });
        Assert.True(f.Food.IsDeleted);
        Assert.Equal(R(10), f.Expenses.Balance);
        var commit = f.Book.Journal.Entries.Last(e => e.Kind == JournalKind.Commit);
        Assert.True(commit.OverrodeReadOnly);
        Assert.Equal(TransactionOperation.AccountMaintenance, commit.Operation);
    }

    [Fact]
    public void Merging_duplicates_respects_read_only_and_tells_modules_where_the_account_went()
    {
        var f = new Fx();
        var dup = f.Book.CreateAccount("Food", AccountType.Expense, parent: f.Expenses);
        var t = f.Book.Post(D(6, 1), "x", (dup, 10), (f.Bank, -10));
        t.SetReadOnly("locked");
        var deleting = new List<(Account, Account?)>(); var removed = new List<(Account, Account?)>();
        f.Book.AccountDeleting += (_, e) => deleting.Add((e.Account, e.MergedInto));
        f.Book.AccountChanged += (_, e) => { if (e.Kind == ChangeKind.Removed) removed.Add((e.Account, e.MergedInto)); };

        Fx.Throws(ErrorCode.ReadOnly, () => f.Expenses.MergeDuplicateChildren());
        Assert.False(dup.IsDeleted);
        Assert.Equal(R(10), dup.Balance);

        Assert.Equal(1, f.Expenses.MergeDuplicateChildren(overrideReadOnly: true));
        Assert.True(dup.IsDeleted);
        Assert.Equal(R(10), f.Food.Balance);
        Assert.Contains((dup, (Account?)f.Food), deleting);
        Assert.Equal((dup, (Account?)f.Food), Assert.Single(removed));

        // a veto stops a merge
        var dup2 = f.Book.CreateAccount("Food", AccountType.Expense, parent: f.Expenses);
        f.Book.AccountDeleting += (_, e) => { if (ReferenceEquals(e.Account, dup2)) e.Veto("budgeted"); };
        Fx.Throws(ErrorCode.Vetoed, () => f.Expenses.MergeDuplicateChildren());
        Assert.False(dup2.IsDeleted);
    }

    [Fact]
    public void A_transaction_can_be_reversed_again_after_its_reversal_was_deleted()
    {
        var f = new Fx();
        var t = f.Book.Transfer(D(6, 1), "x", f.Bank, f.Food, 10);
        var r = t.Reverse();
        Assert.Equal(r.Id, t.ReversedBy);
        Fx.Throws(ErrorCode.InvalidState, () => t.Reverse());
        r.Delete();
        Assert.Null(t.ReversedBy);
        Assert.True(Scrubber.Run(f.Book).IsClean);
        var r2 = t.Reverse();
        Assert.Equal(r2.Id, t.ReversedBy);
        Assert.True(f.Food.Balance.IsZero);
    }

    [Fact]
    public void Scrub_clears_a_dangling_reversal_link()
    {
        var f = new Fx();
        var t = f.Book.Transfer(D(6, 1), "x", f.Bank, f.Food, 10);
        var r = t.Reverse();
        t.Delete();                                                      // r.ReversalOf now points nowhere
        var finding = Assert.Single(Scrubber.Run(f.Book).Findings);
        Assert.Equal(ScrubFindingKind.DanglingReversalLink, finding.Kind);
        Assert.True(finding.Fixable);
        Assert.Equal(1, Scrubber.Run(f.Book, dryRun: false).FixedCount);
        Assert.Null(r.ReversalOf);
        Assert.Empty(Scrubber.Run(f.Book).Findings);
    }

    [Fact]
    public void Reverse_does_not_copy_module_slots()
    {
        var f = new Fx();
        var t = f.Book.Transfer(D(6, 1), "invoice", f.Bank, f.Food, 10);
        t.Slots.Set(WellKnownSlots.BusinessInvoiceId, Guid.NewGuid());
        t.Splits[0].Slots.Set("business.tag", "x");
        TransactionEventArgs? seen = null;
        f.Book.TransactionCommitted += (_, e) => { if (e.Operation == TransactionOperation.Reverse) seen = e; };
        var r = t.Reverse();
        Assert.Equal(0, r.Slots.Count);
        Assert.All(r.Splits, s => Assert.Equal(0, s.Slots.Count));
        Assert.NotNull(seen);                                           // the hook where a module copies what it wants
        Assert.Same(r, seen!.Transaction);
        Assert.Equal(t.Id, r.ReversalOf);
    }

    // ------------------------------------------------------------------ metadata edit

    [Fact]
    public void Metadata_edit_sets_lot_and_online_id_without_touching_approval_or_read_only()
    {
        var f = new Fx();
        var t = f.Book.Post(D(6, 1), "invoice", (f.Bank, 100), (f.Salary, -100));
        t.SetReadOnly("posted invoice");
        using (f.Book.ActAs("cfo")) t.Approve();
        var lot = f.Book.CreateLot(f.Bank, "Invoice 1", "business.invoice");
        var split = t.FindSplit(f.Bank)!;
        Fx.Throws(ErrorCode.NotEditing, () => split.LotId = lot.Id);
        var modifiedAt = t.ModifiedAt;
        int before = f.Book.Journal.Entries.Count;

        f.Clock.Advance(TimeSpan.FromMinutes(1));
        using (f.Book.ActAs("bob")) t.EditMetadata("lot-assign", x => x.FindSplit(f.Bank)!.LotId = lot.Id);

        Assert.Equal(lot.Id, split.LotId);
        Assert.Equal("cfo", t.ApprovedBy);
        Assert.Equal("posted invoice", t.ReadOnlyReason);
        Assert.Equal("cfo", t.ModifiedBy);
        Assert.Equal(modifiedAt, t.ModifiedAt);
        var entry = Assert.Single(f.Book.Journal.Entries.Skip(before));
        Assert.Equal((JournalKind.Commit, TransactionOperation.Metadata, "bob", false), (entry.Kind, entry.Operation!.Value, entry.User, entry.OverrodeReadOnly));
        Assert.Equal("lot-assign", entry.Message);
        Assert.Equal(lot.Id, entry.Splits.Single(s => s.SplitId == split.Id).LotId);

        // ledger content cannot be changed through a metadata edit
        Fx.Throws(ErrorCode.InvalidState, () => t.EditMetadata("bad", x => x.FindSplit(f.Bank)!.Amount = 5));
        Fx.Throws(ErrorCode.InvalidState, () => t.EditMetadata("bad", x => x.Description = "other"));
        Fx.Throws(ErrorCode.InvalidState, () => t.EditMetadata("bad", x => x.AddSplit(f.Cash, 1)));
        Assert.False(t.IsEditing);
        Assert.Equal(R(100), split.Amount);
        Assert.Equal("invoice", t.Description);
        Assert.Equal(2, t.Splits.Count);

        // the self-wrapping setters
        split.SetOnlineId("FIT-1");
        Assert.Same(split, f.Bank.FindSplitByOnlineId("FIT-1"));
        split.SetLot(null);
        Assert.Null(split.LotId);
        Assert.Equal("cfo", t.ApprovedBy);
        Assert.DoesNotContain(f.Book.Journal.Entries, e => e.OverrodeReadOnly);
    }

    // ------------------------------------------------------------------ attribution and the gate

    [Fact]
    public void ActAs_scopes_attribution_per_operation()
    {
        var f = new Fx();                                                // default user "alice"
        Transaction t1, t2;
        using (f.Book.ActAs("bob"))
        {
            t1 = f.Book.Post(D(6, 1), "by bob", (f.Food, 1), (f.Bank, -1));
            using (f.Book.ActAs("carol")) t2 = f.Book.Post(D(6, 1), "by carol", (f.Food, 1), (f.Bank, -1));
            Assert.Equal("bob", f.Book.CurrentUser);
        }
        Assert.Equal("alice", f.Book.CurrentUser);
        Assert.Equal("bob", t1.EnteredBy);
        Assert.Equal("carol", t2.EnteredBy);
        Assert.Equal("carol", f.Book.Journal.Entries[^1].User);
        Fx.Throws(ErrorCode.InvalidArgument, () => f.Book.ActAs(" "));

        var t3 = f.Book.Execute("dave", b => b.Post(D(6, 2), "by dave", (f.Food, 1), (f.Bank, -1)));
        Assert.Equal("dave", t3.EnteredBy);
        Assert.Equal(R(-3), f.Book.Read(b => f.Bank.Balance));
    }

    [Fact]
    public void Concurrent_users_through_the_gate_are_attributed_correctly()
    {
        var f = new Fx();
        const int perUser = 150;
        var users = new[] { "alice", "bob", "carol", "dave" };
        var threads = users.Select(u => new Thread(() =>
        {
            for (int i = 0; i < perUser; i++)
            {
                f.Book.Execute(u, b => b.Post(D(6, 1), u, (f.Food, 1), (f.Bank, -1)));
                f.Book.Read(b => f.Bank.Balance);
                // an un-gated change of the default user by another circuit must not affect scoped attribution
            }
        })).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());

        Assert.Equal(users.Length * perUser, f.Book.Transactions.Count);
        Assert.All(f.Book.Transactions, t => Assert.Equal(t.Description, t.EnteredBy));
        Assert.All(f.Book.Journal.Entries.Where(e => e.Kind == JournalKind.Commit), e => Assert.Equal(e.Description, e.User));
        Assert.Equal(R(-users.Length * perUser), f.Bank.Balance);
        Assert.Equal(Enumerable.Range(1, f.Book.Journal.Entries.Count).Select(i => (long)i), f.Book.Journal.Entries.Select(e => e.Sequence));
    }

    // ------------------------------------------------------------------ module registration

    private static string WithModuleSection(Book book, string discriminator, params (Guid Id, string Name)[] items)
    {
        var root = JsonNode.Parse(BookSerializer.Serialize(book))!.AsObject();
        var modules = root["modules"] as JsonObject ?? new JsonObject();
        root["modules"] = modules;
        var array = new JsonArray();
        foreach (var (id, name) in items) array.Add(new JsonObject { ["id"] = id.ToString(), ["name"] = name, ["enteredBy"] = "zoe" });
        modules[discriminator] = array;
        return root.ToJsonString();
    }

    [Fact]
    public void Module_registered_after_load_gets_its_data_instead_of_wiping_it()
    {
        var f = new Fx();
        var id = Guid.NewGuid();
        string json = WithModuleSection(f.Book, "test.kr-late", (id, "kept"));

        var loaded = BookSerializer.Deserialize(json, f.Clock);          // type not registered yet: parked
        Assert.Contains("test.kr-late", loaded.UnloadedModuleData);
        BookSerializer.RegisterModule<KrLate>("test.kr-late");           // lazy registration, after the book is open

        var col = loaded.Collection<KrLate>();
        Assert.Equal("kept", col.Get(id).Name);
        Assert.Equal("zoe", col.Get(id).EnteredBy);
        Assert.DoesNotContain("test.kr-late", loaded.UnloadedModuleData);
        Assert.False(loaded.IsDirty);

        var again = BookSerializer.Deserialize(BookSerializer.Serialize(loaded), f.Clock);
        Assert.Equal("kept", again.Collection<KrLate>().Get(id).Name);
    }

    [Fact]
    public void Save_after_late_registration_without_touching_the_collection_keeps_the_data()
    {
        var f = new Fx();
        var id = Guid.NewGuid();
        var loaded = BookSerializer.Deserialize(WithModuleSection(f.Book, "test.kr-late2", (id, "kept")), f.Clock);
        BookSerializer.RegisterModule<KrLate2>("test.kr-late2");
        string json = BookSerializer.Serialize(loaded);                  // used to write [] over the parked data
        Assert.Contains(id.ToString(), json);
        Assert.Equal("kept", BookSerializer.Deserialize(json, f.Clock).Collection<KrLate2>().Get(id).Name);
    }

    [Fact]
    public void Unknown_module_data_is_still_preserved_untouched()
    {
        var f = new Fx();
        var id = Guid.NewGuid();
        var loaded = BookSerializer.Deserialize(WithModuleSection(f.Book, "test.never-registered", (id, "x")), f.Clock);
        Assert.Contains("test.never-registered", loaded.UnloadedModuleData);
        Assert.Contains(id.ToString(), BookSerializer.Serialize(loaded));
    }

    private static readonly ConcurrentDictionary<Guid, int> Attached = new();

    [Fact]
    public void Module_initializers_attach_to_new_loaded_and_already_open_books()
    {
        var early = new Book(new ManualClock(2026, 6, 15));               // exists before the module registers
        BookSerializer.RegisterModuleInitializer("test.kr-init", b => Attached.AddOrUpdate(b.Id, 1, (_, n) => n + 1));
        BookSerializer.RegisterModuleInitializer("test.kr-init", _ => throw new InvalidOperationException("second registration must be ignored"));

        var fresh = new Book(new ManualClock(2026, 6, 15));
        Assert.Equal(1, Attached[fresh.Id]);
        Assert.Contains("test.kr-init", fresh.AttachedModules);

        var loaded = BookSerializer.Deserialize(BookSerializer.Serialize(fresh), new ManualClock(2026, 6, 15));
        Assert.NotSame(fresh, loaded);
        Assert.Contains("test.kr-init", loaded.AttachedModules);

        Assert.False(Attached.ContainsKey(early.Id));
        early.Collection<KrWidget>();                                    // first module access attaches late modules
        Assert.Equal(1, Attached[early.Id]);
        early.AttachModules(); early.Execute("x", _ => { });
        Assert.Equal(1, Attached[early.Id]);                             // once per book
    }

    // ------------------------------------------------------------------ audit trail

    [Fact]
    public void Journal_records_master_data_changes_with_old_and_new_values()
    {
        var f = new Fx();
        var j = f.Book.Journal;
        AccountEventArgs? args = null;
        f.Book.AccountChanged += (_, e) => args = e;

        using (f.Book.ActAs("bob")) f.Bank.Name = "Checking";
        var e1 = j.Entries[^1];
        Assert.Equal(("account.changed", "Name", "Bank", "Checking", "bob", (Guid?)f.Bank.Id), (e1.Category, e1.Property, e1.OldValue, e1.NewValue, e1.User, e1.EntityId));
        Assert.Equal(("Name", "Bank", "Checking"), (args!.Property, args.OldValue, args.NewValue));

        f.Bank.Placeholder = true;
        Assert.Equal(("account.changed", "Placeholder", "false", "true"), (j.Entries[^1].Category, j.Entries[^1].Property, j.Entries[^1].OldValue, j.Entries[^1].NewValue));
        f.Bank.MoveTo(f.Book.Root);
        Assert.Equal(("account.changed", "Parent", f.Assets.Id.ToString(), f.Book.Root.Id.ToString()), (j.Entries[^1].Category, j.Entries[^1].Property, j.Entries[^1].OldValue, j.Entries[^1].NewValue));
        var created = f.Book.CreateAccount("Savings", AccountType.Bank, parent: f.Assets);
        Assert.Equal(("account.added", (Guid?)created.Id), (j.Entries[^1].Category, j.Entries[^1].EntityId));
        f.Book.DeleteAccount(created);
        Assert.Contains(j.Entries, e => e.Category == "account.removed" && e.EntityId == created.Id);

        var acme = f.Book.Commodities.Add("NASDAQ", "ACME", "Acme", 1000);
        Assert.Equal(("commodity.added", "NASDAQ::ACME"), (j.Entries[^1].Category, j.Entries[^1].Message));
        acme.FullName = "Acme Corp";
        Assert.Equal(("commodity.changed", "FullName", "Acme", "Acme Corp"), (j.Entries[^1].Category, j.Entries[^1].Property, j.Entries[^1].OldValue, j.Entries[^1].NewValue));

        var price = f.Book.Prices.Add(acme, f.Usd, Noon(6, 1), 12)!;
        Assert.Equal(("price.added", (Guid?)price.Id, "12"), (j.Entries[^1].Category, j.Entries[^1].EntityId, j.Entries[^1].NewValue));
        f.Book.Prices.Remove(price);
        Assert.Equal(("price.removed", (Guid?)price.Id, "12"), (j.Entries[^1].Category, j.Entries[^1].EntityId, j.Entries[^1].OldValue));

        var widgets = f.Book.Collection<KrWidget>();
        var w = widgets.Add(new KrWidget { Name = "w" });
        Assert.Equal(("entity.added", "test.kr-widget", (Guid?)w.Id), (j.Entries[^1].Category, j.Entries[^1].Message, j.Entries[^1].EntityId));
        widgets.Update(w);
        Assert.Equal("entity.changed", j.Entries[^1].Category);
        widgets.Remove(w);
        Assert.Equal("entity.removed", j.Entries[^1].Category);
    }

    [Fact]
    public void Slot_writes_are_journaled_attributed_and_refused_on_a_read_only_book()
    {
        var f = new Fx();
        var t = f.Book.Post(D(6, 1), "x", (f.Food, 1), (f.Bank, -1));
        var events = new List<SlotChangedEventArgs>();
        f.Book.SlotChanged += (_, e) => events.Add(e);
        f.Clock.Advance(TimeSpan.FromHours(1));

        using (f.Book.ActAs("bob")) f.Bank.Slots.Set(WellKnownSlots.ReconcileLastDate, D(5, 31));
        var e1 = f.Book.Journal.Entries[^1];
        Assert.Equal(("slots.changed", "account", WellKnownSlots.ReconcileLastDate, (string?)null, "\"2026-05-31\"", "bob", (Guid?)f.Bank.Id),
            (e1.Category, e1.Message, e1.Property, e1.OldValue, e1.NewValue, e1.User, e1.EntityId));
        Assert.Equal("bob", f.Bank.ModifiedBy);
        Assert.Same(f.Bank, events.Single().Owner);

        t.Slots.Set(WellKnownSlots.BusinessInvoiceId, "A");
        t.Slots.Set(WellKnownSlots.BusinessInvoiceId, "B");
        var e2 = f.Book.Journal.Entries[^1];
        Assert.Equal(("transaction", "\"A\"", "\"B\"", (Guid?)t.Id), (e2.Message, e2.OldValue, e2.NewValue, e2.EntityId));
        t.Splits[0].Slots.Set("k", 1);
        Assert.Equal(("split", (Guid?)t.Splits[0].Id), (f.Book.Journal.Entries[^1].Message, f.Book.Journal.Entries[^1].EntityId));
        f.Book.Slots.Set("company", "Acme");
        Assert.Equal("book", f.Book.Journal.Entries[^1].Message);
        int n = f.Book.Journal.Entries.Count;
        f.Book.Slots.Set("company", "Acme");                             // unchanged value: nothing recorded
        t.Slots.Remove("absent");
        Assert.Equal(n, f.Book.Journal.Entries.Count);
        t.Slots.Remove(WellKnownSlots.BusinessInvoiceId);
        Assert.Null(f.Book.Journal.Entries[^1].NewValue);

        // slots of a not-yet-committed transaction are part of its creation, not separate events
        var fresh = f.Book.NewTransaction();
        n = f.Book.Journal.Entries.Count;
        fresh.Slots.Set("k", 1);
        Assert.Equal(n, f.Book.Journal.Entries.Count);
        fresh.Rollback();

        f.Book.IsReadOnly = true;
        Fx.Throws(ErrorCode.ReadOnly, () => f.Bank.Slots.Set("k", 2));
        Fx.Throws(ErrorCode.ReadOnly, () => t.Slots.Set("k", 2));
        Assert.False(f.Bank.Slots.Contains("k"));
    }

    [Fact]
    public void Transaction_journal_records_carry_a_structured_operation()
    {
        var f = new Fx();
        var j = f.Book.Journal;
        var t = f.Book.Post(D(6, 1), "x", (f.Food, 1), (f.Bank, -1));
        Assert.Equal(TransactionOperation.Create, j.Entries[^1].Operation);
        t.Edit(x => x.Description = "y");
        Assert.Equal(TransactionOperation.Edit, j.Entries[^1].Operation);

        int n = j.Entries.Count;
        t.Splits[0].SetReconcileState(ReconcileState.Cleared);
        Assert.Equal(n + 1, j.Entries.Count);                            // one Commit record, no Begin for a reconcile tick
        Assert.Equal((JournalKind.Commit, TransactionOperation.Reconcile), (j.Entries[^1].Kind, j.Entries[^1].Operation!.Value));

        using (f.Book.ActAs("bob")) t.Approve();
        Assert.Equal((TransactionOperation.Approve, "bob", (DateTimeOffset?)f.Clock.Now), (j.Entries[^1].Operation!.Value, j.Entries[^1].ApprovedBy, j.Entries[^1].ApprovedAt));
        t.ClearApproval();
        Assert.Equal(TransactionOperation.ClearApproval, j.Entries[^1].Operation);
        t.SetReadOnly("posted");
        Assert.Equal((TransactionOperation.SetReadOnly, "posted"), (j.Entries[^1].Operation!.Value, j.Entries[^1].ReadOnlyReason));
        t.ClearReadOnly();
        Assert.Equal(TransactionOperation.ClearReadOnly, j.Entries[^1].Operation);
        t.Void("oops");
        Assert.Equal((TransactionOperation.Void, "oops"), (j.Entries[^1].Operation!.Value, j.Entries[^1].VoidReason));
        t.Unvoid();
        Assert.Equal(TransactionOperation.Unvoid, j.Entries[^1].Operation);
        var r = t.Reverse();
        Assert.Equal(TransactionOperation.Reverse, j.ForTransaction(r.Id).Single().Operation);
        Assert.Equal((TransactionOperation.ReversalLink, (Guid?)r.Id), (j.Entries[^1].Operation!.Value, j.Entries[^1].ReversedBy));
        t.Delete();
        Assert.Equal(TransactionOperation.Delete, j.Entries[^1].Operation);
        Assert.All(j.ForTransaction(t.Id), e => Assert.Equal(t.Id, e.TransactionId));
        Assert.Equal(j.Entries.Count(e => e.TransactionId == t.Id), j.ForTransaction(t.Id).Count());
    }

    // ------------------------------------------------------------------ untyped module view

    [Fact]
    public void A_core_only_module_can_enumerate_and_resolve_other_modules_entities()
    {
        var f = new Fx();
        var w = f.Book.Collection<KrWidget>().Add(new KrWidget { Name = "w" });
        var lot = f.Book.CreateLot(f.Bank, "L");

        var info = f.Book.EntityCollections.Single(c => c.Discriminator == "test.kr-widget");
        Assert.Equal((typeof(KrWidget), 1), (info.EntityType, info.Count));
        var audited = Assert.IsAssignableFrom<IAuditedEntity>(info.Items.Single());
        Assert.Equal("alice", audited.EnteredBy);
        Assert.Contains(f.Book.EntityCollections, c => c.Discriminator == WellKnownSlots.LotDiscriminator && c.Count == 1);

        Assert.Same(w, f.Book.FindEntity(w.Id));
        Assert.Same(w, f.Book.FindEntityCollection("test.kr-widget")!.Find(w.Id));
        Assert.Null(f.Book.FindEntityCollection("no.such"));
        Assert.Null(f.Book.FindEntity(Guid.NewGuid()));
        Assert.Same(lot, f.Book.FindAny(lot.Id));
        Assert.Same(f.Bank, f.Book.FindAny(f.Bank.Id));
        Assert.Equal("test.kr-widget", BookSerializer.GetDiscriminator(typeof(KrWidget)));
        Assert.Equal(typeof(KrWidget), BookSerializer.GetModuleType("test.kr-widget"));
    }

    // ------------------------------------------------------------------ events and vetoes

    [Fact]
    public void Committed_events_describe_what_changed()
    {
        var f = new Fx();
        TransactionEventArgs? last = null;
        f.Book.TransactionCommitted += (_, e) => last = e;
        f.Book.TransactionDeleted += (_, e) => last = e;

        var t = f.Book.Post(D(6, 1), "x", (f.Food, 10), (f.Bank, -10));
        Assert.Equal((ChangeKind.Added, TransactionOperation.Create), (last!.Kind, last.Operation));
        Assert.Null(last.Before);
        Assert.Equal(2, last.AddedSplitIds.Count);

        var foodId = t.FindSplit(f.Food)!.Id;
        t.Edit(x => { x.RemoveSplit(x.FindSplit(f.Food)!); x.AddSplit(f.Cash, 10); });
        Assert.Equal((ChangeKind.Modified, TransactionOperation.Edit), (last.Kind, last.Operation));
        Assert.Equal(new[] { foodId }, last.RemovedSplitIds);
        Assert.Equal(t.FindSplit(f.Cash)!.Id, Assert.Single(last.AddedSplitIds));
        Assert.Equal(JournalKind.Begin, last.Before!.Kind);
        Assert.Contains(last.Before.Splits, s => s.SplitId == foodId && s.Amount == R(10));

        t.FindSplit(f.Cash)!.SetReconcileState(ReconcileState.Cleared);
        Assert.Equal(TransactionOperation.Reconcile, last.Operation);
        Assert.Empty(last.RemovedSplitIds);
        Assert.NotNull(last.Before);                                    // available to handlers even though not journaled

        var ids = t.Splits.Select(s => s.Id).ToList();
        t.Delete();
        Assert.Equal((ChangeKind.Removed, TransactionOperation.Delete), (last.Kind, last.Operation));
        Assert.Equal(ids, last.RemovedSplitIds);
    }

    [Fact]
    public void Modules_can_veto_commits_deletes_and_approvals()
    {
        var f = new Fx();
        f.Book.TransactionCommitting += (_, e) => { if (e.Transaction.Description == "blocked") e.Veto("policy"); };
        f.Book.TransactionDeleting += (_, e) => { if (e.Transaction.Description == "keep") e.Veto("linked to a lot"); };
        f.Book.TransactionApproving += (_, e) => { if (e.Approver == e.Transaction.EnteredBy) e.Veto("four eyes"); };

        var ex = Fx.Throws(ErrorCode.Vetoed, () => f.Book.Post(D(6, 1), "blocked", (f.Food, 1), (f.Bank, -1)));
        Assert.Contains("policy", ex.Message);
        Assert.Empty(f.Book.Transactions);
        Assert.True(f.Food.Balance.IsZero);

        var t = f.Book.Post(D(6, 1), "keep", (f.Food, 1), (f.Bank, -1));
        Fx.Throws(ErrorCode.Vetoed, () => t.Edit(x => x.Description = "blocked"));
        Assert.Equal("keep", t.Description);
        Assert.False(t.IsEditing);

        Fx.Throws(ErrorCode.Vetoed, () => t.Delete());
        Fx.Throws(ErrorCode.Vetoed, () => t.Delete(overrideReadOnly: true));
        Fx.Throws(ErrorCode.Vetoed, () => t.Edit(x => { foreach (var s in x.Splits.ToList()) x.RemoveSplit(s); }));
        Fx.Throws(ErrorCode.Vetoed, () => f.Book.DeleteAccount(f.Food));  // would delete the transaction: refused up front
        Assert.False(t.IsDeleted);
        Assert.False(f.Food.IsDeleted);
        Assert.Equal(R(1), f.Food.Balance);

        Fx.Throws(ErrorCode.Vetoed, () => t.Approve());                  // alice entered it
        using (f.Book.ActAs("bob"))
        {
            Fx.Throws(ErrorCode.Vetoed, () => t.Approve("alice"));       // naming someone else does not get around the policy
            t.Approve();
        }
        Assert.Equal("bob", t.ApprovedBy);
    }

    [Fact]
    public void A_module_can_ask_in_advance_whether_a_delete_would_be_vetoed()
    {
        var f = new Fx();
        var keep = f.Book.Post(D(6, 1), "keep", (f.Food, 1), (f.Bank, -1));
        var free = f.Book.Post(D(6, 2), "free", (f.Food, 2), (f.Bank, -2));
        Assert.Empty(f.Book.GetDeleteVetoes(keep));                       // nobody listens: nothing objects

        int asked = 0;
        f.Book.TransactionDeleting += (_, e) => { asked++; if (e.Transaction.Description == "keep") e.Veto("linked to a lot"); };
        f.Book.TransactionDeleting += (_, e) => { if (e.Transaction.Description == "keep") e.Veto("period locked"); };

        Assert.Equal(new[] { "linked to a lot", "period locked" }, f.Book.GetDeleteVetoes(keep));
        Assert.Empty(f.Book.GetDeleteVetoes(free));
        Assert.Equal(2, asked);

        // asking changes nothing: both are still there, and the answer agrees with what Delete then does
        Assert.False(keep.IsDeleted);
        Assert.False(free.IsDeleted);
        Assert.Equal(R(3), f.Food.Balance);
        Fx.Throws(ErrorCode.Vetoed, () => keep.Delete(overrideReadOnly: true));
        free.Delete();
        Assert.Empty(f.Book.GetDeleteVetoes(free));                       // already deleted: nothing to ask
        Assert.Equal(R(1), f.Food.Balance);
    }

    // ------------------------------------------------------------------ indexes and lots

    [Fact]
    public void Split_lookup_by_id_follows_edits_deletes_and_loading()
    {
        var f = new Fx();
        var t = f.Book.Post(D(6, 1), "x", (f.Food, 10), (f.Bank, -10));
        var food = t.FindSplit(f.Food)!;
        Assert.Same(food, f.Book.FindSplit(food.Id));
        t.Edit(x => { x.RemoveSplit(food); x.AddSplit(f.Cash, 10); });
        Assert.Null(f.Book.FindSplit(food.Id));
        var cash = t.FindSplit(f.Cash)!;
        Assert.Same(cash, f.Book.FindSplit(cash.Id));

        var loaded = BookSerializer.Deserialize(BookSerializer.Serialize(f.Book), f.Clock);
        Assert.Equal(cash.Id, loaded.FindSplit(cash.Id)!.Id);

        t.Delete();
        Assert.Null(f.Book.FindSplit(cash.Id));
    }

    [Fact]
    public void Lots_are_a_kernel_primitive_computed_from_split_membership()
    {
        var f = new Fx();
        var acme = f.Book.Commodities.Add("NASDAQ", "ACME", "Acme", 1000);
        var broker = f.Book.CreateAccount("Broker", AccountType.Stock, acme, f.Assets);
        var other = f.Book.CreateAccount("Broker 2", AccountType.Stock, acme, f.Assets);
        var affected = new List<Guid>();
        f.Book.TransactionCommitted += (_, e) => affected.AddRange(e.AffectedLotIds);

        var buy = f.Book.NewTransaction(f.Usd, D(6, 1), "buy");
        var buySplit = buy.AddSplit(broker, 10, 1000);
        buy.AddSplit(f.Bank, -1000);
        buy.Commit();
        var lot = f.Book.CreateLot(broker, "Lot 1", "invest.lot");
        Assert.Empty(lot.GetSplits(f.Book));
        Assert.False(lot.IsClosed(f.Book));

        buySplit.SetLot(lot.Id);
        Assert.Contains(lot.Id, affected);
        Assert.Same(buySplit, Assert.Single(lot.GetSplits(f.Book)));
        Assert.Same(buySplit, Assert.Single(f.Book.SplitsInLot(lot.Id)));
        Assert.Equal(new Rational(10), lot.GetBalance(f.Book));
        Assert.Contains(lot.Id, broker.LotIds());

        var sell = f.Book.NewTransaction(f.Usd, D(6, 10), "sell");
        sell.AddSplit(broker, -10, -1200).LotId = lot.Id;
        sell.AddSplit(f.Bank, 1200);
        sell.Commit();
        Assert.Equal(2, lot.GetSplits(f.Book).Count);
        Assert.True(lot.IsClosed(f.Book));
        Assert.Equal(R(-200), lot.GetValueBalance(f.Book));

        // lots survive a round trip
        var loaded = BookSerializer.Deserialize(BookSerializer.Serialize(f.Book), f.Clock);
        Assert.True(loaded.Lots.Get(lot.Id).IsClosed(loaded));
        Assert.Equal("invest.lot", loaded.Lots.Get(lot.Id).OwnerKind);

        // the kernel clears the lot when the split changes account, and says which lot was touched
        affected.Clear();
        sell.Edit(x => x.FindSplit(broker)!.Account = other);
        Assert.Contains(lot.Id, affected);
        Assert.Null(sell.FindSplit(other)!.LotId);
        Assert.False(lot.IsClosed(f.Book));

        // an uncommitted lot assignment is not visible through the index
        sell.BeginEdit();
        sell.FindSplit(other)!.LotId = lot.Id;
        Assert.Single(f.Book.SplitsInLot(lot.Id));
        sell.Rollback();

        f.Book.DeleteAccount(broker);
        Assert.Null(f.Book.Lots.Find(lot.Id));                           // lots of a deleted account go with it
    }

    // ------------------------------------------------------------------ original entry time

    [Fact]
    public void Imported_transactions_keep_their_original_entry_time()
    {
        var f = new Fx();
        var normal = f.Book.Post(D(6, 1), "a entered here", (f.Food, 1), (f.Bank, -1));
        var imported = f.Book.NewTransaction(description: "b imported", postedDate: D(6, 1));
        var original = new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.Zero);
        imported.SetOriginalEntry(original, "legacy-user");
        imported.AddSplit(f.Food, 1); imported.AddSplit(f.Bank, -1);
        imported.Commit();

        Assert.Equal(("alice", f.Clock.Now), (imported.EnteredBy, imported.EnteredAt));      // true attribution of the import
        Assert.Equal((original, "legacy-user"), (imported.OriginalEnteredAt!.Value, imported.OriginalEnteredBy));
        Assert.Equal(original, imported.EffectiveEnteredAt);
        Assert.Equal(normal.EnteredAt, normal.EffectiveEnteredAt);
        Assert.Equal(new[] { imported, normal }, f.Book.Transactions);                       // ordered by original entry time
        Assert.Equal(original, f.Book.Journal.ForTransaction(imported.Id).Single().OriginalEnteredAt);
        Fx.Throws(ErrorCode.InvalidState, () => imported.SetOriginalEntry(original));

        var loaded = BookSerializer.Deserialize(BookSerializer.Serialize(f.Book), f.Clock).FindTransaction(imported.Id)!;
        Assert.Equal((original, "legacy-user"), (loaded.OriginalEnteredAt!.Value, loaded.OriginalEnteredBy));
    }

    // ------------------------------------------------------------------ commodities

    [Fact]
    public void Unregistered_commodities_are_rejected_at_the_boundary()
    {
        var f = new Fx();
        var rogue = new Commodity("NASDAQ", "ROGUE");
        var twin = new Commodity(Commodity.CurrencyNamespace, "USD", "US Dollar", 100);      // equivalent, but not the book's instance
        foreach (var c in new[] { rogue, twin })
        {
            Fx.Throws(ErrorCode.InvalidArgument, () => f.Book.CreateAccount("X", AccountType.Asset, c));
            Fx.Throws(ErrorCode.InvalidArgument, () => f.Bank.Commodity = c);
            Fx.Throws(ErrorCode.InvalidArgument, () => f.Book.NewTransaction(c));
            Fx.Throws(ErrorCode.InvalidArgument, () => f.Book.Prices.Add(c, f.Eur, Noon(6, 1), 1));
            Fx.Throws(ErrorCode.InvalidArgument, () => f.Book.Prices.Add(f.Eur, c, Noon(6, 1), 1));
        }
        var open = f.Book.NewTransaction();
        Fx.Throws(ErrorCode.InvalidArgument, () => open.SetCurrency(rogue));
        open.Rollback();
        Assert.Null(f.Book.FindAccountByFullName("X"));

        var acme = f.Book.Commodities.Insert(rogue);                     // registering makes the same instance usable
        Assert.True(f.Book.Commodities.IsRegistered(acme));
        var broker = f.Book.CreateAccount("Broker", AccountType.Stock, acme, f.Assets);
        f.Book.Prices.Add(acme, f.Usd, Noon(6, 1), 5);
        Fx.Throws(ErrorCode.InvalidState, () => f.Book.Commodities.Remove(acme));
        f.Book.DeleteAccount(broker);
        Fx.Throws(ErrorCode.InvalidState, () => f.Book.Commodities.Remove(acme));            // still priced
        foreach (var p in f.Book.Prices.GetPrices(acme)) f.Book.Prices.Remove(p);
        Assert.True(f.Book.Commodities.Remove(acme));
        Fx.Throws(ErrorCode.InvalidState, () => f.Book.Commodities.Remove(f.Usd));           // default currency

        BookSerializer.Deserialize(BookSerializer.Serialize(f.Book), f.Clock);               // and the file loads again
    }

    [Fact]
    public void Commodity_edits_dirty_the_book_and_iso_ids_are_stable()
    {
        var f = new Fx();
        var book = BookSerializer.Deserialize(BookSerializer.Serialize(f.Book), f.Clock);
        Assert.False(book.IsDirty);
        var eur = book.Commodities.Currency("EUR");
        var jpy = book.Commodities.Currency("JPY");
        var usdId = book.Commodities.Currency("USD").Id;

        eur.UserSymbol = "E";
        Assert.True(book.IsDirty);
        Assert.Contains(book.Journal.Entries, e => e.Category == "commodity.changed" && e.Property == "UserSymbol" && e.NewValue == "E");
        jpy.QuoteFlag = true;                                            // a direct flag on an otherwise pristine, unused currency

        var again = BookSerializer.Deserialize(BookSerializer.Serialize(book), f.Clock);
        Assert.Equal("E", again.Commodities.Currency("EUR").UserSymbol);
        Assert.True(again.Commodities.Currency("JPY").QuoteFlag);
        Assert.Equal(eur.Id, again.Commodities.Currency("EUR").Id);     // customised ISO currency
        Assert.Equal(usdId, again.Commodities.Currency("USD").Id);      // pristine ISO currency (never written)
        Assert.Equal(usdId, new Book().Commodities.Currency("USD").Id);
        Assert.NotEqual(usdId, eur.Id);

        book.IsReadOnly = true;
        Fx.Throws(ErrorCode.ReadOnly, () => eur.FullName = "x");
    }

    // ------------------------------------------------------------------ persistence robustness

    [Fact]
    public void Malformed_files_are_reported_as_corrupt_never_as_a_crash()
    {
        var f = new Fx();
        f.Book.Collection<KrWidget>().Add(new KrWidget { Name = "w" });
        f.Book.Post(D(6, 1), "x", (f.Food, 10), (f.Bank, -10));
        f.Book.Prices.Add(f.Eur, f.Usd, Noon(6, 1), 1.1m);
        string good = BookSerializer.Serialize(f.Book);

        var mutations = new (string Name, Action<JsonObject> Apply, bool MustFail)[]
        {
            ("options null", o => o["options"] = null, false),
            ("accounts null", o => o["accounts"] = null, false),
            ("transactions null", o => o["transactions"] = null, false),
            ("journal null", o => o["journal"] = null, false),
            ("prices null", o => o["prices"] = null, false),
            ("splits null", o => o["transactions"]![0]!["splits"] = null, false),
            ("state null", o => o["transactions"]![0]!["splits"]![0]!["state"] = null, true),
            ("null account entry", o => o["accounts"]!.AsArray().Add(null), true),
            ("null transaction entry", o => o["transactions"]!.AsArray().Add(null), true),
            ("module section not an array", o => o["modules"]!["test.kr-widget"] = new JsonObject { ["x"] = 1 }, true),
            ("amount is a boolean", o => o["transactions"]![0]!["splits"]![0]!["amount"] = true, true),
            ("amount is an object", o => o["transactions"]![0]!["splits"]![0]!["amount"] = new JsonObject(), true),
            ("amount is garbage", o => o["transactions"]![0]!["splits"]![0]!["amount"] = "ten", true),
            ("duplicate account id", o => o["accounts"]!.AsArray().Add(JsonNode.Parse(o["accounts"]![0]!.ToJsonString())), true),
            ("duplicate transaction id", o => o["transactions"]!.AsArray().Add(JsonNode.Parse(o["transactions"]![0]!.ToJsonString())), true),
            ("duplicate entity id", o => o["modules"]!["test.kr-widget"]!.AsArray().Add(JsonNode.Parse(o["modules"]!["test.kr-widget"]![0]!.ToJsonString())), true),
            ("temporary price", o => o["prices"]![0]!["source"] = "Temporary", true),
            ("unknown commodity", o => o["transactions"]![0]!["currency"] = "CURRENCY::ZZZ", true),
            ("bad commodity fraction", o => o["commodities"] = new JsonArray(new JsonObject { ["namespace"] = "NYSE", ["mnemonic"] = "X", ["fraction"] = 0 }), true),
            ("bad enum", o => o["accounts"]![0]!["type"] = "Nonsense", true),
            ("bad date", o => o["transactions"]![0]!["postedDate"] = "yesterday", true),
        };
        foreach (var (name, apply, mustFail) in mutations)
        {
            var root = JsonNode.Parse(good)!.AsObject();
            apply(root);
            var ex = Record.Exception(() => BookSerializer.Deserialize(root.ToJsonString(), f.Clock));
            if (ex is null) { Assert.False(mustFail, name + ": expected DataCorrupt"); continue; }
            var ae = ex as AccountingException;
            Assert.True(ae is { Code: ErrorCode.DataCorrupt }, $"{name}: {ex.GetType().Name} {ex.Message}");
        }
        foreach (var text in new[] { "", "{", "[]", "null", "{\"format\":\"AccountingSoftware.Book\",\"formatVersion\":1,\"transactions\":[{\"splits\":[{\"amount\":1e99999}]}]}" })
            Fx.Throws(ErrorCode.DataCorrupt, () => BookSerializer.Deserialize(text, f.Clock));
    }

    [Fact]
    public void Json_numbers_are_read_exactly()
    {
        Rational Read(string json) => JsonSerializer.Deserialize<Rational>(json, BookSerializer.JsonOptions);
        Assert.Equal(new Rational(1000), Read("1e3"));
        Assert.Equal(new Rational(125, 100), Read("1.25"));
        Assert.Equal(new Rational(-5, 1000), Read("-5E-3"));
        Assert.Equal(Rational.Parse("123456789012345678901234567890123456789/100"), Read("1234567890123456789012345678901234567.89"));
        Assert.Equal(Rational.Parse("1" + new string('0', 400)), Read("1e400"));
        Assert.Equal(new Rational(1, 3), Read("\"1/3\""));
        Assert.Throws<JsonException>(() => Read("true"));
        Assert.Throws<JsonException>(() => Read("{}"));
        Assert.Throws<JsonException>(() => Read("null"));
    }

    [Fact]
    public void Root_account_slots_are_persisted()
    {
        var f = new Fx();
        f.Book.Root.Slots.Set("reports.layout", "wide");
        var loaded = BookSerializer.Deserialize(BookSerializer.Serialize(f.Book), f.Clock);
        Assert.Equal("wide", loaded.Root.Slots.GetString("reports.layout"));
    }

    [Fact]
    public void Save_does_not_mark_clean_what_changed_since_serialisation()
    {
        var f = new Fx();
        string dir = TempDir();
        try
        {
            string path = Path.Combine(dir, "b.json");
            f.Book.Post(D(6, 1), "x", (f.Food, 1), (f.Bank, -1));
            long v = f.Book.ChangeVersion;
            BookSerializer.Save(f.Book, path);
            Assert.False(f.Book.IsDirty);
            Assert.Equal(v, f.Book.ChangeVersion);
            f.Book.Post(D(6, 2), "y", (f.Food, 1), (f.Bank, -1));
            Assert.True(f.Book.IsDirty);
            Assert.True(f.Book.ChangeVersion > v);
        }
        finally { Directory.Delete(dir, true); }
    }

    // ------------------------------------------------------------------ session: lock and backups

    [Fact]
    public void A_live_sessions_lock_cannot_be_broken_but_a_stale_one_can()
    {
        string dir = TempDir();
        try
        {
            string path = Path.Combine(dir, "books.json");
            var clock = new ManualClock(2026, 6, 15);
            var options = new BookSessionOptions { Clock = clock };
            using (var live = BookSession.Open(path, SessionOpenMode.Create, options))
            {
                Assert.Contains(Environment.MachineName, File.ReadAllText(live.LockPath));     // readable while held
                Fx.Throws(ErrorCode.Locked, () => BookSession.Open(path, SessionOpenMode.Normal, options));
                if (OperatingSystem.IsWindows())
                {
                    Fx.Throws(ErrorCode.Locked, () => BookSession.Open(path, SessionOpenMode.BreakLock, options));
                    Assert.Throws<IOException>(() => File.WriteAllText(live.LockPath, "hijack"));
                }
                live.Book.CreateAccount("Assets", AccountType.Asset);
                live.Save();                                             // still the owner
                using var reader = BookSession.Open(path, SessionOpenMode.ReadOnly, options);
                Assert.True(File.Exists(live.LockPath));
            }
            Assert.False(File.Exists(BookSession.LockPathFor(path)));

            File.WriteAllText(BookSession.LockPathFor(path), "otherhost\n4242\nmallory\n");    // left behind by a crash
            Fx.Throws(ErrorCode.Locked, () => BookSession.Open(path, SessionOpenMode.Normal, options));
            using (var s = BookSession.Open(path, SessionOpenMode.BreakLock, options))
                Assert.NotNull(s.Book.FindAccountByFullName("Assets"));
            Assert.False(File.Exists(BookSession.LockPathFor(path)));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Backups_within_the_same_second_are_all_kept_and_none_policy_makes_none()
    {
        string dir = TempDir();
        try
        {
            string path = Path.Combine(dir, "books.json");
            var clock = new ManualClock(new DateTimeOffset(2026, 6, 15, 14, 0, 0, TimeSpan.FromHours(2)));     // 12:00 UTC
            string b1, b2;
            using (var s = BookSession.Open(path, SessionOpenMode.Create, new BookSessionOptions { Clock = clock, Retention = RetentionPolicy.All }))
            {
                string v0 = File.ReadAllText(path);
                s.Book.CreateAccount("One", AccountType.Asset);
                b1 = s.Save()!;
                string v1 = File.ReadAllText(path);
                s.Book.CreateAccount("Two", AccountType.Asset);
                b2 = s.Save()!;                                          // same second
                Assert.NotEqual(b1, b2);
                Assert.EndsWith(".20260615120000.bak", b1);              // UTC stamp
                Assert.EndsWith(".20260615120000-1.bak", b2);
                Assert.Equal(v0, File.ReadAllText(b1));
                Assert.Equal(v1, File.ReadAllText(b2));
                Assert.Equal(new[] { b1, b2 }, s.GetBackupsAndLogs());

                File.WriteAllText(path + ".tmp-abc123", "left by a crash");
                s.Book.CreateAccount("Three", AccountType.Asset);
                s.Save();
                Assert.False(File.Exists(path + ".tmp-abc123"));
            }
            using (var s = BookSession.Open(path, SessionOpenMode.Normal, new BookSessionOptions { Clock = clock, Retention = RetentionPolicy.None }))
            {
                s.Book.CreateAccount("Four", AccountType.Asset);
                Assert.Null(s.Save());                                   // no path to a file that no longer exists
                Assert.Empty(s.GetBackupsAndLogs());
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    // ------------------------------------------------------------------ journal sinks, culture, time zones

    private sealed class FailingSink : IJournalSink
    {
        public int Calls;
        public void Write(JournalEntry entry) { Calls++; throw new IOException("disk full"); }
    }

    [Fact]
    public void A_failing_journal_sink_does_not_break_commits()
    {
        var f = new Fx();
        var sink = new FailingSink();
        var failures = new List<(IJournalSink?, Exception)>();
        f.Book.Journal.AttachSink(sink);
        f.Book.Journal.SinkFailed += (s, e) => failures.Add((s, e));
        int committed = 0;
        f.Book.TransactionCommitted += (_, _) => committed++;

        var t = f.Book.Post(D(6, 1), "x", (f.Food, 1), (f.Bank, -1));
        Assert.False(t.IsNew);
        Assert.False(t.IsEditing);
        Assert.Equal(1, committed);
        Assert.Equal(R(1), f.Food.Balance);
        Assert.Same(sink, Assert.Single(failures).Item1);
        Assert.Contains(f.Book.Journal.Entries, e => e.Category == "journal.sink-failed");

        t.Edit(x => x.Description = "y");                                // the sink was detached
        Assert.Equal(1, sink.Calls);

        f.Book.Journal.Appended += _ => throw new InvalidOperationException("bad handler");
        f.Book.Post(D(6, 2), "z", (f.Food, 1), (f.Bank, -1));
        Assert.Equal(R(2), f.Food.Balance);
        Assert.Contains(failures, x => x.Item1 is null && x.Item2 is InvalidOperationException);
    }

    [Theory]
    [InlineData("sv-SE")]
    [InlineData("th-TH")]
    [InlineData("ar-SA")]
    public void Logs_and_messages_do_not_depend_on_the_current_culture(string cultureName)
    {
        var previous = CultureInfo.CurrentCulture;
        string dir = TempDir();
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
            var f = new Fx();
            string log = Path.Combine(dir, "j.log");
            using (var sink = new TsvJournalSink(log))
            {
                f.Book.Journal.AttachSink(sink);
                f.Book.Post(D(6, 1), "x", (f.Food, 42.5m), (f.Bank, -42.5m));
                f.Book.Journal.DetachSink(sink);
            }
            string text = File.ReadAllText(log);
            Assert.Contains("\t-4250/100\t-4250/100\t", text);          // ASCII minus, parseable
            Assert.Contains("\t2026-06-01\t", text);

            f.Book.AutoReadOnlyDays = 5;
            var t = f.Book.FindTransaction(f.Book.Transactions[0].Id)!;
            Assert.Contains("2026-06-10", t.EffectiveReadOnlyReason);
            var ex = Fx.Throws(ErrorCode.ReadOnly, () => f.Book.Post(D(6, 2), "old", (f.Food, 1), (f.Bank, -1)));
            Assert.Contains("2026-06-02", ex.Message);
            Assert.StartsWith("2026-06-01", t.ToString());
            f.Book.AutoReadOnlyDays = 0;
            f.Book.Prices.Add(f.Eur, f.Usd, Noon(1, 5), 1, PriceSource.Quote);
            f.Book.Prices.RemoveOldPrices(new[] { f.Eur }, Noon(3, 1), PriceRemoveSource.Quote, PriceRemoveKeep.None);
            Assert.Contains("2026-03-01", f.Book.Journal.Entries.Last(e => e.Category == "prices.pruned").Message);
        }
        finally { CultureInfo.CurrentCulture = previous; Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_prices_calendar_day_does_not_depend_on_the_hosts_time_zone()
    {
        var east = TimeZoneInfo.CreateCustomTimeZone("east", TimeSpan.FromHours(13), "east", "east");
        var west = TimeZoneInfo.CreateCustomTimeZone("west", TimeSpan.FromHours(-5), "west", "west");
        var book = new Book(new ManualClock(Noon(6, 15), east));
        var usd = book.Commodities.Currency("USD"); var eur = book.Commodities.Currency("EUR");
        var p = book.Prices.Add(eur, usd, D(3, 10), 1.1m)!;
        Assert.Equal(D(3, 10), p.Date);

        var moved = BookSerializer.Deserialize(BookSerializer.Serialize(book), new ManualClock(Noon(6, 15), west));
        usd = moved.Commodities.Currency("USD"); eur = moved.Commodities.Currency("EUR");
        var loaded = Assert.Single(moved.Prices.GetPrices(eur, usd));
        Assert.Equal(D(3, 10), loaded.Date);
        Assert.Same(loaded, moved.Prices.LookupDay(eur, usd, new DateTimeOffset(2026, 3, 10, 9, 0, 0, TimeSpan.FromHours(-5))));
        Assert.Null(moved.Prices.LookupDay(eur, usd, new DateTimeOffset(2026, 3, 9, 9, 0, 0, TimeSpan.FromHours(-5))));
        moved.Prices.Add(eur, usd, D(3, 10), 1.2m);                      // same calendar day: replaces
        Assert.Equal(R(1.2m), Assert.Single(moved.Prices.GetPrices(eur, usd)).Value);
    }

    [Fact]
    public void Failed_void_and_post_leave_no_open_edit_behind()
    {
        var f = new Fx();
        var t = f.Book.Post(D(6, 1), "x", (f.Food, 1), (f.Bank, -1));
        f.Book.TransactionCommitting += (_, e) => { if (e.Operation is TransactionOperation.Void or TransactionOperation.Unvoid) e.Veto("no"); };
        Fx.Throws(ErrorCode.Vetoed, () => t.Void("oops"));
        Assert.False(t.IsEditing);
        Assert.False(t.IsVoided);
        Assert.Equal(R(1), f.Food.Balance);
        Assert.Empty(f.Book.OpenEdits);

        var foreign = new Book(f.Clock).CreateAccount("Elsewhere", AccountType.Asset);
        Fx.Throws(ErrorCode.InvalidArgument, () => f.Book.Post(D(6, 2), "bad", (f.Food, 1), (foreign, -1)));
        Assert.Single(f.Book.Transactions);
        Assert.Equal(R(1), f.Food.Balance);
    }
}
