using AccountingSoftware.Business;
using AccountingSoftware.Core;

namespace AccountingSoftware.Audit.Tests;

/// <summary>Regression tests for the findings of the independent review of the Audit module.</summary>
public class ReviewRegressionTests
{
    private const string Senior = AuditTestBook.Senior, Partner = AuditTestBook.Partner, Admin = AuditTestBook.Admin;
    private const AuditStepId Plan = AuditStepId.DevelopOverallAuditPlanAndAuditProgram, Controls = AuditStepId.PerformTestsOfControls,
        Details = AuditStepId.PerformTestsOfDetailsOfBalances, Conclusion = AuditStepId.AccumulateEvidenceAndFormOverallConclusion;

    private static AuditEngagement Ready(AuditTestBook t)
    {
        var e = t.NewEngagement();
        t.Plan(e);
        t.PhaseTwo(e);
        return e;
    }

    private static AccountingException Fails(Action a, ErrorCode code = ErrorCode.InvalidState)
    {
        var ex = Assert.Throws<AccountingException>(a);
        Assert.Equal(code, ex.Code);
        return ex;
    }

    private static AuditEngagement Reload(AuditTestBook t, AuditEngagement e) =>
        BookSerializer.Deserialize(BookSerializer.Serialize(t.Book), new ManualClock(t.Clock.Now)).Audit().Engagements.Get(e.Id);

    // ------------------------------------------------------------------ accumulation is part of step 12

    [Fact]
    public void a_finding_resolved_as_a_misstatement_reaches_the_opinion_without_an_explicit_accumulation()
    {
        var t = new AuditTestBook();
        var e = Ready(t);
        t.PhaseThree(e);
        t.As(Senior, () =>
        {
            t.Audit.ReopenStep(e, Details, "Vendor statement received late.");
            t.Audit.ReconcileVendorStatement(e, t.Depot, 5000);                     // the vendor says 5,000 is owed, the books say nothing
        });
        var f = Assert.Single(e.FindingsOf(AuditTest.VendorStatementReconciliation));
        t.As(Senior, () => t.Audit.ResolveFinding(e, f.Id, FindingDisposition.Misstatement, "Unrecorded bills."));
        // the misstatement is in the summary at once: AccumulateMisstatements is never called in this test
        var m = Assert.Single(e.Misstatements);
        Assert.Equal(f.Id, m.SourceFindingId);
        Assert.Equal(new Rational(5000), m.Amount.Abs());
        t.Sign(e, Details);
        t.As(Partner, () => t.Audit.ReviewAllProcedures(e));
        t.CompletionChecklists(e);
        Assert.True(t.Audit.CheckEvidenceSufficiency(e).IsSufficient);
        Assert.Equal(OpinionType.Qualified, t.Audit.RecommendOpinion(e).Opinion);

        // stale data (a summary that lost the misstatement) is reported, and forming the opinion accumulates again
        e.Misstatements.Clear();
        Assert.Contains(t.Audit.CheckEvidenceSufficiency(e).Issues, i => i.Contains("not in the summary of identified misstatements"));
        var opinion = t.As(Senior, () => t.Audit.FormOpinion(e));
        Assert.Equal(OpinionType.Qualified, opinion.Selected);
        Assert.Equal(new Rational(5000), t.Audit.GetMisstatementSummary(e).UncorrectedFactual);
        Assert.Contains("5000.00", t.Audit.PreviewReport(e).Text);

        // a finding that is no longer a misstatement leaves the summary
        t.As(Senior, () => t.Audit.ResolveFinding(e, f.Id, FindingDisposition.Explained, "Statement was for another entity."));
        Assert.Empty(e.Misstatements);
        Assert.Null(e.Opinion);
    }

    // ------------------------------------------------------------------ reliance on controls needs tests of controls

    [Fact]
    public void control_risk_goes_to_maximum_when_the_tests_of_controls_are_not_performed()
    {
        var t = new AuditTestBook();
        var e = t.NewEngagement();
        t.Plan(e);
        var tests = e.Program.Where(p => p.Nature == ProcedureNature.TestOfControls).ToList();
        Assert.Equal(4, tests.Count);
        var risk = e.Risk(AccountArea.Expenses)!;
        var pdr = risk.PlannedDetectionRisk!.Value;
        Assert.Equal(RiskLevel.Low, risk.EffectiveControlRisk);
        Assert.Contains(t.Audit.GetCompletionIssues(e, Controls), i => i.Contains("Reliance on controls is planned for Expenses"));

        // the signed program cannot lose its tests of controls
        Fails(() => t.As(Senior, () => t.Audit.RemoveProcedure(e, tests[0].Id)));
        Fails(() => t.As(Senior, () => t.Audit.UpdateProcedure(e, tests[0].Id, p => p.Description = "skip")));
        Assert.Equal(4, e.Program.Count(p => p.Nature == ProcedureNature.TestOfControls));

        t.As(Senior, () => { foreach (var p in tests) t.Audit.MarkProcedureNotPerformed(e, p.Id, "No access to the approval records.", ScopeSignificance.Limited); });
        Assert.All(e.RiskAssessments.Where(r => r.InScope), r => Assert.Equal(RiskLevel.Maximum, r.EffectiveControlRisk));
        Assert.True(risk.PlannedDetectionRisk!.Value < pdr);                         // more substantive evidence is required
        Assert.Equal(SubstantiveApproach.TestsOfDetailsEmphasis, risk.Approach);
        Assert.Equal(4, e.ScopeLimitations.Count);
        t.As(Senior, () => t.Audit.CompleteStep(e, Controls));                       // nothing is relied on any more
    }

    [Fact]
    public void removing_a_test_of_controls_from_the_open_plan_gives_up_the_reliance()
    {
        var t = new AuditTestBook();
        var e = t.NewEngagement();
        t.Plan(e);
        t.As(Senior, () => t.Audit.ReopenStep(e, Plan, "Program to be revised."));
        var p = e.Program.First(x => x.Test == AuditTest.SegregationOfDuties);
        t.As(Senior, () => t.Audit.RemoveProcedure(e, p.Id));
        Assert.All(e.RiskAssessments.Where(r => r.InScope), r => Assert.Equal(RiskLevel.Maximum, r.EffectiveControlRisk));
        Assert.Contains(t.Audit.GetCompletionIssues(e, Plan), i => i.Contains("no test of controls SegregationOfDuties"));
        Fails(() => t.As(Senior, () => t.Audit.CompleteStep(e, Plan)));
        t.As(Senior, () => t.Audit.GeneratePlanAndProgram(e));                       // regenerating restores the test and the planned reliance
        Assert.Equal(RiskLevel.Low, e.Risk(AccountArea.Expenses)!.EffectiveControlRisk);
    }

    [Fact]
    public void skipping_the_tests_of_controls_is_refused_without_side_effects_once_they_were_performed()
    {
        var t = new AuditTestBook();
        var e = t.NewEngagement();
        t.Plan(e);
        t.As(Senior, () => t.Audit.RunTestsOfControls(e));
        int trail = e.Trail.Count;
        Fails(() => t.As(Senior, () => t.Audit.SkipTestsOfControls(e, "Changed our mind.")));
        Assert.Equal(trail, e.Trail.Count);
        Assert.DoesNotContain(e.Trail, x => x.Action == "controls.no-reliance");
        Assert.All(e.RiskAssessments.Where(r => r.InScope), r =>
        {
            Assert.True(r.PlanToRelyOnControls);
            Assert.Equal(RiskLevel.Low, r.EffectiveControlRisk);
        });
        Assert.Equal(StepStatus.InProgress, e.Step(Controls).Status);
    }

    // ------------------------------------------------------------------ entity-level control failures are not diluted

    [Fact]
    public void a_missing_period_lock_fails_the_it_general_controls_however_many_transactions_are_clean()
    {
        var t = new AuditTestBook();
        var e = t.NewEngagement();
        t.Plan(e);
        var clean = t.As(Senior, () => t.Audit.RunITGeneralControlsTest(e));
        Assert.True(clean.ControlEffective);

        t.As(Admin, () => t.Book.AutoReadOnlyDays = 0);
        var r = t.As(Senior, () => t.Audit.RunITGeneralControlsTest(e));
        Assert.Single(e.FindingsOf(AuditTest.ITGeneralControls), f => f.Kind == "no-period-lock");
        Assert.True(r.PopulationCount > 30);                                         // 1 / n would be far below the tolerable 5 %
        Assert.False(r.ControlEffective);
        Assert.Contains("no period lock is configured", r.Conclusion);
        Assert.Contains("cannot be relied on", r.Conclusion);
        Assert.Equal(r.Conclusion, e.Program.Single(p => p.Test == AuditTest.ITGeneralControls).ResultSummary);
        Assert.All(e.RiskAssessments.Where(x => x.InScope), x => Assert.Equal(RiskLevel.Maximum, x.EffectiveControlRisk));
    }

    [Fact]
    public void a_read_only_override_fails_the_it_general_controls_and_per_transaction_attributes_are_rated_separately()
    {
        var t = new AuditTestBook();
        var e = t.NewEngagement();
        t.Plan(e);
        var old = t.Book.Transactions.First(x => x.Description == "Rent" && x.PostedDate.Month == 3);
        t.As(AuditTestBook.Clerk, () => old.Edit(x => x.Description = "Rent (changed)", overrideReadOnly: true));
        var r = t.As(Senior, () => t.Audit.RunITGeneralControlsTest(e));
        Assert.Contains(e.FindingsOf(AuditTest.ITGeneralControls), f => f.Kind == "read-only-override");
        Assert.False(r.ControlEffective);
        Assert.Equal(Rational.Zero, r.DeviationRate);                                // no closed-period or backdated entry among the transactions
        Assert.Contains("backdated entries: 0 of", r.Conclusion);
    }

    [Fact]
    public void a_single_user_book_fails_segregation_of_duties_even_with_many_clean_parties()
    {
        var t = new AuditTestBook(withActivity: false);
        for (int month = 1; month <= 12; month++)
        {
            t.Post(AuditTestBook.D(month, 3), "Cash sale", 2500, t.Bank, t.Sales, approver: null);
            t.Post(AuditTestBook.D(month, 5), "Rent", 1000, t.Rent, t.Bank, approver: null);
        }
        // twenty customers (created by the administrator) invoiced by the clerk: none of them is a deviation
        for (int i = 1; i <= 20; i++)
        {
            var customer = t.As(Admin, () => t.Biz.Save(new Customer { Name = $"Customer {i:00}" }));
            t.Invoice(customer, "Widget", 1, 25, AuditTestBook.D(12, 10), approver: null);
        }
        var e = t.NewEngagement();
        t.Plan(e);
        var r = t.As(Senior, () => t.Audit.RunSegregationOfDutiesTest(e));
        Assert.Single(e.FindingsOf(AuditTest.SegregationOfDuties), f => f.Kind == "single-user");
        Assert.Equal(1, r.ExceptionCount);
        Assert.True(r.PopulationCount >= 21);                                        // pooled: 1 / 21 = 4.8 % would have passed
        Assert.False(r.ControlEffective);
        Assert.Contains("one user without independent approval", r.Conclusion);
        Assert.Equal(RiskLevel.Maximum, e.Risk(AccountArea.Revenue)!.EffectiveControlRisk);
    }

    // ------------------------------------------------------------------ hard close: interim balances and roll-forward testing

    [Fact]
    public void the_roll_forward_detects_changes_to_the_interim_period_and_requires_testing_of_its_movements()
    {
        var t = new AuditTestBook(reconcile: false);
        var unsupported = t.Post(AuditTestBook.D(11, 12), "Sundry purchase", 800, t.Supplies, t.Bank, doc: null, num: t.NextCheque());
        t.Reconcile(t.Bank, AuditTestBook.End, new DateOnly(2026, 1, 5));
        var interim = new DateOnly(2025, 9, 30);
        var e = t.NewEngagement();
        t.As(Partner, () => t.Audit.UpdateEngagement(e, x => x.InterimDate = interim));
        t.Plan(e);
        Assert.Empty(e.InterimBalances);
        t.PhaseTwo(e);
        // the balances audited at the interim date are fixed when the interim work is signed
        Assert.Equal(t.Bank.GetBalanceAsOf(interim), e.InterimBalances.Single(b => b.AccountId == t.Bank.Id).Balance);
        Assert.Contains(e.Trail, x => x.Action == "interim-balances.captured");

        // after the interim work an entry is slipped into the interim period
        t.As(Admin, () => t.Book.AutoReadOnlyDays = 0);
        t.Post(AuditTestBook.D(8, 14), "Late August expense", 1500, t.Supplies, t.Bank, enteredOn: new DateOnly(2026, 2, 17));

        var lines = t.As(Senior, () => t.Audit.PerformRollForward(e));
        var supplies = lines.Single(l => l.AccountId == t.Supplies.Id);
        Assert.True(supplies.InterimBalanceCaptured);
        Assert.Equal(new Rational(1500), supplies.Difference);
        Assert.True(supplies.NeedsTesting);
        Assert.False(supplies.Tested);
        var differences = e.FindingsOf(AuditTest.RollForward).Where(f => f.Kind == "roll-forward-difference").ToList();
        Assert.Equal(new[] { t.Bank.Id, t.Supplies.Id }.OrderBy(x => x), differences.Select(f => f.AccountId!.Value).OrderBy(x => x));
        Assert.All(lines.Where(l => l.AccountId != t.Bank.Id && l.AccountId != t.Supplies.Id), l => Assert.True(l.Difference.IsZero));
        Assert.Contains(t.Audit.GetCompletionIssues(e, Details), i => i.Contains("Roll-forward movements not tested: Expenses:Supplies"));

        // the movements of the roll-forward period are vouched
        lines = t.As(Senior, () => t.Audit.RunRollForwardTesting(e));
        supplies = lines.Single(l => l.AccountId == t.Supplies.Id);
        Assert.True(supplies.Tested);
        Assert.Equal(4, supplies.TransactionsTested);                                // three bills and the sundry purchase
        Assert.Equal(1, supplies.UnsupportedCount);
        Assert.Contains(e.FindingsOf(AuditTest.RollForward), f => f.Kind == "roll-forward-unsupported" && f.TransactionId == unsupported.Id && f.AccountId == t.Supplies.Id);
        Assert.Equal(2, e.FindingsOf(AuditTest.RollForward).Count(f => f.Kind == "roll-forward-difference"));   // kept by the re-run
        Assert.DoesNotContain(t.Audit.GetCompletionIssues(e, Details), i => i.Contains("Roll-forward movements not tested"));
        Assert.All(lines.Where(l => l.NeedsTesting), l => Assert.True(l.Tested));
        Assert.DoesNotContain(lines, l => l.AccountId == t.Capital.Id && l.NeedsTesting);
        Assert.Contains("without support", e.Result(AuditTest.RollForward)!.Conclusion);

        var x = Reload(t, e);
        Assert.Equal(e.InterimBalances.Select(b => (b.AccountId, b.AsOf, b.Balance, b.CapturedBy)), x.InterimBalances.Select(b => (b.AccountId, b.AsOf, b.Balance, b.CapturedBy)));
        Assert.Equal(e.RollForward.Select(l => (l.AccountId, l.Difference, l.InterimBalanceCaptured, l.Tested, l.TransactionsTested, l.UnsupportedCount)),
                     x.RollForward.Select(l => (l.AccountId, l.Difference, l.InterimBalanceCaptured, l.Tested, l.TransactionsTested, l.UnsupportedCount)));
    }

    // ------------------------------------------------------------------ projection

    [Fact]
    public void a_suspense_posting_found_by_a_full_scan_is_not_extrapolated_with_the_invoice_sample()
    {
        var t = new AuditTestBook(reconcile: false);
        var imbalance = t.As(Admin, () => t.Book.CreateAccount("Imbalance-USD", AccountType.Asset));
        t.Post(AuditTestBook.D(10, 9), "Unallocated payment", 1000, imbalance, t.Bank, num: t.NextCheque());
        t.Reconcile(t.Bank, AuditTestBook.End, new DateOnly(2026, 1, 5));
        var e = t.NewEngagement();
        t.Plan(e);
        var r = t.As(Senior, () => t.Audit.RunPostingCheck(e, new TestOptions { SampleSize = 6 }));
        Assert.Equal(SamplingMethod.Random, r.Sampling);
        Assert.Equal(24, r.PopulationCount);
        Assert.Equal(6, r.ItemsTested);
        var f = Assert.Single(e.FindingsOf(AuditTest.PostingChecking));
        Assert.Equal("suspense-posting", f.Kind);
        Assert.False(f.FromSample);
        Assert.Equal(new Rational(1000), r.KnownMisstatement);
        Assert.Equal(new Rational(1000), r.ProjectedMisstatement);                   // not 1,000 x population / sample
        var added = t.As(Senior, () => t.Audit.AccumulateMisstatements(e));
        Assert.Equal(MisstatementType.Factual, Assert.Single(added).Type);
        Assert.DoesNotContain(e.Misstatements, m => m.Type == MisstatementType.Projected);
        Assert.False(Reload(t, e).Findings.Single(x => x.Id == f.Id).FromSample);
    }

    [Fact]
    public void the_projected_misstatement_follows_the_auditors_dispositions()
    {
        var t = new AuditTestBook();
        var e = Ready(t);
        var sample = t.As(Senior, () => t.Audit.SelectDetailSample(e, AccountArea.Expenses, SamplingMethod.MonetaryUnit, 8, 8));
        var item = sample.Items.First(i => i.BookValue == new Rational(123450, 100));
        t.As(Senior, () =>
        {
            t.Audit.RecordSampleItem(e, sample.Id, item.SplitId, new Rational(111105, 100), "Lease says 1,111.05.");
            t.Audit.AcceptRemainingSampleItems(e, sample.Id, "Agreed to invoice.");
        });
        var r = t.As(Senior, () => t.Audit.EvaluateDetailSample(e, sample.Id));
        var f = Assert.Single(e.FindingsOf(AuditTest.DetailSampling));
        Assert.True(f.FromSample);
        var projected = (sample.Interval!.Value / 10).Reduce();
        Assert.Equal(projected, r.ProjectedMisstatement.Reduce());

        // explained: nothing is known, nothing is projected, nothing is accumulated
        t.As(Senior, () => t.Audit.ResolveFinding(e, f.Id, FindingDisposition.Explained, "Rent reduction agreed for that month; credit note seen."));
        Assert.True(r.KnownMisstatement.IsZero);
        Assert.True(r.ProjectedMisstatement.IsZero);
        Assert.Empty(t.As(Senior, () => t.Audit.AccumulateMisstatements(e)));
        Assert.Empty(e.Misstatements);

        // a misstatement: the factual and the projected part are in the summary at once
        t.As(Senior, () => t.Audit.ResolveFinding(e, f.Id, FindingDisposition.Misstatement, "Overpayment confirmed."));
        Assert.Equal(new Rational(12345, 100), e.Misstatements.Single(m => m.Type == MisstatementType.Factual).Amount);
        Assert.Equal(projected - new Rational(12345, 100), e.Misstatements.Single(m => m.Type == MisstatementType.Projected).Amount);
        Assert.Equal(projected, r.ProjectedMisstatement.Reduce());
        Assert.Empty(t.As(Senior, () => t.Audit.AccumulateMisstatements(e)));          // already complete

        // dismissed afterwards: the stale projection does not stay behind
        t.As(Senior, () => t.Audit.ResolveFinding(e, f.Id, FindingDisposition.Dismissed, "Auditor's reading of the lease was wrong."));
        Assert.Empty(e.Misstatements);
        Assert.True(t.Audit.GetMisstatementSummary(e).UncorrectedTotal.IsZero);
    }

    // ------------------------------------------------------------------ independence

    [Fact]
    public void the_standard_independence_declaration_is_refused_while_independence_is_impaired()
    {
        var t = new AuditTestBook();
        var e = t.NewEngagement();
        var threat = t.As(Senior, () => t.Audit.AddIndependenceThreat(e, IndependenceThreatType.FeeDependence, "The client pays 40 % of the firm's fees."));
        Assert.True(e.Independence.Impaired);
        var ex = Fails(() => t.As(Partner, () => t.Audit.DeclareIndependence(e)));
        Assert.Contains("Fee dependence - ", ex.Message);
        Assert.False(e.Independence.Declared);
        t.As(Partner, () => t.Audit.DeclareIndependence(e, "We disclose that the client pays 40 % of the firm's fees; no safeguard is in place."));
        Assert.True(e.Independence.Declared);
        t.As(Senior, () => t.Audit.SetSafeguard(e, threat.Id, "Fees capped; independent partner review."));
        t.As(Partner, () => t.Audit.DeclareIndependence(e));
        Assert.Contains("no contraventions", e.Independence.Statement);
    }

    [Fact]
    public void a_change_of_independence_withdraws_the_opinion_and_is_refused_under_a_signed_conclusion()
    {
        var t = new AuditTestBook();
        var e = t.ReadyForOpinion();
        var threat = t.As(Senior, () => t.Audit.AddIndependenceThreat(e, IndependenceThreatType.FinancialInterest, "A partner holds shares.", "Shares placed in a blind trust."));
        Assert.Equal(OpinionType.Unqualified, t.As(Senior, () => t.Audit.FormOpinion(e)).Selected);

        // removing the safeguard impairs independence: the unqualified opinion does not survive
        t.As(Senior, () => t.Audit.SetSafeguard(e, threat.Id, ""));
        Assert.True(e.Independence.Impaired);
        Assert.Null(e.Opinion);
        Assert.Contains(e.Trail, x => x.Action == "opinion.withdrawn" && x.Detail == "independence became impaired");
        Assert.Equal(OpinionType.Disclaimer, t.Audit.RecommendOpinion(e).Opinion);
        Fails(() => t.As(Senior, () => t.Audit.FormOpinion(e, new OpinionRequest { Opinion = OpinionType.Unqualified, OverrideJustification = "We feel independent." })));
        t.As(Senior, () => t.Audit.FormOpinion(e, new OpinionRequest { DisclaimerReasons = "The auditor is not independent of the entity." }));

        // restoring it withdraws the disclaimer, whose reasons would no longer be true
        t.As(Senior, () => t.Audit.SetSafeguard(e, threat.Id, "Shares sold."));
        Assert.Null(e.Opinion);
        Assert.Contains(e.Trail, x => x.Action == "opinion.withdrawn" && x.Detail == "independence was restored");
        t.As(Senior, () => t.Audit.FormOpinion(e));
        t.Sign(e, Conclusion, "Evidence is sufficient and appropriate.");

        // under the signed conclusion independence cannot be flipped
        Fails(() => t.As(Senior, () => t.Audit.SetSafeguard(e, threat.Id, "")));
        Fails(() => t.As(Senior, () => t.Audit.AddIndependenceThreat(e, IndependenceThreatType.Familiarity, "The partner's sister is the CFO.")));
        Assert.False(e.Independence.Impaired);
        Assert.Equal(OpinionType.Unqualified, e.Opinion!.Selected);
        Assert.Empty(t.Audit.GetIssueBlockers(e));

        // and even if the data said otherwise, the report could not be issued with that opinion
        e.Independence.Threats.Add(new IndependenceThreat { Type = IndependenceThreatType.Other, Description = "Undisclosed loan from the client." });
        Assert.Contains(t.Audit.GetIssueBlockers(e), i => i.Contains("not independent"));
        Fails(() => t.As(Partner, () => t.Audit.IssueReport(e)));
        Assert.False(e.IsLocked);
    }

    // ------------------------------------------------------------------ misstatements without an amount

    [Fact]
    public void an_omitted_disclosure_without_an_amount_is_judged_by_nature_and_never_counted_as_trivial()
    {
        var t = new AuditTestBook();
        var e = t.ReadyForOpinion();
        var draft = new Misstatement { Description = "Related-party transactions are not disclosed.", Classification = MisstatementClassification.OmittedDisclosure, Area = AccountArea.Revenue };
        Fails(() => t.As(Senior, () => t.Audit.AddMisstatement(e, draft)), ErrorCode.InvalidArgument);
        Assert.Empty(e.Misstatements);

        draft.QualitativeAssessment = "The related-party sales are 0.2 % of revenue and on market terms.";
        var m = t.As(Senior, () => t.Audit.AddMisstatement(e, draft));
        var summary = t.Audit.GetMisstatementSummary(e);
        Assert.Equal(0, summary.ClearlyTrivialCount);
        Assert.Equal(1, summary.NonMonetaryCount);
        Assert.Equal(0, summary.UnassessedNonMonetaryCount);
        Assert.Equal(1, summary.CountByClassification[MisstatementClassification.OmittedDisclosure]);
        Assert.False(summary.Material);
        var recommendation = t.Audit.RecommendOpinion(e);
        Assert.Equal(OpinionType.Unqualified, recommendation.Opinion);
        Assert.Contains(recommendation.Reasons, x => x.Contains("without an amount"));
        t.As(Senior, () => t.Audit.FormOpinion(e));
        Assert.Contains("Uncorrected misstatement without an amount (omitted disclosure, revenue), assessed as not material by nature: Related-party transactions are not disclosed.", t.Audit.PreviewReport(e).Text);

        // the auditor reconsiders: material by nature
        Fails(() => t.As(Senior, () => t.Audit.AssessMisstatement(e, m.Id, MisstatementClassification.OmittedDisclosure, false)), ErrorCode.InvalidArgument);
        t.As(Senior, () => t.Audit.AssessMisstatement(e, m.Id, MisstatementClassification.InappropriateAccountingPolicy, true, "Users rely on this disclosure.", MisstatementCause.Fraud));
        Assert.Null(e.Opinion);
        Assert.True(t.Audit.GetMisstatementSummary(e).Material);
        var opinion = t.As(Senior, () => t.Audit.FormOpinion(e));
        Assert.Equal(OpinionType.Qualified, opinion.Selected);
        Assert.Contains("Related-party transactions are not disclosed. (inappropriate accounting policy, material by nature)", opinion.BasisForModification);
        var x = Reload(t, e).Misstatements.Single();
        Assert.Equal(("Users rely on this disclosure.", true, MisstatementCause.Fraud), (x.QualitativeAssessment, x.QualitativelyMaterial, x.Cause));

        // legacy data without an assessment blocks the conclusion
        m.QualitativelyMaterial = false; m.QualitativeAssessment = "";
        Assert.Contains(t.Audit.CheckEvidenceSufficiency(e).Issues, i => i.Contains("has not been assessed for materiality by nature"));
    }

    // ------------------------------------------------------------------ inquiry and observation

    [Fact]
    public void checklist_answers_are_recorded_as_inquiry_evidence_and_the_count_observation_as_observation()
    {
        var t = new AuditTestBook(reconcile: false);
        var stock = t.As(Admin, () => t.Book.CreateAccount("Inventory", AccountType.Asset, parent: t.Bank.Parent));
        t.Post(AuditTestBook.D(11, 10), "Goods for resale", 4000, stock, t.Bank, num: t.NextCheque());
        t.Reconcile(t.Bank, AuditTestBook.End, new DateOnly(2026, 1, 5));
        var e = Ready(t);

        var inquiries = e.Step(AuditStepId.AcceptClientAndPerformInitialPlanning).Evidence.Where(x => x.Method == EvidenceMethod.Inquiry).ToList();
        Assert.Equal(e.Acceptance.Checklist.Count, inquiries.Count);
        Assert.Contains(inquiries, x => x.Key == "checklist/acceptance/integrity" && x.Description.Contains("Answer: Yes") && x.RecordedBy == Senior);

        var observation = e.Program.Single(p => p.Test == AuditTest.CountObservation);
        Assert.Equal((AccountArea.Inventory, EvidenceMethod.Observation, ProcedureStatus.Planned), (observation.Area, observation.Method, observation.Status));
        Assert.Contains(e.Program, p => p.Test == AuditTest.PhysicalCount && p.Area == AccountArea.Inventory);
        Assert.Contains(ProcedureCatalog.All, s => s.Method == EvidenceMethod.Observation);

        var lines = new[] { new CountLine { Item = "Goods for resale", Quantity = 40, UnitCost = 100 } };
        var sheet = t.As(Senior, () => t.Audit.RecordPhysicalCount(e, stock, AuditTestBook.End, "Warehouse team", lines, observedByAuditor: true));
        Assert.True(sheet.ObservedByAuditor);
        Assert.True(sheet.Difference.IsZero);
        Assert.Equal(ProcedureStatus.Performed, observation.Status);
        Assert.Contains(e.Step(Details).Evidence, x => x.Method == EvidenceMethod.Observation && x.AccountIds.Contains(stock.Id));
        // recorded again without observation: the evidence item goes
        t.As(Senior, () => t.Audit.RecordPhysicalCount(e, stock, AuditTestBook.End, "Warehouse team", lines));
        Assert.DoesNotContain(e.Step(Details).Evidence, x => x.Method == EvidenceMethod.Observation);
    }

    [Fact]
    public void the_phase_three_approach_scales_the_detail_samples()
    {
        var t = new AuditTestBook();
        var e = t.NewEngagement();
        t.Plan(e);
        var risk = e.Risk(AccountArea.Expenses)!;
        Assert.Equal(SubstantiveApproach.AnalyticalProceduresEmphasis, risk.Approach);
        int relying = t.Audit.PlannedSampleSize(e, AccountArea.Expenses, ProcedureNature.TestOfDetailsOfBalances);
        t.As(Senior, () => t.Audit.SkipTestsOfControls(e, "Substantive approach."));
        Assert.Equal(SubstantiveApproach.TestsOfDetailsEmphasis, risk.Approach);
        int substantive = t.Audit.PlannedSampleSize(e, AccountArea.Expenses, ProcedureNature.TestOfDetailsOfBalances);
        Assert.True(substantive > relying, $"{substantive} > {relying}");
        Assert.Equal(substantive, e.Program.Single(p => p.Test == AuditTest.DetailSampling && p.Area == AccountArea.Expenses).SampleSize);
    }

    // ------------------------------------------------------------------ header, settings, lead auditor

    [Fact]
    public void the_engagement_header_is_validated_before_it_is_applied_and_the_period_is_gated_by_the_workflow()
    {
        var t = new AuditTestBook();
        var e = t.NewEngagement();
        Fails(() => t.As(Partner, () => t.Audit.UpdateEngagement(e, h => h.PeriodEnd = new DateOnly(2024, 1, 1))), ErrorCode.InvalidArgument);
        Assert.Equal(AuditTestBook.End, e.PeriodEnd);                                // nothing was applied

        // before materiality is signed the period may move; the default comparative period follows
        t.As(Partner, () => t.Audit.UpdateEngagement(e, h => h.PeriodEnd = new DateOnly(2025, 6, 30)));
        Assert.Equal((new DateOnly(2024, 7, 1), new DateOnly(2024, 12, 31)), (e.PriorPeriodStart, e.PriorPeriodEnd));
        Assert.Contains("PeriodEnd: '2025-12-31' -> '2025-06-30'", e.Trail.Last(x => x.Action == "engagement.updated").Detail);
        t.As(Partner, () => t.Audit.UpdateEngagement(e, h => h.PeriodEnd = AuditTestBook.End));

        t.Plan(e);
        var materiality = e.Materiality;
        Fails(() => t.As(Senior, () => t.Audit.UpdateEngagement(e, h => h.PeriodEnd = new DateOnly(2025, 6, 30))));
        Fails(() => t.As(Senior, () => t.Audit.UpdateEngagement(e, h => h.Seed = 1)));
        Fails(() => t.As(Senior, () => t.Audit.UpdateEngagement(e, h => h.InterimDate = new DateOnly(2025, 9, 30))));
        Assert.Equal((AuditTestBook.End, 20240101, (DateOnly?)null), (e.PeriodEnd, e.Seed, e.InterimDate));
        Assert.Same(materiality, e.Materiality);
        t.As(Senior, () => t.Audit.UpdateEngagement(e, h => h.Addressee = "The board of Widget Works Ltd"));
        Assert.Equal("The board of Widget Works Ltd", e.Addressee);
        Assert.Contains("Addressee", e.Trail.Last(x => x.Action == "engagement.updated").Detail);
    }

    [Fact]
    public void a_period_change_voids_the_work_done_for_the_old_period()
    {
        var t = new AuditTestBook();
        var e = t.NewEngagement();
        t.Accept(e);
        t.As(Senior, () => { foreach (var a in Enum.GetValues<UnderstandingArea>()) t.Audit.DocumentUnderstanding(e, a, "Documented."); });
        t.Sign(e, AuditStepId.UnderstandClientBusinessAndIndustry);
        t.Sign(e, AuditStepId.AssessClientBusinessRisk, "Low.");
        t.As(Senior, () => t.Audit.SetMateriality(e, MaterialityBenchmark.TotalRevenue));
        Assert.Equal(new Rational(300), e.Materiality!.OverallMateriality);
        t.As(Senior, () => t.Audit.UpdateEngagement(e, h => h.PeriodEnd = new DateOnly(2025, 6, 30)));
        Assert.Null(e.Materiality);
        Assert.Contains(e.Trail, x => x.Action == "work.invalidated");
        Assert.Equal(new Rational(150), t.As(Senior, () => t.Audit.SetMateriality(e, MaterialityBenchmark.TotalRevenue)).OverallMateriality);
    }

    [Fact]
    public void only_the_lead_auditor_hands_the_engagement_over_and_the_new_one_declares_independence_again()
    {
        var t = new AuditTestBook();
        var e = t.ReadyForOpinion();
        Fails(() => t.As(Senior, () => t.Audit.ChangeLeadAuditor(e, Senior)));
        Assert.Equal(Partner, e.LeadAuditor);
        t.As(Partner, () => t.Audit.ChangeLeadAuditor(e, Senior));
        Assert.Equal(Senior, e.LeadAuditor);
        Assert.Contains("partner -> senior", e.Trail.Last(x => x.Action == "lead-auditor.changed").Detail);
        Assert.Contains(t.Audit.GetIssueBlockers(e), i => i.Contains("lead auditor has not made the independence declaration"));
        Fails(() => t.As(Partner, () => t.Audit.DeclareIndependence(e)));            // no longer the lead auditor
        t.As(Senior, () => t.Audit.DeclareIndependence(e));
        Assert.DoesNotContain(t.Audit.GetIssueBlockers(e), i => i.Contains("independence declaration"));
    }

    [Fact]
    public void a_setting_that_feeds_a_performed_test_resets_it_and_cannot_change_under_a_signed_step()
    {
        var t = new AuditTestBook();
        var e = t.NewEngagement();
        t.Plan(e);
        Fails(() => t.As(Senior, () => t.Audit.UpdateSettings(e, s => s.TolerableDeviationRate = 2)), ErrorCode.InvalidArgument);
        Assert.Equal(new Rational(5, 100), e.Settings.TolerableDeviationRate);
        t.As(Senior, () => t.Audit.RunTestsOfControls(e));
        t.As(Senior, () => t.Audit.UpdateSettings(e, s => s.TolerableDeviationRate = new Rational(20, 100)));
        Assert.Null(e.Result(AuditTest.TransactionAuthorization));                   // evaluated with the old rate: must be run again
        Assert.All(e.Program.Where(p => p.Nature == ProcedureNature.TestOfControls), p => Assert.Equal(ProcedureStatus.Planned, p.Status));
        Assert.Contains("TolerableDeviationRate", e.Trail.Last(x => x.Action == "settings.updated").Detail);
        t.As(Senior, () => t.Audit.RunTestsOfControls(e));
        t.Sign(e, Controls);
        Fails(() => t.As(Senior, () => t.Audit.UpdateSettings(e, s => s.TolerableDeviationRate = new Rational(30, 100))));
        Assert.Equal(new Rational(20, 100), e.Settings.TolerableDeviationRate);

        var custom = t.As(Senior, () => t.Audit.AddProcedure(e, new PlannedProcedure { Step = AuditStepId.PerformSubstantiveTestsOfTransactions, Description = "Inspect board minutes for unusual contracts." }));
        Fails(() => t.As(Senior, () => t.Audit.UpdateProcedure(e, custom.Id, p => { p.Description = "changed"; p.SampleSize = -1; })), ErrorCode.InvalidArgument);
        Assert.Equal(("Inspect board minutes for unusual contracts.", (int?)null), (custom.Description, custom.SampleSize));
    }

    // ------------------------------------------------------------------ confirmations

    private static (AuditTestBook, AuditEngagement) ReceivablesBook()
    {
        var t = new AuditTestBook(reconcile: false);
        for (int i = 1; i <= 6; i++)
        {
            var customer = t.As(Admin, () => t.Biz.Save(new Customer { Name = $"Customer {i}" }));
            t.Invoice(customer, "Widget", 40 * i, 25, AuditTestBook.D(12, i));       // 1,000 .. 6,000, unpaid at period end
        }
        t.Reconcile(t.Bank, AuditTestBook.End, new DateOnly(2026, 1, 5));
        return (t, Ready(t));
    }

    [Fact]
    public void confirmation_differences_are_projected_to_the_receivable_ledger_the_sample_was_drawn_from()
    {
        var (t, e) = ReceivablesBook();
        var sent = t.As(Senior, () => t.Audit.SelectReceivableConfirmations(e, new TestOptions { SampleSize = 3, Method = SamplingMethod.MonetaryUnit }));
        var selection = Assert.Single(e.ConfirmationSelections);
        Assert.Equal((AccountArea.Receivables, (SamplingMethod?)SamplingMethod.MonetaryUnit, 6, new Rational(21000), (Rational?)new Rational(7000)),
                     (selection.Area, selection.Method, selection.PopulationCount, selection.PopulationValue, selection.Interval));
        Assert.Equal(sent.Count, selection.SelectedCount);
        Assert.InRange(sent.Count, 1, 3);
        var wrong = sent[0];
        t.As(Senior, () =>
        {
            t.Audit.RecordConfirmationReply(e, wrong.Id, wrong.BookAmount * 9 / 10);  // the customer confirms 10 % less
            foreach (var c in sent.Skip(1)) t.Audit.RecordConfirmationReply(e, c.Id, c.BookAmount);
        });
        var r = e.Result(AuditTest.ReceivableConfirmation)!;
        Assert.Equal(SamplingMethod.MonetaryUnit, r.Sampling);
        Assert.Equal(selection.Seed, r.Seed);
        Assert.Equal((6, new Rational(21000), sent.Count), (r.PopulationCount, r.PopulationValue, r.ItemsTested));
        Assert.Equal((wrong.BookAmount / 10).Reduce(), r.KnownMisstatement.Reduce());
        Assert.Equal(new Rational(700), r.ProjectedMisstatement.Reduce());           // tainting 10 % x interval 7,000
        Assert.Contains("of 6 balance(s)", r.Conclusion);
        var added = t.As(Senior, () => t.Audit.AccumulateMisstatements(e));
        Assert.Contains(added, m => m.Type == MisstatementType.Factual && m.SourceTest == AuditTest.ReceivableConfirmation);
        Assert.Equal(new Rational(700) - wrong.BookAmount / 10, added.Single(m => m.Type == MisstatementType.Projected && m.SourceTest == AuditTest.ReceivableConfirmation).Amount);
        var x = Reload(t, e).ConfirmationSelections.Single();
        Assert.Equal((selection.Method, selection.Seed, selection.PopulationCount, selection.PopulationValue, selection.Interval, selection.SelectedCount),
                     (x.Method, x.Seed, x.PopulationCount, x.PopulationValue, x.Interval, x.SelectedCount));
    }

    [Fact]
    public void a_confirmation_without_reply_can_be_closed_as_a_scope_limitation()
    {
        var (t, e) = ReceivablesBook();
        var sent = t.As(Senior, () => t.Audit.SelectReceivableConfirmations(e, new TestOptions { SampleSize = 3, Method = SamplingMethod.MonetaryUnit }));
        t.As(Senior, () => { foreach (var c in sent) t.Audit.RecordNoReply(e, c.Id); });
        Assert.Null(e.Result(AuditTest.ReceivableConfirmation));                     // nothing to conclude on yet
        Assert.Equal(ProcedureStatus.Planned, e.Program.Single(p => p.Test == AuditTest.ReceivableConfirmation).Status);
        Assert.Contains(t.Audit.GetCompletionIssues(e, Details), i => i.Contains("Confirmation without reply") && i.Contains("RecordConfirmationScopeLimitation"));
        Fails(() => t.As(Senior, () => t.Audit.RecordConfirmationScopeLimitation(e, sent[0].Id, ScopeSignificance.Limited, "")), ErrorCode.InvalidArgument);

        t.As(Senior, () => { foreach (var c in sent) t.Audit.RecordConfirmationScopeLimitation(e, c.Id, ScopeSignificance.Limited, "Customer does not answer; no subsequent receipts."); });
        Assert.All(sent, c => Assert.Equal(ConfirmationStatus.ScopeLimitation, c.Status));
        Assert.Equal(sent.Select(c => (Guid?)c.Id), e.ScopeLimitations.Select(s => s.ConfirmationId));
        Assert.DoesNotContain(t.Audit.GetCompletionIssues(e, Details), i => i.Contains("Confirmation without reply") || i.Contains("Confirmation outstanding") || i.Contains("ReceivableConfirmation"));
        var r = e.Result(AuditTest.ReceivableConfirmation)!;
        Assert.Contains("provides no evidence", r.Conclusion);
        Assert.DoesNotContain("No unexplained differences", r.Conclusion);
        Assert.Equal(OpinionType.QualifiedScopeLimitation, t.Audit.RecommendOpinion(e).Opinion);
        Fails(() => t.As(Senior, () => t.Audit.RecordConfirmationScopeLimitation(e, sent[0].Id, ScopeSignificance.Limited, "again")));
        Assert.Equal(ConfirmationStatus.ScopeLimitation, Reload(t, e).Confirmations.First(c => c.Id == sent[0].Id).Status);
    }

    // ------------------------------------------------------------------ analytics and sequences

    [Fact]
    public void the_monthly_trend_flags_an_outlier_month_in_a_six_month_period()
    {
        var t = new AuditTestBook(reconcile: false);
        t.Post(AuditTestBook.D(4, 22), "Bulk paper purchase", 9000, t.Supplies, t.Bank, num: t.NextCheque());
        t.Reconcile(t.Bank, AuditTestBook.End, new DateOnly(2026, 1, 5));
        t.CloseForAudit();
        var e = t.As(Partner, () =>
        {
            var x = t.Audit.CreateEngagement("Widget Works Ltd", new DateOnly(2025, 1, 1), new DateOnly(2025, 6, 30));
            t.Audit.AddTeamMember(x, Senior, TeamRole.Senior, "Sam Senior");
            t.Audit.UpdateSettings(x, s => s.AuthorizationThreshold = 1000);
            return x;
        });
        t.Plan(e);
        t.PhaseTwo(e);
        var items = t.As(Senior, () => t.Audit.RunAnalyticalProcedures(e));
        var trend = items.Where(i => i.Test == AuditTest.MonthlyTrend).ToList();
        var outlier = Assert.Single(trend);
        Assert.True(outlier.Flagged);
        Assert.Equal(t.Supplies.Id, outlier.AccountId);
        Assert.EndsWith("2025-04", outlier.Label);
        Assert.Equal(new Rational(931040, 100), outlier.Current);
        Assert.Equal(new Rational(31040, 100), outlier.Expectation);                 // the median of the other five months
        Assert.Equal(1, e.Result(AuditTest.MonthlyTrend)!.ExceptionCount);
    }

    [Fact]
    public void the_monthly_trend_says_so_when_the_period_is_too_short()
    {
        var t = new AuditTestBook();
        t.CloseForAudit();
        var e = t.As(Partner, () =>
        {
            var x = t.Audit.CreateEngagement("Widget Works Ltd", new DateOnly(2025, 1, 1), new DateOnly(2025, 3, 31));
            t.Audit.AddTeamMember(x, Senior, TeamRole.Senior, "Sam Senior");
            t.Audit.UpdateSettings(x, s => s.AuthorizationThreshold = 1000);
            return x;
        });
        t.Plan(e);
        t.PhaseTwo(e);
        t.As(Senior, () => t.Audit.RunAnalyticalProcedures(e));
        Assert.Contains("could not be applied", e.Result(AuditTest.MonthlyTrend)!.Conclusion);
    }

    [Fact]
    public void a_voided_cheque_is_not_a_gap_in_the_cheque_sequence()
    {
        var t = new AuditTestBook(reconcile: false);
        var rent = t.Book.Transactions.First(x => x.Description == "Rent" && x.PostedDate.Month == 7);
        Assert.NotEqual("", rent.Num);
        t.As(AuditTestBook.Manager, () => rent.Void("Cheque spoiled."));
        Assert.True(rent.Splits.All(s => s.Amount.IsZero));
        t.Reconcile(t.Bank, AuditTestBook.End, new DateOnly(2026, 1, 5));
        var e = t.NewEngagement();
        t.Plan(e);
        t.As(Senior, () => t.Audit.RunSequenceCompletenessTest(e));
        Assert.DoesNotContain(e.FindingsOf(AuditTest.SequenceCompleteness), f => f.Kind == "sequence-gap" && f.AccountId == t.Bank.Id);

        // a number that was never used is still a gap
        t.NextCheque();
        t.As(Admin, () => t.Book.AutoReadOnlyDays = 0);
        t.Post(AuditTestBook.D(12, 30), "Sundry", 50, t.Supplies, t.Bank, num: t.NextCheque());
        t.As(Senior, () => t.Audit.RunSequenceCompletenessTest(e));
        Assert.Contains(e.FindingsOf(AuditTest.SequenceCompleteness), f => f.Kind == "sequence-gap" && f.AccountId == t.Bank.Id);
    }
}
