using AccountingSoftware.Audit;
using AccountingSoftware.Web.AuditUi;
using Xunit.Abstractions;

namespace AccountingSoftware.Web.AuditUi.Tests;

/// <summary>The rules of the engagement as the pages enforce them, and the engagements that do not end in a clean opinion.</summary>
public class GuardRailTests : AuditFlow
{
    private readonly ITestOutputHelper _out;
    public GuardRailTests(ITestOutputHelper output) => _out = output;

    [Fact]
    public void A_step_whose_prerequisites_are_open_cannot_be_worked_on()
    {
        CreateEngagement();
        int trail = Engagement(e => e.Trail.Count);
        for (int n = 2; n <= 13; n++)
        {
            GoStep(n);
            AssertNoErrorPanel();
            AssertText("This step cannot be worked on yet.");
            AssertText("Blocked");
            Assert.True(EditableControls().Count == 0, $"step {n} still offers: {string.Join(", ", EditableControls())}");
            foreach (string button in new[] { "Start step", "Complete step", "Review step", "Run", "Issue the audit report", "Accept and form the opinion", "Generate" })
                Assert.False(HasButton(button) && IsEnabled(button), $"step {n} offers '{button}'");
            Assert.Equal(StepStatus.NotStarted, StatusOf(n));
        }
        Assert.Equal(trail, Engagement(e => e.Trail.Count));

        // step 1 is open; once the preparer has signed it off step 2 opens, step 3 stays blocked
        GoStep(1);
        Assert.DoesNotContain("This step cannot be worked on yet.", Text);
        Step1_AcceptClient(signOff: false);
        GoStep(2);
        AssertText("This step cannot be worked on yet.");                       // the work is done, the step is not signed off
        Complete(1);
        GoStep(2);
        Assert.DoesNotContain("This step cannot be worked on yet.", Text);
        Assert.NotEmpty(EditableControls());
        GoStep(3);
        AssertText("This step cannot be worked on yet.");
    }

    [Fact]
    public void The_preparer_cannot_review_the_own_step_and_the_other_team_member_can()
    {
        CreateEngagement();
        Step1_AcceptClient(signOff: false);
        Complete(1);                                                             // asserts the disabled "Review step" of the preparer
        GoStep(1);
        Assert.False(IsEnabled("Review step"));
        Assert.Null(Engagement(e => e.Step(AuditStepId.AcceptClientAndPerformInitialPlanning).ReviewedBy));
        SignIn(Reviewer);
        GoStep(1);
        Assert.True(IsEnabled("Review step"));
        Review(1);
    }

    [Fact]
    public void Skipping_the_tests_of_controls_keeps_control_risk_at_maximum_in_every_area()
    {
        CreateEngagement();
        PhaseOne(RiskLevel.Low);
        Assert.Contains(Engagement(e => e.RiskAssessments.Where(r => r.InScope).ToList()), r => r.EffectiveControlRisk != RiskLevel.Maximum);
        Assert.Contains(Engagement(e => e.Program.ToList()), p => p.Step == AuditStepId.PerformTestsOfControls);
        var before = Engagement(e => e.Program.Where(p => p.SampleSize is > 0).Sum(p => p.SampleSize!.Value));

        GoStep(7);
        ClearToasts();
        AssertText("Do not rely on controls");
        Click("Keep control risk at maximum and skip the tests of controls");
        Assert.Equal("Give the reason for not relying on controls.", FieldError("Reason"));
        Assert.NotEqual(StepStatus.NotApplicable, StatusOf(7));
        Fill("Reason", "A fully substantive approach is more efficient for an entity of this size.");
        Click("Keep control risk at maximum and skip the tests of controls");
        AssertSuccess("Control risk kept at maximum; tests of controls skipped.");

        Assert.Equal(StepStatus.NotApplicable, StatusOf(7));
        Assert.All(Engagement(e => e.RiskAssessments.Where(r => r.InScope).ToList()), r =>
        {
            Assert.Equal(RiskLevel.Maximum, r.EffectiveControlRisk);
            Assert.False(r.PlanToRelyOnControls);
        });
        Assert.DoesNotContain(Engagement(e => e.Program.ToList()), p => p.Step == AuditStepId.PerformTestsOfControls && p.Status != ProcedureStatus.NotPerformed);
        Assert.False(HasButton("Keep control risk at maximum and skip the tests of controls"));
        AssertText("Not applicable");
        AssertText("A fully substantive approach is more efficient for an entity of this size.");

        // the program page shows control risk at maximum in every area in scope
        Go("program");
        var risk = TableRows("Risk assessment per account area").Where(r => r.Count > 5 && r[0].Length > 0).ToList();
        Assert.NotEmpty(risk);
        foreach (var r in Engagement(e => e.RiskAssessments.Where(r => r.InScope).ToList()))
            Assert.Contains(risk, row => row[0] == L.Area(r.Area) && row.Contains(L.Of(RiskLevel.Maximum)));
        Assert.True(Engagement(e => e.Program.Where(p => p.SampleSize is > 0).Sum(p => p.SampleSize!.Value)) >= before);

        // the substantive tests of step 8 are open without the tests of controls
        GoStep(8);
        Assert.DoesNotContain("This step cannot be worked on yet.", Text);
        Step8_SubstantiveTests();
    }

    [Fact]
    public void Once_a_test_of_controls_was_run_the_step_can_no_longer_be_skipped()
    {
        CreateEngagement();
        PhaseOne(RiskLevel.Low);
        GoStep(7);
        Assert.True(HasButton("Keep control risk at maximum and skip the tests of controls"));
        Step7_TestsOfControls();
        GoStep(7);
        Assert.False(HasButton("Keep control risk at maximum and skip the tests of controls"));
        Assert.False(HasField("Reason"));
        Assert.Equal(StepStatus.Completed, StatusOf(7));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_material_misstatement_left_uncorrected_ends_in_a_qualified_or_adverse_opinion(bool pervasive)
    {
        CreateEngagement();
        PhaseOne(RiskLevel.Low);
        Step7_TestsOfControls();
        Step8_SubstantiveTests();
        Step9_Likelihood();
        Step10_Analytics();
        Step11_TestsOfDetails();
        CompleteAndReview(11);
        DispositionControlDeviations();
        AccumulateMisstatements(3);
        DispositionFindingsWithoutAmount();
        ReviewProcedures();

        // management corrects nothing: 36,523.90 of misstatements against an overall materiality of 3,252.74
        SignIn(Lead);
        GoStep(12);
        ClearToasts();
        AnswerCompletionChecklists();
        Assert.All(TableRows(Summary), r => Assert.StartsWith("Uncorrected", r[6]));
        Assert.True(Audit((a, e) => a.GetMisstatementSummary(e)).Material);
        AssertText("Sufficient and appropriate");
        string qualified = L.Opinion(OpinionType.Qualified), adverse = L.Opinion(OpinionType.Adverse), clean = L.Opinion(OpinionType.Unqualified);
        Assert.Contains($"Accept the recommendation ({qualified})", OptionsOf("Opinion"));

        // a clean opinion against the recommendation needs a justification
        Fill("Opinion", "Override: " + clean);
        Click("Override and form the opinion");
        Assert.Equal("Justify why the recommendation is not followed.", FieldError("Justification of the override"));
        Assert.Null(Engagement(e => e.Opinion));
        Fill("Opinion", $"Accept the recommendation ({qualified})");

        // judged pervasive, the recommendation becomes an adverse opinion; judged not pervasive, qualified again
        Check("The uncorrected misstatements are pervasive to the financial statements");
        Assert.Contains($"Accept the recommendation ({adverse})", OptionsOf("Opinion"));
        AssertText("with the uncorrected misstatements judged pervasive");
        var expected = pervasive ? OpinionType.Adverse : OpinionType.Qualified;
        if (pervasive)
        {
            Click("Accept and form the opinion");
            Assert.Equal("State the nature and the size of the misstatement.", FieldError("Nature of the misstatement"));
            Assert.Null(Engagement(e => e.Opinion));
            Fill("Nature of the misstatement", "Revenue and other income are overstated by a cutoff error and an unsupported year-end entry.");
            Fill("Size of the misstatement", "36523.90");
        }
        else
        {
            Check("The uncorrected misstatements are pervasive to the financial statements", false);
            Assert.Contains($"Accept the recommendation ({qualified})", OptionsOf("Opinion"));
            AssertText("judged not pervasive");
        }
        Click("Accept and form the opinion");
        AssertSuccess("Opinion formed.");
        var opinion = Engagement(e => e.Opinion!);
        Assert.Equal(expected, opinion.Selected);
        Assert.Equal(expected, opinion.Recommended);
        Assert.False(opinion.Overridden);
        Assert.Equal(pervasive, opinion.MisstatementsPervasive);
        AssertText("Formed: " + L.Opinion(expected));
        CompleteAndReview(12, "Material misstatements remain uncorrected; the opinion is modified.");

        // the lead issues the modified report
        SignIn(Lead);
        GoStep(13);
        ClearToasts();
        Click("Issue the audit report dated");
        AssertDialog("Issue the audit report");
        AssertText($"with the opinion '{L.Opinion(expected)}'");
        Click("Issue and lock");
        AssertSuccess("Audit report issued. The engagement is locked.");
        var report = Engagement(e => e.Report!);
        Assert.Equal(expected, report.Opinion);
        Assert.True(Engagement(e => e.IsLocked));
        AssertText("Verified: the stored report matches its hash");
        Assert.Equal(Sha256(report.Text), report.Hash);

        Click("Report (text)");
        string text = Downloads.Single(d => d.FileName.StartsWith("audit-report-") && d.FileName.EndsWith(".txt")).Text;
        _out.WriteLine(text);
        Assert.Equal(report.Text, text);
        var lines = text.Split('\n').Select(l => l.Trim()).ToList();
        Assert.Contains(pervasive ? "ADVERSE OPINION" : "QUALIFIED OPINION", lines);
        Assert.Contains(pervasive ? "BASIS FOR ADVERSE OPINION" : "BASIS FOR QUALIFIED OPINION", lines);
        Assert.DoesNotContain("OPINION", lines);
        Assert.Contains(pervasive ? "do not present fairly" : "except for", text);
        Assert.Contains("Dunmore Hotels", text);                                // the uncorrected cutoff error is in the basis or the appendix
        Assert.Contains("25000.00", text);

        Navigate("/audit/engagements");
        var row = Assert.Single(TableRows("Audit engagements"));
        Assert.Contains(row, c => c.Contains("Issued") && c.Contains(pervasive ? "Adverse" : "Qualified"));
        AssertNoErrors();
    }
}
