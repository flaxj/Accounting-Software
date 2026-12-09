using System.Text.Json;
using AccountingSoftware.Core;

namespace AccountingSoftware.Audit.Tests;

public class OpinionAndReportTests
{
    private static AccountingException Fails(Action a, ErrorCode code = ErrorCode.InvalidState)
    {
        var ex = Assert.Throws<AccountingException>(a);
        Assert.Equal(code, ex.Code);
        return ex;
    }

    private static Misstatement Material(Rational? amount = null) => new()
    {
        Description = "Revenue recognised for goods not yet delivered", Type = MisstatementType.Factual, Classification = MisstatementClassification.Error,
        Cause = MisstatementCause.Error, Area = AccountArea.Revenue, Amount = amount ?? 2500,
    };

    private static readonly string[] CommonHeadings =
    {
        "INDEPENDENT AUDITOR'S REPORT", "RESPONSIBILITIES OF MANAGEMENT FOR THE FINANCIAL STATEMENTS", "AUDITOR'S RESPONSIBILITIES FOR THE AUDIT OF THE FINANCIAL STATEMENTS",
        "INDEPENDENCE DECLARATION", "REPORT ON OTHER LEGAL AND REGULATORY REQUIREMENTS", "APPENDIX: KEY FINDINGS",
    };

    private static void HasCommonParts(IssuedReport r)
    {
        foreach (var h in CommonHeadings) Assert.Contains(h, r.Text);
        Assert.Contains("Widget Works Ltd", r.Text);
        Assert.Contains("reasonable assurance", r.Text);
        Assert.Contains("is not absolute assurance", r.Text);
        Assert.Contains("fraud or error", r.Text);
        Assert.Contains("test (sample) basis", r.Text);
        Assert.Contains("true and fair view", r.Text);
        Assert.Contains("report suspected contraventions to ASIC", r.Text);
        Assert.Contains("Materiality: overall 300.00 USD", r.Text);
        Assert.Contains("Sam Partner", r.Text);
        Assert.Contains("Engagement partner, Flax & Partners", r.Text);
        Assert.Contains("Date: 2026-02-16", r.Text);
        Assert.StartsWith("<!DOCTYPE html>", r.Html);
        Assert.Contains("<h2>Independence Declaration</h2>", r.Html);
        Assert.Contains("Flax &amp; Partners", r.Html);
    }

    private static AuditTestBook Book(out AuditEngagement e)
    {
        var t = new AuditTestBook();
        e = t.ReadyForOpinion();
        var x = e;
        t.As(AuditTestBook.Partner, () => t.Audit.AddTeamMember(x, AuditTestBook.Partner, TeamRole.EngagementPartner, "Sam Partner"));
        return t;
    }

    [Fact]
    public void unqualified_opinion_report()
    {
        var t = Book(out var e);
        var rec = t.Audit.RecommendOpinion(e);
        Assert.Equal(OpinionType.Unqualified, rec.Opinion);
        Assert.Contains("below materiality", rec.Reasons[0]);
        var r = t.Issue(e);
        Assert.Equal(OpinionType.Unqualified, r.Opinion);
        HasCommonParts(r);
        Assert.Contains("<h2>Opinion</h2>", r.Html);
        Assert.Contains("BASIS FOR OPINION", r.Text);
        Assert.Contains("In our opinion, the accompanying financial statements present fairly, in all material respects, and give a true and fair view of", r.Text);
        Assert.Contains("International Financial Reporting Standards (IFRS)", r.Text);
        Assert.Contains("no contraventions of the auditor independence requirements", r.Text);
        Assert.Contains("We have not identified any suspected contravention", r.Text);
        Assert.Contains("Tests of controls: no control was found to be ineffective.", r.Text);
        Assert.DoesNotContain("QUALIFIED", r.Text);
        Assert.Contains("No control deficiencies came to our attention.", r.ManagementLetter);
        Assert.Equal("Sam Partner", r.SignedBy);
        Assert.Equal(AuditTestBook.Partner, r.IssuedBy);
    }

    [Fact]
    public void qualified_opinion_for_a_material_but_not_pervasive_misstatement()
    {
        var t = Book(out var e);
        var m = t.As(AuditTestBook.Senior, () => t.Audit.AddMisstatement(e, Material()));
        Assert.Equal(AuditTestBook.Senior, m.IdentifiedBy);
        var summary = t.Audit.GetMisstatementSummary(e);
        Assert.True(summary.AnyIndividuallyMaterial);
        Assert.True(summary.Material);
        Assert.Equal(new Rational(2500), summary.ByClassification[MisstatementClassification.Error]);
        Assert.Equal(OpinionType.Qualified, t.Audit.RecommendOpinion(e).Opinion);
        // an unqualified opinion against the recommendation needs a recorded justification
        var ex = Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.FormOpinion(e, new OpinionRequest { Opinion = OpinionType.Unqualified })));
        Assert.Contains("needs a justification", ex.Message);
        var r = t.Issue(e);
        Assert.Equal(OpinionType.Qualified, r.Opinion);
        Assert.False(e.Opinion!.Overridden);
        HasCommonParts(r);
        Assert.Contains("QUALIFIED OPINION", r.Text);
        Assert.Contains("BASIS FOR QUALIFIED OPINION", r.Text);
        Assert.Contains("except for the effects of the matter described in the Basis for Qualified Opinion section", r.Text);
        Assert.Contains("Revenue: 2500.00 (error)", r.Text);
        Assert.Contains("Uncorrected factual misstatement (error, revenue): 2500.00 USD. Revenue recognised for goods not yet delivered", r.Text);
    }

    [Fact]
    public void a_misstatement_can_be_material_by_nature_or_in_aggregate_and_trivial_ones_are_not_accumulated()
    {
        var t = Book(out var e);
        t.As(AuditTestBook.Senior, () =>
        {
            t.Audit.AddMisstatement(e, Material(10));                                       // below the clearly-trivial threshold of 15
            t.Audit.AddMisstatement(e, Material(120));
            t.Audit.AddMisstatement(e, Material(-110));                                     // no netting: 230 in aggregate
        });
        var s = t.Audit.GetMisstatementSummary(e);
        Assert.Equal(1, s.ClearlyTrivialCount);
        Assert.Equal(new Rational(230), s.UncorrectedTotal);
        Assert.False(s.Material);
        Assert.True(s.AggregateExceedsPerformanceMateriality);
        var rec = t.Audit.RecommendOpinion(e);
        Assert.Equal(OpinionType.Unqualified, rec.Opinion);
        Assert.Contains(rec.Reasons, x => x.Contains("performance materiality"));
        t.As(AuditTestBook.Senior, () => t.Audit.AddMisstatement(e, Material(80)));
        Assert.True(t.Audit.GetMisstatementSummary(e).AggregateMaterial);                   // 310 >= 300
        Assert.False(t.Audit.GetMisstatementSummary(e).AnyIndividuallyMaterial);
        Assert.Equal(OpinionType.Qualified, t.Audit.RecommendOpinion(e).Opinion);
        foreach (var m in e.Misstatements.ToList()) t.As(AuditTestBook.Senior, () => t.Audit.RemoveMisstatement(e, m.Id));
        // fraud of a small amount is material by its nature
        t.As(AuditTestBook.Senior, () => t.Audit.AddMisstatement(e, new Misstatement
        {
            Description = "Director's private expenses booked as supplies", Cause = MisstatementCause.Fraud, Classification = MisstatementClassification.InappropriateAccountingPolicy,
            Type = MisstatementType.Factual, Area = AccountArea.Expenses, Amount = 40, QualitativelyMaterial = true,
        }));
        rec = t.Audit.RecommendOpinion(e);
        Assert.Equal(OpinionType.Qualified, rec.Opinion);
        Assert.Contains("material by its nature", rec.Reasons[0]);
        Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.AddMisstatement(e, new Misstatement { Amount = 5 })), ErrorCode.InvalidArgument);
    }

    [Fact]
    public void adverse_opinion_states_the_nature_and_size_of_the_misstatement()
    {
        var t = Book(out var e);
        t.As(AuditTestBook.Senior, () => t.Audit.AddMisstatement(e, Material(20000)));
        Assert.Equal(OpinionType.Adverse, t.Audit.RecommendOpinion(e, misstatementsPervasive: true).Opinion);
        var ex = Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.FormOpinion(e, new OpinionRequest { MisstatementsPervasive = true })));
        Assert.Contains("nature and the size", ex.Message);
        Assert.Null(e.Opinion);
        var r = t.Issue(e, new OpinionRequest { MisstatementsPervasive = true, MisstatementNature = "Two thirds of recorded revenue relates to goods not delivered.", MisstatementSize = 20000 });
        Assert.Equal(OpinionType.Adverse, r.Opinion);
        HasCommonParts(r);
        Assert.Contains("ADVERSE OPINION", r.Text);
        Assert.Contains("BASIS FOR ADVERSE OPINION", r.Text);
        Assert.Contains("do not present fairly", r.Text);
        Assert.Contains("Nature of the misstatement: Two thirds of recorded revenue relates to goods not delivered.", r.Text);
        Assert.Contains("Size of the misstatement: 20000.00 USD, against materiality of 300.00 USD.", r.Text);
    }

    [Fact]
    public void qualified_opinion_for_a_scope_limitation_of_limited_significance()
    {
        var t = Book(out var e);
        var s = t.As(AuditTestBook.Senior, () => t.Audit.AddScopeLimitation(e, "The inventory count of the Lyon warehouse could not be attended.", AccountArea.Inventory, ScopeSignificance.Limited));
        Assert.Equal(OpinionType.QualifiedScopeLimitation, t.Audit.RecommendOpinion(e).Opinion);
        var r = t.Issue(e);
        Assert.Equal(OpinionType.QualifiedScopeLimitation, r.Opinion);
        HasCommonParts(r);
        Assert.Contains("QUALIFIED OPINION", r.Text);
        Assert.Contains("except for the possible effects of the matter", r.Text);
        Assert.Contains("We were unable to obtain sufficient appropriate audit evidence about the following: The inventory count of the Lyon warehouse could not be attended.", r.Text);
        Assert.Contains("Scope limitation (limited)", r.Text);
        Assert.False(s.Resolved);
    }

    [Fact]
    public void a_resolved_scope_limitation_no_longer_modifies_the_opinion()
    {
        var t = Book(out var e);
        var s = t.As(AuditTestBook.Senior, () => t.Audit.AddScopeLimitation(e, "Minutes not available.", AccountArea.Equity, ScopeSignificance.Pervasive, imposedByClient: true));
        Assert.Equal(OpinionType.Disclaimer, t.Audit.RecommendOpinion(e).Opinion);
        Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.ResolveScopeLimitation(e, s.Id, "")), ErrorCode.InvalidArgument);
        t.As(AuditTestBook.Senior, () => t.Audit.ResolveScopeLimitation(e, s.Id, "Minutes received on 14 February and inspected."));
        Assert.Equal(OpinionType.Unqualified, t.Audit.RecommendOpinion(e).Opinion);
    }

    [Fact]
    public void disclaimer_of_opinion_for_a_pervasive_scope_limitation_states_its_reasons()
    {
        var t = Book(out var e);
        t.As(AuditTestBook.Senior, () => t.Audit.AddScopeLimitation(e, "The accounting records of the second half-year were destroyed.", AccountArea.None, ScopeSignificance.Pervasive));
        Assert.Equal(OpinionType.Disclaimer, t.Audit.RecommendOpinion(e).Opinion);
        var ex = Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.FormOpinion(e)));
        Assert.Contains("must state its reasons", ex.Message);
        var r = t.Issue(e, new OpinionRequest { DisclaimerReasons = "We could not obtain evidence for transactions after 30 June." });
        Assert.Equal(OpinionType.Disclaimer, r.Opinion);
        HasCommonParts(r);
        Assert.Contains("DISCLAIMER OF OPINION", r.Text);
        Assert.Contains("BASIS FOR DISCLAIMER OF OPINION", r.Text);
        Assert.Contains("We were engaged to audit", r.Text);
        Assert.Contains("We do not express an opinion", r.Text);
        Assert.Contains("Reasons for the disclaimer: We could not obtain evidence for transactions after 30 June.", r.Text);
        Assert.DoesNotContain("In our opinion", r.Text);
    }

    [Fact]
    public void lack_of_independence_allows_only_a_disclaimer()
    {
        var t = Book(out var e);
        var threat = t.As(AuditTestBook.Partner, () => t.Audit.AddIndependenceThreat(e, IndependenceThreatType.FinancialInterest, "The engagement partner holds shares in the client."));
        Assert.True(e.Independence.Impaired);
        var rec = t.Audit.RecommendOpinion(e);
        Assert.Equal(OpinionType.Disclaimer, rec.Opinion);
        Assert.Contains("not independent", rec.Reasons[0]);
        var ex = Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.FormOpinion(e, new OpinionRequest { Opinion = OpinionType.Unqualified, OverrideJustification = "Shares are few." })));
        Assert.Contains("only a disclaimer", ex.Message);
        var d = t.As(AuditTestBook.Senior, () => t.Audit.FormOpinion(e, new OpinionRequest { DisclaimerReasons = "We are not independent of the entity." }));
        Assert.Equal(OpinionType.Disclaimer, d.Selected);
        var text = t.Audit.PreviewReport(e).Text;
        Assert.Contains("We are unable to declare our independence", text);
        Assert.Contains("Financial interest: The engagement partner holds shares in the client.", text);
        Assert.Contains("we are precluded from expressing an opinion", text);

        // with a safeguard the threat is disclosed and independence is restored
        t.As(AuditTestBook.Partner, () => t.Audit.SetSafeguard(e, threat.Id, "Shares sold before the engagement started; second partner review."));
        Assert.False(e.Independence.Impaired);
        Assert.Equal(OpinionType.Unqualified, t.Audit.RecommendOpinion(e).Opinion);
        var r = t.Issue(e);
        Assert.Equal(OpinionType.Unqualified, r.Opinion);
        Assert.Contains("Threats to independence identified and the safeguards applied: Financial interest", r.Text);
    }

    [Fact]
    public void the_auditor_may_override_the_recommendation_with_a_justification_that_goes_into_the_report()
    {
        var t = Book(out var e);
        t.As(AuditTestBook.Senior, () => t.Audit.AddMisstatement(e, Material(320)));
        var d = t.As(AuditTestBook.Senior, () => t.Audit.FormOpinion(e, new OpinionRequest
        {
            Opinion = OpinionType.Unqualified, OverrideJustification = "Misstatement is a timing difference reversing in January and does not affect users' decisions.",
        }));
        Assert.True(d.Overridden);
        Assert.Equal(OpinionType.Qualified, d.Recommended);
        Assert.Equal(OpinionType.Unqualified, d.Selected);
        Assert.Equal(AuditTestBook.Senior, d.FormedBy);
        var text = t.Audit.PreviewReport(e).Text;
        Assert.Contains("AUDITOR'S JUDGEMENT", text);
        Assert.Contains("timing difference reversing in January", text);
        // changing the facts withdraws the opinion
        t.As(AuditTestBook.Senior, () => t.Audit.SetMisstatementCorrected(e, e.Misstatements[0].Id));
        Assert.Null(e.Opinion);
        Assert.Contains(e.Trail, x => x.Action == "opinion.withdrawn");
        Fails(() => t.Audit.PreviewReport(e));
    }

    [Fact]
    public void the_opinion_needs_complete_evidence_and_answered_completion_checklists()
    {
        var t = new AuditTestBook();
        var e = t.NewEngagement();
        t.Plan(e);
        t.PhaseTwo(e);
        var ex = Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.FormOpinion(e)));
        Assert.Contains("Perform analytical procedures", ex.Message);
        t.PhaseThree(e);
        Assert.True(t.Audit.CheckEvidenceSufficiency(e).IsSufficient);
        var conclusion = AuditStepId.AccumulateEvidenceAndFormOverallConclusion;
        t.As(AuditTestBook.Senior, () => t.Audit.FormOpinion(e));
        var issues = t.Audit.GetCompletionIssues(e, conclusion);
        Assert.Contains(issues, i => i.StartsWith("Subsequent events:"));
        Assert.Contains(issues, i => i.StartsWith("Going concern:"));
        Assert.Contains(issues, i => i.StartsWith("Management representations:"));
        Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.CompleteStep(e, conclusion)));
        t.CompletionChecklists(e);
        // an unexpected answer needs a comment
        var q = e.GoingConcern[0];
        t.As(AuditTestBook.Senior, () => t.Audit.AnswerGoingConcern(e, q.Key, q.Expected == ChecklistAnswer.Yes ? ChecklistAnswer.No : ChecklistAnswer.Yes));
        Assert.Contains(t.Audit.GetCompletionIssues(e, conclusion), i => i.Contains("needs a comment"));
        t.As(AuditTestBook.Senior, () => t.Audit.AnswerGoingConcern(e, q.Key, q.Expected));
        Assert.Empty(t.Audit.GetCompletionIssues(e, conclusion));
        Assert.True(e.SubsequentEvents.Count >= 3 && e.GoingConcern.Count >= 3 && e.ManagementRepresentations.Count >= 3);
    }

    [Fact]
    public void an_unresolved_finding_or_unreviewed_procedure_makes_the_evidence_insufficient()
    {
        var t = new AuditTestBook(reconcile: false);
        t.Post(AuditTestBook.D(12, 30), "Sundry expense", new Rational(31415, 100), t.Supplies, t.Bank, doc: null, num: t.NextCheque());
        t.Reconcile(t.Bank, AuditTestBook.End, new DateOnly(2026, 1, 5));
        var e = t.NewEngagement();
        t.Plan(e);
        t.PhaseTwo(e);
        t.As(AuditTestBook.Senior, () =>
        {
            foreach (var a in t.Audit.RunAnalyticalProcedures(e).Where(a => a.Flagged).ToList()) t.Audit.ExplainFluctuation(e, a.Id, "Explained.");
        });
        t.Sign(e, AuditStepId.PerformAnalyticalProcedures);
        var s = t.Audit.CheckEvidenceSufficiency(e);
        Assert.False(s.IsSufficient);
        Assert.Contains(s.Issues, i => i.Contains("Finding not resolved: No supporting document (Vouching)"));
        Assert.Contains(s.Issues, i => i.StartsWith("Procedure not performed: BankConfirmation"));
        Assert.Contains(s.Issues, i => i.StartsWith("Procedure not reviewed: Vouching"));
        Assert.Contains(s.Issues, i => i.Contains("is not completed"));
    }

    [Fact]
    public void only_the_lead_auditor_issues_the_report_after_every_step_is_signed_off()
    {
        var t = Book(out var e);
        t.As(AuditTestBook.Senior, () => t.Audit.FormOpinion(e));
        var blockers = t.Audit.GetIssueBlockers(e);
        Assert.Contains(blockers, b => b.Contains("ccumulate evidence") && b.Contains("not completed"));
        Fails(() => t.As(AuditTestBook.Partner, () => t.Audit.IssueReport(e)));
        t.As(AuditTestBook.Senior, () => t.Audit.CompleteStep(e, AuditStepId.AccumulateEvidenceAndFormOverallConclusion, "Sufficient."));
        Assert.Contains(t.Audit.GetIssueBlockers(e), b => b.Contains("has not been reviewed"));
        Fails(() => t.As(AuditTestBook.Partner, () => t.Audit.IssueReport(e)));
        Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.CompleteStep(e, AuditStepId.IssueAuditReport)));
        t.As(AuditTestBook.Partner, () => t.Audit.ReviewStep(e, AuditStepId.AccumulateEvidenceAndFormOverallConclusion));
        Assert.Empty(t.Audit.GetIssueBlockers(e));
        var ex = Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.IssueReport(e)));
        Assert.Contains("Only the lead auditor", ex.Message);
        // the facts cannot change under a signed conclusion
        Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.AddMisstatement(e, Material())));
        var r = t.As(AuditTestBook.Partner, () => t.Audit.IssueReport(e, new DateOnly(2026, 2, 20)));
        Assert.Equal(new DateOnly(2026, 2, 20), r.ReportDate);
        Assert.Contains("Date: 2026-02-20", r.Text);
        Assert.Equal(StepStatus.Completed, e.Step(AuditStepId.IssueAuditReport).Status);
        Assert.Contains(e.Trail, x => x.Action == "report.issued" && x.User == AuditTestBook.Partner);
    }

    [Fact]
    public void a_suspected_contravention_blocks_the_report_until_reported_or_assessed()
    {
        var t = Book(out var e);
        var c1 = t.As(AuditTestBook.Senior, () => t.Audit.AddSuspectedContravention(e, "Dividends paid out of capital", "Corporations Act 2001 s 254T"));
        var c2 = t.As(AuditTestBook.Senior, () => t.Audit.AddSuspectedContravention(e, "Late lodgement of annual return", "Corporations Act 2001 s 319"));
        Assert.Equal(ContraventionStatus.Identified, c1.Status);
        Assert.Equal(AuditTestBook.Senior, c1.IdentifiedBy);
        Assert.Equal(new DateOnly(2026, 2, 16), c1.IdentifiedOn);
        t.As(AuditTestBook.Senior, () => t.Audit.FormOpinion(e));
        t.Sign(e, AuditStepId.AccumulateEvidenceAndFormOverallConclusion, "Sufficient.");
        var ex = Fails(() => t.As(AuditTestBook.Partner, () => t.Audit.IssueReport(e)));
        Assert.Contains("Suspected contravention not yet reported to ASIC", ex.Message);
        Assert.Equal(2, t.Audit.GetIssueBlockers(e).Count);
        t.As(AuditTestBook.Partner, () =>
        {
            t.Audit.AssessContravention(e, c1.Id, reportable: true, "Reasonable grounds to suspect a significant contravention.");
            t.Audit.AssessContravention(e, c2.Id, reportable: false, "Lodged within the extension granted; not significant.");
        });
        Assert.Single(t.Audit.GetIssueBlockers(e));                                         // reportable but not yet reported
        t.As(AuditTestBook.Partner, () => t.Audit.ReportContraventionToRegulator(e, c1.Id, new DateOnly(2026, 2, 16), "ASIC-2026-0042"));
        Assert.Equal(ContraventionStatus.ReportedToRegulator, c1.Status);
        Assert.Equal(AuditTestBook.Partner, c1.ReportedBy);
        Assert.Equal(ContraventionStatus.NotReportable, c2.Status);
        var r = t.As(AuditTestBook.Partner, () => t.Audit.IssueReport(e));
        Assert.Contains("We have reported the following suspected contravention(s) to ASIC: Dividends paid out of capital (Corporations Act 2001 s 254T), reported 2026-02-16, reference ASIC-2026-0042.", r.Text);
        Assert.DoesNotContain("Late lodgement", r.Text);
    }

    [Fact]
    public void an_issued_engagement_is_locked_and_the_report_is_tamper_evident()
    {
        var t = Book(out var e);
        var r = t.Issue(e);
        Assert.True(e.IsLocked);
        Assert.Equal(64, r.Hash.Length);
        Assert.True(t.Audit.VerifyReport(e));
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(r.Text))), r.Hash);
        int trail = e.Trail.Count;
        void Locked(Action a) => Fails(() => t.As(AuditTestBook.Partner, a), ErrorCode.ReadOnly);
        Locked(() => t.Audit.AddNote(e, AuditStepId.IssueAuditReport, "late"));
        Locked(() => t.Audit.ReopenStep(e, AuditStepId.PerformTestsOfControls, "again"));
        Locked(() => t.Audit.AddMisstatement(e, Material()));
        Locked(() => t.Audit.RunCastingCheck(e));
        Locked(() => t.Audit.UpdateEngagement(e, x => x.ClientName = "Other"));
        Locked(() => t.Audit.FormOpinion(e));
        Locked(() => t.Audit.IssueReport(e));
        Locked(() => t.Audit.AddSuspectedContravention(e, "x", "y"));
        Locked(() => t.Audit.ResolveFinding(e, Guid.NewGuid(), FindingDisposition.Dismissed, "x"));
        Locked(() => t.Audit.AddTeamMember(e, "junior", TeamRole.Staff));
        Assert.Equal(trail, e.Trail.Count);
        Assert.Equal("Widget Works Ltd", e.ClientName);
        // reading still works
        Assert.Equal(r.Text, t.Audit.PreviewReport(e, r.ReportDate).Text);
        // tampering with the stored text is detected
        e.Report!.Text = r.Text.Replace("present fairly", "do not present fairly");
        Assert.False(t.Audit.VerifyReport(e));
    }

    [Fact]
    public void the_management_letter_lists_control_deficiencies_with_recommendations()
    {
        var t = Book(out var e);
        t.As(AuditTestBook.Senior, () => t.Audit.AddControlDeficiency(e, new ControlDeficiency
        {
            Area = AccountArea.CashAndBank, Description = "Bank mandates still list a former director.", Implication = "Unauthorised payments are possible.", Recommendation = "Update the mandates.",
        }));
        var letter = t.Audit.GetManagementLetter(e);
        Assert.StartsWith("MANAGEMENT LETTER", letter);
        Assert.Contains("To the management of Widget Works Ltd", letter);
        Assert.Contains("1. [Cash and bank] Bank mandates still list a former director.", letter);
        Assert.Contains("Implication: Unauthorised payments are possible.", letter);
        Assert.Contains("Recommendation: Update the mandates.", letter);
        Assert.DoesNotContain("No control deficiencies came to our attention.", letter);
        Assert.Equal(letter, t.Issue(e).ManagementLetter);
    }

    [Fact]
    public void the_cash_basis_adds_a_basis_of_accounting_paragraph()
    {
        var t = Book(out var e);
        t.As(AuditTestBook.Partner, () => t.Audit.UpdateEngagement(e, x => { x.ReportingBasis = ReportingBasis.CashBasis; x.ReportingFramework = "the cash receipts and disbursements basis"; }));
        var r = t.Issue(e);
        Assert.Contains("BASIS OF ACCOUNTING", r.Text);
        Assert.Contains("cash basis of accounting", r.Text);
        Assert.Contains("in accordance with the cash receipts and disbursements basis", r.Text);
    }

    [Fact]
    public void working_papers_export_as_json()
    {
        var t = Book(out var e);
        t.Issue(e);
        var json = t.As(AuditTestBook.Partner, () => t.Audit.ExportWorkingPapers(e));
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal("audit-working-papers", root.GetProperty("format").GetString());
        Assert.Equal(13, root.GetProperty("workflow").GetArrayLength());
        Assert.Equal("Phase I: plan and design an audit approach", root.GetProperty("workflow")[0].GetProperty("phase").GetString());
        Assert.True(root.GetProperty("reportHashValid").GetBoolean());
        var eng = root.GetProperty("engagement");
        Assert.Equal("Widget Works Ltd", eng.GetProperty("clientName").GetString());
        Assert.Equal(13, eng.GetProperty("steps").GetArrayLength());
        Assert.Equal("Unqualified", eng.GetProperty("opinion").GetProperty("selected").GetString());
        Assert.True(eng.GetProperty("trail").GetArrayLength() > 50);
        Assert.True(eng.GetProperty("testResults").GetArrayLength() >= 20);
        Assert.Equal(e.Report!.Hash, eng.GetProperty("report").GetProperty("hash").GetString());
        Assert.True(root.GetProperty("misstatementSummary").TryGetProperty("materiality", out _));
    }

    // ---- regressions found by the interactive UI tests: texts for people must not show programmer names ----

    [Fact]
    public void enumeration_values_are_worded_for_readers()
    {
        Assert.Equal("Cash and bank", AuditText.Label(AccountArea.CashAndBank));
        Assert.Equal("Other assets", AuditText.Label(AccountArea.OtherAssets));
        Assert.Equal("Entity level", AuditText.Area(AccountArea.None));
        Assert.Equal("total revenue", AuditText.Phrase(MaterialityBenchmark.TotalRevenue));
        Assert.Equal("pre tax income", AuditText.Phrase(MaterialityBenchmark.PreTaxIncome));
        Assert.Equal("Non-audit services", AuditText.Label(IndependenceThreatType.NonAuditServices));
        Assert.Equal("Account reconciliations", AuditText.Label(AuditTest.AccountReconciliations));
        Assert.Equal("IT general controls", AuditText.Label(AuditTest.ITGeneralControls));
        Assert.Equal("IT general controls", AuditText.Phrase(AuditTest.ITGeneralControls));
        Assert.Equal("the members of Widget Works Ltd", AuditText.AfterTo("The members of Widget Works Ltd"));
        Assert.Equal("Theodora Holdings plc", AuditText.AfterTo("Theodora Holdings plc"));
    }

    [Fact]
    public void the_report_the_plan_and_the_management_letter_show_no_raw_enumeration_names()
    {
        var t = Book(out var e);
        var threat = t.As(AuditTestBook.Partner, () => t.Audit.AddIndependenceThreat(e, IndependenceThreatType.NonAuditServices, "Tax compliance services"));
        t.As(AuditTestBook.Partner, () => t.Audit.SetSafeguard(e, threat.Id, "Separate team"));
        t.As(AuditTestBook.Senior, () => t.Audit.AddControlDeficiency(e, new ControlDeficiency
        {
            Area = AccountArea.OtherLiabilities, Description = "Accruals are not reviewed.", Implication = "Liabilities may be incomplete.", Recommendation = "Review accruals monthly.",
        }));
        t.As(AuditTestBook.Senior, () => t.Audit.FormOpinion(e));

        string report = t.Audit.PreviewReport(e).Text;
        string letter = t.Audit.GetManagementLetter(e);
        string plan = e.Plan is { } p ? p.Scope + " " + p.Approach : "";

        Assert.Contains("To the members of Widget Works Ltd", report);
        Assert.DoesNotContain("To The members", report);
        Assert.Contains("Non-audit services (Tax compliance services) - Separate team", report);
        if (e.Materiality is { } m) Assert.Contains($"% of {AuditText.Phrase(m.Benchmark)})", report);
        Assert.Contains("[Other liabilities] Accruals are not reviewed.", letter);

        // no compound enumeration name (two capitalised words run together) of these types appears anywhere
        var raw = new[] { typeof(AccountArea), typeof(MaterialityBenchmark), typeof(IndependenceThreatType), typeof(AuditTest), typeof(MisstatementClassification) }
            .SelectMany(Enum.GetNames).Where(n => n.Skip(1).Any(char.IsUpper)).Distinct().ToList();
        foreach (string text in new[] { report, letter, plan })
            foreach (string name in raw)
                Assert.DoesNotContain(name, text);

        // the common-size analytics label an area in words (shown in the step 10 table)
        var items = e.Analytics;
        Assert.Contains(items, i => i.Test == AuditTest.CommonSizeAnalysis);
        Assert.All(items.Where(i => i.Test == AuditTest.CommonSizeAnalysis), i => Assert.StartsWith(AuditText.Label(i.Area) + " as % of ", i.Label));
    }
}
