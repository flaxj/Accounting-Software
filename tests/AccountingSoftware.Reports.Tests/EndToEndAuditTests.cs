using AccountingSoftware.Audit;
using AccountingSoftware.Business;
using AccountingSoftware.Core;
using AccountingSoftware.ImportExport;
using AccountingSoftware.Investments;
using AccountingSoftware.Reconciliation;
using AccountingSoftware.Scheduling;

namespace AccountingSoftware.Reports.Tests;

/// <summary>
/// Cross-module integration: the books of a small company for the year 2025 are kept with Business (invoices, bills,
/// payments), Scheduling (rent as a scheduled transaction, a budget), Investments (a share purchase), ImportExport
/// (a bank statement line) and Reconciliation (the year-end bank reconciliation), reported on with Reports, saved
/// and reloaded through a <see cref="BookSession"/>. A full financial-audit engagement is then run on the reloaded
/// book through <see cref="AuditService"/>, from Phase I to the issued report, and the file is saved and reloaded
/// once more.
/// </summary>
public class EndToEndAuditTests
{
    private const string Admin = "admin", Clerk = "clerk", Cashier = "cashier", Manager = "manager", Controller = "controller";
    private const string Partner = "partner", Senior = "senior";
    private static readonly DateOnly Start = new(2025, 1, 1), End = new(2025, 12, 31);

    private readonly ManualClock _clock = new(new DateTimeOffset(2025, 1, 2, 12, 0, 0, TimeSpan.Zero));
    private Book _book = null!;
    private AuditService _audit = null!;
    private int _cheque = 1000;

    private static Rational R(decimal v) => v;

    /// <summary>A weekday in 2025: a weekend day moves to the following Monday.</summary>
    private static DateOnly D(int month, int day)
    {
        var d = new DateOnly(2025, month, day);
        while (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) d = d.AddDays(1);
        return d;
    }

    /// <summary>Moves the clock forward to noon of the date (never backwards).</summary>
    private void At(DateOnly date)
    {
        var t = new DateTimeOffset(date.Year, date.Month, date.Day, 12, 0, 0, TimeSpan.Zero);
        if (t > _clock.Now) _clock.Now = t; else _clock.Advance(TimeSpan.FromSeconds(1));
    }

    private void As(string user, Action work) => _book.Execute(user, _ => work());
    private T As<T>(string user, Func<T> work) => _book.Execute(user, _ => work());

    /// <summary>Attaches the supporting document (and cheque number) to a transaction and has the manager approve it.</summary>
    private void SupportAndApprove(Transaction txn, string document, string? num = null)
    {
        As(Clerk, () => txn.Edit(t =>
        {
            if (num is not null) t.Num = num;
            t.AddDocumentReference(document);
        }));
        As(Manager, () => txn.Approve());
    }

    private void Sign(AuditEngagement e, AuditStepId step, string? conclusion = null)
    {
        if (conclusion is not null) As(Senior, () => _audit.SetConclusion(e, step, conclusion));
        var issues = _audit.GetCompletionIssues(e, step);
        Assert.True(issues.Count == 0, $"{step} cannot be completed: {string.Join(" | ", issues)}");
        As(Senior, () => _audit.CompleteStep(e, step, conclusion));
        As(Partner, () => _audit.ReviewStep(e, step));
        Assert.Equal(StepStatus.Completed, e.Step(step).Status);
    }

    [Fact]
    public void A_company_book_kept_with_every_module_is_audited_from_phase_one_to_the_issued_report()
    {
        ReportsModule.Register();          // also Business, Investments, Scheduling
        ReconciliationModule.Register();
        ImportExportModule.Register();
        AuditModule.Register();

        string dir = Path.Combine(Path.GetTempPath(), "acct-audit-e2e-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "widget-works.book");
        var options = new BookSessionOptions { Clock = _clock };
        try
        {
            Dictionary<string, Rational> balances;
            Rational netIncome, totalAssets;
            Guid engagementId;
            string reportHash;

            // ================= 1. the year 2025 is booked ==========================================
            using (var session = BookSession.Open(path, SessionOpenMode.Create, options))
            {
                _book = session.Book;
                _book.CurrentUser = Admin;
                BuildYear(out var bank, out var stock);

                // ---- Reports: the statements agree with the ledger ----------------------------------
                var bs = ReportRegistry.Default.Run(_book, "balance-sheet", o => o.Set("date", End)).GetData<BalanceSheetData>();
                Assert.Equal(bs.TotalAssets, bs.TotalLiabilitiesAndEquity);
                var pl = ReportRegistry.Default.Run(_book, "income-statement", o => { o.Set("from", Start); o.Set("to", End); }).GetData<IncomeStatementData>();
                // 12 x (2,500.00 sales - 1,234.50 rent - 310.40 supplies) - 12.50 bank charge
                Assert.Equal(R(12 * (2500m - 1234.50m - 310.40m) - 12.50m), pl.NetIncome);
                Assert.Equal(R(50123.45m) + pl.NetIncome, bs.TotalAssets);     // capital + profit, nothing owed at year end
                (netIncome, totalAssets) = (pl.NetIncome, bs.TotalAssets);

                Assert.Equal(R(2000), stock.GetBalance(new BalanceQuery { ReportCurrency = _book.DefaultCurrency }));
                Assert.Equal(bank.Balance, bank.ReconciledBalance);
                Assert.Null(_book.FindAccountByFullName("Imbalance-USD"));
                balances = Snapshot(_book);
                session.Save();
            }

            // ================= 2. the auditors work on the reloaded file ===========================
            using (var session = BookSession.Open(path, SessionOpenMode.Normal, options))
            {
                _book = session.Book;
                _audit = _book.Audit();
                Assert.Equal(balances, Snapshot(_book));

                At(new DateOnly(2026, 2, 16));
                As(Admin, () => _book.AutoReadOnlyDays = 30);                  // prior periods are locked

                var e = As(Partner, () =>
                {
                    var x = _audit.CreateEngagement("Widget Works Ltd", Start, End);
                    _audit.AddTeamMember(x, Senior, TeamRole.Senior, "Sam Senior");
                    _audit.UpdateEngagement(x, h => { h.AuditFirm = "Example & Partners"; h.Regulator = "ASIC"; });
                    _audit.UpdateSettings(x, s => s.AuthorizationThreshold = 1000);
                    return x;
                });
                var fin = _audit.GetFinancials(e);
                Assert.Equal(netIncome, fin.NetIncome);                        // Audit and Reports read the same ledger
                Assert.Equal(totalAssets, fin.TotalAssets);

                PhaseOne(e);
                PhaseTwo(e);
                PhaseThree(e);
                var report = PhaseFour(e);

                // ---- the report is produced and the engagement is locked ----------------------------
                Assert.Equal(OpinionType.Unqualified, report.Opinion);
                Assert.Contains("Widget Works Ltd", report.Text);
                Assert.Contains("true and fair view", report.Text);
                Assert.False(string.IsNullOrWhiteSpace(report.Html));
                Assert.False(string.IsNullOrWhiteSpace(report.Hash));
                Assert.Equal(Partner, report.IssuedBy);
                Assert.Equal(EngagementStatus.Issued, e.Status);
                Assert.True(e.IsLocked);
                Assert.True(_audit.VerifyReport(e));
                Assert.All(AuditWorkflow.Steps, def => Assert.Equal(StepStatus.Completed, e.Step(def.Step).Status));
                Assert.Empty(e.Misstatements);
                AssertLocked(e);

                // the audit only reads the ledger
                Assert.Equal(balances, Snapshot(_book));
                (engagementId, reportHash) = (e.Id, report.Hash);
                session.Save();
            }

            // ================= 3. the issued report survives another save and reload ==============
            using (var session = BookSession.Open(path, SessionOpenMode.Normal, options))
            {
                _book = session.Book;
                _audit = _book.Audit();
                Assert.Equal(balances, Snapshot(_book));
                foreach (var t in _book.Transactions)
                    Assert.True(t.Splits.Aggregate(Rational.Zero, (sum, s) => sum + s.Value).IsZero, $"unbalanced: {t.PostedDate} {t.Description}");

                var e = _audit.Engagements.Get(engagementId);
                Assert.True(e.IsLocked);
                Assert.NotNull(e.Report);
                Assert.Equal(reportHash, e.Report!.Hash);
                Assert.Equal(OpinionType.Unqualified, e.Report.Opinion);
                Assert.True(_audit.VerifyReport(e));
                Assert.All(AuditWorkflow.Steps, def => Assert.Equal(StepStatus.Completed, e.Step(def.Step).Status));
                Assert.NotEmpty(_audit.GetAuditTrail(e));
                AssertLocked(e);
            }
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    // ------------------------------------------------------------------------------------------------
    // the client's bookkeeping
    // ------------------------------------------------------------------------------------------------

    private void BuildYear(out Account bankOut, out Account stockOut)
    {
        var assets = _book.CreateAccount("Assets", AccountType.Asset);
        var bank = _book.CreateAccount("Bank", AccountType.Bank, parent: assets, code: "1010");
        var receivable = _book.CreateAccount("Accounts Receivable", AccountType.Receivable, parent: assets);
        var broker = _book.CreateAccount("Brokerage", AccountType.Asset, parent: assets);
        var acmeShares = _book.Commodities.Add("NASDAQ", "ACME", "Acme Corp", 10000);
        var stock = _book.CreateAccount("ACME", AccountType.Stock, acmeShares, broker);
        var liabilities = _book.CreateAccount("Liabilities", AccountType.Liability);
        var payable = _book.CreateAccount("Accounts Payable", AccountType.Payable, parent: liabilities);
        var equity = _book.CreateAccount("Equity", AccountType.Equity);
        var capital = _book.CreateAccount("Capital", AccountType.Equity, parent: equity);
        var income = _book.CreateAccount("Income", AccountType.Income);
        var sales = _book.CreateAccount("Sales", AccountType.Income, parent: income);
        var expenses = _book.CreateAccount("Expenses", AccountType.Expense);
        var rentAccount = _book.CreateAccount("Rent", AccountType.Expense, parent: expenses);
        var supplies = _book.CreateAccount("Supplies", AccountType.Expense, parent: expenses);
        var charges = _book.CreateAccount("Bank Charges", AccountType.Expense, parent: expenses);

        var biz = _book.Business();
        var customer = biz.Save(new Customer { Name = "Acme" });
        var vendor = biz.Save(new Vendor { Name = "Office Depot" });

        // ---- Scheduling: the budget and the monthly rent --------------------------------------------
        var budgets = new BudgetService(_book);
        var budget = budgets.Create("Budget 2025", Recurrence.Create(1, PeriodType.Month, Start), numPeriods: 12);
        for (int period = 0; period < 12; period++)
        {
            budgets.SetValue(budget, rentAccount, period, R(1234.50m));
            budgets.SetValue(budget, supplies, period, R(310.40m));
        }
        var sx = new ScheduledTransactionService(_book);
        var rent = sx.Create("Rent", new DateOnly(2025, 1, 6), Recurrence.Create(1, PeriodType.Month, new DateOnly(2025, 1, 6)),
            new TemplateTransaction { Description = "Rent" }.Debit(rentAccount, "1234.50").Credit(bank, "1234.50"));
        rent.AutoCreate = true;
        sx.Update(rent);

        // ---- kernel: capital contribution -----------------------------------------------------------
        At(D(1, 2));
        var contribution = As(Clerk, () => _book.Post(D(1, 2), "Capital contribution", (bank, R(50123.45m)), (capital, R(-50123.45m))));
        SupportAndApprove(contribution, "contracts/capital.pdf");

        var trades = new StockTransactions(_book, new LotService(_book));
        for (int month = 1; month <= 12; month++)
        {
            // Scheduling: the rent of the month is entered by the since-last-run pass on its due date
            var due = new DateOnly(2025, month, 6);
            At(due);
            var run = As(Clerk, () => sx.RunSinceLastRun());
            var rentTxn = _book.FindTransaction(Assert.Single(run.AutoCreated.CreatedTransactionIds))!;
            Assert.Equal(due, rentTxn.PostedDate);
            SupportAndApprove(rentTxn, $"docs/rent-2025-{month:00}.pdf", num: (++_cheque).ToString());

            // Business: a sales invoice and a vendor bill, both settled within the month
            var invoice = Document(biz, customer, "Widget", 100, 25, sales, receivable, D(month, 7));
            var bill = Document(biz, vendor, "Paper", 10, R(31.04m), supplies, payable, D(month, 9));
            Pay(biz, bill, bank, D(month, 15));
            Pay(biz, invoice, bank, D(month, 20));

            if (month == 3)
            {
                // Investments: 100 shares at 20.00
                At(D(3, 10));
                var buy = As(Clerk, () => trades.Buy(stock, bank, D(3, 10), shares: 100, pricePerShare: 20));
                SupportAndApprove(buy.Transaction, "docs/broker-confirmation-ACME.pdf");
            }
        }

        // ---- ImportExport: a statement line of the bank ---------------------------------------------
        At(D(12, 12));
        As(Clerk, () =>
        {
            var draft = new ImportDraft { PostedDate = D(12, 12), Description = "ACCOUNT FEE", Currency = _book.DefaultCurrency, Source = "ofx" };
            draft.AddSplit(bank, amount: -12.50m, value: -12.50m).OnlineId = "FITID-2025-12-FEE";
            var import = new ImportSession(_book, ImportSettings.Default);
            var row = Assert.Single(import.AddDrafts(new[] { draft }));
            import.SetDestination(row, charges);
            import.SetAction(row, ImportAction.Add);
            Assert.Equal(1, import.Apply().Added);
        });
        SupportAndApprove(bank.FindSplitByOnlineId("FITID-2025-12-FEE")!.Transaction, "statements/2025-12.pdf");

        // ---- kernel price database: the year-end quote ---------------------------------------------
        At(End);
        As(Clerk, () => _book.Prices.Add(acmeShares, _book.DefaultCurrency, End, 20));

        // ---- Reconciliation: the December statement, reconciled by the controller -------------------
        At(new DateOnly(2026, 1, 5));
        As(Controller, () =>
        {
            var rec = new ReconciliationService(_book);
            var rs = rec.Begin(bank, End, bank.GetBalanceAsOf(End));
            rec.SetAllMarked(rs, true);
            Assert.True(rec.GetTotals(rs).IsBalanced);
            rec.Finish(rs);
        });

        Assert.Equal(R(1234.50m), budgets.GetActual(budget, rentAccount, 5));
        Assert.Equal(R(0), receivable.Balance);
        Assert.Equal(R(0), payable.Balance);
        Assert.Equal(R(-30000), sales.Balance);
        Assert.Equal(R(14814), rentAccount.Balance);
        Assert.Equal(R(100), stock.Balance);
        bankOut = bank;
        stockOut = stock;
    }

    /// <summary>A posted invoice (customer) or bill (vendor) with one line, approved by the manager.</summary>
    private Invoice Document(BusinessService biz, IOwner owner, string item, Rational quantity, Rational price, Account lineAccount, Account postAccount, DateOnly date)
    {
        At(date);
        var doc = As(Clerk, () =>
        {
            var i = biz.NewInvoice(new OwnerRef(owner.Type, owner.Id), dateOpened: date);
            biz.AddEntry(i, item, quantity, price, lineAccount, date);
            biz.Post(i, new PostRequest { PostAccount = postAccount, PostDate = date, AutoPay = false });
            return i;
        });
        As(Manager, () => biz.GetPostedTransaction(doc)!.Approve());
        return doc;
    }

    /// <summary>Pays a document in full from the bank (cashier), approved by the manager.</summary>
    private void Pay(BusinessService biz, Invoice doc, Account bank, DateOnly date)
    {
        At(date);
        var txn = As(Cashier, () => biz.PayInvoice(doc, bank, biz.GetAmountDue(doc), date, num: doc.Owner!.Type == OwnerType.Vendor ? (++_cheque).ToString() : "").Transaction!);
        As(Manager, () => txn.Approve());
    }

    // ------------------------------------------------------------------------------------------------
    // the audit, phase by phase
    // ------------------------------------------------------------------------------------------------

    /// <summary>Phase I: plan and design an audit approach.</summary>
    private void PhaseOne(AuditEngagement e)
    {
        As(Senior, () =>
        {
            foreach (var q in e.Acceptance.Checklist.ToList()) _audit.AnswerAcceptance(e, q.Key, ChecklistAnswer.Yes);
            _audit.RecordEngagementLetter(e, new DateOnly(2026, 1, 20), "EL-2025-01");
        });
        As(Partner, () => { _audit.DeclareIndependence(e); _audit.AcceptClient(e); });
        Sign(e, AuditStepId.AcceptClientAndPerformInitialPlanning);

        As(Senior, () => { foreach (var a in Enum.GetValues<UnderstandingArea>()) _audit.DocumentUnderstanding(e, a, $"Documented: {a}."); });
        Sign(e, AuditStepId.UnderstandClientBusinessAndIndustry);

        As(Senior, () => _audit.AddBusinessRisk(e, new BusinessRisk
        {
            Description = "Dependence on a single customer", Likelihood = Likelihood.High, Impact = Likelihood.Moderate,
            AffectedAreas = { AccountArea.Revenue, AccountArea.Receivables }, Assertions = { Assertion.Existence, Assertion.Valuation },
            Response = "Extended revenue testing.",
        }));
        Sign(e, AuditStepId.AssessClientBusinessRisk, "Business risk is moderate.");

        As(Senior, () =>
        {
            var m = _audit.SetMateriality(e, MaterialityBenchmark.TotalRevenue);
            Assert.Equal(R(300), m.OverallMateriality);                        // 1 % of 30,000.00 revenue
            foreach (var r in e.RiskAssessments.Where(r => r.InScope).ToList()) _audit.AssessInherentRisk(e, r.Area, RiskLevel.Moderate, "Routine transactions.");
        });
        Assert.Contains(e.RiskAssessments, r => r.Area == AccountArea.Investments && r.InScope);   // the shares bought through Investments
        Sign(e, AuditStepId.SetMaterialityAndAssessAcceptedAuditRiskAndInherentRisk);

        As(Senior, () =>
        {
            var c = _audit.AddControl(e, new InternalControl
            {
                Area = AccountArea.None, Objective = "Only valid transactions are recorded",
                Description = "Manager approves transactions above 1,000", TestedBy = AuditTest.TransactionAuthorization,
            });
            _audit.EvaluateControlDesign(e, c.Id, ControlDesignEvaluation.Effective);
            foreach (var r in e.RiskAssessments.Where(r => r.InScope).ToList()) _audit.AssessControlRisk(e, r.Area, RiskLevel.Low);
        });
        Sign(e, AuditStepId.UnderstandInternalControlAndAssessControlRisk);

        As(Senior, () => _audit.GeneratePlanAndProgram(e));
        Assert.NotEmpty(e.Program);
        Sign(e, AuditStepId.DevelopOverallAuditPlanAndAuditProgram);
    }

    /// <summary>Phase II: perform tests of controls and substantive tests of transactions.</summary>
    private void PhaseTwo(AuditEngagement e)
    {
        As(Senior, () =>
        {
            _audit.LoadPriceList(e, new[] { new ApprovedPrice { Item = "Widget", UnitPrice = 25 } });
            var controls = _audit.RunTestsOfControls(e);
            Assert.All(controls, r => Assert.True(r.ControlEffective != false, $"{r.Test}: {r.Conclusion}"));
            _audit.RunSubstantiveTestsOfTransactions(e, TestOptions.All);
        });
        var exceptions = e.Findings.Where(f => f.Severity != FindingSeverity.Info).Select(f => $"{f.Test}/{f.Kind}: {f.Title} {f.Detail}").ToList();
        Assert.True(exceptions.Count == 0, "Phase II found exceptions on clean books: " + string.Join(" | ", exceptions));
        Sign(e, AuditStepId.PerformTestsOfControls);
        Sign(e, AuditStepId.PerformSubstantiveTestsOfTransactions);
        As(Senior, () => _audit.AssessLikelihoodOfMisstatement(e));
        Sign(e, AuditStepId.AssessLikelihoodOfMisstatementInFinancialStatements);
    }

    /// <summary>Phase III: perform analytical procedures and tests of details of balances.</summary>
    private void PhaseThree(AuditEngagement e)
    {
        As(Senior, () =>
        {
            var items = _audit.RunAnalyticalProcedures(e);
            Assert.Contains(items, i => i.Test == AuditTest.BudgetComparison);  // the Scheduling budget is picked up
            foreach (var a in items.Where(a => a.Flagged).ToList()) _audit.ExplainFluctuation(e, a.Id, "Explained by management and corroborated to contracts.");
        });
        Sign(e, AuditStepId.PerformAnalyticalProcedures);

        var bank = _book.FindAccountByFullName("Assets:Bank")!;
        var vendor = _book.Business().Vendors.Single();
        As(Senior, () =>
        {
            var reperformed = _audit.ReperformBankReconciliation(e, bank, End, bank.GetBalanceAsOf(End), "Statement 2025-12");
            Assert.True(reperformed.Difference.IsZero);
            foreach (var c in _audit.SelectBankConfirmations(e)) _audit.RecordConfirmationReply(e, c.Id, c.BookAmount);
            foreach (var c in _audit.SelectReceivableConfirmations(e)) _audit.RecordConfirmationReply(e, c.Id, c.BookAmount);
            _audit.RunAgingAndAllowanceReview(e);
            _audit.RunSubsequentReceiptsTest(e);
            _audit.RunUnrecordedLiabilitiesSearch(e);
            _audit.ReconcileVendorStatement(e, vendor, Rational.Zero);
            _audit.RunInvestmentValuation(e);
            foreach (var p in e.Program.Where(p => p.Test == AuditTest.DetailSampling).ToList())
            {
                var sample = _audit.SelectDetailSample(e, p.Area);
                _audit.AcceptRemainingSampleItems(e, sample.Id, "Agreed to supporting documents.");
                _audit.EvaluateDetailSample(e, sample.Id);
            }
            _audit.RunYearEndScrutiny(e);
            foreach (var f in e.Findings.Where(f => f.Disposition == FindingDisposition.Open && f.Severity != FindingSeverity.Info && f.Amount is null).ToList())
                _audit.ResolveFinding(e, f.Id, FindingDisposition.Explained, "Inspected; no exception.");
        });
        Sign(e, AuditStepId.PerformTestsOfDetailsOfBalances);
        As(Partner, () => _audit.ReviewAllProcedures(e));
    }

    /// <summary>Phase IV: complete the audit and issue an audit report.</summary>
    private IssuedReport PhaseFour(AuditEngagement e)
    {
        As(Senior, () =>
        {
            foreach (var q in e.SubsequentEvents.ToList()) _audit.AnswerSubsequentEvents(e, q.Key, q.Expected);
            foreach (var q in e.GoingConcern.ToList()) _audit.AnswerGoingConcern(e, q.Key, q.Expected);
            foreach (var q in e.ManagementRepresentations.ToList()) _audit.AnswerManagementRepresentation(e, q.Key, q.Expected);
            _audit.AccumulateMisstatements(e);
        });
        var sufficiency = _audit.CheckEvidenceSufficiency(e);
        Assert.True(sufficiency.Issues.Count == 0, "Evidence is not sufficient: " + string.Join(" | ", sufficiency.Issues));
        Assert.Equal(OpinionType.Unqualified, _audit.RecommendOpinion(e).Opinion);

        As(Senior, () => _audit.FormOpinion(e));
        Sign(e, AuditStepId.AccumulateEvidenceAndFormOverallConclusion, "Evidence is sufficient and appropriate.");

        Assert.Contains("Widget Works Ltd", _audit.PreviewReport(e).Text);
        var blockers = _audit.GetIssueBlockers(e);
        Assert.True(blockers.Count == 0, "The report cannot be issued: " + string.Join(" | ", blockers));
        // only the lead auditor issues the report
        Assert.Throws<AccountingException>(() => As(Senior, () => _audit.IssueReport(e)));
        Assert.False(e.IsLocked);
        return As(Partner, () => _audit.IssueReport(e, new DateOnly(2026, 2, 20)));
    }

    /// <summary>An issued engagement refuses every further change.</summary>
    private void AssertLocked(AuditEngagement e)
    {
        var ex = Assert.Throws<AccountingException>(() => As(Senior, () => _audit.AddNote(e, AuditStepId.IssueAuditReport, "after the fact")));
        Assert.Equal(ErrorCode.ReadOnly, ex.Code);
        ex = Assert.Throws<AccountingException>(() => As(Partner, () => _audit.ReopenStep(e, AuditStepId.PerformAnalyticalProcedures, "second thoughts")));
        Assert.Equal(ErrorCode.ReadOnly, ex.Code);
        ex = Assert.Throws<AccountingException>(() => As(Partner, () => _audit.IssueReport(e)));
        Assert.Equal(ErrorCode.ReadOnly, ex.Code);
    }

    private static Dictionary<string, Rational> Snapshot(Book book) =>
        book.Accounts.ToDictionary(a => a.FullName, a => a.Balance);
}
