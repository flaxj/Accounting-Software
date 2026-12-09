using System.Text.Json;
using AccountingSoftware.Audit;
using AccountingSoftware.Web.AuditUi;
using Xunit.Abstractions;

namespace AccountingSoftware.Web.AuditUi.Tests;

/// <summary>
/// The headline flow: the demo company is audited from the new engagement to the issued, locked report, purely
/// through the pages, by the lead auditor (auditor) with the partner reviewing every step.
/// </summary>
public class FullAuditTests : AuditFlow
{
    private readonly ITestOutputHelper _out;
    public FullAuditTests(ITestOutputHelper output) => _out = output;

    [Fact]
    public void The_demo_company_is_audited_through_all_thirteen_steps_to_the_issued_and_locked_report()
    {
        CreateEngagement();

        // ================= Phase I: plan and design an audit approach (steps 1 to 6)
        PhaseOne(RiskLevel.Low);
        Go("");
        AssertText("6 of 13");
        AssertText("6 reviewed by a second person");
        AssertText("Next: step 7, Perform tests of controls.");

        // ================= Phase II: tests of controls and substantive tests of transactions (steps 7 to 9)
        Step7_TestsOfControls();
        Step8_SubstantiveTests();
        Step9_Likelihood();

        // ================= Phase III: analytical procedures and tests of details of balances (steps 10 and 11)
        Step10_Analytics();
        Step11_TestsOfDetails();
        CompleteAndReview(11);

        // ================= Phase IV: complete the audit and issue the report (steps 12 and 13)
        AssertTheSeededDefectsAreInTheRegister();
        DispositionControlDeviations();
        AccumulateMisstatements(3);                                              // cutoff, duplicate payment, price deviation
        DispositionFindingsWithoutAmount();
        Go("findings");
        Assert.All(Findings(), f => Assert.NotEqual(FindingDisposition.Open, f.Disposition));
        Assert.DoesNotContain(TableRows(Register), r => r.Contains(L.Of(FindingDisposition.Open)));
        ReviewProcedures();
        Step12_Conclusion();
        Step13_IssueTheReport();
        AssertNothingCanBeChangedAnyMore();
    }

    /// <summary>The eight seeded defects of docs/ui/demo-data.md, each as a finding of the register with the record behind it.</summary>
    private void AssertTheSeededDefectsAreInTheRegister()
    {
        SignIn(Lead);
        Go("findings");
        var findings = Findings();
        AssertText("Awaiting disposition");
        void Shows(AuditTest test, string kind, params string[] texts)
        {
            var f = findings.Single(x => x.Test == test && x.Kind == kind);
            string dialog = OpenFinding(f);
            foreach (string text in texts) Assert.Contains(text, dialog);
            Click("Close", nth: 0);
            AssertNoDialog();
        }
        string fy = Year.ToString();
        // 1 unapproved payment
        Shows(AuditTest.TransactionAuthorization, "unapproved", $"{fy}-09-18", "Harborview Fitouts", "18,750.00", "entered by cashier, has no approval", "Approved by not approved", "Control deviation");
        // 2 self-approved payment, reported by two tests
        Shows(AuditTest.TransactionAuthorization, "self-approved", $"{fy}-06-27", "Brightside Marketing", "6,420.00", "entered and approved by clerk");
        Shows(AuditTest.SegregationOfDuties, "enter-and-approve", $"{fy}-06-27", "Brightside Marketing", "6,420.00", "Approved by clerk");
        // 3 final month not reconciled
        Shows(AuditTest.AccountReconciliations, "not-reconciled-to-period-end", $"Assets:Current Assets:Checking Account was last reconciled to {fy}-11-30; the period ends {fy}-12-31");
        // 4 invoice below the approved price
        Shows(AuditTest.PricingAccuracy, "price-deviation", "Cobalt Dental Group", "'Workshop day': invoiced at 1350.00, approved price 1500.00, quantity 4.00", "Monetary effect -600.00 USD", "Workshop day 4 1,350.00");
        // 5 duplicate payment
        Shows(AuditTest.DuplicateDetection, "duplicate-transaction", "2 transactions with the same payee and amount", "Paperclip Office Supply", "Monetary effect 1,284.90 USD", $"{fy}-10-24");
        // 6 gap in the invoice numbers
        Shows(AuditTest.SequenceCompleteness, "sequence-gap", "customer document numbers", "1 missing", "No ledger record is linked.");
        // 7 invoice of the next year recorded in the audited year
        Shows(AuditTest.Cutoff, "recorded-early", "Dunmore Hotels", $"is dated {Year + 1}-01-05 but was posted on {fy}-12-30", "Monetary effect 9,639.00 USD");
        // 8 round year-end entry without a document: vouching and year-end scrutiny
        Shows(AuditTest.Vouching, "unsupported", $"{fy}-12-31", "25000.00, entered by controller, has no document reference", "Assets:Current Assets:Prepaid Expenses", "Income:Other Income", "Supporting documents none recorded");
        Shows(AuditTest.YearEndScrutiny, "unusual-period-end-entry", "25,000.00");
        AssertNoErrorPanel();
    }

    private void Step12_Conclusion()
    {
        SignIn(Lead);
        GoStep(12);
        ClearToasts();

        // the four misstatements against materiality: the cutoff error and the unsupported entry are material
        var rows = TableRows(Summary);
        Assert.Equal(4, rows.Count);
        foreach (string amount in new[] { "9,639.00", "1,284.90", "-600.00", "25,000.00" }) Assert.Contains(rows, r => r[5] == amount && r[6].StartsWith("Uncorrected"));
        Assert.True(Audit((a, e) => a.GetMisstatementSummary(e)).Material);
        AssertText("an item is individually material");
        Assert.Equal(OpinionType.Qualified, Audit((a, e) => a.RecommendOpinion(e)).Opinion);

        // management corrects the two material ones
        MarkCorrected("9,639.00");
        MarkCorrected("25,000.00");
        var summary = Audit((a, e) => a.GetMisstatementSummary(e));
        Assert.False(summary.Material);
        Assert.Equal(new Rational(188490, 100), summary.UncorrectedTotal);
        AssertText("Not material");
        AssertText("corrected by management: 34,639.00");

        AnswerCompletionChecklists();
        AssertText("Sufficient and appropriate");
        Assert.True(Audit((a, e) => a.CheckEvidenceSufficiency(e)).IsSufficient);

        // the recommendation is an unqualified opinion; overriding it needs a justification
        Assert.Contains("Accept the recommendation (Unqualified opinion)", OptionsOf("Opinion"));
        Fill("Opinion", "Override: " + L.Opinion(OpinionType.Qualified));
        Click("Override and form the opinion");
        Assert.Equal("Justify why the recommendation is not followed.", FieldError("Justification of the override"));
        Assert.Null(Engagement(e => e.Opinion));
        AssertText("Not formed");
        Fill("Opinion", "Accept the recommendation (Unqualified opinion)");
        Assert.False(HasField("Justification of the override"));
        Click("Accept and form the opinion");
        AssertSuccess("Opinion formed.");
        var opinion = Engagement(e => e.Opinion!);
        Assert.Equal(OpinionType.Unqualified, opinion.Selected);
        Assert.False(opinion.Overridden);
        Assert.Equal(Lead, opinion.FormedBy);
        AssertText("Formed: Unqualified opinion");
        CompleteAndReview(12, "The evidence is sufficient and appropriate; uncorrected misstatements are below materiality.");
    }

    private void Step13_IssueTheReport()
    {
        // a team member who is not the lead auditor cannot issue
        SignIn(Reviewer);
        GoStep(13);
        AssertText("Ready to issue");
        AssertText("Only the lead auditor, Sam Senior (auditor), issues the audit report. You are signed in as partner.");
        Assert.False(HasButton("Issue the audit report"));
        Assert.Null(Engagement(e => e.Report));

        SignIn(Lead);
        ClearToasts();
        AssertText("Every step is completed and reviewed, the opinion is formed and no suspected contravention is pending.");
        // every required paragraph is in the preview
        var paragraphs = FindAll("ul.au-list li").Select(li => Norm(li.TextContent)).Where(t => t.EndsWith("present") || t.EndsWith("missing")).ToList();
        Assert.True(paragraphs.Count >= 10, string.Join(" | ", paragraphs));
        Assert.All(paragraphs, p => Assert.EndsWith("present", p));
        Assert.Contains(paragraphs, p => p.StartsWith("Section \"Opinion\""));
        Assert.Contains(paragraphs, p => p.StartsWith("Section \"Basis for Opinion\""));
        Assert.Contains(paragraphs, p => p.StartsWith("Section \"Independence Declaration\""));
        Assert.Contains(paragraphs, p => p.StartsWith("Signature of the lead auditor (Sam Senior)"));

        var today = Read(book => book.Clock.Today());
        Click("Issue the audit report dated");
        AssertDialog("Issue the audit report");
        AssertText("with the opinion 'Unqualified opinion'");
        AssertText("The engagement is locked permanently.");
        Click("Cancel");
        Assert.Null(Engagement(e => e.Report));
        Click("Issue the audit report dated");
        Click("Issue and lock");
        AssertNoDialog();
        AssertSuccess("Audit report issued. The engagement is locked.");

        var report = Engagement(e => e.Report!);
        Assert.Equal(OpinionType.Unqualified, report.Opinion);
        Assert.Equal(Lead, report.IssuedBy);
        Assert.Equal("Sam Senior", report.SignedBy);
        Assert.Equal(today, report.ReportDate);
        Assert.True(Engagement(e => e.IsLocked));
        Assert.Equal(EngagementStatus.Issued, Engagement(e => e.Status));
        Assert.All(Enumerable.Range(1, 13), n => Assert.Equal(StepStatus.Completed, StatusOf(n)));

        // the page shows the issued report, its hash and the verification
        AssertText("Audit report issued");
        AssertText("Engagement locked");
        AssertText("Report issued (locked)");
        AssertText("Signed by Sam Senior");
        Assert.Equal(Sha256(report.Text), report.Hash);
        AssertText(report.Hash);
        AssertText("Verified: the stored report matches its hash");
        Assert.False(HasButton("Issue the audit report"));
        Click("Verify hash now");
        AssertText("Verified " + DateTime.Now.Year);
        Assert.True(Audit((a, e) => a.VerifyReport(e)));

        // downloads: the report as HTML and as text, the management letter, the working-paper file
        string slug = $"harbor-lane-consulting-ltd-{Year}-12-31";
        Click("Report (HTML)");
        Click("Report (text)");
        Click("Management letter (text)");
        Click("Working-paper file (JSON)");
        var html = Downloads.Single(d => d.FileName == $"audit-report-{slug}.html");
        var text = Downloads.Single(d => d.FileName == $"audit-report-{slug}.txt");
        var letter = Downloads.Single(d => d.FileName == $"management-letter-{slug}.txt");
        var papers = Downloads.Single(d => d.FileName == $"working-papers-{slug}.json");
        Assert.Equal("text/html", html.ContentType);
        Assert.Equal("text/plain", text.ContentType);
        Assert.Equal("application/json", papers.ContentType);
        _out.WriteLine(text.Text);
        _out.WriteLine(letter.Text);

        Assert.Equal(report.Text, text.Text);
        Assert.Equal(report.Hash, Sha256(text.Text));                           // what was downloaded is what was hashed
        foreach (string heading in new[] { "INDEPENDENT AUDITOR'S REPORT", "OPINION", "BASIS FOR OPINION", "RESPONSIBILITIES OF MANAGEMENT FOR THE FINANCIAL STATEMENTS",
                     "AUDITOR'S RESPONSIBILITIES FOR THE AUDIT OF THE FINANCIAL STATEMENTS", "INDEPENDENCE DECLARATION", "REPORT ON OTHER LEGAL AND REGULATORY REQUIREMENTS", "APPENDIX: KEY FINDINGS" })
            Assert.Contains(text.Text.Split('\n'), l => l.Trim() == heading);
        Assert.DoesNotContain(text.Text.Split('\n'), l => l.Trim() is "QUALIFIED OPINION" or "ADVERSE OPINION" or "DISCLAIMER OF OPINION");
        foreach (string content in new[] { "Harbor Lane Consulting Ltd", $"as at {Year}-12-31", "true and fair view", "International Financial Reporting Standards (IFRS)", "Sam Senior", "Senior & Partner LLP", "ASIC",
                     "Date: " + today.ToString("yyyy-MM-dd") })
            Assert.Contains(content, text.Text);

        Assert.Equal(report.Html, html.Text);
        Assert.StartsWith("<!DOCTYPE html>", html.Text.TrimStart(), StringComparison.OrdinalIgnoreCase);
        foreach (string content in new[] { "Independent Auditor", "Harbor Lane Consulting Ltd", "Basis for Opinion", "Sam Senior", "Senior &amp; Partner LLP" }) Assert.Contains(content, html.Text);

        Assert.Equal(report.ManagementLetter, letter.Text);
        Assert.Contains("Harbor Lane Consulting Ltd", letter.Text);
        foreach (var f in Findings().Where(f => f.IsControlDeviation)) Assert.Contains(f.Title, letter.Text);

        using var json = JsonDocument.Parse(papers.Text);
        string all = papers.Text;
        Assert.Contains(EngagementId.ToString("D"), all);
        Assert.Contains(report.Hash, all);
        foreach (string part in new[] { "Harbor Lane Consulting Ltd", "report.issued", "price-deviation", "recorded-early", "duplicate-transaction", "sequence-gap", "unsupported", "self-approved", "unapproved",
                     "not-reconciled-to-period-end", "Year-end journal entries affect retained earnings.", "EL-" + Year })
            Assert.Contains(part, all);
        AssertNoErrors();
    }

    /// <summary>After issuing nothing can be changed, on any page of the engagement and for either team member.</summary>
    private void AssertNothingCanBeChangedAnyMore()
    {
        int trail = Engagement(e => e.Trail.Count);
        long version = Host.Version;
        string[] mutating = { "Complete step", "Review step", "Re-open step", "Start step", "Run", "Add", "Save", "Record", "Set ", "Apply", "Generate", "Select sample", "Evaluate", "Accept", "Override", "Resolve",
            "Treat", "Update from findings", "Issue", "Declare", "Make the independence declaration", "Load price list", "Reply", "Remove", "Hand over" };
        var pages = Enumerable.Range(1, 13).Select(n => "step/" + n).Concat(new[] { "", "program", "findings", "misstatements", "registers", "report", "trail", "settings" }).ToList();
        foreach (string user in new[] { Lead, Reviewer })
        {
            SignIn(user);
            foreach (string page in pages)
            {
                Go(page);
                AssertNoErrorPanel();
                AssertText("The audit report has been issued; the engagement is locked and can only be read.");
                Assert.True(EditableControls().Count == 0, $"/{page} as {user} still offers: {string.Join(", ", EditableControls())}");
                var buttons = FindAll("button").Where(b => !b.HasAttribute("disabled") && b.Closest("fieldset[disabled]") is null && b.Closest("th") is null).Select(b => Norm(b.TextContent))
                    .Where(t => mutating.Any(m => t.StartsWith(m, StringComparison.Ordinal))).ToList();
                Assert.True(buttons.Count == 0, $"/{page} as {user} still offers the buttons: {string.Join(" | ", buttons)}");
            }
        }
        Assert.Equal(trail, Engagement(e => e.Trail.Count));
        Assert.Equal(version, Host.Version);

        // dialogs that still open are read-only too
        SignIn(Lead);
        Go("misstatements");
        ClickRowOf(Summary, r => r[5] == "1,284.90");
        AssertDialog("Misstatement");
        Assert.False(HasButton("Save assessment"));
        Assert.False(HasButton("Mark as corrected by management"));
        Assert.False(HasButton("Remove"));
        Click("Close", nth: 0);
        Go("findings");
        var cutoff = Findings().Single(f => f.Kind == "recorded-early");
        Assert.Contains("Dunmore Hotels", OpenFinding(cutoff));
        Assert.False(HasButton("Save disposition"));
        Click("Close", nth: 0);

        // the list of engagements and the workspace show the outcome
        Navigate("/audit/engagements");
        var row = Assert.Single(TableRows("Audit engagements"));
        Assert.Contains("Harbor Lane Consulting Ltd", row);
        Assert.Contains(row, c => c.Contains("13 / 13"));
        Assert.Contains(row, c => c.Contains("Issued") && c.Contains("Unqualified"));
        Assert.Contains("Report issued", row);
        Go("");
        AssertText("13 of 13");
        AssertText("report issued");
        Go("trail");
        AssertText("report.issued");
        Assert.Equal(version, Host.Version);
        AssertNoErrors();
    }
}
