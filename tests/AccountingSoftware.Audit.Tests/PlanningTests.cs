using AccountingSoftware.Core;

namespace AccountingSoftware.Audit.Tests;

public class PlanningTests
{
    private static AccountingException Fails(Action a, ErrorCode code = ErrorCode.InvalidState)
    {
        var ex = Assert.Throws<AccountingException>(a);
        Assert.Equal(code, ex.Code);
        return ex;
    }

    private static (AuditTestBook, AuditEngagement) AtMateriality()
    {
        var t = new AuditTestBook();
        var e = t.NewEngagement();
        t.Accept(e);
        t.As(AuditTestBook.Senior, () => { foreach (var a in Enum.GetValues<UnderstandingArea>()) t.Audit.DocumentUnderstanding(e, a, "Documented."); });
        t.Sign(e, AuditStepId.UnderstandClientBusinessAndIndustry);
        t.Sign(e, AuditStepId.AssessClientBusinessRisk, "Low business risk.");
        return (t, e);
    }

    [Fact]
    public void financial_figures_and_benchmarks_come_from_kernel_balances()
    {
        var t = new AuditTestBook();
        var e = t.NewEngagement();
        var f = t.Audit.GetFinancials(e);
        Assert.Equal(new Rational(30000), f.TotalRevenue);
        Assert.Equal(new Rational(1853880, 100), f.TotalExpenses);
        Assert.Equal(new Rational(1146120, 100), f.NetIncome);
        Assert.Equal(new Rational(6158465, 100), f.TotalAssets);
        Assert.True(f.TotalLiabilities.IsZero);
        Assert.Equal(f.TotalAssets, f.Equity);
        var b = t.Audit.GetMaterialityBenchmarks(e);
        Assert.Equal(f.TotalRevenue, b[MaterialityBenchmark.TotalRevenue]);
        Assert.Equal(f.TotalAssets, b[MaterialityBenchmark.TotalAssets]);
        Assert.Equal(f.NetIncome, b[MaterialityBenchmark.PreTaxIncome]);
        Assert.Equal(AccountArea.CashAndBank, t.Audit.AreaOf(e, t.Bank));
        Assert.Equal(AccountArea.Receivables, t.Audit.AreaOf(e, t.Receivable));
        Assert.Equal(AccountArea.Expenses, t.Audit.AreaOf(e, t.Rent));
        t.As(AuditTestBook.Partner, () => t.Audit.AssignArea(e, t.Capital, AccountArea.OtherLiabilities));
        Assert.Equal(AccountArea.OtherLiabilities, t.Audit.AreaOf(e, t.Capital));
    }

    [Fact]
    public void materiality_is_a_percentage_of_a_benchmark_with_performance_materiality_and_a_trivial_threshold()
    {
        var (t, e) = AtMateriality();
        var m = t.As(AuditTestBook.Senior, () => t.Audit.SetMateriality(e, MaterialityBenchmark.TotalRevenue));
        Assert.Equal(new Rational(300), m.OverallMateriality);
        Assert.Equal(new Rational(225), m.PerformanceMateriality);
        Assert.Equal(new Rational(15), m.ClearlyTrivialThreshold);
        Assert.Equal("USD", m.Currency);
        Assert.Equal(AuditTestBook.Senior, m.SetBy);
        // 5 % of pre-tax income 11,461.20 = 573.06; 60 % and 4 % of that, rounded to cents
        m = t.As(AuditTestBook.Senior, () => t.Audit.SetMateriality(e, MaterialityBenchmark.PreTaxIncome, performancePercentage: 60, clearlyTrivialPercentage: 4, rationale: "Profit-oriented entity"));
        Assert.Equal(new Rational(57306, 100), m.OverallMateriality);
        Assert.Equal(new Rational(34384, 100), m.PerformanceMateriality);
        Assert.Equal(new Rational(2292, 100), m.ClearlyTrivialThreshold);
        Assert.Equal(new Rational(5), m.Percentage);
        Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.SetMateriality(e, MaterialityBenchmark.TotalRevenue, 0)), ErrorCode.InvalidArgument);
        Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.SetMateriality(e, MaterialityBenchmark.TotalRevenue, 1, 50, 60)), ErrorCode.InvalidArgument);
        Assert.Equal(new Rational(1), AuditService.DefaultMaterialityPercentage(MaterialityBenchmark.TotalAssets));
        Assert.Equal(new Rational(2), AuditService.DefaultMaterialityPercentage(MaterialityBenchmark.Equity));
    }

    [Fact]
    public void the_audit_risk_model_derives_detection_risk_and_extent_per_area()
    {
        var (t, e) = AtMateriality();
        var step4 = AuditStepId.SetMaterialityAndAssessAcceptedAuditRiskAndInherentRisk;
        t.As(AuditTestBook.Senior, () => t.Audit.SetMateriality(e, MaterialityBenchmark.TotalRevenue));
        Assert.Contains(t.Audit.GetCompletionIssues(e, step4), i => i.Contains("Inherent risk not assessed: Revenue"));
        t.As(AuditTestBook.Senior, () =>
        {
            foreach (var r in e.RiskAssessments.Where(r => r.InScope).ToList()) t.Audit.AssessInherentRisk(e, r.Area, RiskLevel.Moderate);
            t.Audit.AssessInherentRisk(e, AccountArea.Revenue, RiskLevel.High, "Presumed fraud risk in revenue recognition.");
        });
        var revenue = e.Risk(AccountArea.Revenue)!;
        // control risk not assessed yet: maximum is assumed -> PDR = 5 % / (80 % x 100 %) = 6.25 %
        Assert.Equal(new Rational(625, 10000), revenue.PlannedDetectionRisk);
        Assert.Equal(EvidenceExtent.Extensive, revenue.Extent);
        t.Sign(e, step4);

        // control risk below maximum needs a control whose design is effective
        var step5 = AuditStepId.UnderstandInternalControlAndAssessControlRisk;
        Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.AssessControlRisk(e, AccountArea.Revenue, RiskLevel.Low)));
        var c = t.As(AuditTestBook.Senior, () => t.Audit.AddControl(e, new InternalControl { Area = AccountArea.Revenue, Objective = "Invoices are priced correctly", Description = "Prices come from the approved list", TestedBy = AuditTest.PricingAccuracy }));
        Assert.Contains(t.Audit.GetCompletionIssues(e, step5), i => i.Contains("Design of control not evaluated"));
        Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.AssessControlRisk(e, AccountArea.Revenue, RiskLevel.Low)));
        t.As(AuditTestBook.Senior, () =>
        {
            t.Audit.EvaluateControlDesign(e, c.Id, ControlDesignEvaluation.Effective, "Walkthrough performed.");
            t.Audit.AssessControlRisk(e, AccountArea.Revenue, RiskLevel.Low, "Automated price lookup.");
            foreach (var r in e.RiskAssessments.Where(r => r.InScope && r.Area != AccountArea.Revenue).ToList()) t.Audit.AssessControlRisk(e, r.Area, RiskLevel.Maximum);
        });
        // PDR = 5 % / (80 % x 40 %) = 15.625 %
        Assert.Equal(new Rational(15625, 100000), revenue.PlannedDetectionRisk);
        Assert.Equal(EvidenceExtent.Substantial, revenue.Extent);
        Assert.True(revenue.PlanToRelyOnControls);
        Assert.Equal(SubstantiveApproach.AnalyticalProceduresEmphasis, revenue.Approach);
        var expenses = e.Risk(AccountArea.Expenses)!;
        Assert.Equal(new Rational(5, 100) / new Rational(6, 10), expenses.PlannedDetectionRisk);
        Assert.Equal(EvidenceExtent.Extensive, expenses.Extent);
        Assert.False(expenses.PlanToRelyOnControls);
        Assert.Equal(RiskModel.PlannedDetectionRisk(e.AcceptedAuditRisk, RiskLevel.High, RiskLevel.Low), revenue.PlannedDetectionRisk);
        Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.SetAcceptedAuditRisk(e, 1)), ErrorCode.InvalidArgument);
    }

    [Fact]
    public void the_plan_and_program_follow_from_the_risk_assessment()
    {
        var t = new AuditTestBook();
        var e = t.NewEngagement();
        t.Plan(e, relyOnControls: true);
        Assert.NotNull(e.Plan);
        Assert.Contains("Widget Works Ltd", e.Plan!.Scope);
        Assert.Contains("SCOPE", e.Plan.Text);
        Assert.Equal(AuditTestBook.Senior, e.Plan.GeneratedBy);
        // tests of controls only where reliance is planned; every Phase II and III step has procedures
        Assert.Equal(4, e.Program.Count(p => p.Nature == ProcedureNature.TestOfControls));
        Assert.Equal(9, e.Program.Count(p => p.Step == AuditStepId.PerformSubstantiveTestsOfTransactions));
        Assert.Equal(4, e.Program.Count(p => p.Step == AuditStepId.PerformAnalyticalProcedures));          // no budget in this book
        Assert.Contains(e.Program, p => p.Test == AuditTest.BankReconciliationReperformance && p.Area == AccountArea.CashAndBank);
        Assert.Contains(e.Program, p => p.Test == AuditTest.ReceivableConfirmation && p.Area == AccountArea.Receivables && p.Method == EvidenceMethod.Confirmation);
        Assert.Contains(e.Program, p => p.Test == AuditTest.UnrecordedLiabilitiesSearch && p.Area == AccountArea.Payables);
        Assert.Contains(e.Program, p => p.Test == AuditTest.YearEndScrutiny);
        Assert.DoesNotContain(e.Program, p => p.Area is AccountArea.Inventory or AccountArea.FixedAssets or AccountArea.Investments);
        Assert.All(e.Program, p => { Assert.Equal(ProcedureStatus.Planned, p.Status); Assert.NotEmpty(p.Description); Assert.NotEmpty(p.Assertions); });
        Assert.All(e.Program.Where(p => p.Test == AuditTest.DetailSampling), p => Assert.True(p.SampleSize > 0));
        Assert.All(e.Program, p => Assert.Equal(ProcedureCatalog.Find(p.Test)!.Step, p.Step));

        // no reliance: no tests of controls, larger samples
        var t2 = new AuditTestBook();
        var e2 = t2.NewEngagement();
        t2.Plan(e2, relyOnControls: false);
        Assert.DoesNotContain(e2.Program, p => p.Nature == ProcedureNature.TestOfControls);
        int Size(AuditEngagement x) => x.Program.First(p => p.Test == AuditTest.DetailSampling && p.Area == AccountArea.Expenses).SampleSize!.Value;
        Assert.True(Size(e2) > Size(e));
        Assert.Equal(EvidenceExtent.Extensive, e2.Risk(AccountArea.Expenses)!.Extent);
        Assert.Equal(EvidenceExtent.Substantial, e.Risk(AccountArea.Expenses)!.Extent);
    }

    [Fact]
    public void the_program_can_be_tailored_and_regenerated_without_losing_custom_procedures()
    {
        var t = new AuditTestBook();
        var e = t.NewEngagement();
        t.Plan(e);
        t.As(AuditTestBook.Partner, () => t.Audit.ReopenStep(e, AuditStepId.DevelopOverallAuditPlanAndAuditProgram, "Tailoring."));
        var custom = t.As(AuditTestBook.Senior, () => t.Audit.AddProcedure(e, new PlannedProcedure
        {
            Step = AuditStepId.PerformTestsOfDetailsOfBalances, Area = AccountArea.Equity, Description = "Inspect share register", Method = EvidenceMethod.Inspection, Nature = ProcedureNature.TestOfDetailsOfBalances,
        }));
        var vouching = e.Program.First(p => p.Test == AuditTest.Vouching);
        t.As(AuditTestBook.Senior, () => t.Audit.UpdateProcedure(e, vouching.Id, p => p.SampleSize = 17));
        Assert.Equal(17, vouching.SampleSize);
        var removed = e.Program.First(p => p.Test == AuditTest.MonthlyTrend);
        t.As(AuditTestBook.Senior, () => t.Audit.RemoveProcedure(e, removed.Id));
        Assert.DoesNotContain(e.Program, p => p.Test == AuditTest.MonthlyTrend);
        int count = e.Program.Count;
        t.As(AuditTestBook.Senior, () => t.Audit.GeneratePlanAndProgram(e));
        Assert.Contains(e.Program, p => p.Id == custom.Id);
        Assert.Contains(e.Program, p => p.Test == AuditTest.MonthlyTrend);                 // standard procedures come back
        Assert.Equal(count + 1, e.Program.Count);
    }

    [Fact]
    public void business_risks_link_to_areas_and_assertions_and_significant_ones_need_a_response()
    {
        var t = new AuditTestBook();
        var e = t.NewEngagement();
        t.Accept(e);
        t.As(AuditTestBook.Senior, () => { foreach (var a in Enum.GetValues<UnderstandingArea>()) t.Audit.DocumentUnderstanding(e, a, "Documented."); });
        t.Sign(e, AuditStepId.UnderstandClientBusinessAndIndustry);
        var step = AuditStepId.AssessClientBusinessRisk;
        var risk = t.As(AuditTestBook.Senior, () => t.Audit.AddBusinessRisk(e, new BusinessRisk
        {
            Description = "Bank covenant close to breach", Likelihood = Likelihood.High, Impact = Likelihood.High, AffectedAreas = { AccountArea.OtherLiabilities }, Assertions = { Assertion.Presentation },
        }));
        Assert.True(risk.Significant);
        Assert.Contains(t.Audit.GetCompletionIssues(e, step), i => i.Contains("Significant business risk without a response"));
        Assert.Contains(t.Audit.GetCompletionIssues(e, step), i => i.Contains("conclusion"));
        t.As(AuditTestBook.Senior, () => t.Audit.UpdateBusinessRisk(e, risk.Id, r => r.Response = "Covenant calculation re-performed; going-concern checklist extended."));
        t.Sign(e, step, "Business risk is high; see response.");
        Assert.Equal("Business risk is high; see response.", e.Step(step).Conclusion);
        Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.RemoveBusinessRisk(e, risk.Id)));          // the step is signed
    }

    [Fact]
    public void only_team_members_work_on_an_engagement()
    {
        var t = new AuditTestBook();
        var e = t.NewEngagement();
        Fails(() => t.As(AuditTestBook.Clerk, () => t.Audit.AddNote(e, AuditStepId.AcceptClientAndPerformInitialPlanning, "client staff")));
        t.As(AuditTestBook.Partner, () => t.Audit.AddTeamMember(e, "junior", TeamRole.Staff, "Jo Junior"));
        t.As("junior", () => t.Audit.AddNote(e, AuditStepId.AcceptClientAndPerformInitialPlanning, "Welcome."));
        t.As(AuditTestBook.Partner, () => t.Audit.RemoveTeamMember(e, "junior"));
        Fails(() => t.As("junior", () => t.Audit.AddNote(e, AuditStepId.AcceptClientAndPerformInitialPlanning, "Again.")));
        Fails(() => t.As(AuditTestBook.Partner, () => t.Audit.RemoveTeamMember(e, AuditTestBook.Partner)));
    }
}
