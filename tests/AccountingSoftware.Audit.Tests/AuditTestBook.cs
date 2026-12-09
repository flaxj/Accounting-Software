using AccountingSoftware.Business;
using AccountingSoftware.Core;
using AccountingSoftware.Reconciliation;

namespace AccountingSoftware.Audit.Tests;

/// <summary>
/// A realistic small-company book for the year 2025 with clean data: monthly sales invoices, vendor bills, receipts,
/// payments and rent, entered by a clerk, paid by a cashier, approved by a manager, reconciled by a controller.
/// Tests seed defects on top of it.
/// </summary>
public class AuditTestBook
{
    public const string Admin = "admin", Clerk = "clerk", Cashier = "cashier", Manager = "manager", Controller = "controller";
    public const string Partner = "partner", Senior = "senior";

    public readonly ManualClock Clock = new(new DateTimeOffset(2025, 1, 2, 12, 0, 0, TimeSpan.Zero));
    public readonly Book Book;
    public readonly BusinessService Biz;
    public readonly AuditService Audit;
    public readonly Account Bank, Receivable, Payable, Capital, Sales, Rent, Supplies;
    public readonly Customer Acme;
    public readonly Vendor Depot;
    public static readonly DateOnly Start = new(2025, 1, 1), End = new(2025, 12, 31);
    private int _cheque = 1000;

    public AuditTestBook(bool withActivity = true, bool reconcile = true)
    {
        AuditModule.Register();
        Book = new Book(Clock, "USD") { CurrentUser = Admin };
        Biz = Book.Business();
        Audit = Book.Audit();
        var assets = Book.CreateAccount("Assets", AccountType.Asset);
        Bank = Book.CreateAccount("Bank", AccountType.Bank, parent: assets);
        Receivable = Book.CreateAccount("Accounts Receivable", AccountType.Receivable, parent: assets);
        var liabilities = Book.CreateAccount("Liabilities", AccountType.Liability);
        Payable = Book.CreateAccount("Accounts Payable", AccountType.Payable, parent: liabilities);
        var equity = Book.CreateAccount("Equity", AccountType.Equity);
        Capital = Book.CreateAccount("Capital", AccountType.Equity, parent: equity);
        var income = Book.CreateAccount("Income", AccountType.Income);
        Sales = Book.CreateAccount("Sales", AccountType.Income, parent: income);
        var expenses = Book.CreateAccount("Expenses", AccountType.Expense);
        Rent = Book.CreateAccount("Rent", AccountType.Expense, parent: expenses);
        Supplies = Book.CreateAccount("Supplies", AccountType.Expense, parent: expenses);
        Acme = Biz.Save(new Customer { Name = "Acme" });
        Depot = Biz.Save(new Vendor { Name = "Office Depot" });
        if (!withActivity) return;

        Post(D(1, 2), "Capital contribution", new Rational(5012345, 100), Bank, Capital, doc: "contracts/capital.pdf");
        for (int month = 1; month <= 12; month++)
        {
            Post(D(month, 3), "Rent", new Rational(123450, 100), Rent, Bank, num: NextCheque());
            var inv = Invoice(Acme, "Widget", 100, 25, D(month, 6));
            var bill = Invoice(Depot, "Paper", 10, new Rational(3104, 100), D(month, 8));
            Pay(bill, D(month, 15));
            Pay(inv, D(month, 20));
        }
        if (reconcile) Reconcile(Bank, End, new DateOnly(2026, 1, 5));
    }

    /// <summary>A weekday in 2025 (or the given year): a weekend day moves to the following Monday.</summary>
    public static DateOnly D(int month, int day, int year = 2025)
    {
        var d = new DateOnly(year, month, day);
        while (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) d = d.AddDays(1);
        return d;
    }

    public string NextCheque() => (++_cheque).ToString();

    /// <summary>Moves the clock forward to noon of the date (never backwards).</summary>
    public void At(DateOnly date)
    {
        var t = new DateTimeOffset(date.Year, date.Month, date.Day, 12, 0, 0, TimeSpan.Zero);
        if (t > Clock.Now) Clock.Now = t; else Clock.Advance(TimeSpan.FromSeconds(1));
    }

    public void As(string user, Action work) => Book.Execute(user, _ => work());
    public T As<T>(string user, Func<T> work) => Book.Execute(user, _ => work());

    /// <summary>A manual transaction entered on its posting date, with a document reference, approved by the manager.</summary>
    public Transaction Post(DateOnly date, string description, Rational amount, Account debit, Account credit, string user = Clerk,
        string? approver = Manager, string? doc = "auto", string num = "", DateOnly? enteredOn = null)
    {
        At(enteredOn ?? date);
        var txn = As(user, () =>
        {
            var t = Book.NewTransaction(Book.DefaultCurrency, date, description);
            t.Num = num;
            t.AddSplit(debit, amount);
            t.AddSplit(credit, -amount);
            if (doc is not null) t.AddDocumentReference(doc == "auto" ? $"docs/{date:yyyyMMdd}-{description.Replace(' ', '-')}.pdf" : doc);
            t.Commit();
            return t;
        });
        if (approver is not null) As(approver, () => txn.Approve());
        return txn;
    }

    /// <summary>A posted invoice (customer) or bill (vendor) with one line, dated and posted on the date, approved by the manager.</summary>
    public Invoice Invoice(IOwner owner, string item, Rational quantity, Rational price, DateOnly date, DateOnly? documentDate = null, string? approver = Manager, string user = Clerk)
    {
        At(date);
        var inv = As(user, () =>
        {
            bool customer = owner is Customer;
            var i = Biz.NewInvoice(new OwnerRef(owner.Type, owner.Id), dateOpened: documentDate ?? date);
            var line = Biz.AddEntry(i, item, quantity, price, customer ? Sales : Supplies, documentDate ?? date);
            Biz.Post(i, new PostRequest { PostAccount = customer ? Receivable : Payable, PostDate = date, AutoPay = false });
            return i;
        });
        if (approver is not null) As(approver, () => Biz.GetPostedTransaction(inv)!.Approve());
        return inv;
    }

    /// <summary>Pays a document in full from the bank on the date (cashier), approved by the manager.</summary>
    public Transaction Pay(Invoice inv, DateOnly date, string? approver = Manager, string user = Cashier)
    {
        At(date);
        var txn = As(user, () => Biz.PayInvoice(inv, Bank, Biz.GetAmountDue(inv), date, num: inv.Owner!.Type == OwnerType.Vendor ? NextCheque() : "").Transaction!);
        if (approver is not null) As(approver, () => txn.Approve());
        return txn;
    }

    /// <summary>Marks every entry of the account up to the statement date as reconciled and records the statement (controller).</summary>
    public void Reconcile(Account account, DateOnly statementDate, DateOnly performedOn)
    {
        At(performedOn);
        As(Controller, () =>
        {
            foreach (var s in account.Splits.Where(s => s.Transaction.PostedDate <= statementDate && s.ReconcileState != ReconcileState.Reconciled).ToList())
                s.SetReconcileState(ReconcileState.Reconciled, statementDate);
            StatementInfoStore.SetLast(account, statementDate, account.GetBalanceAsOf(statementDate));
        });
    }

    /// <summary>Locks old periods and moves the clock to the audit date (Monday 2026-02-16).</summary>
    public void CloseForAudit()
    {
        At(new DateOnly(2026, 2, 16));
        As(Admin, () => Book.AutoReadOnlyDays = 30);
    }

    /// <summary>Creates the engagement (partner = lead auditor, senior on the team).</summary>
    public AuditEngagement NewEngagement()
    {
        if (Clock.Now < new DateTimeOffset(2026, 2, 16, 0, 0, 0, TimeSpan.Zero)) CloseForAudit();
        return As(Partner, () =>
        {
            var e = Audit.CreateEngagement("Widget Works Ltd", Start, End);
            Audit.AddTeamMember(e, Senior, TeamRole.Senior, "Sam Senior");
            Audit.UpdateEngagement(e, x => { x.AuditFirm = "Flax & Partners"; x.Regulator = "ASIC"; });
            Audit.UpdateSettings(e, s => s.AuthorizationThreshold = 1000);
            return e;
        });
    }

    public void Sign(AuditEngagement e, AuditStepId step, string? conclusion = null)
    {
        As(Senior, () => Audit.CompleteStep(e, step, conclusion));
        As(Partner, () => Audit.ReviewStep(e, step));
    }

    /// <summary>Phase I, step 1: acceptance, engagement letter, independence.</summary>
    public void Accept(AuditEngagement e)
    {
        As(Senior, () =>
        {
            foreach (var q in e.Acceptance.Checklist.ToList()) Audit.AnswerAcceptance(e, q.Key, ChecklistAnswer.Yes);
            Audit.RecordEngagementLetter(e, new DateOnly(2026, 1, 20), "EL-2025-01");
        });
        As(Partner, () => { Audit.DeclareIndependence(e); Audit.AcceptClient(e); });
        Sign(e, AuditStepId.AcceptClientAndPerformInitialPlanning);
    }

    /// <summary>Completes Phase I. With <paramref name="relyOnControls"/> control risk is assessed Low for every area in scope.</summary>
    public void Plan(AuditEngagement e, bool relyOnControls = true)
    {
        Accept(e);
        As(Senior, () => { foreach (var a in Enum.GetValues<UnderstandingArea>()) Audit.DocumentUnderstanding(e, a, $"Documented: {a}."); });
        Sign(e, AuditStepId.UnderstandClientBusinessAndIndustry);
        As(Senior, () => Audit.AddBusinessRisk(e, new BusinessRisk
        {
            Description = "Dependence on a single customer", Likelihood = Likelihood.High, Impact = Likelihood.Moderate,
            AffectedAreas = { AccountArea.Revenue, AccountArea.Receivables }, Assertions = { Assertion.Existence, Assertion.Valuation }, Response = "Extended revenue testing.",
        }));
        Sign(e, AuditStepId.AssessClientBusinessRisk, "Business risk is moderate.");
        As(Senior, () =>
        {
            Audit.SetMateriality(e, MaterialityBenchmark.TotalRevenue);
            foreach (var r in e.RiskAssessments.Where(r => r.InScope).ToList()) Audit.AssessInherentRisk(e, r.Area, RiskLevel.Moderate, "Routine transactions.");
        });
        Sign(e, AuditStepId.SetMaterialityAndAssessAcceptedAuditRiskAndInherentRisk);
        As(Senior, () =>
        {
            var c = Audit.AddControl(e, new InternalControl { Area = AccountArea.None, Objective = "Only valid transactions are recorded", Description = "Manager approves transactions above 1,000", TestedBy = AuditTest.TransactionAuthorization });
            Audit.EvaluateControlDesign(e, c.Id, ControlDesignEvaluation.Effective);
            foreach (var r in e.RiskAssessments.Where(r => r.InScope).ToList()) Audit.AssessControlRisk(e, r.Area, relyOnControls ? RiskLevel.Low : RiskLevel.Maximum);
        });
        Sign(e, AuditStepId.UnderstandInternalControlAndAssessControlRisk);
        As(Senior, () => Audit.GeneratePlanAndProgram(e));
        Sign(e, AuditStepId.DevelopOverallAuditPlanAndAuditProgram);
    }

    /// <summary>Standard approved price list.</summary>
    public void LoadPrices(AuditEngagement e) => As(Senior, () => Audit.LoadPriceList(e, new[] { new ApprovedPrice { Item = "Widget", UnitPrice = 25 } }));

    /// <summary>Phase II on a clean book: all tests run, steps signed.</summary>
    public void PhaseTwo(AuditEngagement e)
    {
        LoadPrices(e);
        As(Senior, () =>
        {
            if (e.Step(AuditStepId.PerformTestsOfControls).Status != StepStatus.NotApplicable) Audit.RunTestsOfControls(e);
            Audit.RunSubstantiveTestsOfTransactions(e, TestOptions.All);
        });
        if (e.Step(AuditStepId.PerformTestsOfControls).Status != StepStatus.NotApplicable) Sign(e, AuditStepId.PerformTestsOfControls);
        Sign(e, AuditStepId.PerformSubstantiveTestsOfTransactions);
        As(Senior, () => Audit.AssessLikelihoodOfMisstatement(e));
        Sign(e, AuditStepId.AssessLikelihoodOfMisstatementInFinancialStatements);
    }

    /// <summary>Phase III on the standard book: analytics, bank work, confirmations, detail samples (all accepted), year-end scrutiny.</summary>
    public void PhaseThree(AuditEngagement e)
    {
        As(Senior, () =>
        {
            foreach (var a in Audit.RunAnalyticalProcedures(e).Where(a => a.Flagged).ToList()) Audit.ExplainFluctuation(e, a.Id, "Explained by management and corroborated.");
        });
        Sign(e, AuditStepId.PerformAnalyticalProcedures);
        As(Senior, () =>
        {
            Audit.ReperformBankReconciliation(e, Bank, End, Bank.GetBalanceAsOf(End), "Statement 2025-12");
            foreach (var c in Audit.SelectBankConfirmations(e)) Audit.RecordConfirmationReply(e, c.Id, c.BookAmount);
            foreach (var c in Audit.SelectReceivableConfirmations(e)) Audit.RecordConfirmationReply(e, c.Id, c.BookAmount);
            Audit.RunAgingAndAllowanceReview(e);
            Audit.RunSubsequentReceiptsTest(e);
            Audit.RunUnrecordedLiabilitiesSearch(e);
            Audit.ReconcileVendorStatement(e, Depot, Rational.Zero);
            foreach (var p in e.Program.Where(p => p.Test == AuditTest.DetailSampling).ToList())
            {
                var sample = Audit.SelectDetailSample(e, p.Area);
                Audit.AcceptRemainingSampleItems(e, sample.Id, "Agreed to supporting documents.");
                Audit.EvaluateDetailSample(e, sample.Id);
            }
            Audit.RunYearEndScrutiny(e);
            foreach (var f in e.Findings.Where(f => f.Disposition == FindingDisposition.Open && f.Severity != FindingSeverity.Info && f.Amount is null).ToList())
                Audit.ResolveFinding(e, f.Id, FindingDisposition.Explained, "Inspected; no exception.");
        });
        Sign(e, AuditStepId.PerformTestsOfDetailsOfBalances);
        As(Partner, () => Audit.ReviewAllProcedures(e));
    }

    /// <summary>Answers the three completion checklists with the expected answers.</summary>
    public void CompletionChecklists(AuditEngagement e) => As(Senior, () =>
    {
        foreach (var q in e.SubsequentEvents.ToList()) Audit.AnswerSubsequentEvents(e, q.Key, q.Expected);
        foreach (var q in e.GoingConcern.ToList()) Audit.AnswerGoingConcern(e, q.Key, q.Expected);
        foreach (var q in e.ManagementRepresentations.ToList()) Audit.AnswerManagementRepresentation(e, q.Key, q.Expected);
    });

    /// <summary>Runs a clean engagement up to the point where the opinion can be formed (Phases I to III done, checklists answered).</summary>
    public AuditEngagement ReadyForOpinion(bool relyOnControls = true)
    {
        var e = NewEngagement();
        Plan(e, relyOnControls);
        if (!relyOnControls) As(Senior, () => Audit.SkipTestsOfControls(e, "Control risk kept at maximum; substantive approach."));
        PhaseTwo(e);
        PhaseThree(e);
        CompletionChecklists(e);
        return e;
    }

    /// <summary>Forms the opinion, signs the conclusion step and issues the report.</summary>
    public IssuedReport Issue(AuditEngagement e, OpinionRequest? request = null)
    {
        As(Senior, () => Audit.FormOpinion(e, request));
        Sign(e, AuditStepId.AccumulateEvidenceAndFormOverallConclusion, "Evidence is sufficient and appropriate.");
        return As(Partner, () => Audit.IssueReport(e));
    }
}
