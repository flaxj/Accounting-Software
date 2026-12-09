using AccountingSoftware.Core;
using AccountingSoftware.Web.Shared.Services;

namespace AccountingSoftware.Web.Tests;

public sealed class BookHostTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "acct-web-tests-" + Guid.NewGuid().ToString("N"));

    private BookHost NewHost() => new(new BookHostOptions { DataDirectory = _dir, ReopenLastBook = false });

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public void New_save_open_round_trip()
    {
        Guid txnId;
        using (var host = NewHost())
        {
            Assert.False(host.IsOpen);
            int notifications = 0;
            host.Changed += () => notifications++;

            host.NewBook(new NewBookRequest { Name = "Round Trip", Currency = "EUR", TemplateIds = new[] { "business" }, CompanyName = "Trip Ltd" }, "admin");
            Assert.True(host.IsOpen);
            Assert.True(notifications > 0);
            Assert.True(File.Exists(host.FilePath));
            Assert.Equal("EUR", host.Read(b => b.DefaultCurrency.Mnemonic));
            Assert.True(host.Read(b => b.Accounts.Count()) > 20);
            Assert.Equal(7, host.Users.Count);

            txnId = host.Execute("clerk", book =>
            {
                var t = book.NewTransaction(book.DefaultCurrency, new DateOnly(2026, 3, 2), "Office chairs");
                t.AddSplit(book.FindAccountByFullName("Expenses:Office Supplies")!, 240);
                t.AddSplit(book.FindAccountByFullName("Assets:Current Assets:Checking Account")!, -240);
                t.Commit();
                return t.Id;
            });
            Assert.True(host.IsDirty);
            host.Save("clerk");
            Assert.False(host.IsDirty);
            Assert.Contains(host.ListBooks(), b => b.IsOpen && b.Name == host.BookName);
            host.Close();
            Assert.False(host.IsOpen);
        }

        using (var host = NewHost())
        {
            var listed = Assert.Single(host.ListBooks());
            Assert.False(listed.IsLocked);
            host.Open(listed.FileName);
            var (description, enteredBy, balance) = host.Read(b =>
            {
                var t = b.FindTransaction(txnId)!;
                return (t.Description, t.EnteredBy, b.FindAccountByFullName("Expenses:Office Supplies")!.Balance);
            });
            Assert.Equal("Office chairs", description);
            Assert.Equal("clerk", enteredBy);
            Assert.Equal((Rational)240, balance);
            Assert.Equal("Trip Ltd", host.Read(b => AccountingSoftware.Business.BusinessService.For(b).Options.CompanyName));
        }
    }

    [Fact]
    public void Mutations_are_attributed_to_the_given_user()
    {
        using var host = NewHost();
        host.NewBook(new NewBookRequest { Name = "attribution", TemplateIds = new[] { "checkbook" } }, "admin");
        var session = new UserSession(host);
        session.Initialize("clerk");
        Assert.Equal("clerk", session.Name);
        Assert.Equal(UserRole.Bookkeeper, session.Role);

        var txn = session.Execute(book =>
        {
            Assert.Equal("clerk", book.CurrentUser);
            var accounts = book.Accounts.Where(a => !a.Placeholder).Take(2).ToList();
            var t = book.NewTransaction(book.DefaultCurrency, new DateOnly(2026, 1, 15), "Attributed");
            t.AddSplit(accounts[0], 50);
            t.AddSplit(accounts[1], -50);
            t.Commit();
            return t;
        });
        Assert.Equal("clerk", txn.EnteredBy);

        Assert.True(session.SwitchTo("manager"));
        session.Execute(_ => txn.Approve());
        Assert.Equal("manager", host.Read(_ => txn.ApprovedBy));
        Assert.False(session.SwitchTo("nobody"));
        Assert.Equal("manager", session.Name);

        // engine errors surface as AccountingException with a friendly message, not as a crash
        var ex = Assert.Throws<AccountingException>(() => host.Execute("clerk", book =>
        {
            book.CreateAccount("", AccountType.Bank, null, book.Root);          // a name is required
        }));
        Assert.False(string.IsNullOrWhiteSpace(Errors.Friendly(ex)));
    }

    [Fact]
    public void Save_as_keeps_working_on_the_copy_and_a_second_host_sees_the_lock()
    {
        using var host = NewHost();
        host.NewBook(new NewBookRequest { Name = "original" }, "admin");
        host.SaveAs("copy", "admin");
        Assert.Equal("copy", host.BookName);
        Assert.Equal(2, host.ListBooks().Count);

        using var other = NewHost();
        var ex = Assert.Throws<AccountingException>(() => other.Open("copy"));
        Assert.Equal(ErrorCode.Locked, ex.Code);
        Assert.Contains("read-only", ex.Message);
        other.Open("copy", BookOpenMode.ReadOnly);
        Assert.True(other.IsReadOnly);
        Assert.Throws<AccountingException>(() => other.Save("admin"));
    }

    [Fact]
    public void Demo_company_loads_through_the_host_and_reopens()
    {
        using (var host = NewHost())
        {
            host.LoadDemoCompany(fiscalYear: 2025);
            Assert.Equal(BookHost.DemoFileName, host.BookName);
            Assert.False(host.IsDirty);
            Assert.True(host.Read(DemoData.IsDemo));
            Assert.Equal(7, host.Users.Count);
            // new entries are stamped with the real clock, not the demo's
            Assert.True(host.Read(b => b.Clock.Today()) >= new DateOnly(2026, 1, 1));
        }
        using (var host = NewHost())
        {
            host.Open(BookHost.DemoFileName);
            Assert.Equal(2025, host.Read(DemoData.FiscalYearOf));
            Assert.True(host.Read(b => Scrubber.Run(b).IsClean));
        }
    }
}
