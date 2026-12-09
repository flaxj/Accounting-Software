using AccountingSoftware.Web.Shared.Tests.Pages;

namespace AccountingSoftware.Web.Shared.Tests;

/// <summary>
/// DataTable builds its header, cells and footer from the parameters of its Column children. They used to be read
/// before the children had received the parameters of the current render, so everything that depended on page
/// state appeared one render late (or never, when nothing else re-rendered the table).
/// </summary>
public class DataTableTests : UiTestContext
{
    public DataTableTests() : base(typeof(TablePage).Assembly) { }

    private IReadOnlyList<string> Footer => FindAll("tfoot td").Select(td => td.TextContent.Trim()).ToList();

    [Fact]
    public void A_changed_column_title_template_and_footer_show_in_the_same_render()
    {
        RenderPage<TablePage>();
        Assert.Equal(new[] { "", "Item", "Quantity in pieces", "Action" }, TableHeaders("Stock"));
        Assert.Equal(new[] { "", "Bolt", "3 pieces", "Take Bolt" }, TableRows("Stock")[0]);
        Assert.Contains("8 pieces in all", Footer);

        Click("Switch unit");

        AssertText("factor 1, boxes");
        Assert.Equal(new[] { "", "Item", "Quantity in boxes", "Action" }, TableHeaders("Stock"));
        Assert.Equal(new[] { "", "Bolt", "3 boxes", "Take Bolt" }, TableRows("Stock")[0]);
        Assert.Equal(new[] { "", "Nut", "5 boxes", "Take Nut" }, TableRows("Stock")[1]);
        Assert.Contains("8 boxes in all", Footer);

        Click("More");
        Click("More");

        Assert.Equal(new[] { "", "Bolt", "9 boxes", "Take Bolt" }, TableRows("Stock")[0]);
        Assert.Contains("24 boxes in all", Footer);
        AssertNoErrorPanel();
    }

    [Fact]
    public void A_control_in_a_cell_that_depends_on_the_selection_is_enabled_as_soon_as_a_row_is_selected()
    {
        RenderPage<TablePage>();
        Assert.False(IsEnabled("Take Bolt"));

        Check("Select row", true, nth: 1);

        Assert.True(IsEnabled("Take Bolt"));
        Assert.True(IsEnabled("Take Nut"));
        Click("Take Nut");
        Assert.Equal("Nut", Find("#taken").TextContent);

        Check("Select row", false, nth: 1);
        Assert.False(IsEnabled("Take Nut"));
        AssertNoErrorPanel();
    }

    [Fact]
    public void Sorting_selection_and_the_table_s_own_state_still_work()
    {
        RenderPage<TablePage>();

        Click("Quantity in pieces");                     // ascending
        Click("Quantity in pieces");                     // descending
        Assert.Equal(new[] { "Nut", "Bolt" }, TableRows("Stock").Select(r => r[1]));
        Assert.Equal("descending", Find("th[aria-sort]").GetAttribute("aria-sort"));

        Check("Select all rows on this page");
        Assert.Equal(2, FindAll("tbody tr.selected").Count);
        Assert.True(IsEnabled("Take Bolt"));

        Click("Switch unit");                            // a parameter change keeps sort order and selection
        Assert.Equal(new[] { "Nut", "Bolt" }, TableRows("Stock").Select(r => r[1]));
        Assert.Equal(2, FindAll("tbody tr.selected").Count);
        Assert.Equal("5 boxes", TableRows("Stock")[0][2]);
        AssertNoErrorPanel();
    }
}
