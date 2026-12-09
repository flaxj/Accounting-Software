using AccountingSoftware.Core;

namespace AccountingSoftware.Audit.Tests;

public class WorkflowTests
{
    private static AccountingException Fails(Action a, ErrorCode code = ErrorCode.InvalidState)
    {
        var ex = Assert.Throws<AccountingException>(a);
        Assert.Equal(code, ex.Code);
        return ex;
    }

    [Fact]
    public void the_workflow_has_the_articles_four_phases_and_steps_in_order()
    {
        Assert.Equal(13, AuditWorkflow.Steps.Count);
        Assert.Equal(new[] { 6, 3, 2, 2 }, Enum.GetValues<AuditPhase>().Select(p => AuditWorkflow.Steps.Count(s => s.Phase == p)));
        Assert.Equal("Phase I: plan and design an audit approach", AuditWorkflow.PhaseTitle(AuditPhase.PhaseI));
        Assert.Equal("Phase IV: complete the audit and issue an audit report", AuditWorkflow.PhaseTitle(AuditPhase.PhaseIV));
        Assert.Equal("Accept client and perform initial planning", AuditWorkflow.Steps[0].Title);
        Assert.Equal("Issue audit report", AuditWorkflow.Steps[^1].Title);
        Assert.Equal(AuditWorkflow.Steps.Select(s => (int)s.Step).OrderBy(x => x), AuditWorkflow.Steps.Select(s => (int)s.Step));
        Assert.Equal(14, Enum.GetValues<EvidenceMethod>().Length);
        Assert.Equal(7, Enum.GetValues<UnderstandingArea>().Length);         // the article lists six items; its first one is split in two
        Assert.Equal(3, Enum.GetValues<MisstatementClassification>().Length);
    }

    [Fact]
    public void a_new_engagement_starts_with_all_steps_not_started_and_the_creator_as_lead_auditor()
    {
        var t = new AuditTestBook();
        var e = t.NewEngagement();
        Assert.Equal(AuditTestBook.Partner, e.LeadAuditor);
        Assert.All(e.Steps, s => Assert.Equal(StepStatus.NotStarted, s.Status));
        Assert.Equal(7, e.Understanding.Count);
        Assert.Equal(new DateOnly(2024, 1, 1), e.PriorPeriodStart);
        Assert.Equal(new DateOnly(2024, 12, 31), e.PriorPeriodEnd);
        Assert.Contains(e.RiskAssessments, r => r.Area == AccountArea.CashAndBank && r.InScope);
        Assert.Contains(e.RiskAssessments, r => r.Area == AccountArea.Inventory && !r.InScope);
        Assert.Same(e, t.Audit.Engagements.Get(e.Id));
        Assert.Equal(ErrorCode.InvalidArgument, Assert.Throws<AccountingException>(() => t.Audit.CreateEngagement("", AuditTestBook.Start, AuditTestBook.End)).Code);
    }

    [Fact]
    public void steps_cannot_be_started_out_of_order()
    {
        var t = new AuditTestBook();
        var e = t.NewEngagement();
        Assert.NotEmpty(t.Audit.GetBlockers(e, AuditStepId.UnderstandClientBusinessAndIndustry));
        Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.StartStep(e, AuditStepId.UnderstandClientBusinessAndIndustry)));
        Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.DocumentUnderstanding(e, UnderstandingArea.ExternalEnvironment, "x")));
        Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.RunCastingCheck(e)));
        Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.RunAnalyticalProcedures(e)));
        Fails(() => t.As(AuditTestBook.Partner, () => t.Audit.IssueReport(e)));
        Assert.Equal(StepStatus.NotStarted, e.Step(AuditStepId.UnderstandClientBusinessAndIndustry).Status);
    }

    [Fact]
    public void a_step_cannot_be_completed_until_its_work_is_done()
    {
        var t = new AuditTestBook();
        var e = t.NewEngagement();
        var ex = Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.CompleteStep(e, AuditStepId.AcceptClientAndPerformInitialPlanning)));
        Assert.Contains("engagement letter", ex.Message);
        Assert.Contains("independence declaration", ex.Message);
        Assert.Equal(StepStatus.InProgress, e.Step(AuditStepId.AcceptClientAndPerformInitialPlanning).Status);
        // only the lead auditor declares independence; the client cannot be accepted before
        Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.DeclareIndependence(e)));
        Fails(() => t.As(AuditTestBook.Partner, () => t.Audit.AcceptClient(e)));
        t.Accept(e);
        Assert.True(e.Step(AuditStepId.AcceptClientAndPerformInitialPlanning).IsSignedOff);
        Assert.True(e.Acceptance.Accepted);
        Assert.Contains("no contraventions of the auditor independence requirements", e.Independence.Statement);

        // step 2 needs all seven sub-areas
        t.As(AuditTestBook.Senior, () => t.Audit.DocumentUnderstanding(e, UnderstandingArea.ExternalEnvironment, "Retail sector."));
        Assert.Equal(6, t.Audit.GetCompletionIssues(e, AuditStepId.UnderstandClientBusinessAndIndustry).Count);
        Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.CompleteStep(e, AuditStepId.UnderstandClientBusinessAndIndustry)));
    }

    [Fact]
    public void the_reviewer_must_differ_from_the_preparer_and_be_on_the_team()
    {
        var t = new AuditTestBook();
        var e = t.NewEngagement();
        t.As(AuditTestBook.Senior, () =>
        {
            foreach (var q in e.Acceptance.Checklist.ToList()) t.Audit.AnswerAcceptance(e, q.Key, ChecklistAnswer.Yes);
            t.Audit.RecordEngagementLetter(e, new DateOnly(2026, 1, 20), "EL-1");
        });
        t.As(AuditTestBook.Partner, () => { t.Audit.DeclareIndependence(e); t.Audit.AcceptClient(e); });
        var step = AuditStepId.AcceptClientAndPerformInitialPlanning;
        Fails(() => t.As(AuditTestBook.Partner, () => t.Audit.ReviewStep(e, step)));                 // not completed yet
        t.As(AuditTestBook.Senior, () => t.Audit.CompleteStep(e, step));
        Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.ReviewStep(e, step)));                  // preparer cannot review
        Fails(() => t.As("stranger", () => t.Audit.ReviewStep(e, step)));                            // not on the team
        t.As(AuditTestBook.Partner, () => t.Audit.ReviewStep(e, step));
        var s = e.Step(step);
        Assert.Equal(AuditTestBook.Senior, s.PreparedBy);
        Assert.Equal(AuditTestBook.Partner, s.ReviewedBy);
        Assert.Equal(t.Clock.Now, s.ReviewedAt);
        // a completed step is closed for further work
        Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.AnswerAcceptance(e, "fees", ChecklistAnswer.No, "x")));
        Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.AddNote(e, step, "late note")));
    }

    [Fact]
    public void an_unexpected_checklist_answer_needs_a_comment()
    {
        var t = new AuditTestBook();
        var e = t.NewEngagement();
        t.As(AuditTestBook.Senior, () =>
        {
            foreach (var q in e.Acceptance.Checklist.ToList()) t.Audit.AnswerAcceptance(e, q.Key, ChecklistAnswer.Yes);
            t.Audit.AnswerAcceptance(e, "fees", ChecklistAnswer.No);
        });
        Assert.Contains(t.Audit.GetCompletionIssues(e, AuditStepId.AcceptClientAndPerformInitialPlanning), i => i.Contains("needs a comment"));
        t.As(AuditTestBook.Senior, () => t.Audit.AnswerAcceptance(e, "fees", ChecklistAnswer.No, "Fees are 40% of firm income; second partner review added."));
        Assert.DoesNotContain(t.Audit.GetCompletionIssues(e, AuditStepId.AcceptClientAndPerformInitialPlanning), i => i.Contains("needs a comment"));
    }

    [Fact]
    public void working_papers_hold_notes_evidence_with_method_and_conclusions()
    {
        var t = new AuditTestBook();
        var e = t.NewEngagement();
        var step = AuditStepId.AcceptClientAndPerformInitialPlanning;
        var txn = t.Book.Transactions[0];
        t.As(AuditTestBook.Senior, () =>
        {
            t.Audit.AddNote(e, step, "Met the finance director.");
            t.Audit.AddEvidence(e, step, new EvidenceItem
            {
                Method = EvidenceMethod.Inquiry, Description = "Inquiry of predecessor auditor", DocumentReferences = { "wp/A-10.pdf" },
                TransactionIds = { txn.Id }, AccountIds = { t.Bank.Id }, ObtainedFrom = "Predecessor & Co",
            });
            t.Audit.SetConclusion(e, step, "Client can be accepted.");
        });
        var s = e.Step(step);
        Assert.Equal(StepStatus.InProgress, s.Status);
        Assert.Equal("Met the finance director.", s.Notes.Single().Text);
        Assert.Equal(AuditTestBook.Senior, s.Notes.Single().User);
        var ev = s.Evidence.Single();
        Assert.Equal(EvidenceMethod.Inquiry, ev.Method);
        Assert.Equal(AuditTestBook.Senior, ev.RecordedBy);
        Assert.Equal(new DateOnly(2026, 2, 16), ev.ObtainedOn);
        Assert.Equal("Client can be accepted.", s.Conclusion);
        t.As(AuditTestBook.Senior, () => t.Audit.RemoveEvidence(e, step, ev.Id));
        Assert.Empty(s.Evidence);
        Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.AddEvidence(e, step, new EvidenceItem())), ErrorCode.InvalidArgument);
    }

    [Fact]
    public void the_audit_trail_records_who_did_what_and_mirrors_into_the_kernel_journal()
    {
        var t = new AuditTestBook();
        var e = t.NewEngagement();
        t.Accept(e);
        var trail = t.Audit.GetAuditTrail(e);
        Assert.Equal("engagement.created", trail[0].Action);
        Assert.Equal(AuditTestBook.Partner, trail[0].User);
        Assert.Contains(trail, x => x.Action == "independence.declared" && x.User == AuditTestBook.Partner);
        Assert.Contains(trail, x => x.Action == "step.completed" && x.User == AuditTestBook.Senior && x.Step == AuditStepId.AcceptClientAndPerformInitialPlanning);
        Assert.Contains(trail, x => x.Action == "step.reviewed" && x.User == AuditTestBook.Partner);
        Assert.Equal(Enumerable.Range(1, trail.Count), trail.Select(x => x.Sequence));
        Assert.Contains(t.Book.Journal.Entries, j => j.Category == AuditModule.JournalCategory && j.EntityId == e.Id && j.User == AuditTestBook.Senior);
    }

    [Fact]
    public void tests_of_controls_can_be_skipped_only_when_control_risk_is_kept_at_maximum()
    {
        var t = new AuditTestBook();
        var e = t.NewEngagement();
        t.Plan(e, relyOnControls: true);
        Assert.Contains(e.Program, p => p.Nature == ProcedureNature.TestOfControls);
        var ex = Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.MarkNotApplicable(e, AuditStepId.PerformTestsOfControls, "no time")));
        Assert.Contains("maximum", ex.Message);
        Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.MarkNotApplicable(e, AuditStepId.PerformSubstantiveTestsOfTransactions, "skip")));
        Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.MarkNotApplicable(e, AuditStepId.PerformTestsOfControls, " ")), ErrorCode.InvalidArgument);

        var before = e.Risk(AccountArea.Revenue)!;
        var (pdrBefore, extentBefore) = (before.PlannedDetectionRisk!.Value, before.Extent!.Value);
        int sampleBefore = e.Program.First(p => p.Test == AuditTest.DetailSampling && p.Area == AccountArea.Revenue).SampleSize!.Value;

        // deciding not to rely on controls raises the substantive extent automatically and skips the step
        t.As(AuditTestBook.Senior, () => t.Audit.SkipTestsOfControls(e, "Substantive approach is more efficient."));
        var after = e.Risk(AccountArea.Revenue)!;
        Assert.Equal(StepStatus.NotApplicable, e.Step(AuditStepId.PerformTestsOfControls).Status);
        Assert.Equal("Substantive approach is more efficient.", e.Step(AuditStepId.PerformTestsOfControls).NotApplicableReason);
        Assert.Equal(RiskLevel.Maximum, after.EffectiveControlRisk);
        Assert.True(after.PlannedDetectionRisk!.Value < pdrBefore);
        Assert.True(after.Extent!.Value > extentBefore);
        Assert.True(e.Program.First(p => p.Test == AuditTest.DetailSampling && p.Area == AccountArea.Revenue).SampleSize!.Value > sampleBefore);
        Assert.DoesNotContain(e.Program, p => p.Nature == ProcedureNature.TestOfControls);
        Assert.Equal(SubstantiveApproach.TestsOfDetailsEmphasis, after.Approach);
        // the next step no longer waits for tests of controls
        Assert.DoesNotContain(t.Audit.GetBlockers(e, AuditStepId.AssessLikelihoodOfMisstatementInFinancialStatements), b => b.Contains("tests of controls"));
    }

    [Fact]
    public void reopening_a_step_clears_sign_offs_and_reopens_the_completed_steps_that_depend_on_it()
    {
        var t = new AuditTestBook();
        var e = t.NewEngagement();
        t.Plan(e);
        var materiality = AuditStepId.SetMaterialityAndAssessAcceptedAuditRiskAndInherentRisk;
        Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.ReopenStep(e, materiality, "")), ErrorCode.InvalidArgument);
        Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.ReopenStep(e, AuditStepId.PerformTestsOfControls, "not done yet")));
        t.As(AuditTestBook.Partner, () => t.Audit.ReopenStep(e, materiality, "Revenue figure was restated."));

        var s = e.Step(materiality);
        Assert.Equal(StepStatus.InProgress, s.Status);
        Assert.Null(s.PreparedBy); Assert.Null(s.ReviewedBy);
        Assert.Equal(1, s.ReopenCount);
        Assert.Equal("Revenue figure was restated.", s.LastReopenReason);
        // later Phase I steps depend on it and are re-opened; earlier ones stay signed
        Assert.Equal(StepStatus.InProgress, e.Step(AuditStepId.DevelopOverallAuditPlanAndAuditProgram).Status);
        Assert.Equal(StepStatus.InProgress, e.Step(AuditStepId.UnderstandInternalControlAndAssessControlRisk).Status);
        Assert.True(e.Step(AuditStepId.AssessClientBusinessRisk).IsSignedOff);
        // work on a dependent step is blocked until the re-opened step is completed again
        Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.GeneratePlanAndProgram(e)));
        Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.RunCastingCheck(e)));
        t.As(AuditTestBook.Senior, () => t.Audit.SetMateriality(e, MaterialityBenchmark.TotalRevenue, 2));
        t.Sign(e, materiality);
        t.Sign(e, AuditStepId.UnderstandInternalControlAndAssessControlRisk);
        t.As(AuditTestBook.Senior, () => t.Audit.GeneratePlanAndProgram(e));
        t.Sign(e, AuditStepId.DevelopOverallAuditPlanAndAuditProgram);
        t.As(AuditTestBook.Senior, () => t.Audit.RunCastingCheck(e));
        Assert.Contains(e.Trail, x => x.Action == "step.reopened" && x.User == AuditTestBook.Partner);
    }

    [Fact]
    public void the_engagement_never_modifies_ledger_data()
    {
        var t = new AuditTestBook();
        t.CloseForAudit();
        string Ledger() => string.Join("|", t.Book.Transactions.Select(x => $"{x.Id}:{x.PostedDate}:{x.Description}:{x.ApprovedBy}:{x.ModifiedAt:O}:" + string.Join(",", x.Splits.Select(s => $"{s.Account!.Id}={s.Amount}/{s.Value}/{s.ReconcileState}"))))
                          + "#" + string.Join("|", t.Book.Accounts.Select(a => $"{a.Id}:{a.Balance}:{a.ModifiedAt:O}:{a.Slots.Count}"));
        var before = Ledger();
        int transactionJournal = t.Book.Journal.Entries.Count(j => j.TransactionId is not null);
        var e = t.ReadyForOpinion();
        t.Issue(e);
        Assert.Equal(before, Ledger());
        Assert.Equal(transactionJournal, t.Book.Journal.Entries.Count(j => j.TransactionId is not null));
    }
}
