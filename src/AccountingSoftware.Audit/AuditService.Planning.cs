using AccountingSoftware.Core;
using AccountingSoftware.Scheduling;

namespace AccountingSoftware.Audit;

// Phase I, steps 4 to 6: materiality, risk assessment, internal control, audit plan and audit program.
public sealed partial class AuditService
{
    private const AuditStepId MaterialityStep = AuditStepId.SetMaterialityAndAssessAcceptedAuditRiskAndInherentRisk;
    private const AuditStepId ControlStep = AuditStepId.UnderstandInternalControlAndAssessControlRisk;
    private const AuditStepId PlanStep = AuditStepId.DevelopOverallAuditPlanAndAuditProgram;

    /// <summary>Default percentage of a materiality benchmark: 1 % of revenue, assets or expenses, 5 % of pre-tax income, 2 % of equity.</summary>
    public static Rational DefaultMaterialityPercentage(MaterialityBenchmark benchmark) => benchmark switch
    {
        MaterialityBenchmark.PreTaxIncome => 5, MaterialityBenchmark.Equity => 2, _ => 1,
    };

    /// <summary>The benchmark amounts of the engagement period, computed from kernel balances.</summary>
    public IReadOnlyDictionary<MaterialityBenchmark, Rational> GetMaterialityBenchmarks(AuditEngagement e)
    {
        var f = FinancialData.Current(Book, e);
        return Enum.GetValues<MaterialityBenchmark>().ToDictionary(b => b, b => f.Benchmark(b));
    }

    /// <summary>
    /// Sets materiality: overall materiality = |benchmark| x percentage, performance materiality and the
    /// clearly-trivial threshold as percentages of overall materiality (defaults 75 % and 5 %), each rounded to the
    /// currency fraction. The benchmark amount is taken from the book for the engagement period.
    /// </summary>
    public MaterialityAssessment SetMateriality(AuditEngagement e, MaterialityBenchmark benchmark, Rational? percentage = null,
        Rational? performancePercentage = null, Rational? clearlyTrivialPercentage = null, string rationale = "")
    {
        var pct = percentage ?? DefaultMaterialityPercentage(benchmark);
        var perf = performancePercentage ?? 75;
        var trivial = clearlyTrivialPercentage ?? 5;
        if (pct <= Rational.Zero || pct > 100) throw BadArgument("The materiality percentage must be above 0 and at most 100.");
        if (perf <= Rational.Zero || perf > 100) throw BadArgument("The performance materiality percentage must be above 0 and at most 100.");
        if (trivial <= Rational.Zero || trivial >= perf) throw BadArgument("The clearly-trivial percentage must be above 0 and below the performance materiality percentage.");
        return Change(e, "materiality.set", $"{benchmark} {pct}%", MaterialityStep, () =>
        {
            Open(e, MaterialityStep);
            var currency = Book.DefaultCurrency;
            var amount = FinancialData.Current(Book, e).Benchmark(benchmark);
            if (amount.IsZero) throw Invalid($"The benchmark {benchmark} is zero for the period; choose another benchmark.");
            var overall = (amount.Abs() * pct / 100).ConvertTo(currency.Fraction);
            e.Materiality = new MaterialityAssessment
            {
                Benchmark = benchmark, BenchmarkAmount = amount, Percentage = pct, PerformancePercentage = perf, ClearlyTrivialPercentage = trivial,
                OverallMateriality = overall,
                PerformanceMateriality = (overall * perf / 100).ConvertTo(currency.Fraction),
                ClearlyTrivialThreshold = (overall * trivial / 100).ConvertTo(currency.Fraction),
                Rationale = rationale ?? "", Currency = currency.Mnemonic, SetBy = User, SetAt = Now,
            };
            RefreshAreas(e); RecomputeRisk(e);
            return e.Materiality;
        });
    }

    /// <summary>Sets the accepted audit risk (AAR), a fraction between 0 and 1, e.g. 5/100.</summary>
    public void SetAcceptedAuditRisk(AuditEngagement e, Rational risk)
    {
        if (risk <= Rational.Zero || risk >= Rational.One) throw BadArgument("Accepted audit risk must be between 0 and 1 (exclusive).");
        Change(e, "aar.set", risk.ToString(), MaterialityStep, () => { Open(e, MaterialityStep); e.AcceptedAuditRisk = risk; RecomputeRisk(e); });
    }

    /// <summary>Assesses the inherent risk (IR) of an area.</summary>
    public void AssessInherentRisk(AuditEngagement e, AccountArea area, RiskLevel level, string rationale = "") =>
        Change(e, "inherent-risk.assessed", $"{area} = {level}", MaterialityStep, () =>
        {
            Open(e, MaterialityStep);
            var r = RiskOf(e, area);
            r.InherentRisk = level; r.InherentRiskRationale = rationale ?? "";
            RecomputeRisk(e);
        });

    /// <summary>Documents an internal control (control objective, control, owner ...).</summary>
    public InternalControl AddControl(AuditEngagement e, InternalControl control)
    {
        if (string.IsNullOrWhiteSpace(control?.Description)) throw BadArgument("The control needs a description.");
        return Change(e, "control.documented", control.Description, ControlStep, () => { Open(e, ControlStep); e.Controls.Add(control); return control; });
    }

    /// <summary>Records the evaluation of the design of a control.</summary>
    public void EvaluateControlDesign(AuditEngagement e, Guid controlId, ControlDesignEvaluation evaluation, string notes = "") =>
        Change(e, "control.design-evaluated", $"{controlId} = {evaluation}", ControlStep, () =>
        {
            Open(e, ControlStep);
            var c = e.Controls.FirstOrDefault(x => x.Id == controlId) ?? throw new AccountingException(ErrorCode.NotFound, "Control not found.");
            c.Design = evaluation; c.DesignNotes = notes ?? "";
        });

    /// <summary>
    /// Preliminary assessment of control risk (CR) for an area. Assessing it below maximum means the auditor plans to
    /// rely on controls: that needs at least one documented control with an effective design for the area (or an
    /// entity-level one, area None) and makes tests of controls mandatory. Maximum means no reliance.
    /// </summary>
    public void AssessControlRisk(AuditEngagement e, AccountArea area, RiskLevel level, string rationale = "") =>
        Change(e, "control-risk.assessed", $"{area} = {level}", ControlStep, () =>
        {
            Open(e, ControlStep);
            var r = RiskOf(e, area);
            if (level != RiskLevel.Maximum && !e.Controls.Any(c => (c.Area == area || c.Area == AccountArea.None) && c.Design == ControlDesignEvaluation.Effective))
                throw Invalid($"Control risk for {area} can be assessed below maximum only when a control with an effective design is documented.");
            r.ControlRisk = level; r.ControlRiskRationale = rationale ?? ""; r.PlanToRelyOnControls = level != RiskLevel.Maximum; r.RevisedControlRisk = null;
            ReviseControlRisk(e);
        });

    private static AreaRiskAssessment RiskOf(AuditEngagement e, AccountArea area) =>
        area == AccountArea.None ? throw BadArgument("Choose an account area.")
        : e.Risk(area) ?? throw new AccountingException(ErrorCode.NotFound, $"Area {area} not found.");

    // Brings the list of areas, their size and scope in line with the book.
    private void RefreshAreas(AuditEngagement e)
    {
        var f = FinancialData.Current(Book, e);
        foreach (var area in Enum.GetValues<AccountArea>())
        {
            if (area == AccountArea.None) continue;
            var r = e.Risk(area);
            if (r is null) e.RiskAssessments.Add(r = new AreaRiskAssessment { Area = area });
            r.BookAmount = f.AreaSize(area);
            r.InScope = !r.BookAmount.IsZero || AreaHasActivity(e, area);
        }
    }

    private bool AreaHasActivity(AuditEngagement e, AccountArea area) =>
        Book.Accounts.Any(a => a.HasSplits && FinancialData.AreaOf(e, a) == area
            && a.Splits.Any(s => s.Transaction.PostedDate >= e.PeriodStart && s.Transaction.PostedDate <= e.PeriodEnd));

    // Planned detection risk, evidence extent and approach per area; then the extents and sample sizes of the
    // procedures that have not been performed yet.
    private void RecomputeRisk(AuditEngagement e)
    {
        foreach (var r in e.RiskAssessments)
        {
            var cr = r.EffectiveControlRisk;
            var pdr = RiskModel.PlannedDetectionRisk(e.AcceptedAuditRisk, r.InherentRisk ?? RiskLevel.Maximum, cr);
            var extent = RiskModel.ExtentFor(pdr);
            if (r.LikelihoodOfMisstatement == Likelihood.High) extent = EvidenceExtent.Extensive;
            else if (r.LikelihoodOfMisstatement == Likelihood.Moderate && extent < EvidenceExtent.Extensive) extent++;
            r.PlannedDetectionRisk = pdr; r.Extent = extent; r.Approach = RiskModel.ApproachFor(cr);
        }
        foreach (var p in e.Program.Where(p => p.Status == ProcedureStatus.Planned && !p.IsCustom && ProcedureCatalog.Find(p.Test) is not null))
        {
            var spec = ProcedureCatalog.Find(p.Test)!;
            p.Extent = ExtentOf(e, p.Area);
            p.SampleSize = spec.Sampled ? PlannedSampleSize(e, p.Area, spec.Nature) : null;
        }
    }

    private static EvidenceExtent ExtentOf(AuditEngagement e, AccountArea area)
    {
        if (area != AccountArea.None && e.Risk(area) is { Extent: { } x }) return x;
        var scope = e.RiskAssessments.Where(r => r.InScope && r.Extent is not null).Select(r => r.Extent!.Value).ToList();
        return scope.Count == 0 ? EvidenceExtent.Extensive : scope.Max();
    }

    private static Rational RiskFor(EvidenceExtent extent) => extent switch
    {
        EvidenceExtent.Extensive => new Rational(5, 100), EvidenceExtent.Substantial => new Rational(15, 100),
        EvidenceExtent.Moderate => new Rational(30, 100), _ => new Rational(50, 100),
    };

    /// <summary>
    /// The planned sample size for a procedure in an area. Tests of controls: attribute sample size for the tolerable
    /// deviation rate at 10 % risk of over-reliance. Substantive tests: area size x confidence factor / performance
    /// materiality at the planned detection risk, not below the minimum of the evidence extent and not above 500.
    /// For tests of details of balances the Phase III approach of the area scales the computed size before the
    /// minimum is applied: where controls are strong and analytical procedures carry more weight
    /// (<see cref="SubstantiveApproach.AnalyticalProceduresEmphasis"/>) half of it, for the combined approach three
    /// quarters, and the full size where tests of details are emphasised.
    /// </summary>
    public int PlannedSampleSize(AuditEngagement e, AccountArea area, ProcedureNature nature)
    {
        if (nature == ProcedureNature.TestOfControls)
            return SamplingService.AttributeSampleSize(e.Settings.TolerableDeviationRate, Rational.Zero, new Rational(10, 100));
        var extent = ExtentOf(e, area);
        int minimum = RiskModel.MinimumSample(extent);
        if (e.Materiality is null) return minimum;
        var size = area == AccountArea.None
            ? e.RiskAssessments.Where(r => r.InScope && r.Area is AccountArea.Revenue or AccountArea.Expenses).Aggregate(Rational.Zero, (a, r) => a + r.BookAmount)
            : e.Risk(area)?.BookAmount ?? Rational.Zero;
        var risk = RiskFor(extent);
        if (area != AccountArea.None && e.Risk(area)?.PlannedDetectionRisk is { } pdr && pdr < risk) risk = pdr;
        int n = SamplingService.SampleSize(size, e.Materiality.PerformanceMateriality, Rational.Zero, risk);
        if (nature == ProcedureNature.TestOfDetailsOfBalances && area != AccountArea.None)
            n = e.Risk(area)?.Approach switch
            {
                SubstantiveApproach.AnalyticalProceduresEmphasis => (n + 1) / 2,
                SubstantiveApproach.Combined => (3 * n + 3) / 4,
                _ => n,
            };
        return Math.Clamp(n, minimum, 500);
    }

    /// <summary>
    /// Develops the overall audit plan and the detailed audit program: the planned procedures per account area with
    /// their nature, timing and extent (sample sizes derived from materiality and risk). Can be run again; procedures
    /// the auditor added or edited and procedures already performed are kept.
    /// </summary>
    public IReadOnlyList<PlannedProcedure> GeneratePlanAndProgram(AuditEngagement e) =>
        Change(e, "plan.generated", "", PlanStep, () =>
        {
            Open(e, PlanStep);
            RefreshAreas(e); RecomputeRisk(e);
            var wanted = new List<(AuditTest Test, AccountArea Area)>();
            bool rely = e.RiskAssessments.Any(r => r.InScope && r.PlanToRelyOnControls);
            if (rely)
                wanted.AddRange(new[] { (AuditTest.TransactionAuthorization, AccountArea.None), (AuditTest.AccountReconciliations, AccountArea.CashAndBank),
                    (AuditTest.SegregationOfDuties, AccountArea.None), (AuditTest.ITGeneralControls, AccountArea.None) });
            foreach (var t in new[] { AuditTest.PostingChecking, AuditTest.CastingChecking, AuditTest.Recomputation, AuditTest.PricingAccuracy, AuditTest.Cutoff,
                         AuditTest.DuplicateDetection, AuditTest.SequenceCompleteness, AuditTest.Vouching, AuditTest.Tracing })
                wanted.Add((t, AccountArea.None));
            foreach (var t in new[] { AuditTest.PeriodComparison, AuditTest.CommonSizeAnalysis, AuditTest.RatioAnalysis, AuditTest.MonthlyTrend })
                wanted.Add((t, AccountArea.None));
            if (FindBudget(e) is not null) wanted.Add((AuditTest.BudgetComparison, AccountArea.None));
            foreach (var r in e.RiskAssessments.Where(r => r.InScope))
                foreach (var t in ProcedureCatalog.TestsOfDetails(r.Area)) wanted.Add((t, r.Area));
            wanted.Add((AuditTest.YearEndScrutiny, AccountArea.None));
            if (e.InterimDate is not null) wanted.Add((AuditTest.RollForward, AccountArea.None));

            e.Program.RemoveAll(p => !p.IsCustom && p.Status == ProcedureStatus.Planned && !wanted.Contains((p.Test, p.Area)));
            foreach (var (test, area) in wanted)
            {
                if (e.Program.Any(p => p.Test == test && p.Area == area)) continue;
                var spec = ProcedureCatalog.Find(test)!;
                e.Program.Add(new PlannedProcedure
                {
                    Step = spec.Step, Area = area, Test = test, Nature = spec.Nature, Method = spec.Method, Description = spec.Description,
                    Assertions = spec.Assertions.ToList(),
                    Timing = spec.Timing == ProcedureTiming.PeriodEnd && e.InterimDate is not null && spec.Nature is ProcedureNature.TestOfControls or ProcedureNature.SubstantiveTestOfTransactions
                        ? ProcedureTiming.Interim : spec.Timing,
                });
            }
            e.Program = e.Program.OrderBy(p => p.Step).ThenBy(p => p.Area).ThenBy(p => p.Test).ToList();
            ReviseControlRisk(e);
            e.Plan = BuildPlan(e, rely);
            return (IReadOnlyList<PlannedProcedure>)e.Program;
        });

    private AuditPlan BuildPlan(AuditEngagement e, bool rely)
    {
        var m = e.Materiality;
        var scope = e.RiskAssessments.Where(r => r.InScope).ToList();
        string approach = string.Join("\n", scope.Select(r =>
            $"- {AuditText.Label(r.Area)}: inherent risk {r.InherentRisk?.ToString() ?? "not assessed"}, control risk {r.EffectiveControlRisk}, planned detection risk {Percent(r.PlannedDetectionRisk ?? Rational.One)}, " +
            $"evidence extent {r.Extent}, {Describe(r.Approach ?? SubstantiveApproach.TestsOfDetailsEmphasis)}."));
        return new AuditPlan
        {
            Scope = $"Audit of the financial statements of {e.ClientName} for the period {Iso(e.PeriodStart)} to {Iso(e.PeriodEnd)}, prepared in accordance with {e.ReportingFramework}, " +
                    $"conducted under {e.AuditingStandards}. The audit is designed to obtain reasonable, not absolute, assurance that the statements are free from material misstatement due to fraud or error; evidence is gathered on a sample basis.\n" +
                    (m is null ? "Materiality: not set." : $"Overall materiality {Money(m.OverallMateriality)} {m.Currency} ({m.Percentage}% of {AuditText.Phrase(m.Benchmark)}), performance materiality {Money(m.PerformanceMateriality)}, clearly trivial below {Money(m.ClearlyTrivialThreshold)}.") +
                    $"\nAccepted audit risk {Percent(e.AcceptedAuditRisk)}. Areas in scope: {string.Join(", ", scope.Select(r => AuditText.Phrase(r.Area)))}." +
                    (e.BusinessRisks.Any(r => r.Significant) ? "\nSignificant business risks: " + string.Join("; ", e.BusinessRisks.Where(r => r.Significant).Select(r => r.Description)) + "." : ""),
            Approach = (rely
                           ? "Control risk is to be reduced below maximum for some areas: tests of controls (transaction authorization, account reconciliations, segregation of duties, IT general controls) are performed together with substantive tests of transactions."
                           : "Control risk is kept at maximum: tests of controls are not performed and the extent of substantive testing is increased accordingly.") +
                       "\n" + approach,
            Timing = e.InterimDate is { } i
                ? $"Hard close: tests of controls, tests of transactions and interim balances as at {Iso(i)}; roll-forward of movements from {Iso(i.AddDays(1))} to {Iso(e.PeriodEnd)}; completion after period end."
                : $"All substantive work on balances as at {Iso(e.PeriodEnd)}; subsequent-period procedures cover {e.Settings.SubsequentPeriodDays} days after period end.",
            Staffing = string.Join("\n", e.Team.Select(t => $"- {t.Name} ({t.User}): {t.Role}")),
            GeneratedBy = User, GeneratedAt = Now,
        };
    }

    private static string Describe(SubstantiveApproach a) => a switch
    {
        SubstantiveApproach.AnalyticalProceduresEmphasis => "controls are strong: rely more on substantive analytical procedures",
        SubstantiveApproach.Combined => "combined analytical procedures and tests of details",
        _ => "controls are weak or not relied on: rely more on tests of details of balances",
    };

    internal static string Percent(Rational fraction) => (fraction * 100).ToDecimalString(1) + "%";
    internal static string Money(Rational amount) => amount.ToDecimalString(2);

    /// <summary>Adds an auditor-defined procedure to the program.</summary>
    public PlannedProcedure AddProcedure(AuditEngagement e, PlannedProcedure procedure)
    {
        if (string.IsNullOrWhiteSpace(procedure?.Description)) throw BadArgument("The procedure needs a description.");
        if (procedure.Step is not (AuditStepId.PerformTestsOfControls or AuditStepId.PerformSubstantiveTestsOfTransactions or AuditStepId.PerformAnalyticalProcedures or AuditStepId.PerformTestsOfDetailsOfBalances))
            throw BadArgument("Procedures belong to the steps of Phase II and Phase III.");
        return Change(e, "procedure.added", procedure.Description, procedure.Step, () =>
        {
            if (e.Step(procedure.Step).IsDone) throw Invalid("The step of this procedure is completed; reopen it first.");
            procedure.IsCustom = true; procedure.Status = ProcedureStatus.Planned;
            e.Program.Add(procedure);
            return procedure;
        });
    }

    // The program is part of the signed plan: a standard (catalogue) procedure can be edited or removed only while
    // the plan step is open; an auditor-defined one while its own step is open.
    private static void EnsureProgramEditable(AuditEngagement e, PlannedProcedure p, string action)
    {
        if (e.Step(p.Step).IsDone) throw Invalid($"The step of this procedure is completed; reopen '{AuditWorkflow.Definition(p.Step).Title}' first.");
        if (p.Test != AuditTest.Custom && e.Step(PlanStep).IsDone)
            throw Invalid($"The audit program has been signed off: a standard procedure can be {action} only while '{AuditWorkflow.Definition(PlanStep).Title}' is open; reopen that step first.");
    }

    /// <summary>
    /// Edits a planned procedure: timing, extent, sample size, description, assertions (and nature, method and area
    /// of an auditor-defined procedure). The callback receives a draft that is validated before it is applied. The
    /// procedure is kept as edited when the program is regenerated. Standard procedures can be edited only while the
    /// plan step ("Develop overall audit plan and audit program") is open, auditor-defined ones while their own step
    /// is open.
    /// </summary>
    public void UpdateProcedure(AuditEngagement e, Guid procedureId, Action<PlannedProcedure> change) =>
        Change(e, "procedure.updated", procedureId.ToString(), null, () =>
        {
            var p = Procedure(e, procedureId);
            if (p.Status != ProcedureStatus.Planned) throw Invalid("Only a planned procedure can be edited.");
            EnsureProgramEditable(e, p, "edited");
            var draft = new PlannedProcedure
            {
                Id = p.Id, Step = p.Step, Area = p.Area, Test = p.Test, Nature = p.Nature, Method = p.Method, Timing = p.Timing, Extent = p.Extent, SampleSize = p.SampleSize,
                Description = p.Description, Assertions = p.Assertions.ToList(), IsCustom = p.IsCustom, Status = p.Status, ResultSummary = p.ResultSummary,
            };
            change(draft);
            if (draft.SampleSize is < 0) throw BadArgument("The sample size cannot be negative.");
            if (string.IsNullOrWhiteSpace(draft.Description)) throw BadArgument("The procedure needs a description.");
            p.Timing = draft.Timing; p.Extent = draft.Extent; p.SampleSize = draft.SampleSize; p.Description = draft.Description; p.Assertions = draft.Assertions ?? new(); p.IsCustom = true;
            if (p.Test == AuditTest.Custom) { p.Nature = draft.Nature; p.Method = draft.Method; p.Area = draft.Area; }
        });

    /// <summary>
    /// Removes a planned procedure from the program. Standard procedures can be removed only while the plan step is
    /// open, auditor-defined ones while their own step is open. Removing a test of controls gives up the reliance
    /// it supports: control risk of the areas it covers goes to maximum (and the plan step cannot be completed while
    /// reliance is planned without it).
    /// </summary>
    public void RemoveProcedure(AuditEngagement e, Guid procedureId) =>
        Change(e, "procedure.removed", procedureId.ToString(), null, () =>
        {
            var p = Procedure(e, procedureId);
            if (p.Status == ProcedureStatus.Performed) throw Invalid("A performed procedure cannot be removed.");
            EnsureProgramEditable(e, p, "removed");
            e.Program.Remove(p);
            if (ProcedureCatalog.Find(p.Test)?.Nature == ProcedureNature.TestOfControls) ReviseControlRisk(e);
        });

    /// <summary>Records that an auditor-performed (manual) procedure was carried out, with a summary of the result.</summary>
    public void CompleteProcedure(AuditEngagement e, Guid procedureId, string resultSummary)
    {
        if (string.IsNullOrWhiteSpace(resultSummary)) throw BadArgument("A result summary is required.");
        var p = Procedure(e, procedureId);
        Change(e, "procedure.performed", $"{p.Test} ({p.Area})", p.Step, () => { Open(e, p.Step); MarkPerformed(p, resultSummary); });
    }

    /// <summary>Reviewer sign-off of a performed procedure by a user other than the one who performed it.</summary>
    public void ReviewProcedure(AuditEngagement e, Guid procedureId)
    {
        var p = Procedure(e, procedureId);
        Change(e, "procedure.reviewed", $"{p.Test} ({p.Area})", p.Step, () =>
        {
            if (p.Status != ProcedureStatus.Performed) throw Invalid("Only a performed procedure can be reviewed.");
            if (p.PerformedBy == User) throw Invalid("The reviewer must differ from the person who performed the procedure.");
            p.ReviewedBy = User; p.ReviewedAt = Now;
        });
    }

    /// <summary>Reviews every performed, not yet reviewed procedure that the current user did not perform; returns how many.</summary>
    public int ReviewAllProcedures(AuditEngagement e) =>
        Change(e, "procedures.reviewed", "", null, () =>
        {
            int n = 0;
            foreach (var p in e.Program.Where(p => p.Status == ProcedureStatus.Performed && p.ReviewedBy is null && p.PerformedBy != User))
            { p.ReviewedBy = User; p.ReviewedAt = Now; n++; }
            return n;
        });

    /// <summary>
    /// Records that a planned procedure could not be performed. This is a limitation of scope: an entry is added to
    /// the scope-limitations register with the given significance. A test of controls that is not performed cannot
    /// support reliance: control risk of the areas it covers is revised to maximum and the extent of the substantive
    /// procedures is recomputed.
    /// </summary>
    public ScopeLimitation MarkProcedureNotPerformed(AuditEngagement e, Guid procedureId, string reason, ScopeSignificance significance, bool imposedByClient = false)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw BadArgument("A reason is required.");
        var p = Procedure(e, procedureId);
        return Change(e, "procedure.not-performed", $"{p.Test} ({p.Area}): {reason}", p.Step, () =>
        {
            Open(e, p.Step);
            if (p.Status == ProcedureStatus.Performed) throw Invalid("The procedure has already been performed.");
            p.Status = ProcedureStatus.NotPerformed; p.NotPerformedReason = reason; p.PerformedBy = User; p.PerformedAt = Now;
            var limitation = new ScopeLimitation { Description = $"{p.Test} ({p.Area}) not performed: {reason}", Area = p.Area, Significance = significance, ImposedByClient = imposedByClient, ProcedureId = p.Id };
            e.ScopeLimitations.Add(limitation);
            if (e.Opinion is not null) { e.Opinion = null; Log(e, "opinion.withdrawn", "the underlying facts changed", ConclusionStep); }
            if (ProcedureCatalog.Find(p.Test)?.Nature == ProcedureNature.TestOfControls) ReviseControlRisk(e);
            return limitation;
        });
    }

    private static PlannedProcedure Procedure(AuditEngagement e, Guid id) =>
        e.Program.FirstOrDefault(p => p.Id == id) ?? throw new AccountingException(ErrorCode.NotFound, "Procedure not found.");

    private void MarkPerformed(PlannedProcedure p, string summary)
    {
        p.Status = ProcedureStatus.Performed; p.PerformedBy = User; p.PerformedAt = Now; p.ResultSummary = summary;
        p.ReviewedBy = null; p.ReviewedAt = null; p.NotPerformedReason = null;
    }

    /// <summary>Loads (replaces) the approved price list used by the pricing-accuracy test.</summary>
    public void LoadPriceList(AuditEngagement e, IEnumerable<ApprovedPrice> prices)
    {
        var list = prices.ToList();
        if (list.Any(p => string.IsNullOrWhiteSpace(p.Item))) throw BadArgument("Every price needs an item name.");
        Change(e, "price-list.loaded", $"{list.Count} item(s)", null, () => e.PriceList = list);
    }

    private Budget? FindBudget(AuditEngagement e)
    {
        var budgets = Book.Collection<Budget>().ToList();
        Budget? Covering(IEnumerable<Budget> list) => list.FirstOrDefault(b => b.NumPeriods > 0 && b.GetPeriodStart(0) <= e.PeriodEnd && b.GetPeriodEnd(b.NumPeriods - 1) >= e.PeriodStart);
        var preferred = Book.Slots.Get<Guid?>(SchedulingModule.DefaultBudgetSlot) is { } id ? budgets.Where(b => b.Id == id) : Enumerable.Empty<Budget>();
        return Covering(preferred) ?? Covering(budgets);
    }
}

/// <summary>Static description of a procedure the module supports.</summary>
/// <param name="Test">The procedure.</param>
/// <param name="Step">The workflow step it belongs to.</param>
/// <param name="Nature">Its nature.</param>
/// <param name="Method">The article's evidence-collection method it applies.</param>
/// <param name="Timing">Default timing.</param>
/// <param name="Sampled">Whether it works on a sample (otherwise the whole population).</param>
/// <param name="Description">What the procedure does.</param>
/// <param name="Assertions">The assertions it addresses.</param>
public sealed record ProcedureSpec(AuditTest Test, AuditStepId Step, ProcedureNature Nature, EvidenceMethod Method, ProcedureTiming Timing,
    bool Sampled, string Description, IReadOnlyList<Assertion> Assertions);

/// <summary>The catalogue of procedures the audit program is generated from.</summary>
public static class ProcedureCatalog
{
    private static readonly Dictionary<AuditTest, ProcedureSpec> Specs = Build().ToDictionary(s => s.Test);

    /// <summary>All procedures.</summary>
    public static IReadOnlyCollection<ProcedureSpec> All => Specs.Values;

    /// <summary>The description of a procedure, or null for <see cref="AuditTest.Custom"/>.</summary>
    public static ProcedureSpec? Find(AuditTest test) => Specs.TryGetValue(test, out var s) ? s : null;

    /// <summary>The tests of details of balances planned for an area.</summary>
    public static IReadOnlyList<AuditTest> TestsOfDetails(AccountArea area) => area switch
    {
        AccountArea.CashAndBank => new[] { AuditTest.BankReconciliationReperformance, AuditTest.BankConfirmation },
        AccountArea.Receivables => new[] { AuditTest.ReceivableConfirmation, AuditTest.AgingAndAllowanceReview, AuditTest.SubsequentReceipts },
        AccountArea.Payables => new[] { AuditTest.UnrecordedLiabilitiesSearch, AuditTest.VendorStatementReconciliation },
        AccountArea.Inventory => new[] { AuditTest.PhysicalCount, AuditTest.CountObservation },
        AccountArea.FixedAssets => new[] { AuditTest.PhysicalCount, AuditTest.AdditionsAndDisposalsVouching, AuditTest.DepreciationRecomputation },
        AccountArea.Investments => new[] { AuditTest.InvestmentValuation },
        AccountArea.None => Array.Empty<AuditTest>(),
        _ => new[] { AuditTest.DetailSampling },
    };

    private static IEnumerable<ProcedureSpec> Build()
    {
        const AuditStepId c = AuditStepId.PerformTestsOfControls, t = AuditStepId.PerformSubstantiveTestsOfTransactions,
            a = AuditStepId.PerformAnalyticalProcedures, d = AuditStepId.PerformTestsOfDetailsOfBalances;
        const ProcedureNature toc = ProcedureNature.TestOfControls, stt = ProcedureNature.SubstantiveTestOfTransactions,
            ap = ProcedureNature.AnalyticalProcedure, tod = ProcedureNature.TestOfDetailsOfBalances;
        const ProcedureTiming end = ProcedureTiming.PeriodEnd, sub = ProcedureTiming.SubsequentPeriod;
        static ProcedureSpec S(AuditTest test, AuditStepId step, ProcedureNature nature, EvidenceMethod method, ProcedureTiming timing, bool sampled, string text, params Assertion[] assertions) =>
            new(test, step, nature, method, timing, sampled, text, assertions);

        yield return S(AuditTest.TransactionAuthorization, c, toc, EvidenceMethod.TestingOfManagementControls, end, false,
            "Transaction authorization: transactions at or above the authorization threshold are approved, by someone other than the person who entered them.", Assertion.Existence, Assertion.Accuracy);
        yield return S(AuditTest.AccountReconciliations, c, toc, EvidenceMethod.TestingOfManagementControls, end, false,
            "Account reconciliations: bank, cash and credit accounts are reconciled up to period end, without old unreconciled items, and the reconciled balance agrees with the statement.", Assertion.Existence, Assertion.Completeness);
        yield return S(AuditTest.SegregationOfDuties, c, toc, EvidenceMethod.TestingOfManagementControls, end, false,
            "Segregation of duties: entering and approving, maintaining vendors or customers and posting their documents and payments, and recording and reconciling are done by different users.", Assertion.Existence);
        yield return S(AuditTest.ITGeneralControls, c, toc, EvidenceMethod.TestingOfManagementControls, end, false,
            "IT general controls: period locking, changes to prior-period or read-only transactions in the journal, journal continuity, entries in closed periods, backdated and unusual entries.", Assertion.Accuracy, Assertion.Cutoff);

        yield return S(AuditTest.PostingChecking, t, stt, EvidenceMethod.PostingChecking, end, true,
            "Posting checking: each sampled document is posted to accounts consistent with the document; no entries sit in imbalance or orphan accounts.", Assertion.Classification);
        yield return S(AuditTest.CastingChecking, t, stt, EvidenceMethod.CastingChecking, end, false,
            "Casting checking: re-add every journal entry, every ledger account and every document and compare with the reported balances and totals.", Assertion.Accuracy);
        yield return S(AuditTest.Recomputation, t, stt, EvidenceMethod.Recomputation, end, true,
            "Re-computation: extensions, discounts and taxes of sampled invoices and bills are recomputed and compared with the amounts posted.", Assertion.Accuracy);
        yield return S(AuditTest.PricingAccuracy, t, stt, EvidenceMethod.Inspection, end, true,
            "Pricing accuracy: unit prices on sampled sales invoices are compared with the approved price list.", Assertion.Accuracy);
        yield return S(AuditTest.Cutoff, t, stt, EvidenceMethod.Inspection, end, false,
            "Cutoff: documents near period end are recorded in the period their document date belongs to.", Assertion.Cutoff);
        yield return S(AuditTest.DuplicateDetection, t, stt, EvidenceMethod.Inspection, end, false,
            "Duplicate detection: payments and documents with the same payee, amount and date or number.", Assertion.Existence);
        yield return S(AuditTest.SequenceCompleteness, t, stt, EvidenceMethod.Inspection, end, false,
            "Completeness of sequences: gaps in invoice and cheque numbers.", Assertion.Completeness);
        yield return S(AuditTest.Vouching, t, stt, EvidenceMethod.Vouching, end, true,
            "Vouching: sampled ledger transactions are supported by a document reference.", Assertion.Existence);
        yield return S(AuditTest.Tracing, t, stt, EvidenceMethod.Inspection, end, true,
            "Tracing: sampled documents are followed into the ledger; documents of the period that were never posted are identified.", Assertion.Completeness);

        yield return S(AuditTest.PeriodComparison, a, ap, EvidenceMethod.Inspection, end, false,
            "Comparison of the current period with the prior period by account, with an expectation, a threshold and explanations for fluctuations.", Assertion.Completeness, Assertion.Accuracy);
        yield return S(AuditTest.BudgetComparison, a, ap, EvidenceMethod.Inspection, end, false,
            "Comparison of actual income and expenses with the budget.", Assertion.Completeness, Assertion.Accuracy);
        yield return S(AuditTest.CommonSizeAnalysis, a, ap, EvidenceMethod.Inspection, end, false,
            "Common-size analysis: each area as a percentage of total assets or revenue, compared with the prior period.", Assertion.Classification);
        yield return S(AuditTest.RatioAnalysis, a, ap, EvidenceMethod.Recomputation, end, false,
            "Ratio analysis: liquidity, gross margin, receivable and payable turnover and days, debt to equity, expense ratio.", Assertion.Valuation);
        yield return S(AuditTest.MonthlyTrend, a, ap, EvidenceMethod.Inspection, end, false,
            "Monthly trend of income and expense accounts; outlier months are flagged.", Assertion.Cutoff, Assertion.Completeness);

        yield return S(AuditTest.BankReconciliationReperformance, d, tod, EvidenceMethod.BankReconciliation, end, false,
            "Re-perform the bank reconciliation of every bank account against the bank statement.", Assertion.Existence, Assertion.Completeness);
        yield return S(AuditTest.BankConfirmation, d, tod, EvidenceMethod.Confirmation, end, false,
            "Obtain bank confirmations of balances.", Assertion.Existence, Assertion.RightsAndObligations);
        yield return S(AuditTest.ReceivableConfirmation, d, tod, EvidenceMethod.Confirmation, end, true,
            "Confirm receivable balances with a sample of customers and investigate differences.", Assertion.Existence, Assertion.Accuracy);
        yield return S(AuditTest.AgingAndAllowanceReview, d, tod, EvidenceMethod.Recomputation, end, false,
            "Review the aging of receivables and recompute the allowance for doubtful accounts.", Assertion.Valuation);
        yield return S(AuditTest.SubsequentReceipts, d, tod, EvidenceMethod.TracingInSubsequentPeriod, sub, false,
            "Subsequent receipts: trace receivables open at period end to cash received in the subsequent period.", Assertion.Existence, Assertion.Valuation);
        yield return S(AuditTest.UnrecordedLiabilitiesSearch, d, tod, EvidenceMethod.TracingInSubsequentPeriod, sub, false,
            "Search for unrecorded liabilities: payments and bills of the subsequent period that belong to the audited period.", Assertion.Completeness);
        yield return S(AuditTest.VendorStatementReconciliation, d, tod, EvidenceMethod.VerificationOfAssetsAndLiabilities, end, false,
            "Reconcile vendor statements with the payable balances.", Assertion.Completeness, Assertion.Accuracy);
        yield return S(AuditTest.PhysicalCount, d, tod, EvidenceMethod.PhysicalExaminationAndCount, end, false,
            "Physical examination and count: count sheets compared with the book.", Assertion.Existence);
        yield return S(AuditTest.AdditionsAndDisposalsVouching, d, tod, EvidenceMethod.Vouching, end, false,
            "Vouch additions and disposals of the period to supporting documents.", Assertion.Existence, Assertion.RightsAndObligations);
        yield return S(AuditTest.DepreciationRecomputation, d, tod, EvidenceMethod.Recomputation, end, false,
            "Recompute depreciation and compare with the amount recorded.", Assertion.Valuation, Assertion.Accuracy);
        yield return S(AuditTest.InvestmentValuation, d, tod, EvidenceMethod.VerificationOfAssetsAndLiabilities, end, false,
            "Verify existence and valuation of investments against the price database and the lots.", Assertion.Existence, Assertion.Valuation);
        yield return S(AuditTest.DetailSampling, d, tod, EvidenceMethod.Inspection, end, true,
            "Select a sample of items from the account balances and obtain hard evidence (invoices, statements, contracts).", Assertion.Existence, Assertion.Accuracy);
        yield return S(AuditTest.YearEndScrutiny, d, tod, EvidenceMethod.YearEndScrutiny, end, false,
            "Year-end scrutiny of unusual journal entries around period end.", Assertion.Cutoff, Assertion.Existence);
        yield return S(AuditTest.RollForward, d, tod, EvidenceMethod.Vouching, end, false,
            "Roll-forward: reconcile the balances audited at the interim date with period end and vouch the significant movements of the roll-forward period.", Assertion.Completeness, Assertion.Accuracy, Assertion.Existence);
        yield return S(AuditTest.CountObservation, d, tod, EvidenceMethod.Observation, end, false,
            "Observe the client's physical inventory count: attend the count, observe the counting procedures and perform test counts.", Assertion.Existence, Assertion.Completeness);
    }
}

/// <summary>Standard checklists and wording.</summary>
internal static class Templates
{
    private static ChecklistItem Q(string key, string question, ChecklistAnswer expected = ChecklistAnswer.Yes) => new() { Key = key, Question = question, Expected = expected };

    public static List<UnderstandingEntry> Understanding() => new()
    {
        new() { Area = UnderstandingArea.ExternalEnvironment, Question = "What industry, regulatory and other external factors affect the entity?" },
        new() { Area = UnderstandingArea.ReportingFramework, Question = "Which financial reporting framework applies and how does the entity apply it?" },
        new() { Area = UnderstandingArea.NatureOfTheEntity, Question = "What are the entity's operations, ownership, governance, investments and financing?" },
        new() { Area = UnderstandingArea.AccountingPolicies, Question = "Which accounting policies has the entity selected, and are they appropriate and consistently applied?" },
        new() { Area = UnderstandingArea.ObjectivesStrategiesAndRelatedBusinessRisks, Question = "What are the entity's objectives and strategies and the related business risks?" },
        new() { Area = UnderstandingArea.MeasurementAndReviewOfFinancialPerformance, Question = "How does management measure and review financial performance?" },
        new() { Area = UnderstandingArea.InternalControlRelevantToTheAudit, Question = "Which internal controls are relevant to the audit?" },
    };

    public static List<ChecklistItem> Acceptance() => new()
    {
        Q("integrity", "Is management's integrity satisfactory (background, predecessor auditor inquiries)?"),
        Q("competence", "Does the firm have the competence, resources and time to perform the engagement?"),
        Q("ethics", "Can the firm and the team comply with ethical and independence requirements?"),
        Q("framework", "Is the financial reporting framework to be applied acceptable?"),
        Q("preconditions", "Does management acknowledge its responsibility for the financial statements, internal control and access to information?"),
        Q("fees", "Are the audit fees and other commercial relationships such that they do not compromise objectivity?"),
    };

    public static List<ChecklistItem> SubsequentEvents() => new()
    {
        Q("minutes", "Have minutes of meetings held after period end been read?"),
        Q("inquiry", "Has management been asked about events after period end that may require adjustment or disclosure?"),
        Q("interim", "Have the latest interim figures after period end been read?"),
        Q("adjusting", "Are there events after period end that require adjustment or disclosure but were not reflected?", ChecklistAnswer.No),
    };

    public static List<ChecklistItem> GoingConcern() => new()
    {
        Q("assessment", "Has management assessed the entity's ability to continue as a going concern?"),
        Q("indicators", "Are there events or conditions that cast significant doubt on the going-concern assumption?", ChecklistAnswer.No),
        Q("disclosure", "Are going-concern disclosures adequate?"),
    };

    public static List<ChecklistItem> ManagementRepresentations() => new()
    {
        Q("letter", "Has a signed management representation letter been obtained, dated as of the auditor's report?"),
        Q("responsibility", "Does management confirm its responsibility for the financial statements and for internal control?"),
        Q("completeness", "Does management confirm that all records and all transactions were made available and recorded?"),
        Q("uncorrected", "Does management confirm that uncorrected misstatements are immaterial, individually and in aggregate?"),
        Q("fraud", "Has management disclosed all known or suspected fraud and non-compliance with laws and regulations?"),
    };

    public static string IndependenceStatement(AuditEngagement e) =>
        $"I declare that, to the best of my knowledge and belief, there have been no contraventions of the auditor independence requirements in relation to the audit of {e.ClientName}, " +
        "and no contraventions of any applicable code of professional conduct in relation to the audit.";
}
