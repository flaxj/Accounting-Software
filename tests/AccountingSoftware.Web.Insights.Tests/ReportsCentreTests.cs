using AccountingSoftware.Reports;
using AccountingSoftware.Web.Insights.Pages.Reports;

namespace AccountingSoftware.Web.Insights.Tests;

public class ReportsCentreTests : InsightsTest
{
    public static IEnumerable<object[]> ReportIds() => ReportRegistry.Default.All.Select(d => new object[] { d.Id });

    [Fact]
    public void The_centre_lists_every_menu_report_by_category_and_search_narrows_the_list()
    {
        LoadDemoCompany(user: "manager");
        RenderPage<ReportsCentre>();

        var menu = Registry.All.Where(d => d.InMenu).ToList();
        AssertText($"{menu.Count} of {menu.Count} reports");
        var cards = FindAll("a.report-card");
        Assert.Equal(menu.Count, cards.Count);
        foreach (var def in menu)
        {
            var card = cards.Single(c => Norm(c.QuerySelector("strong")!.TextContent) == def.Name);
            Assert.Equal(Ui.ReportRoute(def.Id), card.GetAttribute("href"));
        }
        Assert.Equal(menu.Select(d => d.Category).Distinct().ToList(), FindAll("section[aria-label] > h2").Select(h => Norm(h.TextContent)).Where(t => t != "Saved configurations").ToList());
        AssertText("Nothing saved yet.");

        Fill("Find a report", "trial");
        AssertText($"1 of {menu.Count} reports");
        Assert.Single(FindAll("a.report-card"));

        Fill("Find a report", "no such report anywhere");
        AssertText("No report matches");
        Assert.Empty(FindAll("a.report-card"));

        Fill("Find a report", "");
        Assert.Equal(menu.Count, FindAll("a.report-card").Count);
        AssertNoErrors();
    }

    [Fact]
    public void A_card_of_the_centre_opens_the_report()
    {
        LoadDemoCompany(user: "manager");
        RenderPage<ReportsCentre>();

        Click("Trial Balance");
        AssertUrl("/insights/reports/trial-balance");
        Page<TrialBalance>();
        Assert.Equal("Balanced", Tile("Check"));

        Navigate(Ui.Reports);
        Fill("Find a report", "Account Summary");
        Click("Account Summary");
        AssertUrl("/insights/reports/run/account-summary");
        Page<RunReport>();
        Assert.NotEmpty(SectionRows("accounts"));
        AssertNoErrors();
    }

    [Theory]
    [MemberData(nameof(ReportIds))]
    public void Every_registry_report_runs_with_default_options_and_can_be_downloaded(string reportId)
    {
        LoadDemoCompany(user: "manager");
        var (title, sections, notices) = Read(book =>
        {
            var r = Registry.Run(book, reportId);
            return (r.Title, r.Sections.Count, r.Notices.ToList());
        });

        Navigate(Ui.ReportRoute(reportId));

        Assert.False(IsNotFound, $"{Ui.ReportRoute(reportId)} is not a page.");
        AssertNoErrors();
        var report = Find("article.report");
        Assert.Equal(title, Norm(report.QuerySelector(".report-header h2")!.TextContent));
        int shownSections = report.QuerySelectorAll(".report-section").Length;
        int shownNotices = report.QuerySelectorAll(".alert").Length;
        Assert.True(shownSections + shownNotices > 0, "The report is empty: neither a section nor a notice is shown.");
        if (sections > 0)
        {
            // the engine has content for the default options: the page must show content too, not only a notice
            Assert.True(shownSections > 0, "The engine returns sections with default options, the page shows none.");
            Assert.True(report.QuerySelectorAll(".report-section tbody tr, .report-section svg, .report-section .report-text").Length > 0, "The sections are empty.");
        }
        else if (shownSections == 0)
        {
            foreach (string notice in notices) AssertText(notice);
        }

        // every export type of the report produces a file with content; one the engine cannot produce with these
        // options is switched off and says why, instead of failing when clicked
        var types = Registry.ExportTypesOf(reportId);
        var expected = new List<string>();
        foreach (string type in types)
        {
            string? refused = Read(book =>
            {
                try { return string.IsNullOrWhiteSpace(Registry.Export(Registry.Run(book, reportId), type)) ? "empty file" : null; }
                catch (AccountingException ex) { return ex.Message; }
            });
            if (shownSections == 0 && sections > 0) refused = null;     // the page has its own defaults: judged by the button below
            using (Within("[aria-label='Download the report']"))
            {
                if (refused is not null)
                {
                    Assert.False(IsEnabled(Ui.ExportLabel(type)), $"The {type} export fails in the engine ({refused}) but its button is enabled.");
                    Assert.False(string.IsNullOrWhiteSpace(Find("span[title]").GetAttribute("title")));
                    continue;
                }
                if (!IsEnabled(Ui.ExportLabel(type))) continue;
                Click(Ui.ExportLabel(type));
                expected.Add(type);
            }
        }
        Assert.Contains("html", expected);
        Assert.Contains("csv", expected);
        Assert.Contains("text", expected);
        Assert.Equal(expected.Count, Downloads.Count);
        for (int i = 0; i < expected.Count; i++)
        {
            Assert.EndsWith(Ui.ExportExtension(expected[i]), Downloads[i].FileName);
            Assert.StartsWith(reportId + "-", Downloads[i].FileName);
            Assert.False(string.IsNullOrWhiteSpace(Downloads[i].Text), $"The {expected[i]} download is empty.");
        }
        Assert.Contains("<html", Downloads[0].Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(title, Downloads[0].Text.Replace("&amp;", "&"));
        AssertNoErrors();
    }

    [Fact]
    public void An_unknown_report_id_shows_an_explanation_and_a_way_back()
    {
        LoadDemoCompany(user: "manager");
        Navigate(Ui.Reports + "/run/no-such-report");

        AssertText("Unknown report");
        AssertText("There is no report with the id 'no-such-report'.");
        Click("Open the reports centre");
        Page<ReportsCentre>();
        AssertNoErrors();
    }
}
