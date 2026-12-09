using System.Text.Json;
using System.Text.Json.Serialization;
using AccountingSoftware.Core;

namespace AccountingSoftware.Core.Tests;

/// <summary>A fake module entity, as a feature module would define it.</summary>
public sealed class Widget : ModuleEntity, IBookLoadAware
{
    public string Name { get; set; } = "";
    public Rational UnitPrice { get; set; }
    public Guid AccountId { get; set; }
    public DateOnly? Due { get; set; }
    public List<string> Tags { get; set; } = new();
    [JsonIgnore] public Account? Account { get; private set; }
    public void OnBookLoaded(Book book) => Account = book.FindAccount(AccountId);
}

public sealed class UnregisteredThing : ModuleEntity { }

public class ExtensibilityTests
{
    static ExtensibilityTests() => BookSerializer.RegisterModule<Widget>("test.widget");

    [Fact]
    public void Entity_collection_crud_attribution_and_events()
    {
        var f = new Fx();
        var events = new List<EntityChangedEventArgs>();
        f.Book.EntityChanged += (_, e) => events.Add(e);
        var widgets = f.Book.Collection<Widget>();
        Assert.Same(widgets, f.Book.Collection<Widget>());
        f.Book.MarkClean();

        var w = widgets.Add(new Widget { Name = "Gear", UnitPrice = 9.99m, AccountId = f.Bank.Id });
        Assert.True(f.Book.IsDirty);
        Assert.Equal("alice", w.EnteredBy);
        Assert.Equal(f.Clock.Now, w.EnteredAt);
        Assert.Same(w, widgets.Get(w.Id));
        Assert.True(widgets.Contains(w.Id));
        Fx.Throws(ErrorCode.Duplicate, () => widgets.Add(w));
        Fx.Throws(ErrorCode.NotFound, () => widgets.Get(Guid.NewGuid()));
        Fx.Throws(ErrorCode.NotFound, () => widgets.Update(new Widget()));

        f.Clock.Advance(TimeSpan.FromHours(2));
        f.Book.CurrentUser = "bob";
        w.Name = "Gear v2";
        widgets.Update(w);
        Assert.Equal("alice", w.EnteredBy);
        Assert.Equal("bob", w.ModifiedBy);
        Assert.Equal(f.Clock.Now, w.ModifiedAt);

        Assert.True(widgets.Remove(w));
        Assert.False(widgets.Remove(w));
        Assert.Empty(widgets);
        Assert.Equal(new[] { ChangeKind.Added, ChangeKind.Modified, ChangeKind.Removed }, events.Select(e => e.Kind));
        Assert.All(events, e => Assert.Equal(typeof(Widget), e.EntityType));
        Assert.Equal("bob", events[1].User);

        f.Book.IsReadOnly = true;
        Fx.Throws(ErrorCode.ReadOnly, () => widgets.Add(new Widget()));
    }

    [Fact]
    public void Slot_bags_store_typed_values()
    {
        var f = new Fx();
        f.Book.MarkClean();
        f.Bank.Slots.Set("reconcile/last-date", Fx.D(5, 31));
        Assert.True(f.Book.IsDirty);
        f.Bank.Slots.Set("reconcile/ending-balance", Fx.R(123.45m));
        f.Bank.Slots.Set("tax/code", "N287");
        f.Bank.Slots.Set("misc/list", new List<int> { 1, 2, 3 });
        Assert.Equal(Fx.D(5, 31), f.Bank.Slots.Get<DateOnly>("reconcile/last-date"));
        Assert.Equal(Fx.R(123.45m), f.Bank.Slots.Get<Rational>("reconcile/ending-balance"));
        Assert.Equal("N287", f.Bank.Slots.GetString("tax/code"));
        Assert.Equal(new[] { 1, 2, 3 }, f.Bank.Slots.Get<List<int>>("misc/list"));
        Assert.Equal(7, f.Bank.Slots.Get("absent", 7));
        Assert.False(f.Bank.Slots.TryGet<string>("absent", out _));
        Assert.True(f.Bank.Slots.TryGet<string>("tax/code", out var code) && code == "N287");
        Assert.Equal(2, f.Bank.Slots.RemoveByPrefix("reconcile/"));
        f.Bank.Slots.Set<string?>("tax/code", null);
        Assert.False(f.Bank.Slots.Contains("tax/code"));
        Assert.Equal(1, f.Bank.Slots.Count);

        // slots on a transaction are restored by rollback
        var t = f.Book.Transfer(Fx.D(6, 1), "x", f.Bank, f.Food, 10);
        t.Slots.Set("business/invoice", Guid.Empty);
        t.Splits[0].Slots.Set("lot", "A");
        t.BeginEdit();
        t.Slots.Set("business/invoice", Guid.NewGuid());
        t.Splits[0].Slots.Remove("lot");
        t.Rollback();
        Assert.Equal(Guid.Empty, t.Slots.Get<Guid>("business/invoice"));
        Assert.Equal("A", t.Splits[0].Slots.GetString("lot"));
    }

    [Fact]
    public void Registration_rules()
    {
        BookSerializer.RegisterModule<Widget>("test.widget"); // idempotent
        Assert.True(BookSerializer.IsRegistered(typeof(Widget)));
        Fx.Throws(ErrorCode.Duplicate, () => BookSerializer.RegisterModule<Widget>("other.name"));
        Fx.Throws(ErrorCode.Duplicate, () => BookSerializer.RegisterModule<UnregisteredThing>("test.widget"));
        Fx.Throws(ErrorCode.InvalidArgument, () => BookSerializer.RegisterModule("x", typeof(string)));
        Fx.Throws(ErrorCode.InvalidArgument, () => BookSerializer.RegisterModule(" ", typeof(Widget)));
    }
}

public class JournalTests
{
    [Fact]
    public void Journal_records_begin_commit_delete_with_user_and_images()
    {
        var f = new Fx();
        var t = f.Book.Transfer(Fx.D(6, 1), "first", f.Bank, f.Food, 10);
        f.Clock.Advance(TimeSpan.FromMinutes(1));
        f.Book.CurrentUser = "bob";
        t.Edit(x => { x.Description = "second"; x.FindSplit(f.Food)!.Value = 12; x.FindSplit(f.Food)!.Amount = 12; x.FindSplit(f.Bank)!.Value = -12; x.FindSplit(f.Bank)!.Amount = -12; });
        f.Book.CurrentUser = "carol";
        t.Delete();

        var entries = f.Book.Journal.ForTransaction(t.Id).ToList();
        Assert.Equal(new[] { JournalKind.Commit, JournalKind.Begin, JournalKind.Commit, JournalKind.Delete }, entries.Select(e => e.Kind));
        Assert.Equal(new[] { 'C', 'B', 'C', 'D' }, entries.Select(e => e.Flag));
        Assert.Equal(new[] { "alice", "bob", "bob", "carol" }, entries.Select(e => e.User));
        Assert.Equal("first", entries[1].Description);                    // pre-image
        Assert.Equal(Fx.R(10), entries[1].Splits.Single(s => s.AccountId == f.Food.Id).Value);
        Assert.Equal("second", entries[2].Description);                   // post-image
        Assert.Equal(Fx.R(12), entries[2].Splits.Single(s => s.AccountId == f.Food.Id).Value);
        Assert.Equal("Expenses:Food", entries[2].Splits.Single(s => s.AccountId == f.Food.Id).AccountName);
        Assert.Equal("alice", entries[3].EnteredBy);
        Assert.Equal(f.Clock.Now, entries[3].Timestamp);
        Assert.Equal("CURRENCY::USD", entries[0].Currency);
        Assert.Equal(Fx.D(6, 1), entries[0].PostedDate);

        var all = f.Book.Journal.Entries;
        Assert.Equal(Enumerable.Range(1, all.Count).Select(i => (long)i), all.Select(e => e.Sequence));
    }

    [Fact]
    public void Module_events_and_option_changes_are_journaled()
    {
        var f = new Fx();
        var seen = new List<JournalEntry>();
        f.Book.Journal.Appended += seen.Add;
        var id = Guid.NewGuid();
        var e = f.Book.Journal.RecordEvent("business.invoice.unposted", "Invoice 000042 unposted", id);
        Assert.Equal(JournalKind.Event, e.Kind);
        Assert.Equal('E', e.Flag);
        Assert.Equal("alice", e.User);
        Assert.Equal(id, e.EntityId);
        f.Book.AutoReadOnlyDays = 10;
        Assert.Equal(2, seen.Count);
        Assert.Equal("option.changed", seen[1].Category);
        Assert.Contains("AutoReadOnlyDays: 0 -> 10", seen[1].Message);
    }

    [Fact]
    public void Tsv_sink_writes_one_row_per_split()
    {
        var dir = Directory.CreateTempSubdirectory("acct-journal-");
        try
        {
            var f = new Fx();
            var path = TsvJournalSink.LogFileName(Path.Combine(dir.FullName, "book.json"), f.Clock.Now);
            Assert.EndsWith("book.json.20260615120000.log", path);
            using (var sink = new TsvJournalSink(path))
            {
                f.Book.Journal.AttachSink(sink);
                f.Book.Transfer(Fx.D(6, 1), "tab\there", f.Bank, f.Food, 10);
                f.Book.Journal.RecordEvent("note", "hello");
                f.Book.Journal.DetachSink(sink);
                f.Book.Transfer(Fx.D(6, 2), "not logged", f.Bank, f.Food, 1);
            }
            var lines = File.ReadAllLines(path);
            Assert.Equal(TsvJournalSink.Header, lines[0]);
            Assert.Equal(2, lines.Count(l => l == "===== START"));
            Assert.Equal(2, lines.Count(l => l == "===== END"));
            var rows = lines.Where(l => l.StartsWith("C\t")).ToList();
            Assert.Equal(2, rows.Count);
            var cols = rows[0].Split('\t');
            Assert.Equal(TsvJournalSink.Header.Split('\t').Length, cols.Length);
            Assert.Equal("alice", cols[4]);
            Assert.Equal("2026-06-01", cols[6]);
            Assert.Equal("tab here", cols[10]);
            Assert.Contains(cols[15], new[] { "1000/100", "-1000/100" });
            Assert.Contains(lines, l => l.StartsWith("E\t") && l.Contains("note: hello"));
            Assert.DoesNotContain(lines, l => l.Contains("not logged"));
        }
        finally { dir.Delete(true); }
    }
}

public class PersistenceTests
{
    static PersistenceTests() => BookSerializer.RegisterModule<Widget>("test.widget");

    private static Fx RichBook(out Transaction voided, out Transaction multi, out Widget widget)
    {
        var f = new Fx();
        var b = f.Book;
        b.UseTradingAccounts = true;
        b.AutoReadOnlyDays = 400;
        b.SignReversal = SignReversalPolicy.IncomeExpense;
        b.Slots.Set("options/Business/Company Name", "Acme Ltd");
        b.SetCounterFormat("gncInvoice", "INV-%05d");
        b.NextCounter("gncInvoice");
        var acme = b.Commodities.Add("NYSE", "ACME", "Acme Corp", 10000);
        acme.Cusip = "US0000001"; acme.QuoteFlag = true; acme.QuoteSource = "alphavantage"; acme.UserSymbol = "ACM";
        b.Commodities.Currency("GBP").UserSymbol = "quid";
        var eurBank = b.CreateAccount("Euro Bank", AccountType.Bank, f.Eur, f.Assets, "1030", "Euros");
        var stock = b.CreateAccount("ACME", AccountType.Stock, acme, f.Assets);
        stock.SetNonStandardScu(1000);
        f.Bank.Notes = "main"; f.Bank.Color = "#00ff00"; f.Bank.LastNum = "1001"; f.Bank.TaxRelated = true;
        f.Cash.Hidden = true; f.Assets.Placeholder = true; f.Opening.IsOpeningBalance = true;
        f.Bank.Slots.Set("reconcile/last-date", Fx.D(5, 31));

        var open = b.Transfer(Fx.D(1, 1), "Opening", f.Opening, f.Bank, 10000);
        var t = b.NewTransaction(f.Usd, Fx.D(6, 1), "Groceries");
        t.Num = "1001"; t.Notes = "weekly"; t.DueDate = Fx.D(6, 30);
        t.AddSplit(f.Food, 42.50m, 42.50m, "veg", "Buy"); t.AddSplit(f.Bank, -42.50m);
        t.AddDocumentReference("file:///receipts/1.pdf");
        t.Slots.Set("import/id", "abc");
        t.Commit();
        t.FindSplit(f.Bank)!.SetReconcileState(ReconcileState.Reconciled, Fx.D(6, 5));
        t.FindSplit(f.Food)!.Slots.Set("tag", "x");
        b.CurrentUser = "bob";
        f.Clock.Advance(TimeSpan.FromHours(3));
        t.Approve();
        t.SetReadOnly("posted");

        multi = b.NewTransaction(f.Usd, Fx.D(6, 2), "Buy euros");
        multi.AddSplit(eurBank, 100, 120); multi.AddSplit(f.Bank, -120);
        multi.Commit();
        var buy = b.NewTransaction(f.Usd, Fx.D(6, 3), "Buy shares");
        var s = buy.AddSplit(stock, 10.5m, 525, action: "Buy"); s.LotId = Guid.NewGuid(); s.OnlineId = "FITID1";
        buy.AddSplit(f.Bank, -525);
        buy.Commit();
        voided = b.Transfer(Fx.D(6, 4), "Mistake", f.Bank, f.Food, 5);
        voided.Void("duplicate");
        open.Reverse(Fx.D(6, 6));
        BookCloser.Close(b, Fx.D(6, 10), "Closing", f.Equity, f.Equity);
        b.Prices.Add(f.Eur, f.Usd, Fx.D(6, 2), 1.2m, PriceSource.Quote, "last");
        b.Prices.Add(acme, f.Usd, Fx.D(6, 3), 50, PriceSource.UserPrice);
        widget = b.Collection<Widget>().Add(new Widget { Name = "Gear", UnitPrice = new Rational(1, 3), AccountId = f.Bank.Id, Due = Fx.D(7, 1), Tags = { "a", "b" } });
        widget.Slots.Set("k", 1);
        return f;
    }

    [Fact]
    public void Round_trip_preserves_everything()
    {
        var f = RichBook(out var voided, out var multi, out var widget);
        var json = BookSerializer.Serialize(f.Book);
        var loaded = BookSerializer.Deserialize(json, f.Clock);
        var b = f.Book;

        Assert.False(loaded.IsDirty);
        Assert.Equal(b.Id, loaded.Id);
        Assert.True(loaded.UseTradingAccounts);
        Assert.Equal(400, loaded.AutoReadOnlyDays);
        Assert.Equal(SignReversalPolicy.IncomeExpense, loaded.SignReversal);
        Assert.Equal("USD", loaded.DefaultCurrency.Mnemonic);
        Assert.Equal("Acme Ltd", loaded.Slots.GetString("options/Business/Company Name"));
        Assert.Equal(1, loaded.GetCounter("gncInvoice"));
        Assert.Equal("INV-00002", loaded.NextCounter("gncInvoice"));

        // commodities
        var acme = loaded.Commodities.Lookup("NYSE", "ACME")!;
        Assert.Equal(("Acme Corp", 10000, "US0000001", true, "alphavantage", "ACM"), (acme.FullName, acme.Fraction, acme.Cusip, acme.QuoteFlag, acme.QuoteSource, acme.UserSymbol));
        Assert.Equal(b.Commodities.Lookup("NYSE", "ACME")!.Id, acme.Id);
        Assert.Equal("quid", loaded.Commodities.Currency("GBP").UserSymbol);
        Assert.True(loaded.Commodities.Currency("EUR").QuoteFlag);        // re-derived from usage
        Assert.Equal(b.Commodities.Currency("EUR").UsageCount, loaded.Commodities.Currency("EUR").UsageCount);

        // accounts
        Assert.Equal(b.Accounts.Select(a => a.FullName).OrderBy(n => n), loaded.Accounts.Select(a => a.FullName).OrderBy(n => n));
        foreach (var a in b.Accounts)
        {
            var l = loaded.GetAccount(a.Id);
            Assert.Equal((a.Name, a.Type, a.Code, a.Description, a.Notes, a.Color, a.LastNum), (l.Name, l.Type, l.Code, l.Description, l.Notes, l.Color, l.LastNum));
            Assert.Equal((a.Placeholder, a.Hidden, a.IsOpeningBalance, a.TaxRelated, a.Scu, a.HasNonStandardScu), (l.Placeholder, l.Hidden, l.IsOpeningBalance, l.TaxRelated, l.Scu, l.HasNonStandardScu));
            Assert.Equal((a.EnteredBy, a.EnteredAt, a.ModifiedBy, a.ModifiedAt), (l.EnteredBy, l.EnteredAt, l.ModifiedBy, l.ModifiedAt));
            Assert.Equal(a.Commodity?.UniqueName, l.Commodity?.UniqueName);
            Assert.Equal(a.Parent!.Id, l.Parent!.Id);
            Assert.Equal(a.Balance, l.Balance);
            Assert.Equal(a.ReconciledBalance, l.ReconciledBalance);
            Assert.Equal(a.NoClosingBalance, l.NoClosingBalance);
            Assert.Equal(a.Balance.Denominator, l.Balance.Denominator);
        }
        var bank = loaded.GetAccount(f.Bank.Id);
        Assert.Equal(Fx.D(5, 31), bank.Slots.Get<DateOnly>("reconcile/last-date"));
        Assert.Equal(1000, loaded.FindAccountByFullName("Assets:ACME")!.Scu);

        // transactions
        Assert.Equal(b.Transactions.Select(t => t.Id), loaded.Transactions.Select(t => t.Id));
        foreach (var t in b.Transactions)
        {
            var l = loaded.FindTransaction(t.Id)!;
            Assert.Equal((t.Description, t.Num, t.Notes, t.PostedDate, t.DueDate, t.IsClosing), (l.Description, l.Num, l.Notes, l.PostedDate, l.DueDate, l.IsClosing));
            Assert.Equal((t.EnteredBy, t.EnteredAt, t.ModifiedBy, t.ModifiedAt, t.ApprovedBy, t.ApprovedAt), (l.EnteredBy, l.EnteredAt, l.ModifiedBy, l.ModifiedAt, l.ApprovedBy, l.ApprovedAt));
            Assert.Equal((t.ReadOnlyReason, t.VoidReason, t.VoidedAt, t.VoidedBy, t.VoidFormerNotes, t.ReversedBy, t.ReversalOf), (l.ReadOnlyReason, l.VoidReason, l.VoidedAt, l.VoidedBy, l.VoidFormerNotes, l.ReversedBy, l.ReversalOf));
            Assert.Equal(t.Currency.UniqueName, l.Currency.UniqueName);
            Assert.Equal(t.DocumentReferences, l.DocumentReferences);
            Assert.False(l.IsNew || l.IsEditing);
            Assert.Equal(t.IsBalanced, l.IsBalanced);
            Assert.Equal(t.Splits.Count, l.Splits.Count);
            for (int i = 0; i < t.Splits.Count; i++)
            {
                var s = t.Splits[i]; var ls = l.Splits[i];
                Assert.Equal((s.Id, s.Account?.Id, s.Memo, s.Action, s.ReconcileState, s.ReconciledDate), (ls.Id, ls.Account?.Id, ls.Memo, ls.Action, ls.ReconcileState, ls.ReconciledDate));
                Assert.Equal((s.Amount, s.Value, s.IsStockSplit, s.OnlineId, s.LotId, s.VoidFormerAmount, s.VoidFormerValue), (ls.Amount, ls.Value, ls.IsStockSplit, ls.OnlineId, ls.LotId, ls.VoidFormerAmount, ls.VoidFormerValue));
                Assert.Equal(s.Amount.Denominator, ls.Amount.Denominator);
            }
        }
        var groceries = loaded.Transactions.Single(t => t.Description == "Groceries");
        Assert.Equal("bob", groceries.ApprovedBy);
        Assert.Equal("abc", groceries.Slots.GetString("import/id"));
        Assert.Equal("x", groceries.FindSplit(loaded.GetAccount(f.Food.Id))!.Slots.GetString("tag"));
        Assert.True(loaded.FindTransaction(voided.Id)!.IsVoided);
        Assert.Equal(4, loaded.FindTransaction(multi.Id)!.Splits.Count);

        // prices
        Assert.Equal(2, loaded.Prices.All.Count());
        var price = loaded.Prices.LookupLatest(loaded.Commodities.Currency("EUR"), loaded.Commodities.Currency("USD"))!;
        Assert.Equal((Fx.R(1.2m), PriceSource.Quote, "last"), (price.Value, price.Source, price.Type));
        Assert.Equal(b.Prices.LookupLatest(f.Eur, f.Usd)!.Id, price.Id);
        Assert.Equal(b.Prices.LookupLatest(f.Eur, f.Usd)!.Time, price.Time);

        // journal
        Assert.Equal(b.Journal.Entries.Count, loaded.Journal.Entries.Count);
        Assert.Equal(b.Journal.Entries.Select(e => (e.Sequence, e.Kind, e.User, e.Timestamp, e.TransactionId, e.Category, e.Message, e.OverrodeReadOnly, e.Splits.Count)),
            loaded.Journal.Entries.Select(e => (e.Sequence, e.Kind, e.User, e.Timestamp, e.TransactionId, e.Category, e.Message, e.OverrodeReadOnly, e.Splits.Count)));
        var lastSplitImage = loaded.Journal.Entries.Last(e => e.Splits.Count > 0).Splits[0];
        var originalImage = b.Journal.Entries.Last(e => e.Splits.Count > 0).Splits[0];
        Assert.Equal((originalImage.SplitId, originalImage.AccountId, originalImage.Amount, originalImage.State), (lastSplitImage.SplitId, lastSplitImage.AccountId, lastSplitImage.Amount, lastSplitImage.State));

        // module collection
        var lw = loaded.Collection<Widget>().Single();
        Assert.Equal((widget.Id, "Gear", new Rational(1, 3), f.Bank.Id, (DateOnly?)Fx.D(7, 1)), (lw.Id, lw.Name, lw.UnitPrice, lw.AccountId, lw.Due));
        Assert.Equal(new[] { "a", "b" }, lw.Tags);
        Assert.Equal((widget.EnteredBy, widget.EnteredAt, widget.ModifiedBy, widget.ModifiedAt), (lw.EnteredBy, lw.EnteredAt, lw.ModifiedBy, lw.ModifiedAt));
        Assert.Equal(1, lw.Slots.Get<int>("k"));
        Assert.Same(loaded.GetAccount(f.Bank.Id), lw.Account);              // IBookLoadAware hook ran

        // a second round trip is byte-stable
        var again = BookSerializer.Deserialize(json, f.Clock);
        again.CurrentUser = b.CurrentUser;
        Assert.Equal(json, BookSerializer.Serialize(again));
        Assert.Empty(Scrubber.Run(loaded).Findings.Where(x => x.Severity != ScrubSeverity.Info));

        // loading does not touch attribution, journal or events
        Assert.Equal(b.Journal.Entries.Count, loaded.Journal.Entries.Count);
    }

    [Fact]
    public void File_contains_format_marker_and_is_plain_json()
    {
        var f = new Fx();
        f.Book.Transfer(Fx.D(6, 1), "x", f.Bank, f.Food, 10);
        using var doc = JsonDocument.Parse(BookSerializer.Serialize(f.Book));
        Assert.Equal(BookSerializer.FormatName, doc.RootElement.GetProperty("format").GetString());
        Assert.Equal(BookSerializer.FormatVersion, doc.RootElement.GetProperty("formatVersion").GetInt32());
        var split = doc.RootElement.GetProperty("transactions")[0].GetProperty("splits")[0];
        Assert.Equal("1000/100", split.GetProperty("value").GetString());
        Assert.Equal("n", split.GetProperty("state").GetString());
        Assert.Equal("CURRENCY::USD", doc.RootElement.GetProperty("transactions")[0].GetProperty("currency").GetString());
        Assert.Equal(0, doc.RootElement.GetProperty("commodities").GetArrayLength());   // pristine ISO currencies are not stored
    }

    [Fact]
    public void Unknown_module_data_is_preserved_and_unregistered_types_refused()
    {
        var f = RichBook(out _, out _, out _);
        var json = BookSerializer.Serialize(f.Book).Replace("\"test.widget\"", "\"future.gadget\"");
        var loaded = BookSerializer.Deserialize(json, f.Clock);
        Assert.Empty(loaded.Collection<Widget>());
        var resaved = BookSerializer.Serialize(loaded);
        Assert.Contains("\"future.gadget\"", resaved);
        Assert.Contains("\"Gear\"", resaved);

        loaded.Collection<UnregisteredThing>();                      // empty unregistered collection is fine
        BookSerializer.Serialize(loaded);
        loaded.Collection<UnregisteredThing>().Add(new UnregisteredThing());
        var ex = Fx.Throws(ErrorCode.InvalidState, () => BookSerializer.Serialize(loaded));
        Assert.Contains(nameof(UnregisteredThing), ex.Message);
    }

    [Fact]
    public void Rejects_newer_versions_unknown_features_and_garbage()
    {
        var f = new Fx();
        var json = BookSerializer.Serialize(f.Book);
        Fx.Throws(ErrorCode.TooNew, () => BookSerializer.Deserialize(json.Replace("\"formatVersion\": 1", "\"formatVersion\": 99")));
        Fx.Throws(ErrorCode.DataCorrupt, () => BookSerializer.Deserialize("{ not json"));
        Fx.Throws(ErrorCode.DataCorrupt, () => BookSerializer.Deserialize("{\"format\":\"something else\",\"formatVersion\":1}"));

        f.Book.SetFeature("Quantum Ledger", "needs v9");
        var featured = BookSerializer.Serialize(f.Book);
        var ex = Fx.Throws(ErrorCode.TooNew, () => BookSerializer.Deserialize(featured));
        Assert.Contains("Quantum Ledger", ex.Message);
        BookSerializer.RegisterFeature("Quantum Ledger");
        Assert.True(BookSerializer.Deserialize(featured).HasFeature("Quantum Ledger"));

        f.Book.UseSplitActionForNum = true;                           // sets a known feature
        var reloaded = BookSerializer.Deserialize(BookSerializer.Serialize(f.Book));
        Assert.True(reloaded.UseSplitActionForNum && reloaded.HasFeature(Book.Features.NumberFieldSource));
    }

    [Fact]
    public void Orphaned_split_in_file_is_loaded_and_repaired_by_scrub()
    {
        var f = new Fx();
        var t = f.Book.Transfer(Fx.D(6, 1), "x", f.Bank, f.Food, 10);
        var json = BookSerializer.Serialize(f.Book);
        // make the bank split point at an account that does not exist
        json = json.Replace($"\"accountId\": \"{f.Bank.Id}\"", $"\"accountId\": \"{Guid.NewGuid()}\"");
        var loaded = BookSerializer.Deserialize(json, f.Clock);
        var lt = loaded.FindTransaction(t.Id)!;
        Assert.Contains(lt.Splits, s => s.Account is null);
        var dry = Scrubber.Run(loaded);
        Assert.Contains(dry.Findings, x => x.Kind == ScrubFindingKind.OrphanSplit);
        Scrubber.Run(loaded, dryRun: false);
        Assert.All(lt.Splits, s => Assert.NotNull(s.Account));
        Assert.Equal(Fx.R(-10), loaded.FindAccountByFullName("Orphan-USD")!.Balance);
        Assert.True(loaded.IsDirty);
    }

    [Fact]
    public void Save_is_atomic_and_load_round_trips_from_disk()
    {
        var dir = Directory.CreateTempSubdirectory("acct-save-");
        try
        {
            var f = new Fx();
            f.Book.Transfer(Fx.D(6, 1), "x", f.Bank, f.Food, 10);
            var path = Path.Combine(dir.FullName, "book.json");
            Assert.True(f.Book.IsDirty);
            BookSerializer.Save(f.Book, path);
            Assert.False(f.Book.IsDirty);
            Assert.Null(f.Book.DirtySince);
            Assert.Equal(new[] { path }, Directory.GetFiles(dir.FullName));            // no temp file left behind
            var loaded = BookSerializer.Load(path, f.Clock);
            Assert.Equal(Fx.R(10), loaded.GetAccount(f.Food.Id).Balance);
            Fx.Throws(ErrorCode.NotFound, () => BookSerializer.Load(Path.Combine(dir.FullName, "missing.json")));
            File.WriteAllText(Path.Combine(dir.FullName, "empty.json"), "");
            Fx.Throws(ErrorCode.DataCorrupt, () => BookSerializer.Load(Path.Combine(dir.FullName, "empty.json")));
            Fx.Throws(ErrorCode.Io, () => BookSerializer.Save(f.Book, Path.Combine(dir.FullName, "no-such-dir", "book.json")));
        }
        finally { dir.Delete(true); }
    }
}

public class BookSessionTests
{
    private static BookSessionOptions Opt(ManualClock clock, RetentionPolicy retention = RetentionPolicy.All, int days = 30) =>
        new() { Clock = clock, Retention = retention, RetentionDays = days };

    [Fact]
    public void Create_lock_save_backup_and_reopen()
    {
        var dir = Directory.CreateTempSubdirectory("acct-session-");
        try
        {
            var clock = new ManualClock(2026, 6, 15);
            var path = Path.Combine(dir.FullName, "books.json");
            Fx.Throws(ErrorCode.NotFound, () => BookSession.Open(path, SessionOpenMode.Normal, Opt(clock)));

            Guid bankId;
            using (var session = BookSession.Open(path, SessionOpenMode.Create, Opt(clock)))
            {
                Assert.True(File.Exists(path));
                Assert.True(File.Exists(session.LockPath));
                Assert.EndsWith("books.json.LCK", session.LockPath);
                Assert.False(session.IsReadOnly);
                Assert.Null(session.Save());                                   // clean: nothing to do

                // a second writer is refused; a read-only reader is fine and never touches the lock
                Fx.Throws(ErrorCode.Locked, () => BookSession.Open(path, SessionOpenMode.Normal, Opt(clock)));
                Fx.Throws(ErrorCode.Duplicate, () => BookSession.Open(path, SessionOpenMode.Create, Opt(clock)));
                using (var reader = BookSession.Open(path, SessionOpenMode.ReadOnly, Opt(clock)))
                {
                    Assert.True(reader.IsReadOnly && reader.Book.IsReadOnly);
                    Fx.Throws(ErrorCode.ReadOnly, () => reader.Save(force: true));
                    Fx.Throws(ErrorCode.ReadOnly, () => reader.Book.CreateAccount("X", AccountType.Asset));
                }
                Assert.True(File.Exists(session.LockPath));

                var book = session.Book;
                book.CurrentUser = "alice";
                var bank = book.CreateAccount("Bank", AccountType.Bank);
                bankId = bank.Id;
                var income = book.CreateAccount("Income", AccountType.Income);
                book.Transfer(new DateOnly(2026, 6, 1), "pay", income, bank, 100);
                clock.Advance(TimeSpan.FromMinutes(1));
                var backup = session.Save();
                Assert.NotNull(backup);
                Assert.EndsWith("books.json.20260615120100.bak", backup);
                Assert.True(File.Exists(backup));
                Assert.False(book.IsDirty);
                Assert.DoesNotContain("pay", File.ReadAllText(backup!));       // the backup is the previous version
                Assert.Contains("pay", File.ReadAllText(path));
                Assert.Equal(new[] { backup }, session.GetBackupsAndLogs());
            }
            Assert.False(File.Exists(BookSession.LockPathFor(path)));           // released on dispose

            using (var again = BookSession.Open(path, SessionOpenMode.Normal, Opt(clock)))
            {
                Assert.Equal(new Rational(100), again.Book.GetAccount(bankId).Balance);
                Assert.False(again.Book.IsDirty);
            }
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Stale_lock_blocks_until_broken()
    {
        var dir = Directory.CreateTempSubdirectory("acct-lock-");
        try
        {
            var clock = new ManualClock(2026, 6, 15);
            var path = Path.Combine(dir.FullName, "books.json");
            BookSession.Open(path, SessionOpenMode.Create, Opt(clock)).Dispose();
            File.WriteAllText(BookSession.LockPathFor(path), "otherhost\n4242\nmallory\n");   // left behind by a crash
            var ex = Fx.Throws(ErrorCode.Locked, () => BookSession.Open(path, SessionOpenMode.Normal, Opt(clock)));
            Assert.Contains("otherhost", ex.Message);
            using (var s = BookSession.Open(path, SessionOpenMode.BreakLock, Opt(clock)))
                Assert.Contains(Environment.MachineName, File.ReadAllText(s.LockPath));
            Assert.False(File.Exists(BookSession.LockPathFor(path)));

            // overwrite mode replaces an existing file with a fresh book
            using (var s = BookSession.Open(path, SessionOpenMode.Normal, Opt(clock))) { s.Book.CreateAccount("A", AccountType.Asset); s.Save(); }
            using (var s = BookSession.Open(path, SessionOpenMode.Overwrite, Opt(clock))) Assert.Empty(s.Book.Accounts);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Retention_removes_only_generated_old_backups()
    {
        var dir = Directory.CreateTempSubdirectory("acct-retention-");
        try
        {
            var clock = new ManualClock(2026, 6, 15);
            var path = Path.Combine(dir.FullName, "books.json");
            var userFile = path + ".old.bak";
            using (var s = BookSession.Open(path, SessionOpenMode.Create, Opt(clock, RetentionPolicy.Days, 30)))
            {
                File.WriteAllText(userFile, "mine");
                s.Book.CreateAccount("A", AccountType.Asset);
                var first = s.Save()!;                                   // backup stamped 2026-06-15
                clock.Advance(TimeSpan.FromDays(10));
                s.Book.CreateAccount("B", AccountType.Asset);
                var second = s.Save()!;                                  // 2026-06-25
                Assert.Equal(new[] { first, second }, s.GetBackupsAndLogs());
                clock.Advance(TimeSpan.FromDays(25));                    // 2026-07-20: first is 35 days old
                s.Book.CreateAccount("C", AccountType.Asset);
                var third = s.Save()!;
                Assert.Equal(new[] { second, third }, s.GetBackupsAndLogs());
                Assert.True(File.Exists(userFile));                      // never touches files it did not generate
            }
            using (var s = BookSession.Open(path, SessionOpenMode.Normal, Opt(clock, RetentionPolicy.Days, 0)))
            {
                clock.Advance(TimeSpan.FromDays(400));
                s.Book.CreateAccount("D", AccountType.Asset);
                s.Save();
                Assert.Equal(3, s.GetBackupsAndLogs().Count);            // 0 days = keep forever
            }
            using (var s = BookSession.Open(path, SessionOpenMode.Normal, Opt(clock, RetentionPolicy.None)))
            {
                s.Book.CreateAccount("E", AccountType.Asset);
                s.Save();
                Assert.Empty(s.GetBackupsAndLogs());
                Assert.True(File.Exists(userFile));
            }
            using (var s = BookSession.Open(path, SessionOpenMode.Normal, new BookSessionOptions { Clock = clock, CreateBackups = false }))
            {
                s.Book.CreateAccount("F", AccountType.Asset);
                Assert.Null(s.Save());
                Assert.Equal(6, BookSerializer.Load(path).Accounts.Count());
            }
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Save_as_moves_the_lock_and_journal_log_is_written()
    {
        var dir = Directory.CreateTempSubdirectory("acct-saveas-");
        try
        {
            var clock = new ManualClock(2026, 6, 15);
            var path = Path.Combine(dir.FullName, "a.json");
            var other = Path.Combine(dir.FullName, "b.json");
            string logPath;
            using (var s = BookSession.Open(path, SessionOpenMode.Create, new BookSessionOptions { Clock = clock, WriteJournalLog = true }))
            {
                var bank = s.Book.CreateAccount("Bank", AccountType.Bank);
                var inc = s.Book.CreateAccount("Income", AccountType.Income);
                s.Book.Transfer(new DateOnly(2026, 6, 1), "pay", inc, bank, 100);
                logPath = s.GetBackupsAndLogs().Single(x => x.EndsWith(".log"));
                s.SaveAs(other);
                Assert.Equal(other, s.FilePath);
                Assert.True(File.Exists(other) && File.Exists(BookSession.LockPathFor(other)));
                Assert.False(File.Exists(BookSession.LockPathFor(path)));
                File.WriteAllText(path, "{}");
                Fx.Throws(ErrorCode.Duplicate, () => s.SaveAs(path));
                Assert.Equal(other, s.FilePath);
                s.SaveAs(path, overwrite: true);
                Assert.Equal(path, s.FilePath);
            }
            Assert.Contains("pay", File.ReadAllText(logPath));
            Assert.StartsWith(TsvJournalSink.Header, File.ReadAllText(logPath));
            Assert.Equal(new Rational(100), BookSerializer.Load(path).FindAccountByFullName("Bank")!.Balance);
        }
        finally { dir.Delete(true); }
    }
}
