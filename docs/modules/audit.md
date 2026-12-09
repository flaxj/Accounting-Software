# AccountingSoftware.Audit

The financial audit feature. It performs a financial audit of a book following the phases and steps of the
Wikipedia article "Financial audit" (https://en.wikipedia.org/wiki/Financial_audit), named as the article names them.
Everything is UI-free: one service (`AuditService`) over a kernel `Book`, one persisted entity (`AuditEngagement`)
that holds the whole working-paper file.

```csharp
using AccountingSoftware.Core;
using AccountingSoftware.Audit;

AuditModule.Register();            // once at start-up, BEFORE loading any book (idempotent); also registers
                                   // Business, Reconciliation and Scheduling, whose data the audit reads
var audit = book.Audit();          // cheap facade; create per component
```

Conventions

- Money is `Rational` (exact). Percentages are `Rational` in percent (`5` = 5 %); risks are fractions (`5/100`).
- The audit never changes ledger data: it reads transactions, accounts, the journal, Business documents,
  reconciliation history, budgets and prices, and writes only its own `AuditEngagement`.
- Every mutating call must run as an engagement team member: `book.Execute(user, _ => audit.X(...))`. The user
  is recorded on working papers, sign-offs and the audit trail.
- Errors are `AccountingException`. `InvalidState` = a workflow rule (message lists what is missing, fit to show),
  `InvalidArgument` = bad input, `ReadOnly` = the engagement is locked because the report was issued,
  `NotFound` = unknown id.
- All data is on the engagement object (plain lists of plain classes); bind the UI to it directly and call the
  service for changes. After a change the same object is updated in place.

## 1. The workflow

`AuditWorkflow.Steps` is the static definition (13 steps in 4 phases, with titles and prerequisites);
`engagement.Steps` holds the state of each (`StepStatus`: NotStarted, InProgress, Completed, NotApplicable).

| Phase (`AuditPhase`, `AuditWorkflow.PhaseTitle`) | Step (`AuditStepId`) | Prerequisites |
|---|---|---|
| Phase I: plan and design an audit approach | 1 AcceptClientAndPerformInitialPlanning | - |
| | 2 UnderstandClientBusinessAndIndustry | 1 |
| | 3 AssessClientBusinessRisk | 2 |
| | 4 SetMaterialityAndAssessAcceptedAuditRiskAndInherentRisk | 3 |
| | 5 UnderstandInternalControlAndAssessControlRisk | 4 |
| | 6 DevelopOverallAuditPlanAndAuditProgram | 5 |
| Phase II: perform tests of controls and substantive tests of transactions | 7 PerformTestsOfControls | 6 |
| | 8 PerformSubstantiveTestsOfTransactions | 6 |
| | 9 AssessLikelihoodOfMisstatementInFinancialStatements | 7, 8 |
| Phase III: perform analytical procedures and tests of details of balances | 10 PerformAnalyticalProcedures | 9 |
| | 11 PerformTestsOfDetailsOfBalances | 9 |
| Phase IV: complete the audit and issue an audit report | 12 AccumulateEvidenceAndFormOverallConclusion | 10, 11 |
| | 13 IssueAuditReport | 12 |

Rules enforced by the service

- A step can be worked on only when its prerequisites are Completed (or NotApplicable). Working on a step starts it
  automatically. `GetBlockers(e, step)` lists unmet prerequisites.
- `CompleteStep` is the preparer's sign-off and fails while required work is missing; `GetCompletionIssues(e, step)`
  returns the list to show. `ReviewStep` is the reviewer's sign-off; the reviewer must be a different team member.
- Only step 7 (tests of controls) may be `NotApplicable`, and only when control risk is kept at maximum for every
  area: `SkipTestsOfControls(e, reason)` sets control risk to maximum, removes the tests of controls from the program,
  raises the substantive extent and marks the step. `MarkNotApplicable` does the last part and refuses otherwise.
  Both check everything first: when tests of controls were already performed the call fails and nothing is changed.
- A completed step is closed. `ReopenStep(e, step, reason)` clears its sign-offs and re-opens every completed step
  that depends on it (the opinion, if formed, is withdrawn).
- `IssueReport` completes step 13 and locks the engagement permanently.

```csharp
var e = book.Execute("partner", _ => audit.CreateEngagement("Widget Works Ltd", new DateOnly(2025, 1, 1), new DateOnly(2025, 12, 31)));
// the creator is the lead auditor; add the team
book.Execute("partner", _ => audit.AddTeamMember(e, "senior", TeamRole.Senior, "Sam Senior"));

foreach (var def in AuditWorkflow.Steps)                      // render the stepper
{
    var s = e.Step(def.Step);
    Console.WriteLine($"{AuditWorkflow.PhaseTitle(def.Phase)} / {def.Title}: {s.Status}, prepared {s.PreparedBy}, reviewed {s.ReviewedBy}");
    foreach (var issue in audit.GetCompletionIssues(e, def.Step)) Console.WriteLine("  to do: " + issue);
}

book.Execute("senior",  _ => audit.CompleteStep(e, AuditStepId.AssessClientBusinessRisk, "Business risk is moderate."));
book.Execute("partner", _ => audit.ReviewStep(e, AuditStepId.AssessClientBusinessRisk));
```

Working papers on every step (`AuditStep`): `AddNote`, `AddEvidence` / `RemoveEvidence` (an `EvidenceItem` has the
`EvidenceMethod` of the article, a description, document references and optional links to transactions and
accounts), `SetConclusion`.

Engagement header: `UpdateEngagement(e, h => ...)`. The callback gets a detached `EngagementHeader` (not the
engagement), so only header fields can be changed: `ClientName`, `Addressee`, `AuditFirm`, `Regulator` (e.g. "ASIC"),
`ReportingFramework`, `ReportingBasis` (international standards, national GAAP, `CashBasis`, `OtherBasis`),
`AuditingStandards`, `PeriodStart/End`, `InterimDate`, `PriorPeriodStart/End`, `Seed` (base seed of all samples).
The header is validated before anything is applied (a rejected update changes nothing) and the changed fields are
written to the audit trail. Dates the work depends on are gated by the workflow (`InvalidState` otherwise; re-open
the step first):

| Field | Can change while | Effect of a change |
|---|---|---|
| `PeriodStart`, `PeriodEnd` | step 4 (materiality) is not completed | materiality, test results, findings, samples, confirmations are cleared, procedures return to planned, the opinion is withdrawn (`work.invalidated` in the trail); a default comparative period follows |
| `InterimDate`, `Seed` | step 6 (plan) is not completed | interim balances and roll-forward lines are cleared |
| `PriorPeriodStart/End` | step 10 (analytical procedures) is not completed | the comparisons with the prior period must be run again |
| any field | step 12 is not signed | - |

Everything else has its own method: team (`AddTeamMember`, `RemoveTeamMember`), lead auditor
(`ChangeLeadAuditor(e, user)`: only the current lead auditor, the new one must be on the team and has to call
`DeclareIndependence` again before the report can be issued; a formed opinion is withdrawn).

Thresholds of the engines: `UpdateSettings(e, s => ...)` (`AuditSettings`: authorization threshold, tolerable
deviation rate, cutoff days, analytics thresholds, allowance loss rates, holidays, ...). The callback gets a copy
that is validated before it replaces the settings. A setting that feeds a test which already has a result (e.g.
`TolerableDeviationRate` and the four tests of controls) cannot change once the step of that test is completed;
while the step is open the stale result is removed and the procedure returns to planned (run it again).

## 2. Phase I

```csharp
// 1 Accept client and perform initial planning
foreach (var q in e.Acceptance.Checklist) audit.AnswerAcceptance(e, q.Key, ChecklistAnswer.Yes);   // an unexpected answer needs a comment
audit.RecordEngagementLetter(e, new DateOnly(2026, 1, 20), "EL-2025-01");
var threat = audit.AddIndependenceThreat(e, IndependenceThreatType.NonAuditServices, "Tax advice provided", safeguard: "Separate team");
audit.SetSafeguard(e, threat.Id, "Second partner review");            // "" removes the safeguard
audit.DeclareIndependence(e);          // lead auditor only; e.Independence.Statement is the declaration text
audit.AcceptClient(e);

// 2 Understand the client's business and industry: seven entries (the article's six items, the first one -
//   external factors including the reporting framework - split in two), each a question and a free-text response
foreach (var u in e.Understanding) audit.DocumentUnderstanding(e, u.Area, "...");

// 3 Assess client's business risk
audit.AddBusinessRisk(e, new BusinessRisk { Description = "Single customer", Likelihood = Likelihood.High, Impact = Likelihood.Moderate,
    AffectedAreas = { AccountArea.Revenue }, Assertions = { Assertion.Existence }, Response = "Extended revenue testing" });

// 4 Set materiality and assess accepted audit risk and inherent risk
var benchmarks = audit.GetMaterialityBenchmarks(e);                      // amounts from kernel balances
var m = audit.SetMateriality(e, MaterialityBenchmark.TotalRevenue);      // default 1 %; performance 75 %, clearly trivial 5 %
audit.SetAcceptedAuditRisk(e, new Rational(5, 100));
audit.AssessInherentRisk(e, AccountArea.Revenue, RiskLevel.High, "Presumed fraud risk");

// 5 Understand internal control and assess control risk
var c = audit.AddControl(e, new InternalControl { Area = AccountArea.None, Objective = "...", Description = "Manager approves > 1,000",
    TestedBy = AuditTest.TransactionAuthorization });
audit.EvaluateControlDesign(e, c.Id, ControlDesignEvaluation.Effective);
audit.AssessControlRisk(e, AccountArea.Revenue, RiskLevel.Low);          // below Maximum needs an effectively designed control

// 6 Develop overall audit plan and audit program
audit.GeneratePlanAndProgram(e);       // e.Plan (text sections), e.Program (PlannedProcedure list)
```

- Independence: a significant threat without a safeguard makes `e.Independence.Impaired` true. While impaired,
  `DeclareIndependence(e)` refuses the standard "no contraventions" statement (pass an explicit statement that
  discloses the threats, or record safeguards first) and only a disclaimer can be formed. Whenever
  `AddIndependenceThreat` / `SetSafeguard` flips `Impaired` (either way) a formed opinion is withdrawn; under a signed
  step 12 the call is refused. `GetIssueBlockers` also refuses a non-disclaimer opinion while impaired.
- Checklist answers (acceptance, subsequent events, going concern, management representations) are inquiries: each
  answer also puts an `EvidenceItem` with `Method = Inquiry` and `Key = "checklist/<list>/<question key>"` into the
  working paper of its step (replaced when the question is answered again).
- Account areas: `e.RiskAssessments` has one `AreaRiskAssessment` per `AccountArea` (cash and bank, receivables,
  inventory, fixed assets, investments, payables, equity, revenue, expenses, ...). Accounts map to areas by type and
  name (`audit.AreaOf(e, account)`); override with `AssignArea(e, account, area)`. Areas without balance or activity
  are out of scope (`InScope == false`).
- Each area row shows `InherentRisk`, `ControlRisk`, `RevisedControlRisk` (after tests of controls),
  `PlannedDetectionRisk`, `Extent` (`EvidenceExtent`), `Approach` and `LikelihoodOfMisstatement`.
- The program: standard (catalogue) procedures can be edited or removed (`UpdateProcedure`, `RemoveProcedure`) only
  while step 6 is open; auditor-defined ones (`AddProcedure`, `Test == Custom`) while their own step is open.
  `UpdateProcedure` hands the callback a draft and validates it before applying.
  `GeneratePlanAndProgram` can be re-run and keeps custom and performed procedures. Engines mark their procedures
  performed; custom ones use `CompleteProcedure`. `ReviewProcedure` / `ReviewAllProcedures` (different user).
  `MarkProcedureNotPerformed` records a scope limitation.
- Reliance on controls (`PlanToRelyOnControls`, control risk assessed below maximum) must rest on tests of controls:
  step 6 cannot be completed without them in the program; removing one or recording it as not performed puts
  control risk of the areas it covers at maximum (detection risk, extent and sample sizes are recomputed); step 7
  cannot be completed while an area relies on a test that has no result.
- `Approach` (`SubstantiveApproach`) follows control risk and drives Phase III: with `AnalyticalProceduresEmphasis`
  (control risk low) the planned detail-sample size is halved and a flagged fluctuation must be corroborated, not
  only explained; `Combined` plans three quarters; `TestsOfDetailsEmphasis` the full size
  (`PlannedSampleSize(e, area, nature)`).
- `audit.GetFinancials(e)` / `GetPriorFinancials(e)` give the `FinancialSnapshot` used everywhere (totals per area,
  per account, net income).

## 3. Phase II

All engines return a `TestResult` (population, items tested, sampling method and seed, exceptions, deviation rate,
known and projected misstatement, conclusion) and store `AuditFinding`s on the engagement (`e.FindingsOf(test)`),
each linked to the transaction / account / document / split it concerns, with a `Kind`, a severity and, where it has
a monetary effect, an `Amount`. Re-running a test replaces its findings and keeps the auditor's dispositions.
`AuditFinding.FromSample` is true for a finding in a sampled item; only those are extrapolated to the population
(e.g. the suspense-account scan of `RunPostingCheck` is complete and is not extrapolated). `TestResult.KnownMisstatement`
and `ProjectedMisstatement` are computed from the findings that are open or dispositioned as misstatements
(informational, explained and dismissed findings do not count; signed amounts net in the extrapolation) and are
refreshed when a finding is resolved.

```csharp
audit.LoadPriceList(e, new[] { new ApprovedPrice { Item = "Widget", UnitPrice = 25 } });      // for the pricing test

// 7 Perform tests of controls
IReadOnlyList<TestResult> controls = audit.RunTestsOfControls(e);
//   or: RunTransactionAuthorizationTest, RunAccountReconciliationsTest, RunSegregationOfDutiesTest, RunITGeneralControlsTest

// 8 Perform substantive tests of transactions
var results = audit.RunSubstantiveTestsOfTransactions(e);                 // samples of the program's size, seeded
var all     = audit.RunVouching(e, TestOptions.All);                      // whole population
var sample  = audit.RunVouching(e, new TestOptions { SampleSize = 25, Method = SamplingMethod.Random, Seed = 7 });
//   RunPostingCheck, RunCastingCheck, RunRecomputation, RunPricingAccuracyTest, RunCutoffTest,
//   RunDuplicateDetection, RunSequenceCompletenessTest, RunVouching, RunTracing

audit.ResolveFinding(e, finding.Id, FindingDisposition.Explained, "Voucher inspected.");
//   dispositions: Open, Explained, Misstatement, ControlDeficiency, Dismissed
//   Misstatement puts a finding with an amount into e.Misstatements at once (and the projection of its sample);
//   any other disposition takes it out again. A formed opinion is withdrawn.

// 9 Assess likelihood of misstatement in financial statements
audit.AssessLikelihoodOfMisstatement(e);        // per area from the Phase II results; drives extent and sample sizes of Phase III
audit.OverrideLikelihood(e, AccountArea.Equity, Likelihood.High, "Unusual capital movements");
```

| Engine | Finds (`AuditFinding.Kind`) |
|---|---|
| `RunTransactionAuthorizationTest` | `unapproved`, `self-approved` (transactions at or above `Settings.AuthorizationThreshold`) |
| `RunAccountReconciliationsTest` | `never-reconciled`, `not-reconciled-to-period-end`, `old-unreconciled-items`, `reconciled-balance-differs` |
| `RunSegregationOfDutiesTest` | `enter-and-approve`, `vendor-document-payment`, `customer-document-payment`, `record-and-reconcile`, `single-user` |
| `RunITGeneralControlsTest` | `no-period-lock`, `journal-gap`, `journal-time-reversal`, `read-only-override`, `prior-period-change`, `closed-period-entry`, `backdated`; informational: `weekend-or-holiday-entry`, `round-amount` |
| `RunPostingCheck` | `wrong-control-account`, `line-not-in-ledger-account`, `inconsistent-account`, `suspense-posting` |
| `RunCastingCheck` | `journal-does-not-cast`, `ledger-does-not-cast`, `document-does-not-cast` |
| `RunRecomputation` | `recomputation-difference` (invoice extensions, taxes and totals against the ledger) |
| `RunPricingAccuracyTest` | `price-deviation` (against the approved price list) |
| `RunCutoffTest` | `recorded-early`, `recorded-late` |
| `RunDuplicateDetection` | `duplicate-transaction`, `duplicate-document` |
| `RunSequenceCompletenessTest` | `sequence-gap` (document numbers, cheque numbers; the number of a voided cheque counts as accounted for) |
| `RunVouching` | `unsupported` (ledger entry without supporting document) |
| `RunTracing` | `unrecorded-document`, `ledger-entry-missing`, `date-differs` |

Tests of controls are evaluated per attribute, never as one pooled rate. Each attribute has its own deviation rate
(deviations over the items that could deviate) and the test fails when any rate exceeds
`Settings.TolerableDeviationRate`; `TestResult.DeviationRate` is the highest attribute rate and the conclusion lists
every attribute. Entity-level failures are not rated at all, they fail the control outright:

| Test | Rated attributes | Fails outright |
|---|---|---|
| Transaction authorization | unapproved or self-approved / transactions at or above the threshold | - |
| Account reconciliations | accounts with a deviation / bank, cash and credit accounts | - |
| Segregation of duties | self-approved / approved transactions; one-user parties / parties with activity; reconciliations with own entries / reconciliations | `single-user` |
| IT general controls | `closed-period-entry` and `backdated`, each / transactions entered since period start | `no-period-lock`, `journal-gap`, `journal-time-reversal`, `read-only-override`, `prior-period-change` |

A failed test has `ControlEffective == false`; control risk of the areas it covers is revised to maximum
(`RevisedControlRisk`), planned detection risk and the extent of substantive work are recomputed, and the deviations
appear in the management letter. The same happens when a test of controls is recorded as not performed.

## 4. Phase III

```csharp
// 10 Perform analytical procedures
var items = audit.RunAnalyticalProcedures(e);       // AnalyticalItem: Current, Expectation, Difference, DifferencePercent, Flagged
foreach (var i in items.Where(i => i.Flagged)) audit.ExplainFluctuation(e, i.Id, "New lease from July; contract inspected.");
//   tests: PeriodComparison, BudgetComparison (when a Scheduling budget covers the period), CommonSizeAnalysis, RatioAnalysis, MonthlyTrend
//   every flagged fluctuation must be explained before the step can be completed (and corroborated where the
//   area's approach is AnalyticalProceduresEmphasis)
//   MonthlyTrend: each month against the median of the OTHER months; outlier when it deviates by more than
//   Settings.TrendOutlierFactor x their median absolute deviation; needs AuditService.MinimumTrendMonths (4) months,
//   otherwise the result's conclusion says that the analysis could not be applied

// 11 Perform tests of details of balances
audit.ReperformBankReconciliation(e, bank, statementDate, statementBalance, "Statement 12/2025");
foreach (var c in audit.SelectBankConfirmations(e)) { /* send */ }
foreach (var c in audit.SelectReceivableConfirmations(e)) { /* send */ }
audit.RecordConfirmationReply(e, c.Id, confirmedAmount);        // a difference becomes a finding
audit.ResolveConfirmationDifference(e, c.Id, "Deposit in transit");
audit.RecordNoReply(e, c.Id);                                   // then one of:
audit.RecordAlternativeProcedures(e, c.Id, "Subsequent receipt inspected");
audit.RecordConfirmationScopeLimitation(e, c.Id, ScopeSignificance.Limited, "No reply, no other evidence");   // -> e.ScopeLimitations
audit.AddConfirmation(e, AccountArea.OtherLiabilities, "Lawyer", 0);     // any other confirmation
audit.RunAgingAndAllowanceReview(e);                // Settings.AllowanceAccountIds, Settings.AllowanceRates
audit.RunSubsequentReceiptsTest(e);
audit.RunUnrecordedLiabilitiesSearch(e);
audit.ReconcileVendorStatement(e, vendor, statementBalance);
audit.RecordPhysicalCount(e, inventoryAccount, countDate, "Warehouse team", new[] { new CountLine { Item = "Widget", Quantity = 380, UnitCost = new Rational(125, 10) } },
    observedByAuditor: true);   // also records Observation evidence and performs the planned CountObservation procedure
audit.RunAdditionsAndDisposalsVouching(e);
audit.RecomputeDepreciation(e, new DepreciationCheck { Asset = "Van", Cost = 12000, UsefulLifeMonths = 60,
    Method = DepreciationMethod.StraightLine, InServiceDate = new DateOnly(2025, 7, 1), RecordedDepreciation = 1500 });
audit.RunInvestmentValuation(e);

var s = audit.SelectDetailSample(e, AccountArea.Expenses);       // monetary-unit sample of the planned size, seeded
audit.RecordSampleItem(e, s.Id, s.Items[0].SplitId, auditedValue, "Lease says 1,111.05");
audit.AcceptRemainingSampleItems(e, s.Id, "Agreed to invoice");
audit.EvaluateDetailSample(e, s.Id);                // known and projected misstatement, upper limit in the conclusion

audit.RunYearEndScrutiny(e);

// hard close (e.InterimDate set before the plan is signed)
audit.CaptureInterimBalances(e);                    // step 8: fixes the balances audited at the interim date (done automatically when step 8 is completed)
audit.PerformRollForward(e);                        // interim balance + movements = period-end balance? flags accounts that need testing
audit.RunRollForwardTesting(e);                     // vouches the movements of the roll-forward period of the flagged accounts
```

- Receivable confirmations: `SelectReceivableConfirmations` stores how the sample was drawn in
  `e.ConfirmationSelections` (population count and value, method, seed, interval). The `TestResult` then describes the
  receivable ledger, not the sample, and differences are projected to it (monetary-unit projection: tainting x
  interval; ratio projection for other methods). The result is recorded once no request is outstanding; a request
  with `NoReply` blocks step 11 until alternative procedures or a scope limitation is recorded. When no reply and no
  alternative evidence was obtained at all the conclusion says that the procedure provides no evidence.
- Inventory: the program plans `PhysicalCount` and `CountObservation` (evidence method Observation). The latter is
  performed by `RecordPhysicalCount(..., observedByAuditor: true)` or manually with `CompleteProcedure`.
- Roll-forward: `RollForwardLine.Difference` compares the period-end balance with the balance captured at the
  interim date (`e.InterimBalances`) plus the movements since; it is non-zero when entries dated on or before the
  interim date were added, changed or removed after the interim work (finding `roll-forward-difference`).
  `InterimBalanceCaptured == false` means no capture existed and the ledger as it is now was used.
  Lines with `NeedsTesting` (movement at or above performance materiality) must be vouched: `RunRollForwardTesting`
  sets `Tested`, `TransactionsTested`, `UnsupportedCount` and adds a `roll-forward-unsupported` finding per
  transaction without a supporting document. Step 11 cannot be completed while a flagged line is untested.

State to show: `e.Analytics`, `e.BankReconciliations`, `e.Confirmations`, `e.ConfirmationSelections`,
`e.VendorStatements`, `e.CountSheets`, `e.DepreciationChecks`, `e.DetailSamples`, `e.InterimBalances`,
`e.RollForward`, `e.TestResults`, `e.Findings`.

Sampling is in the static `SamplingService` and can be used on its own:
`Random`, `Systematic`, `Stratified`, `MonetaryUnit`, `Select(method, items, size, seed)`, `SampleSize(...)`,
`AttributeSampleSize(...)`, `ProjectRatio`, `ProjectStratified`, `ProjectMonetaryUnit`. The same seed always gives the
same sample; method and seed are stored on every `TestResult` and `DetailSample`.

## 5. Phase IV

```csharp
// 12 Accumulate evidence and form an overall conclusion
audit.AccumulateMisstatements(e);                               // open findings with a monetary effect and sample projections -> e.Misstatements
audit.AddMisstatement(e, new Misstatement { Description = "...", Amount = 2500, Area = AccountArea.Revenue,
    Type = MisstatementType.Factual, Classification = MisstatementClassification.Error, Cause = MisstatementCause.Error });
audit.AddMisstatement(e, new Misstatement { Description = "Related parties not disclosed", Area = AccountArea.Revenue,
    Classification = MisstatementClassification.OmittedDisclosure,         // no amount: QualitativelyMaterial = true or a
    QualitativeAssessment = "0.2 % of revenue, market terms" });            // QualitativeAssessment is required
audit.AssessMisstatement(e, id, MisstatementClassification.InappropriateAccountingPolicy, qualitativelyMaterial: true, "...");
audit.SetMisstatementCorrected(e, id);                          // management booked the correction
MisstatementSummary sum = audit.GetMisstatementSummary(e);      // against materiality: individually, in aggregate, by nature

audit.AddScopeLimitation(e, "Count not attended", AccountArea.Inventory, ScopeSignificance.Limited);
audit.AddSuspectedContravention(e, "Dividends paid out of capital", "Corporations Act 2001 s 254T");
audit.AssessContravention(e, id, reportable: true, "...");  audit.ReportContraventionToRegulator(e, id, date, "ASIC-2026-0042");
audit.AddControlDeficiency(e, new ControlDeficiency { Description = "...", Recommendation = "..." });

foreach (var q in e.SubsequentEvents)          audit.AnswerSubsequentEvents(e, q.Key, q.Expected);
foreach (var q in e.GoingConcern)              audit.AnswerGoingConcern(e, q.Key, q.Expected);
foreach (var q in e.ManagementRepresentations) audit.AnswerManagementRepresentation(e, q.Key, q.Expected);

EvidenceSufficiency ok = audit.CheckEvidenceSufficiency(e);     // Issues: what is still missing
OpinionRecommendation rec = audit.RecommendOpinion(e);          // opinion + reasons
audit.FormOpinion(e);                                           // accept the recommendation, or:
audit.FormOpinion(e, new OpinionRequest { Opinion = OpinionType.Unqualified, OverrideJustification = "..." });
audit.FormOpinion(e, new OpinionRequest { MisstatementsPervasive = true, MisstatementNature = "...", MisstatementSize = 20000 });   // adverse
audit.FormOpinion(e, new OpinionRequest { DisclaimerReasons = "..." });                                                             // disclaimer

// 13 Issue audit report
AuditReportDocument preview = audit.PreviewReport(e);           // .Text and .Html
string letter = audit.GetManagementLetter(e);
IReadOnlyList<string> blockers = audit.GetIssueBlockers(e);
IssuedReport report = audit.IssueReport(e);                     // lead auditor only; locks the engagement
bool intact = audit.VerifyReport(e);                            // stored text still matches its SHA-256 hash
string json = audit.ExportWorkingPapers(e);                     // full working-paper file as JSON
```

Accumulation is part of step 12, not an option. A finding dispositioned as a misstatement enters `e.Misstatements`
when it is resolved; `AccumulateMisstatements` does the same for all findings still open and keeps the projected
misstatement of every sampled test in line with the current dispositions (explained or dismissed exceptions are not
projected; a projection that no longer applies is removed; misstatements whose finding has gone are removed).
`FormOpinion` runs the same accumulation before it judges the facts, and `CheckEvidenceSufficiency` reports a
misstatement-finding or projection missing from the summary, a misstatement-finding without an amount that was not
quantified (add it with `AddMisstatement` and `SourceFindingId`), and a misstatement without an amount that has no
qualitative assessment.

`MisstatementSummary`: amounts above the clearly-trivial threshold by type, area, account and classification;
`CountByClassification`; `NonMonetaryCount` / `UnassessedNonMonetaryCount` for misstatements without an amount
(omitted disclosures, accounting policies). Those are never counted as clearly trivial; they make the summary
`Material` when marked `QualitativelyMaterial`, and they are listed in the report appendix either way.

`GetIssueBlockers` additionally requires that the lead auditor made the independence declaration and that an
impaired independence is matched by a disclaimer.

Opinion rules (`OpinionType`): `Unqualified`, `Qualified` (material, not pervasive misstatement),
`QualifiedScopeLimitation` (scope limitation of limited significance), `Adverse` (material and pervasive; the report
states nature and size of the misstatement), `Disclaimer` (pervasive scope limitation or lack of independence; the
report states the reasons). Choosing an opinion other than the recommended one needs a justification, which is
recorded and printed in the report. Without independence only a disclaimer can be formed. Changing misstatements or
scope limitations withdraws a formed opinion; once step 12 is signed they cannot change without re-opening it.

The report always contains: opinion and basis-for-opinion paragraphs, management's responsibilities, the auditor's
responsibilities (reasonable, not absolute, assurance; fraud or error; sample basis; true and fair view; reporting of
suspected contraventions to the regulator), the independence declaration, the report on other legal and regulatory
requirements, an appendix of key findings (materiality, summary of misstatements, scope limitations, control tests),
signature and date. A cash-basis or other-basis engagement adds a "Basis of Accounting" paragraph.

Audit trail: `audit.GetAuditTrail(e)` (`AuditTrailEntry`: sequence, time, user, action, detail, step). Every change is
also written to the kernel journal as an event of category `AuditModule.JournalCategory`.

Persistence: `AuditEngagement` is a kernel module entity (discriminator `audit.engagement`); it is saved and loaded
with the book file by `BookSerializer`. `audit.Engagements` is the collection (several engagements per book).

## 6. Traceability: article -> implementation

| Article | Implemented by |
|---|---|
| Purpose: opinion on whether the statements are stated in accordance with specified criteria (international accounting standards; cash basis or another basis appropriate for the organisation) | `AuditEngagement.ReportingFramework`, `ReportingBasis` (incl. `CashBasis`, `OtherBasis`); `ReportWriter` opinion and "Basis of Accounting" paragraphs |
| Reasonable assurance that the statements are free of material misstatement, whether due to fraud or error | Report section "Auditor's Responsibilities for the Audit of the Financial Statements"; `MaterialityAssessment`; `MisstatementCause` (Error, Fraud) |
| Evidence gathered on a test basis (sampling) | `SamplingService`, `TestOptions`, `DetailSample`, `TestResult.Sampling/Seed` |
| Misstatement and its kinds per ISA 450 (error, omitted disclosure, inappropriate accounting policy) | `Misstatement`, `MisstatementClassification` (Error, OmittedDisclosure, InappropriateAccountingPolicy) |
| Phase I: planning of audit and design an audit approach (title normalised to "plan and design an audit approach") | `AuditPhase.PhaseI`, `AuditWorkflow` |
| - Accept client and perform initial planning | `AuditStepId.AcceptClientAndPerformInitialPlanning`; `AnswerAcceptance`, `RecordEngagementLetter`, `DeclareIndependence`, `AcceptClient` |
| - Understand the client's business and industry (the article's six items: external factors including the applicable financial reporting framework; nature of the entity; accounting policies; objectives/strategies and business risks; measurement and review of performance; internal control) | `UnderstandClientBusinessAndIndustry`; `UnderstandingArea` has 7 values because the article's first item is split into `ExternalEnvironment` and `ReportingFramework`; `DocumentUnderstanding`, `AuditEngagement.Understanding` |
| - Assess client's business risk | `AssessClientBusinessRisk`; `BusinessRisk`, `AddBusinessRisk` / `UpdateBusinessRisk` |
| - Set materiality and assess accepted audit risk and inherent risk | `SetMaterialityAndAssessAcceptedAuditRiskAndInherentRisk`; `SetMateriality`, `SetAcceptedAuditRisk`, `AssessInherentRisk`, `RiskModel` |
| - Understand internal control and assess control risk | `UnderstandInternalControlAndAssessControlRisk`; `InternalControl`, `AddControl`, `EvaluateControlDesign`, `AssessControlRisk` |
| - Develop overall audit plan and audit program | `DevelopOverallAuditPlanAndAuditProgram`; `GeneratePlanAndProgram`, `AuditPlan`, `PlannedProcedure`, `ProcedureCatalog` |
| Phase II: perform test of controls and substantive test of transactions (title normalised to the plural "tests") | `AuditPhase.PhaseII` |
| - Test of control | `PerformTestsOfControls`; `RunTestsOfControls` and its four engines |
| - If the auditor does not rely on controls (control risk at maximum) the step is skipped and substantive work is extended; reduced control risk requires the tests of controls | `SkipTestsOfControls`, `MarkNotApplicable`, `AreaRiskAssessment.EffectiveControlRisk`, `RiskModel.ExtentFor`; completion rules of steps 6 and 7; a test not performed or failed revises control risk to maximum |
| - Substantive test of transactions | `PerformSubstantiveTestsOfTransactions`; `RunSubstantiveTestsOfTransactions` and its nine engines |
| - Assess likelihood of misstatement in financial statement | `AssessLikelihoodOfMisstatementInFinancialStatements`; `AssessLikelihoodOfMisstatement`, `OverrideLikelihood` |
| Phase III: perform analytical procedures and tests of details of balances | `AuditPhase.PhaseIII` |
| - Analytical procedures | `PerformAnalyticalProcedures`; `RunAnalyticalProcedures`, `AnalyticalItem`, `ExplainFluctuation` |
| - Strong controls: rely more on analytical procedures; weak controls: rely more on tests of details | `AreaRiskAssessment.Approach` (`RiskModel.ApproachFor`): scales the planned detail-sample size (`PlannedSampleSize`) and requires corroboration of fluctuations where analytical procedures are relied on |
| - Tests of details of balances | `PerformTestsOfDetailsOfBalances`; engines of section 4 |
| - Hard/fast close: balances audited at an interim date, afterwards only the movements of the roll-forward period and the closing balances | `AuditEngagement.InterimDate`, `CaptureInterimBalances` / `InterimBalance`, `PerformRollForward`, `RunRollForwardTesting`, `RollForwardLine`. The Phase II engines always cover the whole period (see Limits) |
| Phase IV: complete the audit and issue an audit report | `AuditPhase.PhaseIV` |
| - Accumulate (final) evidence and form an overall conclusion | `AccumulateEvidenceAndFormOverallConclusion`; `ResolveFinding` / `AccumulateMisstatements` (accumulation enforced by `CheckEvidenceSufficiency` and `FormOpinion`), `GetMisstatementSummary`, `RecommendOpinion`, `FormOpinion` |
| - Issue audit report | `IssueAuditReport`; `PreviewReport`, `IssueReport`, `IssuedReport`, `VerifyReport` |
| Evidence method: posting checking | `EvidenceMethod.PostingChecking`; `RunPostingCheck` |
| Evidence method: testing the existence and effectiveness of management controls | `EvidenceMethod.TestingOfManagementControls`; `RunTestsOfControls` |
| Evidence method: casting checking | `EvidenceMethod.CastingChecking`; `RunCastingCheck` |
| Evidence method: physical examination and count | `EvidenceMethod.PhysicalExaminationAndCount`; `RecordPhysicalCount`, `CountSheet` |
| Evidence method: confirmation | `EvidenceMethod.Confirmation`; `SelectBankConfirmations`, `SelectReceivableConfirmations`, `AddConfirmation`, `ConfirmationRequest` |
| Evidence method: inquiry | `EvidenceMethod.Inquiry`; every answer of the acceptance, subsequent-events, going-concern and management-representation checklists records an `EvidenceItem` with this method; free-form `EvidenceItem`s. There is no catalogue procedure for it: the inquiries belong to steps 1 and 12, which have no program |
| Evidence method: observation | `EvidenceMethod.Observation`; catalogue procedure `AuditTest.CountObservation` (planned for inventory), `RecordPhysicalCount(..., observedByAuditor: true)`, `CountSheet.ObservedByAuditor` |
| Evidence method: inspection | `EvidenceMethod.Inspection`; `RunPricingAccuracyTest`, `RunCutoffTest`, `RunDuplicateDetection`, `RunSequenceCompletenessTest`, `RunTracing`, detail samples |
| Evidence method: year-end scrutiny | `EvidenceMethod.YearEndScrutiny`; `RunYearEndScrutiny` |
| Evidence method: re-computation | `EvidenceMethod.Recomputation`; `RunRecomputation`, `RecomputeDepreciation`, `RunAgingAndAllowanceReview` |
| Evidence method: tracing in subsequent period | `EvidenceMethod.TracingInSubsequentPeriod`; `RunSubsequentReceiptsTest`, `RunUnrecordedLiabilitiesSearch` |
| Evidence method: bank reconciliation | `EvidenceMethod.BankReconciliation`; `ReperformBankReconciliation` |
| Evidence method: vouching | `EvidenceMethod.Vouching`; `RunVouching`, `RunAdditionsAndDisposalsVouching` |
| Evidence method: verification of existence, ownership, title and value of assets and determination of the extent and nature of liabilities | `EvidenceMethod.VerificationOfAssetsAndLiabilities`; `RunInvestmentValuation`, `ReconcileVendorStatement` |
| Opinion: unqualified | `OpinionType.Unqualified` |
| Opinion: qualified | `OpinionType.Qualified`, `OpinionType.QualifiedScopeLimitation` |
| Opinion: adverse (nature and size of the misstatement stated) | `OpinionType.Adverse`; `OpinionRequest.MisstatementNature/MisstatementSize` |
| Opinion: disclaimer (reasons stated) | `OpinionType.Disclaimer`; `OpinionRequest.DisclaimerReasons` |
| Auditor's responsibilities (Corporations Act 2001): form an opinion whether the report complies with accounting standards and gives a true and fair view | `FormOpinion`; report opinion paragraph ("true and fair view") |
| - conduct the audit in accordance with auditing standards | `AuditEngagement.AuditingStandards`; the enforced workflow; report basis paragraph |
| - give the directors and members an independence declaration and meet independence requirements | `IndependenceDeclaration`, `IndependenceThreat`, `SetSafeguard`, `DeclareIndependence` (standard statement refused while impaired); report section "Independence Declaration"; no independence -> disclaimer only (enforced when the opinion is formed, when independence changes and when the report is issued) |
| - report certain suspected contraventions to ASIC | `SuspectedContravention`, `AddSuspectedContravention`, `AssessContravention`, `ReportContraventionToRegulator`; pending items block `IssueReport`; report section "Report on Other Legal and Regulatory Requirements" |
| Commercial relationships versus objectivity (fee dependence, non-audit services, familiarity) | `IndependenceThreatType`, acceptance checklist items `fees`, `ethics`; safeguards printed in the report |
| Audit of internal control over financial reporting, communication of deficiencies | Tests of controls, `ControlDeficiency`, `GetManagementLetter` |
| Stages are sequential, the work is reviewed | Prerequisites in `AuditWorkflow`; preparer / reviewer sign-off (`CompleteStep`, `ReviewStep`); `ReopenStep` |

## 7. Where the implementation goes beyond the article

The article names the steps but not how to carry them out. The details below follow common auditing practice
(ISA-style) and are the module's own design; they are not taken from the article.

- Audit risk model: planned detection risk PDR = AAR / (IR x CR), capped at 100 % (`RiskModel.PlannedDetectionRisk`).
  Risk levels map to Low 40 %, Moderate 60 %, High 80 %, Maximum 100 %. PDR maps to the extent of evidence
  (<= 10 % Extensive, <= 25 % Substantial, <= 50 % Moderate, else Minimal), which sets minimum sample sizes.
- Materiality: a percentage of a benchmark (default 1 % of revenue, assets or expenses, 5 % of pre-tax income, 2 % of
  equity), performance materiality (default 75 % of overall materiality) and a clearly-trivial threshold (default
  5 %). Misstatements are accumulated without netting and compared individually and in aggregate.
- Sampling: random, systematic, stratified and monetary-unit sampling with a seeded generator; sample sizes from
  confidence factors; ratio, stratified and monetary-unit (tainting) projection with an upper limit.
- Tests of controls judged per attribute by deviation rate against a tolerable rate (default 5 %), entity-level
  failures failing the control outright; a failed or not performed test revises control risk to maximum.
- Likelihood of misstatement per area derived from Phase II results (misstatements against performance materiality,
  failed controls); the auditor may override it with a justification.
- Analytical procedures: thresholds (10 % for comparisons, 5 points for common-size, 20 % for ratios, 3 x the
  median absolute deviation of the other months for monthly outliers).
- Tests of details per area (aging and allowance with loss rates, subsequent receipts, search for unrecorded
  liabilities, vendor statements, depreciation recomputation, investment valuation, roll-forward).
- Completion checklists for subsequent events, going concern and management representations.
- Report wording (ISA 700-style headings), management letter, SHA-256 hash of the issued report, engagement lock,
  audit trail, JSON export of the working papers.
- Preparer / reviewer sign-off, team membership and the rule that only the lead auditor declares independence and
  issues the report.

## 8. Limits

- The audit reads what is in the book. Evidence obtained outside it (bank statement balance, confirmation replies,
  count quantities, audited values of sample items, depreciation parameters, approved prices) is entered by the
  auditor.
- Amounts are in the book's default currency; transaction magnitudes of foreign-currency transactions use the
  transaction value, not a re-translation.
- Expense vouchers of employees are included in sequence, posting and tracing checks but their extensions are not
  recomputed (`RunRecomputation` covers customer and vendor documents).
- Investments are valued from the kernel price database; lots and cost-basis methods of the Investments module are
  not re-performed.
- A vendor-statement difference and an unrecorded-liability finding for the same bill are separate findings;
  `AccumulateMisstatements` de-duplicates only findings on the same document or transaction, so remove the double
  count with `RemoveMisstatement`.
- Hard close: the interim date fixes the interim balances, drives the roll-forward and its testing, and labels the
  Phase II procedures "Interim" in the program. The Phase II engines themselves always examine the whole audited
  period (they are run on the book as it is), they do not stop at the interim date.
- Only the samples the module draws are projected (document samples of Phase II, detail samples, receivable
  confirmations). Physical counts, vendor statements and depreciation checks are items the auditor chooses one by
  one; the module does not know their population, records each difference at its known amount and marks the
  procedure performed after the first item. Judge the coverage from the `TestResult` (items examined).
- Team membership is by kernel user name; there is no authentication in the module.
- Wording: report text, management letter, audit plan and analytics labels use `AuditText.Label` / `Phrase` /
  `Area` for enum values ("Cash and bank", not `CashAndBank`) and the report is addressed "To the members of ..."
  (`AuditText.AfterTo`). Amounts in these texts are still plain decimals without grouping.
