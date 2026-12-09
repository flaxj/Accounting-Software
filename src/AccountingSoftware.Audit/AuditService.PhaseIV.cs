using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AccountingSoftware.Core;

namespace AccountingSoftware.Audit;

/// <summary>Identified misstatements compared with materiality.</summary>
/// <param name="Materiality">Overall materiality, null when not set.</param>
/// <param name="PerformanceMateriality">Performance materiality, null when not set.</param>
/// <param name="ClearlyTrivialThreshold">Misstatements at or below it are not accumulated.</param>
/// <param name="UncorrectedFactual">Uncorrected factual misstatements (absolute amounts).</param>
/// <param name="UncorrectedJudgemental">Uncorrected judgemental misstatements.</param>
/// <param name="UncorrectedProjected">Uncorrected projected misstatements.</param>
/// <param name="CorrectedTotal">Misstatements management corrected.</param>
/// <param name="LargestUncorrected">The largest single uncorrected misstatement.</param>
/// <param name="AnyIndividuallyMaterial">A single uncorrected misstatement reaches materiality.</param>
/// <param name="AggregateMaterial">The uncorrected misstatements together reach materiality.</param>
/// <param name="AggregateExceedsPerformanceMateriality">Together they reach performance materiality.</param>
/// <param name="AnyQualitativelyMaterial">An uncorrected misstatement is material by nature.</param>
/// <param name="ClearlyTrivialCount">Uncorrected misstatements left out as clearly trivial.</param>
/// <param name="ByArea">Uncorrected total per area.</param>
/// <param name="ByAccount">Uncorrected total per account (misstatements with an account).</param>
/// <param name="ByClassification">Uncorrected total per ISA 450 classification.</param>
/// <param name="CountByClassification">Number of uncorrected misstatements per ISA 450 classification (monetary ones above the clearly-trivial threshold and every one without an amount).</param>
/// <param name="NonMonetaryCount">Uncorrected misstatements without an amount (typically omitted disclosures and inappropriate accounting policies); they are judged by nature and never counted as clearly trivial.</param>
/// <param name="UnassessedNonMonetaryCount">Of those, the ones that are neither marked material by nature nor carry a qualitative assessment.</param>
public sealed record MisstatementSummary(Rational? Materiality, Rational? PerformanceMateriality, Rational ClearlyTrivialThreshold,
    Rational UncorrectedFactual, Rational UncorrectedJudgemental, Rational UncorrectedProjected, Rational CorrectedTotal, Rational LargestUncorrected,
    bool AnyIndividuallyMaterial, bool AggregateMaterial, bool AggregateExceedsPerformanceMateriality, bool AnyQualitativelyMaterial, int ClearlyTrivialCount,
    IReadOnlyDictionary<AccountArea, Rational> ByArea, IReadOnlyDictionary<Guid, Rational> ByAccount, IReadOnlyDictionary<MisstatementClassification, Rational> ByClassification,
    IReadOnlyDictionary<MisstatementClassification, int> CountByClassification, int NonMonetaryCount, int UnassessedNonMonetaryCount)
{
    /// <summary>Sum of all accumulated uncorrected misstatements.</summary>
    public Rational UncorrectedTotal => UncorrectedFactual + UncorrectedJudgemental + UncorrectedProjected;
    /// <summary>The uncorrected misstatements are material, individually, in aggregate or by nature.</summary>
    public bool Material => AnyIndividuallyMaterial || AggregateMaterial || AnyQualitativelyMaterial;
}

/// <summary>Result of the evidence sufficiency check.</summary>
/// <param name="IsSufficient">All planned work is done, reviewed and its findings resolved.</param>
/// <param name="Issues">What is missing.</param>
public sealed record EvidenceSufficiency(bool IsSufficient, IReadOnlyList<string> Issues);

/// <summary>The opinion the facts call for.</summary>
/// <param name="Opinion">The recommended opinion.</param>
/// <param name="Reasons">Why.</param>
public sealed record OpinionRecommendation(OpinionType Opinion, IReadOnlyList<string> Reasons);

/// <summary>The auditor's input when forming the opinion.</summary>
public sealed record OpinionRequest
{
    /// <summary>The opinion chosen; null accepts the recommendation.</summary>
    public OpinionType? Opinion { get; init; }
    /// <summary>Auditor judgement: the misstatements are pervasive to the financial statements.</summary>
    public bool MisstatementsPervasive { get; init; }
    /// <summary>Required when the chosen opinion differs from the recommendation.</summary>
    public string OverrideJustification { get; init; } = "";
    /// <summary>Basis for a modified opinion; generated from the misstatements or scope limitations when empty.</summary>
    public string BasisForModification { get; init; } = "";
    /// <summary>Reasons for a disclaimer; required for a disclaimer.</summary>
    public string DisclaimerReasons { get; init; } = "";
    /// <summary>Nature of the misstatement; required for an adverse opinion.</summary>
    public string MisstatementNature { get; init; } = "";
    /// <summary>Size of the misstatement; required for an adverse opinion.</summary>
    public Rational? MisstatementSize { get; init; }
}

/// <summary>A generated auditor's report.</summary>
/// <param name="Text">Plain text.</param>
/// <param name="Html">Self-contained HTML.</param>
public sealed record AuditReportDocument(string Text, string Html);

// Phase IV: complete the audit and issue an audit report.
public sealed partial class AuditService
{
    private const AuditStepId ConclusionStep = AuditStepId.AccumulateEvidenceAndFormOverallConclusion;
    private const AuditStepId IssueStep = AuditStepId.IssueAuditReport;

    // A change to the facts the opinion rests on withdraws the opinion; once the conclusion step is signed the step must be re-opened first.
    private void TouchConclusion(AuditEngagement e)
    {
        if (e.Step(ConclusionStep).Status == StepStatus.Completed)
            throw Invalid("The overall conclusion has been signed off; reopen 'Accumulate evidence and form an overall conclusion' first.");
        if (e.Opinion is not null) { e.Opinion = null; Log(e, "opinion.withdrawn", "the underlying facts changed", ConclusionStep); }
    }

    // ------------------------------------------------------------------------------------------ misstatements

    // A misstatement without an amount (an omitted disclosure, an inappropriate accounting policy) cannot be judged
    // against materiality: the auditor must say whether it is material by nature.
    private static void CheckQualitative(Misstatement m)
    {
        if (m.Amount.IsZero && !m.QualitativelyMaterial && string.IsNullOrWhiteSpace(m.QualitativeAssessment))
            throw BadArgument($"A misstatement without an amount ({m.Classification}) is judged by its nature: mark it as qualitatively material or record the qualitative assessment explaining why it is not.");
    }

    /// <summary>
    /// Adds a misstatement to the summary of identified misstatements. A misstatement without an amount (the usual
    /// case for <see cref="MisstatementClassification.OmittedDisclosure"/> and
    /// <see cref="MisstatementClassification.InappropriateAccountingPolicy"/>) must either be marked
    /// <see cref="Misstatement.QualitativelyMaterial"/> or carry a <see cref="Misstatement.QualitativeAssessment"/>;
    /// it is never treated as clearly trivial.
    /// </summary>
    public Misstatement AddMisstatement(AuditEngagement e, Misstatement misstatement)
    {
        if (string.IsNullOrWhiteSpace(misstatement?.Description)) throw BadArgument("The misstatement needs a description.");
        CheckQualitative(misstatement);
        return Change(e, "misstatement.added", $"{misstatement.Classification} {Money(misstatement.Amount)}: {misstatement.Description}", null, () =>
        {
            TouchConclusion(e);
            misstatement.IdentifiedBy = User; misstatement.IdentifiedAt = Now;
            e.Misstatements.Add(misstatement);
            return misstatement;
        });
    }

    /// <summary>
    /// Records the auditor's assessment of a misstatement: its ISA 450 classification, its cause, whether it is
    /// material by nature and the reasoning. Use it to reclassify a misstatement accumulated from a finding (those
    /// start as errors) or to assess one without an amount.
    /// </summary>
    public void AssessMisstatement(AuditEngagement e, Guid misstatementId, MisstatementClassification classification, bool qualitativelyMaterial, string assessment = "", MisstatementCause? cause = null) =>
        Change(e, "misstatement.assessed", $"{misstatementId}: {classification}, material by nature = {qualitativelyMaterial}", null, () =>
        {
            var m = e.Misstatements.FirstOrDefault(x => x.Id == misstatementId) ?? throw new AccountingException(ErrorCode.NotFound, "Misstatement not found.");
            var draft = new Misstatement { Amount = m.Amount, Classification = classification, QualitativelyMaterial = qualitativelyMaterial, QualitativeAssessment = assessment ?? "" };
            CheckQualitative(draft);
            TouchConclusion(e);
            m.Classification = classification; m.QualitativelyMaterial = qualitativelyMaterial; m.QualitativeAssessment = assessment ?? "";
            if (cause is { } c) m.Cause = c;
        });

    /// <summary>Records whether management corrected a misstatement.</summary>
    public void SetMisstatementCorrected(AuditEngagement e, Guid misstatementId, bool corrected = true) =>
        Change(e, "misstatement.corrected", $"{misstatementId} = {corrected}", null, () =>
        {
            TouchConclusion(e);
            (e.Misstatements.FirstOrDefault(m => m.Id == misstatementId) ?? throw new AccountingException(ErrorCode.NotFound, "Misstatement not found.")).Corrected = corrected;
        });

    /// <summary>Removes a misstatement entered in error.</summary>
    public void RemoveMisstatement(AuditEngagement e, Guid misstatementId) =>
        Change(e, "misstatement.removed", misstatementId.ToString(), null, () => { TouchConclusion(e); e.Misstatements.RemoveAll(m => m.Id == misstatementId); });

    // A finding of a substantive procedure that can be a misstatement (control deviations and informational items cannot).
    private static bool IsSubstantive(AuditFinding f) =>
        !f.IsControlDeviation && f.Severity != FindingSeverity.Info
        && f.Step is AuditStepId.PerformSubstantiveTestsOfTransactions or AuditStepId.PerformTestsOfDetailsOfBalances;

    // Identity used to take the same document or transaction found by two procedures only once.
    private static (Guid, Rational) DuplicateKey(AuditFinding f) => (f.EntityId ?? f.TransactionId ?? f.Id, f.Amount!.Value.Abs().Reduce());

    // The misstatement that stands for a finding: its own, or that of another finding about the same document or
    // transaction with the same amount.
    private static Misstatement? MisstatementFor(AuditEngagement e, AuditFinding f)
    {
        if (e.Misstatements.FirstOrDefault(m => m.SourceFindingId == f.Id) is { } own) return own;
        if (f.Amount is not { IsZero: false }) return null;
        var key = DuplicateKey(f);
        return e.Misstatements.FirstOrDefault(m => m.SourceFindingId is { } id && e.Findings.FirstOrDefault(x => x.Id == id) is { Amount: { IsZero: false } } other && DuplicateKey(other) == key);
    }

    // Puts a finding that the auditor dispositioned as a misstatement into the summary of identified misstatements.
    private Misstatement? EnsureMisstatement(AuditEngagement e, AuditFinding f)
    {
        if (!IsSubstantive(f) || f.Disposition != FindingDisposition.Misstatement || f.Amount is not { IsZero: false } || MisstatementFor(e, f) is not null) return null;
        var m = new Misstatement
        {
            Description = $"{f.Title}: {f.Detail}", Type = f.Test == AuditTest.AgingAndAllowanceReview ? MisstatementType.Judgemental : MisstatementType.Factual,
            Classification = MisstatementClassification.Error, Area = f.Area, AccountId = f.AccountId, Amount = f.Amount.Value, SourceFindingId = f.Id, SourceTest = f.Test,
            IdentifiedBy = User, IdentifiedAt = Now,
        };
        e.Misstatements.Add(m);
        return m;
    }

    // Brings the misstatements that stem from a test in line with its current findings and their dispositions:
    //  - an uncorrected misstatement whose finding is gone or is no longer dispositioned as a misstatement is removed,
    //    and the amount of the others follows the finding;
    //  - the projected misstatement of each sampled result is recomputed from the findings that are misstatements
    //    (not from the totals stored when the test ran) and removed when nothing is projected any more;
    //  - the known and projected totals shown on the test results are refreshed.
    private void SyncMisstatements(AuditEngagement e, AuditTest test)
    {
        e.Misstatements.RemoveAll(m => !m.Corrected && m.SourceTest == test && m.SourceFindingId is { } id
                                       && e.Findings.FirstOrDefault(f => f.Id == id) is not { Disposition: FindingDisposition.Misstatement });
        foreach (var m in e.Misstatements.Where(m => !m.Corrected && m.SourceTest == test && m.SourceFindingId is not null))
            if (e.Findings.First(f => f.Id == m.SourceFindingId).Amount is { IsZero: false } amount) m.Amount = amount;   // a finding without an amount was quantified by the auditor
        // a finding that was taken as a duplicate of a removed one now stands for itself
        foreach (var f in e.Findings.Where(f => f.Disposition == FindingDisposition.Misstatement).ToList()) EnsureMisstatement(e, f);

        var kept = new List<Misstatement>();
        foreach (var r in e.TestResults.Where(r => r.Test == test && r.ControlEffective is null))
        {
            (r.KnownMisstatement, r.ProjectedMisstatement) = MisstatementTotals(e, r, accumulatedOnly: false);
            if (r.Sampling is null) continue;
            var (known, projected) = MisstatementTotals(e, r, accumulatedOnly: true);
            if (projected <= known) continue;
            // a projection management has corrected (by an adjustment) stays as recorded
            if (e.Misstatements.Any(x => x.Type == MisstatementType.Projected && x.SourceTest == test && x.SourceFindingId is null && x.Area == r.Area && x.Corrected)) continue;
            var m = e.Misstatements.FirstOrDefault(x => x.Type == MisstatementType.Projected && x.SourceTest == test && x.SourceFindingId is null && x.Area == r.Area && !x.Corrected);
            if (m is null) e.Misstatements.Add(m = new Misstatement { Type = MisstatementType.Projected, Classification = MisstatementClassification.Error, Area = r.Area, SourceTest = test, IdentifiedBy = User, IdentifiedAt = Now });
            m.Amount = (projected - known).Reduce();
            m.Description = $"Projection of the {test} sample to the population (projected {Money(projected)}, of which known {Money(known)}).";
            kept.Add(m);
        }
        e.Misstatements.RemoveAll(m => m.Type == MisstatementType.Projected && m.SourceTest == test && m.SourceFindingId is null && !m.Corrected && !kept.Contains(m));
    }

    // Accumulation for every test at once.
    private void SyncAllMisstatements(AuditEngagement e)
    {
        foreach (var f in e.Findings.Where(f => f.Disposition == FindingDisposition.Misstatement).ToList()) EnsureMisstatement(e, f);
        var tests = e.TestResults.Select(r => r.Test).Concat(e.Misstatements.Where(m => m.SourceTest is not null).Select(m => m.SourceTest!.Value)).Distinct().ToList();
        foreach (var test in tests) SyncMisstatements(e, test);
    }

    /// <summary>
    /// Accumulates the misstatements identified by the procedures: every open finding of a substantive procedure with
    /// a monetary effect is dispositioned as a misstatement and becomes a factual misstatement (judgemental for the
    /// allowance review; the same document or transaction found by two procedures is taken once), and for each
    /// sampled test the extrapolation of the sampled misstatements to the population becomes a projected
    /// misstatement. The projection is computed from the findings that are misstatements now: findings the auditor
    /// explained or dismissed are not extrapolated, findings from whole-population scans are never extrapolated, and
    /// misstatements whose finding has gone are removed. Safe to call repeatedly. Returns the misstatements added.
    /// The same accumulation also happens for a single finding in <see cref="ResolveFinding"/> and, as a whole, when
    /// the opinion is formed, so no identified misstatement can be left out of the conclusion.
    /// </summary>
    public IReadOnlyList<Misstatement> AccumulateMisstatements(AuditEngagement e) =>
        Change(e, "misstatements.accumulated", "", null, () =>
        {
            TouchConclusion(e);
            var before = e.Misstatements.ToHashSet();
            foreach (var f in e.Findings.Where(f => IsSubstantive(f) && f.Amount is { IsZero: false } && f.Disposition == FindingDisposition.Open))
            {
                f.Disposition = FindingDisposition.Misstatement; f.ResolvedBy = User; f.ResolvedAt = Now;
                if (f.Explanation.Length == 0) f.Explanation = "Accumulated in the summary of identified misstatements.";
            }
            SyncAllMisstatements(e);
            return (IReadOnlyList<Misstatement>)e.Misstatements.Where(m => !before.Contains(m)).ToList();
        });

    /// <summary>
    /// The summary of identified misstatements against materiality: uncorrected misstatements above the
    /// clearly-trivial threshold are accumulated by absolute amount (no netting) and compared with materiality and
    /// performance materiality individually and in aggregate. Misstatements without an amount (omitted disclosures,
    /// inappropriate accounting policies) are counted per classification and judged by nature, never as clearly trivial.
    /// </summary>
    public MisstatementSummary GetMisstatementSummary(AuditEngagement e)
    {
        var m = e.Materiality;
        var trivial = m?.ClearlyTrivialThreshold ?? Rational.Zero;
        var uncorrected = e.Misstatements.Where(x => !x.Corrected).ToList();
        var counted = uncorrected.Where(x => x.Amount.Abs() > trivial).ToList();
        var nonMonetary = uncorrected.Where(x => x.Amount.IsZero).ToList();
        Rational Sum(IEnumerable<Misstatement> list) => list.Aggregate(Rational.Zero, (a, x) => a + x.Amount.Abs()).Reduce();
        var total = Sum(counted);
        var largest = counted.Count == 0 ? Rational.Zero : counted.Max(x => x.Amount.Abs());
        return new MisstatementSummary(m?.OverallMateriality, m?.PerformanceMateriality, trivial,
            Sum(counted.Where(x => x.Type == MisstatementType.Factual)), Sum(counted.Where(x => x.Type == MisstatementType.Judgemental)), Sum(counted.Where(x => x.Type == MisstatementType.Projected)),
            Sum(e.Misstatements.Where(x => x.Corrected)), largest,
            m is not null && largest >= m.OverallMateriality && !largest.IsZero, m is not null && total >= m.OverallMateriality && !total.IsZero,
            m is not null && total >= m.PerformanceMateriality && !total.IsZero, uncorrected.Any(x => x.QualitativelyMaterial),
            uncorrected.Count(x => !x.Amount.IsZero && x.Amount.Abs() <= trivial && !x.QualitativelyMaterial),
            counted.GroupBy(x => x.Area).ToDictionary(g => g.Key, Sum), counted.Where(x => x.AccountId is not null).GroupBy(x => x.AccountId!.Value).ToDictionary(g => g.Key, Sum),
            counted.GroupBy(x => x.Classification).ToDictionary(g => g.Key, Sum),
            counted.Concat(nonMonetary).Distinct().GroupBy(x => x.Classification).ToDictionary(g => g.Key, g => g.Count()),
            nonMonetary.Count, nonMonetary.Count(x => !x.QualitativelyMaterial && string.IsNullOrWhiteSpace(x.QualitativeAssessment)));
    }

    // ------------------------------------------------------------------------------------------ registers

    /// <summary>Adds a limitation of scope to the register.</summary>
    public ScopeLimitation AddScopeLimitation(AuditEngagement e, string description, AccountArea area, ScopeSignificance significance, bool imposedByClient = false)
    {
        if (string.IsNullOrWhiteSpace(description)) throw BadArgument("The scope limitation needs a description.");
        return Change(e, "scope-limitation.added", $"{significance}: {description}", null, () =>
        {
            TouchConclusion(e);
            var s = new ScopeLimitation { Description = description, Area = area, Significance = significance, ImposedByClient = imposedByClient };
            e.ScopeLimitations.Add(s);
            return s;
        });
    }

    /// <summary>Records that a scope limitation was overcome (e.g. the evidence was obtained by alternative procedures).</summary>
    public void ResolveScopeLimitation(AuditEngagement e, Guid limitationId, string resolution)
    {
        if (string.IsNullOrWhiteSpace(resolution)) throw BadArgument("Describe how the limitation was resolved.");
        Change(e, "scope-limitation.resolved", limitationId.ToString(), null, () =>
        {
            TouchConclusion(e);
            var s = e.ScopeLimitations.FirstOrDefault(x => x.Id == limitationId) ?? throw new AccountingException(ErrorCode.NotFound, "Scope limitation not found.");
            s.Resolved = true; s.Resolution = resolution;
        });
    }

    /// <summary>Adds a suspected contravention (of law or regulation) to the register of matters to report to the regulator.</summary>
    public SuspectedContravention AddSuspectedContravention(AuditEngagement e, string description, string lawOrRegulation, Guid? relatedFindingId = null)
    {
        if (string.IsNullOrWhiteSpace(description)) throw BadArgument("The contravention needs a description.");
        return Change(e, "contravention.identified", description, null, () =>
        {
            var c = new SuspectedContravention { Description = description, LawOrRegulation = lawOrRegulation ?? "", IdentifiedOn = Book.Clock.Today(), IdentifiedBy = User, RelatedFindingId = relatedFindingId };
            e.Contraventions.Add(c);
            return c;
        });
    }

    /// <summary>Records the assessment of a suspected contravention: reportable (still to be reported) or not reportable, with the reasoning.</summary>
    public void AssessContravention(AuditEngagement e, Guid contraventionId, bool reportable, string assessment)
    {
        if (string.IsNullOrWhiteSpace(assessment)) throw BadArgument("The assessment is required.");
        Change(e, "contravention.assessed", $"{contraventionId} reportable={reportable}", null, () =>
        {
            var c = Contravention(e, contraventionId);
            if (c.Status == ContraventionStatus.ReportedToRegulator) throw Invalid("The contravention has already been reported.");
            c.Assessment = assessment; c.Status = reportable ? ContraventionStatus.UnderAssessment : ContraventionStatus.NotReportable;
        });
    }

    /// <summary>Records that a suspected contravention was reported to the regulator.</summary>
    public void ReportContraventionToRegulator(AuditEngagement e, Guid contraventionId, DateOnly reportedOn, string regulatorReference) =>
        Change(e, "contravention.reported", $"{contraventionId} {regulatorReference}", null, () =>
        {
            var c = Contravention(e, contraventionId);
            c.Status = ContraventionStatus.ReportedToRegulator; c.ReportedOn = reportedOn; c.ReportedBy = User; c.RegulatorReference = regulatorReference ?? "";
        });

    private static SuspectedContravention Contravention(AuditEngagement e, Guid id) =>
        e.Contraventions.FirstOrDefault(c => c.Id == id) ?? throw new AccountingException(ErrorCode.NotFound, "Contravention not found.");

    /// <summary>Adds a control deficiency to be reported in the management letter.</summary>
    public ControlDeficiency AddControlDeficiency(AuditEngagement e, ControlDeficiency deficiency)
    {
        if (string.IsNullOrWhiteSpace(deficiency?.Description)) throw BadArgument("The deficiency needs a description.");
        return Change(e, "deficiency.added", deficiency.Description, null, () => { e.ControlDeficiencies.Add(deficiency); return deficiency; });
    }

    // ------------------------------------------------------------------------------------------ completion checklists

    /// <summary>Answers a question of the subsequent-events checklist.</summary>
    public void AnswerSubsequentEvents(AuditEngagement e, string key, ChecklistAnswer answer, string comment = "") => Answer(e, e.SubsequentEvents, "subsequent-events", key, answer, comment, ConclusionStep);
    /// <summary>Answers a question of the going-concern checklist.</summary>
    public void AnswerGoingConcern(AuditEngagement e, string key, ChecklistAnswer answer, string comment = "") => Answer(e, e.GoingConcern, "going-concern", key, answer, comment, ConclusionStep);
    /// <summary>Answers a question of the management-representation checklist.</summary>
    public void AnswerManagementRepresentation(AuditEngagement e, string key, ChecklistAnswer answer, string comment = "") => Answer(e, e.ManagementRepresentations, "management-representations", key, answer, comment, ConclusionStep);

    // ------------------------------------------------------------------------------------------ evidence and opinion

    /// <summary>
    /// Checks that the evidence is complete: Phases I to III are finished, every planned procedure is performed and
    /// reviewed (or recorded as not performed, which is a scope limitation), every finding has been dealt with,
    /// every flagged fluctuation explained, and the evidence is accumulated: every finding dispositioned as a
    /// misstatement and every sample projection is in the summary of identified misstatements, and every
    /// misstatement without an amount has been assessed for materiality by nature.
    /// </summary>
    public EvidenceSufficiency CheckEvidenceSufficiency(AuditEngagement e)
    {
        var issues = new List<string>();
        foreach (var d in AuditWorkflow.Steps.Where(d => d.Phase != AuditPhase.PhaseIV))
            if (!e.Step(d.Step).IsDone) issues.Add($"Step '{d.Title}' is not completed.");
        foreach (var p in e.Program)
        {
            if (p.Status == ProcedureStatus.Planned) issues.Add($"Procedure not performed: {p.Test} ({p.Area}).");
            else if (p.Status == ProcedureStatus.Performed && p.ReviewedBy is null) issues.Add($"Procedure not reviewed: {p.Test} ({p.Area}).");
        }
        foreach (var f in e.Findings.Where(f => f.Disposition == FindingDisposition.Open && f.Severity != FindingSeverity.Info))
            issues.Add($"Finding not resolved: {f.Title} ({f.Test}).");
        foreach (var a in e.Analytics.Where(a => a.Flagged && string.IsNullOrWhiteSpace(a.Explanation))) issues.Add($"Unexplained fluctuation: {a.Label}.");
        foreach (var a in BankAccounts(e).Where(a => e.Program.Any(p => p.Test == AuditTest.BankReconciliationReperformance && p.Status != ProcedureStatus.NotPerformed) && !e.BankReconciliations.Any(r => r.AccountId == a.Id)))
            issues.Add($"Bank reconciliation not re-performed: {a.FullName}.");
        // accumulation is part of the step: nothing the auditor judged to be a misstatement may be missing from the summary
        foreach (var f in e.Findings.Where(f => f.Disposition == FindingDisposition.Misstatement && IsSubstantive(f) && MisstatementFor(e, f) is null))
            issues.Add(f.Amount is { IsZero: false }
                ? $"Finding dispositioned as a misstatement is not in the summary of identified misstatements: {f.Title} ({f.Test}); run AccumulateMisstatements."
                : $"Finding dispositioned as a misstatement has no amount: {f.Title} ({f.Test}); quantify it with AddMisstatement (SourceFindingId = the finding) or change its disposition.");
        foreach (var r in e.TestResults.Where(r => r.Sampling is not null && r.ControlEffective is null))
        {
            var (known, projected) = MisstatementTotals(e, r, accumulatedOnly: true);
            var booked = e.Misstatements.FirstOrDefault(x => x.Type == MisstatementType.Projected && x.SourceTest == r.Test && x.SourceFindingId is null && x.Area == r.Area);
            if (projected > known ? booked is null || (!booked.Corrected && booked.Amount != (projected - known).Reduce()) : booked is { Corrected: false })
                issues.Add($"The projected misstatement of the {r.Test} sample{(r.Area == AccountArea.None ? "" : $" ({r.Area})")} is not up to date in the summary of identified misstatements; run AccumulateMisstatements.");
        }
        foreach (var x in e.Misstatements.Where(x => !x.Corrected && x.Amount.IsZero && !x.QualitativelyMaterial && string.IsNullOrWhiteSpace(x.QualitativeAssessment)))
            issues.Add($"Misstatement without an amount has not been assessed for materiality by nature ({x.Classification}): {x.Description}; use AssessMisstatement.");
        return new EvidenceSufficiency(issues.Count == 0, issues);
    }

    /// <summary>
    /// The opinion the facts call for, following the article: disclaimer when the auditor lacks independence or a
    /// scope limitation is pervasive (insufficient evidence); adverse when uncorrected misstatements are material and
    /// pervasive; qualified when they are material but not pervasive; qualified for a scope limitation of limited
    /// significance; otherwise unqualified. Pervasiveness is the auditor's judgement. A misstatement without an amount
    /// (omitted disclosure, inappropriate accounting policy) counts when the auditor marked it material by nature.
    /// </summary>
    public OpinionRecommendation RecommendOpinion(AuditEngagement e, bool misstatementsPervasive = false)
    {
        var reasons = new List<string>();
        var summary = GetMisstatementSummary(e);
        var open = e.ScopeLimitations.Where(s => !s.Resolved).ToList();
        if (e.Independence.Impaired)
        {
            reasons.Add("The auditor is not independent: " + string.Join("; ", e.Independence.Threats.Where(t => t.Significant && string.IsNullOrWhiteSpace(t.Safeguard)).Select(t => $"{AuditText.Label(t.Type)} - {t.Description}")) + ".");
            return new OpinionRecommendation(OpinionType.Disclaimer, reasons);
        }
        string material = summary.AnyQualitativelyMaterial && !summary.AggregateMaterial && !summary.AnyIndividuallyMaterial
            ? "An uncorrected misstatement is material by its nature."
            : $"Uncorrected misstatements of {Money(summary.UncorrectedTotal)} (largest {Money(summary.LargestUncorrected)}) against materiality of {Money(summary.Materiality ?? Rational.Zero)}.";
        if (summary.Material && misstatementsPervasive)
        {
            reasons.Add(material + " The auditor judges them pervasive to the financial statements.");
            return new OpinionRecommendation(OpinionType.Adverse, reasons);
        }
        if (open.Any(s => s.Significance == ScopeSignificance.Pervasive))
        {
            reasons.Add("Sufficient appropriate evidence could not be obtained: " + string.Join("; ", open.Where(s => s.Significance == ScopeSignificance.Pervasive).Select(s => s.Description)) + ".");
            return new OpinionRecommendation(OpinionType.Disclaimer, reasons);
        }
        if (summary.Material)
        {
            reasons.Add(material + " They are material but not pervasive.");
            return new OpinionRecommendation(OpinionType.Qualified, reasons);
        }
        if (open.Count > 0)
        {
            reasons.Add("Scope limitation of limited significance: " + string.Join("; ", open.Select(s => s.Description)) + ".");
            return new OpinionRecommendation(OpinionType.QualifiedScopeLimitation, reasons);
        }
        reasons.Add($"Uncorrected misstatements of {Money(summary.UncorrectedTotal)} are below materiality" + (summary.Materiality is { } mm ? $" of {Money(mm)}" : "") + "; no scope limitation; the auditor is independent.");
        if (summary.NonMonetaryCount > 0)
            reasons.Add($"{summary.NonMonetaryCount} uncorrected misstatement(s) without an amount (omitted disclosures, accounting policies) were assessed as not material by nature." +
                        (summary.UnassessedNonMonetaryCount > 0 ? $" {summary.UnassessedNonMonetaryCount} of them still lack that assessment: assess them before forming the opinion." : ""));
        if (summary.AggregateExceedsPerformanceMateriality) reasons.Add("Uncorrected misstatements exceed performance materiality: consider whether further work or correction is needed.");
        return new OpinionRecommendation(OpinionType.Unqualified, reasons);
    }

    /// <summary>
    /// Forms the opinion. The recommendation is computed from the facts; the auditor accepts it or chooses another
    /// opinion with a recorded justification. A disclaimer needs its reasons, an adverse opinion the nature and size
    /// of the misstatement. Without independence only a disclaimer is possible. Before the facts are judged the
    /// evidence is accumulated: findings dispositioned as misstatements and the sample projections are brought into
    /// the summary of identified misstatements (see <see cref="AccumulateMisstatements"/>).
    /// </summary>
    public OpinionDecision FormOpinion(AuditEngagement e, OpinionRequest? request = null)
    {
        request ??= new OpinionRequest();
        return Change(e, "opinion.formed", (request.Opinion?.ToString() ?? "recommended"), ConclusionStep, () =>
        {
            Open(e, ConclusionStep);
            // "accumulate evidence": the summary of identified misstatements is brought up to date before it is judged
            SyncAllMisstatements(e);
            var sufficiency = CheckEvidenceSufficiency(e);
            if (!sufficiency.IsSufficient) throw Invalid("The evidence is not complete: " + string.Join(" ", sufficiency.Issues));
            var recommendation = RecommendOpinion(e, request.MisstatementsPervasive);
            var selected = request.Opinion ?? recommendation.Opinion;
            bool overridden = selected != recommendation.Opinion;
            if (overridden && string.IsNullOrWhiteSpace(request.OverrideJustification))
                throw Invalid($"The recommended opinion is {recommendation.Opinion}; choosing {selected} needs a justification.");
            if (e.Independence.Impaired && selected != OpinionType.Disclaimer) throw Invalid("Without independence only a disclaimer of opinion can be issued.");
            var summary = GetMisstatementSummary(e);
            var d = new OpinionDecision
            {
                Recommended = recommendation.Opinion, RecommendationReasons = recommendation.Reasons.ToList(), Selected = selected, Overridden = overridden,
                OverrideJustification = overridden ? request.OverrideJustification : "", MisstatementsPervasive = request.MisstatementsPervasive,
                BasisForModification = request.BasisForModification, DisclaimerReasons = request.DisclaimerReasons, MisstatementNature = request.MisstatementNature,
                MisstatementSize = request.MisstatementSize, FormedBy = User, FormedAt = Now,
            };
            switch (selected)
            {
                case OpinionType.Disclaimer:
                    if (string.IsNullOrWhiteSpace(d.DisclaimerReasons)) throw Invalid("A disclaimer of opinion must state its reasons.");
                    break;
                case OpinionType.Adverse:
                    if (string.IsNullOrWhiteSpace(d.MisstatementNature) || d.MisstatementSize is null) throw Invalid("An adverse opinion must state the nature and the size of the misstatement.");
                    break;
                case OpinionType.Qualified when string.IsNullOrWhiteSpace(d.BasisForModification):
                    d.BasisForModification = "The financial statements contain uncorrected misstatements: " +
                        string.Join("; ", e.Misstatements.Where(m => !m.Corrected && (m.Amount.Abs() > summary.ClearlyTrivialThreshold || m.QualitativelyMaterial))
                            .Select(m => m.Amount.IsZero ? $"{AuditText.Label(m.Area)}: {m.Description} ({AuditText.Phrase(m.Classification)}, material by nature)" : $"{AuditText.Label(m.Area)}: {Money(m.Amount.Abs())} ({AuditText.Phrase(m.Classification)})")) + ".";
                    break;
                case OpinionType.QualifiedScopeLimitation when string.IsNullOrWhiteSpace(d.BasisForModification):
                    d.BasisForModification = "We were unable to obtain sufficient appropriate audit evidence about the following: " + string.Join("; ", e.ScopeLimitations.Where(s => !s.Resolved).Select(s => s.Description)) + ".";
                    break;
            }
            e.Opinion = d;
            return d;
        });
    }

    // ------------------------------------------------------------------------------------------ report

    /// <summary>What still prevents issuing the report; empty when it can be issued.</summary>
    public IReadOnlyList<string> GetIssueBlockers(AuditEngagement e)
    {
        var issues = new List<string>();
        if (e.IsLocked) { issues.Add("The report has already been issued."); return issues; }
        foreach (var d in AuditWorkflow.Steps.Where(d => d.Step != IssueStep))
        {
            var s = e.Step(d.Step);
            if (!s.IsDone) issues.Add($"Step '{d.Title}' is not completed.");
            else if (!s.IsSignedOff) issues.Add($"Step '{d.Title}' has not been reviewed.");
        }
        if (e.Opinion is null) issues.Add("The opinion has not been formed.");
        else if (e.Independence.Impaired && e.Opinion.Selected != OpinionType.Disclaimer)
            issues.Add("The auditor is not independent; only a disclaimer of opinion can be issued. Reopen the conclusion step and form the opinion again.");
        if (!e.Independence.Declared || e.Independence.DeclaredBy != e.LeadAuditor) issues.Add("The lead auditor has not made the independence declaration.");
        foreach (var c in e.Contraventions.Where(c => c.Status is ContraventionStatus.Identified or ContraventionStatus.UnderAssessment))
            issues.Add($"Suspected contravention not yet reported to {e.Regulator} or assessed as not reportable: {c.Description}.");
        return issues;
    }

    /// <summary>Generates the auditor's report for the opinion formed, without issuing it.</summary>
    public AuditReportDocument PreviewReport(AuditEngagement e, DateOnly? reportDate = null)
    {
        if (e.Opinion is null) throw Invalid("The opinion has not been formed.");
        return ReportWriter.Write(e, GetMisstatementSummary(e), reportDate ?? Book.Clock.Today(), Book.DefaultCurrency.Mnemonic);
    }

    /// <summary>The management letter: control deficiencies found by the tests of controls, the design evaluations and the auditor, with recommendations.</summary>
    public string GetManagementLetter(AuditEngagement e) => ReportWriter.ManagementLetter(e, Book.Clock.Today());

    /// <summary>
    /// Issues the audit report: only the lead auditor, only when every earlier step is completed and reviewed, the
    /// opinion is formed and no suspected contravention is pending. Stores the report (text and HTML), the management
    /// letter and the SHA-256 hash of the report text, completes the last step and locks the engagement for good.
    /// </summary>
    public IssuedReport IssueReport(AuditEngagement e, DateOnly? reportDate = null)
    {
        Guard(e);
        if (User != e.LeadAuditor) throw Invalid("Only the lead auditor issues the audit report.");
        var blockers = GetIssueBlockers(e);
        if (blockers.Count > 0) throw Invalid("The audit report cannot be issued: " + string.Join(" ", blockers));
        var step = Open(e, IssueStep);
        var date = reportDate ?? Book.Clock.Today();
        var doc = PreviewReport(e, date);
        e.Report = new IssuedReport
        {
            Opinion = e.Opinion!.Selected, Text = doc.Text, Html = doc.Html, ManagementLetter = ReportWriter.ManagementLetter(e, date),
            Hash = Hash(doc.Text), ReportDate = date, SignedBy = e.Team.FirstOrDefault(t => t.User == e.LeadAuditor)?.Name ?? e.LeadAuditor, IssuedBy = User, IssuedAt = Now,
        };
        step.Status = StepStatus.Completed; step.PreparedBy = User; step.PreparedAt = Now;
        step.ReviewedBy = e.Step(ConclusionStep).ReviewedBy; step.ReviewedAt = Now;
        step.Conclusion = $"Audit report issued with opinion: {e.Opinion.Selected}.";
        e.Status = EngagementStatus.Issued;
        Log(e, "report.issued", $"{e.Opinion.Selected}, hash {e.Report.Hash}", IssueStep);
        Engagements.Update(e);
        return e.Report;
    }

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>True when the stored report text still matches the hash taken when it was issued.</summary>
    public bool VerifyReport(AuditEngagement e) => e.Report is { } r && Hash(r.Text) == r.Hash;

    /// <summary>
    /// Exports the full working-paper file as JSON: the engagement with every step, working paper, test result,
    /// finding, misstatement, the opinion, the report and the audit trail, plus the misstatement summary.
    /// </summary>
    public string ExportWorkingPapers(AuditEngagement e)
    {
        var export = new
        {
            format = "audit-working-papers", version = 1, bookId = Book.Id, exportedAt = Now, exportedBy = User,
            workflow = AuditWorkflow.Steps.Select(d => new { step = d.Step, phase = AuditWorkflow.PhaseTitle(d.Phase), title = d.Title }).ToList(),
            misstatementSummary = GetMisstatementSummary(e),
            reportHashValid = e.Report is null ? (bool?)null : VerifyReport(e),
            engagement = e,
        };
        return JsonSerializer.Serialize(export, BookSerializer.JsonOptions);
    }
}

// Builds the auditor's report and the management letter.
internal static class ReportWriter
{
    private sealed record Section(string Heading, List<string> Paragraphs);

    private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
    private static string Money(Rational r) => AuditService.Money(r);

    public static AuditReportDocument Write(AuditEngagement e, MisstatementSummary summary, DateOnly date, string currency)
    {
        var o = e.Opinion!;
        string statements = $"the financial statements of {e.ClientName}, which comprise the statement of financial position as at {Iso(e.PeriodEnd)} and the statement of financial performance for the period from {Iso(e.PeriodStart)} to {Iso(e.PeriodEnd)}";
        string fairly = $"present fairly, in all material respects, and give a true and fair view of, the financial position of {e.ClientName} as at {Iso(e.PeriodEnd)} and of its financial performance for the period then ended in accordance with {e.ReportingFramework}";
        var sections = new List<Section>();
        void Add(string heading, params string[] paragraphs) => sections.Add(new Section(heading, paragraphs.Where(p => !string.IsNullOrWhiteSpace(p)).ToList()));

        string opinionHeading, basisHeading;
        switch (o.Selected)
        {
            case OpinionType.Unqualified:
                opinionHeading = "Opinion"; basisHeading = "Basis for Opinion";
                Add(opinionHeading, $"We have audited {statements}.", $"In our opinion, the accompanying financial statements {fairly}.");
                break;
            case OpinionType.Qualified:
                opinionHeading = "Qualified Opinion"; basisHeading = "Basis for Qualified Opinion";
                Add(opinionHeading, $"We have audited {statements}.", $"In our opinion, except for the effects of the matter described in the {basisHeading} section of our report, the accompanying financial statements {fairly}.");
                break;
            case OpinionType.QualifiedScopeLimitation:
                opinionHeading = "Qualified Opinion"; basisHeading = "Basis for Qualified Opinion";
                Add(opinionHeading, $"We have audited {statements}.", $"In our opinion, except for the possible effects of the matter described in the {basisHeading} section of our report, the accompanying financial statements {fairly}.");
                break;
            case OpinionType.Adverse:
                opinionHeading = "Adverse Opinion"; basisHeading = "Basis for Adverse Opinion";
                Add(opinionHeading, $"We have audited {statements}.",
                    $"In our opinion, because of the significance of the matter described in the {basisHeading} section of our report, the accompanying financial statements do not present fairly, and do not give a true and fair view of, " +
                    $"the financial position of {e.ClientName} as at {Iso(e.PeriodEnd)} and of its financial performance for the period then ended in accordance with {e.ReportingFramework}.");
                break;
            default:
                opinionHeading = "Disclaimer of Opinion"; basisHeading = "Basis for Disclaimer of Opinion";
                Add(opinionHeading, $"We were engaged to audit {statements}.",
                    $"We do not express an opinion on the accompanying financial statements. Because of the significance of the matter described in the {basisHeading} section of our report, " +
                    "we have not been able to form an opinion on the financial statements.");
                break;
        }

        string conducted = $"We conducted our audit in accordance with {e.AuditingStandards}. Our responsibilities under those standards are further described in the Auditor's Responsibilities section of our report.";
        string sufficient = "We believe that the audit evidence we have obtained is sufficient and appropriate to provide a basis for our opinion.";
        switch (o.Selected)
        {
            case OpinionType.Unqualified: Add(basisHeading, conducted, sufficient); break;
            case OpinionType.Qualified:
            case OpinionType.QualifiedScopeLimitation:
                Add(basisHeading, o.BasisForModification, conducted, sufficient.Replace("our opinion", "our qualified opinion")); break;
            case OpinionType.Adverse:
                Add(basisHeading, $"Nature of the misstatement: {o.MisstatementNature}", $"Size of the misstatement: {Money(o.MisstatementSize ?? Rational.Zero)} {currency}" +
                    (summary.Materiality is { } m ? $", against materiality of {Money(m)} {currency}." : "."), o.BasisForModification, conducted, sufficient.Replace("our opinion", "our adverse opinion")); break;
            default:
                Add(basisHeading, $"Reasons for the disclaimer: {o.DisclaimerReasons}", o.BasisForModification,
                    e.Independence.Impaired ? "We are not independent of the entity; accordingly we are precluded from expressing an opinion." : "We were not able to obtain sufficient appropriate audit evidence to provide a basis for an audit opinion."); break;
        }
        if (o.Overridden) Add("Auditor's Judgement", $"The opinion expressed reflects the auditor's professional judgement: {o.OverrideJustification}");
        if (e.ReportingBasis == ReportingBasis.CashBasis)
            Add("Basis of Accounting", $"The financial statements are prepared on the cash basis of accounting: receipts and payments are recognised when cash is received or paid. They may therefore not be suitable for another purpose. Our opinion is not modified in respect of this matter.");
        else if (e.ReportingBasis == ReportingBasis.OtherBasis)
            Add("Basis of Accounting", $"The financial statements are prepared in accordance with {e.ReportingFramework}, a basis of accounting appropriate for the entity.");

        Add("Responsibilities of Management for the Financial Statements",
            $"Management is responsible for the preparation and fair presentation of the financial statements in accordance with {e.ReportingFramework}, and for such internal control as management determines is necessary to enable the preparation of financial statements that are free from material misstatement, whether due to fraud or error.",
            "In preparing the financial statements, management is responsible for assessing the entity's ability to continue as a going concern and for disclosing, as applicable, matters related to going concern.");
        Add("Auditor's Responsibilities for the Audit of the Financial Statements",
            "Our objectives are to obtain reasonable assurance about whether the financial statements as a whole are free from material misstatement, whether due to fraud or error, and to issue an auditor's report that includes our opinion. " +
            $"Reasonable assurance is a high level of assurance, but is not absolute assurance: it is not a guarantee that an audit conducted in accordance with {e.AuditingStandards} will always detect a material misstatement when it exists.",
            "Misstatements can arise from fraud or error and are considered material if, individually or in the aggregate, they could reasonably be expected to influence the economic decisions of users taken on the basis of the financial statements.",
            "As part of the audit we exercised professional judgement, obtained an understanding of the entity and its internal control, assessed the risks of material misstatement, and performed tests of controls, substantive tests of transactions, analytical procedures and tests of details of balances. " +
            "Audit evidence was obtained on a test (sample) basis; not every transaction was examined.",
            $"We are required to express an opinion on whether the financial statements comply with the applicable accounting standards and give a true and fair view, to conduct the audit in accordance with {e.AuditingStandards}, to give an independence declaration and meet independence requirements, and to report suspected contraventions to {e.Regulator}.");
        Add("Independence Declaration",
            e.Independence.Impaired
                ? "We are unable to declare our independence of the entity. The following threats to independence could not be reduced to an acceptable level: " + string.Join("; ", e.Independence.Threats.Where(t => t.Significant && string.IsNullOrWhiteSpace(t.Safeguard)).Select(t => $"{AuditText.Label(t.Type)}: {t.Description}")) + "."
                : e.Independence.Statement,
            e.Independence.Threats.Any(t => !string.IsNullOrWhiteSpace(t.Safeguard))
                ? "Threats to independence identified and the safeguards applied: " + string.Join("; ", e.Independence.Threats.Where(t => !string.IsNullOrWhiteSpace(t.Safeguard)).Select(t => $"{AuditText.Label(t.Type)} ({t.Description}) - {t.Safeguard}")) + "."
                : "");
        var reported = e.Contraventions.Where(c => c.Status == ContraventionStatus.ReportedToRegulator).ToList();
        Add("Report on Other Legal and Regulatory Requirements",
            reported.Count == 0
                ? $"We have not identified any suspected contravention that we are required to report to {e.Regulator}."
                : $"We have reported the following suspected contravention(s) to {e.Regulator}: " + string.Join("; ", reported.Select(c => $"{c.Description} ({c.LawOrRegulation}), reported {Iso(c.ReportedOn!.Value)}, reference {c.RegulatorReference}")) + ".");

        var key = new List<string>();
        if (e.Materiality is { } mat)
            key.Add($"Materiality: overall {Money(mat.OverallMateriality)} {currency} ({mat.Percentage}% of {AuditText.Phrase(mat.Benchmark)}), performance materiality {Money(mat.PerformanceMateriality)}, clearly trivial below {Money(mat.ClearlyTrivialThreshold)}.");
        key.Add($"Summary of identified misstatements: uncorrected {Money(summary.UncorrectedTotal)} {currency} (factual {Money(summary.UncorrectedFactual)}, judgemental {Money(summary.UncorrectedJudgemental)}, projected {Money(summary.UncorrectedProjected)}); corrected by management {Money(summary.CorrectedTotal)}.");
        foreach (var m in e.Misstatements.Where(m => !m.Corrected && !m.Amount.IsZero && (m.Amount.Abs() > summary.ClearlyTrivialThreshold || m.QualitativelyMaterial)))
            key.Add($"- Uncorrected {m.Type.ToString().ToLowerInvariant()} misstatement ({AuditText.Phrase(m.Classification)}, {AuditText.Phrase(m.Area)}): {Money(m.Amount.Abs())} {currency}. {m.Description}");
        foreach (var m in e.Misstatements.Where(m => !m.Corrected && m.Amount.IsZero))
            key.Add($"- Uncorrected misstatement without an amount ({AuditText.Phrase(m.Classification)}, {AuditText.Phrase(m.Area)}), {(m.QualitativelyMaterial ? "material by nature" : "assessed as not material by nature")}: {m.Description}" +
                    (m.QualitativeAssessment.Length > 0 ? $" Assessment: {m.QualitativeAssessment}" : ""));
        foreach (var s in e.ScopeLimitations.Where(s => !s.Resolved)) key.Add($"- Scope limitation ({AuditText.Phrase(s.Significance)}): {s.Description}");
        int deficiencies = e.TestResults.Count(r => r.ControlEffective == false);
        key.Add(deficiencies == 0 ? "Tests of controls: no control was found to be ineffective." : $"Tests of controls: {deficiencies} control test(s) showed deviations above the tolerable rate; details are in the management letter.");
        Add("Appendix: Key Findings", key.ToArray());

        string signer = e.Team.FirstOrDefault(t => t.User == e.LeadAuditor)?.Name ?? e.LeadAuditor;
        var text = new StringBuilder();
        text.AppendLine("INDEPENDENT AUDITOR'S REPORT").AppendLine();
        text.AppendLine($"To {AuditText.AfterTo(e.Addressee)}").AppendLine();
        foreach (var s in sections)
        {
            text.AppendLine(s.Heading.ToUpperInvariant());
            foreach (var p in s.Paragraphs) text.AppendLine(p).AppendLine();
        }
        text.AppendLine(signer);
        text.AppendLine("Engagement partner" + (e.AuditFirm.Length > 0 ? ", " + e.AuditFirm : ""));
        text.AppendLine($"Date: {Iso(date)}");

        static string H(string s) => WebUtility.HtmlEncode(s);
        var html = new StringBuilder();
        html.Append("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>Independent Auditor's Report - ").Append(H(e.ClientName)).Append("</title>")
            .Append("<style>body{font-family:Georgia,serif;max-width:48em;margin:2em auto;line-height:1.5;color:#111}h1{font-size:1.5em;text-align:center}h2{font-size:1.1em;margin-top:1.6em}p{margin:.6em 0}.sig{margin-top:3em}</style></head><body>");
        html.Append("<h1>Independent Auditor's Report</h1><p class=\"addressee\">To ").Append(H(AuditText.AfterTo(e.Addressee))).Append("</p>");
        foreach (var s in sections)
        {
            html.Append("<section><h2>").Append(H(s.Heading)).Append("</h2>");
            foreach (var p in s.Paragraphs) html.Append("<p>").Append(H(p)).Append("</p>");
            html.Append("</section>");
        }
        html.Append("<div class=\"sig\"><p>").Append(H(signer)).Append("<br>Engagement partner").Append(e.AuditFirm.Length > 0 ? ", " + H(e.AuditFirm) : "")
            .Append("</p><p>Date: ").Append(Iso(date)).Append("</p></div></body></html>");
        return new AuditReportDocument(text.ToString(), html.ToString());
    }

    private static string Recommendation(string kind) => kind switch
    {
        "unapproved" => "Require documented approval of every transaction above the authorization threshold before it is posted.",
        "self-approved" or "enter-and-approve" => "Configure approval so that a transaction cannot be approved by the user who entered it.",
        "never-reconciled" or "not-reconciled-to-period-end" => "Reconcile every bank, cash and credit account monthly and at period end; have the reconciliation reviewed.",
        "old-unreconciled-items" => "Investigate and clear long-outstanding reconciling items promptly.",
        "reconciled-balance-differs" => "Investigate why reconciled items no longer agree with the statement balance; restrict changes to reconciled entries.",
        "vendor-document-payment" or "customer-document-payment" or "record-and-reconcile" or "single-user" => "Segregate master-data maintenance, document posting, payment processing and reconciliation between different people.",
        "no-period-lock" => "Set a read-only threshold or a period lock date so that closed periods cannot be changed.",
        "read-only-override" or "prior-period-change" or "closed-period-entry" => "Restrict and review overrides of the period lock; require approval for any change to a closed period.",
        "backdated" => "Record transactions promptly; review entries posted with dates far in the past.",
        "journal-gap" or "journal-time-reversal" => "Investigate the integrity of the audit journal and the system clock.",
        _ => "Management should investigate the matter and strengthen the related control.",
    };

    public static string ManagementLetter(AuditEngagement e, DateOnly date)
    {
        var sb = new StringBuilder();
        sb.AppendLine("MANAGEMENT LETTER").AppendLine();
        sb.AppendLine($"To the management of {e.ClientName}");
        sb.AppendLine($"Audit of the financial statements for the period {Iso(e.PeriodStart)} to {Iso(e.PeriodEnd)}").AppendLine();
        sb.AppendLine("During our audit we considered internal control relevant to the preparation of the financial statements in order to design our audit procedures, " +
                      "not to express an opinion on the effectiveness of internal control. The matters below came to our attention and are reported for your action.").AppendLine();
        int n = 0;
        void Item(string area, string description, string implication, string recommendation)
        {
            sb.AppendLine($"{++n}. [{area}] {description}");
            if (implication.Length > 0) sb.AppendLine($"   Implication: {implication}");
            sb.AppendLine($"   Recommendation: {recommendation}").AppendLine();
        }
        foreach (var g in e.Findings.Where(f => f.IsControlDeviation && f.Disposition != FindingDisposition.Dismissed).GroupBy(f => (f.Test, f.Kind)))
        {
            var first = g.First();
            var result = e.Result(g.Key.Test);
            Item(AuditText.Area(first.Area),
                $"{first.Title}: {g.Count()} instance(s). Example: {first.Detail}",
                result?.ControlEffective == false ? $"The control tested by '{AuditText.Label(g.Key.Test)}' did not operate effectively (deviation rate {AuditService.Percent(result.DeviationRate)})." : "Deviation from the control noted.",
                Recommendation(g.Key.Kind));
        }
        foreach (var c in e.Controls.Where(c => c.Design == ControlDesignEvaluation.Ineffective))
            Item(AuditText.Area(c.Area), $"The design of the control '{c.Description}' (objective: {c.Objective}) is not effective. {c.DesignNotes}",
                "The control objective may not be achieved.", "Redesign the control so that it addresses the control objective.");
        foreach (var f in e.Findings.Where(f => f.Disposition == FindingDisposition.ControlDeficiency && !f.IsControlDeviation))
            Item(AuditText.Area(f.Area), $"{f.Title}: {f.Detail}", f.Explanation, Recommendation(f.Kind));
        foreach (var d in e.ControlDeficiencies)
            Item(AuditText.Area(d.Area), d.Description, d.Implication, d.Recommendation.Length > 0 ? d.Recommendation : Recommendation(""));
        if (n == 0) sb.AppendLine("No control deficiencies came to our attention.").AppendLine();
        sb.AppendLine(e.Team.FirstOrDefault(t => t.User == e.LeadAuditor)?.Name ?? e.LeadAuditor);
        sb.AppendLine($"Date: {Iso(date)}");
        return sb.ToString();
    }
}
