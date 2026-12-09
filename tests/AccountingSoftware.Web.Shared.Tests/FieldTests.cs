using AccountingSoftware.Web.Shared.Tests.Pages;

namespace AccountingSoftware.Web.Shared.Tests;

/// <summary>DateInput with a range, and AccountPicker filtering.</summary>
public class FieldTests : UiTestContext
{
    private const string Checking = "Assets:Current Assets:Checking Account";

    public FieldTests() : base(typeof(FieldsPage).Assembly) { }

    [Fact]
    public void A_date_outside_the_range_is_refused_with_a_message_instead_of_being_dropped_silently()
    {
        RenderPage<FieldsPage>();

        Fill("Delivery date", "2026-03-20");
        Assert.Equal("2026-03-20", Find("#date").TextContent);
        Assert.Null(FieldError("Delivery date"));

        Fill("Delivery date", "2026-04-02");                         // after Max

        Assert.Equal("2026-03-20", Find("#date").TextContent);       // the bound value stays ...
        Assert.Equal("Choose a date from 2026-03-01 to 2026-03-31.", FieldError("Delivery date"));   // ... and the user is told why
        Assert.Equal("true", Field("Delivery date").GetAttribute("aria-invalid"));
        Assert.Null(FieldError("Open date"));

        Fill("Delivery date", "2026-02-27");                         // before Min
        Assert.Equal("2026-03-20", Find("#date").TextContent);
        Assert.Equal("Choose a date from 2026-03-01 to 2026-03-31.", FieldError("Delivery date"));

        Fill("Delivery date", "2026-03-01");                         // the boundary is allowed
        Assert.Equal("2026-03-01", Find("#date").TextContent);
        Assert.Null(FieldError("Delivery date"));
        Assert.Null(Field("Delivery date").GetAttribute("aria-invalid"));
        AssertNoErrorPanel();
    }

    [Fact]
    public void The_range_message_goes_away_when_the_owner_sets_another_value_and_an_unranged_box_accepts_any_date()
    {
        RenderPage<FieldsPage>();
        Fill("Delivery date", "2027-01-01");
        Assert.NotNull(FieldError("Delivery date"));

        Click("Use the last day");

        Assert.Equal("2026-03-31", Find("#date").TextContent);
        Assert.Equal("2026-03-31", ValueOf("Delivery date"));
        Assert.Null(FieldError("Delivery date"));

        Fill("Open date", "1999-12-31");
        Assert.Equal("1999-12-31", Find("#open").TextContent);
        Fill("Open date", "");
        Assert.Equal("", Find("#open").TextContent);
        Assert.Empty(InlineErrors);
        AssertNoErrorPanel();
    }

    [Fact]
    public void Typing_the_path_of_the_selected_account_filters_the_list()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<FieldsPage>();
        PickAccount("Paid from", Checking);
        Assert.Equal(Checking, Find("#account").TextContent);

        // on focus the box shows the selection and the list offers the whole tree
        Field("Paid from").Focus();
        Assert.True(FindAll("[role=listbox] [role=option]").Count > 20);

        // typing the same path again used to leave the list unfiltered
        Field("Paid from").Input(Checking);
        var options = FindAll("[role=listbox] [role=option]");
        Assert.Equal(Checking, Assert.Single(options).QuerySelector(".combo-main")!.TextContent);

        // so the helper (and a user pressing Enter) can pick the account that is already selected
        Press("Paid from", "Escape");
        PickAccount("Paid from", Checking);
        Assert.Equal(Checking, Find("#account").TextContent);
        PickAccount("Paid from", "Savings Account");
        Assert.Equal("Assets:Current Assets:Savings Account", Find("#account").TextContent);
        AssertNoErrorPanel();
    }

    [Fact]
    public void A_parent_account_is_chosen_by_its_full_path_although_its_children_match_too()
    {
        LoadDemoCompany(user: "clerk");
        RenderPage<FieldsPage>();

        PickAccount("Parent", "Expenses:Insurance");
        Assert.Equal("Expenses:Insurance", Find("#parent-name").TextContent);

        // where placeholders cannot be chosen, the helper says so instead of calling the name ambiguous
        var ex = Assert.Throws<UiTestException>(() => PickAccount("Paid from", "Expenses:Insurance"));
        Assert.Contains("placeholder", ex.Message);
        AssertNoErrorPanel();
    }
}
