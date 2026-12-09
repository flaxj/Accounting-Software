using AccountingSoftware.Business;
using AccountingSoftware.Core;
using AccountingSoftware.Reconciliation;
using AccountingSoftware.Scheduling;

namespace AccountingSoftware.Audit;

/// <summary>Registration and constants of the Audit module.</summary>
public static class AuditModule
{
    /// <summary>Module name.</summary>
    public const string Name = "Audit";
    /// <summary>Discriminator of the persisted <see cref="AuditEngagement"/> collection.</summary>
    public const string EngagementDiscriminator = "audit.engagement";
    /// <summary>Journal category of the events the module records.</summary>
    public const string JournalCategory = "audit.engagement";

    private static readonly object Gate = new();
    private static bool _registered;

    /// <summary>
    /// Registers the module's entity type (idempotent). Also registers Business, Reconciliation and Scheduling,
    /// whose data the audit procedures read.
    /// </summary>
    public static void Register()
    {
        lock (Gate)
        {
            if (_registered) return;
            BusinessModule.Register();
            ReconciliationModule.Register();
            SchedulingModule.Register();
            BookSerializer.RegisterModule<AuditEngagement>(EngagementDiscriminator);
            _registered = true;
        }
    }
}

/// <summary>Book extension giving access to the audit facade.</summary>
public static class AuditBookExtensions
{
    /// <summary>The audit service of this book (one instance per book).</summary>
    public static AuditService Audit(this Book book) => AuditService.For(book);
}

/// <summary>Static description of a workflow step.</summary>
/// <param name="Step">The step.</param>
/// <param name="Phase">Its phase.</param>
/// <param name="Title">Title as in the article.</param>
/// <param name="Prerequisites">Steps that must be completed (or not applicable) before this one can start.</param>
public sealed record StepDefinition(AuditStepId Step, AuditPhase Phase, string Title, IReadOnlyList<AuditStepId> Prerequisites);

/// <summary>The phases and steps of the article's "Stages of an audit", in order, with their prerequisites.</summary>
public static class AuditWorkflow
{
    /// <summary>
    /// Title of a phase. The wording is normalised (imperative, plural "tests"): the article's own headings read
    /// "Phase I: planning of audit and design an audit approach" and "Phase II: perform test of controls and
    /// substantive test of transactions"; Phases III and IV follow the article.
    /// </summary>
    public static string PhaseTitle(AuditPhase phase) => phase switch
    {
        AuditPhase.PhaseI => "Phase I: plan and design an audit approach",
        AuditPhase.PhaseII => "Phase II: perform tests of controls and substantive tests of transactions",
        AuditPhase.PhaseIII => "Phase III: perform analytical procedures and tests of details of balances",
        _ => "Phase IV: complete the audit and issue an audit report",
    };

    /// <summary>All steps in the article's order.</summary>
    public static IReadOnlyList<StepDefinition> Steps { get; } = Build();

    /// <summary>The definition of a step.</summary>
    public static StepDefinition Definition(AuditStepId step) => Steps.First(s => s.Step == step);

    /// <summary>The only step that may be marked not applicable: tests of controls, when control risk is kept at maximum.</summary>
    public static bool MayBeNotApplicable(AuditStepId step) => step == AuditStepId.PerformTestsOfControls;

    private static IReadOnlyList<StepDefinition> Build()
    {
        static StepDefinition S(AuditStepId s, AuditPhase p, string t, params AuditStepId[] pre) => new(s, p, t, pre);
        var i = AuditPhase.PhaseI; var ii = AuditPhase.PhaseII; var iii = AuditPhase.PhaseIII; var iv = AuditPhase.PhaseIV;
        return new[]
        {
            S(AuditStepId.AcceptClientAndPerformInitialPlanning, i, "Accept client and perform initial planning"),
            S(AuditStepId.UnderstandClientBusinessAndIndustry, i, "Understand the client's business and industry", AuditStepId.AcceptClientAndPerformInitialPlanning),
            S(AuditStepId.AssessClientBusinessRisk, i, "Assess client's business risk", AuditStepId.UnderstandClientBusinessAndIndustry),
            S(AuditStepId.SetMaterialityAndAssessAcceptedAuditRiskAndInherentRisk, i, "Set materiality and assess accepted audit risk and inherent risk", AuditStepId.AssessClientBusinessRisk),
            S(AuditStepId.UnderstandInternalControlAndAssessControlRisk, i, "Understand internal control and assess control risk", AuditStepId.SetMaterialityAndAssessAcceptedAuditRiskAndInherentRisk),
            S(AuditStepId.DevelopOverallAuditPlanAndAuditProgram, i, "Develop overall audit plan and audit program", AuditStepId.UnderstandInternalControlAndAssessControlRisk),
            // tests of controls and substantive tests of transactions are often performed together
            S(AuditStepId.PerformTestsOfControls, ii, "Perform tests of controls", AuditStepId.DevelopOverallAuditPlanAndAuditProgram),
            S(AuditStepId.PerformSubstantiveTestsOfTransactions, ii, "Perform substantive tests of transactions", AuditStepId.DevelopOverallAuditPlanAndAuditProgram),
            S(AuditStepId.AssessLikelihoodOfMisstatementInFinancialStatements, ii, "Assess likelihood of misstatement in financial statements",
                AuditStepId.PerformTestsOfControls, AuditStepId.PerformSubstantiveTestsOfTransactions),
            S(AuditStepId.PerformAnalyticalProcedures, iii, "Perform analytical procedures", AuditStepId.AssessLikelihoodOfMisstatementInFinancialStatements),
            S(AuditStepId.PerformTestsOfDetailsOfBalances, iii, "Perform tests of details of balances", AuditStepId.AssessLikelihoodOfMisstatementInFinancialStatements),
            S(AuditStepId.AccumulateEvidenceAndFormOverallConclusion, iv, "Accumulate evidence and form an overall conclusion",
                AuditStepId.PerformAnalyticalProcedures, AuditStepId.PerformTestsOfDetailsOfBalances),
            S(AuditStepId.IssueAuditReport, iv, "Issue audit report", AuditStepId.AccumulateEvidenceAndFormOverallConclusion),
        };
    }
}
