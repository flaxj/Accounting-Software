using System.Globalization;
using System.Runtime.CompilerServices;
using AccountingSoftware.Business;
using AccountingSoftware.Core;

namespace AccountingSoftware.Audit;

/// <summary>
/// Facade of the Audit module: a financial audit following the stages of the Wikipedia article "Financial audit".
/// One instance per book (<c>book.Audit()</c>). Every change goes through this service, which enforces the
/// phase/step workflow, sign-off rules and the lock after issuing, and writes the engagement's audit trail with the
/// kernel's current user. The service reads the ledger and never modifies it. Like the kernel it is not thread-safe:
/// call it inside <c>book.Execute(user, ...)</c> / <c>book.Read(...)</c>.
/// </summary>
public sealed partial class AuditService
{
    private static readonly ConditionalWeakTable<Book, AuditService> Services = new();

    /// <summary>The service of a book.</summary>
    public static AuditService For(Book book)
    {
        ArgumentNullException.ThrowIfNull(book);
        AuditModule.Register();
        return Services.GetValue(book, b => new AuditService(b));
    }

    private AuditService(Book book) => Book = book;

    /// <summary>The book being audited.</summary>
    public Book Book { get; }
    /// <summary>All engagements stored in the book.</summary>
    public EntityCollection<AuditEngagement> Engagements => Book.Collection<AuditEngagement>();

    private BusinessService Biz => Book.Business();
    private string User => Book.CurrentUser;
    private DateTimeOffset Now => Book.Clock.Now;
    private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static AccountingException Invalid(string message) => new(ErrorCode.InvalidState, message);
    private static AccountingException BadArgument(string message) => new(ErrorCode.InvalidArgument, message);

    // ------------------------------------------------------------------------------------------ engagement

    /// <summary>
    /// Creates an engagement for a period of the book. The current user becomes the lead auditor (engagement
    /// partner). The comparative period defaults to the same number of days immediately before the period.
    /// </summary>
    public AuditEngagement CreateEngagement(string clientName, DateOnly periodStart, DateOnly periodEnd,
        string? reportingFramework = null, ReportingBasis basis = ReportingBasis.InternationalAccountingStandards)
    {
        if (string.IsNullOrWhiteSpace(clientName)) throw BadArgument("The client name is required.");
        if (periodEnd < periodStart) throw BadArgument("The period end is before the period start.");
        Book.EnsureWritable();
        var e = new AuditEngagement
        {
            ClientName = clientName.Trim(), PeriodStart = periodStart, PeriodEnd = periodEnd, ReportingBasis = basis,
            PriorPeriodEnd = periodStart.AddDays(-1),
            PriorPeriodStart = PriorStart(periodStart, periodEnd),
            LeadAuditor = User, Addressee = "The members of " + clientName.Trim(),
        };
        if (reportingFramework is not null) e.ReportingFramework = reportingFramework;
        else if (basis == ReportingBasis.CashBasis) e.ReportingFramework = "the cash basis of accounting";
        e.Team.Add(new TeamMember { User = User, Name = User, Role = TeamRole.EngagementPartner });
        e.Steps = AuditWorkflow.Steps.Select(d => new AuditStep { Step = d.Step }).ToList();
        e.Understanding = Templates.Understanding();
        e.Acceptance.Checklist = Templates.Acceptance();
        e.SubsequentEvents = Templates.SubsequentEvents();
        e.GoingConcern = Templates.GoingConcern();
        e.ManagementRepresentations = Templates.ManagementRepresentations();
        RefreshAreas(e);
        Log(e, "engagement.created", $"{e.ClientName} {Iso(periodStart)}..{Iso(periodEnd)}", null);
        return Engagements.Add(e);
    }

    private static DateOnly PriorStart(DateOnly start, DateOnly end)
    {
        // whole months: go back the same number of months; otherwise the same number of days
        int months = (end.Year - start.Year) * 12 + end.Month - start.Month + 1;
        bool whole = start.Day == 1 && end.AddDays(1).Day == 1;
        return whole ? start.AddMonths(-months) : start.AddDays(-(end.DayNumber - start.DayNumber + 1));
    }

    /// <summary>
    /// Changes the header data of an engagement (client name, addressee, firm, regulator, framework, standards,
    /// periods, interim date, seed). The callback receives a detached <see cref="EngagementHeader"/>; it is validated
    /// before anything is applied, and the changed fields are written to the audit trail. Dates that the work
    /// depends on are gated by the workflow: the audited period can change only while "Set materiality ..." is not
    /// completed (re-open it first), and a change voids materiality and all work performed for the old period (test
    /// results, findings, samples, confirmations ... are cleared, procedures return to planned, the opinion is
    /// withdrawn); the interim date and the seed only while the plan step is not completed; the comparative period
    /// only while the analytical procedures are not completed (their results are cleared).
    /// </summary>
    public void UpdateEngagement(AuditEngagement e, Action<EngagementHeader> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        Guard(e);
        var old = EngagementHeader.From(e);
        var h = EngagementHeader.From(e);
        change(h);
        if (string.IsNullOrWhiteSpace(h.ClientName)) throw BadArgument("The client name is required.");
        if (h.PeriodEnd < h.PeriodStart) throw BadArgument("The period end is before the period start.");
        bool period = h.PeriodStart != old.PeriodStart || h.PeriodEnd != old.PeriodEnd;
        bool prior = h.PriorPeriodStart != old.PriorPeriodStart || h.PriorPeriodEnd != old.PriorPeriodEnd;
        if (period && !prior && old.PriorPeriodEnd == old.PeriodStart.AddDays(-1) && old.PriorPeriodStart == PriorStart(old.PeriodStart, old.PeriodEnd))
        {
            // the comparative period was the default one: it follows the audited period
            h.PriorPeriodEnd = h.PeriodStart.AddDays(-1); h.PriorPeriodStart = PriorStart(h.PeriodStart, h.PeriodEnd); prior = true;
        }
        if (h.PriorPeriodEnd < h.PriorPeriodStart) throw BadArgument("The comparative period ends before it starts.");
        if (h.InterimDate is { } i && (i < h.PeriodStart || i >= h.PeriodEnd)) throw BadArgument("The interim date must lie inside the period, before its end.");
        void Gate(bool changed, AuditStepId step, string what)
        {
            if (changed && e.Step(step).IsDone)
                throw Invalid($"{what} cannot be changed after '{AuditWorkflow.Definition(step).Title}' is completed; reopen that step first.");
        }
        Gate(period, AuditStepId.SetMaterialityAndAssessAcceptedAuditRiskAndInherentRisk, "The audited period");
        Gate(h.InterimDate != old.InterimDate, AuditStepId.DevelopOverallAuditPlanAndAuditProgram, "The interim date");
        Gate(h.Seed != old.Seed, AuditStepId.DevelopOverallAuditPlanAndAuditProgram, "The sampling seed");
        Gate(prior && !period, AuditStepId.PerformAnalyticalProcedures, "The comparative period");

        var changes = new List<string>();
        static string Show<T>(T value) => value switch { null => "", DateOnly d => Iso(d), _ => value.ToString() ?? "" };
        void Note<T>(string name, T before, T after) { if (!EqualityComparer<T>.Default.Equals(before, after)) changes.Add($"{name}: '{Show(before)}' -> '{Show(after)}'"); }
        Note(nameof(h.ClientName), old.ClientName, h.ClientName); Note(nameof(h.Addressee), old.Addressee, h.Addressee); Note(nameof(h.AuditFirm), old.AuditFirm, h.AuditFirm);
        Note(nameof(h.Regulator), old.Regulator, h.Regulator); Note(nameof(h.ReportingFramework), old.ReportingFramework, h.ReportingFramework);
        Note(nameof(h.ReportingBasis), old.ReportingBasis, h.ReportingBasis); Note(nameof(h.AuditingStandards), old.AuditingStandards, h.AuditingStandards);
        Note(nameof(h.PeriodStart), old.PeriodStart, h.PeriodStart); Note(nameof(h.PeriodEnd), old.PeriodEnd, h.PeriodEnd); Note(nameof(h.InterimDate), old.InterimDate, h.InterimDate);
        Note(nameof(h.PriorPeriodStart), old.PriorPeriodStart, h.PriorPeriodStart); Note(nameof(h.PriorPeriodEnd), old.PriorPeriodEnd, h.PriorPeriodEnd); Note(nameof(h.Seed), old.Seed, h.Seed);
        if (changes.Count == 0) return;
        // the report prints the header: under a signed conclusion nothing changes until that step is re-opened
        if (e.Step(ConclusionStep).Status == StepStatus.Completed)
            throw Invalid("The overall conclusion has been signed off; reopen 'Accumulate evidence and form an overall conclusion' first.");
        Change(e, "engagement.updated", string.Join("; ", changes), null, () =>
        {
            e.ClientName = h.ClientName.Trim(); e.Addressee = h.Addressee ?? ""; e.AuditFirm = h.AuditFirm ?? ""; e.Regulator = h.Regulator ?? "";
            e.ReportingFramework = h.ReportingFramework ?? ""; e.ReportingBasis = h.ReportingBasis; e.AuditingStandards = h.AuditingStandards ?? "";
            e.PeriodStart = h.PeriodStart; e.PeriodEnd = h.PeriodEnd; e.InterimDate = h.InterimDate;
            e.PriorPeriodStart = h.PriorPeriodStart; e.PriorPeriodEnd = h.PriorPeriodEnd; e.Seed = h.Seed;
            if (h.InterimDate != old.InterimDate) { e.InterimBalances.Clear(); e.RollForward.Clear(); }
            if (period) InvalidatePeriodWork(e);
            else if (prior) ResetProcedures(e, new[] { AuditTest.PeriodComparison, AuditTest.CommonSizeAnalysis, AuditTest.RatioAnalysis }, "The comparative period changed; run the procedure again.");
            // a formed (not yet signed) opinion rests on the old header only when periods moved
            if ((period || prior) && e.Opinion is not null) { e.Opinion = null; Log(e, "opinion.withdrawn", "the period of the engagement changed", ConclusionStep); }
        });
    }

    // The audited period changed: everything computed for the old period is void.
    private void InvalidatePeriodWork(AuditEngagement e)
    {
        e.Materiality = null;
        e.TestResults.Clear(); e.Findings.Clear(); e.Analytics.Clear(); e.BankReconciliations.Clear(); e.Confirmations.Clear(); e.ConfirmationSelections.Clear();
        e.VendorStatements.Clear(); e.CountSheets.Clear(); e.DepreciationChecks.Clear(); e.DetailSamples.Clear(); e.RollForward.Clear(); e.InterimBalances.Clear();
        e.Misstatements.RemoveAll(m => m.SourceFindingId is not null || (m.Type == MisstatementType.Projected && m.SourceTest is not null));
        e.ScopeLimitations.RemoveAll(s => s.ProcedureId is not null || s.ConfirmationId is not null);
        foreach (var p in e.Program.Where(p => p.Status != ProcedureStatus.Planned))
        {
            p.Status = ProcedureStatus.Planned; p.PerformedBy = null; p.PerformedAt = null; p.ReviewedBy = null; p.ReviewedAt = null; p.NotPerformedReason = null;
            p.ResultSummary = "The audited period changed; perform the procedure again.";
        }
        foreach (var r in e.RiskAssessments)
        {
            if (r.PlanToRelyOnControls) r.RevisedControlRisk = null;
            r.LikelihoodOfMisstatement = null; r.LikelihoodOverridden = false; r.LikelihoodRationale = "";
        }
        RefreshAreas(e); RecomputeRisk(e);
        Log(e, "work.invalidated", "the audited period changed: materiality, test results, findings, samples and confirmations were cleared", null);
    }

    // Results of the given automated procedures are stale: remove them and put the procedures back to planned.
    private static void ResetProcedures(AuditEngagement e, IReadOnlyCollection<AuditTest> tests, string note)
    {
        e.TestResults.RemoveAll(r => tests.Contains(r.Test));
        foreach (var p in e.Program.Where(p => tests.Contains(p.Test) && p.Status == ProcedureStatus.Performed))
        {
            p.Status = ProcedureStatus.Planned; p.PerformedBy = null; p.PerformedAt = null; p.ReviewedBy = null; p.ReviewedAt = null; p.ResultSummary = note;
        }
    }

    // Which automated procedures each setting feeds.
    private static readonly Dictionary<string, AuditTest[]> SettingUsers = new()
    {
        [nameof(AuditSettings.AuthorizationThreshold)] = new[] { AuditTest.TransactionAuthorization },
        [nameof(AuditSettings.TolerableDeviationRate)] = new[] { AuditTest.TransactionAuthorization, AuditTest.AccountReconciliations, AuditTest.SegregationOfDuties, AuditTest.ITGeneralControls },
        [nameof(AuditSettings.ReconciliationGraceDays)] = new[] { AuditTest.AccountReconciliations },
        [nameof(AuditSettings.OldUnreconciledItemDays)] = new[] { AuditTest.AccountReconciliations },
        [nameof(AuditSettings.BackdatingDays)] = new[] { AuditTest.ITGeneralControls },
        [nameof(AuditSettings.RoundAmountUnit)] = new[] { AuditTest.ITGeneralControls, AuditTest.YearEndScrutiny },
        [nameof(AuditSettings.RoundAmountMinimum)] = new[] { AuditTest.ITGeneralControls, AuditTest.YearEndScrutiny },
        [nameof(AuditSettings.Holidays)] = new[] { AuditTest.ITGeneralControls, AuditTest.YearEndScrutiny },
        [nameof(AuditSettings.CutoffDays)] = new[] { AuditTest.Cutoff },
        [nameof(AuditSettings.VouchingMinimumAmount)] = new[] { AuditTest.Vouching },
        [nameof(AuditSettings.AnalyticsThresholdPercent)] = new[] { AuditTest.PeriodComparison, AuditTest.BudgetComparison, AuditTest.MonthlyTrend },
        [nameof(AuditSettings.CommonSizeThresholdPoints)] = new[] { AuditTest.CommonSizeAnalysis },
        [nameof(AuditSettings.RatioThresholdPercent)] = new[] { AuditTest.RatioAnalysis },
        [nameof(AuditSettings.TrendOutlierFactor)] = new[] { AuditTest.MonthlyTrend },
        [nameof(AuditSettings.CostOfSalesAccountIds)] = new[] { AuditTest.RatioAnalysis },
        [nameof(AuditSettings.AllowanceAccountIds)] = new[] { AuditTest.AgingAndAllowanceReview },
        [nameof(AuditSettings.AllowanceRates)] = new[] { AuditTest.AgingAndAllowanceReview },
        [nameof(AuditSettings.SubsequentPeriodDays)] = new[] { AuditTest.SubsequentReceipts, AuditTest.UnrecordedLiabilitiesSearch },
        [nameof(AuditSettings.YearEndScrutinyDays)] = new[] { AuditTest.YearEndScrutiny },
        [nameof(AuditSettings.StalePriceDays)] = new[] { AuditTest.InvestmentValuation },
    };

    /// <summary>
    /// Changes the parameters of the automated procedures. The callback receives a copy that is validated before it
    /// replaces the settings; the names of the changed settings go to the audit trail. A setting that feeds a
    /// procedure which has already produced a result cannot be changed once the step of that procedure is completed
    /// (re-open the step first); while the step is open the stale result is removed and the procedure returns to
    /// planned, so it must be run again with the new setting.
    /// </summary>
    public void UpdateSettings(AuditEngagement e, Action<AuditSettings> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        Guard(e);
        static string Json(object? value) => System.Text.Json.JsonSerializer.Serialize(value, BookSerializer.JsonOptions);
        var copy = System.Text.Json.JsonSerializer.Deserialize<AuditSettings>(Json(e.Settings), BookSerializer.JsonOptions)!;
        change(copy);
        if (copy.TolerableDeviationRate.IsNegative || copy.TolerableDeviationRate >= Rational.One) throw BadArgument("The tolerable deviation rate must be a fraction of at least 0 and below 1.");
        if (copy.ReconciliationGraceDays < 0 || copy.OldUnreconciledItemDays < 0 || copy.BackdatingDays < 0 || copy.CutoffDays < 0 || copy.SubsequentPeriodDays < 0 || copy.YearEndScrutinyDays < 0 || copy.StalePriceDays < 0)
            throw BadArgument("Day counts cannot be negative.");
        if (copy.RoundAmountUnit.IsNegative || copy.RoundAmountMinimum.IsNegative || copy.AuthorizationThreshold is { IsNegative: true } || copy.VouchingMinimumAmount is { IsNegative: true })
            throw BadArgument("Amounts cannot be negative.");
        if (copy.AnalyticsThresholdPercent.IsNegative || copy.CommonSizeThresholdPoints.IsNegative || copy.RatioThresholdPercent.IsNegative || !copy.TrendOutlierFactor.IsPositive)
            throw BadArgument("Thresholds cannot be negative and the trend outlier factor must be positive.");
        if (copy.AllowanceRates.Any(r => r.IsNegative || r > 100)) throw BadArgument("Allowance rates are percentages between 0 and 100.");

        var changed = typeof(AuditSettings).GetProperties().Where(p => Json(p.GetValue(e.Settings)) != Json(p.GetValue(copy))).Select(p => p.Name).ToList();
        if (changed.Count == 0) return;
        var stale = new HashSet<AuditTest>();
        foreach (var name in changed)
        {
            foreach (var test in SettingUsers.TryGetValue(name, out var users) ? users : Array.Empty<AuditTest>())
            {
                if (!e.TestResults.Any(r => r.Test == test)) continue;
                var step = ProcedureCatalog.Find(test)!.Step;
                if (e.Step(step).IsDone)
                    throw Invalid($"Setting {name} feeds {test}, which has been performed, and '{AuditWorkflow.Definition(step).Title}' is completed; reopen that step first.");
                stale.Add(test);
            }
            const AuditStepId materiality = AuditStepId.SetMaterialityAndAssessAcceptedAuditRiskAndInherentRisk;
            if (name == nameof(AuditSettings.IncomeTaxAccountIds) && e.Materiality?.Benchmark == MaterialityBenchmark.PreTaxIncome && e.Step(materiality).IsDone)
                throw Invalid($"Setting {name} feeds the materiality benchmark and '{AuditWorkflow.Definition(materiality).Title}' is completed; reopen that step first.");
        }
        Change(e, "settings.updated", string.Join(", ", changed) + (stale.Count > 0 ? "; to be run again: " + string.Join(", ", stale.OrderBy(t => t)) : ""), null, () =>
        {
            e.Settings = copy;
            if (stale.Count > 0)
            {
                ResetProcedures(e, stale, "A setting of this procedure changed; run it again.");
                ReviseControlRisk(e);
            }
            else RecomputeRisk(e);
        });
    }

    /// <summary>
    /// Hands the engagement over to another lead auditor (engagement partner). Only the current lead auditor can do
    /// this; the new one must be on the team. A formed opinion is withdrawn (under a signed conclusion the call is
    /// refused: re-open that step first), and the new lead auditor has to make the independence declaration again
    /// (<see cref="DeclareIndependence"/>) before the report can be issued.
    /// </summary>
    public void ChangeLeadAuditor(AuditEngagement e, string user)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (string.IsNullOrWhiteSpace(user)) throw BadArgument("The user name is required.");
        Change(e, "lead-auditor.changed", $"{e.LeadAuditor} -> {user}", null, () =>
        {
            if (User != e.LeadAuditor) throw Invalid("Only the lead auditor can hand the engagement over to another lead auditor.");
            if (user == e.LeadAuditor) throw Invalid($"'{user}' is already the lead auditor.");
            var member = e.Team.FirstOrDefault(t => t.User == user) ?? throw Invalid($"User '{user}' is not a member of the engagement team.");
            TouchConclusion(e);
            e.LeadAuditor = user; member.Role = TeamRole.EngagementPartner;
        });
    }

    /// <summary>Adds a team member (or changes the role of an existing one).</summary>
    public void AddTeamMember(AuditEngagement e, string user, TeamRole role, string? name = null)
    {
        if (string.IsNullOrWhiteSpace(user)) throw BadArgument("The user name is required.");
        Change(e, "team.added", $"{user} as {role}", null, () =>
        {
            var m = e.Team.FirstOrDefault(t => t.User == user);
            if (m is null) e.Team.Add(m = new TeamMember { User = user });
            m.Role = role; m.Name = name ?? (m.Name.Length > 0 ? m.Name : user);
        });
    }

    /// <summary>Removes a team member; the lead auditor cannot be removed.</summary>
    public void RemoveTeamMember(AuditEngagement e, string user)
    {
        if (user == e.LeadAuditor) throw Invalid("The lead auditor cannot be removed from the team.");
        Change(e, "team.removed", user, null, () => e.Team.RemoveAll(t => t.User == user));
    }

    /// <summary>Assigns an account and its descendants to an audit area (overrides the default mapping); <see cref="AccountArea.None"/> removes the override.</summary>
    public void AssignArea(AuditEngagement e, Account account, AccountArea area) =>
        Change(e, "area.assigned", $"{account.FullName} -> {area}", null, () =>
        {
            e.AreaAssignments.RemoveAll(a => a.AccountId == account.Id);
            if (area != AccountArea.None) e.AreaAssignments.Add(new AreaAssignment { AccountId = account.Id, Area = area });
            RefreshAreas(e); RecomputeRisk(e);
        });

    /// <summary>The audit area of an account in this engagement.</summary>
    public AccountArea AreaOf(AuditEngagement e, Account account) => FinancialData.AreaOf(e, account);

    /// <summary>Financial figures of the engagement period from kernel balances.</summary>
    public FinancialSnapshot GetFinancials(AuditEngagement e) => FinancialData.Current(Book, e);
    /// <summary>Financial figures of the comparative period.</summary>
    public FinancialSnapshot GetPriorFinancials(AuditEngagement e) => FinancialData.Prior(Book, e);

    // ------------------------------------------------------------------------------------------ plumbing

    private void Guard(AuditEngagement e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.IsLocked) throw new AccountingException(ErrorCode.ReadOnly, "The audit report has been issued; the engagement is locked.");
        Book.EnsureWritable();
        if (!e.Team.Any(t => t.User == User))
            throw Invalid($"User '{User}' is not a member of the engagement team.");
    }

    private void Change(AuditEngagement e, string action, string detail, AuditStepId? step, Action work) =>
        Change<object?>(e, action, detail, step, () => { work(); return null; });

    private T Change<T>(AuditEngagement e, string action, string detail, AuditStepId? step, Func<T> work)
    {
        Guard(e);
        var result = work();
        Log(e, action, detail, step);
        if (Engagements.Contains(e.Id)) Engagements.Update(e);
        return result;
    }

    private void Log(AuditEngagement e, string action, string detail, AuditStepId? step)
    {
        e.Trail.Add(new AuditTrailEntry { Sequence = e.Trail.Count + 1, At = Now, User = User, Action = action, Detail = detail, Step = step });
        Book.Journal.RecordEvent(AuditModule.JournalCategory, detail.Length > 0 ? $"{action}: {detail}" : action, e.Id, step?.ToString());
    }

    /// <summary>The audit trail of the engagement: who did what and when.</summary>
    public IReadOnlyList<AuditTrailEntry> GetAuditTrail(AuditEngagement e) => e.Trail;

    // ------------------------------------------------------------------------------------------ workflow

    /// <summary>Why a step cannot be started (or worked on) now; empty when it can.</summary>
    public IReadOnlyList<string> GetBlockers(AuditEngagement e, AuditStepId step)
    {
        var issues = new List<string>();
        if (e.IsLocked) issues.Add("The engagement is locked.");
        foreach (var pre in AuditWorkflow.Definition(step).Prerequisites)
            if (!e.Step(pre).IsDone) issues.Add($"Step '{AuditWorkflow.Definition(pre).Title}' must be completed first.");
        return issues;
    }

    /// <summary>Starts a step. All its prerequisites must be completed or not applicable.</summary>
    public AuditStep StartStep(AuditEngagement e, AuditStepId step) =>
        Change(e, "step.opened", step.ToString(), step, () => Open(e, step));

    // Returns the step in progress, starting it when needed; every operation that belongs to a step calls this.
    private AuditStep Open(AuditEngagement e, AuditStepId id)
    {
        var s = e.Step(id);
        if (s.Status == StepStatus.Completed) throw Invalid($"Step '{AuditWorkflow.Definition(id).Title}' is completed; reopen it to change its work.");
        if (s.Status == StepStatus.NotApplicable) throw Invalid($"Step '{AuditWorkflow.Definition(id).Title}' is marked not applicable; reopen it first.");
        var blockers = GetBlockers(e, id);
        if (blockers.Count > 0) throw Invalid(string.Join(" ", blockers));
        if (s.Status == StepStatus.NotStarted)
        {
            s.Status = StepStatus.InProgress; s.StartedBy = User; s.StartedAt = Now;
            Log(e, "step.started", id.ToString(), id);
        }
        return s;
    }

    /// <summary>What still has to be done before a step can be completed; empty when it is ready for the preparer's sign-off.</summary>
    public IReadOnlyList<string> GetCompletionIssues(AuditEngagement e, AuditStepId step)
    {
        var issues = new List<string>(GetBlockers(e, step));
        var scope = e.RiskAssessments.Where(r => r.InScope).ToList();
        void Procedures()
        {
            foreach (var p in e.Program.Where(p => p.Step == step && p.Status == ProcedureStatus.Planned))
                issues.Add($"Planned procedure not performed: {p.Test} ({p.Area}).");
        }
        switch (step)
        {
            case AuditStepId.AcceptClientAndPerformInitialPlanning:
                issues.AddRange(ChecklistIssues(e.Acceptance.Checklist, "Acceptance checklist"));
                if (!e.Acceptance.EngagementLetterSigned) issues.Add("The engagement letter is not signed.");
                if (!e.Independence.Declared) issues.Add("The independence declaration has not been made.");
                else if (e.Independence.Impaired && e.Independence.Statement == Templates.IndependenceStatement(e))
                    issues.Add("The independence declaration states that there were no contraventions although a significant threat has no safeguard; record a safeguard or declare again with a statement that discloses the threat.");
                if (!e.Acceptance.Accepted) issues.Add("The client has not been accepted.");
                break;
            case AuditStepId.UnderstandClientBusinessAndIndustry:
                foreach (var u in e.Understanding.Where(u => string.IsNullOrWhiteSpace(u.Response))) issues.Add($"Understanding not documented: {u.Area}.");
                break;
            case AuditStepId.AssessClientBusinessRisk:
                foreach (var r in e.BusinessRisks.Where(r => r.Significant && string.IsNullOrWhiteSpace(r.Response))) issues.Add($"Significant business risk without a response: {r.Description}.");
                if (string.IsNullOrWhiteSpace(e.Step(step).Conclusion)) issues.Add("A conclusion on the client's business risk is required.");
                break;
            case AuditStepId.SetMaterialityAndAssessAcceptedAuditRiskAndInherentRisk:
                if (e.Materiality is null) issues.Add("Materiality has not been set.");
                foreach (var r in scope.Where(r => r.InherentRisk is null)) issues.Add($"Inherent risk not assessed: {r.Area}.");
                break;
            case AuditStepId.UnderstandInternalControlAndAssessControlRisk:
                foreach (var r in scope.Where(r => r.ControlRisk is null)) issues.Add($"Control risk not assessed: {r.Area}.");
                foreach (var c in e.Controls.Where(c => c.Design == ControlDesignEvaluation.NotEvaluated)) issues.Add($"Design of control not evaluated: {c.Description}.");
                break;
            case AuditStepId.DevelopOverallAuditPlanAndAuditProgram:
                if (e.Plan is null || e.Program.Count == 0) issues.Add("The overall audit plan and audit program have not been generated.");
                else
                    foreach (var test in scope.Where(r => r.PlanToRelyOnControls).SelectMany(r => ControlTestsFor(r.Area)).Distinct().Where(test => !e.Program.Any(p => p.Test == test)))
                        issues.Add($"Reliance on controls is planned but the program has no test of controls {test}.");
                break;
            case AuditStepId.PerformTestsOfControls:
                Procedures();
                // control risk below maximum must rest on tests of controls that were actually performed
                foreach (var r in scope.Where(r => r.PlanToRelyOnControls && r.EffectiveControlRisk != RiskLevel.Maximum))
                    foreach (var test in ControlTestsFor(r.Area).Where(test => e.Result(test) is null))
                        issues.Add($"Reliance on controls is planned for {r.Area} but the test of controls {test} was not performed.");
                break;
            case AuditStepId.PerformSubstantiveTestsOfTransactions:
                Procedures();
                break;
            case AuditStepId.AssessLikelihoodOfMisstatementInFinancialStatements:
                foreach (var r in scope.Where(r => r.LikelihoodOfMisstatement is null)) issues.Add($"Likelihood of misstatement not assessed: {r.Area}.");
                break;
            case AuditStepId.PerformAnalyticalProcedures:
                Procedures();
                foreach (var a in e.Analytics.Where(a => a.Flagged && string.IsNullOrWhiteSpace(a.Explanation))) issues.Add($"Unexplained fluctuation: {a.Label}.");
                // where the approach relies on analytical procedures, an explanation alone is not evidence
                foreach (var a in e.Analytics.Where(a => a.Flagged && !string.IsNullOrWhiteSpace(a.Explanation) && !a.Corroborated
                                                         && e.Risk(a.Area) is { InScope: true, Approach: SubstantiveApproach.AnalyticalProceduresEmphasis }))
                    issues.Add($"Fluctuation not corroborated in an area where analytical procedures are relied on ({a.Area}): {a.Label}.");
                break;
            case AuditStepId.PerformTestsOfDetailsOfBalances:
                Procedures();
                foreach (var s in e.DetailSamples.Where(s => !s.Evaluated)) issues.Add($"Detail sample not evaluated: {s.Area}.");
                foreach (var c in e.Confirmations.Where(c => c.Status == ConfirmationStatus.Sent)) issues.Add($"Confirmation outstanding: {c.PartyName}.");
                foreach (var c in e.Confirmations.Where(c => c.Status == ConfirmationStatus.NoReply))
                    issues.Add($"Confirmation without reply needs alternative procedures (RecordAlternativeProcedures) or a scope limitation (RecordConfirmationScopeLimitation): {c.PartyName}.");
                foreach (var c in e.Confirmations.Where(c => c.Status == ConfirmationStatus.Received && !c.Resolved)) issues.Add($"Confirmation difference not resolved: {c.PartyName}.");
                if (e.InterimDate is not null && e.Result(AuditTest.RollForward) is null) issues.Add("An interim date is set but the roll-forward has not been performed.");
                foreach (var l in e.RollForward.Where(l => l.NeedsTesting && !l.Tested)) issues.Add($"Roll-forward movements not tested: {l.AccountName}.");
                break;
            case AuditStepId.AccumulateEvidenceAndFormOverallConclusion:
                issues.AddRange(ChecklistIssues(e.SubsequentEvents, "Subsequent events"));
                issues.AddRange(ChecklistIssues(e.GoingConcern, "Going concern"));
                issues.AddRange(ChecklistIssues(e.ManagementRepresentations, "Management representations"));
                issues.AddRange(CheckEvidenceSufficiency(e).Issues);
                if (e.Opinion is null) issues.Add("The opinion has not been formed.");
                break;
            case AuditStepId.IssueAuditReport:
                issues.AddRange(GetIssueBlockers(e));
                break;
        }
        return issues;
    }

    private static IEnumerable<string> ChecklistIssues(IEnumerable<ChecklistItem> list, string name)
    {
        foreach (var c in list)
        {
            if (c.Answer == ChecklistAnswer.Unanswered) yield return $"{name}: '{c.Question}' is not answered.";
            else if (c.Answer != c.Expected && c.Answer != ChecklistAnswer.NotApplicable && string.IsNullOrWhiteSpace(c.Comment))
                yield return $"{name}: '{c.Question}' needs a comment.";
        }
    }

    /// <summary>
    /// Completes a step: the preparer's sign-off by the current user. Fails with <see cref="ErrorCode.InvalidState"/>
    /// listing what is missing. The last step is completed by <see cref="IssueReport"/>.
    /// </summary>
    public void CompleteStep(AuditEngagement e, AuditStepId step, string? conclusion = null)
    {
        if (step == AuditStepId.IssueAuditReport) throw Invalid("The last step is completed by issuing the report (IssueReport).");
        Change(e, "step.completed", step.ToString(), step, () =>
        {
            var s = Open(e, step);
            if (!string.IsNullOrWhiteSpace(conclusion)) s.Conclusion = conclusion!;
            var issues = GetCompletionIssues(e, step);
            if (issues.Count > 0) throw Invalid($"Step '{AuditWorkflow.Definition(step).Title}' cannot be completed: " + string.Join(" ", issues));
            // hard close: the interim balances are fixed when the interim work (Phase II) is signed, at the latest
            if (step == AuditStepId.PerformSubstantiveTestsOfTransactions && e.InterimDate is not null && e.InterimBalances.Count == 0) CaptureInterim(e);
            s.Status = StepStatus.Completed; s.PreparedBy = User; s.PreparedAt = Now; s.ReviewedBy = null; s.ReviewedAt = null;
        });
    }

    /// <summary>Reviewer sign-off of a completed step by the current user, who must not be the preparer.</summary>
    public void ReviewStep(AuditEngagement e, AuditStepId step) =>
        Change(e, "step.reviewed", step.ToString(), step, () =>
        {
            var s = e.Step(step);
            if (s.Status != StepStatus.Completed) throw Invalid("Only a completed step can be reviewed.");
            if (s.PreparedBy == User) throw Invalid("The reviewer must differ from the preparer.");
            s.ReviewedBy = User; s.ReviewedAt = Now;
        });

    /// <summary>
    /// Marks a step not applicable with a reason. Only "Perform tests of controls" qualifies, and only when control
    /// risk is kept at maximum in every area (no reliance on controls is planned); see <see cref="SkipTestsOfControls"/>.
    /// </summary>
    public void MarkNotApplicable(AuditEngagement e, AuditStepId step, string reason)
    {
        if (!AuditWorkflow.MayBeNotApplicable(step)) throw Invalid($"Step '{AuditWorkflow.Definition(step).Title}' cannot be skipped.");
        if (string.IsNullOrWhiteSpace(reason)) throw BadArgument("A reason is required.");
        Change(e, "step.not-applicable", $"{step}: {reason}", step, () =>
        {
            CheckCanSkipControls(e);
            if (e.RiskAssessments.Any(r => r.InScope && r.EffectiveControlRisk != RiskLevel.Maximum))
                throw Invalid("Tests of controls can be skipped only when control risk is kept at maximum in every area.");
            Open(e, step);
            SetNotApplicable(e, step, reason);
        });
    }

    // Everything that can refuse skipping the tests of controls, checked without changing anything.
    private void CheckCanSkipControls(AuditEngagement e)
    {
        const AuditStepId step = AuditStepId.PerformTestsOfControls;
        var s = e.Step(step);
        if (s.Status == StepStatus.Completed) throw Invalid($"Step '{AuditWorkflow.Definition(step).Title}' is completed; reopen it to change its work.");
        if (s.Status == StepStatus.NotApplicable) throw Invalid($"Step '{AuditWorkflow.Definition(step).Title}' is marked not applicable; reopen it first.");
        if (GetBlockers(e, step) is { Count: > 0 } blockers) throw Invalid(string.Join(" ", blockers));
        if (e.Program.Any(p => p.Step == step && p.Status == ProcedureStatus.Performed))
            throw Invalid("Tests of controls have already been performed.");
    }

    private void SetNotApplicable(AuditEngagement e, AuditStepId step, string reason)
    {
        var s = e.Step(step);
        e.Program.RemoveAll(p => p.Step == step && p.Status == ProcedureStatus.Planned && p.Test != AuditTest.Custom);
        s.Status = StepStatus.NotApplicable; s.NotApplicableReason = reason; s.PreparedBy = User; s.PreparedAt = Now;
    }

    /// <summary>
    /// The auditor decides not to reduce assessed control risk: control risk is set to maximum in every area, the
    /// planned detection risk, evidence extent and sample sizes of the substantive procedures are recomputed (they
    /// increase automatically) and "Perform tests of controls" is marked not applicable. Everything is checked
    /// before anything is changed: when tests of controls have already been performed (or the step cannot be
    /// worked on) the call fails and the engagement is left exactly as it was.
    /// </summary>
    public void SkipTestsOfControls(AuditEngagement e, string reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw BadArgument("A reason is required.");
        const AuditStepId step = AuditStepId.PerformTestsOfControls;
        Change(e, "controls.no-reliance", reason, step, () =>
        {
            CheckCanSkipControls(e);                      // validate first, mutate once
            Open(e, step);
            foreach (var r in e.RiskAssessments) { r.PlanToRelyOnControls = false; r.RevisedControlRisk = RiskLevel.Maximum; }
            RecomputeRisk(e);
            SetNotApplicable(e, step, reason);
            Log(e, "step.not-applicable", $"{step}: {reason}", step);
        });
    }

    /// <summary>
    /// Re-opens a completed (or not applicable) step. Its sign-offs are cleared, and every later step that depends on
    /// it and was completed is re-opened too (sign-offs cleared, work kept); a formed opinion is withdrawn. Not
    /// possible once the report is issued.
    /// </summary>
    public void ReopenStep(AuditEngagement e, AuditStepId step, string reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw BadArgument("A reason is required.");
        Change(e, "step.reopened", $"{step}: {reason}", step, () =>
        {
            var s = e.Step(step);
            if (!s.IsDone) throw Invalid("Only a completed or not-applicable step can be re-opened.");
            var affected = new HashSet<AuditStepId> { step };
            bool grew = true;
            while (grew)
            {
                grew = false;
                foreach (var d in AuditWorkflow.Steps)
                    if (!affected.Contains(d.Step) && d.Prerequisites.Any(affected.Contains)) { affected.Add(d.Step); grew = true; }
            }
            foreach (var id in affected)
            {
                var t = e.Step(id);
                if (!t.IsDone) continue;
                if (id != step && t.Status == StepStatus.NotApplicable) continue;     // a skipped step stays skipped
                t.Status = StepStatus.InProgress; t.PreparedBy = null; t.PreparedAt = null; t.ReviewedBy = null; t.ReviewedAt = null;
                t.NotApplicableReason = null; t.ReopenCount++; t.LastReopenReason = id == step ? reason : $"Re-opened because '{AuditWorkflow.Definition(step).Title}' was re-opened.";
            }
            if (e.Opinion is not null) { e.Opinion = null; Log(e, "opinion.withdrawn", "a step was re-opened", step); }
        });
    }

    // ------------------------------------------------------------------------------------------ working papers

    /// <summary>Adds a note to the working paper of a step.</summary>
    public void AddNote(AuditEngagement e, AuditStepId step, string text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw BadArgument("The note is empty.");
        Change(e, "note.added", step.ToString(), step, () => Open(e, step).Notes.Add(new WorkingPaperNote { At = Now, User = User, Text = text }));
    }

    /// <summary>Adds an evidence item to the working paper of a step; the item carries its evidence-collection method.</summary>
    public EvidenceItem AddEvidence(AuditEngagement e, AuditStepId step, EvidenceItem evidence)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        if (string.IsNullOrWhiteSpace(evidence.Description)) throw BadArgument("The evidence needs a description.");
        return Change(e, "evidence.added", $"{evidence.Method}: {evidence.Description}", step, () =>
        {
            evidence.RecordedBy = User; evidence.RecordedAt = Now;
            evidence.ObtainedOn ??= Book.Clock.Today();
            Open(e, step).Evidence.Add(evidence);
            return evidence;
        });
    }

    /// <summary>Removes an evidence item from a step that is in progress.</summary>
    public void RemoveEvidence(AuditEngagement e, AuditStepId step, Guid evidenceId) =>
        Change(e, "evidence.removed", evidenceId.ToString(), step, () => Open(e, step).Evidence.RemoveAll(x => x.Id == evidenceId));

    /// <summary>Sets the conclusion of a step.</summary>
    public void SetConclusion(AuditEngagement e, AuditStepId step, string conclusion) =>
        Change(e, "conclusion.set", step.ToString(), step, () => Open(e, step).Conclusion = conclusion ?? "");

    // ------------------------------------------------------------------------------------------ checklists

    // A checklist answer is the record of an inquiry: besides the answer it leaves an evidence item with the
    // method Inquiry in the working paper of the step (replaced when the question is answered again).
    private void Answer(AuditEngagement e, List<ChecklistItem> list, string name, string key, ChecklistAnswer answer, string comment, AuditStepId step)
    {
        var item = list.FirstOrDefault(c => c.Key == key) ?? throw new AccountingException(ErrorCode.NotFound, $"Checklist item '{key}' not found.");
        Change(e, "checklist.answered", $"{key} = {answer}", step, () =>
        {
            var s = Open(e, step);
            item.Answer = answer; item.Comment = comment ?? ""; item.AnsweredBy = User; item.AnsweredAt = Now;
            string evidenceKey = $"checklist/{name}/{key}";
            s.Evidence.RemoveAll(x => x.Key == evidenceKey);
            if (answer != ChecklistAnswer.Unanswered)
                s.Evidence.Add(new EvidenceItem
                {
                    Key = evidenceKey, Method = EvidenceMethod.Inquiry, Description = $"Inquiry: {item.Question} Answer: {answer}." + (item.Comment.Length > 0 ? " " + item.Comment : ""),
                    ObtainedFrom = $"Checklist ({name})", ObtainedOn = Book.Clock.Today(), RecordedBy = User, RecordedAt = Now,
                });
        });
    }

    // ------------------------------------------------------------------------------------------ Phase I, step 1

    /// <summary>Answers a question of the client-acceptance checklist.</summary>
    public void AnswerAcceptance(AuditEngagement e, string key, ChecklistAnswer answer, string comment = "") =>
        Answer(e, e.Acceptance.Checklist, "acceptance", key, answer, comment, AuditStepId.AcceptClientAndPerformInitialPlanning);

    /// <summary>Records the signed engagement letter.</summary>
    public void RecordEngagementLetter(AuditEngagement e, DateOnly signedOn, string reference) =>
        Change(e, "engagement-letter.recorded", reference, AuditStepId.AcceptClientAndPerformInitialPlanning, () =>
        {
            Open(e, AuditStepId.AcceptClientAndPerformInitialPlanning);
            e.Acceptance.EngagementLetterSigned = true; e.Acceptance.EngagementLetterDate = signedOn; e.Acceptance.EngagementLetterReference = reference ?? "";
        });

    // Independence decides between an opinion and a disclaimer: when it flips, a formed opinion no longer stands.
    // Under a signed conclusion the change is refused (re-open the step first). Called before anything is modified.
    private void IndependenceChanging(AuditEngagement e, bool impairedAfter)
    {
        if (impairedAfter == e.Independence.Impaired) return;
        if (e.Step(ConclusionStep).Status == StepStatus.Completed)
            throw Invalid("This changes whether the auditor is independent, and the overall conclusion has been signed off; reopen 'Accumulate evidence and form an overall conclusion' first.");
        if (e.Opinion is not null) { e.Opinion = null; Log(e, "opinion.withdrawn", impairedAfter ? "independence became impaired" : "independence was restored", ConclusionStep); }
    }

    /// <summary>
    /// Records a threat to independence (e.g. fee dependence, non-audit services) and the safeguard applied. A
    /// significant threat without a safeguard impairs independence: a formed opinion is withdrawn (only a
    /// disclaimer can then be formed), and under a signed conclusion the call is refused until that step is re-opened.
    /// </summary>
    public IndependenceThreat AddIndependenceThreat(AuditEngagement e, IndependenceThreatType type, string description, string safeguard = "", bool significant = true) =>
        Change(e, "independence.threat", $"{type}: {description}", AuditStepId.AcceptClientAndPerformInitialPlanning, () =>
        {
            var t = new IndependenceThreat { Type = type, Description = description, Safeguard = safeguard ?? "", Significant = significant };
            IndependenceChanging(e, e.Independence.Impaired || (significant && string.IsNullOrWhiteSpace(safeguard)));
            e.Independence.Threats.Add(t);
            return t;
        });

    /// <summary>
    /// Sets (or, with an empty text, removes) the safeguard of a threat. When this changes whether the auditor is
    /// independent, a formed opinion is withdrawn; under a signed conclusion the call is refused until that step is
    /// re-opened.
    /// </summary>
    public void SetSafeguard(AuditEngagement e, Guid threatId, string safeguard) =>
        Change(e, "independence.safeguard", safeguard ?? "", AuditStepId.AcceptClientAndPerformInitialPlanning, () =>
        {
            var t = e.Independence.Threats.FirstOrDefault(x => x.Id == threatId) ?? throw new AccountingException(ErrorCode.NotFound, "Threat not found.");
            IndependenceChanging(e, e.Independence.Threats.Any(x => x.Significant && string.IsNullOrWhiteSpace(x == t ? safeguard : x.Safeguard)));
            t.Safeguard = safeguard ?? "";
        });

    /// <summary>
    /// The current user (the lead auditor) makes the independence declaration. The standard statement ("no
    /// contraventions of the auditor independence requirements") is refused while a significant threat has no
    /// safeguard: record the safeguards first, or pass an explicit <paramref name="statement"/> that discloses the
    /// threats (independence stays impaired and only a disclaimer can be issued). After a change of lead auditor the
    /// new lead auditor declares again, also when step 1 is already completed.
    /// </summary>
    public void DeclareIndependence(AuditEngagement e, string? statement = null)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (User != e.LeadAuditor) throw Invalid("Only the lead auditor makes the independence declaration.");
        if (e.Independence.Impaired && string.IsNullOrWhiteSpace(statement))
            throw Invalid("Independence is impaired; the standard declaration cannot be made. Threats without a safeguard: " +
                          string.Join("; ", e.Independence.Threats.Where(t => t.Significant && string.IsNullOrWhiteSpace(t.Safeguard)).Select(t => $"{AuditText.Label(t.Type)} - {t.Description}")) +
                          ". Record safeguards or declare with a statement that discloses these threats.");
        Change(e, "independence.declared", "", AuditStepId.AcceptClientAndPerformInitialPlanning, () =>
        {
            bool redeclaration = e.Independence.Declared && e.Independence.DeclaredBy != User && e.Step(AuditStepId.AcceptClientAndPerformInitialPlanning).Status == StepStatus.Completed;
            if (redeclaration) TouchConclusion(e); else Open(e, AuditStepId.AcceptClientAndPerformInitialPlanning);
            e.Independence.Declared = true; e.Independence.DeclaredBy = User; e.Independence.DeclaredAt = Now;
            e.Independence.Statement = string.IsNullOrWhiteSpace(statement) ? Templates.IndependenceStatement(e) : statement!;
        });
    }

    /// <summary>Accepts the client (after the checklist, the engagement letter and the independence declaration).</summary>
    public void AcceptClient(AuditEngagement e) =>
        Change(e, "client.accepted", e.ClientName, AuditStepId.AcceptClientAndPerformInitialPlanning, () =>
        {
            Open(e, AuditStepId.AcceptClientAndPerformInitialPlanning);
            if (ChecklistIssues(e.Acceptance.Checklist, "Acceptance checklist").FirstOrDefault() is { } issue) throw Invalid(issue);
            if (!e.Acceptance.EngagementLetterSigned) throw Invalid("The engagement letter is not signed.");
            if (!e.Independence.Declared) throw Invalid("The independence declaration has not been made.");
            e.Acceptance.Accepted = true; e.Acceptance.AcceptedBy = User; e.Acceptance.AcceptedAt = Now;
        });

    // ------------------------------------------------------------------------------------------ Phase I, steps 2 and 3

    /// <summary>Documents one sub-area of the understanding of the client's business and industry (see <see cref="UnderstandingArea"/>).</summary>
    public void DocumentUnderstanding(AuditEngagement e, UnderstandingArea area, string response) =>
        Change(e, "understanding.documented", area.ToString(), AuditStepId.UnderstandClientBusinessAndIndustry, () =>
        {
            Open(e, AuditStepId.UnderstandClientBusinessAndIndustry);
            var u = e.Understanding.First(x => x.Area == area);
            u.Response = response ?? ""; u.DocumentedBy = User; u.DocumentedAt = Now;
        });

    /// <summary>Adds a risk to the business-risk register.</summary>
    public BusinessRisk AddBusinessRisk(AuditEngagement e, BusinessRisk risk)
    {
        if (string.IsNullOrWhiteSpace(risk?.Description)) throw BadArgument("The risk needs a description.");
        return Change(e, "business-risk.added", risk.Description, AuditStepId.AssessClientBusinessRisk, () =>
        {
            Open(e, AuditStepId.AssessClientBusinessRisk);
            e.BusinessRisks.Add(risk);
            return risk;
        });
    }

    /// <summary>Changes a risk of the register.</summary>
    public void UpdateBusinessRisk(AuditEngagement e, Guid riskId, Action<BusinessRisk> change) =>
        Change(e, "business-risk.updated", riskId.ToString(), AuditStepId.AssessClientBusinessRisk, () =>
        {
            Open(e, AuditStepId.AssessClientBusinessRisk);
            change(e.BusinessRisks.FirstOrDefault(r => r.Id == riskId) ?? throw new AccountingException(ErrorCode.NotFound, "Risk not found."));
        });

    /// <summary>Removes a risk from the register.</summary>
    public void RemoveBusinessRisk(AuditEngagement e, Guid riskId) =>
        Change(e, "business-risk.removed", riskId.ToString(), AuditStepId.AssessClientBusinessRisk, () =>
        {
            Open(e, AuditStepId.AssessClientBusinessRisk);
            e.BusinessRisks.RemoveAll(r => r.Id == riskId);
        });
}
