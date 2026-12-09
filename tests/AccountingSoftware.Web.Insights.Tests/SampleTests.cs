using AccountingSoftware.Web.Insights;
using AccountingSoftware.Web.Insights.Pages.Reports;

namespace AccountingSoftware.Web.Insights.Tests;

/// <summary>Sample of an interactive test (see docs/ui/TESTING.md): replace it with the real tests of the area.</summary>
public class SampleTests : UiTestContext
{
    public SampleTests() : base(typeof(AreaNav).Assembly) { }

    [Fact]
    public void Landing_page_shows_the_demo_company_and_its_link_opens_the_balance_sheet()
    {
        LoadDemoCompany(user: "manager");

        RenderPage<Pages.Index>();

        AssertNoErrors();
        AssertText("Reports available");

        Click("Balance sheet");

        AssertUrl("/insights/reports/balance-sheet");
        Page<BalanceSheet>();
        AssertNoErrors();
    }
}
