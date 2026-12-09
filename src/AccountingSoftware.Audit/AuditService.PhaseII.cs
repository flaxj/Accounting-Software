using AccountingSoftware.Business;
using AccountingSoftware.Core;
using AccountingSoftware.Reconciliation;

namespace AccountingSoftware.Audit;

/// <summary>How an automated test selects the items it examines.</summary>
public sealed record TestOptions
{
    /// <summary>Sample size; null = the size planned in the audit program (the whole population when none is planned).</summary>
    public int? SampleSize { get; init; }
    /// <summary>Selection method.</summary>
    public SamplingMethod Method { get; init; } = SamplingMethod.Random;
    /// <summary>Seed; null = derived from the engagement seed and the test.</summary>
    public int? Seed { get; init; }
    /// <summary>Examine every item regardless of the planned sample size.</summary>
    public bool WholePopulation { get; init; }
    /// <summary>Examines every item.</summary>
    public static TestOptions All { get; } = new() { WholePopulation = true };
}

// Phase II: tests of controls and substantive tests of transactions, run over the book; exceptions become findings.
public sealed partial class AuditService
{
    private const AuditStepId ControlsStep = AuditStepId.PerformTestsOfControls;
    private const AuditStepId TransactionsStep = AuditStepId.PerformSubstantiveTestsOfTransactions;
    private const AuditStepId LikelihoodStep = AuditStepId.AssessLikelihoodOfMisstatementInFinancialStatements;

    // ------------------------------------------------------------------------------------------ shared helpers

    private static Rational Magnitude(Transaction t) => t.Splits.Aggregate(Rational.Zero, (a, s) => s.Value.IsPositive ? a + s.Value : a);
    private static bool InPeriod(AuditEngagement e, DateOnly d) => d >= e.PeriodStart && d <= e.PeriodEnd;
    private static bool IsBusiness(Transaction t) => t.Slots.Contains(WellKnownSlots.BusinessTransactionType);
    private static bool IsManual(Transaction t) => !IsBusiness(t) && !t.Slots.Contains(WellKnownSlots.ScheduledTransactionId);
    private static bool IsCashType(AccountType t) => t is AccountType.Bank or AccountType.Cash or AccountType.Credit;
    private DateOnly EnteredOn(Transaction t) => Book.Clock.ToLocalDate(t.EffectiveEnteredAt);
    private static string Describe(Transaction t) => $"{Iso(t.PostedDate)} {(t.Num.Length > 0 ? "#" + t.Num + " " : "")}'{t.Description}' {Money(Magnitude(t))}";

    private List<Transaction> PeriodTransactions(AuditEngagement e) =>
        Book.Transactions.Where(t => InPeriod(e, t.PostedDate) && !t.IsClosing && !t.IsVoided).ToList();

    private List<Invoice> PostedInvoices(AuditEngagement e) =>
        Biz.Invoices.Where(i => i.IsPosted && i.DatePosted is { } d && InPeriod(e, d)).OrderBy(i => i.DatePosted).ThenBy(i => i.Number, StringComparer.Ordinal).ToList();

    private bool IsCustomerDoc(Invoice i) => i.Owner is { } o && Biz.EndOwnerOf(o).Type == OwnerType.Customer;
    private AccountArea AreaOfDoc(Invoice i) => IsCustomerDoc(i) ? AccountArea.Revenue : AccountArea.Expenses;
    private string DocName(Invoice i) => $"{Biz.TypeString(i)} {i.Number} ({Biz.NameOf(i.Owner)})";

    // The area a transaction mainly affects: its largest split outside cash accounts.
    private AccountArea AreaOfTransaction(AuditEngagement e, Transaction t)
    {
        var s = t.Splits.Where(x => x.Account is not null && !IsCashType(x.Account.Type)).OrderByDescending(x => x.Value.Abs()).FirstOrDefault()
                ?? t.Splits.FirstOrDefault(x => x.Account is not null);
        return s?.Account is { } a ? FinancialData.AreaOf(e, a) : AccountArea.None;
    }

    private AuditFinding Finding(AuditTest test, string kind, string key, string title, string detail, FindingSeverity severity = FindingSeverity.Medium,
        AccountArea area = AccountArea.None, Rational? amount = null, Guid? transactionId = null, Guid? accountId = null, Guid? entityId = null, Guid? splitId = null, bool deviation = false)
    {
        var spec = ProcedureCatalog.Find(test)!;
        return new AuditFinding
        {
            Test = test, Step = spec.Step, Method = spec.Method, Kind = kind, Key = $"{test}/{kind}/{key}", Title = title, Detail = detail, Severity = severity,
            Area = area, Amount = amount, TransactionId = transactionId, AccountId = accountId, EntityId = entityId, SplitId = splitId, IsControlDeviation = deviation,
        };
    }

    private sealed record Picked<T>(List<T> Items, int PopulationCount, Rational PopulationValue, Rational TestedValue, SamplingMethod? Method, int? Seed, Rational? Interval = null);

    // Selects the items a test examines: the whole population, or a deterministic sample.
    private Picked<T> Pick<T>(AuditEngagement e, AuditTest test, IReadOnlyList<T> population, Func<T, Guid> id, Func<T, Rational> value, TestOptions? options)
    {
        var items = population.Select(x => new SamplingItem(id(x), value(x))).ToList();
        var total = items.Aggregate(Rational.Zero, (a, i) => a + i.BookValue.Abs());
        int? n = options?.WholePopulation == true ? null : options?.SampleSize ?? e.Program.FirstOrDefault(p => p.Test == test)?.SampleSize;
        if (n is null || n >= population.Count) return new Picked<T>(population.ToList(), population.Count, total, total, null, null);
        int seed = options?.Seed ?? unchecked(e.Seed + 31 * (int)test);
        var method = options?.Method ?? SamplingMethod.Random;
        var selection = SamplingService.Select(method, items, n.Value, seed);
        var chosen = selection.Items.Select(i => i.Id).ToHashSet();
        var picked = population.Where(x => chosen.Contains(id(x))).ToList();
        if (picked.Count >= population.Count) return new Picked<T>(picked, population.Count, total, total, null, null);
        return new Picked<T>(picked, population.Count, total, picked.Aggregate(Rational.Zero, (a, x) => a + value(x).Abs()), method, seed,
            method == SamplingMethod.MonetaryUnit ? selection.Interval : null);
    }

    // Stores the result and the findings of a test (replacing those of an earlier run, keeping the auditor's
    // dispositions of findings that are still there) and marks the planned procedure as performed.
    // <paramref name="outsideSample"/> marks findings that come from a whole-population scan made alongside a sampled
    // test (they are complete and must not be extrapolated).
    private TestResult Record(AuditEngagement e, AuditTest test, List<AuditFinding> findings, int population, Rational populationValue, int tested,
        Rational testedValue, string scopeNote, AccountArea area = AccountArea.None, SamplingMethod? sampling = null, int? seed = null, Guid? subject = null, bool control = false,
        Func<AuditFinding, bool>? outsideSample = null)
    {
        var spec = ProcedureCatalog.Find(test)!;
        var old = e.Findings.Where(f => f.Test == test && (area == AccountArea.None || f.Area == area) && (subject is null || f.AccountId == subject || f.EntityId == subject)).ToList();
        foreach (var f in findings)
        {
            f.FromSample = sampling is not null && outsideSample?.Invoke(f) != true;
            if (old.FirstOrDefault(o => o.Key == f.Key) is { } prior)
            {
                f.Id = prior.Id;
                if (prior.Disposition != FindingDisposition.Open)
                { f.Disposition = prior.Disposition; f.Explanation = prior.Explanation; f.ResolvedBy = prior.ResolvedBy; f.ResolvedAt = prior.ResolvedAt; }
            }
        }
        e.Findings.RemoveAll(old.Contains);
        e.Findings.AddRange(findings);

        var exceptions = findings.Where(f => control ? f.IsControlDeviation : f.Severity != FindingSeverity.Info).ToList();
        var result = new TestResult
        {
            Test = test, SubjectId = subject, Step = spec.Step, Method = spec.Method, Area = area, RanBy = User, RanAt = Now,
            PopulationCount = population, PopulationValue = populationValue, ItemsTested = tested, TestedValue = testedValue, Sampling = sampling, Seed = seed,
            ExceptionCount = exceptions.Count, DeviationRate = tested == 0 ? Rational.Zero : new Rational(exceptions.Count, tested).Reduce(),
        };
        e.TestResults.RemoveAll(r => r.Test == test && r.SubjectId == subject && r.Area == area);
        e.TestResults.Add(result);
        var (known, projected) = control ? (Rational.Zero, Rational.Zero) : MisstatementTotals(e, result, accumulatedOnly: false);
        result.KnownMisstatement = known; result.ProjectedMisstatement = projected;
        if (control)
        {
            result.TolerableRate = e.Settings.TolerableDeviationRate;
            result.ControlEffective = result.DeviationRate <= e.Settings.TolerableDeviationRate;
            result.Conclusion = $"{scopeNote} {exceptions.Count} deviation(s) in {tested} item(s): deviation rate {Percent(result.DeviationRate)} against a tolerable rate of {Percent(e.Settings.TolerableDeviationRate)}. " +
                                (result.ControlEffective == true ? "The control operated effectively." : "The control cannot be relied on; control risk is revised to maximum.");
        }
        else
            result.Conclusion = $"{scopeNote} {tested} of {population} item(s) examined{(sampling is null ? "" : $" ({sampling} sample, seed {seed})")}; " +
                                (exceptions.Count == 0 ? "no exceptions." : $"{exceptions.Count} exception(s), known misstatement {Money(known)}, projected {Money(projected)}.");
        foreach (var p in e.Program.Where(p => p.Test == test && p.Status != ProcedureStatus.NotPerformed && (area == AccountArea.None || p.Area == area || p.Area == AccountArea.None)))
            MarkPerformed(p, result.Conclusion);
        // misstatements accumulated from an earlier run follow the new findings
        if (!control && e.Misstatements.Any(m => m.SourceTest == test)) SyncMisstatements(e, test);
        return result;
    }

    // The findings a test result is about.
    private static IEnumerable<AuditFinding> FindingsOf(AuditEngagement e, TestResult r) =>
        e.Findings.Where(f => f.Test == r.Test && (r.Area == AccountArea.None || f.Area == r.Area) && (r.SubjectId is null || f.AccountId == r.SubjectId || f.EntityId == r.SubjectId));

    // A finding counts as a misstatement while the auditor has not explained or dismissed it (or classed it as a
    // control deficiency); with accumulatedOnly only those the auditor has dispositioned as misstatements.
    private static bool CountsAsMisstatement(AuditFinding f, bool accumulatedOnly) =>
        f.Severity != FindingSeverity.Info && f.Amount is { IsZero: false }
        && (f.Disposition == FindingDisposition.Misstatement || (!accumulatedOnly && f.Disposition == FindingDisposition.Open));

    // Known and projected misstatement of a test result, from its current findings and their dispositions.
    //   known     = sum of the absolute amounts of the findings that count;
    //   projected = known + the extrapolation of the sampled findings to the part of the population not examined.
    // Only findings found in sampled items are extrapolated, with their signs (an over- and an understatement offset
    // each other in the projection); the absolute value is taken at the end. Detail samples and monetary-unit
    // confirmation samples use their own projection method.
    private (Rational Known, Rational Projected) MisstatementTotals(AuditEngagement e, TestResult r, bool accumulatedOnly)
    {
        var counted = FindingsOf(e, r).Where(f => CountsAsMisstatement(f, accumulatedOnly)).ToList();
        var known = counted.Aggregate(Rational.Zero, (a, f) => a + f.Amount!.Value.Abs()).Reduce();
        if (r.Sampling is null) return (known, known);
        if (r.Test == AuditTest.DetailSampling && e.DetailSamples.LastOrDefault(s => s.Area == r.Area && s.Evaluated) is { } sample)
        {
            var p = ProjectSample(e, sample, i => counted.Any(f => f.SplitId == i.SplitId));
            var k = p.KnownMisstatement.Abs();
            return (k, p.ProjectedMisstatement.Abs() > k ? p.ProjectedMisstatement.Abs() : k);
        }
        Rational excess;
        if (r.Test == AuditTest.ReceivableConfirmation && e.ConfirmationSelections.LastOrDefault(s => s.Area == r.Area) is { Method: SamplingMethod.MonetaryUnit, Interval: { } interval })
        {
            var observations = e.Confirmations.Where(c => c.Area == r.Area)
                .Select(c => new SampleObservation(c.BookAmount, counted.FirstOrDefault(f => f.Key.EndsWith("/" + c.Id, StringComparison.Ordinal))?.Amount ?? Rational.Zero)).ToList();
            var p = SamplingService.ProjectMonetaryUnit(observations, interval, e.Risk(r.Area)?.PlannedDetectionRisk ?? new Rational(5, 100));
            excess = p.ProjectedMisstatement.Abs() - p.KnownMisstatement.Abs();
        }
        else
        {
            if (r.TestedValue.IsZero || r.PopulationValue <= r.TestedValue) return (known, known);
            var net = counted.Where(f => f.FromSample).Aggregate(Rational.Zero, (a, f) => a + f.Amount!.Value).Abs();
            excess = net * (r.PopulationValue / r.TestedValue - Rational.One);
        }
        return (known, excess.IsPositive ? (known + excess).Reduce() : known);
    }

    private TestResult RunTest(AuditEngagement e, AuditStepId step, AuditTest test, Func<TestResult> run) =>
        Change(e, "test.run", test.ToString(), step, () => { Open(e, step); return run(); });

    /// <summary>
    /// The auditor's decision on a finding: explained, a misstatement, a control deficiency or dismissed, with an
    /// explanation. The summary of identified misstatements follows the decision: a finding with an amount that is
    /// dispositioned as a misstatement is added to the summary at once, a finding that is no longer a misstatement
    /// is taken out of it, and the projected misstatement of a sampled test is recomputed from the findings that
    /// are still misstatements. A formed opinion is withdrawn; under a signed conclusion the call is refused.
    /// </summary>
    public void ResolveFinding(AuditEngagement e, Guid findingId, FindingDisposition disposition, string explanation)
    {
        if (disposition != FindingDisposition.Open && string.IsNullOrWhiteSpace(explanation)) throw BadArgument("An explanation is required.");
        Change(e, "finding.resolved", $"{findingId} = {disposition}", null, () =>
        {
            var f = e.Findings.FirstOrDefault(x => x.Id == findingId) ?? throw new AccountingException(ErrorCode.NotFound, "Finding not found.");
            TouchConclusion(e);
            f.Disposition = disposition; f.Explanation = explanation ?? ""; f.ResolvedBy = User; f.ResolvedAt = Now;
            if (disposition == FindingDisposition.Misstatement) EnsureMisstatement(e, f);
            SyncMisstatements(e, f.Test);
        });
    }

    // ------------------------------------------------------------------------------------------ tests of controls

    /// <summary>Runs all four tests of controls.</summary>
    public IReadOnlyList<TestResult> RunTestsOfControls(AuditEngagement e) => new[]
    {
        RunTransactionAuthorizationTest(e), RunAccountReconciliationsTest(e), RunSegregationOfDutiesTest(e), RunITGeneralControlsTest(e),
    };

    /// <summary>
    /// Test of controls, transaction authorization: every transaction of the period at or above the authorization
    /// threshold must be approved, and not by the user who entered it.
    /// </summary>
    public TestResult RunTransactionAuthorizationTest(AuditEngagement e, TestOptions? options = null) =>
        RunTest(e, ControlsStep, AuditTest.TransactionAuthorization, () =>
        {
            const AuditTest test = AuditTest.TransactionAuthorization;
            var threshold = e.Settings.AuthorizationThreshold ?? e.Materiality?.PerformanceMateriality ?? Rational.Zero;
            var population = PeriodTransactions(e).Where(t => Magnitude(t) >= threshold).ToList();
            var pick = Pick(e, test, population, t => t.Id, Magnitude, options ?? TestOptions.All);
            var findings = new List<AuditFinding>();
            foreach (var t in pick.Items)
            {
                if (t.ApprovedBy is null)
                    findings.Add(Finding(test, "unapproved", t.Id.ToString(), "Transaction above the authorization threshold is not approved",
                        $"{Describe(t)}, entered by {t.EnteredBy}, has no approval (threshold {Money(threshold)}).", FindingSeverity.High, AreaOfTransaction(e, t), transactionId: t.Id, deviation: true));
                else if (t.ApprovedBy == t.EnteredBy)
                    findings.Add(Finding(test, "self-approved", t.Id.ToString(), "Transaction approved by the user who entered it",
                        $"{Describe(t)} was entered and approved by {t.EnteredBy}.", FindingSeverity.High, AreaOfTransaction(e, t), transactionId: t.Id, deviation: true));
            }
            var r = Record(e, test, findings, pick.PopulationCount, pick.PopulationValue, pick.Items.Count, pick.TestedValue,
                $"Transactions of {Money(threshold)} or more.", sampling: pick.Method, seed: pick.Seed, control: true);
            ReviseControlRisk(e);
            return r;
        });

    /// <summary>
    /// Test of controls, account reconciliations: bank, cash and credit accounts must be reconciled up to period end,
    /// carry no old unreconciled items, and their reconciled balance must agree with the statement balance recorded
    /// by the Reconciliation module.
    /// </summary>
    public TestResult RunAccountReconciliationsTest(AuditEngagement e) =>
        RunTest(e, ControlsStep, AuditTest.AccountReconciliations, () =>
        {
            const AuditTest test = AuditTest.AccountReconciliations;
            var accounts = Book.Accounts.Where(a => IsCashType(a.Type) && a.Splits.Any(s => s.Transaction.PostedDate <= e.PeriodEnd && !s.Transaction.IsVoided)
                                                    && (!a.GetBalanceAsOf(e.PeriodEnd).IsZero || a.Splits.Any(s => InPeriod(e, s.Transaction.PostedDate)))).ToList();
            var findings = new List<AuditFinding>();
            var oldLimit = e.PeriodEnd.AddDays(-e.Settings.OldUnreconciledItemDays);
            int deviating = 0;
            foreach (var a in accounts)
            {
                int before = findings.Count;
                var info = StatementInfoStore.Read(a);
                if (info.LastDate is null)
                    findings.Add(Finding(test, "never-reconciled", a.Id.ToString(), "Account has never been reconciled", $"{a.FullName} has no completed reconciliation.",
                        FindingSeverity.High, AccountArea.CashAndBank, accountId: a.Id, deviation: true));
                else if (info.LastDate.Value.AddDays(e.Settings.ReconciliationGraceDays) < e.PeriodEnd)
                    findings.Add(Finding(test, "not-reconciled-to-period-end", a.Id.ToString(), "Account is not reconciled up to period end",
                        $"{a.FullName} was last reconciled to {Iso(info.LastDate.Value)}; the period ends {Iso(e.PeriodEnd)}.", FindingSeverity.High, AccountArea.CashAndBank, accountId: a.Id, deviation: true));
                var old = a.Splits.Where(s => s.Transaction.PostedDate <= oldLimit && !s.Transaction.IsVoided && s.ReconcileState is ReconcileState.NotReconciled or ReconcileState.Cleared).ToList();
                if (old.Count > 0)
                    findings.Add(Finding(test, "old-unreconciled-items", a.Id.ToString(), "Old unreconciled items",
                        $"{a.FullName} has {old.Count} unreconciled item(s) older than {e.Settings.OldUnreconciledItemDays} days before period end, totalling {Money(old.Aggregate(Rational.Zero, (x, s) => x + s.Amount))}; " +
                        $"oldest {Describe(old[0].Transaction)}.", FindingSeverity.Medium, AccountArea.CashAndBank, accountId: a.Id, splitId: old[0].Id, deviation: true));
                if (info.LastDate is { } last && info.LastBalance is { } statement)
                {
                    var scope = info.IncludeChildren ? a.SelfAndDescendants() : new[] { a };
                    var reconciled = scope.SelectMany(x => x.Splits).Where(s => s.ReconcileState == ReconcileState.Reconciled && s.Transaction.PostedDate <= last && !s.Transaction.IsVoided)
                        .Aggregate(Rational.Zero, (x, s) => x + s.Amount);
                    if (reconciled != statement)
                        findings.Add(Finding(test, "reconciled-balance-differs", a.Id.ToString(), "Reconciled balance differs from the statement balance",
                            $"{a.FullName}: reconciled items to {Iso(last)} total {Money(reconciled)} but the statement balance recorded is {Money(statement)}.",
                            FindingSeverity.High, AccountArea.CashAndBank, reconciled - statement, accountId: a.Id, deviation: true));
                }
                if (findings.Count > before) deviating++;
            }
            // the deviation rate counts accounts, not individual observations
            var r = Record(e, test, findings, accounts.Count, accounts.Aggregate(Rational.Zero, (x, a) => x + a.GetBalanceAsOf(e.PeriodEnd).Abs()), accounts.Count, Rational.Zero,
                "Bank, cash and credit accounts.", AccountArea.CashAndBank, control: true);
            EvaluateControl(e, r, "Bank, cash and credit accounts.", new[] { ("accounts with reconciliation deviations", deviating, accounts.Count) }, Array.Empty<string>());
            ReviseControlRisk(e);
            return r;
        });

    /// <summary>
    /// Test of controls, segregation of duties: the same user entering and approving a transaction; creating a vendor
    /// and posting its bills and paying them; creating a customer, invoicing it and recording its receipts; recording
    /// bank transactions and reconciling them. Each of these attributes has its own deviation rate (deviations over
    /// the items that could deviate) and the control fails when any rate exceeds the tolerable rate. A period in
    /// which one user entered every transaction without independent approval fails the control outright.
    /// </summary>
    public TestResult RunSegregationOfDutiesTest(AuditEngagement e) =>
        RunTest(e, ControlsStep, AuditTest.SegregationOfDuties, () =>
        {
            const AuditTest test = AuditTest.SegregationOfDuties;
            var findings = new List<AuditFinding>();
            var txns = PeriodTransactions(e);
            int approved = 0, parties = 0, reconciliations = 0;
            foreach (var t in txns.Where(t => t.ApprovedBy is not null))
            {
                approved++;
                if (t.ApprovedBy == t.EnteredBy)
                    findings.Add(Finding(test, "enter-and-approve", t.Id.ToString(), "Same user entered and approved a transaction",
                        $"{Describe(t)} was entered and approved by {t.EnteredBy}.", FindingSeverity.High, AreaOfTransaction(e, t), transactionId: t.Id, deviation: true));
            }
            var payments = txns.Where(t => t.Slots.GetString(WellKnownSlots.BusinessTransactionType) == BusinessModule.TxnTypePayment).ToList();
            Guid? OwnerOf(Transaction t)
            {
                if (t.Slots.Get<Guid?>(WellKnownSlots.BusinessOwnerId) is { } id) return id;
                foreach (var s in t.Splits)
                    if (s.LotId is { } lotId && Book.Lots.Find(lotId) is { } lot)
                    {
                        if (lot.Slots.Get<Guid?>(WellKnownSlots.BusinessOwnerId) is { } o) return o;
                        if (lot.OwnerKind == BusinessModule.PaymentLotKind && lot.OwnerId is { } p) return p;
                        if (lot.OwnerKind == BusinessModule.InvoiceLotKind && lot.OwnerId is { } inv && Biz.Invoices.Find(inv)?.Owner is { } owner) return Biz.EndOwnerOf(owner).Id;
                    }
                return null;
            }
            var paymentsByOwner = payments.Select(t => (Owner: OwnerOf(t), Txn: t)).Where(x => x.Owner is not null).ToLookup(x => x.Owner!.Value, x => x.Txn);
            var docsByOwner = PostedInvoices(e).Where(i => i.Owner is not null).ToLookup(i => Biz.EndOwnerOf(i.Owner!).Id);
            void Party(Guid id, string name, string creator, string what, AccountArea area)
            {
                var docs = docsByOwner[id].Select(i => Biz.GetPostedTransaction(i)).Where(t => t is not null).ToList();
                var pays = paymentsByOwner[id].ToList();
                if (docs.Count == 0 && pays.Count == 0) return;
                parties++;
                bool posted = docs.Any(t => t!.EnteredBy == creator), paid = pays.Any(t => t.EnteredBy == creator);
                if (posted && paid)
                    findings.Add(Finding(test, what + "-document-payment", id.ToString(), $"Same user maintains the {what}, posts its documents and records its payments",
                        $"{creator} created {what} '{name}', posted {docs.Count(t => t!.EnteredBy == creator)} document(s) and recorded {pays.Count(t => t.EnteredBy == creator)} payment(s) for it.",
                        FindingSeverity.High, area, entityId: id, deviation: true));
            }
            foreach (var v in Biz.Vendors) Party(v.Id, v.Name, v.EnteredBy, "vendor", AccountArea.Payables);
            foreach (var c in Biz.Customers) Party(c.Id, c.Name, c.EnteredBy, "customer", AccountArea.Receivables);
            foreach (var h in Book.Collection<ReconcileHistoryEntry>().Where(h => InPeriod(e, h.StatementDate) && h.Kind == ReconcileHistoryKind.Finished))
            {
                reconciliations++;
                var own = h.SplitIds.Select(id => Book.FindSplit(id)).Where(s => s is not null && s.Transaction.EnteredBy == h.EnteredBy).ToList();
                if (own.Count > 0)
                    findings.Add(Finding(test, "record-and-reconcile", h.Id.ToString(), "Same user recorded and reconciled bank transactions",
                        $"{h.EnteredBy} reconciled {Book.FindAccount(h.AccountId)?.FullName} to {Iso(h.StatementDate)} including {own.Count} transaction(s) entered by the same user.",
                        FindingSeverity.Medium, AccountArea.CashAndBank, accountId: h.AccountId, entityId: h.Id, deviation: true));
            }
            var users = txns.Select(t => t.EnteredBy).Distinct().ToList();
            var entityLevel = new List<string>();
            if (txns.Count > 0 && users.Count == 1 && txns.All(t => t.ApprovedBy is null or "" || t.ApprovedBy == users[0]))
            {
                findings.Add(Finding(test, "single-user", "book", "All transactions were entered by one user without independent approval",
                    $"Every transaction of the period was entered by {users[0]}; no second person was involved.", FindingSeverity.High, deviation: true));
                entityLevel.Add("all transactions were entered by one user without independent approval");
            }
            int units = approved + parties + reconciliations + (txns.Count > 0 ? 1 : 0);
            var r = Record(e, test, findings, units, Rational.Zero, units, Rational.Zero, "Approved transactions, vendors, customers and reconciliations.", control: true);
            int Count(params string[] kinds) => findings.Count(f => kinds.Contains(f.Kind));
            EvaluateControl(e, r, "Segregation of duties.", new[]
            {
                ("transactions entered and approved by the same user", Count("enter-and-approve"), approved),
                ("vendors and customers whose documents and payments were handled by their creator", Count("vendor-document-payment", "customer-document-payment"), parties),
                ("reconciliations including transactions entered by the reconciler", Count("record-and-reconcile"), reconciliations),
            }, entityLevel);
            ReviseControlRisk(e);
            return r;
        });

    /// <summary>
    /// Test of controls, IT general controls: the book's period lock (read-only threshold), changes, deletions and
    /// voids of prior-period or read-only transactions found in the kernel journal, journal continuity, entries dated
    /// in closed periods and backdated entries are deviations; manual entries made on weekends or holidays and round
    /// amounts are reported as unusual entries for information. The book-level controls are judged one by one: a
    /// missing period lock, a gap or a time reversal in the journal, and any override of the read-only protection or
    /// change of a prior-period transaction fail the control outright. Only the per-transaction attributes
    /// (closed-period entries, backdated entries) are rated, each over the transactions entered since the start of
    /// the period, against the tolerable deviation rate.
    /// </summary>
    public TestResult RunITGeneralControlsTest(AuditEngagement e) =>
        RunTest(e, ControlsStep, AuditTest.ITGeneralControls, () =>
        {
            const AuditTest test = AuditTest.ITGeneralControls;
            var findings = new List<AuditFinding>();
            var txns = PeriodTransactions(e);
            var set = e.Settings;

            var entityLevel = new List<string>();
            if (Book.AutoReadOnlyDays <= 0 && PeriodLock.GetLockDate(Book) is null)
                findings.Add(Finding(test, "no-period-lock", "book", "No period lock is configured",
                    "The book has neither a read-only threshold (days) nor a period lock date: prior-period transactions can be changed freely.", FindingSeverity.High, deviation: true));

            long? previous = null; DateTimeOffset? previousTime = null;
            var changed = new HashSet<Guid>();
            foreach (var j in Book.Journal.Entries)
            {
                if (previous is { } p && j.Sequence != p + 1)
                    findings.Add(Finding(test, "journal-gap", j.Sequence.ToString(), "Gap in the journal sequence", $"Journal record {j.Sequence} follows {p}.", FindingSeverity.High, deviation: true));
                if (previousTime is { } pt && j.Timestamp < pt)
                    findings.Add(Finding(test, "journal-time-reversal", j.Sequence.ToString(), "Journal timestamps are not in order",
                        $"Journal record {j.Sequence} is stamped {j.Timestamp:u}, before the preceding record ({pt:u}).", FindingSeverity.High, deviation: true));
                previous = j.Sequence; previousTime = j.Timestamp;

                if (j.TransactionId is not { } id || j.Kind == JournalKind.Rollback) continue;
                var when = Book.Clock.ToLocalDate(j.Timestamp);
                if (when < e.PeriodStart) continue;
                bool change = j.Kind == JournalKind.Delete || j.Operation is TransactionOperation.Edit or TransactionOperation.Delete or TransactionOperation.Void or TransactionOperation.Unvoid;
                if (j.OverrodeReadOnly && changed.Add(id))
                    findings.Add(Finding(test, "read-only-override", id.ToString(), "A read-only transaction was changed with an override",
                        $"{j.User} overrode the read-only protection of '{j.Description}' dated {(j.PostedDate is { } d ? Iso(d) : "?")} on {Iso(when)} ({j.Operation}).",
                        FindingSeverity.High, transactionId: id, deviation: true));
                else if (change && j.PostedDate is { } posted && posted < e.PeriodStart && changed.Add(id))
                    findings.Add(Finding(test, "prior-period-change", id.ToString(), "A prior-period transaction was changed",
                        $"{j.User} changed '{j.Description}' dated {Iso(posted)} on {Iso(when)} ({(j.Kind == JournalKind.Delete ? "Delete" : j.Operation?.ToString())}).",
                        FindingSeverity.High, transactionId: id, deviation: true));
            }

            var closings = Book.Transactions.Where(t => t.IsClosing).Select(t => (Date: t.PostedDate, At: t.EnteredAt))
                .Concat(Book.Collection<PeriodCloseRecord>().Select(c => (Date: c.ClosingDate, At: c.EnteredAt))).ToList();
            var entered = Book.Transactions.Where(t => !t.IsClosing && EnteredOn(t) >= e.PeriodStart).ToList();
            foreach (var t in entered)
            {
                var close = closings.Where(c => t.PostedDate <= c.Date && t.EffectiveEnteredAt > c.At).OrderBy(c => c.Date).FirstOrDefault();
                if (close != default)
                    findings.Add(Finding(test, "closed-period-entry", t.Id.ToString(), "Entry dated in a closed period",
                        $"{Describe(t)} was entered by {t.EnteredBy} on {Iso(EnteredOn(t))}, after the books were closed to {Iso(close.Date)}.",
                        FindingSeverity.High, AreaOfTransaction(e, t), transactionId: t.Id, deviation: true));
                else if (EnteredOn(t).DayNumber - t.PostedDate.DayNumber > set.BackdatingDays && (InPeriod(e, t.PostedDate) || t.PostedDate < e.PeriodStart))
                    findings.Add(Finding(test, "backdated", t.Id.ToString(), "Backdated entry",
                        $"{Describe(t)} was entered by {t.EnteredBy} on {Iso(EnteredOn(t))}, {EnteredOn(t).DayNumber - t.PostedDate.DayNumber} days after its posting date.",
                        FindingSeverity.Medium, AreaOfTransaction(e, t), transactionId: t.Id, deviation: true));
            }

            foreach (var t in txns.Where(IsManual))
            {
                var on = EnteredOn(t);
                if (on.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday || set.Holidays.Contains(on))
                    findings.Add(Finding(test, "weekend-or-holiday-entry", t.Id.ToString(), "Manual entry made on a weekend or holiday",
                        $"{Describe(t)} was entered by {t.EnteredBy} on {on.DayOfWeek} {Iso(on)}.", FindingSeverity.Info, AreaOfTransaction(e, t), transactionId: t.Id));
                var m = Magnitude(t);
                if (set.RoundAmountUnit.IsPositive && m >= set.RoundAmountMinimum && (m / set.RoundAmountUnit).Reduce().Denominator.IsOne)
                    findings.Add(Finding(test, "round-amount", t.Id.ToString(), "Manual entry with a round amount",
                        $"{Describe(t)} entered by {t.EnteredBy} is a multiple of {Money(set.RoundAmountUnit)}.", FindingSeverity.Info, AreaOfTransaction(e, t), transactionId: t.Id));
            }
            int Count(string kind) => findings.Count(f => f.Kind == kind);
            void EntityLevel(string kind, string text) { if (Count(kind) is > 0 and var n) entityLevel.Add($"{text} ({n})"); }
            EntityLevel("no-period-lock", "no period lock is configured");
            EntityLevel("journal-gap", "gap in the journal sequence");
            EntityLevel("journal-time-reversal", "journal timestamps out of order");
            EntityLevel("read-only-override", "read-only transaction changed with an override");
            EntityLevel("prior-period-change", "prior-period transaction changed");
            int units = entered.Count + 1;
            var r = Record(e, test, findings, units, Rational.Zero, units, Rational.Zero, "Period lock, journal and transactions entered since the start of the period.", control: true);
            EvaluateControl(e, r, "IT general controls.", new[]
            {
                ("entries dated in a closed period", Count("closed-period-entry"), entered.Count),
                ("backdated entries", Count("backdated"), entered.Count),
            }, entityLevel);
            ReviseControlRisk(e);
            return r;
        });

    // Evaluates a test of controls per attribute instead of as one pooled rate: every attribute has its own
    // deviation rate (deviations over the items that could deviate), the control fails when any rate exceeds the
    // tolerable rate, and an entity-level failure (a control that does not exist or was bypassed) fails it outright.
    private void EvaluateControl(AuditEngagement e, TestResult r, string scopeNote, IReadOnlyList<(string Name, int Deviations, int Units)> attributes, IReadOnlyList<string> entityLevel)
    {
        var tolerable = e.Settings.TolerableDeviationRate;
        var rated = attributes.Select(a => (a.Name, a.Deviations, a.Units, Rate: a.Units == 0 ? Rational.Zero : new Rational(a.Deviations, a.Units).Reduce())).ToList();
        var highest = rated.Aggregate(Rational.Zero, (m, a) => a.Rate > m ? a.Rate : m);
        r.ExceptionCount = rated.Sum(a => a.Deviations) + entityLevel.Count;
        r.DeviationRate = highest;
        r.TolerableRate = tolerable;
        r.ControlEffective = entityLevel.Count == 0 && highest <= tolerable;
        r.Conclusion = scopeNote + " " + string.Join("; ", rated.Select(a => $"{a.Name}: {a.Deviations} of {a.Units} ({Percent(a.Rate)})")) +
                       $", against a tolerable rate of {Percent(tolerable)}." +
                       (entityLevel.Count > 0 ? " Failures that are not rated: " + string.Join("; ", entityLevel) + "." : "") +
                       (r.ControlEffective == true ? " The control operated effectively." : " The control cannot be relied on; control risk is revised to maximum.");
        foreach (var p in e.Program.Where(p => p.Test == r.Test && p.Status == ProcedureStatus.Performed)) p.ResultSummary = r.Conclusion;
    }

    private static readonly AuditTest[] GeneralControlTests = { AuditTest.TransactionAuthorization, AuditTest.SegregationOfDuties, AuditTest.ITGeneralControls };

    // The tests of controls that reliance on controls in an area rests on.
    private static IEnumerable<AuditTest> ControlTestsFor(AccountArea area) =>
        area == AccountArea.CashAndBank ? GeneralControlTests.Append(AuditTest.AccountReconciliations) : GeneralControlTests;

    // Control risk after the tests of controls: a control that failed puts the areas it covers at maximum, and so
    // does a test of controls that will not be performed (recorded as not performed, or taken out of the program):
    // without the test there is nothing to rely on. When all relevant tests passed the preliminary assessment
    // stands; while tests are still outstanding the revised risk is undecided. Then the extent of further
    // substantive testing follows.
    private void ReviseControlRisk(AuditEngagement e)
    {
        foreach (var r in e.RiskAssessments.Where(r => r.PlanToRelyOnControls))
        {
            var tests = ControlTestsFor(r.Area).ToList();
            bool failed = tests.Any(t => e.Result(t)?.ControlEffective == false);
            bool abandoned = e.Plan is not null && tests.Any(t => e.Result(t) is null && !e.Program.Any(p => p.Test == t && p.Status != ProcedureStatus.NotPerformed));
            if (failed || abandoned) r.RevisedControlRisk = RiskLevel.Maximum;
            else if (tests.All(t => e.Result(t) is not null)) r.RevisedControlRisk = r.ControlRisk;
            else r.RevisedControlRisk = null;
        }
        RecomputeRisk(e);
    }

    // ------------------------------------------------------------------------------------------ substantive tests of transactions

    /// <summary>Runs all nine substantive tests of transactions (the pricing test is skipped when invoices exist but no price list is loaded).</summary>
    public IReadOnlyList<TestResult> RunSubstantiveTestsOfTransactions(AuditEngagement e, TestOptions? options = null)
    {
        var results = new List<TestResult>
        {
            RunPostingCheck(e, options), RunCastingCheck(e), RunRecomputation(e, options), RunCutoffTest(e), RunDuplicateDetection(e),
            RunSequenceCompletenessTest(e), RunVouching(e, options), RunTracing(e, options),
        };
        if (e.PriceList.Count > 0 || !PostedInvoices(e).Any(IsCustomerDoc)) results.Add(RunPricingAccuracyTest(e, options));
        return results;
    }

    /// <summary>
    /// Posting checking: sampled documents are posted to accounts consistent with the document (control account of
    /// the right type, each line in its account, sales in income accounts and purchases not in income or equity
    /// accounts); entries in imbalance or orphan accounts are posting errors.
    /// </summary>
    public TestResult RunPostingCheck(AuditEngagement e, TestOptions? options = null) =>
        RunTest(e, TransactionsStep, AuditTest.PostingChecking, () =>
        {
            const AuditTest test = AuditTest.PostingChecking;
            var findings = new List<AuditFinding>();
            var pick = Pick(e, test, PostedInvoices(e), i => i.Id, i => Biz.GetTotals(i).Total, options);
            foreach (var inv in pick.Items)
            {
                var txn = Biz.GetPostedTransaction(inv);
                if (txn is null) continue;                                                // reported by the tracing test
                bool customer = IsCustomerDoc(inv);
                var area = AreaOfDoc(inv);
                var control = inv.PostedAccountId is { } pid ? Book.FindAccount(pid) : null;
                var expected = customer ? AccountType.Receivable : AccountType.Payable;
                if (control is null || control.Type != expected || !txn.Splits.Any(s => s.Account == control))
                    findings.Add(Finding(test, "wrong-control-account", inv.Id.ToString(), "Document not posted to the expected control account",
                        $"{DocName(inv)} should be posted to a {expected} account but the ledger shows {control?.FullName ?? "none"}.", FindingSeverity.High, area, transactionId: txn.Id, entityId: inv.Id));
                foreach (var line in inv.Entries)
                {
                    var account = line.AccountId is { } aid ? Book.FindAccount(aid) : null;
                    if (account is null || !txn.Splits.Any(s => s.Account == account))
                        findings.Add(Finding(test, "line-not-in-ledger-account", line.Id.ToString(), "Document line not posted to its account",
                            $"{DocName(inv)}, line '{line.Description}': the ledger entry has no split in {account?.FullName ?? "the line's account"}.", FindingSeverity.High, area,
                            Biz.ComputeEntry(inv, line).Value, txn.Id, account?.Id, inv.Id));
                    else if (customer ? account.Type != AccountType.Income : account.Type is AccountType.Income or AccountType.Equity)
                        findings.Add(Finding(test, "inconsistent-account", line.Id.ToString(), "Posting inconsistent with the nature of the document",
                            $"{DocName(inv)}, line '{line.Description}' is posted to {account.FullName} ({account.Type}).", FindingSeverity.Medium, area,
                            Biz.ComputeEntry(inv, line).Value, txn.Id, account.Id, inv.Id));
                }
            }
            foreach (var a in Book.Root.Children.Where(a => a.Name.StartsWith("Imbalance-", StringComparison.Ordinal) || a.Name.StartsWith("Orphan-", StringComparison.Ordinal)))
                foreach (var s in a.Splits.Where(s => InPeriod(e, s.Transaction.PostedDate) && !s.Transaction.IsVoided && !s.Amount.IsZero))
                    findings.Add(Finding(test, "suspense-posting", s.Id.ToString(), "Entry posted to an imbalance or orphan account",
                        $"{Describe(s.Transaction)}: {Money(s.Amount)} sits in {a.Name}.", FindingSeverity.High, AreaOfTransaction(e, s.Transaction), s.Amount, s.Transaction.Id, a.Id, splitId: s.Id));
            // the suspense accounts were scanned in full: those findings are complete and are not extrapolated
            return Record(e, test, findings, pick.PopulationCount, pick.PopulationValue, pick.Items.Count, pick.TestedValue, "Posted documents and suspense accounts.", sampling: pick.Method, seed: pick.Seed,
                outsideSample: f => f.Kind == "suspense-posting");
        });

    /// <summary>
    /// Casting checking: re-adds every journal entry of the period (debits equal credits), every ledger account up to
    /// period end (compared with the balance the ledger reports), the trial balance and every posted document
    /// (lines plus tax equal the document total).
    /// </summary>
    public TestResult RunCastingCheck(AuditEngagement e) =>
        RunTest(e, TransactionsStep, AuditTest.CastingChecking, () =>
        {
            const AuditTest test = AuditTest.CastingChecking;
            var findings = new List<AuditFinding>();
            var sums = new Dictionary<Guid, Rational>();
            int journals = 0;
            foreach (var t in Book.Transactions.Where(t => t.PostedDate <= e.PeriodEnd))
            {
                var cast = Rational.Zero;
                foreach (var s in t.Splits)
                {
                    cast += s.Value;
                    if (s.Account is { } a) sums[a.Id] = (sums.TryGetValue(a.Id, out var x) ? x : Rational.Zero) + s.Amount;
                }
                if (!InPeriod(e, t.PostedDate)) continue;
                journals++;
                if (!cast.IsZero)
                    findings.Add(Finding(test, "journal-does-not-cast", t.Id.ToString(), "Journal entry does not cast", $"{Describe(t)}: debits and credits differ by {Money(cast)}.",
                        FindingSeverity.High, AreaOfTransaction(e, t), cast, t.Id));
            }
            var accounts = Book.Accounts.Where(a => a.HasSplits).ToList();
            foreach (var a in accounts)
            {
                var recast = sums.TryGetValue(a.Id, out var x) ? x : Rational.Zero;
                var reported = a.GetBalanceAsOf(e.PeriodEnd);
                if (recast != reported)
                    findings.Add(Finding(test, "ledger-does-not-cast", a.Id.ToString(), "Ledger account does not cast",
                        $"{a.FullName}: the entries add up to {Money(recast)} but the reported balance is {Money(reported)}.", FindingSeverity.High, FinancialData.AreaOf(e, a), reported - recast, accountId: a.Id));
            }
            var docs = PostedInvoices(e);
            foreach (var inv in docs)
            {
                var totals = Biz.GetTotals(inv);
                var cast = totals.Lines.Aggregate(Rational.Zero, (x, l) => x + l.ValueRounded) + totals.Taxes.Aggregate(Rational.Zero, (x, tx) => x + tx.Amount);
                if (cast != totals.Total)
                    findings.Add(Finding(test, "document-does-not-cast", inv.Id.ToString(), "Document does not cast",
                        $"{DocName(inv)}: lines and taxes add up to {Money(cast)} but the total is {Money(totals.Total)}.", FindingSeverity.High, AreaOfDoc(inv), totals.Total - cast, entityId: inv.Id));
            }
            int n = journals + accounts.Count + docs.Count;
            return Record(e, test, findings, n, Rational.Zero, n, Rational.Zero, $"{journals} journal entries, {accounts.Count} ledger accounts and {docs.Count} documents re-added.");
        });

    private Rational LedgerSum(Transaction t, Guid accountId) => t.Splits.Where(s => s.Account?.Id == accountId).Aggregate(Rational.Zero, (a, s) => a + s.Value);

    /// <summary>
    /// Re-computation: for sampled customer invoices and vendor bills the extensions (quantity x price less discount),
    /// the taxes and the total are recomputed from the Business module's document data and compared with the amounts
    /// in the ledger. Employee vouchers are not covered.
    /// </summary>
    public TestResult RunRecomputation(AuditEngagement e, TestOptions? options = null) =>
        RunTest(e, TransactionsStep, AuditTest.Recomputation, () =>
        {
            const AuditTest test = AuditTest.Recomputation;
            var findings = new List<AuditFinding>();
            var population = PostedInvoices(e).Where(i => i.Owner is { } o && Biz.EndOwnerOf(o).Type is OwnerType.Customer or OwnerType.Vendor).ToList();
            var pick = Pick(e, test, population, i => i.Id, i => Biz.GetTotals(i).Total, options);
            foreach (var inv in pick.Items)
            {
                var txn = Biz.GetPostedTransaction(inv);
                if (txn is null || inv.PostedAccountId is not { } control) continue;
                var totals = Biz.GetTotals(inv);
                int sign = (IsCustomerDoc(inv) ? 1 : -1) * (inv.IsCreditNote ? -1 : 1);                 // sign of the control-account split
                var differences = new List<string>();
                var largest = Rational.Zero;
                void Compare(string what, Rational ledger, Rational recomputed)
                {
                    if (ledger == recomputed) return;
                    differences.Add($"{what}: ledger {Money(ledger)}, recomputed {Money(recomputed)}");
                    if ((ledger - recomputed).Abs() > largest.Abs()) largest = ledger - recomputed;
                }
                Compare("total", LedgerSum(txn, control) * sign, totals.Total);
                var taxAccounts = totals.Taxes.Select(x => x.AccountId).ToHashSet();
                foreach (var g in totals.Lines.Where(l => l.Entry.AccountId is not null).GroupBy(l => l.Entry.AccountId!.Value))
                {
                    if (taxAccounts.Contains(g.Key) || g.Key == control) continue;
                    Compare($"extensions in {Book.FindAccount(g.Key)?.FullName}", LedgerSum(txn, g.Key) * -sign, g.Aggregate(Rational.Zero, (a, l) => a + l.ValueRounded));
                }
                var lineAccounts = inv.Entries.Select(l => l.AccountId).ToHashSet();
                foreach (var tax in totals.Taxes.Where(x => !lineAccounts.Contains(x.AccountId) && x.AccountId != control))
                    Compare($"tax in {Book.FindAccount(tax.AccountId)?.FullName}", LedgerSum(txn, tax.AccountId) * -sign, tax.Amount);
                if (differences.Count > 0)
                    findings.Add(Finding(test, "recomputation-difference", inv.Id.ToString(), "Recomputed amounts differ from the ledger",
                        $"{DocName(inv)}: {string.Join("; ", differences)}.", FindingSeverity.High, AreaOfDoc(inv), largest, txn.Id, entityId: inv.Id));
            }
            return Record(e, test, findings, pick.PopulationCount, pick.PopulationValue, pick.Items.Count, pick.TestedValue, "Posted invoices and bills.", sampling: pick.Method, seed: pick.Seed);
        });

    /// <summary>
    /// Pricing accuracy: unit prices on the lines of sampled sales invoices are compared with the approved price list
    /// loaded with <see cref="LoadPriceList"/> (item matched on the line description, validity on the line date).
    /// </summary>
    public TestResult RunPricingAccuracyTest(AuditEngagement e, TestOptions? options = null) =>
        RunTest(e, TransactionsStep, AuditTest.PricingAccuracy, () =>
        {
            const AuditTest test = AuditTest.PricingAccuracy;
            var invoices = PostedInvoices(e).Where(IsCustomerDoc).ToList();
            if (invoices.Count > 0 && e.PriceList.Count == 0)
                throw Invalid("Load the approved price list before running the pricing-accuracy test.");
            ApprovedPrice? Approved(InvoiceEntry line, Invoice inv)
            {
                var date = line.Date == default ? inv.DatePosted!.Value : line.Date;
                return e.PriceList.FirstOrDefault(p => string.Equals(p.Item.Trim(), line.Description.Trim(), StringComparison.OrdinalIgnoreCase)
                                                       && (p.ValidFrom is null || p.ValidFrom <= date) && (p.ValidTo is null || p.ValidTo >= date));
            }
            var lines = invoices.SelectMany(i => i.Entries.Select(l => (Invoice: i, Line: l, Price: Approved(l, i)))).ToList();
            var population = lines.Where(x => x.Price is not null).ToList();
            var pick = Pick(e, test, population, x => x.Line.Id, x => x.Line.Quantity * x.Line.Price, options);
            var findings = new List<AuditFinding>();
            foreach (var (inv, line, price) in pick.Items)
                if (line.Price != price!.UnitPrice)
                    findings.Add(Finding(test, "price-deviation", line.Id.ToString(), "Unit price deviates from the approved price list",
                        $"{DocName(inv)}, '{line.Description}': invoiced at {Money(line.Price)}, approved price {Money(price.UnitPrice)}, quantity {line.Quantity.ToDecimalString(2)}.",
                        FindingSeverity.High, AccountArea.Revenue, (line.Price - price.UnitPrice) * line.Quantity * (inv.IsCreditNote ? -1 : 1), inv.PostedTransactionId, line.AccountId, inv.Id));
            return Record(e, test, findings, pick.PopulationCount, pick.PopulationValue, pick.Items.Count, pick.TestedValue,
                $"Sales invoice lines with an approved price ({lines.Count - population.Count} line(s) have no price-list item).", AccountArea.None, pick.Method, pick.Seed);
        });

    /// <summary>
    /// Cutoff: documents posted or dated within the cutoff window around period end must be recorded in the period
    /// their document date belongs to.
    /// </summary>
    public TestResult RunCutoffTest(AuditEngagement e) =>
        RunTest(e, TransactionsStep, AuditTest.Cutoff, () =>
        {
            const AuditTest test = AuditTest.Cutoff;
            DateOnly from = e.PeriodEnd.AddDays(-e.Settings.CutoffDays), to = e.PeriodEnd.AddDays(e.Settings.CutoffDays);
            bool Near(DateOnly? d) => d is { } x && x >= from && x <= to;
            var population = Biz.Invoices.Where(i => i.IsPosted && i.DateOpened is not null && (Near(i.DatePosted) || Near(i.DateOpened))).ToList();
            var findings = new List<AuditFinding>();
            foreach (var inv in population)
            {
                DateOnly document = inv.DateOpened!.Value, posted = inv.DatePosted!.Value;
                var total = Biz.GetTotals(inv).Total;
                if (posted <= e.PeriodEnd && document > e.PeriodEnd)
                    findings.Add(Finding(test, "recorded-early", inv.Id.ToString(), "Document recorded before its period",
                        $"{DocName(inv)} of {Money(total)} is dated {Iso(document)} but was posted on {Iso(posted)}, inside the audited period.", FindingSeverity.High, AreaOfDoc(inv), total, inv.PostedTransactionId, entityId: inv.Id));
                else if (posted > e.PeriodEnd && document <= e.PeriodEnd)
                    findings.Add(Finding(test, "recorded-late", inv.Id.ToString(), "Document of the period recorded in the next period",
                        $"{DocName(inv)} of {Money(total)} is dated {Iso(document)} but was posted on {Iso(posted)}, after period end.", FindingSeverity.High, AreaOfDoc(inv), -total, inv.PostedTransactionId, entityId: inv.Id));
            }
            var value = population.Aggregate(Rational.Zero, (a, i) => a + Biz.GetTotals(i).Total);
            return Record(e, test, findings, population.Count, value, population.Count, value, $"Documents within {e.Settings.CutoffDays} days of period end.");
        });

    /// <summary>
    /// Duplicate detection: cash transactions with the same payee and amount and the same date or number, and
    /// documents of the same party with the same amount and date.
    /// </summary>
    public TestResult RunDuplicateDetection(AuditEngagement e) =>
        RunTest(e, TransactionsStep, AuditTest.DuplicateDetection, () =>
        {
            const AuditTest test = AuditTest.DuplicateDetection;
            var findings = new List<AuditFinding>();
            var cash = PeriodTransactions(e).Where(t => t.ReversalOf is null && t.ReversedBy is null && t.Splits.Any(s => s.Account is { } a && IsCashType(a.Type))).ToList();
            static Rational CashMove(Transaction t) => t.Splits.Where(s => s.Account is { } a && IsCashType(a.Type)).Aggregate(Rational.Zero, (a, s) => a + s.Value);
            foreach (var g in cash.Where(t => !CashMove(t).IsZero).GroupBy(t => (Payee: t.Description.Trim().ToUpperInvariant(), Amount: CashMove(t).Reduce())))
            {
                var list = g.OrderBy(t => t.PostedDate).ThenBy(t => t.EnteredAt).ToList();
                var seen = new HashSet<Guid>();
                for (int i = 0; i < list.Count; i++)
                {
                    if (seen.Contains(list[i].Id)) continue;
                    var same = list.Skip(i + 1).Where(t => !seen.Contains(t.Id) && (t.PostedDate == list[i].PostedDate || (t.Num.Length > 0 && t.Num == list[i].Num))).ToList();
                    if (same.Count == 0) continue;
                    foreach (var t in same) seen.Add(t.Id);
                    findings.Add(Finding(test, "duplicate-transaction", list[i].Id.ToString(), "Possible duplicate payment or receipt",
                        $"{same.Count + 1} transactions with the same payee and amount: {Describe(list[i])}; {string.Join("; ", same.Select(Describe))}.",
                        FindingSeverity.High, AreaOfTransaction(e, same[0]), g.Key.Amount.Abs() * same.Count, same[0].Id));
                }
            }
            var docs = PostedInvoices(e);
            foreach (var g in docs.Where(i => i.Owner is not null).GroupBy(i => (Owner: Biz.EndOwnerOf(i.Owner!).Id, Type: Biz.GetInvoiceType(i), Date: i.DateOpened, Total: Biz.GetTotals(i).Total.Reduce(), Ref: i.BillingId.Trim())).Where(g => g.Count() > 1))
            {
                var list = g.ToList();
                findings.Add(Finding(test, "duplicate-document", list[0].Id.ToString(), "Possible duplicate document",
                    $"{list.Count} documents of the same party with the same date and amount: {string.Join("; ", list.Select(DocName))}.",
                    FindingSeverity.High, AreaOfDoc(list[0]), g.Key.Total * (list.Count - 1), list[1].PostedTransactionId, entityId: list[1].Id));
            }
            int n = cash.Count + docs.Count;
            return Record(e, test, findings, n, Rational.Zero, n, Rational.Zero, "Cash transactions and documents of the period.");
        });

    private static (string Prefix, long Number)? ParseNumber(string text)
    {
        text = text.Trim();
        int i = text.Length;
        while (i > 0 && char.IsAsciiDigit(text[i - 1])) i--;
        return i == text.Length || text.Length - i > 18 ? null : (text[..i], long.Parse(text[i..], System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Completeness of sequences: gaps in the numbers of customer documents, vendor documents and employee vouchers
    /// issued in the period, and in the cheque numbers of each bank account. The number of a voided cheque counts as
    /// accounted for.
    /// </summary>
    public TestResult RunSequenceCompletenessTest(AuditEngagement e) =>
        RunTest(e, TransactionsStep, AuditTest.SequenceCompleteness, () =>
        {
            const AuditTest test = AuditTest.SequenceCompleteness;
            var findings = new List<AuditFinding>();
            int sequences = 0, items = 0;
            void Check(string name, string key, IEnumerable<string> inPeriod, IEnumerable<string> all, AccountArea area, Guid? accountId)
            {
                foreach (var g in inPeriod.Select(ParseNumber).Where(x => x is not null).Select(x => x!.Value).GroupBy(x => x.Prefix))
                {
                    var used = g.Select(x => x.Number).ToList();
                    if (used.Count < 2) { items += used.Count; continue; }
                    sequences++; items += used.Count;
                    var present = all.Select(ParseNumber).Where(x => x is not null && x.Value.Prefix == g.Key).Select(x => x!.Value.Number).ToHashSet();
                    long min = used.Min(), max = used.Max();
                    if (max - min > 100_000) continue;                                       // not a running sequence
                    var missing = new List<long>();
                    for (long n = min + 1; n < max; n++) if (!present.Contains(n)) missing.Add(n);
                    if (missing.Count > 0)
                        findings.Add(Finding(test, "sequence-gap", key + "/" + g.Key, $"Gap in the {name} number sequence",
                            $"{name} numbers {g.Key}{min}..{g.Key}{max}: {missing.Count} missing ({string.Join(", ", missing.Take(20).Select(n => g.Key + n))}{(missing.Count > 20 ? ", ..." : "")}).",
                            FindingSeverity.Medium, area, accountId: accountId));
                }
            }
            foreach (var family in new[] { OwnerType.Customer, OwnerType.Vendor, OwnerType.Employee })
            {
                var docs = Biz.Invoices.Where(i => i.Owner is { } o && Biz.EndOwnerOf(o).Type == family && i.Number.Length > 0).ToList();
                var area = family == OwnerType.Customer ? AccountArea.Revenue : AccountArea.Expenses;
                Check($"{family.ToString().ToLowerInvariant()} document", family.ToString(),
                    docs.Where(i => (i.DatePosted ?? i.DateOpened) is { } d && InPeriod(e, d)).Select(i => i.Number), docs.Select(i => i.Number), area, null);
            }
            foreach (var a in Book.Accounts.Where(a => a.Type == AccountType.Bank))
            {
                var payments = a.Splits.Where(s => s.Amount.IsNegative && !IsBusinessInvoice(s.Transaction)).ToList();
                // a voided cheque keeps its number but its amounts are zero: the number is accounted for, not missing
                var voided = a.Splits.Where(s => s.Transaction.IsVoided && !IsBusinessInvoice(s.Transaction)).Select(s => s.Transaction.Num).ToList();
                Check($"cheque ({a.Name})", a.Id.ToString(), payments.Where(s => InPeriod(e, s.Transaction.PostedDate)).Select(s => s.Transaction.Num),
                    payments.Select(s => s.Transaction.Num).Concat(voided), AccountArea.CashAndBank, a.Id);
            }
            return Record(e, test, findings, items, Rational.Zero, items, Rational.Zero, $"{sequences} number sequence(s) checked.");
        });

    private static bool IsBusinessInvoice(Transaction t) => t.Slots.GetString(WellKnownSlots.BusinessTransactionType) == BusinessModule.TxnTypeInvoice;

    // A transaction is supported when it carries a document reference or is backed by a business document or party.
    private bool IsSupported(Transaction t) =>
        t.DocumentReferences.Count > 0
        || (t.Slots.Get<Guid?>(WellKnownSlots.BusinessInvoiceId) is { } inv && Biz.Invoices.Find(inv) is not null)
        || (IsBusiness(t) && !IsBusinessInvoice(t) && t.Splits.Any(s => s.LotId is not null));

    /// <summary>
    /// Vouching (ledger to supporting document): sampled transactions of the period at or above the minimum amount
    /// must carry a document reference or be backed by a business document.
    /// </summary>
    public TestResult RunVouching(AuditEngagement e, TestOptions? options = null) =>
        RunTest(e, TransactionsStep, AuditTest.Vouching, () =>
        {
            const AuditTest test = AuditTest.Vouching;
            var minimum = e.Settings.VouchingMinimumAmount ?? e.Materiality?.ClearlyTrivialThreshold ?? Rational.Zero;
            var population = PeriodTransactions(e).Where(t => Magnitude(t) >= minimum && !Magnitude(t).IsZero).ToList();
            var pick = Pick(e, test, population, t => t.Id, Magnitude, options);
            var findings = new List<AuditFinding>();
            foreach (var t in pick.Items.Where(t => !IsSupported(t)))
                findings.Add(Finding(test, "unsupported", t.Id.ToString(), "No supporting document",
                    $"{Describe(t)}, entered by {t.EnteredBy}, has no document reference.", FindingSeverity.Medium, AreaOfTransaction(e, t), transactionId: t.Id));
            return Record(e, test, findings, pick.PopulationCount, pick.PopulationValue, pick.Items.Count, pick.TestedValue, $"Transactions of {Money(minimum)} or more.", sampling: pick.Method, seed: pick.Seed);
        });

    /// <summary>
    /// Tracing (document to ledger): sampled documents dated or posted in the period are followed into the ledger;
    /// a document of the period that was never posted, or whose ledger entry is missing, voided or dated differently,
    /// is an exception.
    /// </summary>
    public TestResult RunTracing(AuditEngagement e, TestOptions? options = null) =>
        RunTest(e, TransactionsStep, AuditTest.Tracing, () =>
        {
            const AuditTest test = AuditTest.Tracing;
            var population = Biz.Invoices.Where(i => i.Active && i.Entries.Count > 0 && ((i.DateOpened is { } o && InPeriod(e, o)) || (i.DatePosted is { } p && InPeriod(e, p))))
                .OrderBy(i => i.DateOpened).ThenBy(i => i.Number, StringComparer.Ordinal).ToList();
            var pick = Pick(e, test, population, i => i.Id, i => Biz.GetTotals(i).Total, options);
            var findings = new List<AuditFinding>();
            foreach (var inv in pick.Items)
            {
                var total = Biz.GetTotals(inv).Total;
                var txn = Biz.GetPostedTransaction(inv);
                if (!inv.IsPosted)
                    findings.Add(Finding(test, "unrecorded-document", inv.Id.ToString(), "Document of the period is not recorded in the ledger",
                        $"{DocName(inv)} of {Money(total)}, dated {Iso(inv.DateOpened!.Value)}, has not been posted.", FindingSeverity.High, AreaOfDoc(inv), -total, entityId: inv.Id));
                else if (txn is null || txn.IsVoided)
                    findings.Add(Finding(test, "ledger-entry-missing", inv.Id.ToString(), "Ledger entry of a posted document is missing or voided",
                        $"{DocName(inv)} of {Money(total)} is marked posted but its ledger entry is {(txn is null ? "missing" : "voided")}.", FindingSeverity.High, AreaOfDoc(inv), -total, txn?.Id, entityId: inv.Id));
                else if (txn.PostedDate != inv.DatePosted)
                    findings.Add(Finding(test, "date-differs", inv.Id.ToString(), "Ledger date differs from the document's posting date",
                        $"{DocName(inv)}: posted {Iso(inv.DatePosted!.Value)} per document, {Iso(txn.PostedDate)} per ledger.", FindingSeverity.Medium, AreaOfDoc(inv), transactionId: txn.Id, entityId: inv.Id));
            }
            return Record(e, test, findings, pick.PopulationCount, pick.PopulationValue, pick.Items.Count, pick.TestedValue, "Documents dated or posted in the period.", sampling: pick.Method, seed: pick.Seed);
        });

    // ------------------------------------------------------------------------------------------ likelihood of misstatement

    /// <summary>
    /// Assesses the likelihood of misstatement in the financial statements per area from the Phase II results:
    /// High when the misstatements found in the area reach performance materiality or a relied-on control failed and
    /// exceptions were found; Moderate when there are exceptions or a control failed; Low otherwise. The assessment
    /// drives the extent of Phase III (evidence extent and sample sizes are recomputed). Auditor overrides are kept.
    /// </summary>
    public IReadOnlyList<AreaRiskAssessment> AssessLikelihoodOfMisstatement(AuditEngagement e) =>
        Change(e, "likelihood.assessed", "", LikelihoodStep, () =>
        {
            Open(e, LikelihoodStep);
            var pm = e.Materiality?.PerformanceMateriality;
            var substantive = e.Findings.Where(f => f.Step == TransactionsStep && f.Severity != FindingSeverity.Info && f.Disposition is not (FindingDisposition.Dismissed or FindingDisposition.Explained)).ToList();
            bool controlsFailed = e.TestResults.Any(r => r.ControlEffective == false);
            foreach (var r in e.RiskAssessments.Where(r => r.InScope && !r.LikelihoodOverridden))
            {
                var mine = substantive.Where(f => f.Area == r.Area).ToList();
                var amount = mine.Aggregate(Rational.Zero, (a, f) => a + (f.Amount?.Abs() ?? Rational.Zero));
                bool failedHere = controlsFailed && r.PlanToRelyOnControls;
                r.LikelihoodOfMisstatement =
                    (pm is { } p && amount >= p) || (failedHere && mine.Count > 0) ? Likelihood.High
                    : mine.Count > 0 || failedHere ? Likelihood.Moderate : Likelihood.Low;
                r.LikelihoodRationale = $"{mine.Count} exception(s) in substantive tests of transactions totalling {Money(amount)}" +
                                        (failedHere ? "; controls relied on did not operate effectively" : "") + ".";
            }
            RecomputeRisk(e);
            return (IReadOnlyList<AreaRiskAssessment>)e.RiskAssessments.Where(r => r.InScope).ToList();
        });

    /// <summary>Overrides the assessed likelihood of misstatement of an area with a recorded justification.</summary>
    public void OverrideLikelihood(AuditEngagement e, AccountArea area, Likelihood likelihood, string justification)
    {
        if (string.IsNullOrWhiteSpace(justification)) throw BadArgument("A justification is required.");
        Change(e, "likelihood.overridden", $"{area} = {likelihood}", LikelihoodStep, () =>
        {
            Open(e, LikelihoodStep);
            var r = RiskOf(e, area);
            r.LikelihoodOfMisstatement = likelihood; r.LikelihoodOverridden = true; r.LikelihoodRationale = justification;
            RecomputeRisk(e);
        });
    }
}
