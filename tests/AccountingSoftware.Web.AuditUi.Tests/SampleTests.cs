using AccountingSoftware.Web.AuditUi;

namespace AccountingSoftware.Web.AuditUi.Tests;

/// <summary>Sample of an interactive test (see docs/ui/TESTING.md): replace it with the real tests of the area.</summary>
public class SampleTests : UiTestContext
{
    public SampleTests() : base(typeof(AreaNav).Assembly) { }

    [Fact]
    public void Landing_page_shows_the_demo_company_and_validates_the_new_engagement_form()
    {
        LoadDemoCompany(user: "partner");

        RenderPage<Pages.Engagements>();

        AssertNoErrors();
        AssertText("No audit engagement yet");

        Click("New engagement", nth: 0);                    // the header button; the empty state has a second one

        AssertDialog("New audit engagement");
        Assert.Equal("Harbor Lane Consulting Ltd", ValueOf("Client (audited entity)"));

        Fill("Client (audited entity)", "");
        Click("Create engagement");                         // type="submit" form="eng-new": submits the form

        Assert.Equal("Enter the client's name.", FieldError("Client (audited entity)"));
        AssertDialog("New audit engagement");
        AssertNoErrorPanel();
    }

    [Fact]
    public void A_bookkeeper_cannot_create_an_engagement()
    {
        LoadDemoCompany(user: "clerk");

        RenderPage<Pages.Engagements>();

        Assert.False(IsEnabled("New engagement", nth: 0));
        AssertText("Only auditors, audit reviewers and administrators can create an engagement");
    }
}
