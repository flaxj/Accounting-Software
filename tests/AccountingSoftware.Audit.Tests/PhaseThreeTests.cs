using AccountingSoftware.Business;
using AccountingSoftware.Core;
using AccountingSoftware.Scheduling;

namespace AccountingSoftware.Audit.Tests;

public class PhaseThreeTests
{
    private static AuditEngagement Ready(AuditTestBook t)
    {
        var e = t.NewEngagement();
        t.Plan(e);
        t.PhaseTwo(e);
        return e;
    }

    private static AccountingException Fails(Action a, ErrorCode code = ErrorCode.InvalidState)
    {
        var ex = Assert.Throws<AccountingException>(a);
        Assert.Equal(code, ex.Code);
        return ex;
    }

    [Fact]
    public void analytical_procedures_flag_fluctuations_against_prior_period_and_budget_and_need_explanations()
    {
        var t = new AuditTestBook(reconcile: false);
        // prior year: the same sales, half the rent
        t.Post(new DateOnly(2024, 6, 28), "Sales 2024", 30000, t.Bank, t.Sales);
        t.Post(new DateOnly(2024, 6, 28), "Rent 2024", 7200, t.Rent, t.Bank);
        t.Post(AuditTestBook.D(12, 12), "Office refit", 4000, t.Supplies, t.Bank, num: t.NextCheque());      // a one-off spike in December
        t.Reconcile(t.Bank, AuditTestBook.End, new DateOnly(2026, 1, 5));
        var budgets = new BudgetService(t.Book);
        t.As(AuditTestBook.Admin, () =>
        {
            var b = budgets.Create("Budget 2025", Recurrence.Create(1, PeriodType.Month, AuditTestBook.Start), 12);
            for (int p = 0; p < 12; p++) { budgets.SetValue(b, t.Rent, p, 1000); budgets.SetValue(b, t.Sales, p, 2500); }
        });
        var e = Ready(t);
        Assert.Contains(e.Program, p => p.Test == AuditTest.BudgetComparison);

        var items = t.As(AuditTestBook.Senior, () => t.Audit.RunAnalyticalProcedures(e));
        AnalyticalItem Item(AuditTest test, Account a) => items.Single(i => i.Test == test && i.AccountId == a.Id);
        var rent = Item(AuditTest.PeriodComparison, t.Rent);
        Assert.True(rent.Flagged);
        Assert.Equal(new Rational(1481400, 100), rent.Current);
        Assert.Equal(new Rational(7200), rent.Expectation);
        Assert.Equal(new Rational(761400, 100), rent.Difference);
        Assert.Equal(new Rational(10575, 100), rent.DifferencePercent);
        Assert.False(Item(AuditTest.PeriodComparison, t.Sales).Flagged);
        var budgetRent = Item(AuditTest.BudgetComparison, t.Rent);
        Assert.True(budgetRent.Flagged);
        Assert.Equal(new Rational(12000), budgetRent.Expectation);
        Assert.Contains("Budget 2025", budgetRent.ExpectationSource);
        Assert.False(Item(AuditTest.BudgetComparison, t.Sales).Flagged);
        Assert.Contains(items, i => i.Test == AuditTest.CommonSizeAnalysis && i.Area == AccountArea.Expenses && i.Flagged);
        Assert.Contains(items, i => i.Test == AuditTest.RatioAnalysis);
        var spike = Assert.Single(items, i => i.Test == AuditTest.MonthlyTrend);
        Assert.Equal(t.Supplies.Id, spike.AccountId);
        Assert.EndsWith("2025-12", spike.Label);
        Assert.Equal(new Rational(431040, 100), spike.Current);
        Assert.Contains(items, i => i.Test == AuditTest.PeriodComparison && i.Label == "Total revenue" && !i.Flagged);

        // every flagged fluctuation needs an explanation before the step can be completed
        var ex = Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.CompleteStep(e, AuditStepId.PerformAnalyticalProcedures)));
        Assert.Contains("Unexplained fluctuation", ex.Message);
        Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.ExplainFluctuation(e, rent.Id, " ")), ErrorCode.InvalidArgument);
        t.As(AuditTestBook.Senior, () => { foreach (var i in e.Analytics.Where(i => i.Flagged).ToList()) t.Audit.ExplainFluctuation(e, i.Id, "New premises rented from July 2024; lease inspected."); });
        Assert.Equal(AuditTestBook.Senior, e.Analytics.First(i => i.Id == rent.Id).ExplainedBy);
        t.Sign(e, AuditStepId.PerformAnalyticalProcedures);
        Assert.All(e.Program.Where(p => p.Step == AuditStepId.PerformAnalyticalProcedures), p => Assert.Equal(ProcedureStatus.Performed, p.Status));
    }

    [Fact]
    public void without_prior_period_data_nothing_is_flagged_against_the_prior_period()
    {
        var t = new AuditTestBook();
        var e = Ready(t);
        var items = t.As(AuditTestBook.Senior, () => t.Audit.RunAnalyticalProcedures(e));
        Assert.DoesNotContain(items, i => i.Flagged && i.Test is AuditTest.PeriodComparison or AuditTest.CommonSizeAnalysis or AuditTest.RatioAnalysis);
        Assert.All(items.Where(i => i.Test == AuditTest.PeriodComparison), i => Assert.Equal("no prior-period data", i.ExpectationSource));
    }

    [Fact]
    public void the_bank_reconciliation_is_reperformed_against_the_statement()
    {
        var t = new AuditTestBook(reconcile: false);
        // a cheque written on 30 December that the bank has not cleared at year end
        var cheque = t.Post(AuditTestBook.D(12, 30), "Window cleaning", new Rational(21050, 100), t.Supplies, t.Bank, num: t.NextCheque());
        t.Reconcile(t.Bank, AuditTestBook.D(12, 29), new DateOnly(2026, 1, 5));
        var e = Ready(t);
        var book = t.Bank.GetBalanceAsOf(AuditTestBook.End);
        var statement = book + new Rational(21050, 100);
        var ok = t.As(AuditTestBook.Senior, () => t.Audit.ReperformBankReconciliation(e, t.Bank, AuditTestBook.End, statement, "Statement 12/2025"));
        Assert.Equal(book, ok.BookBalance);
        Assert.Equal(new Rational(-21050, 100), ok.OutstandingItems);
        Assert.Equal(cheque.Splits.Single(s => s.Account == t.Bank).Id, Assert.Single(ok.OutstandingSplitIds));
        Assert.True(ok.Difference.IsZero);
        Assert.Empty(e.FindingsOf(AuditTest.BankReconciliationReperformance));
        Assert.Equal(EvidenceMethod.BankReconciliation, e.Result(AuditTest.BankReconciliationReperformance)!.Method);

        var off = t.As(AuditTestBook.Senior, () => t.Audit.ReperformBankReconciliation(e, t.Bank, AuditTestBook.End, statement - 250));
        Assert.Equal(new Rational(250), off.Difference);
        var f = Assert.Single(e.FindingsOf(AuditTest.BankReconciliationReperformance));
        Assert.Equal("bank-reconciliation-difference", f.Kind);
        Assert.Equal(new Rational(250), f.Amount);
        Assert.Single(e.BankReconciliations);
    }

    [Fact]
    public void confirmations_track_replies_differences_and_alternative_procedures()
    {
        var t = new AuditTestBook(reconcile: false);
        var open = t.Invoice(t.Acme, "Widget", 40, 25, AuditTestBook.D(12, 17));            // 1,000 unpaid at year end
        t.Reconcile(t.Bank, AuditTestBook.End, new DateOnly(2026, 1, 5));
        var e = Ready(t);
        var details = AuditStepId.PerformTestsOfDetailsOfBalances;

        var bank = Assert.Single(t.As(AuditTestBook.Senior, () => t.Audit.SelectBankConfirmations(e)));
        Assert.Equal(t.Bank.GetBalanceAsOf(AuditTestBook.End), bank.BookAmount);
        Assert.Equal(ConfirmationStatus.Sent, bank.Status);
        var customer = Assert.Single(t.As(AuditTestBook.Senior, () => t.Audit.SelectReceivableConfirmations(e)));
        Assert.Equal("Acme", customer.PartyName);
        Assert.Equal(new Rational(1000), customer.BookAmount);
        Assert.Equal(t.Acme.Id, customer.PartyId);
        Assert.Empty(t.As(AuditTestBook.Senior, () => t.Audit.SelectReceivableConfirmations(e)));     // not selected twice
        Assert.Contains(t.Audit.GetCompletionIssues(e, details), i => i.Contains("Confirmation outstanding: Acme"));

        // the bank confirms 100 less than the books
        t.As(AuditTestBook.Senior, () => t.Audit.RecordConfirmationReply(e, bank.Id, bank.BookAmount - 100));
        Assert.Equal(new Rational(100), bank.Difference);
        Assert.False(bank.Resolved);
        var f = Assert.Single(e.FindingsOf(AuditTest.BankConfirmation));
        Assert.Equal("confirmation-difference", f.Kind);
        Assert.Equal(new Rational(100), f.Amount);
        Assert.Equal(EvidenceMethod.Confirmation, f.Method);
        Assert.Contains(t.Audit.GetCompletionIssues(e, details), i => i.Contains("Confirmation difference not resolved"));
        t.As(AuditTestBook.Senior, () => t.Audit.ResolveConfirmationDifference(e, bank.Id, "Deposit in transit, credited by the bank on 2 January."));
        Assert.Equal(FindingDisposition.Explained, e.FindingsOf(AuditTest.BankConfirmation).Single().Disposition);

        // the customer does not answer
        t.As(AuditTestBook.Senior, () => t.Audit.RecordNoReply(e, customer.Id));
        Assert.Contains(t.Audit.GetCompletionIssues(e, details), i => i.Contains("without reply"));
        Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.RecordAlternativeProcedures(e, customer.Id, "")), ErrorCode.InvalidArgument);
        t.As(AuditTestBook.Senior, () => t.Audit.RecordAlternativeProcedures(e, customer.Id, "Subsequent receipt and delivery note inspected."));
        Assert.Equal(ConfirmationStatus.AlternativeProceduresPerformed, customer.Status);
        Assert.DoesNotContain(t.Audit.GetCompletionIssues(e, details), i => i.Contains("onfirmation"));
        Assert.NotNull(e.Result(AuditTest.ReceivableConfirmation, null));

        // subsequent receipts: unpaid and overdue six weeks later
        var r = t.As(AuditTestBook.Senior, () => t.Audit.RunSubsequentReceiptsTest(e));
        Assert.Equal(1, r.PopulationCount);
        Assert.Equal(new Rational(1000), r.PopulationValue);
        Assert.Equal(EvidenceMethod.TracingInSubsequentPeriod, r.Method);
        // once the customer pays in the subsequent period the exception disappears
        t.Pay(open, new DateOnly(2026, 2, 17));
        var again = t.As(AuditTestBook.Senior, () => t.Audit.RunSubsequentReceiptsTest(e, new DateOnly(2026, 2, 28)));
        Assert.Equal(0, again.ExceptionCount);
        Assert.Contains("1000.00 of 1000.00 collected", again.Conclusion);
    }

    [Fact]
    public void the_allowance_review_recomputes_the_allowance_from_the_aging()
    {
        var t = new AuditTestBook(reconcile: false);
        t.Invoice(t.Acme, "Widget", 400, 25, AuditTestBook.D(6, 10));                       // 10,000 open and long overdue at year end
        t.Reconcile(t.Bank, AuditTestBook.End, new DateOnly(2026, 1, 5));
        var e = Ready(t);
        var r = t.As(AuditTestBook.Senior, () => t.Audit.RunAgingAndAllowanceReview(e));
        var f = Assert.Single(e.FindingsOf(AuditTest.AgingAndAllowanceReview));
        Assert.Equal("allowance-shortfall", f.Kind);
        Assert.Equal(new Rational(5000), f.Amount);                                         // 50 % of the bucket over 90 days, nothing recorded
        Assert.Equal(new Rational(10000), r.PopulationValue);
        var m = t.As(AuditTestBook.Senior, () => t.Audit.AccumulateMisstatements(e)).Single(x => x.SourceTest == AuditTest.AgingAndAllowanceReview);
        Assert.Equal(MisstatementType.Judgemental, m.Type);
    }

    [Fact]
    public void the_search_for_unrecorded_liabilities_and_vendor_statements_find_missing_payables()
    {
        var t = new AuditTestBook();
        var late = t.Invoice(t.Depot, "Paper", 30, 31, new DateOnly(2026, 1, 12), documentDate: AuditTestBook.D(12, 19));
        var payment = t.Post(new DateOnly(2026, 1, 14), "Electricity December", new Rational(64000, 100), t.Supplies, t.Bank, num: t.NextCheque());
        var e = Ready(t);
        var r = t.As(AuditTestBook.Senior, () => t.Audit.RunUnrecordedLiabilitiesSearch(e));
        var f = Assert.Single(e.FindingsOf(AuditTest.UnrecordedLiabilitiesSearch), x => x.Kind == "unrecorded-liability");
        Assert.Equal(late.Id, f.EntityId);
        Assert.Equal(new Rational(-930), f.Amount);
        Assert.Contains(e.FindingsOf(AuditTest.UnrecordedLiabilitiesSearch), x => x.Kind == "subsequent-payment-to-inspect" && x.TransactionId == payment.Id);
        Assert.Equal(2, r.ExceptionCount);

        // the vendor's statement shows the December delivery; the books show nothing at year end
        var v = t.As(AuditTestBook.Senior, () => t.Audit.ReconcileVendorStatement(e, t.Depot, 930));
        Assert.True(v.BookBalance.IsZero);
        Assert.Equal(new Rational(930), v.Difference);
        var vf = Assert.Single(e.FindingsOf(AuditTest.VendorStatementReconciliation));
        Assert.Equal(new Rational(-930), vf.Amount);
        // both procedures report the understatement; the auditor removes the double count from the summary
        var added = t.As(AuditTestBook.Senior, () => t.Audit.AccumulateMisstatements(e));
        Assert.Equal(2, added.Count(m => m.Area == AccountArea.Payables));
        t.As(AuditTestBook.Senior, () => t.Audit.RemoveMisstatement(e, added.First(m => m.SourceTest == AuditTest.VendorStatementReconciliation).Id));
        Assert.Equal(new Rational(930), t.Audit.GetMisstatementSummary(e).ByArea[AccountArea.Payables]);
        var again = t.As(AuditTestBook.Senior, () => t.Audit.ReconcileVendorStatement(e, t.Depot, 0));
        Assert.True(again.Difference.IsZero);
        Assert.Empty(e.FindingsOf(AuditTest.VendorStatementReconciliation));
    }

    [Fact]
    public void physical_count_and_depreciation_recomputation_compare_with_the_books()
    {
        var t = new AuditTestBook(reconcile: false);
        var inventory = t.As(AuditTestBook.Admin, () => t.Book.CreateAccount("Inventory", AccountType.Asset, parent: t.Bank.Parent));
        t.Post(AuditTestBook.D(11, 5), "Widgets for stock", 5000, inventory, t.Bank, num: t.NextCheque());
        t.Reconcile(t.Bank, AuditTestBook.End, new DateOnly(2026, 1, 5));
        var e = Ready(t);
        Assert.True(e.Risk(AccountArea.Inventory)!.InScope);
        Assert.Contains(e.Program, p => p.Test == AuditTest.PhysicalCount && p.Area == AccountArea.Inventory);

        var sheet = t.As(AuditTestBook.Senior, () => t.Audit.RecordPhysicalCount(e, inventory, AuditTestBook.End, "Sam Senior",
            new[] { new CountLine { Item = "Widget", Quantity = 380, UnitCost = new Rational(125, 10) } }));
        Assert.Equal(AccountArea.Inventory, sheet.Area);
        Assert.Equal(new Rational(4750), sheet.CountedValue);
        Assert.Equal(new Rational(5000), sheet.BookValue);
        Assert.Equal(new Rational(250), sheet.Difference);
        var f = Assert.Single(e.FindingsOf(AuditTest.PhysicalCount));
        Assert.Equal("count-difference", f.Kind);
        Assert.Equal(EvidenceMethod.PhysicalExaminationAndCount, f.Method);
        Assert.Equal(new Rational(250), f.Amount);
        // a recount replaces the sheet
        t.As(AuditTestBook.Senior, () => t.Audit.RecordPhysicalCount(e, inventory, AuditTestBook.End, "Sam Senior", new[] { new CountLine { Item = "Widget", Quantity = 400, UnitCost = new Rational(125, 10) } }));
        Assert.Empty(e.FindingsOf(AuditTest.PhysicalCount));
        Assert.Single(e.CountSheets);

        // straight line: 12,000 over 60 months, in service 1 July -> 6 months = 1,200; the client recorded 1,500
        var check = t.As(AuditTestBook.Senior, () => t.Audit.RecomputeDepreciation(e, new DepreciationCheck
        {
            Asset = "Delivery van", Cost = 12000, UsefulLifeMonths = 60, Method = DepreciationMethod.StraightLine, InServiceDate = new DateOnly(2025, 7, 1), RecordedDepreciation = 1500,
        }));
        Assert.Equal(new Rational(1200), check.RecomputedDepreciation);
        Assert.Equal(new Rational(300), check.Difference);
        Assert.Equal(new Rational(-300), Assert.Single(e.FindingsOf(AuditTest.DepreciationRecomputation)).Amount);
        // declining balance: (10,000 - 2,000) x 25 % for a full year = 2,000
        var db = t.As(AuditTestBook.Senior, () => t.Audit.RecomputeDepreciation(e, new DepreciationCheck
        {
            Asset = "Press", Cost = 10000, OpeningAccumulatedDepreciation = 2000, AnnualRatePercent = 25, Method = DepreciationMethod.DecliningBalance, InServiceDate = new DateOnly(2023, 1, 1), RecordedDepreciation = 2000,
        }));
        Assert.True(db.Difference.IsZero);
        Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.RecomputeDepreciation(e, new DepreciationCheck { Asset = "x", Method = DepreciationMethod.StraightLine })), ErrorCode.InvalidArgument);
    }

    [Fact]
    public void detail_samples_are_deterministic_and_misstatements_are_projected()
    {
        var t = new AuditTestBook();
        var e = Ready(t);
        var details = AuditStepId.PerformTestsOfDetailsOfBalances;
        var a = t.As(AuditTestBook.Senior, () => t.Audit.SelectDetailSample(e, AccountArea.Expenses, SamplingMethod.MonetaryUnit, 8, 7));
        var b = t.As(AuditTestBook.Senior, () => t.Audit.SelectDetailSample(e, AccountArea.Expenses, SamplingMethod.MonetaryUnit, 8, 7));
        var r1 = t.As(AuditTestBook.Senior, () => t.Audit.SelectDetailSample(e, AccountArea.Expenses, SamplingMethod.Random, 8, 1));
        var r2 = t.As(AuditTestBook.Senior, () => t.Audit.SelectDetailSample(e, AccountArea.Expenses, SamplingMethod.Random, 8, 2));
        var c = t.As(AuditTestBook.Senior, () => t.Audit.SelectDetailSample(e, AccountArea.Expenses, SamplingMethod.MonetaryUnit, 8, 8));
        Assert.Equal(a.Items.Select(i => i.SplitId), b.Items.Select(i => i.SplitId));
        Assert.NotEqual(r1.Items.Select(i => i.SplitId), r2.Items.Select(i => i.SplitId));
        Assert.Single(e.DetailSamples);                                                     // an unevaluated sample is replaced
        Assert.Equal(24, c.PopulationCount);
        Assert.Equal(new Rational(1853880, 100), c.PopulationValue);
        Assert.Equal(c.PopulationValue / 8, c.Interval);
        Assert.Equal(8, c.Seed);
        Assert.Equal(AuditTestBook.Senior, c.SelectedBy);

        Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.EvaluateDetailSample(e, c.Id)));       // nothing tested yet
        Assert.Contains(t.Audit.GetCompletionIssues(e, details), i => i.Contains("Detail sample not evaluated"));
        var item = c.Items.First(i => i.BookValue == new Rational(123450, 100));            // a rent payment overstated by 123.45 (10 %)
        t.As(AuditTestBook.Senior, () =>
        {
            t.Audit.RecordSampleItem(e, c.Id, item.SplitId, new Rational(111105, 100), "Lease says 1,111.05.");
            t.Audit.AcceptRemainingSampleItems(e, c.Id, "Agreed to invoice.");
        });
        var r = t.As(AuditTestBook.Senior, () => t.Audit.EvaluateDetailSample(e, c.Id));
        Assert.Equal(new Rational(12345, 100), r.KnownMisstatement);
        Assert.Equal((c.Interval!.Value / 10).Reduce(), r.ProjectedMisstatement.Reduce());  // tainting 10 % x sampling interval
        Assert.Equal(SamplingMethod.MonetaryUnit, r.Sampling);
        Assert.Equal(8, r.ItemsTested);
        var f = Assert.Single(e.FindingsOf(AuditTest.DetailSampling));
        Assert.Equal(item.SplitId, f.SplitId);
        Assert.Equal(AccountArea.Expenses, f.Area);
        Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.RecordSampleItem(e, c.Id, item.SplitId, 0, "late")));
        // known and projected misstatement both reach the summary
        var added = t.As(AuditTestBook.Senior, () => t.Audit.AccumulateMisstatements(e));
        Assert.Contains(added, m => m.Type == MisstatementType.Factual && m.Amount == new Rational(12345, 100));
        Assert.Contains(added, m => m.Type == MisstatementType.Projected && m.Amount == r.ProjectedMisstatement - r.KnownMisstatement);
        Assert.True(t.Audit.GetMisstatementSummary(e).UncorrectedProjected.IsPositive);
    }

    [Fact]
    public void year_end_scrutiny_lists_unusual_entries_around_period_end()
    {
        var t = new AuditTestBook(reconcile: false);
        var journal = t.Post(new DateOnly(2025, 12, 31), "Revenue accrual", 10000, t.Supplies, t.Sales);       // round, no cash or receivable side
        var late = t.Post(AuditTestBook.D(12, 12), "Late invoice", new Rational(51234, 100), t.Supplies, t.Payable, enteredOn: new DateOnly(2026, 1, 20));
        t.Reconcile(t.Bank, AuditTestBook.End, new DateOnly(2026, 1, 21));
        var e = Ready(t);
        var r = t.As(AuditTestBook.Senior, () => t.Audit.RunYearEndScrutiny(e));
        var findings = e.FindingsOf(AuditTest.YearEndScrutiny);
        var f = findings.Single(x => x.TransactionId == journal.Id);
        Assert.Contains("round amount", f.Detail);
        Assert.Contains("income or equity adjusted by journal entry", f.Detail);
        Assert.Contains("entered on 2026-01-20, after period end", findings.Single(x => x.TransactionId == late.Id).Detail);
        Assert.Equal(EvidenceMethod.YearEndScrutiny, r.Method);
        Assert.Equal(2, r.ExceptionCount);
    }

    [Fact]
    public void the_roll_forward_reconciles_interim_balances_to_period_end()
    {
        var t = new AuditTestBook();
        var e = t.NewEngagement();
        t.As(AuditTestBook.Partner, () => t.Audit.UpdateEngagement(e, x => x.InterimDate = new DateOnly(2025, 9, 30)));
        t.Plan(e);
        t.PhaseTwo(e);
        Assert.Contains(e.Program, p => p.Test == AuditTest.RollForward);
        var lines = t.As(AuditTestBook.Senior, () => t.Audit.PerformRollForward(e));
        Assert.All(lines, l => Assert.True(l.Difference.IsZero));
        var bank = lines.Single(l => l.AccountId == t.Bank.Id);
        Assert.Equal(t.Bank.GetBalanceAsOf(new DateOnly(2025, 9, 30)), bank.InterimBalance);
        Assert.Equal(new Rational(7500), bank.Debits);                                      // three receipts of 2,500
        Assert.Equal(3 * (new Rational(123450, 100) + new Rational(31040, 100)), bank.Credits);
        Assert.Equal(t.Bank.GetBalanceAsOf(AuditTestBook.End), bank.RolledForwardBalance);
        Assert.True(bank.NeedsTesting);
        Assert.DoesNotContain(lines, l => l.AccountId == t.Capital.Id && l.NeedsTesting);
        Assert.Empty(e.FindingsOf(AuditTest.RollForward));
    }

    [Fact]
    public void a_procedure_that_cannot_be_performed_becomes_a_scope_limitation()
    {
        var t = new AuditTestBook();
        var e = Ready(t);
        var p = e.Program.First(x => x.Test == AuditTest.BankConfirmation);
        Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.MarkProcedureNotPerformed(e, p.Id, "", ScopeSignificance.Limited)), ErrorCode.InvalidArgument);
        var s = t.As(AuditTestBook.Senior, () => t.Audit.MarkProcedureNotPerformed(e, p.Id, "Management refused to authorise the bank confirmation.", ScopeSignificance.Limited, imposedByClient: true));
        Assert.Equal(ProcedureStatus.NotPerformed, p.Status);
        Assert.Equal(p.Id, s.ProcedureId);
        Assert.True(s.ImposedByClient);
        Assert.Same(s, Assert.Single(e.ScopeLimitations));
        Assert.Equal(OpinionType.QualifiedScopeLimitation, t.Audit.RecommendOpinion(e).Opinion);
    }

    [Fact]
    public void custom_procedures_are_performed_and_reviewed_by_different_people()
    {
        var t = new AuditTestBook();
        var e = Ready(t);
        var p = t.As(AuditTestBook.Senior, () => t.Audit.AddProcedure(e, new PlannedProcedure
        {
            Step = AuditStepId.PerformTestsOfDetailsOfBalances, Area = AccountArea.Equity, Description = "Inspect the minutes of the shareholders' meeting", Method = EvidenceMethod.Inspection,
            Nature = ProcedureNature.TestOfDetailsOfBalances, Assertions = { Assertion.RightsAndObligations },
        }));
        Assert.True(p.IsCustom);
        Assert.Contains(t.Audit.GetCompletionIssues(e, AuditStepId.PerformTestsOfDetailsOfBalances), i => i.Contains("Planned procedure not performed"));
        Fails(() => t.As(AuditTestBook.Partner, () => t.Audit.ReviewProcedure(e, p.Id)));
        t.As(AuditTestBook.Senior, () => t.Audit.CompleteProcedure(e, p.Id, "Minutes inspected; capital contribution approved."));
        Assert.Equal(AuditTestBook.Senior, p.PerformedBy);
        Fails(() => t.As(AuditTestBook.Senior, () => t.Audit.ReviewProcedure(e, p.Id)));
        t.As(AuditTestBook.Partner, () => t.Audit.ReviewProcedure(e, p.Id));
        Assert.Equal(AuditTestBook.Partner, p.ReviewedBy);
    }
}
