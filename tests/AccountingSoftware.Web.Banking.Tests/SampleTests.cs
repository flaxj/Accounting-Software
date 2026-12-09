using AccountingSoftware.Web.Banking;
using AccountingSoftware.Web.Banking.Pages;

namespace AccountingSoftware.Web.Banking.Tests;

/// <summary>Sample of an interactive test (see docs/ui/TESTING.md): replace it with the real tests of the area.</summary>
public class SampleTests : UiTestContext
{
    public SampleTests() : base(typeof(AreaNav).Assembly) { }

    [Fact]
    public void Landing_page_shows_the_demo_company_and_its_button_opens_the_reconcile_list()
    {
        LoadDemoCompany(user: "controller");

        RenderPage<Pages.Index>();

        AssertNoErrors();
        AssertText("Accounts to reconcile");

        Click("Choose an account");                         // a link styled as a button: the router renders the next page

        AssertUrl(AreaNav.Reconcile);
        Page<ReconcileAccounts>();
        AssertNoErrors();
    }
}
