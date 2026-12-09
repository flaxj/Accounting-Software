using System.Text.Json.Serialization;
using AccountingSoftware.Core;

namespace AccountingSoftware.Audit;

/// <summary>
/// One financial-audit engagement, persisted in the book (<c>audit.engagement</c>). It holds the whole working-paper
/// file: workflow steps, planning data, test results, findings, misstatements, the opinion and the issued report.
/// Change it only through <see cref="AuditService"/>, which enforces the workflow, the lock and the audit trail.
/// </summary>
public sealed class AuditEngagement : ModuleEntity
{
    /// <summary>Name of the audited entity (the client).</summary>
    public string ClientName { get; set; } = "";
    /// <summary>First day of the audited period.</summary>
    public DateOnly PeriodStart { get; set; }
    /// <summary>Last day of the audited period.</summary>
    public DateOnly PeriodEnd { get; set; }
    /// <summary>Interim date of a hard/fast close; null when all work is done at period end.</summary>
    public DateOnly? InterimDate { get; set; }
    /// <summary>First day of the comparative period (default: same length immediately before).</summary>
    public DateOnly PriorPeriodStart { get; set; }
    /// <summary>Last day of the comparative period.</summary>
    public DateOnly PriorPeriodEnd { get; set; }
    /// <summary>Name of the reporting framework (the "specified criteria"), e.g. "IFRS".</summary>
    public string ReportingFramework { get; set; } = "International Financial Reporting Standards (IFRS)";
    /// <summary>Kind of criteria, including the cash-basis option.</summary>
    public ReportingBasis ReportingBasis { get; set; } = ReportingBasis.InternationalAccountingStandards;
    /// <summary>Auditing standards the audit is conducted under.</summary>
    public string AuditingStandards { get; set; } = "International Standards on Auditing (ISA)";
    /// <summary>Regulator suspected contraventions are reported to.</summary>
    public string Regulator { get; set; } = "the regulator";
    /// <summary>Addressee of the auditor's report.</summary>
    public string Addressee { get; set; } = "";
    /// <summary>Audit firm name.</summary>
    public string AuditFirm { get; set; } = "";
    /// <summary>User name of the lead auditor (engagement partner).</summary>
    public string LeadAuditor { get; set; } = "";
    /// <summary>The engagement team.</summary>
    public List<TeamMember> Team { get; set; } = new();
    /// <summary>In progress or issued (locked).</summary>
    public EngagementStatus Status { get; set; } = EngagementStatus.InProgress;
    /// <summary>Base seed of all sampling in this engagement.</summary>
    public int Seed { get; set; } = 20240101;

    /// <summary>Client acceptance and engagement letter.</summary>
    public EngagementAcceptance Acceptance { get; set; } = new();
    /// <summary>Independence declaration with threats and safeguards.</summary>
    public IndependenceDeclaration Independence { get; set; } = new();
    /// <summary>The workflow steps in the article's order.</summary>
    public List<AuditStep> Steps { get; set; } = new();

    /// <summary>Understanding-the-entity questionnaire: the article's six items, the first one split in two (seven entries).</summary>
    public List<UnderstandingEntry> Understanding { get; set; } = new();
    /// <summary>Business-risk register.</summary>
    public List<BusinessRisk> BusinessRisks { get; set; } = new();
    /// <summary>Materiality, once set.</summary>
    public MaterialityAssessment? Materiality { get; set; }
    /// <summary>Accepted (acceptable) audit risk, e.g. 5/100.</summary>
    public Rational AcceptedAuditRisk { get; set; } = new(5, 100);
    /// <summary>Risk assessment per account area.</summary>
    public List<AreaRiskAssessment> RiskAssessments { get; set; } = new();
    /// <summary>Documented internal controls.</summary>
    public List<InternalControl> Controls { get; set; } = new();
    /// <summary>Auditor overrides of the account-to-area mapping (apply to the account and its descendants).</summary>
    public List<AreaAssignment> AreaAssignments { get; set; } = new();
    /// <summary>Overall audit plan.</summary>
    public AuditPlan? Plan { get; set; }
    /// <summary>Detailed audit program: the planned procedures.</summary>
    public List<PlannedProcedure> Program { get; set; } = new();
    /// <summary>Thresholds and parameters of the automated procedures.</summary>
    public AuditSettings Settings { get; set; } = new();
    /// <summary>Approved price list loaded by the auditor.</summary>
    public List<ApprovedPrice> PriceList { get; set; } = new();

    /// <summary>Latest result of every automated or recorded test.</summary>
    public List<TestResult> TestResults { get; set; } = new();
    /// <summary>Exceptions and items needing attention.</summary>
    public List<AuditFinding> Findings { get; set; } = new();
    /// <summary>Analytical-procedure lines.</summary>
    public List<AnalyticalItem> Analytics { get; set; } = new();
    /// <summary>Re-performed bank reconciliations.</summary>
    public List<BankReconciliationReperformance> BankReconciliations { get; set; } = new();
    /// <summary>Confirmation log (bank, receivables, payables, custodians).</summary>
    public List<ConfirmationRequest> Confirmations { get; set; } = new();
    /// <summary>Vendor statement reconciliations.</summary>
    public List<VendorStatementReconciliation> VendorStatements { get; set; } = new();
    /// <summary>Physical count sheets.</summary>
    public List<CountSheet> CountSheets { get; set; } = new();
    /// <summary>Depreciation re-computations.</summary>
    public List<DepreciationCheck> DepreciationChecks { get; set; } = new();
    /// <summary>Samples selected for tests of details.</summary>
    public List<DetailSample> DetailSamples { get; set; } = new();
    /// <summary>Roll-forward reconciliation lines of a hard close.</summary>
    public List<RollForwardLine> RollForward { get; set; } = new();
    /// <summary>Account balances at the interim date as they stood when the interim work was done (hard close).</summary>
    public List<InterimBalance> InterimBalances { get; set; } = new();
    /// <summary>How the confirmation samples were selected (population, method, seed, interval), per area.</summary>
    public List<ConfirmationSelection> ConfirmationSelections { get; set; } = new();

    /// <summary>Summary of identified misstatements.</summary>
    public List<Misstatement> Misstatements { get; set; } = new();
    /// <summary>Scope limitations register.</summary>
    public List<ScopeLimitation> ScopeLimitations { get; set; } = new();
    /// <summary>Register of suspected contraventions to report to the regulator.</summary>
    public List<SuspectedContravention> Contraventions { get; set; } = new();
    /// <summary>Control deficiencies for the management letter.</summary>
    public List<ControlDeficiency> ControlDeficiencies { get; set; } = new();
    /// <summary>Subsequent-events checklist.</summary>
    public List<ChecklistItem> SubsequentEvents { get; set; } = new();
    /// <summary>Going-concern checklist.</summary>
    public List<ChecklistItem> GoingConcern { get; set; } = new();
    /// <summary>Management-representation checklist.</summary>
    public List<ChecklistItem> ManagementRepresentations { get; set; } = new();
    /// <summary>The opinion formed in Phase IV.</summary>
    public OpinionDecision? Opinion { get; set; }
    /// <summary>The issued report; set once, never changed.</summary>
    public IssuedReport? Report { get; set; }
    /// <summary>Who did what in this engagement.</summary>
    public List<AuditTrailEntry> Trail { get; set; } = new();

    /// <summary>True once the report has been issued; the engagement is immutable from then on.</summary>
    [JsonIgnore] public bool IsLocked => Status == EngagementStatus.Issued;

    /// <summary>The step record of <paramref name="id"/>.</summary>
    public AuditStep Step(AuditStepId id) => Steps.First(s => s.Step == id);
    /// <summary>The risk assessment of an area, or null when the area is not present.</summary>
    public AreaRiskAssessment? Risk(AccountArea area) => RiskAssessments.FirstOrDefault(r => r.Area == area);
    /// <summary>The latest result of a test (optionally of one subject, e.g. an account), or null.</summary>
    public TestResult? Result(AuditTest test, Guid? subjectId = null) =>
        TestResults.LastOrDefault(r => r.Test == test && (subjectId is null || r.SubjectId == subjectId));
    /// <summary>The findings of a test.</summary>
    public IEnumerable<AuditFinding> FindingsOf(AuditTest test) => Findings.Where(f => f.Test == test);
}

/// <summary>A member of the engagement team.</summary>
public sealed class TeamMember
{
    public string User { get; set; } = "";
    public string Name { get; set; } = "";
    public TeamRole Role { get; set; }
}

/// <summary>Client acceptance: checklist and engagement letter.</summary>
public sealed class EngagementAcceptance
{
    public List<ChecklistItem> Checklist { get; set; } = new();
    public bool EngagementLetterSigned { get; set; }
    public DateOnly? EngagementLetterDate { get; set; }
    public string EngagementLetterReference { get; set; } = "";
    public bool Accepted { get; set; }
    public string? AcceptedBy { get; set; }
    public DateTimeOffset? AcceptedAt { get; set; }
}

/// <summary>A question of a checklist with its answer.</summary>
public sealed class ChecklistItem
{
    public string Key { get; set; } = "";
    public string Question { get; set; } = "";
    public ChecklistAnswer Answer { get; set; }
    public string Comment { get; set; } = "";
    public string? AnsweredBy { get; set; }
    public DateTimeOffset? AnsweredAt { get; set; }
    /// <summary>The answer that raises no concern; any other answer needs a comment.</summary>
    public ChecklistAnswer Expected { get; set; } = ChecklistAnswer.Yes;
}

/// <summary>The auditor's independence declaration.</summary>
public sealed class IndependenceDeclaration
{
    public bool Declared { get; set; }
    public string? DeclaredBy { get; set; }
    public DateTimeOffset? DeclaredAt { get; set; }
    public string Statement { get; set; } = "";
    public List<IndependenceThreat> Threats { get; set; } = new();
    /// <summary>True when a significant threat has no safeguard: the auditor lacks independence.</summary>
    [JsonIgnore] public bool Impaired => Threats.Any(t => t.Significant && string.IsNullOrWhiteSpace(t.Safeguard));
}

/// <summary>A threat to independence and the safeguard applied.</summary>
public sealed class IndependenceThreat
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public IndependenceThreatType Type { get; set; }
    public string Description { get; set; } = "";
    public bool Significant { get; set; } = true;
    public string Safeguard { get; set; } = "";
}

/// <summary>A workflow step with its sign-offs and working papers.</summary>
public sealed class AuditStep
{
    public AuditStepId Step { get; set; }
    public StepStatus Status { get; set; }
    public string? StartedBy { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    /// <summary>Preparer sign-off.</summary>
    public string? PreparedBy { get; set; }
    public DateTimeOffset? PreparedAt { get; set; }
    /// <summary>Reviewer sign-off (never the preparer).</summary>
    public string? ReviewedBy { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public string? NotApplicableReason { get; set; }
    public int ReopenCount { get; set; }
    public string? LastReopenReason { get; set; }
    public List<WorkingPaperNote> Notes { get; set; } = new();
    public List<EvidenceItem> Evidence { get; set; } = new();
    public string Conclusion { get; set; } = "";
    /// <summary>Completed (or not applicable) and, when completed, reviewed.</summary>
    [JsonIgnore] public bool IsSignedOff => Status == StepStatus.NotApplicable || (Status == StepStatus.Completed && ReviewedBy is not null);
    /// <summary>Completed or not applicable.</summary>
    [JsonIgnore] public bool IsDone => Status is StepStatus.Completed or StepStatus.NotApplicable;
}

/// <summary>A note in a working paper.</summary>
public sealed class WorkingPaperNote
{
    public DateTimeOffset At { get; set; }
    public string User { get; set; } = "";
    public string Text { get; set; } = "";
}

/// <summary>An item of audit evidence.</summary>
public sealed class EvidenceItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>Set for evidence the module records itself (e.g. "checklist/acceptance/integrity"); a new record with the same key replaces the old one.</summary>
    public string? Key { get; set; }
    public EvidenceMethod Method { get; set; }
    public string Description { get; set; } = "";
    public List<string> DocumentReferences { get; set; } = new();
    public List<Guid> TransactionIds { get; set; } = new();
    public List<Guid> SplitIds { get; set; } = new();
    public List<Guid> AccountIds { get; set; } = new();
    /// <summary>Linked module entities such as invoices.</summary>
    public List<Guid> EntityIds { get; set; } = new();
    public string ObtainedFrom { get; set; } = "";
    public DateOnly? ObtainedOn { get; set; }
    public Guid? ProcedureId { get; set; }
    public string RecordedBy { get; set; } = "";
    public DateTimeOffset RecordedAt { get; set; }
}

/// <summary>One sub-area of the understanding-the-entity questionnaire.</summary>
public sealed class UnderstandingEntry
{
    public UnderstandingArea Area { get; set; }
    public string Question { get; set; } = "";
    public string Response { get; set; } = "";
    public string? DocumentedBy { get; set; }
    public DateTimeOffset? DocumentedAt { get; set; }
}

/// <summary>A client business risk.</summary>
public sealed class BusinessRisk
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Description { get; set; } = "";
    public Likelihood Likelihood { get; set; } = Likelihood.Moderate;
    public Likelihood Impact { get; set; } = Likelihood.Moderate;
    public List<AccountArea> AffectedAreas { get; set; } = new();
    public List<Guid> AffectedAccountIds { get; set; } = new();
    public List<Assertion> Assertions { get; set; } = new();
    public string Response { get; set; } = "";
    /// <summary>Likelihood times impact (1..9).</summary>
    [JsonIgnore] public int Score => (int)Likelihood * (int)Impact;
    /// <summary>A score of 6 or more.</summary>
    [JsonIgnore] public bool Significant => Score >= 6;
}

/// <summary>Materiality as set in Phase I.</summary>
public sealed class MaterialityAssessment
{
    public MaterialityBenchmark Benchmark { get; set; }
    public Rational BenchmarkAmount { get; set; }
    /// <summary>Percent of the benchmark, e.g. 1 for 1 %.</summary>
    public Rational Percentage { get; set; }
    /// <summary>Performance materiality as a percent of overall materiality.</summary>
    public Rational PerformancePercentage { get; set; }
    /// <summary>Clearly-trivial threshold as a percent of overall materiality.</summary>
    public Rational ClearlyTrivialPercentage { get; set; }
    public Rational OverallMateriality { get; set; }
    public Rational PerformanceMateriality { get; set; }
    public Rational ClearlyTrivialThreshold { get; set; }
    public string Rationale { get; set; } = "";
    public string Currency { get; set; } = "";
    public string SetBy { get; set; } = "";
    public DateTimeOffset SetAt { get; set; }
}

/// <summary>Risk assessment of one account area.</summary>
public sealed class AreaRiskAssessment
{
    public AccountArea Area { get; set; }
    /// <summary>The area has balances or activity in the period.</summary>
    public bool InScope { get; set; }
    /// <summary>Size of the area (absolute period-end balance or period total).</summary>
    public Rational BookAmount { get; set; }
    public RiskLevel? InherentRisk { get; set; }
    public string InherentRiskRationale { get; set; } = "";
    /// <summary>Preliminary control risk from the understanding of internal control.</summary>
    public RiskLevel? ControlRisk { get; set; }
    public string ControlRiskRationale { get; set; } = "";
    /// <summary>The auditor plans to reduce control risk below maximum, so tests of controls are required.</summary>
    public bool PlanToRelyOnControls { get; set; }
    /// <summary>Control risk after the tests of controls.</summary>
    public RiskLevel? RevisedControlRisk { get; set; }
    /// <summary>Assessed likelihood of misstatement after Phase II.</summary>
    public Likelihood? LikelihoodOfMisstatement { get; set; }
    public string LikelihoodRationale { get; set; } = "";
    public bool LikelihoodOverridden { get; set; }
    /// <summary>AAR / (IR x CR), capped at 1.</summary>
    public Rational? PlannedDetectionRisk { get; set; }
    public EvidenceExtent? Extent { get; set; }
    public SubstantiveApproach? Approach { get; set; }
    /// <summary>The control risk the substantive work is based on.</summary>
    [JsonIgnore] public RiskLevel EffectiveControlRisk => RevisedControlRisk ?? (PlanToRelyOnControls ? ControlRisk ?? RiskLevel.Maximum : RiskLevel.Maximum);
}

/// <summary>A documented internal control.</summary>
public sealed class InternalControl
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public AccountArea Area { get; set; }
    public string Objective { get; set; } = "";
    public string Description { get; set; } = "";
    public bool Preventive { get; set; } = true;
    public string Frequency { get; set; } = "";
    public string Owner { get; set; } = "";
    public bool KeyControl { get; set; } = true;
    /// <summary>The automated test of controls that tests this control, if any.</summary>
    public AuditTest? TestedBy { get; set; }
    public ControlDesignEvaluation Design { get; set; }
    public string DesignNotes { get; set; } = "";
}

/// <summary>Assigns an account (and its descendants) to an area.</summary>
public sealed class AreaAssignment
{
    public Guid AccountId { get; set; }
    public AccountArea Area { get; set; }
}

/// <summary>The overall audit plan (audit strategy).</summary>
public sealed class AuditPlan
{
    public string Scope { get; set; } = "";
    public string Approach { get; set; } = "";
    public string Timing { get; set; } = "";
    public string Staffing { get; set; } = "";
    public string GeneratedBy { get; set; } = "";
    public DateTimeOffset GeneratedAt { get; set; }
    /// <summary>The whole plan as text.</summary>
    [JsonIgnore] public string Text => $"SCOPE\n{Scope}\n\nAPPROACH\n{Approach}\n\nTIMING\n{Timing}\n\nSTAFFING\n{Staffing}\n";
}

/// <summary>A planned procedure of the audit program: nature, timing and extent.</summary>
public sealed class PlannedProcedure
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public AuditStepId Step { get; set; }
    public AccountArea Area { get; set; }
    public AuditTest Test { get; set; }
    public ProcedureNature Nature { get; set; }
    public EvidenceMethod Method { get; set; }
    public ProcedureTiming Timing { get; set; } = ProcedureTiming.PeriodEnd;
    public EvidenceExtent Extent { get; set; } = EvidenceExtent.Moderate;
    /// <summary>Planned sample size; null when the whole population is examined.</summary>
    public int? SampleSize { get; set; }
    public string Description { get; set; } = "";
    public List<Assertion> Assertions { get; set; } = new();
    /// <summary>Added or edited by the auditor; regeneration keeps it as is.</summary>
    public bool IsCustom { get; set; }
    public ProcedureStatus Status { get; set; }
    public string? PerformedBy { get; set; }
    public DateTimeOffset? PerformedAt { get; set; }
    public string? ReviewedBy { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public string ResultSummary { get; set; } = "";
    public string? NotPerformedReason { get; set; }
}

/// <summary>Parameters of the automated procedures. All amounts are in the book's default currency.</summary>
public sealed class AuditSettings
{
    /// <summary>Transactions at or above this amount need approval; null = performance materiality.</summary>
    public Rational? AuthorizationThreshold { get; set; }
    /// <summary>Tolerable deviation rate of tests of controls (fraction).</summary>
    public Rational TolerableDeviationRate { get; set; } = new(5, 100);
    /// <summary>Days after the last reconciliation that still count as "up to period end".</summary>
    public int ReconciliationGraceDays { get; set; }
    /// <summary>Unreconciled items older than this many days before period end are exceptions.</summary>
    public int OldUnreconciledItemDays { get; set; } = 90;
    /// <summary>An entry made more than this many days after its posting date is backdated.</summary>
    public int BackdatingDays { get; set; } = 30;
    /// <summary>Manual entries that are a multiple of this amount are "round".</summary>
    public Rational RoundAmountUnit { get; set; } = 1000;
    /// <summary>Smallest amount the round-amount test looks at.</summary>
    public Rational RoundAmountMinimum { get; set; } = 1000;
    /// <summary>Public holidays for the unusual-entry test.</summary>
    public List<DateOnly> Holidays { get; set; } = new();
    /// <summary>Days either side of period end the cutoff test looks at.</summary>
    public int CutoffDays { get; set; } = 10;
    /// <summary>Smallest transaction the vouching test selects; null = the clearly-trivial threshold.</summary>
    public Rational? VouchingMinimumAmount { get; set; }
    /// <summary>Fluctuation (percent) above which an analytical line is flagged.</summary>
    public Rational AnalyticsThresholdPercent { get; set; } = 10;
    /// <summary>Common-size shift (percentage points) above which a line is flagged.</summary>
    public Rational CommonSizeThresholdPoints { get; set; } = 5;
    /// <summary>Ratio change (percent) above which a ratio is flagged.</summary>
    public Rational RatioThresholdPercent { get; set; } = 20;
    /// <summary>A month is an outlier when it deviates from the median of the other months by more than this factor times their median absolute deviation.</summary>
    public Rational TrendOutlierFactor { get; set; } = 3;
    /// <summary>Accounts that are cost of sales (for gross margin).</summary>
    public List<Guid> CostOfSalesAccountIds { get; set; } = new();
    /// <summary>Allowance-for-doubtful-accounts accounts.</summary>
    public List<Guid> AllowanceAccountIds { get; set; } = new();
    /// <summary>Income-tax expense accounts (excluded from pre-tax income).</summary>
    public List<Guid> IncomeTaxAccountIds { get; set; } = new();
    /// <summary>Expected loss rates (percent) for the buckets current, 0-30, 31-60, 61-90, 91+.</summary>
    public List<Rational> AllowanceRates { get; set; } = new() { 0, 2, 10, 25, 50 };
    /// <summary>Length of the subsequent period examined after period end.</summary>
    public int SubsequentPeriodDays { get; set; } = 60;
    /// <summary>Days before period end covered by year-end scrutiny.</summary>
    public int YearEndScrutinyDays { get; set; } = 5;
    /// <summary>A price older than this many days before period end is stale.</summary>
    public int StalePriceDays { get; set; } = 7;
}

/// <summary>A line of the approved price list.</summary>
public sealed class ApprovedPrice
{
    /// <summary>Item name; matched case-insensitively against invoice line descriptions.</summary>
    public string Item { get; set; } = "";
    public Rational UnitPrice { get; set; }
    public DateOnly? ValidFrom { get; set; }
    public DateOnly? ValidTo { get; set; }
}

/// <summary>The result of running (or recording) a test.</summary>
public sealed class TestResult
{
    public AuditTest Test { get; set; }
    /// <summary>The account or other subject the result is about, when a test runs per subject.</summary>
    public Guid? SubjectId { get; set; }
    public AuditStepId Step { get; set; }
    public EvidenceMethod Method { get; set; }
    public AccountArea Area { get; set; }
    public string RanBy { get; set; } = "";
    public DateTimeOffset RanAt { get; set; }
    public int PopulationCount { get; set; }
    public Rational PopulationValue { get; set; }
    /// <summary>Items examined (equals the population when not sampled).</summary>
    public int ItemsTested { get; set; }
    /// <summary>Book value of the items examined (the basis of the ratio projection of a sample).</summary>
    public Rational TestedValue { get; set; }
    public SamplingMethod? Sampling { get; set; }
    public int? Seed { get; set; }
    public int ExceptionCount { get; set; }
    /// <summary>Exceptions divided by items tested; for tests of controls evaluated per attribute, the highest attribute rate.</summary>
    public Rational DeviationRate { get; set; }
    /// <summary>Tolerable deviation rate (tests of controls).</summary>
    public Rational? TolerableRate { get; set; }
    /// <summary>Sum of the misstatements found in the items tested (absolute amounts of the findings that are open or dispositioned as misstatements; informational, explained and dismissed findings are left out).</summary>
    public Rational KnownMisstatement { get; set; }
    /// <summary>Known misstatement plus the extrapolation of the misstatements found in sampled items to the untested part of the population; equals the known misstatement when not sampled. Findings from whole-population scans are never extrapolated.</summary>
    public Rational ProjectedMisstatement { get; set; }
    /// <summary>For tests of controls: the control operated effectively.</summary>
    public bool? ControlEffective { get; set; }
    public string Conclusion { get; set; } = "";
}

/// <summary>An exception or an item needing the auditor's attention.</summary>
public sealed class AuditFinding
{
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>Stable identity across re-runs of the same test.</summary>
    public string Key { get; set; } = "";
    public AuditTest Test { get; set; }
    public AuditStepId Step { get; set; }
    public EvidenceMethod Method { get; set; }
    public AccountArea Area { get; set; }
    public FindingSeverity Severity { get; set; } = FindingSeverity.Medium;
    /// <summary>Short machine-readable kind, e.g. "unapproved", "self-approved", "duplicate".</summary>
    public string Kind { get; set; } = "";
    public string Title { get; set; } = "";
    public string Detail { get; set; } = "";
    public Guid? TransactionId { get; set; }
    public Guid? SplitId { get; set; }
    public Guid? AccountId { get; set; }
    /// <summary>A module entity (invoice, vendor ...).</summary>
    public Guid? EntityId { get; set; }
    /// <summary>Monetary effect (book minus audited), when there is one.</summary>
    public Rational? Amount { get; set; }
    /// <summary>A deviation from a control (counts in the deviation rate).</summary>
    public bool IsControlDeviation { get; set; }
    /// <summary>Found in an item of a sample (so its amount is extrapolated to the population); false for whole-population work.</summary>
    public bool FromSample { get; set; }
    public FindingDisposition Disposition { get; set; }
    public string Explanation { get; set; } = "";
    public string? ResolvedBy { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
}

/// <summary>A line of a substantive analytical procedure.</summary>
public sealed class AnalyticalItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Key { get; set; } = "";
    public AuditTest Test { get; set; }
    public AccountArea Area { get; set; }
    public string Label { get; set; } = "";
    public Guid? AccountId { get; set; }
    /// <summary>Recorded amount, ratio or percentage.</summary>
    public Rational Current { get; set; }
    /// <summary>The auditor's expectation (prior period, budget ...).</summary>
    public Rational Expectation { get; set; }
    public string ExpectationSource { get; set; } = "";
    public Rational Difference { get; set; }
    /// <summary>Difference in percent of the expectation; null when the expectation is zero.</summary>
    public Rational? DifferencePercent { get; set; }
    /// <summary>The threshold applied (percent or points).</summary>
    public Rational Threshold { get; set; }
    /// <summary>An unexplained fluctuation: needs the auditor's explanation.</summary>
    public bool Flagged { get; set; }
    public string Explanation { get; set; } = "";
    public bool Corroborated { get; set; }
    public string? ExplainedBy { get; set; }
    public DateTimeOffset? ExplainedAt { get; set; }
}

/// <summary>A bank reconciliation re-performed by the auditor.</summary>
public sealed class BankReconciliationReperformance
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AccountId { get; set; }
    public DateOnly StatementDate { get; set; }
    /// <summary>Balance per bank statement, raw sign (positive = money in the bank).</summary>
    public Rational StatementBalance { get; set; }
    public Rational BookBalance { get; set; }
    /// <summary>Book entries on or before the statement date that had not been reconciled.</summary>
    public Rational OutstandingItems { get; set; }
    public List<Guid> OutstandingSplitIds { get; set; } = new();
    /// <summary>Book balance less (statement balance plus outstanding items); zero when the reconciliation agrees.</summary>
    public Rational Difference { get; set; }
    public string StatementReference { get; set; } = "";
    public string PerformedBy { get; set; } = "";
    public DateTimeOffset PerformedAt { get; set; }
}

/// <summary>A confirmation request and its reply.</summary>
public sealed class ConfirmationRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public AccountArea Area { get; set; }
    public Guid? AccountId { get; set; }
    /// <summary>Customer, vendor or other module entity confirmed.</summary>
    public Guid? PartyId { get; set; }
    public string PartyName { get; set; } = "";
    public Rational BookAmount { get; set; }
    public DateOnly SentOn { get; set; }
    public ConfirmationStatus Status { get; set; }
    public Rational? ConfirmedAmount { get; set; }
    public DateOnly? RepliedOn { get; set; }
    /// <summary>Book amount less confirmed amount.</summary>
    public Rational? Difference { get; set; }
    public string Explanation { get; set; } = "";
    /// <summary>The difference has been explained or reconciled.</summary>
    public bool Resolved { get; set; }
}

/// <summary>Reconciliation of a vendor statement with the books.</summary>
public sealed class VendorStatementReconciliation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid VendorId { get; set; }
    public string VendorName { get; set; } = "";
    public DateOnly StatementDate { get; set; }
    public Rational StatementBalance { get; set; }
    public Rational BookBalance { get; set; }
    /// <summary>Statement balance less book balance; positive = possibly unrecorded liability.</summary>
    public Rational Difference { get; set; }
    public string Explanation { get; set; } = "";
}

/// <summary>A physical count (or inspection) sheet compared with the book.</summary>
public sealed class CountSheet
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public AccountArea Area { get; set; }
    public Guid AccountId { get; set; }
    public DateOnly CountDate { get; set; }
    public string CountedBy { get; set; } = "";
    /// <summary>The auditor observed the count being performed (evidence method Observation).</summary>
    public bool ObservedByAuditor { get; set; }
    public List<CountLine> Lines { get; set; } = new();
    public Rational CountedValue { get; set; }
    public Rational BookValue { get; set; }
    /// <summary>Book value less counted value.</summary>
    public Rational Difference { get; set; }
}

/// <summary>A line of a count sheet.</summary>
public sealed class CountLine
{
    public string Item { get; set; } = "";
    public Rational Quantity { get; set; }
    public Rational UnitCost { get; set; }
    /// <summary>Quantity times unit cost.</summary>
    [JsonIgnore] public Rational Value => Quantity * UnitCost;
}

/// <summary>Re-computation of the depreciation of one asset.</summary>
public sealed class DepreciationCheck
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Asset { get; set; } = "";
    public Rational Cost { get; set; }
    public Rational SalvageValue { get; set; }
    public int UsefulLifeMonths { get; set; }
    public DepreciationMethod Method { get; set; }
    /// <summary>Annual rate in percent (declining balance).</summary>
    public Rational AnnualRatePercent { get; set; }
    public DateOnly InServiceDate { get; set; }
    /// <summary>Accumulated depreciation at the start of the period (declining balance).</summary>
    public Rational OpeningAccumulatedDepreciation { get; set; }
    public Rational RecordedDepreciation { get; set; }
    public Rational RecomputedDepreciation { get; set; }
    /// <summary>Recorded less recomputed.</summary>
    public Rational Difference { get; set; }
}

/// <summary>A sample selected for a test of details.</summary>
public sealed class DetailSample
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public AccountArea Area { get; set; }
    public SamplingMethod Method { get; set; }
    public int Seed { get; set; }
    public int PopulationCount { get; set; }
    public Rational PopulationValue { get; set; }
    /// <summary>Sampling interval (monetary-unit sampling).</summary>
    public Rational? Interval { get; set; }
    public List<DetailSampleItem> Items { get; set; } = new();
    public bool Evaluated { get; set; }
    public Rational KnownMisstatement { get; set; }
    public Rational ProjectedMisstatement { get; set; }
    public string SelectedBy { get; set; } = "";
    public DateTimeOffset SelectedAt { get; set; }
}

/// <summary>A sampled split and the result of testing it.</summary>
public sealed class DetailSampleItem
{
    public Guid SplitId { get; set; }
    public Guid AccountId { get; set; }
    public Guid TransactionId { get; set; }
    public string Stratum { get; set; } = "";
    public Rational BookValue { get; set; }
    public Rational? AuditedValue { get; set; }
    public string Evidence { get; set; } = "";
    [JsonIgnore] public bool Tested => AuditedValue is not null;
    [JsonIgnore] public Rational Misstatement => AuditedValue is { } a ? BookValue - a : Rational.Zero;
}

/// <summary>The balance of an account at the interim date, as captured when the interim work was done.</summary>
public sealed class InterimBalance
{
    public Guid AccountId { get; set; }
    public DateOnly AsOf { get; set; }
    public Rational Balance { get; set; }
    public string CapturedBy { get; set; } = "";
    public DateTimeOffset CapturedAt { get; set; }
}

/// <summary>How a sample of confirmation requests was drawn from the balances of an area.</summary>
public sealed class ConfirmationSelection
{
    public AccountArea Area { get; set; }
    /// <summary>Null when every balance was selected.</summary>
    public SamplingMethod? Method { get; set; }
    public int? Seed { get; set; }
    public int PopulationCount { get; set; }
    public Rational PopulationValue { get; set; }
    /// <summary>Sampling interval of a monetary-unit selection.</summary>
    public Rational? Interval { get; set; }
    public int SelectedCount { get; set; }
}

/// <summary>
/// The header data of an engagement that <see cref="AuditService.UpdateEngagement"/> may change. Everything else
/// (team, lead auditor, workflow, registers, opinion ...) is changed through its own service method.
/// </summary>
public sealed class EngagementHeader
{
    public string ClientName { get; set; } = "";
    public string Addressee { get; set; } = "";
    public string AuditFirm { get; set; } = "";
    public string Regulator { get; set; } = "";
    public string ReportingFramework { get; set; } = "";
    public ReportingBasis ReportingBasis { get; set; }
    public string AuditingStandards { get; set; } = "";
    /// <summary>Can be changed only while "Set materiality ..." is not completed; a change voids the work done for the old period.</summary>
    public DateOnly PeriodStart { get; set; }
    /// <summary>See <see cref="PeriodStart"/>.</summary>
    public DateOnly PeriodEnd { get; set; }
    /// <summary>Can be changed only while "Develop overall audit plan and audit program" is not completed.</summary>
    public DateOnly? InterimDate { get; set; }
    /// <summary>Can be changed only while "Perform analytical procedures" is not completed.</summary>
    public DateOnly PriorPeriodStart { get; set; }
    /// <summary>See <see cref="PriorPeriodStart"/>.</summary>
    public DateOnly PriorPeriodEnd { get; set; }
    /// <summary>Can be changed only while "Develop overall audit plan and audit program" is not completed.</summary>
    public int Seed { get; set; }

    internal static EngagementHeader From(AuditEngagement e) => new()
    {
        ClientName = e.ClientName, Addressee = e.Addressee, AuditFirm = e.AuditFirm, Regulator = e.Regulator, ReportingFramework = e.ReportingFramework,
        ReportingBasis = e.ReportingBasis, AuditingStandards = e.AuditingStandards, PeriodStart = e.PeriodStart, PeriodEnd = e.PeriodEnd, InterimDate = e.InterimDate,
        PriorPeriodStart = e.PriorPeriodStart, PriorPeriodEnd = e.PriorPeriodEnd, Seed = e.Seed,
    };
}

/// <summary>Roll-forward of one account from the interim date to period end.</summary>
public sealed class RollForwardLine
{
    public Guid AccountId { get; set; }
    public string AccountName { get; set; } = "";
    public AccountArea Area { get; set; }
    public Rational InterimBalance { get; set; }
    public Rational Debits { get; set; }
    public Rational Credits { get; set; }
    /// <summary>Interim balance plus debits less credits.</summary>
    public Rational RolledForwardBalance { get; set; }
    public Rational PeriodEndBalance { get; set; }
    /// <summary>Period-end balance less rolled-forward balance; zero when the roll-forward reconciles. Non-zero when entries dated up to the interim date were changed after the interim balances were captured.</summary>
    public Rational Difference { get; set; }
    public int TransactionCount { get; set; }
    /// <summary>The movement since the interim date is large enough to need testing.</summary>
    public bool NeedsTesting { get; set; }
    /// <summary>The interim balance was captured when the interim work was done; false = taken from the ledger now (later changes to interim-period entries cannot be detected).</summary>
    public bool InterimBalanceCaptured { get; set; }
    /// <summary>The movements of the roll-forward period were vouched.</summary>
    public bool Tested { get; set; }
    /// <summary>Transactions of the roll-forward period examined for this account.</summary>
    public int TransactionsTested { get; set; }
    /// <summary>Of those, transactions without a supporting document.</summary>
    public int UnsupportedCount { get; set; }
}

/// <summary>An identified misstatement.</summary>
public sealed class Misstatement
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Description { get; set; } = "";
    public MisstatementType Type { get; set; }
    public MisstatementClassification Classification { get; set; }
    public MisstatementCause Cause { get; set; }
    public AccountArea Area { get; set; }
    public Guid? AccountId { get; set; }
    /// <summary>Amount by which the books are misstated (sign as found; the absolute value is accumulated).</summary>
    public Rational Amount { get; set; }
    /// <summary>Management corrected it.</summary>
    public bool Corrected { get; set; }
    /// <summary>Material by nature whatever its amount.</summary>
    public bool QualitativelyMaterial { get; set; }
    /// <summary>
    /// The auditor's reasoning on whether the item is material by nature. Required for an omitted disclosure or an
    /// inappropriate accounting policy without an amount that is not marked <see cref="QualitativelyMaterial"/>.
    /// </summary>
    public string QualitativeAssessment { get; set; } = "";
    public Guid? SourceFindingId { get; set; }
    /// <summary>The test whose projection this is, for projected misstatements.</summary>
    public AuditTest? SourceTest { get; set; }
    public string IdentifiedBy { get; set; } = "";
    public DateTimeOffset IdentifiedAt { get; set; }
}

/// <summary>A limitation on the scope of the audit.</summary>
public sealed class ScopeLimitation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Description { get; set; } = "";
    public AccountArea Area { get; set; }
    public ScopeSignificance Significance { get; set; }
    public bool ImposedByClient { get; set; }
    public bool Resolved { get; set; }
    public string Resolution { get; set; } = "";
    public Guid? ProcedureId { get; set; }
    /// <summary>The confirmation request without reply this limitation stands for.</summary>
    public Guid? ConfirmationId { get; set; }
}

/// <summary>A suspected contravention the auditor may have to report to the regulator.</summary>
public sealed class SuspectedContravention
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Description { get; set; } = "";
    public string LawOrRegulation { get; set; } = "";
    public DateOnly IdentifiedOn { get; set; }
    public string IdentifiedBy { get; set; } = "";
    public ContraventionStatus Status { get; set; }
    public DateOnly? ReportedOn { get; set; }
    public string? ReportedBy { get; set; }
    public string RegulatorReference { get; set; } = "";
    public string Assessment { get; set; } = "";
    public Guid? RelatedFindingId { get; set; }
}

/// <summary>A control deficiency reported in the management letter.</summary>
public sealed class ControlDeficiency
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public AccountArea Area { get; set; }
    public string Description { get; set; } = "";
    public string Implication { get; set; } = "";
    public string Recommendation { get; set; } = "";
    public FindingSeverity Severity { get; set; } = FindingSeverity.Medium;
    public AuditTest? SourceTest { get; set; }
}

/// <summary>The opinion formed in Phase IV.</summary>
public sealed class OpinionDecision
{
    public OpinionType Recommended { get; set; }
    public List<string> RecommendationReasons { get; set; } = new();
    public OpinionType Selected { get; set; }
    /// <summary>The auditor chose an opinion other than the recommended one.</summary>
    public bool Overridden { get; set; }
    public string OverrideJustification { get; set; } = "";
    /// <summary>Auditor judgement: the misstatements are pervasive.</summary>
    public bool MisstatementsPervasive { get; set; }
    /// <summary>Basis for a modified opinion.</summary>
    public string BasisForModification { get; set; } = "";
    /// <summary>Reasons for a disclaimer (required).</summary>
    public string DisclaimerReasons { get; set; } = "";
    /// <summary>Nature of the misstatement (required for an adverse opinion).</summary>
    public string MisstatementNature { get; set; } = "";
    /// <summary>Size of the misstatement (required for an adverse opinion).</summary>
    public Rational? MisstatementSize { get; set; }
    public string FormedBy { get; set; } = "";
    public DateTimeOffset FormedAt { get; set; }
}

/// <summary>The issued auditor's report. Immutable.</summary>
public sealed class IssuedReport
{
    public OpinionType Opinion { get; set; }
    public string Text { get; set; } = "";
    public string Html { get; set; } = "";
    public string ManagementLetter { get; set; } = "";
    /// <summary>SHA-256 (hex) of <see cref="Text"/>.</summary>
    public string Hash { get; set; } = "";
    public DateOnly ReportDate { get; set; }
    public string SignedBy { get; set; } = "";
    public string IssuedBy { get; set; } = "";
    public DateTimeOffset IssuedAt { get; set; }
}

/// <summary>An entry of the engagement's audit trail.</summary>
public sealed class AuditTrailEntry
{
    public int Sequence { get; set; }
    public DateTimeOffset At { get; set; }
    public string User { get; set; } = "";
    public string Action { get; set; } = "";
    public string Detail { get; set; } = "";
    public AuditStepId? Step { get; set; }
}
