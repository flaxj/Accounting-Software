using AccountingSoftware.Web.Shared.Tests.Pages;

namespace AccountingSoftware.Web.Shared.Tests;

/// <summary>Rules the host enforces for every book it opens, whichever page or module makes the call.</summary>
public class BookHostRuleTests : UiTestContext
{
    public BookHostRuleTests() : base(typeof(FieldsPage).Assembly) { }

    private Guid Enter(string user) => Host.Execute(user, book =>
    {
        var today = book.Clock.Today();
        var checking = book.FindAccountByFullName("Assets:Current Assets:Checking Account")!;
        var supplies = book.FindAccountByFullName("Expenses:Office Supplies")!;
        return book.Post(today, "Four-eyes test", (supplies, 10), (checking, -10)).Id;
    });

    private string? ApprovedBy(Guid id) => Read(b => b.FindTransaction(id)!.ApprovedBy);

    [Fact]
    public void Nobody_approves_a_transaction_they_entered_themselves()
    {
        LoadDemoCompany();
        var id = Enter("manager");

        var ex = Assert.Throws<AccountingException>(() => Host.Execute("manager", b => b.FindTransaction(id)!.Approve()));
        Assert.Equal(ErrorCode.Vetoed, ex.Code);
        Assert.Contains(BookHost.SelfApprovalMessage("manager"), ex.Message);
        Assert.Null(ApprovedBy(id));

        // not under another name either, and not for an administrator's own entry
        Assert.Throws<AccountingException>(() => Host.Execute("manager", b => b.FindTransaction(id)!.Approve("controller")));
        Assert.Throws<AccountingException>(() => Host.Execute("controller", b => b.FindTransaction(id)!.Approve("manager")));
        var own = Enter("admin");
        Assert.Throws<AccountingException>(() => Host.Execute("admin", b => b.FindTransaction(own)!.Approve()));
        Assert.Null(ApprovedBy(id));

        Host.Execute("controller", b => b.FindTransaction(id)!.Approve());
        Assert.Equal("controller", ApprovedBy(id));
        Host.Execute("manager", b => b.FindTransaction(own)!.Approve());
        Assert.Equal("manager", ApprovedBy(own));
    }

    [Fact]
    public void The_rule_follows_the_book_through_save_close_reopen_and_new_books()
    {
        LoadDemoCompany();
        var id = Enter("clerk");
        Host.Save("admin");
        string name = Host.BookName;
        Host.Close();
        Host.Open(name);

        Assert.Throws<AccountingException>(() => Host.Execute("clerk", b => b.FindTransaction(id)!.Approve()));

        NewBook("four-eyes", "USD", "business");
        var fresh = Host.Execute("clerk", b => b.Post(b.Clock.Today(), "Entry",
            (b.Accounts.First(a => a.Type == AccountType.Expense && !a.Placeholder), 5), (b.Accounts.First(a => a.Type == AccountType.Bank && !a.Placeholder), -5)).Id);
        Assert.Throws<AccountingException>(() => Host.Execute("clerk", b => b.FindTransaction(fresh)!.Approve()));
        Host.Execute("manager", b => b.FindTransaction(fresh)!.Approve());
        Assert.Equal("manager", ApprovedBy(fresh));
    }

    [Fact]
    public void The_seeded_self_approved_payment_of_the_demo_company_is_still_there_for_the_audit_to_find()
    {
        LoadDemoCompany();
        var (enteredBy, approvedBy) = Read(b =>
        {
            var t = b.FindTransaction(DemoData.DefectsOf(b)["selfApproved"])!;
            return (t.EnteredBy, t.ApprovedBy);
        });
        Assert.Equal("clerk", enteredBy);
        Assert.Equal("clerk", approvedBy);
    }
}
