using AccountingSoftware.Core;
using Xunit;

namespace AccountingSoftware.Core.Tests;

/// <summary>Keeps the code examples of docs/ARCHITECTURE.md compiling and true.</summary>
public class ArchitectureExamplesTests
{
    public sealed class Vendor : ModuleEntity
    {
        public string Name { get; set; } = "";
    }

    [Fact]
    public void Examples_from_the_architecture_document_work()
    {
        BookSerializer.RegisterModule<Vendor>("docs.vendor");

        var clock = new ManualClock(2026, 6, 15);
        var book = new Book(clock, "USD") { CurrentUser = "alice" };

        // accounts
        var assets = book.CreateAccount("Assets", AccountType.Asset);
        var bank = book.CreateAccount("Bank", AccountType.Bank, parent: assets, code: "1010");
        var expenses = book.CreateAccount("Expenses", AccountType.Expense);
        var food = book.CreateAccount("Food", AccountType.Expense, parent: expenses);

        // events
        var seen = new List<string>();
        book.TransactionCommitted += (_, e) => seen.Add($"{e.Kind} {e.Transaction.Description} by {e.User}");
        book.EntityChanged += (_, e) => seen.Add($"entity {e.Kind}");

        // post
        var quick = book.Post(new DateOnly(2026, 6, 1), "Groceries", (food, 45), (bank, -45));
        var txn = book.NewTransaction(book.DefaultCurrency, new DateOnly(2026, 6, 2), "Lunch");
        txn.Num = "101";
        txn.AddSplit(food, new Rational(1250, 100), "sandwich");
        txn.AddSplit(bank, new Rational(-1250, 100));
        txn.AddDocumentReference("receipts/2026-06-02.pdf");
        txn.Commit();
        Assert.True(txn.IsBalanced);
        Assert.Equal("alice", txn.EnteredBy);

        // edit
        txn.Edit(t => t.Description = "Team lunch");
        book.CurrentUser = "bob";
        txn.Approve();
        Assert.Equal("bob", txn.ApprovedBy);

        // balances
        Assert.Equal(new Rational(-5750, 100), bank.Balance);
        Assert.Equal(new Rational(-45), bank.GetBalanceAsOf(new DateOnly(2026, 6, 1)));
        Assert.Equal(new Rational(5750, 100), expenses.GetBalance(new BalanceQuery { IncludeDescendants = true }));
        Assert.Equal(new Rational(1250, 100), food.GetBalanceChange(new DateOnly(2026, 6, 2), new DateOnly(2026, 6, 30)));

        // query
        var hits = book.Query().InAccount(expenses, includeDescendants: true)
            .PostedBetween(new DateOnly(2026, 6, 1), new DateOnly(2026, 6, 30))
            .DescriptionContains("lunch").Run(book);
        Assert.Single(hits);

        // module entities
        var vendors = book.Collection<Vendor>();
        var v = vendors.Add(new Vendor { Name = "Acme" });
        v.Name = "Acme Ltd";
        vendors.Update(v);
        Assert.Equal("bob", v.EnteredBy);

        // journal
        book.Journal.RecordEvent("docs", "example ran", v.Id);
        Assert.Contains(book.Journal.ForTransaction(txn.Id), e => e.Kind == JournalKind.Commit);
        Assert.Contains(book.Journal.Entries, e => e.Kind == JournalKind.Event && e.Category == "docs");
        Assert.NotEmpty(seen);

        // errors
        var ex = Assert.Throws<AccountingException>(() => txn.Description = "not editing");
        Assert.Equal(ErrorCode.NotEditing, ex.Code);

        // persistence
        var json = BookSerializer.Serialize(book);
        var loaded = BookSerializer.Deserialize(json, clock);
        Assert.Equal("Acme Ltd", loaded.Collection<Vendor>().Get(v.Id).Name);
        Assert.Equal(bank.Balance, loaded.FindAccountByFullName("Assets:Bank")!.Balance);

        var dir = Path.Combine(Path.GetTempPath(), "acct-docs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "books.json");
            using (var session = BookSession.Open(path, SessionOpenMode.Create, new BookSessionOptions { Clock = clock }))
            {
                session.Book.CurrentUser = "alice";
                session.Book.CreateAccount("Assets", AccountType.Asset);
                session.Save();
                Assert.True(File.Exists(session.LockPath));
            }
            using var again = BookSession.Open(path, SessionOpenMode.Normal, new BookSessionOptions { Clock = clock });
            Assert.NotNull(again.Book.FindAccountByFullName("Assets"));
        }
        finally { Directory.Delete(dir, true); }

        // scrub
        var report = Scrubber.Run(book, dryRun: true);
        Assert.True(report.DryRun);
    }
}
