namespace AccountingSoftware.Audit;

/// <summary>
/// The evidence-collection methods listed in the Overview of the Wikipedia article "Financial audit".
/// Every procedure, finding and evidence item carries one of them.
/// </summary>
public enum EvidenceMethod
{
    /// <summary>Posting checking: the entry was posted to the right account.</summary>
    PostingChecking,
    /// <summary>Testing the existence and effectiveness of management controls that prevent misstatement.</summary>
    TestingOfManagementControls,
    /// <summary>Casting checking: re-adding journals, ledgers and documents.</summary>
    CastingChecking,
    /// <summary>Physical examination and count.</summary>
    PhysicalExaminationAndCount,
    /// <summary>Confirmation obtained from a third party.</summary>
    Confirmation,
    /// <summary>Inquiry of management and others.</summary>
    Inquiry,
    /// <summary>Observation of a process being performed.</summary>
    Observation,
    /// <summary>Inspection of records and documents.</summary>
    Inspection,
    /// <summary>Year-end scrutiny of unusual period-end entries.</summary>
    YearEndScrutiny,
    /// <summary>Re-computation of amounts.</summary>
    Recomputation,
    /// <summary>Tracing in the subsequent period.</summary>
    TracingInSubsequentPeriod,
    /// <summary>Bank reconciliation.</summary>
    BankReconciliation,
    /// <summary>Vouching: from the ledger to the supporting document.</summary>
    Vouching,
    /// <summary>Verification of existence, ownership, title and value of assets and determination of the extent and nature of liabilities.</summary>
    VerificationOfAssetsAndLiabilities,
}

/// <summary>What a misstatement is, per ISA 450 as quoted by the article.</summary>
public enum MisstatementClassification
{
    /// <summary>An error in an amount, classification or presentation.</summary>
    Error,
    /// <summary>A disclosure that was omitted.</summary>
    OmittedDisclosure,
    /// <summary>An inappropriate accounting policy.</summary>
    InappropriateAccountingPolicy,
}

/// <summary>How the amount of a misstatement was determined (beyond the article; ISA 450 practice).</summary>
public enum MisstatementType { Factual, Judgemental, Projected }

/// <summary>Whether a misstatement is due to fraud or error (the article: "material misstatement due to fraud or error").</summary>
public enum MisstatementCause { Error, Fraud }

/// <summary>The four phases of the article's "Stages of an audit" (titles in normalised wording, see <see cref="AuditWorkflow.PhaseTitle"/>).</summary>
public enum AuditPhase
{
    /// <summary>Phase I: plan and design an audit approach.</summary>
    PhaseI = 1,
    /// <summary>Phase II: perform tests of controls and substantive tests of transactions.</summary>
    PhaseII = 2,
    /// <summary>Phase III: perform analytical procedures and tests of details of balances.</summary>
    PhaseIII = 3,
    /// <summary>Phase IV: complete the audit and issue an audit report.</summary>
    PhaseIV = 4,
}

/// <summary>The steps of the article's four phases, in the article's order.</summary>
public enum AuditStepId
{
    AcceptClientAndPerformInitialPlanning = 1,
    UnderstandClientBusinessAndIndustry = 2,
    AssessClientBusinessRisk = 3,
    SetMaterialityAndAssessAcceptedAuditRiskAndInherentRisk = 4,
    UnderstandInternalControlAndAssessControlRisk = 5,
    DevelopOverallAuditPlanAndAuditProgram = 6,
    PerformTestsOfControls = 7,
    PerformSubstantiveTestsOfTransactions = 8,
    AssessLikelihoodOfMisstatementInFinancialStatements = 9,
    PerformAnalyticalProcedures = 10,
    PerformTestsOfDetailsOfBalances = 11,
    AccumulateEvidenceAndFormOverallConclusion = 12,
    IssueAuditReport = 13,
}

/// <summary>Status of a workflow step.</summary>
public enum StepStatus { NotStarted, InProgress, Completed, NotApplicable }

/// <summary>Life cycle of an engagement.</summary>
public enum EngagementStatus { InProgress, Issued }

/// <summary>The "specified criteria" the financial statements are measured against.</summary>
public enum ReportingBasis
{
    /// <summary>International accounting standards (the article's usual criteria).</summary>
    InternationalAccountingStandards,
    /// <summary>A national GAAP.</summary>
    NationalGaap,
    /// <summary>The cash basis.</summary>
    CashBasis,
    /// <summary>Some other basis of accounting appropriate for the organisation.</summary>
    OtherBasis,
}

/// <summary>Role of a team member.</summary>
public enum TeamRole { EngagementPartner, Manager, Senior, Staff, QualityReviewer, Specialist }

/// <summary>Kinds of threat to independence; the article's commercial-relationship threats are fee dependence and non-audit services.</summary>
public enum IndependenceThreatType { FeeDependence, NonAuditServices, FinancialInterest, Familiarity, Advocacy, Intimidation, Other }

/// <summary>A qualitative risk level with a numeric mapping (<see cref="RiskModel.Numeric"/>).</summary>
public enum RiskLevel { Low = 1, Moderate = 2, High = 3, Maximum = 4 }

/// <summary>Three-point scale for likelihood and impact.</summary>
public enum Likelihood { Low = 1, Moderate = 2, High = 3 }

/// <summary>How much evidence the planned detection risk calls for.</summary>
public enum EvidenceExtent { Minimal = 1, Moderate = 2, Substantial = 3, Extensive = 4 }

/// <summary>Where the weight of Phase III lies for an area.</summary>
public enum SubstantiveApproach
{
    /// <summary>Controls are strong: rely more on substantive analytical procedures.</summary>
    AnalyticalProceduresEmphasis,
    /// <summary>A mix of both.</summary>
    Combined,
    /// <summary>Controls are weak: rely more on tests of details of balances.</summary>
    TestsOfDetailsEmphasis,
}

/// <summary>Account areas (cycles) the audit is organised by.</summary>
public enum AccountArea
{
    None, CashAndBank, Receivables, Inventory, FixedAssets, Investments, OtherAssets,
    Payables, OtherLiabilities, Equity, Revenue, Expenses,
}

/// <summary>Financial-statement assertions.</summary>
public enum Assertion { Existence, Completeness, Accuracy, Valuation, Cutoff, Classification, RightsAndObligations, Presentation }

/// <summary>Benchmarks the materiality calculator offers.</summary>
public enum MaterialityBenchmark { TotalRevenue, TotalAssets, PreTaxIncome, TotalExpenses, Equity }

/// <summary>Nature of a planned procedure.</summary>
public enum ProcedureNature { TestOfControls, SubstantiveTestOfTransactions, AnalyticalProcedure, TestOfDetailsOfBalances }

/// <summary>Timing of a planned procedure.</summary>
public enum ProcedureTiming { Interim, PeriodEnd, SubsequentPeriod }

/// <summary>Status of a planned procedure.</summary>
public enum ProcedureStatus { Planned, Performed, NotPerformed }

/// <summary>The procedures the module knows how to support; <see cref="Custom"/> is an auditor-defined one.</summary>
public enum AuditTest
{
    Custom,
    // tests of controls
    TransactionAuthorization, AccountReconciliations, SegregationOfDuties, ITGeneralControls,
    // substantive tests of transactions
    PostingChecking, CastingChecking, Recomputation, PricingAccuracy, Cutoff, DuplicateDetection,
    SequenceCompleteness, Vouching, Tracing,
    // analytical procedures
    PeriodComparison, BudgetComparison, CommonSizeAnalysis, RatioAnalysis, MonthlyTrend,
    // tests of details of balances
    BankReconciliationReperformance, BankConfirmation, ReceivableConfirmation, AgingAndAllowanceReview,
    SubsequentReceipts, UnrecordedLiabilitiesSearch, VendorStatementReconciliation, PhysicalCount,
    AdditionsAndDisposalsVouching, DepreciationRecomputation, InvestmentValuation, DetailSampling,
    YearEndScrutiny, RollForward,
    /// <summary>Observation of the client's physical inventory count (evidence method Observation).</summary>
    CountObservation,
}

/// <summary>Severity of a finding.</summary>
public enum FindingSeverity { Info, Low, Medium, High }

/// <summary>What the auditor decided about a finding.</summary>
public enum FindingDisposition { Open, Explained, Misstatement, ControlDeficiency, Dismissed }

/// <summary>Evaluation of the design of a control.</summary>
public enum ControlDesignEvaluation { NotEvaluated, Effective, Ineffective }

/// <summary>The opinion types of the article.</summary>
public enum OpinionType
{
    /// <summary>Unqualified (unmodified): the statements are fairly presented.</summary>
    Unqualified,
    /// <summary>Qualified: a material misstatement that is not pervasive.</summary>
    Qualified,
    /// <summary>Qualified for a scope limitation of limited significance.</summary>
    QualifiedScopeLimitation,
    /// <summary>Disclaimer: insufficient evidence or lack of independence; no opinion, reasons stated.</summary>
    Disclaimer,
    /// <summary>Adverse: a material and pervasive departure; nature and size of the misstatement stated.</summary>
    Adverse,
}

/// <summary>Significance of a scope limitation.</summary>
public enum ScopeSignificance { Limited, Pervasive }

/// <summary>Answer to a checklist question.</summary>
public enum ChecklistAnswer { Unanswered, Yes, No, NotApplicable }

/// <summary>Status of a confirmation request.</summary>
public enum ConfirmationStatus
{
    Sent, Received, NoReply, AlternativeProceduresPerformed,
    /// <summary>No reply and no alternative evidence: recorded as a limitation of scope (terminal).</summary>
    ScopeLimitation,
}

/// <summary>Status of a suspected contravention.</summary>
public enum ContraventionStatus { Identified, UnderAssessment, ReportedToRegulator, NotReportable }

/// <summary>Sample selection methods of the <see cref="SamplingService"/>.</summary>
public enum SamplingMethod { Random, Systematic, Stratified, MonetaryUnit }

/// <summary>
/// The sub-areas of "understand the client's business and industry". The article lists six items; its first item
/// ("the relevant industry, regulatory, and other external factors including the applicable financial reporting
/// framework") is split here into <see cref="ExternalEnvironment"/> and <see cref="ReportingFramework"/> so that each
/// is documented separately, which gives seven entries.
/// </summary>
public enum UnderstandingArea
{
    ExternalEnvironment, ReportingFramework, NatureOfTheEntity, AccountingPolicies,
    ObjectivesStrategiesAndRelatedBusinessRisks, MeasurementAndReviewOfFinancialPerformance,
    InternalControlRelevantToTheAudit,
}

/// <summary>Depreciation methods the re-computation supports.</summary>
public enum DepreciationMethod { StraightLine, DecliningBalance }
