using AccountingSoftware.Reports;
using AccountingSoftware.Web.Insights;
using AngleSharp.Dom;

namespace AccountingSoftware.Web.Insights.Tests;

/// <summary>Base of the Insights tests: the demo company and a few helpers for the report workspace.</summary>
public abstract class InsightsTest : UiTestContext
{
    protected const string AcmePath = "Assets:Investments:Brokerage Account:Stock:ACME";
    protected const string AcmeOption = AcmePath + " (ACME)";
    protected const string Checking = "Assets:Current Assets:Checking Account";

    protected InsightsTest() : base(typeof(AreaNav).Assembly) { }

    protected static ReportRegistry Registry => ReportRegistry.Default;

    /// <summary>The demo's financial year (the last complete calendar year).</summary>
    protected int FiscalYear => Read(book => DemoData.FiscalYearOf(book)) ?? throw new InvalidOperationException("The demo has no fiscal year.");
    protected DateOnly YearStart => new(FiscalYear, 1, 1);
    protected DateOnly YearEnd => new(FiscalYear, 12, 31);
    protected DateOnly Today => Read(book => book.Clock.Today());

    protected Guid AccountId(string fullName) => Read(book => book.Accounts.Single(a => a.FullName == fullName).Id);
    protected Guid AcmeId => AccountId(AcmePath);

    /// <summary>Saves the demo and opens it again without the lock: nothing can be changed.</summary>
    protected void ReopenReadOnly()
    {
        string name = Host.BookName;
        Host.Save("admin");
        Host.Open(name, BookOpenMode.ReadOnly);
        Assert.True(Host.IsReadOnly);
        if (IsRendered) Settle();
    }

    /// <summary>The value shown on the figure tile with this label.</summary>
    protected string Tile(string label)
    {
        var tiles = App.FindAll(".tile").Where(t => Norm(t.QuerySelector(".tile-label")?.TextContent) == label).ToList();
        Assert.True(tiles.Count == 1, $"{tiles.Count} tiles are labelled '{label}'. Tiles: {string.Join(" | ", App.FindAll(".tile-label").Select(t => Norm(t.TextContent)))}");
        return Norm(tiles[0].QuerySelector(".tile-value")!.TextContent);
    }

    protected string TileNote(string label) =>
        Norm(App.FindAll(".tile").Single(t => Norm(t.QuerySelector(".tile-label")?.TextContent) == label).QuerySelector(".tile-note")?.TextContent);

    /// <summary>An amount as the tiles show it: grouped, with the currency.</summary>
    protected string Usd(Rational amount) => Read(book => Money.Format(amount, book.DefaultCurrency, showCommodity: true));

    /// <summary>An amount as tables show it: grouped, without the currency.</summary>
    protected string Plain(Rational amount) => Read(book => Money.Format(amount, book.DefaultCurrency));

    /// <summary>Switches a report date option to a fixed day, the way a user does: mode first, then the date box.</summary>
    protected void SetFixedDate(string label, DateOnly date)
    {
        SelectOption(label, "Fixed date");
        Fill(label + " (date)", date);
    }

    /// <summary>The rows of the report section with this id, as cell texts.</summary>
    protected IReadOnlyList<IReadOnlyList<string>> SectionRows(string sectionId) =>
        App.FindAll($"[data-section='{sectionId}'] > .table-scroll tbody tr")
            .Select(r => (IReadOnlyList<string>)r.QuerySelectorAll("td").Select(c => Norm(c.TextContent)).ToList()).ToList();

    protected IReadOnlyList<string> SectionRow(string sectionId, string label)
    {
        var rows = SectionRows(sectionId).Where(r => r.Count > 0 && r[0] == label).ToList();
        Assert.True(rows.Count == 1, $"{rows.Count} rows of section '{sectionId}' are labelled '{label}'. Labels: {string.Join(" | ", SectionRows(sectionId).Select(r => r.FirstOrDefault()))}");
        return rows[0];
    }

    /// <summary>Opens the multi-account picker of a report option and selects exactly these accounts.</summary>
    protected void ChooseAccounts(string scopeCss, params string[] fullNames)
    {
        using (Within(scopeCss))
        {
            ClickSelector("details.accounts-picker > summary");
            if (ValueOf("Use the report's default selection") == "true") Check("Use the report's default selection", false);
            else Click("Clear shown");
            Check("Tick sub-accounts too", false);
            foreach (string name in fullNames)
            {
                Fill("Filter accounts", name);
                var shown = FindAll(".accounts-list label.checkbox");
                Assert.True(shown.Count == 1, $"The filter '{name}' shows {shown.Count} accounts.");
                ClickSelectorChange(".accounts-list label.checkbox input", true);
            }
            Fill("Filter accounts", "");
        }
    }

    private void ClickSelectorChange(string css, bool on)
    {
        Find(css).Change(on);
        Settle();
    }

    /// <summary>The kernel's own figure: the value of everything posted to accounts of these types in a period.</summary>
    protected Rational PostedValue(Func<Account, bool> accounts, DateOnly? from, DateOnly to) => Read(book =>
        book.Accounts.Where(accounts).SelectMany(a => a.Splits)
            .Where(s => s.Transaction.PostedDate <= to && (from is null || s.Transaction.PostedDate >= from))
            .Aggregate(Rational.Zero, (sum, s) => sum + s.Value));
}
