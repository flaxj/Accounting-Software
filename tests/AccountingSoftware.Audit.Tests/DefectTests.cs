using AccountingSoftware.Business;
using AccountingSoftware.Core;

namespace AccountingSoftware.Audit.Tests;

/// <summary>The standard book with one seeded defect of every kind; each engine must find its own.</summary>
public class DefectTests
{
    private readonly AuditTestBook t = new(reconcile: false);
    private readonly AuditEngagement e;
    private readonly Account savings;
    private readonly Transaction unapproved, selfApproved, duplicate1, duplicate2, unsupported;
    private readonly Invoice overpriced, early, wrongExtension, unposted, shadyBill;
    private readonly Vendor shady;
    private readonly string skippedCheque;

    public DefectTests()
    {
        savings = t.As(AuditTestBook.Admin, () => t.Book.CreateAccount("Savings", AccountType.Bank, parent: t.Bank.Parent));
        // invoice priced 27 instead of the approved 25
        overpriced = t.Invoice(t.Acme, "Widget", 10, 27, AuditTestBook.D(12, 10));
        // the same payment made twice on one day
        duplicate1 = t.Post(AuditTestBook.D(12, 11), "Stationery World", new Rational(43210, 100), t.Supplies, t.Bank, num: t.NextCheque());
        duplicate2 = t.Post(AuditTestBook.D(12, 11), "Stationery World", new Rational(43210, 100), t.Supplies, t.Bank, num: t.NextCheque());
        // invoice of 8 x 25 = 200 whose ledger entry was changed to 700
        wrongExtension = t.Invoice(t.Acme, "Widget", 8, 25, AuditTestBook.D(12, 12));
        var posting = t.Biz.GetPostedTransaction(wrongExtension)!;
        t.As(AuditTestBook.Clerk, () => posting.Edit(x =>
        {
            foreach (var s in x.Splits) { var v = new Rational(s.Value.IsNegative ? -700 : 700); s.Amount = v; s.Value = v; }
        }, overrideReadOnly: true));
        t.As(AuditTestBook.Manager, () => posting.Approve());
        // a transfer to a bank account nobody reconciles
        t.Post(AuditTestBook.D(12, 15), "Transfer to savings", 2000, savings, t.Bank, doc: "bank/transfer.pdf");
        // a cheque number that was never used
        skippedCheque = t.NextCheque();
        // a large payment nobody approved
        unapproved = t.Post(AuditTestBook.D(12, 22), "Consulting fee", new Rational(500010, 100), t.Supplies, t.Bank, approver: null, num: t.NextCheque());
        // a payment approved by the clerk who entered it
        selfApproved = t.Post(AuditTestBook.D(12, 23), "Equipment repair", new Rational(150025, 100), t.Supplies, t.Bank, approver: AuditTestBook.Clerk, num: t.NextCheque());
        // a vendor created, billed and paid by one user
        t.At(AuditTestBook.D(12, 24));
        shady = t.As(AuditTestBook.Clerk, () => t.Biz.Save(new Vendor { Name = "Shady Supplies" }));
        shadyBill = t.Invoice(shady, "Toner", 6, 300, AuditTestBook.D(12, 24), approver: null);
        t.Pay(shadyBill, AuditTestBook.D(12, 26), approver: null, user: AuditTestBook.Clerk);
        // a January sale recorded in December
        early = t.Invoice(t.Acme, "Widget", 4, 25, AuditTestBook.D(12, 29), documentDate: new DateOnly(2026, 1, 5));
        // a payment without any supporting document
        unsupported = t.Post(AuditTestBook.D(12, 30), "Sundry expense", new Rational(31415, 100), t.Supplies, t.Bank, doc: null, num: t.NextCheque());
        // a December delivery that was never invoiced in the ledger
        t.At(AuditTestBook.D(12, 30));
        unposted = t.As(AuditTestBook.Clerk, () =>
        {
            var i = t.Biz.NewInvoice(new OwnerRef(OwnerType.Customer, t.Acme.Id), dateOpened: AuditTestBook.D(12, 30));
            t.Biz.AddEntry(i, "Widget", 20, 25, t.Sales, AuditTestBook.D(12, 30));
            return t.Biz.Save(i);
        });
        t.Reconcile(t.Bank, AuditTestBook.End, new DateOnly(2026, 1, 5));
        e = t.NewEngagement();
        t.Plan(e);
        t.LoadPrices(e);
    }

    private T Run<T>(Func<T> f) => t.As(AuditTestBook.Senior, f);
    private List<AuditFinding> Of(AuditTest test, string kind) => e.FindingsOf(test).Where(f => f.Kind == kind).ToList();

    [Fact]
    public void the_authorization_test_finds_the_unapproved_and_the_self_approved_payment()
    {
        var r = Run(() => t.Audit.RunTransactionAuthorizationTest(e));
        Assert.Contains(Of(AuditTest.TransactionAuthorization, "unapproved"), f => f.TransactionId == unapproved.Id);
        Assert.Contains(Of(AuditTest.TransactionAuthorization, "self-approved"), f => f.TransactionId == selfApproved.Id);
        Assert.All(e.FindingsOf(AuditTest.TransactionAuthorization), f => Assert.True(f.IsControlDeviation));
        Assert.True(r.ExceptionCount >= 3);                      // + the unapproved toner bill of 1,800
        Assert.True(r.DeviationRate > e.Settings.TolerableDeviationRate);
        Assert.False(r.ControlEffective);
        Assert.Contains("cannot be relied on", r.Conclusion);
        Assert.Equal(EvidenceMethod.TestingOfManagementControls, r.Method);
    }

    [Fact]
    public void a_failed_control_revises_control_risk_to_maximum_and_raises_the_substantive_extent()
    {
        var before = e.Risk(AccountArea.Expenses)!;
        var pdr = before.PlannedDetectionRisk!.Value;
        Assert.Equal(RiskLevel.Low, before.EffectiveControlRisk);
        Run(() => t.Audit.RunTestsOfControls(e));
        var after = e.Risk(AccountArea.Expenses)!;
        Assert.Equal(RiskLevel.Maximum, after.RevisedControlRisk);
        Assert.Equal(RiskLevel.Maximum, after.EffectiveControlRisk);
        Assert.Equal(RiskLevel.Low, after.ControlRisk);          // the preliminary assessment is kept
        Assert.True(after.PlannedDetectionRisk!.Value < pdr);
        Assert.Equal(EvidenceExtent.Extensive, after.Extent);
        Assert.Contains("Recommendation:", t.Audit.GetManagementLetter(e));
    }

    [Fact]
    public void the_reconciliation_test_finds_the_bank_account_that_was_never_reconciled()
    {
        var r = Run(() => t.Audit.RunAccountReconciliationsTest(e));
        var f = Assert.Single(Of(AuditTest.AccountReconciliations, "never-reconciled"));
        Assert.Equal(savings.Id, f.AccountId);
        Assert.DoesNotContain(e.FindingsOf(AuditTest.AccountReconciliations), x => x.AccountId == t.Bank.Id);
        Assert.Equal(2, r.PopulationCount);
        Assert.False(r.ControlEffective);
    }

    [Fact]
    public void the_segregation_of_duties_test_finds_the_one_user_vendor_cycle_and_the_self_approval()
    {
        Run(() => t.Audit.RunSegregationOfDutiesTest(e));
        var f = Assert.Single(Of(AuditTest.SegregationOfDuties, "vendor-document-payment"));
        Assert.Equal(shady.Id, f.EntityId);
        Assert.Contains(AuditTestBook.Clerk, f.Detail);
        Assert.Contains(Of(AuditTest.SegregationOfDuties, "enter-and-approve"), x => x.TransactionId == selfApproved.Id);
        Assert.Empty(Of(AuditTest.SegregationOfDuties, "customer-document-payment"));
        Assert.Empty(Of(AuditTest.SegregationOfDuties, "single-user"));
    }

    [Fact]
    public void the_it_general_controls_test_finds_backdating_overrides_and_closed_period_entries()
    {
        // entered in February 2026 but dated in November 2025, after the books were locked
        t.As(AuditTestBook.Admin, () => t.Book.AutoReadOnlyDays = 0);
        var backdated = t.Post(AuditTestBook.D(11, 14), "Late accrual", new Rational(77755, 100), t.Supplies, t.Payable, enteredOn: new DateOnly(2026, 2, 17));
        var old = t.Book.Transactions.First(x => x.Description == "Rent" && x.PostedDate.Month == 3);
        t.As(AuditTestBook.Admin, () => t.Book.AutoReadOnlyDays = 30);
        t.As(AuditTestBook.Clerk, () => old.Edit(x => x.Description = "Rent (changed)", overrideReadOnly: true));
        Run(() => t.Audit.RunITGeneralControlsTest(e));
        Assert.Contains(Of(AuditTest.ITGeneralControls, "backdated"), f => f.TransactionId == backdated.Id);
        Assert.Contains(Of(AuditTest.ITGeneralControls, "read-only-override"), f => f.TransactionId == old.Id);
        Assert.Empty(Of(AuditTest.ITGeneralControls, "no-period-lock"));
        Assert.Empty(Of(AuditTest.ITGeneralControls, "journal-gap"));
    }

    [Fact]
    public void recomputation_finds_the_invoice_with_the_wrong_extension()
    {
        var r = Run(() => t.Audit.RunRecomputation(e, TestOptions.All));
        var f = Assert.Single(e.FindingsOf(AuditTest.Recomputation));
        Assert.Equal("recomputation-difference", f.Kind);
        Assert.Equal(wrongExtension.Id, f.EntityId);
        Assert.Equal(new Rational(500), f.Amount);
        Assert.Contains("ledger 700.00, recomputed 200.00", f.Detail);
        Assert.Equal(EvidenceMethod.Recomputation, f.Method);
        Assert.Equal(1, r.ExceptionCount);
        Assert.Equal(new Rational(500), r.KnownMisstatement);
        Assert.True(f.Amount!.Value > e.Materiality!.OverallMateriality);
    }

    [Fact]
    public void the_pricing_test_finds_the_price_deviating_from_the_approved_list()
    {
        var r = Run(() => t.Audit.RunPricingAccuracyTest(e, TestOptions.All));
        var f = Assert.Single(e.FindingsOf(AuditTest.PricingAccuracy));
        Assert.Equal("price-deviation", f.Kind);
        Assert.Equal(overpriced.Id, f.EntityId);
        Assert.Equal(new Rational(20), f.Amount);                // (27 - 25) x 10
        Assert.Equal(15, r.PopulationCount);
    }

    [Fact]
    public void the_pricing_test_needs_a_price_list()
    {
        var t2 = new AuditTestBook();
        var e2 = t2.NewEngagement();
        t2.Plan(e2);
        var ex = Assert.Throws<AccountingException>(() => t2.As(AuditTestBook.Senior, () => t2.Audit.RunPricingAccuracyTest(e2)));
        Assert.Equal(ErrorCode.InvalidState, ex.Code);
        Assert.Contains("price list", ex.Message);
    }

    [Fact]
    public void the_cutoff_test_finds_the_january_sale_recorded_in_december()
    {
        Run(() => t.Audit.RunCutoffTest(e));
        var f = Assert.Single(e.FindingsOf(AuditTest.Cutoff));
        Assert.Equal("recorded-early", f.Kind);
        Assert.Equal(early.Id, f.EntityId);
        Assert.Equal(new Rational(100), f.Amount);
        Assert.Equal(AccountArea.Revenue, f.Area);
    }

    [Fact]
    public void the_cutoff_test_finds_a_december_bill_recorded_in_january()
    {
        var late = t.Invoice(t.Depot, "Paper", 10, 40, new DateOnly(2026, 2, 17), documentDate: AuditTestBook.D(12, 29));
        Run(() => t.Audit.RunCutoffTest(e));
        var f = Assert.Single(Of(AuditTest.Cutoff, "recorded-late"));
        Assert.Equal(late.Id, f.EntityId);
        Assert.Equal(new Rational(-400), f.Amount);
    }

    [Fact]
    public void duplicate_detection_finds_the_payment_made_twice()
    {
        Run(() => t.Audit.RunDuplicateDetection(e));
        var f = Assert.Single(e.FindingsOf(AuditTest.DuplicateDetection));
        Assert.Equal("duplicate-transaction", f.Kind);
        Assert.Equal(duplicate2.Id, f.TransactionId);
        Assert.Equal(new Rational(43210, 100), f.Amount);
        Assert.Contains("Stationery World", f.Detail);
        Assert.NotEqual(duplicate1.Id, duplicate2.Id);
    }

    [Fact]
    public void the_sequence_test_finds_the_missing_cheque_number()
    {
        Run(() => t.Audit.RunSequenceCompletenessTest(e));
        var f = Assert.Single(e.FindingsOf(AuditTest.SequenceCompleteness));
        Assert.Equal("sequence-gap", f.Kind);
        Assert.Equal(t.Bank.Id, f.AccountId);
        Assert.Contains("1 missing (" + skippedCheque + ")", f.Detail);
    }

    [Fact]
    public void vouching_finds_the_transaction_without_a_supporting_document()
    {
        Run(() => t.Audit.RunVouching(e, TestOptions.All));
        var f = Assert.Single(e.FindingsOf(AuditTest.Vouching));
        Assert.Equal("unsupported", f.Kind);
        Assert.Equal(unsupported.Id, f.TransactionId);
        Assert.Equal(EvidenceMethod.Vouching, f.Method);
    }

    [Fact]
    public void tracing_finds_the_document_that_never_reached_the_ledger()
    {
        Run(() => t.Audit.RunTracing(e, TestOptions.All));
        var f = Assert.Single(e.FindingsOf(AuditTest.Tracing));
        Assert.Equal("unrecorded-document", f.Kind);
        Assert.Equal(unposted.Id, f.EntityId);
        Assert.Equal(new Rational(-500), f.Amount);              // revenue understated
        Assert.Equal(EvidenceMethod.Inspection, f.Method);
    }

    [Fact]
    public void posting_and_casting_checks_pass_because_those_defects_were_not_seeded()
    {
        Assert.Equal(0, Run(() => t.Audit.RunCastingCheck(e)).ExceptionCount);
        Assert.Equal(0, Run(() => t.Audit.RunPostingCheck(e, TestOptions.All)).ExceptionCount);
    }

    [Fact]
    public void the_posting_check_finds_a_document_line_moved_to_another_account()
    {
        var inv = t.Biz.Invoices.First(i => i.Owner!.Id == t.Acme.Id && i.IsPosted && i.DatePosted!.Value.Month == 4);
        var posting = t.Biz.GetPostedTransaction(inv)!;
        t.As(AuditTestBook.Admin, () => posting.Edit(x => x.Splits.First(s => s.Account == t.Sales).Account = t.Capital, overrideReadOnly: true));
        Run(() => t.Audit.RunPostingCheck(e, TestOptions.All));
        Assert.Contains(Of(AuditTest.PostingChecking, "line-not-in-ledger-account"), f => f.TransactionId == posting.Id || f.EntityId == inv.Id);
    }

    [Fact]
    public void rerunning_a_test_keeps_the_auditors_dispositions()
    {
        Run(() => t.Audit.RunVouching(e, TestOptions.All));
        var f = e.FindingsOf(AuditTest.Vouching).Single();
        Assert.Throws<AccountingException>(() => t.As(AuditTestBook.Senior, () => t.Audit.ResolveFinding(e, f.Id, FindingDisposition.Explained, "")));
        t.As(AuditTestBook.Senior, () => t.Audit.ResolveFinding(e, f.Id, FindingDisposition.Explained, "Petty cash voucher seen."));
        Run(() => t.Audit.RunVouching(e, TestOptions.All));
        var again = e.FindingsOf(AuditTest.Vouching).Single();
        Assert.Equal(f.Id, again.Id);
        Assert.Equal(FindingDisposition.Explained, again.Disposition);
        Assert.Equal("Petty cash voucher seen.", again.Explanation);
        Assert.Equal(AuditTestBook.Senior, again.ResolvedBy);
        Assert.Single(e.TestResults, r => r.Test == AuditTest.Vouching);
    }

    [Fact]
    public void sampled_tests_are_deterministic_and_record_method_and_seed()
    {
        var options = new TestOptions { SampleSize = 12, Method = SamplingMethod.Random, Seed = 99 };
        var a = Run(() => t.Audit.RunVouching(e, options));
        var first = e.FindingsOf(AuditTest.Vouching).Select(f => f.Key).ToList();
        var b = Run(() => t.Audit.RunVouching(e, options));
        Assert.Equal(12, a.ItemsTested);
        Assert.Equal(SamplingMethod.Random, a.Sampling);
        Assert.Equal(99, a.Seed);
        Assert.Equal(a.ItemsTested, b.ItemsTested);
        Assert.Equal(a.ExceptionCount, b.ExceptionCount);
        Assert.Equal(first, e.FindingsOf(AuditTest.Vouching).Select(f => f.Key).ToList());
        Assert.True(a.PopulationCount > 12);
        // the default sample comes from the engagement seed and the program's sample size
        var c = Run(() => t.Audit.RunVouching(e));
        var d = Run(() => t.Audit.RunVouching(e));
        Assert.Equal(c.Seed, d.Seed);
        Assert.Equal(c.ExceptionCount, d.ExceptionCount);
    }

    [Fact]
    public void the_likelihood_of_misstatement_follows_the_phase_two_results_and_drives_phase_three()
    {
        int before = t.Audit.PlannedSampleSize(e, AccountArea.Revenue, ProcedureNature.TestOfDetailsOfBalances);
        Run(() => t.Audit.RunTestsOfControls(e));
        Run(() => t.Audit.RunSubstantiveTestsOfTransactions(e, TestOptions.All));
        t.Sign(e, AuditStepId.PerformTestsOfControls);
        t.Sign(e, AuditStepId.PerformSubstantiveTestsOfTransactions);
        var areas = Run(() => t.Audit.AssessLikelihoodOfMisstatement(e));
        Assert.Equal(Likelihood.High, areas.Single(a => a.Area == AccountArea.Revenue).LikelihoodOfMisstatement);   // 500 + 100 + 500 + 20 > performance materiality
        Assert.Equal(Likelihood.High, e.Risk(AccountArea.Expenses)!.LikelihoodOfMisstatement);
        Assert.NotNull(e.Risk(AccountArea.Equity)!.LikelihoodOfMisstatement);
        Assert.True(t.Audit.PlannedSampleSize(e, AccountArea.Revenue, ProcedureNature.TestOfDetailsOfBalances) > before);
        // the auditor may override with a justification
        Assert.Throws<AccountingException>(() => t.As(AuditTestBook.Senior, () => t.Audit.OverrideLikelihood(e, AccountArea.Equity, Likelihood.High, "")));
        t.As(AuditTestBook.Senior, () => t.Audit.OverrideLikelihood(e, AccountArea.Equity, Likelihood.High, "Unusual capital movements."));
        Run(() => t.Audit.AssessLikelihoodOfMisstatement(e));
        Assert.Equal(Likelihood.High, e.Risk(AccountArea.Equity)!.LikelihoodOfMisstatement);
    }

    [Fact]
    public void seeded_misstatements_accumulate_above_materiality_and_lead_to_a_qualified_opinion()
    {
        Run(() => t.Audit.RunTestsOfControls(e));
        Run(() => t.Audit.RunSubstantiveTestsOfTransactions(e, TestOptions.All));
        var added = Run(() => t.Audit.AccumulateMisstatements(e));
        Assert.Contains(added, m => m.SourceTest == AuditTest.Recomputation && m.Amount == new Rational(500) && m.Type == MisstatementType.Factual);
        Assert.Contains(added, m => m.SourceTest == AuditTest.Cutoff && m.Amount == new Rational(100));
        Assert.Contains(added, m => m.SourceTest == AuditTest.DuplicateDetection);
        Assert.Empty(Run(() => t.Audit.AccumulateMisstatements(e)));                       // idempotent
        var summary = t.Audit.GetMisstatementSummary(e);
        Assert.True(summary.AnyIndividuallyMaterial);
        Assert.True(summary.AggregateMaterial);
        Assert.Equal(new Rational(500), summary.LargestUncorrected);
        Assert.Equal(summary.UncorrectedFactual, summary.UncorrectedTotal);
        Assert.True(summary.ByArea[AccountArea.Revenue] >= new Rational(1120));
        Assert.Equal(OpinionType.Qualified, t.Audit.RecommendOpinion(e).Opinion);
        Assert.Equal(OpinionType.Adverse, t.Audit.RecommendOpinion(e, misstatementsPervasive: true).Opinion);
        // once management corrects them the recommendation is clean again
        foreach (var m in e.Misstatements.ToList()) t.As(AuditTestBook.Senior, () => t.Audit.SetMisstatementCorrected(e, m.Id));
        Assert.Equal(OpinionType.Unqualified, t.Audit.RecommendOpinion(e).Opinion);
        Assert.Equal(summary.UncorrectedTotal, t.Audit.GetMisstatementSummary(e).CorrectedTotal);
    }
}

public class CleanBookTests
{
    [Fact]
    public void a_clean_book_produces_no_exceptions_in_any_engine()
    {
        var t = new AuditTestBook();
        var e = t.NewEngagement();
        t.Plan(e);
        t.LoadPrices(e);
        var controls = t.As(AuditTestBook.Senior, () => t.Audit.RunTestsOfControls(e));
        var transactions = t.As(AuditTestBook.Senior, () => t.Audit.RunSubstantiveTestsOfTransactions(e, TestOptions.All));
        Assert.Equal(4, controls.Count);
        Assert.Equal(9, transactions.Count);
        Assert.All(controls, r => { Assert.Equal(0, r.ExceptionCount); Assert.True(r.ControlEffective); Assert.True(r.ItemsTested > 0); });
        Assert.All(transactions, r => { Assert.Equal(0, r.ExceptionCount); Assert.True(r.KnownMisstatement.IsZero); Assert.True(r.ItemsTested > 0 || r.Test == AuditTest.Cutoff); });
        Assert.DoesNotContain(e.Findings, f => f.Severity != FindingSeverity.Info);
        Assert.All(e.RiskAssessments.Where(r => r.InScope), r => Assert.Equal(RiskLevel.Low, r.EffectiveControlRisk));
        Assert.All(e.Program.Where(p => p.Step is AuditStepId.PerformTestsOfControls or AuditStepId.PerformSubstantiveTestsOfTransactions), p => Assert.Equal(ProcedureStatus.Performed, p.Status));
    }

    [Fact]
    public void a_clean_engagement_runs_end_to_end_to_an_unqualified_report()
    {
        var t = new AuditTestBook();
        var e = t.ReadyForOpinion();
        Assert.DoesNotContain(e.Findings, f => f.Severity != FindingSeverity.Info && f.Disposition == FindingDisposition.Open);
        Assert.Empty(e.Misstatements);
        Assert.All(e.RiskAssessments.Where(r => r.InScope), r => Assert.Equal(Likelihood.Low, r.LikelihoodOfMisstatement));
        var sufficiency = t.Audit.CheckEvidenceSufficiency(e);
        Assert.True(sufficiency.IsSufficient, string.Join(" ", sufficiency.Issues));
        var report = t.Issue(e);
        Assert.Equal(OpinionType.Unqualified, report.Opinion);
        Assert.Equal(EngagementStatus.Issued, e.Status);
        Assert.All(e.Steps, s => Assert.True(s.IsSignedOff));
    }
}
