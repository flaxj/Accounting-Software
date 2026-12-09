using System.Globalization;
using AccountingSoftware.Audit;
using AccountingSoftware.Web.AuditUi;

namespace AccountingSoftware.Web.AuditUi.Tests;

/// <summary>
/// The audit of the demo company driven through the rendered pages: every method here does what a user does on one
/// page (clicks, typing, selects, dialogs) and checks what the page says. The user switcher of the top bar is
/// <see cref="UiTestContext.SignIn"/>. The lead auditor is <c>auditor</c> (Sam Senior), the reviewer <c>partner</c>.
/// </summary>
public abstract partial class AuditFlow : UiTestContext
{
    protected const string Lead = "auditor", Reviewer = "partner";

    protected AuditFlow() : base(typeof(AreaNav).Assembly) { }

    protected Guid EngagementId { get; private set; }
    protected int Year { get; private set; }
    protected DateOnly PeriodEnd => new(Year, 12, 31);

    // ------------------------------------------------------------------ reading the book

    protected T Engagement<T>(Func<AuditEngagement, T> query) => Read(book => query(book.Audit().Engagements.Get(EngagementId)));
    protected T Audit<T>(Func<AuditService, AuditEngagement, T> query) => Read(book => { var a = book.Audit(); return query(a, a.Engagements.Get(EngagementId)); });
    protected StepStatus StatusOf(int step) => Engagement(e => e.Step((AuditStepId)step).Status);
    protected string M(Rational value) => Money.Number(value, 2);

    // ------------------------------------------------------------------ navigation

    protected string Href(string sub = "") => $"/audit/engagements/{EngagementId:D}" + (sub.Length > 0 ? "/" + sub : "");
    protected void GoStep(int n) => Navigate(Href("step/" + n.ToString(CultureInfo.InvariantCulture)));
    protected void Go(string sub) => Navigate(Href(sub));

    /// <summary>The text of one section of the page (by its aria-label), for assertions and failure messages.</summary>
    protected string Section(string ariaLabel) =>
        string.Join(" ", App.FindAll($"section[aria-label='{ariaLabel}']").Select(VisibleText).Select(Norm));

    protected void AssertStepDone(int n, string what)
    {
        var status = StatusOf(n);
        Assert.True(status is StepStatus.Completed or StepStatus.NotApplicable,
            $"Step {n} was not completed ({what}); status {status}. Errors: {string.Join(" | ", InlineErrors)}. Sign-off: {Section("Sign-off")}");
    }

    // ------------------------------------------------------------------ engagement

    /// <summary>Creates the engagement for the demo's financial year through the "New engagement" dialog, as the lead auditor.</summary>
    protected void CreateEngagement(string threshold = "1000")
    {
        LoadDemoCompany(user: Lead);
        Year = Read(book => DemoData.FiscalYearOf(book)) ?? throw new InvalidOperationException("The demo has no fiscal year.");
        RenderPage<Pages.Engagements>();
        AssertText("No audit engagement yet");

        Click("New engagement", nth: 0);
        AssertDialog("New audit engagement");
        Assert.Equal("Harbor Lane Consulting Ltd", ValueOf("Client (audited entity)"));
        Assert.Equal($"{Year}-01-01", ValueOf("Period start"));
        Assert.Equal($"{Year}-12-31", ValueOf("Period end"));
        Assert.Equal("true", ValueOf("Add Pat Partner"));               // the audit reviewer is proposed for the team
        Assert.Equal("false", ValueOf("Add Ada Admin"));
        Fill("Audit firm", "Senior & Partner LLP");
        Fill("Regulator", "ASIC");
        Fill("Authorization threshold", threshold);
        Click("Create engagement");

        AssertNoDialog();
        AssertSuccess("Engagement created.");
        EngagementId = Read(book => book.Audit().Engagements.Single().Id);
        AssertUrl(Href());
        Assert.Equal(Lead, Engagement(e => e.LeadAuditor));
        Assert.Equal(new[] { Lead, Reviewer }, Engagement(e => e.Team.Select(t => t.User).OrderBy(u => u).ToArray()));
        Assert.Equal(new Rational(1000), Engagement(e => e.Settings.AuthorizationThreshold));
        AssertText("Audit of Harbor Lane Consulting Ltd");
        AssertText("0 of 13");
        AssertText("You: auditor (lead auditor)");
    }

    // ------------------------------------------------------------------ sign-off

    /// <summary>Preparer sign-off as the lead on the page of step <paramref name="n"/>, then the reviewer's sign-off by the partner.</summary>
    protected void CompleteAndReview(int n, string? conclusion = null)
    {
        Complete(n, conclusion);
        Review(n);
    }

    protected void Complete(int n, string? conclusion = null, string user = Lead)
    {
        SignIn(user);
        GoStep(n);
        ClearToasts();
        if (conclusion is not null) Fill("Conclusion", conclusion);
        Click("Complete step");
        AssertStepDone(n, "preparer sign-off");
        AssertSuccess("Step completed.");
        Assert.Equal(user, Engagement(e => e.Step((AuditStepId)n).PreparedBy));
        Assert.Contains("Awaiting review", Section("Sign-off"));
        AssertText("This step is completed; its contents are read-only.");
        // the preparer cannot review their own step
        Assert.False(IsEnabled("Review step"));
        AssertText("The reviewer must differ from the preparer");
    }

    protected void Review(int n, string user = Reviewer)
    {
        SignIn(user);
        GoStep(n);
        ClearToasts();
        Click("Review step");
        AssertSuccess("Step reviewed.");
        Assert.Equal(user, Engagement(e => e.Step((AuditStepId)n).ReviewedBy));
        Assert.Contains("Reviewed by Pat Partner (partner)", Section("Sign-off"));
        Assert.False(HasButton("Review step"));
        SignIn(Lead);
    }

    // ------------------------------------------------------------------ Phase I

    protected void Step1_AcceptClient(bool signOff = true)
    {
        GoStep(1);
        AssertText("Step 1: Accept client and perform initial planning");
        var questions = Engagement(e => e.Acceptance.Checklist.Select(q => (q.Question, q.Expected)).ToList());
        Assert.NotEmpty(questions);

        // accepting before the work is done is refused, with the reason shown
        Click("Accept client");
        Assert.False(Engagement(e => e.Acceptance.Accepted));
        Assert.NotEmpty(InlineErrors);
        ClearToasts();

        // the first question by its own select, the others with the "as expected" button
        Fill(questions[0].Question, L.Of(questions[0].Expected));
        Assert.Equal(questions[0].Expected, Engagement(e => e.Acceptance.Checklist[0].Answer));
        Click("Answer all open questions as expected");
        Assert.All(Engagement(e => e.Acceptance.Checklist.ToList()), q => Assert.Equal(q.Expected, q.Answer));
        Assert.False(IsEnabled("Answer all open questions as expected"));

        Click("Record engagement letter");
        Assert.Equal("Enter the date the letter was signed.", FieldError("Signed on"));
        Fill("Signed on", new DateOnly(Year + 1, 1, 20));
        Fill("Reference", "EL-" + Year);
        Click("Record engagement letter");
        AssertSuccess("Engagement letter recorded.");
        AssertText($"reference EL-{Year}");

        // a significant threat with its safeguard does not impair independence
        Fill("Kind of threat", L.Of(IndependenceThreatType.NonAuditServices));
        Fill("Description", "Tax compliance services provided to the client", nth: 0);   // the working paper below has a "Description" too
        Fill("Safeguard", "Separate team; reviewed by a second partner");
        Click("Add threat");
        AssertSuccess("Threat recorded.");
        AssertText("No unsafeguarded threat");

        // only the lead auditor declares independence
        SignIn(Reviewer);
        Assert.False(HasButton("Make the independence declaration"));
        AssertText("Only the lead auditor (Sam Senior (auditor)) makes the independence declaration");
        SignIn(Lead);
        Click("Make the independence declaration");
        AssertSuccess("Independence declared.");
        Assert.True(Engagement(e => e.Independence.Declared));
        AssertText("Declared by Sam Senior (auditor)");

        Click("Accept client");
        AssertSuccess("Client accepted.");
        AssertText("Accepted by Sam Senior (auditor)");
        Assert.True(Engagement(e => e.Acceptance.Accepted));
        Assert.Contains("ready for the preparer's sign-off", Section("Sign-off"));
        if (signOff) CompleteAndReview(1);
    }

    protected void Step2_Understand()
    {
        GoStep(2);
        foreach (var area in Enum.GetValues<UnderstandingArea>())
            Fill(L.Understanding(area), $"Documented from inquiry of management and inspection of records: {L.Understanding(area).ToLowerInvariant()}.");
        AssertText("7 of 7 documented");
        Assert.All(Engagement(e => e.Understanding.ToList()), u => Assert.StartsWith("Documented from inquiry", u.Response));
        AssertNoErrors();
        CompleteAndReview(2);
    }

    protected void Step3_BusinessRisk()
    {
        GoStep(3);
        Click("Add risk");
        AssertDialog("Add business risk");
        Click("Save");
        Assert.Equal("Describe the risk.", FieldError("Risk"));
        Fill("Risk", "Dependence on a few large customers");
        Fill("Likelihood", L.Of(Likelihood.High));
        Fill("Impact", L.Of(Likelihood.Moderate));
        AssertText("6 (significant)");
        Check(L.Area(AccountArea.Revenue));
        Check(L.Area(AccountArea.Receivables));
        Check(L.Of(Assertion.Existence));
        Fill("Audit response", "Extended confirmation of receivables and cutoff testing of revenue.");
        Click("Save");
        AssertNoDialog();
        AssertSuccess("Risk added.");
        var risk = Engagement(e => e.BusinessRisks.Single());
        Assert.True(risk.Significant);
        Assert.Equal(new[] { AccountArea.Revenue, AccountArea.Receivables }, risk.AffectedAreas);
        Assert.Single(TableRows("Business risks"));

        // the step needs a conclusion on the business risk
        Click("Complete step");
        Assert.Equal(StepStatus.InProgress, StatusOf(3));
        AssertInlineError("A conclusion on the client's business risk is required.");
        CompleteAndReview(3, "Business risk is moderate; the audit responds with extended revenue and receivables work.");
    }

    protected Rational Step4_Materiality()
    {
        GoStep(4);
        var revenue = Audit((a, e) => a.GetMaterialityBenchmarks(e)[MaterialityBenchmark.TotalRevenue]).Abs();
        Assert.True(revenue.IsPositive);
        // the preview follows the form before anything is saved
        Assert.Contains(M(revenue / 100), Text);
        Fill("Rationale", "Revenue is the most stable benchmark of a service company.");
        Click("Set materiality");
        AssertSuccess("Materiality set.");
        var m = Engagement(e => e.Materiality!);
        Assert.Equal(MaterialityBenchmark.TotalRevenue, m.Benchmark);
        Assert.Equal(M(revenue / 100), M(m.OverallMateriality));            // rounded to the currency
        Assert.Equal(M(m.OverallMateriality * 75 / 100), M(m.PerformanceMateriality));
        AssertText($"1 % of Total revenue ({M(revenue)}) by Sam Senior (auditor)");

        Fill("Accepted audit risk in %", "5");
        Click("Set accepted audit risk");
        AssertSuccess("Accepted audit risk set.");
        Assert.Equal(new Rational(5) / 100, Engagement(e => e.AcceptedAuditRisk));

        // one area by its own select with a rationale, the others with "apply to all"
        Fill("Rationale for " + L.Area(AccountArea.Revenue), "Cutoff and pricing are susceptible to error");
        Fill("Inherent risk of " + L.Area(AccountArea.Revenue), L.Of(RiskLevel.High));
        var rev = Engagement(e => e.Risk(AccountArea.Revenue)!);
        Assert.Equal(RiskLevel.High, rev.InherentRisk);
        Assert.Equal("Cutoff and pricing are susceptible to error", rev.InherentRiskRationale);
        Fill("Set every area in scope that is not assessed to", L.Of(RiskLevel.Moderate));
        Click("Apply");
        AssertSuccess("Inherent risk assessed.");
        Assert.All(Engagement(e => e.RiskAssessments.Where(r => r.InScope).ToList()), r => Assert.NotNull(r.InherentRisk));
        AssertText("0 area(s) in scope not yet assessed");
        AssertNoErrors();
        CompleteAndReview(4);
        return m.OverallMateriality;
    }

    /// <summary>Documents a control and assesses control risk for every area in scope at <paramref name="controlRisk"/>.</summary>
    protected void Step5_InternalControl(RiskLevel controlRisk)
    {
        GoStep(5);
        Click("Document a control");
        AssertDialog("Document a control");
        Click("Add control");
        Assert.Equal("Describe the control.", FieldError("Control"));
        Fill("Tested by (automated test of controls)", L.Test(AuditTest.TransactionAuthorization));
        Fill("Frequency", "each transaction");
        Fill("Owner", "Mia Manager");
        Fill("Control objective", "Only valid, authorized transactions are recorded");
        Fill("Control", "A manager approves every transaction of 1,000 or more entered by someone else");
        Check("Key control");
        Click("Add control");
        AssertNoDialog();
        AssertSuccess("Control documented. Evaluate its design next.");

        // the design must be evaluated before the step can be completed
        ClickRow("A manager approves every transaction");
        AssertDialog("Internal control");
        Fill("Design", L.Of(ControlDesignEvaluation.Effective));
        Fill("Notes (walk-through, inquiry, inspection)", "Walk-through of three payments");
        Click("Save evaluation");
        AssertNoDialog();
        AssertSuccess("Design evaluation saved.");
        Assert.Equal(ControlDesignEvaluation.Effective, Engagement(e => e.Controls.Single().Design));

        Fill("Set every area in scope that is not assessed to", L.Of(controlRisk));
        Click("Apply");
        AssertSuccess("Control risk assessed.");
        Assert.All(Engagement(e => e.RiskAssessments.Where(r => r.InScope).ToList()), r => Assert.Equal(controlRisk, r.ControlRisk));
        Assert.Equal(controlRisk != RiskLevel.Maximum, Engagement(e => e.RiskAssessments.Any(r => r.InScope && r.PlanToRelyOnControls)));
        AssertNoErrors();
        CompleteAndReview(5);
    }

    protected void Step6_Plan()
    {
        GoStep(6);
        AssertText("Not generated");
        Click("Generate plan and program");
        AssertSuccess("Audit plan and program generated.");
        Assert.NotNull(Engagement(e => e.Plan));
        int procedures = Engagement(e => e.Program.Count);
        Assert.True(procedures > 10, $"only {procedures} procedures planned");
        AssertText($"{procedures} planned procedure(s)");
        AssertText("Generated by Sam Senior (auditor)");
        AssertNoErrors();
        CompleteAndReview(6);
    }

    protected void PhaseOne(RiskLevel controlRisk)
    {
        Step1_AcceptClient();
        Step2_Understand();
        Step3_BusinessRisk();
        Step4_Materiality();
        Step5_InternalControl(controlRisk);
        Step6_Plan();
    }

    // ------------------------------------------------------------------ findings

    /// <summary>The findings of the engagement as (test, kind, linked ids).</summary>
    protected List<AuditFinding> Findings() => Engagement(e => e.Findings.ToList());

    protected Dictionary<string, Guid> Defects() => Read(book => DemoData.DefectsOf(book).ToDictionary(kv => kv.Key, kv => kv.Value));

    /// <summary>The finding of a test and kind that points at the seeded defect.</summary>
    protected AuditFinding FindingOf(AuditTest test, string kind, Guid defectId)
    {
        var matches = Findings().Where(f => f.Test == test && f.Kind == kind
            && (f.TransactionId == defectId || f.EntityId == defectId || f.AccountId == defectId || f.SplitId == defectId)).ToList();
        Assert.True(matches.Count == 1, $"{matches.Count} finding(s) {test}/{kind} point at the defect {defectId}. Findings: "
            + string.Join(" | ", Findings().Select(f => $"{f.Test}/{f.Kind} t={f.TransactionId} e={f.EntityId} a={f.AccountId} '{f.Title}'")));
        return matches[0];
    }
}
